using System.ComponentModel;
using Packo.Models.DTO;
using Packo.Models.Enums;
using Packo.Models.SQLite;
using Packo.Popups;
using Packo.Repositories;
using Packo.Repositories.Interfaces;
using Packo.Repositories.Local;
using Packo.Repositories.Models;
using Packo.Services;
using Packo.Services.Interfaces;
using Packo.ViewModels;
using SQLite;

internal static class FastTripEditChecks
{
    public static async Task RunAsync()
    {
        var path = Path.Combine(Path.GetTempPath(), $"packo-fast-edit-{Guid.NewGuid():N}.db");
        var db = new SQLiteAsyncConnection(path);
        try
        {
            await db.CreateTableAsync<SQLiteTrip>();
            await db.CreateTableAsync<SQLitePackingItem>();
            await db.CreateTableAsync<SQLitePackingList>();
            await db.CreateTableAsync<SQLitePendingTripChange>();
            await db.CreateTableAsync<SQLitePendingPackingItemChange>();
            var session = new EditSession();
            var local = new LocalTripRepository(db, session);
            var original = Draft(session);
            original.TimeZoneId = "Asia/Tokyo";
            original.RemoteTripId = 51;
            original.LocalTripId = await local.AddTripAsync(original);
            var remote = new PausedRemote(original.CopyForEditing());
            var repository = new SyncTripRepository(local, remote, session, db);
            var preload = new TripListPreloadService(repository, new NoPlaceNamesPreloadService());
            Connectivity.Current.NetworkAccess = NetworkAccess.Internet;
            var list = new TripListViewModel(null!, null!, session, null!, repository, null!, preload, new Weather());
            await list.OnAppearingAsync();
            var tile = list.Trips.Single();
            tile.HasReminders = true;
            var details = new Details(repository, session, preload);
            await details.SelectAsync(tile.TripModel);
            await details.OnAppearingAsync();
            var detailsTile = details.Trip;
            var displayedCover = details.TripCoverImageSource;
            details.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(StartViewModel.TripCoverImageSource))
                    displayedCover = details.TripCoverImageSource;
            };
            await list.OnNavigatedFromAsync(new Dictionary<string, object>());
            var feedsBeforeSave = remote.FeedCalls;
            var listStartedLoading = false;
            list.PropertyChanged += (_, e) => listStartedLoading |= e.PropertyName == nameof(list.IsLoading) && list.IsLoading;
            await details.EditTripCommand.ExecuteAsync(null);
            var edit = Form(repository, session, (TripDTO)Shell.Current.Query!["editTrip"]);
            edit.Destination = "First edit";
            edit.SelectedTripTypeOption = edit.TripTypeOptions.Single(option => option.Value == TripType.WinterSports);
            edit.StartDate = DateTime.Today.AddDays(-2);
            edit.EndDate = DateTime.Today.AddDays(-1);
            edit.AdultsCount = 3;
            await edit.CreateTripCommand.ExecuteAsync(null).WaitAsync(TimeSpan.FromSeconds(5));
            await remote.UpdateStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Check(Shell.Current.Route == ".." && !edit.EditCompletion.IsCompleted && session.BusyCount == 0
                && (await local.GetTripAsync(original))?.Destination == "First edit"
                && await db.Table<SQLitePendingTripChange>().CountAsync() == 1,
                "Save commits the edit and retry before returning, without a loading popup or waiting for the server");
            await details.OnAppearingAsync().WaitAsync(TimeSpan.FromSeconds(5));
            Check(displayedCover == "winter_sports.jpg" && ReferenceEquals(details.Trip, detailsTile)
                && !edit.EditCompletion.IsCompleted,
                "Editing the type from details and returning refreshes the bound cover before the cloud save finishes");
            await list.OnAppearingAsync().WaitAsync(TimeSpan.FromSeconds(5));
            Check(!listStartedLoading && remote.FeedCalls == feedsBeforeSave
                && ReferenceEquals(list.Trips.Single(), tile) && tile.Destination == "First edit"
                && tile.HasReminders && tile.PackingSummary == "2 / 5" && tile.IsCompleted
                && list.TripGroups.Single().Status == TripStatus.Completed
                && ReferenceEquals(details.Trip, detailsTile) && details.TripDestination == "First edit"
                && details.Trip!.TripModel.AdultsCount == 3 && !details.IsLoadingTrip,
                "Returning to details and Trips updates the existing cards, completed group and summary without reloading the feed");

