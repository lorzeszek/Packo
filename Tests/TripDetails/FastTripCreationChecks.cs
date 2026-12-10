using Packo.Models.DTO;
using Packo.Models.Enums;
using Packo.Models.SQLite;
using Packo.Popups;
using Packo.Repositories;
using Packo.Repositories.Interfaces;
using Packo.Repositories.Local;
using Packo.Repositories.Models;
using Packo.Repositories.Supabase;
using Packo.Services;
using Packo.Services.Interfaces;
using Packo.Services.ResponseObjects;
using Packo.ViewModels;
using SQLite;

internal static class FastTripCreationChecks
{
    public static async Task RunAsync()
    {
        var path = Path.Combine(Path.GetTempPath(), $"packo-fast-creation-{Guid.NewGuid():N}.db");
        var db = new SQLiteAsyncConnection(path);
        try
        {
            await db.CreateTableAsync<SQLiteTrip>();
            await db.CreateTableAsync<SQLitePackingItem>();
            await db.CreateTableAsync<SQLitePackingList>();
            await db.CreateTableAsync<SQLitePendingTripChange>();
            await db.CreateTableAsync<SQLitePendingPackingItemChange>();
            var session = new CreationSession();
            var service = new Service();
            var local = new LocalTripRepository(db, session);
            var remote = new PausedRemote(new SupabaseTripRepository(service));
            var repository = new SyncTripRepository(local, remote, session, db);
            var classification = new PausedClassification();
            var form = Form(repository, session, classification);
            Connectivity.Current.NetworkAccess = NetworkAccess.Internet;
            var navigationCount = Shell.Current.NavigationCount;

            await form.CreateTripCommand.ExecuteAsync(null).WaitAsync(TimeSpan.FromSeconds(5));
            var created = (TripDTO)Shell.Current.Query!["trip"];
            Check(Shell.Current.NavigationCount == navigationCount + 1
                && Shell.Current.Route == $"../{StartViewModel.Route}" && created.LocalTripId > 0
                && !session.GlobalIsBusy && !form.CreationCompletion.IsCompleted,
                "Creation opens details in one navigation while AI and cloud requests are still paused");
            Check((await local.GetTripAsync(created))?.Destination == "Warsaw"
                && await db.Table<SQLitePendingTripChange>().CountAsync() == 1,
                "The displayed trip and its pending upload are durable before the network finishes");
            await remote.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Check(classification.RouteAtStart == $"../{StartViewModel.Route}"
                && remote.RouteAtStart == $"../{StartViewModel.Route}",
                "Cover selection and upload both start only after navigating to details");

            var details = new Details(repository, session);
            await details.SelectAsync(Shell.Current.Query);
            await details.OnAppearingAsync();
            Check(details.HasTrip && details.IsDataLoaded && !details.HasLoadError
                && ReferenceEquals(details.Trip?.TripModel, created),
                "New trip details use the saved navigation data without querying the cloud trip feed");
            var coverChanged = false;
            details.Trip!.PropertyChanged += (_, e) => coverChanged |= e.PropertyName == nameof(TripViewModel.CoverImageSource);
            var anotherOwner = new TripViewModel(new TripDTO { LocalTripId = created.LocalTripId, LocalUserId = "other" });

            var edit = (await local.GetTripAsync(created))!;
            edit.Destination = "Edited destination";
            edit.AdultsCount = 4;
            var editing = repository.UpdateTripAsync(edit);
            form.Destination = "Changed form after saving";
            classification.Result.SetResult(new TripClassificationData { CoverTheme = "business_trip" });
            remote.Release.SetResult(true);
            await Task.WhenAll(editing, form.CreationCompletion).WaitAsync(TimeSpan.FromSeconds(5));

            var saved = (await local.GetTripAsync(created))!;
            Check(saved.Destination == "Edited destination" && saved.AdultsCount == 4
                && saved.CoverTheme == CoverThemeType.business_trip && edit.RemoteTripId > 0,
                "An edit made during upload keeps its changes when the optional AI cover arrives");
            Check(coverChanged && details.Trip.CoverImageSource == "business_trip.png"
                && anotherOwner.CoverImageSource == "big_city.png",
                "The late cover updates the visible trip and leaves another account's tile untouched");
            Check(service.Client.TripInsertCount == 1 && await db.Table<SQLitePendingTripChange>().CountAsync() == 0
                && service.Client.TripRows.Single().Destination == "Edited destination"
                && service.Client.TripRows.Single().CoverTheme == "business_trip",
                "Background creation uploads once, resolves the local identity and persists the final cover");

            edit.Destination = "Saved from the earlier edit form";
            edit.CoverTheme = CoverThemeType.big_city;
            await repository.UpdateTripAsync(edit);
            Check((await local.GetTripAsync(created))?.CoverTheme == CoverThemeType.business_trip
                && service.Client.TripRows.Single().CoverTheme == "business_trip"
                && service.Client.TripRows.Single().Destination == edit.Destination,
                "Saving a form opened before the AI result preserves the newly selected cover");

            service.Client.FailTripInserts = true;
            var failedClassification = new PausedClassification();
            failedClassification.Result.SetException(new IOException("AI offline"));
            var offlineForm = Form(repository, session, failedClassification);
            offlineForm.SelectedTripTypeOption = offlineForm.TripTypeOptions.Single(x => x.Value == TripType.WinterSports);
            var lastError = ConfirmPopup.LastMessage;
            await offlineForm.CreateTripCommand.ExecuteAsync(null);
            await offlineForm.CreationCompletion.WaitAsync(TimeSpan.FromSeconds(5));
            var offline = (TripDTO)Shell.Current.Query!["trip"];
            Check((await local.GetTripAsync(offline))?.CoverTheme == CoverThemeType.mountains_winter
                && await db.Table<SQLitePendingTripChange>().CountAsync() == 1 && ConfirmPopup.LastMessage == lastError,
                "AI and upload failures keep the new trip usable with a local cover and a durable retry");

            var editedOffline = offline.CopyForEditing();
            editedOffline.Destination = "Edited before retry";
            await repository.UpdateTripAsync(editedOffline);
            await repository.UpdateTripCoverAsync(offline, CoverThemeType.camping);
            service.Client.FailTripInserts = false;
            var restarted = new SyncTripRepository(local, new SupabaseTripRepository(service), session, db);
            await restarted.SyncPendingChangesAsync();
            Check(service.Client.TripRows.Single(x => x.Id != saved.RemoteTripId).Destination == "Edited before retry"
                && service.Client.TripRows.Single(x => x.Id != saved.RemoteTripId).CoverTheme == "camping"
                && await db.Table<SQLitePendingTripChange>().CountAsync() == 0,
                "Restarting uploads the latest edits and cover from a single pending creation");

            var deleted = Draft(session);
            await repository.AddTripAsync(deleted, deferRemoteSync: true);
            await repository.DeleteTripAsync(deleted);
            var coverApplied = await repository.UpdateTripCoverAsync(deleted, CoverThemeType.road_trip);
            await repository.SyncPendingChangesAsync();
            Check(await local.GetTripAsync(deleted) is null && !coverApplied
                && await db.Table<SQLitePendingTripChange>().CountAsync() == 0 && service.Client.TripInsertCount == 2,
                "Deleting before upload cancels the queued creation and late AI cannot restore it");

            var previousAccount = Draft(session);
            await repository.AddTripAsync(previousAccount, deferRemoteSync: true);
            session.LocalUserId = "new-local-account";
            session.UserId = "new-remote-account";
            Check(!await repository.UpdateTripCoverAsync(previousAccount, CoverThemeType.camping),
                "A late cover result is discarded after switching accounts");
            await repository.SyncPendingChangesAsync();
            Check(service.Client.TripInsertCount == 2 && await db.Table<SQLitePendingTripChange>().CountAsync() == 1,
                "Background synchronization never uploads the previous account's new trip");
        }
        finally
        {
            Connectivity.Current.NetworkAccess = NetworkAccess.None;
            await db.CloseAsync();
            File.Delete(path);
        }

        await CheckAtomicCreationAsync();
    }

