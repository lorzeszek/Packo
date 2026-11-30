using System.Text.Json;
using Packo.Models;
using Packo.Models.DTO;
using Packo.Models.SQLite;
using Packo.Repositories.Interfaces;
using Packo.Services;
using Packo.Services.Interfaces;
using Packo.ViewModels;
using SQLite;

internal static class SessionUiChecks
{
    public static async Task RunAsync(SQLiteAsyncConnection db, ITripPlacesRepository repository, Action<bool, string> check)
    {
        var first = new SQLiteTrip { LocalUserId = "alice", Destination = "Session A" };
        var second = new SQLiteTrip { LocalUserId = "alice", Destination = "Session B" };
        await db.InsertAsync(first); await db.InsertAsync(second);
        var trip = new TripDTO { LocalUserId = "alice", LocalTripId = first.LocalTripId, Destination = first.Destination };
        var other = new TripDTO { LocalUserId = "alice", LocalTripId = second.LocalTripId, Destination = second.Destination };
        var session = new Session();
        using var cache = new TripPlacesSessionCache(session);
        var finder = new SessionFinder();
        TripPlacesViewModel Create(TripPlacesSessionCache shared) => new(repository, finder, session, shared);
        var view = Create(cache);
        await view.LoadAsync(trip); view.SetOnline(true);
        await view.FindCommand.ExecuteAsync(null);
        check(view.SuggestionsTabLabel == "Propozycje · 3", "The Suggestions counter counts visible, unsaved results");
        var staleCard = view.Items[0];
        await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => view.SaveCommand.ExecuteAsync(staleCard)));
        await view.SaveCommand.ExecuteAsync(staleCard);
        check(view.SavedCount == 1 && !view.SaveCommand.CanExecute(staleCard)
            && view.Items.All(x => x.Place.Id != staleCard.Place.Id) && view.SuggestionsTabLabel == "Propozycje · 2",
            "Rapid and queued Save taps are idempotent and remove the saved suggestion");
        await view.SaveCommand.ExecuteAsync(view.Items[0]);
        view.ShowSaved = true;
        await view.VisitCommand.ExecuteAsync(view.Items.Single(x => x.Place.Id == staleCard.Place.Id));
        check(view.Items[0].IsVisited == false && view.Items[^1].IsVisited,
            "Marking a place visited moves it below unvisited places by default");
        view.Sort = SavedPlacesSort.VisitedFirst;
        check(view.Items[0].IsVisited, "Saved places can be sorted with visited places first");
        view.ShowSaved = false;
        var museum = view.Items.Single();
        await view.SaveCommand.ExecuteAsync(museum);
        view.ShowSaved = true;
        view.Sort = SavedPlacesSort.NameAscending;
        check(view.Items.Select(x => x.DisplayName).SequenceEqual(["Aquarium", "Museum", "Zebra park"]),
            "A–Z sorting orders names independently inside unvisited and visited groups");
        view.Sort = SavedPlacesSort.NameDescending;
        check(view.Items.Select(x => x.DisplayName).SequenceEqual(["Museum", "Aquarium", "Zebra park"]),
            "Z–A sorting keeps visited places below the alphabetized unvisited group");
        await view.VisitCommand.ExecuteAsync(view.Items.Single(x => x.DisplayName == "Aquarium"));
        check(view.Items.Select(x => x.DisplayName).SequenceEqual(["Museum", "Zebra park", "Aquarium"]),
            "Marking a place visited under Z–A moves it into the separately sorted visited group");
        view.Sort = SavedPlacesSort.NameAscending;
        check(view.Items.Select(x => x.DisplayName).SequenceEqual(["Museum", "Aquarium", "Zebra park"]),
            "A–Z sorts more than one visited place independently from the unvisited group");
        await view.VisitCommand.ExecuteAsync(view.Items.Single(x => x.DisplayName == "Aquarium"));
        check(view.Items.Select(x => x.DisplayName).SequenceEqual(["Aquarium", "Museum", "Zebra park"]),
            "Unmarking visited restores the place to its alphabetical position among unvisited places");
        await view.RemoveCommand.ExecuteAsync(view.Items.Single(x => x.Place.Id == museum.Place.Id));
        var noted = view.Items.Single(x => x.Place.Id == staleCard.Place.Id).Place;
        await view.EditSavedPlaceAsync(noted with { UserLabel = "Old note title", UserNote = "Meet at the entrance" });
        var noteCard = view.Items.Single(x => x.Place.Id == staleCard.Place.Id);
        check(noteCard.DisplayName == "Zebra park" && noteCard.HasNote && noteCard.Place.UserNote == "Meet at the entrance",
            "Editing a note retains the actual place name, including when an old note label exists");
        view.Sort = SavedPlacesSort.NameDescending;
        view.ShowSaved = false; view.Deactivate();

        var otherView = Create(cache);
        await otherView.LoadAsync(other); otherView.SetOnline(true);
        await otherView.FindCommand.ExecuteAsync(null); otherView.Deactivate();
        var returned = Create(cache);
        await returned.LoadAsync(trip); returned.SetOnline(true);
        await returned.FindCommand.ExecuteAsync(null);
        check(finder.Requests == 2 && returned.Items.Single().DisplayName == "Museum"
            && returned.SuggestionsTabLabel == "Propozycje · 1",
            "Returning from another trip restores its previous search without another Google request");
        returned.ShowSaved = true;
        check(returned.Sort == SavedPlacesSort.NameDescending && returned.Items[0].DisplayName == "Aquarium",
            "Session restore retains the chosen sort and fetched saved-place names");
        returned.ShowSaved = false;
        await returned.LoadAsync(other); await returned.LoadAsync(trip);
        check(returned.Items.Count == 1 && finder.Requests == 2, "Reusing the same page across trips also restores its batch");
        returned.Deactivate(); returned.SetOnline(false);
        var offline = Create(cache); offline.SetOnline(false); await offline.LoadAsync(trip);
        check(offline.Items.Single().DisplayName == "Museum" && !offline.CanFind,
            "Already loaded session results remain readable offline without allowing paid actions");
        using (var afterRestart = new TripPlacesSessionCache(session))
        {
            var restarted = Create(afterRestart); await restarted.LoadAsync(trip); restarted.ShowSaved = false;
            check(restarted.Items.Count == 0 && restarted.SavedCount == 2,
                "An app restart clears fetched Google suggestions and retains the durable Saved list");
        }
        var json = (await db.FindAsync<SQLiteTripPlaces>($"alice:{trip.LocalTripId}")).StateJson;
        check(!json.Contains("Zebra park") && !json.Contains("Aquarium") && !json.Contains("Museum"),
            "Session caching never writes fetched Google names to SQLite");
        session.ChangeAccount("bob"); session.ChangeAccount("alice");
        var signedBackIn = Create(cache); await signedBackIn.LoadAsync(trip); signedBackIn.ShowSaved = false;
        check(signedBackIn.Items.Count == 0 && signedBackIn.SavedCount == 2,
            "Changing accounts clears the session cache even while places pages are inactive");
        await offline.LoadAsync(trip); offline.ShowSaved = false;
        check(offline.Items.Count == 0, "An inactive old page cannot restore a cleared cache after signing back in");

        var duplicate = new SavedTripPlace(new TripPlace { Id = "manual:legacy-duplicate", Name = "Legacy" });
        await db.InsertOrReplaceAsync(new SQLiteTripPlaces { Key = $"alice:{other.LocalTripId}", LocalUserId = "alice",
            LocalTripId = other.LocalTripId, StateJson = JsonSerializer.Serialize(new TripPlacesState("", [], [duplicate, duplicate])) });
        var repaired = await repository.LoadAsync(other);
        check(repaired.Saved.Count == 1 && (await repository.SaveAsync(other, duplicate.Place)).Saved.Count == 1,
            "Legacy duplicate saved entries are repaired before display and subsequent writes");
    }

    private sealed class SessionFinder : IPlaceSuggestionService
    {
        public int Requests;
        public Task<IReadOnlyList<TripPlace>> FindAsync(TripDTO trip, string language, IReadOnlyCollection<string> excludedIds, CancellationToken token)
        {
            Requests++;
            return Task.FromResult<IReadOnlyList<TripPlace>>(new[] { "Zebra park", "Aquarium", "Museum" }
                .Select((name, i) => new TripPlace { Id = $"google:Session{trip.LocalTripId}_{i}", Name = name })
                .Where(x => !excludedIds.Contains(x.Id)).ToArray());
        }
    }
}