            var secondEdit = Form(repository, session, tile.TripModel);
            secondEdit.Destination = "Latest edit";
            secondEdit.SelectedTripTypeOption = secondEdit.TripTypeOptions.Single(option => option.Value == TripType.Wellness);
            await secondEdit.CreateTripCommand.ExecuteAsync(null).WaitAsync(TimeSpan.FromSeconds(5));
            await details.OnAppearingAsync();
            Check(displayedCover == "wellness_retreat.jpg" && ReferenceEquals(details.Trip, detailsTile),
                "A second type edit refreshes the same details image without replacing its view model");
            Check(!secondEdit.EditCompletion.IsCompleted && (await local.GetTripAsync(original))?.Destination == "Latest edit",
                "Another save finishes locally while an earlier upload is still paused");
            var acknowledged = new TaskCompletionSource<TripDTO>(TaskCreationOptions.RunContinuationsAsynchronously);
            repository.TripChanged += (trip, operation) => acknowledged.TrySetResult(trip);
            remote.EmitUpdate(original);
            Check((await acknowledged.Task.WaitAsync(TimeSpan.FromSeconds(5))).Destination == "Latest edit"
                && tile.Destination == "Latest edit",
                "An older realtime acknowledgement cannot replace a newer pending local edit");
            remote.ReleaseUpdate.SetResult(true);
            await Task.WhenAll(edit.EditCompletion, secondEdit.EditCompletion).WaitAsync(TimeSpan.FromSeconds(5));
            await list.OnAppearingAsync();
            Check(remote.Row.Destination == "Latest edit" && remote.UpdateCalls == 2
                && (await local.GetTripAsync(original))?.Destination == "Latest edit"
                && await db.Table<SQLitePendingTripChange>().CountAsync() == 0
                && !listStartedLoading && remote.FeedCalls == feedsBeforeSave,
                "Finishing an older upload sends the newer snapshot and leaves the Trips list visible");

            var beforeTypeOnlyEdit = details.Trip!.TripModel.CopyForEditing();
            var typeOnlyEdit = Form(repository, session, details.Trip.TripModel);
            typeOnlyEdit.SelectedTripTypeOption = typeOnlyEdit.TripTypeOptions.Single(option => option.Value == TripType.Family);
            await typeOnlyEdit.CreateTripCommand.ExecuteAsync(null).WaitAsync(TimeSpan.FromSeconds(5));
            await details.OnAppearingAsync();
            Check(displayedCover == "family_trip.jpg" && ReferenceEquals(details.Trip, detailsTile)
                && details.Trip!.TripModel.TripType == TripType.Family
                && details.TripDestination == beforeTypeOnlyEdit.Destination
                && details.Trip.TripModel.StartDate == beforeTypeOnlyEdit.StartDate
                && details.Trip.TripModel.EndDate == beforeTypeOnlyEdit.EndDate,
                "Changing only the trip type, saving and returning refreshes the cover without changing dates or destination");
            await typeOnlyEdit.EditCompletion;

            // A late server echo used to replace the saved clock times after the queue drained.
            for (var pass = 0; pass < 3; pass++)
            {
                var reopened = Form(repository, session, tile.TripModel);
                Check(reopened.StartDateTime == edit.StartDateTime && reopened.EndDateTime == edit.EndDateTime,
                    "Reopening the trip editor restores the same start and end times");
                await reopened.CreateTripCommand.ExecuteAsync(null);
                await reopened.EditCompletion;
                var echo = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                void OnEcho(TripDTO trip, string operation) => echo.TrySetResult(true);
                repository.TripChanged += OnEcho;
                remote.EmitUpdate(remote.Row);
                await echo.Task.WaitAsync(TimeSpan.FromSeconds(5));
                repository.TripChanged -= OnEcho;
                await details.OnAppearingAsync();
                await list.OnAppearingAsync();
                var cached = (await preload.GetTripsAsync()).Single().Trip;
                var persisted = (await local.GetTripAsync(original))!;
                Check(new[] { tile.TripModel, details.Trip!.TripModel, cached, persisted, remote.Row }
                    .All(trip => trip.StartDate == edit.StartDateTime && trip.EndDate == edit.EndDateTime
                        && trip.TimeZoneId == "Asia/Tokyo") && !listStartedLoading,
                    "Saving an unchanged editor through real HTTP and Realtime responses never shifts either trip time");
            }