    private static async Task CheckAtomicCreationAsync()
    {
        var path = Path.Combine(Path.GetTempPath(), $"packo-creation-rollback-{Guid.NewGuid():N}.db");
        var db = new SQLiteAsyncConnection(path);
        try
        {
            await db.CreateTableAsync<SQLiteTrip>();
            var session = new CreationSession();
            var repository = new SyncTripRepository(new LocalTripRepository(db, session), null!, session, db);
            var failed = false;
            try { await repository.AddTripAsync(Draft(session), deferRemoteSync: true); }
            catch (SQLiteException) { failed = true; }
            Check(failed && await db.Table<SQLiteTrip>().CountAsync() == 0,
                "A failed queue write rolls back the trip instead of leaving a duplicate draft on retry");
            var classification = new PausedClassification();
            var form = Form(repository, session, classification);
            var navigationCount = Shell.Current.NavigationCount;
            await form.CreateTripCommand.ExecuteAsync(null);
            Check(Shell.Current.NavigationCount == navigationCount && !session.GlobalIsBusy
                && ConfirmPopup.LastMessage == "SaveTripError" && classification.RouteAtStart is null,
                "A local save failure stays on the form, reports the error and starts no network requests");
        }
        finally
        {
            await db.CloseAsync();
            File.Delete(path);
        }
    }

