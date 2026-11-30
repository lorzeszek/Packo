using System.ComponentModel;
using System.Text.Json;
using Packo.Models;
using Packo.Models.DTO;
using Packo.Models.SQLite;
using Packo.Repositories.Interfaces;
using Packo.Services;
using Packo.Services.Interfaces;
using Packo.ViewModels;
using SQLite;

internal static class NamesPreloadChecks
{
    public static async Task RunAsync(SQLiteAsyncConnection db, ITripPlacesRepository repository, Action<bool, string> check)
    {
        var today = DateTime.Today;
        async Task<TripDTO> Trip(string owner, string destination, int start, int end, bool active = false)
        {
            var row = new SQLiteTrip { LocalUserId = owner, Destination = destination, StartDate = today.AddDays(start),
                EndDate = today.AddDays(end), IsActive = active };
            await db.InsertAsync(row);
            return new() { LocalUserId = owner, LocalTripId = row.LocalTripId, Destination = destination };
        }
        // A separate account isolates these fixtures from the earlier places checks.
        const string alice = "warming-alice", bob = "warming-bob";
        var current = await Trip(alice, "Current", -1, 2, true);
        var upcoming = await Trip(alice, "Upcoming", 4, 6);
        var past = await Trip(alice, "Past", -10, -8);
        var trash = await Trip(alice, "Trash", 1, 3);
        var other = await Trip(bob, "Bob", 1, 3);
        var a = new TripPlace { Id = "google:WarmA", Name = "Aquarium" };
        var b = new TripPlace { Id = "google:WarmB", Name = "Museum" };
        var c = new TripPlace { Id = "google:WarmC", Name = "Park" };
        var d = new TripPlace { Id = "google:WarmD", Name = "Other account" };
        await repository.SaveAsync(current, a with { UserNote = "My note" });
        await repository.SaveAsync(current, b); await repository.SetVisitedAsync(current, b.Id, true);
        await repository.SaveAsync(current, new TripPlace { Id = "manual:warm", Name = "Meeting point", Category = "manual" });
        await repository.SaveAsync(upcoming, a); await repository.SaveAsync(past, c);
        await repository.SaveAsync(trash, new TripPlace { Id = "google:Trash", Name = "Trash" });
        await db.ExecuteAsync("UPDATE SQLiteTrip SET IsInTrash = 1 WHERE LocalTripId = ?", trash.LocalTripId);
        await repository.SaveAsync(other, d);
        await db.InsertAsync(new SQLiteTripPlaces { Key = alice + ":999999", LocalUserId = alice, LocalTripId = 999999,
            StateJson = JsonSerializer.Serialize(new TripPlacesState("", [], [new(new TripPlace { Id = "google:Orphan" })])) });
        var ids = await repository.GetSavedGooglePlaceIdsAsync(alice);
        check(ids.SequenceEqual([a.Id, b.Id, c.Id]),
            "Warming scans only this account's Saved IDs, skips manual/trash/orphan entries, deduplicates, and prioritizes current trips");

        var session = new WarmSession(alice);
        var online = true;
        var values = new[] { a, b, c, d };
        using (var cache = new TripPlacesSessionCache(session))
        {
            var source = new NameSource(values); var delayed = source.PauseNext();
            var preload = new PlaceNamesPreloadService(repository, source, cache, session, () => online);
            var startup = preload.PrefetchAsync();
            var sync = preload.PrefetchAsync();
            await source.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var foreground = cache.GetOrLoadPlaceAsync(a.Id, "pl", cache.Generation,
                _ => throw new Exception("A duplicate request must not start"), CancellationToken.None);
            check(ReferenceEquals(startup, sync) && !startup.IsCompleted && source.Calls.Count == 1,
                "Startup and synchronization share a non-blocking batch, and Saved joins the same in-flight name request");
            delayed.SetResult(a);
            await Task.WhenAll(startup, sync, foreground).WaitAsync(TimeSpan.FromSeconds(10));
            check(source.Calls.SequenceEqual([a.Id, b.Id, c.Id]) && (await foreground)?.Name == a.Name,
                "Warming fetches each distinct missing name once without discovery, photos or website requests");
            var view = new TripPlacesViewModel(repository, source, session, cache); view.SetOnline(true);
            await view.LoadAsync(current);
            check(source.Calls.Count == 3 && !view.IsLoadingSavedNames && !view.HasMissingSavedNames
                && view.Items.Single(x => x.Place.Id == a.Id).Place.UserNote == "My note",
                "Opening Saved after startup uses ready names immediately and preserves personal notes");
            await preload.PrefetchAsync();
            check(source.Calls.Count == 3, "Later synchronization does not refetch names already in the app-session cache");
        }
        using (var cache = new TripPlacesSessionCache(session))
        {
            var source = new NameSource(values);
            var preload = new PlaceNamesPreloadService(repository, source, cache, session, () => online);
            online = false; await preload.PrefetchAsync();
            online = true; session.IsAuthenticated = false; await preload.PrefetchAsync();
            session.IsAuthenticated = true; session.GlobalIsBusy = true; await preload.PrefetchAsync();
            session.GlobalIsBusy = false; preload.SetActive(false); await preload.PrefetchAsync();
            check(source.Calls.Count == 0, "Offline, guest, busy and stopped-app states never start optional paid name requests");
            preload.SetActive(true); await preload.PrefetchAsync();
            check(source.Calls.Count == 3, "Reactivation and restored connectivity can warm the missing names normally");
        }
        using (var cache = new TripPlacesSessionCache(session))
        {
            var source = new NameSource(values) { FailAt = 2 };
            var preload = new PlaceNamesPreloadService(repository, source, cache, session, () => online);
            await preload.PrefetchAsync();
            check(source.Calls.Count == 2 && cache.GetPlace(a.Id, "pl")?.Name == a.Name && cache.GetPlace(c.Id, "pl") is null,
                "A quota failure stops background warming immediately and retains earlier successful names");
        }
        using (var cache = new TripPlacesSessionCache(session))
        {
            var source = new NameSource(values); var delayed = source.PauseNext();
            var preload = new PlaceNamesPreloadService(repository, source, cache, session, () => online);
            var run = preload.PrefetchAsync(); await source.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            online = false; preload.Cancel(); await run.WaitAsync(TimeSpan.FromSeconds(5));
            check(source.Calls.Count == 1 && source.LastToken.IsCancellationRequested,
                "Losing connectivity cancels warming and prevents remaining IDs from being requested");
            delayed.TrySetResult(a); online = true;
        }
        using (var cache = new TripPlacesSessionCache(session))
        {
            var source = new NameSource(values) { IgnoreCancellation = true }; var delayed = source.PauseNext();
            var preload = new PlaceNamesPreloadService(repository, source, cache, session, () => online);
            var oldRun = preload.PrefetchAsync(); await source.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            session.ChangeAccount(bob);
            await oldRun.WaitAsync(TimeSpan.FromSeconds(5));
            await preload.PrefetchAsync().WaitAsync(TimeSpan.FromSeconds(5));
            delayed.SetResult(a);
            check(cache.GetPlace(a.Id, "pl") is null && cache.GetPlace(d.Id, "pl")?.Name == d.Name
                && source.Calls.Count == 2, "Account switching rejects late names and starts the new account without waiting for the old network response");
            session.ChangeAccount(alice);
        }
        using (var cache = new TripPlacesSessionCache(session))
        {
            var source = new NameSource(values); var delayed = source.PauseNext();
            var preload = new PlaceNamesPreloadService(repository, source, cache, session, () => online);
            var run = preload.PrefetchAsync(); await source.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var activeViewer = cache.GetOrLoadPlaceAsync(a.Id, "pl", cache.Generation,
                _ => throw new Exception("Must share the request"), CancellationToken.None);
            preload.SetActive(false); await run.WaitAsync(TimeSpan.FromSeconds(5));
            check(!source.LastToken.IsCancellationRequested && !activeViewer.IsCompleted,
                "Cancelling background work keeps a shared request alive while Saved still needs it");
            delayed.SetResult(a); await activeViewer.WaitAsync(TimeSpan.FromSeconds(5));
            check(source.Calls.Count == 1 && cache.GetPlace(a.Id, "pl")?.Name == a.Name,
                "The foreground subscriber receives the single shared response after background cancellation");
        }
        using (var cache = new TripPlacesSessionCache(session))
        {
            var source = new NameSource(values); var delayed = source.PauseNext();
            var preload = new PlaceNamesPreloadService(repository, source, cache, session, () => online);
            var run = preload.PrefetchAsync(); await source.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await repository.ClearSavedAsync(current);
            delayed.SetResult(a); await run.WaitAsync(TimeSpan.FromSeconds(5));
            check(!source.Calls.Contains(b.Id) && (await repository.LoadAsync(current)).Saved.Count == 0,
                "Removing a Saved list also removes its unstarted requests from the warming queue");
        }
    }

