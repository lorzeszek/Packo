using Packo.Models;
using Packo.Models.DTO;
using Packo.Models.SQLite;
using Packo.Repositories.Interfaces;
using Packo.Services;
using Packo.Services.Interfaces;
using Packo.ViewModels;
using SQLite;

internal static class SavedNamesChecks
{
    public static async Task RunAsync(SQLiteAsyncConnection db, ITripPlacesRepository repository, Action<bool, string> check)
    {
        var row = new SQLiteTrip { LocalUserId = "alice", Destination = "Saved names" };
        var otherRow = new SQLiteTrip { LocalUserId = "alice", Destination = "Other trip" };
        await db.InsertAsync(row); await db.InsertAsync(otherRow);
        var trip = new TripDTO { LocalUserId = "alice", LocalTripId = row.LocalTripId, Destination = row.Destination };
        var other = new TripDTO { LocalUserId = "alice", LocalTripId = otherRow.LocalTripId, Destination = otherRow.Destination };
        var places = new[] { new TripPlace { Id = "google:RestoreA", Name = "Aquarium", UserNote = "Meet at noon" },
            new TripPlace { Id = "google:RestoreB", Name = "Museum" }, new TripPlace { Id = "google:RestoreC", Name = "Park" } };
        foreach (var place in places) await repository.SaveAsync(trip, place);
        await repository.SetVisitedAsync(trip, places[0].Id, true);
        await repository.SaveAsync(trip, new TripPlace { Id = "manual:restore", Name = "Meeting point", Category = "manual" });
        var session = new Session();
        using var cache = new TripPlacesSessionCache(session);
        var service = new NamesService(places);
        TripPlacesViewModel Create(TripPlacesSessionCache memory) => new(repository, service, session, memory);
        var view = Create(cache);
        var firstName = new TaskCompletionSource<TripPlace?>(TaskCreationOptions.RunContinuationsAsynchronously);
        service.Pending = firstName;
        view.SetOnline(true);
        var loading = view.LoadAsync(trip);
        await service.Started.Task;
        check(view.IsLoadingSavedNames && view.CanEdit && service.Searches == 0,
            "A cold Saved list restores names by ID while remaining editable and without running discovery");
        firstName.SetResult(places[0]);
        await loading;
        check(service.Summaries == 3 && view.Items.All(x => x.DisplayName != "PlacesSavedGoogle")
            && view.Items.Single(x => x.Place.Id == places[0].Id) is { IsVisited: true, Place.UserNote: "Meet at noon" },
            "All stored Google IDs recover names after restart without changing notes or visited status");
        check(view.Items.Single(x => x.Place.Id == "manual:restore").DisplayName == "Meeting point",
            "Manually entered places keep their local names and do not need Google requests");
        view.ShowSaved = false; view.ShowSaved = true;
        await view.RestoreSavedNamesAsync();
        await view.LoadAsync(trip);
        check(service.Summaries == 3 && !view.HasMissingSavedNames,
            "Switching tabs or returning to the trip reuses restored names for the app session");
        await repository.SaveAsync(other, places[0] with { UserNote = "Different trip note" });
        var secondView = Create(cache); secondView.SetOnline(true); await secondView.LoadAsync(other);
        check(service.Summaries == 3 && secondView.Items.Single().DisplayName == "Aquarium"
            && secondView.Items.Single().Place.UserNote == "Different trip note",
            "The same ID in another trip reuses provider metadata without sharing trip-specific notes");
        var json = (await db.FindAsync<SQLiteTripPlaces>($"alice:{trip.LocalTripId}")).StateJson;
        check(!json.Contains("Aquarium") && !json.Contains("Museum") && !json.Contains("Park"),
            "Restoring saved names never persists fetched Google names in SQLite");

        using (var fresh = new TripPlacesSessionCache(session))
        {
            var offline = Create(fresh); offline.SetOnline(false); await offline.LoadAsync(trip);
            check(offline.HasMissingSavedNames && service.Summaries == 3 && !offline.CanRestoreSavedNames,
                "Offline startup preserves the list and never sends name requests");
            offline.SetOnline(true); await offline.RestoreSavedNamesAsync();
            check(service.Summaries == 6 && !offline.HasMissingSavedNames,
                "Reconnecting restores missing names once in a fresh app session");
        }
        using (var fresh = new TripPlacesSessionCache(session))
        {
            service.FailOnRequest = service.Summaries + 2;
            service.Error = "demo_exhausted";
            var limited = Create(fresh); limited.SetOnline(true);
            var before = service.Summaries;
            await limited.LoadAsync(trip);
            check(service.Summaries == before + 2 && limited.HasMissingSavedNames && !limited.HasMessage && !limited.ShowBuyPremium
                && limited.Items.Single(x => x.Place.Id == places[0].Id).DisplayName == "Aquarium",
                "A quota rejection quietly stops name loading, retains restored names and shows no upsell");
            service.Error = null;
            await limited.RestoreSavedNamesAsync();
            check(service.Summaries == before + 4 && !limited.HasMissingSavedNames,
                "Automatic name restoration resumes only IDs still missing a name when called again");
        }
        using (var fresh = new TripPlacesSessionCache(session))
        {
            var cancelled = Create(fresh); cancelled.SetOnline(true);
            var delayed = new TaskCompletionSource<TripPlace?>(TaskCreationOptions.RunContinuationsAsynchronously);
            service.Pending = delayed;
            service.NextStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
            var before = service.Summaries;
            var oldLoad = cancelled.LoadAsync(trip);
            await service.NextStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));
            var newLoad = cancelled.LoadAsync(other);
            delayed.SetResult(places[0]);
            await Task.WhenAll(oldLoad, newLoad);
            check(cancelled.Destination == other.Destination && service.Summaries >= before + 1 && service.Summaries <= before + 2
                && cancelled.Items.Single().DisplayName == "Aquarium"
                && fresh.GetPlace(places[1].Id, "pl") is null,
                "Navigating to another trip cancels the old batch before any subsequent name calls");
        }
        using (var fresh = new TripPlacesSessionCache(session))
        {
            var cleared = Create(fresh); cleared.SetOnline(true);
            var delayed = new TaskCompletionSource<TripPlace?>(TaskCreationOptions.RunContinuationsAsynchronously);
            service.Pending = delayed;
            service.NextStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
            var before = service.Summaries;
            var oldLoad = cleared.LoadAsync(trip);
            await service.NextStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));
            await cleared.ClearSavedAsync();
            delayed.SetResult(places[0]);
            await oldLoad;
            check(cleared.SavedCount == 0 && service.Summaries == before + 1
                && (await repository.LoadAsync(trip)).Saved.Count == 0,
                "Clearing Saved during a name request cancels the batch and cannot recreate deleted entries");
        }
    }

    private sealed class NamesService(IReadOnlyList<TripPlace> places) : IPlaceSuggestionService
    {
        public int Searches, Summaries, FailOnRequest;
        public string? Error;
        public TaskCompletionSource<TripPlace?>? Pending;
        public TaskCompletionSource? NextStarted;
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<IReadOnlyList<TripPlace>> FindAsync(TripDTO trip, string language, IReadOnlyCollection<string> excludedIds, CancellationToken token)
        { Searches++; return Task.FromResult<IReadOnlyList<TripPlace>>([]); }
        public Task<TripPlace?> GetSummaryAsync(string placeId, string language, CancellationToken token)
        {
            token.ThrowIfCancellationRequested(); Summaries++; Started.TrySetResult(); NextStarted?.TrySetResult();
            if (Error is not null && Summaries == FailOnRequest) throw new PlacesApiException(Error);
            // Ignore cancellation deliberately: view-model guards must reject late responses too.
            if (Pending is { } pending) { Pending = null; return pending.Task; }
            return Task.FromResult<TripPlace?>(places.Single(x => x.Id == placeId) with { UserNote = "" });
        }
    }
}