    private static TripDTO Draft(CreationSession session) => new()
    {
        LocalUserId = session.LocalUserId, RemoteUserId = session.UserId, Destination = "Warsaw",
        StartDate = DateTime.Today.AddDays(1), EndDate = DateTime.Today.AddDays(3)
    };

    private static TripSetupViewModel Form(ITripRepository repository, CreationSession session, PausedClassification classification)
        => new(null!, null!, session, null!, repository, null!, classification)
        {
            Destination = "Warsaw", StartDate = DateTime.Today.AddDays(1), EndDate = DateTime.Today.AddDays(3)
        };

    private static void Check(bool passed, string message)
    {
        if (!passed) throw new Exception(message);
        Console.WriteLine("PASS: " + message);
    }

    private sealed class Details(ITripRepository repository, CreationSession session)
        : StartViewModel(null!, null!, session, null!, repository, null!, new Preload { Fail = true })
    {
        public Task SelectAsync(IDictionary<string, object> query) => OnNavigatedToAsync(query);
    }

    private sealed class CreationSession : ISessionService
    {
        public string LocalUserId { get; set; } = "fast-local";
        public string UserId { get; set; } = "fast-remote";
        public bool IsAuthenticated => true;
        public bool GlobalIsBusy { get; set; }
    }

    private sealed class Service : ISupabaseService { public AuthClient Client { get; } = new(); }

    private sealed class PausedClassification : ITripClassificationService
    {
        public TaskCompletionSource<TripClassificationData> Result { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public string? RouteAtStart { get; private set; }
        public Task<TripClassificationData> ClassifyTripAsync(string destination, DateTime start, DateTime end, List<string> transports)
        {
            RouteAtStart = Shell.Current.Route;
            return Result.Task;
        }
    }

    private sealed class PausedRemote(SupabaseTripRepository remote) : ITripRepository
    {
        public TaskCompletionSource<bool> Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<bool> Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public string? RouteAtStart { get; private set; }
        public event Action<TripDTO, string>? TripChanged { add { } remove { } }
        public async Task<int> AddTripAsync(TripDTO trip, bool deferRemoteSync = false)
        {
            RouteAtStart = Shell.Current.Route;
            Started.TrySetResult(true);
            await Release.Task;
            return await remote.AddTripAsync(trip);
        }
        public Task UpdateTripAsync(TripDTO trip, bool deferRemoteSync = false) => remote.UpdateTripAsync(trip);
        public Task DeleteTripAsync(TripDTO trip) => remote.DeleteTripAsync(trip);
    }
}
