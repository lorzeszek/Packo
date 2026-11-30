using Packo.Models;
using Packo.Models.DTO;
using Packo.Models.SQLite;
using Packo.Repositories.Interfaces;
using Packo.Services;
using Packo.Services.Interfaces;
using Packo.ViewModels;
using SQLite;

internal static class ThumbnailChecks
{
    private static TripPlace Place(string id) => new()
    {
        Id = "google:" + id, Name = id,
        Thumbnail = new("places/" + id + "/photos/first", [new("Author " + id)], "https://maps.google.com/photo")
    };

    public static async Task RunAsync(SQLiteAsyncConnection db, ITripPlacesRepository repository, Action<bool, string> check)
    {
        var a = Place("A"); var b = Place("B"); var c = Place("C");
        var service = new Photos { Block = new(TaskCreationOptions.RunContinuationsAsynchronously) };
        var loader = new PlaceThumbnailLoader(service);
        check(service.Requests.Count == 0, "Creating the photo loader does not fetch images");
        loader.SetVisible([a]);
        await service.Started.Task.WaitAsync(TimeSpan.FromSeconds(3));
        loader.SetVisible([b, c]);
        loader.SetVisible([c]);
        var block = service.Block; service.Block = null; block.SetResult();
        await loader.Pending;
        check(service.Requests.SequenceEqual([a.Thumbnail!.Reference, c.Thumbnail!.Reference]) && service.MaxConcurrent == 1,
            "Scrolling replaces queued offscreen work and image requests remain sequential");
        var preview = loader.Get(a.Thumbnail)!;
        loader.SetVisible([a, c]); await loader.Pending;
        check(service.Requests.Count == 2 && ReferenceEquals(preview.Bytes, service.Bytes)
            && ReferenceEquals(preview, loader.Get(a.Thumbnail)) && preview.Photo.Attributions!.Single().Name == "Author A",
            "Repeated display and enlargement reuse the original bytes and credits without another transfer");

        var failure = new Photos { Error = new PlacesApiException("photo_daily_limit") };
        var capped = new PlaceThumbnailLoader(failure);
        capped.SetVisible([a, b]); await capped.Pending;
        capped.SetVisible([c]); await capped.Pending;
        check(failure.Requests.Count == 1 && capped.Get(a.Thumbnail) is null,
            "A photo quota failure silently stops the queue without retrying paid requests");

        var oneBroken = new Photos { ErrorFor = reference => reference == a.Thumbnail.Reference ? new PlacesApiException("unavailable") : null };
        var skipping = new PlaceThumbnailLoader(oneBroken);
        skipping.SetVisible([a, b, c]); await skipping.Pending;
        check(oneBroken.Requests.Count == 3 && skipping.Get(a.Thumbnail) is null
            && skipping.Get(b.Thumbnail) is not null && skipping.Get(c.Thumbnail) is not null,
            "One unavailable image does not block the remaining visible thumbnails and is not retried");
        var allBroken = new Photos { Error = new PlacesApiException("unavailable") };
        var stopped = new PlaceThumbnailLoader(allBroken);
        stopped.SetVisible([a, b, c, Place("D")]); await stopped.Pending;
        check(allBroken.Requests.Count == 3, "Repeated upstream image failures stop after three attempts instead of draining the allowance");

        var late = new Photos { Block = new(TaskCreationOptions.RunContinuationsAsynchronously) };
        var cancelled = new PlaceThumbnailLoader(late);
        var published = new List<TripPlacePhotoPreview>();
        cancelled.Loaded += published.Add;
        cancelled.SetVisible([a]);
        await late.Started.Task.WaitAsync(TimeSpan.FromSeconds(3));
        var oldLoad = cancelled.Pending;
        cancelled.Reset();
        cancelled.SetVisible([b]);
        block = late.Block; late.Block = null; block!.SetResult();
        await oldLoad; await cancelled.Pending;
        check(cancelled.Get(a.Thumbnail) is null && cancelled.Get(b.Thumbnail) is not null
            && published.Count == 1 && published[0].Photo == b.Thumbnail,
            "Changing trips/accounts rejects a late image even when the transport ignores cancellation");

        var row = new SQLiteTrip { LocalUserId = "alice", Destination = "Thumbnail checks" };
        await db.InsertAsync(row);
        var trip = new TripDTO { LocalTripId = row.LocalTripId, LocalUserId = row.LocalUserId, Destination = row.Destination };
        var session = new Session();
        using var cache = new TripPlacesSessionCache(session);
        var images = new Photos();
        var view = new TripPlacesViewModel(repository, images, session, cache);
        view.Activate(); await view.LoadAsync(trip); view.SetOnline(true);
        await view.FindCommand.ExecuteAsync(null);
        check(view.Items.Count == 3 && images.Requests.Count == 0,
            "Search displays all text cards before any image is requested and without a details call");
        var card = view.Items[0];
        check(!card.HasThumbnail, "An unloaded photo has no visible thumbnail or placeholder");
        view.SetOnline(false); view.SetVisibleThumbnails([card]);
        check(images.Requests.Count == 0, "Offline visible cards never start image traffic");
        view.SetVisibleThumbnails([]);
        view.SetOnline(true);
        card = view.Items[0];
        var loaded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        card.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(card.Thumbnail)) loaded.TrySetResult(); };
        view.SetVisibleThumbnails([card]);
        await loaded.Task.WaitAsync(TimeSpan.FromSeconds(3));
        var original = card.Thumbnail;
        await view.SaveCommand.ExecuteAsync(card); view.ShowSaved = true;
        check(images.Requests.Count == 1 && ReferenceEquals(view.Items.Single().Thumbnail, original),
            "Saving, refreshing and switching tabs retain the downloaded image without fetching Saved thumbnails");
        var stored = await repository.LoadAsync(trip);
        check(stored.Saved.Single().Place.Thumbnail is null && a.ForStorage().Thumbnail is null,
            "Photo metadata and image bytes are absent from durable saved places");
        view.Deactivate();
    }

    private sealed class Photos : IPlaceSuggestionService
    {
        public List<string> Requests { get; } = [];
        public byte[] Bytes { get; } = [1, 2, 3];
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource? Block;
        public Exception? Error;
        public Func<string, Exception?>? ErrorFor;
        private int _concurrent;
        public int MaxConcurrent;
        public Task<IReadOnlyList<TripPlace>> FindAsync(TripDTO trip, string language, IReadOnlyCollection<string> excludedIds, CancellationToken token) =>
            Task.FromResult<IReadOnlyList<TripPlace>>([Place("A"), Place("B"), Place("C")]);
        public async Task<byte[]?> GetPhotoAsync(string reference, CancellationToken token)
        {
            Requests.Add(reference);
            MaxConcurrent = Math.Max(MaxConcurrent, ++_concurrent);
            Started.TrySetResult();
            try
            {
                if (Block is { } block) await block.Task; // Deliberately ignore cancellation to exercise stale-response protection.
                if ((ErrorFor?.Invoke(reference) ?? Error) is { } error) throw error;
                return Bytes;
            }
            finally { _concurrent--; }
        }
    }
}