            remote.FailUpdates = true;
            var offlineEdit = Form(repository, session, tile.TripModel);
            offlineEdit.Destination = "Saved despite network failure";
            await offlineEdit.CreateTripCommand.ExecuteAsync(null);
            await offlineEdit.EditCompletion;
            var restarted = new SyncTripRepository(local, remote, session, db);
            var afterRestart = await restarted.GetActiveTripsWithStatsAsync();
            Check(afterRestart.Single().Trip.Destination == offlineEdit.Destination
                && (await local.GetTripAsync(original))?.Destination == offlineEdit.Destination
                && await db.Table<SQLitePendingTripChange>().CountAsync() == 1,
                "A failed background update survives restart and a stale cloud list cannot overwrite the saved edit");
            remote.FailUpdates = false;
            await restarted.SyncPendingChangesAsync();
            Check(remote.Row.Destination == offlineEdit.Destination && await db.Table<SQLitePendingTripChange>().CountAsync() == 0,
                "Restart retries the saved edit successfully");

            remote.PauseFeed = true;
            var inFlight = preload.GetTripsAsync(forceRefresh: true);
            await remote.FeedStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var duringFeed = Form(repository, session, tile.TripModel);
            duringFeed.Destination = "Saved while feed was loading";
            await duringFeed.CreateTripCommand.ExecuteAsync(null);
            await duringFeed.EditCompletion;
            remote.ReleaseFeed.SetResult(true);
            Check((await inFlight.WaitAsync(TimeSpan.FromSeconds(5))).Single().Trip.Destination == duringFeed.Destination
                && (await local.GetTripAsync(original))?.Destination == duringFeed.Destination,
                "An in-flight list request cannot restore old metadata even after the newer edit has finished uploading");