    private sealed class WarmSession(string local) : ISessionService, INotifyPropertyChanged
    {
        public string? LocalUserId { get; private set; } = local;
        public string? UserId => LocalUserId;
        public bool IsAuthenticated { get; set; } = true;
        public bool GlobalIsBusy { get; set; }
        public event PropertyChangedEventHandler? PropertyChanged;
        public void ChangeAccount(string value) { LocalUserId = value; PropertyChanged?.Invoke(this, new(nameof(LocalUserId))); }
    }

    private sealed class NameSource(IReadOnlyList<TripPlace> values) : IPlaceSuggestionService
    {
        public List<string> Calls { get; } = [];
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private TaskCompletionSource<TripPlace?>? _pending;
        public int FailAt;
        public bool IgnoreCancellation;
        public CancellationToken LastToken;
        public TaskCompletionSource<TripPlace?> PauseNext() => _pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<IReadOnlyList<TripPlace>> FindAsync(TripDTO trip, string language, IReadOnlyCollection<string> excludedIds, CancellationToken token)
            => throw new Exception("Warming must never search");
        public Task<TripPlace?> GetSummaryAsync(string id, string language, CancellationToken token)
        {
            token.ThrowIfCancellationRequested(); Calls.Add(id); LastToken = token; Started.TrySetResult();
            if (Calls.Count == FailAt) throw new PlacesApiException("premium_limit");
            if (_pending is { } delayed) { _pending = null; return IgnoreCancellation ? delayed.Task : delayed.Task.WaitAsync(token); }
            return Task.FromResult<TripPlace?>(values.Single(x => x.Id == id));
        }
    }
}
