using Packo.Helpers;
using Packo.Models.DTO;
using Packo.Models.SQLite;
using Packo.Popups;
using Packo.Repositories;
using Packo.Repositories.Local;
using Packo.Repositories.Models;
using Packo.Services.Interfaces;
using Packo.ViewModels;
using SQLite;

internal static class TripPlanLimitChecks
{
    public static async Task RunAsync()
    {
        var path = Path.Combine(Path.GetTempPath(), $"packo-trip-limit-{Guid.NewGuid():N}.db");
        var db = new SQLiteAsyncConnection(path);
        var session = new LimitSession();
        var premium = false;
        var repository = new SyncTripRepository(new LocalTripRepository(db, session), null!, session, db, () => premium);
        Connectivity.Current.NetworkAccess = NetworkAccess.None;
        try
        {
            await db.CreateTableAsync<SQLiteTrip>();
            await db.CreateTableAsync<SQLitePendingTripChange>();
            var trips = Enumerable.Range(0, 3).Select(_ => Future()).ToArray();
            foreach (var trip in trips) await repository.AddTripAsync(trip, deferRemoteSync: true);
            Check(!await repository.CanCreateActiveTripAsync(), "Three current or future guest trips fill the free plan");
            await Blocked(() => repository.AddTripAsync(Future(), deferRemoteSync: true));
            Check(await db.Table<SQLiteTrip>().CountAsync() == 3 && await db.Table<SQLitePendingTripChange>().CountAsync() == 3,
                "A blocked fourth trip writes neither a local trip nor an upload job");

            var past = Future(); past.StartDate = DateTime.Today.AddDays(-5); past.EndDate = DateTime.Today.AddDays(-3);
            for (var index = 0; index < 6; index++)
            {
                var archived = past.CopyForEditing(); archived.LocalTripId = 0;
                await repository.AddTripAsync(archived, deferRemoteSync: true);
                past = archived;
            }
            Check(await db.Table<SQLiteTrip>().CountAsync() == 9, "Completed trips have no numeric plan limit");
            var reactivated = past.CopyForEditing();
            reactivated.StartDate = DateTime.Today.AddDays(1); reactivated.EndDate = DateTime.Today.AddDays(2);
            await Blocked(() => repository.UpdateTripAsync(reactivated, deferRemoteSync: true));
            Check((await db.FindAsync<SQLiteTrip>(past.LocalTripId)).EndDate == past.EndDate,
                "Moving an archived trip into the future cannot bypass the limit or change its saved dates");
            trips[0].Destination = "Edited at the limit";
            await repository.UpdateTripAsync(trips[0], deferRemoteSync: true);
            Check((await db.FindAsync<SQLiteTrip>(trips[0].LocalTripId)).Destination == trips[0].Destination,
                "Existing active trips remain editable at the limit");

            trips[0].StartDate = DateTime.Today.AddDays(-3); trips[0].EndDate = DateTime.Today.AddDays(-1);
            await repository.UpdateTripAsync(trips[0], deferRemoteSync: true);
            Check(await repository.CanCreateActiveTripAsync(), "A completed trip frees an active-trip slot");
            await repository.AddTripAsync(Future(), deferRemoteSync: false);

            ConfirmPopup.Confirm = () => Task.FromResult(false);
            var form = new TripSetupViewModel(null!, null!, session, null!, repository, null!, null!)
            { Destination = "Blocked", StartDate = DateTime.Today.AddDays(1), EndDate = DateTime.Today.AddDays(2) };
            var navigationBefore = Shell.Current.NavigationCount;
            await form.CreateTripCommand.ExecuteAsync(null);
            Check(ConfirmPopup.ConfirmationMessage == "TripLimitReachedMessage" && !session.GlobalIsBusy
                && Shell.Current.NavigationCount == navigationBefore,
                "A full plan shows a Premium explanation and leaves the unsaved form open");
            ConfirmPopup.Confirm = () => Task.FromResult(true);
            await form.CreateTripCommand.ExecuteAsync(null);
            Check(Shell.Current.Route == "Premium", "The trip-limit action opens Premium");

            session.LocalUserId = "other";
            Check(await repository.CanCreateActiveTripAsync(), "Another account has an independent active-trip allowance");
            for (var index = 0; index < 2; index++) await repository.AddTripAsync(Future(), deferRemoteSync: true);
            var simultaneous = await Task.WhenAll(TryAdd(), TryAdd());
            Check(simultaneous.Count(added => added) == 1,
                "Two simultaneous creations cannot both take the final free slot");

            premium = true;
            var extra = Future(); await repository.AddTripAsync(extra, deferRemoteSync: true);
            await repository.AddTripAsync(Future(), deferRemoteSync: true);
            Check(await repository.CanCreateActiveTripAsync(), "Premium permits more than three active trips");
            premium = false;
            extra.Destination = "Kept after downgrade";
            await repository.UpdateTripAsync(extra, deferRemoteSync: true);
            await Blocked(() => repository.AddTripAsync(Future(), deferRemoteSync: true));
            Check((await db.Table<SQLiteTrip>().Where(row => row.LocalUserId == "other").ToListAsync()).Count == 5,
                "Losing Premium preserves all existing trips and editing while preventing additional active trips");

            var now = new DateTimeOffset(2026, 12, 14, 12, 0, 0, TimeSpan.Zero);
            var zoned = Future(); zoned.TimeZoneId = "Pacific/Kiritimati";
            zoned.EndDate = new DateTime(2026, 12, 15, 1, 0, 0);
            Check(!TripPlanLimits.UsesActiveSlot(zoned, now), "Trip limits use the trip's time zone when its end time passes");
            zoned.EndDate = null;
            Check(TripPlanLimits.UsesActiveSlot(zoned, now), "Removing dates cannot free an active slot");
            zoned.IsInTrash = true;
            Check(!TripPlanLimits.UsesActiveSlot(zoned, now), "Deleted trips do not consume active slots");
        }
        finally
        {
            ConfirmPopup.Confirm = () => Task.FromResult(false);
            await db.CloseAsync();
            File.Delete(path);
        }

        TripDTO Future() => new()
        {
            LocalUserId = session.LocalUserId, Destination = "Next trip",
            StartDate = DateTime.Today.AddDays(1), EndDate = DateTime.Today.AddDays(2)
        };
        async Task<bool> TryAdd()
        {
            try { await repository.AddTripAsync(Future(), deferRemoteSync: true); return true; }
            catch (TripLimitReachedException) { return false; }
        }
    }

    private static async Task Blocked(Func<Task> action)
    {
        try { await action(); }
        catch (TripLimitReachedException) { return; }
        throw new Exception("Expected the active-trip limit to reject the save");
    }
    private static void Check(bool success, string message)
    {
        if (!success) throw new Exception(message);
        Console.WriteLine("PASS: " + message);
    }
    private sealed class LimitSession : ISessionService
    {
        public string LocalUserId { get; set; } = "guest";
        public bool IsAuthenticated => false;
        public bool GlobalIsBusy { get; set; }
    }
}