            var pendingCreation = Draft(session);
            pendingCreation.Destination = "Created trip";
            pendingCreation.RemoteUserId = null!; // A guest draft attached to the signed-in account.
            await repository.AddTripAsync(pendingCreation, deferRemoteSync: true);
            var creationUpload = repository.SyncPendingChangesAsync();
            await remote.AddStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var editDuringCreation = Form(repository, session, pendingCreation);
            editDuringCreation.Destination = "Edited during creation";
            await editDuringCreation.CreateTripCommand.ExecuteAsync(null).WaitAsync(TimeSpan.FromSeconds(5));
            remote.ReleaseAdd.SetResult(true);
            await Task.WhenAll(creationUpload, editDuringCreation.EditCompletion).WaitAsync(TimeSpan.FromSeconds(5));
            var created = (await local.GetTripAsync(pendingCreation))!;
            Check(created.RemoteTripId == 88 && created.Destination == "Edited during creation"
                && created.RemoteUserId == session.UserId
                && remote.Row.Destination == created.Destination && remote.AddCalls == 1
                && await db.Table<SQLitePendingTripChange>().CountAsync() == 0,
                "Editing during creation preserves the latest fields, assigns the server identity and uploads only one new trip");
        }
        finally
        {
            Connectivity.Current.NetworkAccess = NetworkAccess.None;
            await db.CloseAsync();
            File.Delete(path);
        }
        await CheckAtomicFailureAsync();
    }

    private static async Task CheckAtomicFailureAsync()
    {
        var path = Path.Combine(Path.GetTempPath(), $"packo-edit-rollback-{Guid.NewGuid():N}.db");
        var db = new SQLiteAsyncConnection(path);
        try
        {
            await db.CreateTableAsync<SQLiteTrip>();
            var session = new EditSession();
            var local = new LocalTripRepository(db, session);
            var original = Draft(session);
            original.LocalTripId = await local.AddTripAsync(original);
            var repository = new SyncTripRepository(local, null!, session, db);
            var form = Form(repository, session, original);
            form.Destination = "Must roll back";
            var navigations = Shell.Current.NavigationCount;
            await form.CreateTripCommand.ExecuteAsync(null);
            Check(Shell.Current.NavigationCount == navigations && session.BusyCount == 0
                && ConfirmPopup.LastMessage == "SaveTripError"
                && (await local.GetTripAsync(original))?.Destination == original.Destination,
                "A failed retry-queue write rolls back the edit, reports the error and keeps the editor open");
        }
        finally
        {
            await db.CloseAsync();
            File.Delete(path);
        }
    }

    private static TripDTO Draft(EditSession session) => new()
    {
        LocalUserId = session.LocalUserId, RemoteUserId = session.UserId,
        Destination = "Original", StartDate = DateTime.Today.AddDays(1), EndDate = DateTime.Today.AddDays(3)
    };

    private static TripSetupViewModel Form(ITripRepository repository, EditSession session, TripDTO trip)
    {
        var form = new TripSetupViewModel(null!, null!, session, null!, repository, null!, null!);
        form.ApplyQueryAttributes(new Dictionary<string, object> { ["editTrip"] = trip });
        return form;
    }

    private static void Check(bool passed, string message)
    {
        if (!passed) throw new Exception(message);
        Console.WriteLine("PASS: " + message);
    }

    private sealed class Details(ITripRepository repository, EditSession session, ITripListPreloadService preload)
        : StartViewModel(null!, null!, session, null!, repository, null!, preload)
    {
        public Task SelectAsync(TripDTO trip) => OnNavigatedToAsync(new Dictionary<string, object> { ["trip"] = trip });
    }

    private sealed class EditSession : ISessionService, INotifyPropertyChanged
    {
        public string LocalUserId => "fast-edit-local";
        public string UserId => "fast-edit-remote";
        public bool IsAuthenticated => true;
        public int BusyCount { get; private set; }
        public event PropertyChangedEventHandler? PropertyChanged;
        public bool GlobalIsBusy
        {
            get => false;
            set { if (value) BusyCount++; PropertyChanged?.Invoke(this, new(nameof(GlobalIsBusy))); }
        }
    }
    private sealed class Weather : IWeatherPreloadService { public void Invalidate() { } }

    private sealed class PausedRemote(TripDTO row) : ITripRepository
    {
        public TripDTO Row { get; private set; } = row;
        public TaskCompletionSource<bool> UpdateStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<bool> ReleaseUpdate { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<bool> FeedStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<bool> ReleaseFeed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<bool> AddStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<bool> ReleaseAdd { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int UpdateCalls { get; private set; }
        public int FeedCalls { get; private set; }
        public int AddCalls { get; private set; }
        public bool PauseFeed { get; set; }
        public bool FailUpdates { get; set; }
        public event Action<TripDTO, string>? TripChanged;
        public void EmitUpdate(TripDTO trip) => TripChanged?.Invoke(TripTimestampChecks.RealtimeSnapshot(trip), "UPDATE");
        public async Task<IReadOnlyList<TripWithStats>> GetActiveTripsWithStatsAsync()
        {
            FeedCalls++;
            var snapshot = TripTimestampChecks.RestSnapshot(Row);
            if (PauseFeed) { FeedStarted.TrySetResult(true); await ReleaseFeed.Task; }
            return [new(snapshot, "2 / 5")];
        }
        public async Task UpdateTripAsync(TripDTO trip, bool deferRemoteSync = false)
        {
            UpdateCalls++;
            if (UpdateCalls == 1) { UpdateStarted.SetResult(true); await ReleaseUpdate.Task; }
            if (FailUpdates) throw new IOException("No connection");
            Row = await TripTimestampTransportChecks.SaveThroughHttpAsync(trip);
        }
        public async Task<int> AddTripAsync(TripDTO trip, bool deferRemoteSync = false)
        {
            AddCalls++;
            AddStarted.TrySetResult(true);
            await ReleaseAdd.Task;
            Row = trip.CopyForEditing();
            Row.RemoteTripId = 88;
            return 88;
        }
        public Task DeleteTripAsync(TripDTO trip) => Task.CompletedTask;
    }
}
