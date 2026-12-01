using Packo.Models;
using Packo.Models.DTO;
using Packo.Models.SQLite;
using Packo.Repositories.Interfaces;
using Packo.Services;
using Packo.Services.Interfaces;
using Packo.ViewModels;
using SQLite;

internal static class BatchSearchChecks
{
    public static async Task RunAsync(SQLiteAsyncConnection db, ITripPlacesRepository repository, Action<bool,string> check)
    {
        var row = new SQLiteTrip { LocalUserId = "alice", Destination = "Batch town" };
        await db.InsertAsync(row);
        var trip = new TripDTO { LocalUserId = "alice", LocalTripId = row.LocalTripId, Destination = row.Destination };
        var places = Enumerable.Range(0,25).Select(i => new TripPlace { Id = "google:Batch" + i, Name = "Place " + i }).ToArray();
        var finder = new BatchFinder(places);
        var session = new Session();
        var view = new TripPlacesViewModel(repository, finder, session, new TripPlacesSessionCache(session));
        await view.LoadAsync(trip); view.SetOnline(true);
        await view.FindCommand.ExecuteAsync(null);
        await view.FindCommand.ExecuteAsync(null);
        check(finder.Requests == 1 && view.Items.Count == 20 && (await repository.LoadAsync(trip)).Suggestions.Count == 20,
            "A batch loads up to twenty places once and repeated clicks do not consume another request");
        var selected = view.Items.Take(3).ToArray();
        foreach (var card in selected) await view.SaveCommand.ExecuteAsync(card);
        await view.FindCommand.ExecuteAsync(null);
        check(finder.Requests == 1 && view.Items.Count == 17, "Saving places filters the current batch locally");
        view.ShowSaved = true;
        await view.RemoveCommand.ExecuteAsync(view.Items.Single(x=>x.Place.Id == selected[0].Place.Id));
        view.ShowSaved = false;
        await view.FindCommand.ExecuteAsync(null);
        check(finder.Requests == 1 && view.Items.Count == 18 && view.Items.Any(x=>x.Place.Name == selected[0].Place.Name),
            "Removing a saved place from this batch restores its in-memory card without a Google call");
        await view.ClearSavedAsync();
        await view.FindCommand.ExecuteAsync(null);
        check(finder.Requests == 1 && view.Items.Count == 20, "Clearing saved places restores known cards without another search");

        await repository.SaveAsync(trip, places[0]);
        view = new TripPlacesViewModel(repository, finder, session, new TripPlacesSessionCache(session));
        await view.LoadAsync(trip); view.ShowSaved = false; view.SetOnline(true);
        await view.FindCommand.ExecuteAsync(null);
        var beforeRemoval = finder.Requests;
        view.ShowSaved = true;
        await view.RemoveCommand.ExecuteAsync(view.Items.Single());
        view.ShowSaved = false;
        await view.FindCommand.ExecuteAsync(null);
        await view.FindCommand.ExecuteAsync(null);
        check(finder.Requests == beforeRemoval + 1 && view.Items.Any(x=>x.Place.Id == places[0].Id),
            "Removing a place excluded from the original batch permits exactly one refreshed search");
        await view.AddManualAsync(new TripPlace { Id="manual:no-fetch",Name="Own place",Category="manual" });
        await view.RemoveCommand.ExecuteAsync(view.Items.Single());
        view.ShowSaved = false;
        var beforeManual = finder.Requests;
        await view.FindCommand.ExecuteAsync(null);
        check(finder.Requests == beforeManual, "Removing a manual place cannot trigger a paid discovery refresh");

        finder.Error = "demo_exhausted";
        view = new TripPlacesViewModel(repository, finder, session, new TripPlacesSessionCache(session));
        view.Activate(); await view.LoadAsync(trip); view.SetOnline(true);
        check(!view.ShowBuyPremium, "The places screen does not advertise Premium before Demo exhaustion");
        await view.FindCommand.ExecuteAsync(null);
        check(!view.ShowBuyPremium && !view.HasMessage && view.CanEdit,
            "Demo exhaustion stops discovery without a message, upsell or blocking local edits");
        session.ChangeAccount("bob");
        check(!view.ShowBuyPremium, "Switching accounts clears a previous account's upsell state");
        view.Deactivate(); session.ChangeAccount("alice");
        finder.Error = "google_rate_limited";
        view = new TripPlacesViewModel(repository, finder, session, new TripPlacesSessionCache(session));
        await view.LoadAsync(trip); view.SetOnline(true); await view.FindCommand.ExecuteAsync(null);
        check(!view.ShowBuyPremium, "A Google outage or throttle is not presented as a reason to buy Premium");
        foreach (var code in new[] { "quota_exceeded", "premium_limit", "search_daily_limit", "details_daily_limit", "request_too_soon", "google_rate_limited" })
        {
            finder.Error = code;
            view = new TripPlacesViewModel(repository, finder, session, new TripPlacesSessionCache(session));
            await view.LoadAsync(trip); view.SetOnline(true);
            var beforeLimit = finder.Requests;
            await view.FindCommand.ExecuteAsync(null);
            check(finder.Requests == beforeLimit + 1 && !view.HasMessage && !view.ShowBuyPremium && view.CanEdit,
                $"{code} stops a search quietly without retrying or changing local editability");
        }
        finder.Error = "unavailable";
        view = new TripPlacesViewModel(repository, finder, session, new TripPlacesSessionCache(session));
        await view.LoadAsync(trip); view.SetOnline(true); await view.FindCommand.ExecuteAsync(null);
        check(view.HasMessage, "An actual service failure still reports the unsuccessful user action");

        finder.Error = null; finder.Places = [];
        view = new TripPlacesViewModel(repository, finder, session, new TripPlacesSessionCache(session));
        await view.LoadAsync(trip); view.SetOnline(true);
        var beforeEmpty = finder.Requests;
        await view.FindCommand.ExecuteAsync(null); await view.FindCommand.ExecuteAsync(null);
        check(finder.Requests == beforeEmpty + 1 && view.Items.Count == 0, "An empty successful batch also suppresses repeated paid searches");
        finder.Places = places.Take(10).ToArray();
        view = new TripPlacesViewModel(repository, finder, session, new TripPlacesSessionCache(session));
        await view.LoadAsync(trip); view.SetOnline(true);
        var beforeSmall = finder.Requests;
        await view.FindCommand.ExecuteAsync(null); await view.FindCommand.ExecuteAsync(null);
        check(finder.Requests == beforeSmall + 1 && view.Items.Count == 10,
            "A ten-place response is reused too; the app does not keep requesting until it reaches twenty");
    }
    private sealed class BatchFinder(IReadOnlyList<TripPlace> places) : IPlaceSuggestionService
    {
        public IReadOnlyList<TripPlace> Places = places;
        public int Requests;
        public string? Error;
        public Task<IReadOnlyList<TripPlace>> FindAsync(TripDTO trip,string language,IReadOnlyCollection<string> excludedIds,CancellationToken token)
        {
            token.ThrowIfCancellationRequested(); Requests++;
            if (Error is not null) throw new PlacesApiException(Error);
            return Task.FromResult<IReadOnlyList<TripPlace>>(Places.Where(x=>!excludedIds.Contains(x.Id)).Take(20).ToArray());
        }
    }
}
