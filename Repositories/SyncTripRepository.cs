using CommunityToolkit.Mvvm.Messaging;
using Packo.Models.DTO;
using Packo.Models.Enums;
using Packo.Models.SQLite;
using Packo.Repositories.Interfaces;
using Packo.Repositories.Models;
using Packo.Services.Interfaces;
using SQLite;
using System.Text.Json;
using Packo.Helpers;

namespace Packo.Repositories
{
    public class SyncTripRepository : ITripRepository
    {
        private readonly ITripRepository _local;
        private readonly ITripRepository _remote;
        private readonly SQLiteAsyncConnection _pendingDb;
        private readonly ISessionService _sessionService;
        private readonly Func<bool> _hasPremium;
        private readonly SemaphoreSlim _pendingSyncGate = new(1, 1);

        public event Action<TripDTO, string>? TripChanged;

        public SyncTripRepository(ITripRepository local, ITripRepository remote, ISessionService sessionService, SQLiteAsyncConnection pendingDb,
            Func<bool>? hasPremium = null)
        {
            _local = local;
            _remote = remote;
            _sessionService = sessionService;
            _pendingDb = pendingDb;
            _hasPremium = hasPremium ?? (() => false);
            if (_remote is not null)
                _remote.TripChanged += OnRemoteTripChanged;
        }

        private async void OnRemoteTripChanged(TripDTO trip, string operation)
        {
            try
            {
                var account = _sessionService.UserId;
                var localUserId = _sessionService.LocalUserId;
                var knownTrip = false;
                if (operation == "UPDATE")
                {
                    // A realtime acknowledgement can arrive after a newer local save.
                    await _pendingDb.RunInTransactionAsync(db =>
                    {
                        var current = db.Table<SQLiteTrip>().FirstOrDefault(x =>
                            x.LocalUserId == localUserId && x.RemoteTripId == trip.RemoteTripId);
                        if (current is null)
                            return;
                        knownTrip = true;
                        var pending = db.Table<SQLitePendingTripChange>().Where(x => x.LocalUserId == localUserId).ToList();
                        if (!current.IsJoinedTrip && pending.Any(x => JsonSerializer.Deserialize<TripDTO>(x.TripJson)?.LocalTripId == current.LocalTripId))
                            trip = Local.LocalTripRepository.ToTrip(current);
                        else
                        {
                            trip.LocalTripId = current.LocalTripId;
                            trip.LocalUserId = current.LocalUserId;
                            trip.IsJoinedTrip = current.IsJoinedTrip;
                            trip.Participants = Local.LocalTripRepository.ToTrip(current).Participants;
                        }
                    });
                }
                if (_sessionService.UserId == account && _sessionService.LocalUserId == localUserId)
                {
                    if (knownTrip && !trip.IsInTrash)
                        WeakReferenceMessenger.Default.Send(new Packo.Messages.TripUpdatedMessage(trip.CopyForEditing()));
                    TripChanged?.Invoke(trip, operation);
                }
            }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"Trip realtime update skipped: {ex}"); }
        }

        // Wyłączenie subskrypcji Realtime
        public async Task UnsubscribeFromTripChangesAsync()
        {
            if (_remote is null) return;
            await _remote.UnsubscribeFromTripChangesAsync();
        }

        public async Task<int> AddTripAsync(TripDTO trip, bool deferRemoteSync = false)
        {
            var id = deferRemoteSync ? await AddTripLocallyAsync(trip) : await AddTripCoreAsync(trip);
            CommunityToolkit.Mvvm.Messaging.WeakReferenceMessenger.Default.Send(new Packo.Messages.TripDataChangedMessage());
            return id;
        }

        public async Task<bool> CanCreateActiveTripAsync()
        {
            if (_hasPremium()) return true;
            var account = _sessionService.LocalUserId;
            var rows = await _pendingDb.Table<SQLiteTrip>().Where(row => row.LocalUserId == account && !row.IsInTrash).ToListAsync();
            return account == _sessionService.LocalUserId && rows.Count(row =>
                TripPlanLimits.UsesActiveSlot(Local.LocalTripRepository.ToTrip(row), DateTimeOffset.UtcNow)) < TripPlanLimits.FreeActiveTrips;
        }

        private async Task<int> AddTripLocallyAsync(TripDTO trip)
        {
            // Commit the trip and its upload together before opening its details.
            // The queue survives closing the app or losing connectivity.
            await _pendingDb.RunInTransactionAsync(db =>
            {
                EnsureTripLimit(db, trip);
                var row = Local.LocalTripRepository.ToRow(trip);
                db.Insert(row);
                trip.LocalTripId = row.LocalTripId;
                db.Insert(new SQLitePendingTripChange
                {
                    LocalUserId = trip.LocalUserId,
                    Operation = "Add",
                    TripJson = JsonSerializer.Serialize(trip)
                });
            });
            return trip.LocalTripId;
        }

        public async Task<bool> UpdateTripCoverAsync(TripDTO trip, CoverThemeType coverTheme)
        {
            TripDTO? updated = null;
            await _pendingDb.RunInTransactionAsync(db =>
            {
                if (_sessionService.LocalUserId != trip.LocalUserId || _sessionService.UserId != trip.RemoteUserId)
                    return;
                var row = db.Table<SQLiteTrip>().FirstOrDefault(x =>
                    x.LocalTripId == trip.LocalTripId && x.LocalUserId == trip.LocalUserId);
                var current = row is null ? null : Local.LocalTripRepository.ToTrip(row);
                if (current is null || current.IsInTrash || current.IsJoinedTrip || current.CoverTheme == coverTheme)
                    return;
                // A response for the old destination/date/purpose must not overwrite a newer edit.
                if (!HasSameCoverContext(current, trip))
                    return;
                current.CoverTheme = coverTheme;
                SaveQueuedTrip(db, current);
                updated = current;
            });
            if (updated is null)
                return false;
            WeakReferenceMessenger.Default.Send(new Packo.Messages.TripUpdatedMessage(updated.CopyForEditing()));
            await SyncPendingChangesAsync();
            return true;
        }

        private async Task<int> AddTripCoreAsync(TripDTO trip)
        {
            var row = Local.LocalTripRepository.ToRow(trip);
            await _pendingDb.RunInTransactionAsync(db =>
            {
                EnsureTripLimit(db, trip);
                db.Insert(row);
            });
            var localTripId = row.LocalTripId;

            trip.LocalTripId = localTripId;

            if (Connectivity.Current.NetworkAccess == NetworkAccess.Internet && _sessionService.IsAuthenticated)
            {
                try
                {
                    var remoteTripId = await _remote.AddTripAsync(trip);
                    trip.RemoteTripId = remoteTripId;
                    await _local.UpdateTripAsync(trip);
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"Trip upload deferred: {ex}");
                    var pending = new SQLitePendingTripChange
                    {
                        LocalUserId = trip.LocalUserId,
                        Operation = "Add",
                        TripJson = JsonSerializer.Serialize(trip)
                    };
                    await _pendingDb.InsertAsync(pending);
                }
            }
            else
            {
                var pending = new SQLitePendingTripChange
                {
                    LocalUserId = trip.LocalUserId,
                    Operation = "Add",
                    TripJson = JsonSerializer.Serialize(trip)
                };
                await _pendingDb.InsertAsync(pending);
            }

            return localTripId;
        }

        public async Task DeleteTripAsync(TripDTO trip)
        {
            if (trip.IsJoinedTrip)
                throw new InvalidOperationException("Only the trip owner can delete a trip.");
            await _pendingSyncGate.WaitAsync();
            try
            {
                await ResolveRemoteIdentityAsync(trip);
                await DeleteTripCoreAsync(trip);
            }
            finally { _pendingSyncGate.Release(); }
            CommunityToolkit.Mvvm.Messaging.WeakReferenceMessenger.Default.Send(new Packo.Messages.TripDataChangedMessage());
        }

        private async Task DeleteTripCoreAsync(TripDTO trip)
        {
            await _local.DeleteTripAsync(trip);

            var changes = await _pendingDb.Table<SQLitePendingTripChange>()
                .Where(x => x.LocalUserId == trip.LocalUserId).ToListAsync();
            foreach (var change in changes.Where(x => JsonSerializer.Deserialize<TripDTO>(x.TripJson)?.LocalTripId == trip.LocalTripId))
                await _pendingDb.DeleteAsync(change);
            if (trip.RemoteTripId <= 0)
                return;

            if (Connectivity.Current.NetworkAccess == NetworkAccess.Internet)
            {
                try
                {
                    await _remote.DeleteTripAsync(trip);
                }
                catch
                {
                    var pending = new SQLitePendingTripChange
                    {
                        LocalUserId = trip.LocalUserId,
                        Operation = "Delete",
                        TripJson = JsonSerializer.Serialize(trip)
                    };
                    await _pendingDb.InsertAsync(pending);
                }
            }
            else
            {
                var pending = new SQLitePendingTripChange
                {
                    LocalUserId = trip.LocalUserId,
                    Operation = "Delete",
                    TripJson = JsonSerializer.Serialize(trip)
                };
                await _pendingDb.InsertAsync(pending);
            }
        }

        public async Task<TripDTO?> GetTripAsync(TripDTO trip)
        {
            if (trip.RemoteTripId <= 0)
                return await _local.GetTripAsync(trip);

            if (Connectivity.Current.NetworkAccess == NetworkAccess.Internet && _sessionService.IsAuthenticated)
            {
                var remoteTrip = await _remote.GetTripAsync(trip);
                if (remoteTrip is not null)
                {
                    remoteTrip.LocalTripId = trip.LocalTripId;
                    remoteTrip.LocalUserId = trip.LocalUserId;
                    remoteTrip.IsJoinedTrip = trip.IsJoinedTrip;
                    remoteTrip.Participants = trip.Participants;
                }
                return remoteTrip;
            }

            var localTrip = await _local.GetTripAsync(trip);

            return localTrip;
        }

        public async Task UpdateTripAsync(TripDTO trip, bool deferRemoteSync = false)
        {
            if (trip.IsJoinedTrip)
                throw new InvalidOperationException("Only the trip owner can edit a trip.");
            // A local edit must not wait behind an earlier network upload.
            // Commit the row and its retry together, including edits made during creation.
            await _pendingDb.RunInTransactionAsync(db =>
            {
                var current = db.Table<SQLiteTrip>().FirstOrDefault(x =>
                    x.LocalTripId == trip.LocalTripId && x.LocalUserId == trip.LocalUserId);
                if (current is null || current.IsInTrash || current.IsJoinedTrip
                    || _sessionService.LocalUserId != trip.LocalUserId)
                    throw new InvalidOperationException("The trip is no longer available for editing.");
                EnsureTripLimit(db, trip, Local.LocalTripRepository.ToTrip(current));
                trip.RemoteTripId = current.RemoteTripId ?? 0;
                // Preserve a late cover only while its destination, dates and purpose still match.
                trip.CoverTheme = HasSameCoverContext(Local.LocalTripRepository.ToTrip(current), trip)
                    ? current.CoverTheme : Packo.Helpers.CoverThemeResolver.ResolveFallback(trip.TripType);
                SaveQueuedTrip(db, trip);
            });
            WeakReferenceMessenger.Default.Send(new Packo.Messages.TripUpdatedMessage(trip.CopyForEditing()));
            if (!deferRemoteSync)
            {
                await SyncPendingChangesAsync();
                await ResolveRemoteIdentityAsync(trip);
            }
        }

        private static bool HasSameCoverContext(TripDTO first, TripDTO second) =>
            string.Equals(first.Destination.Trim(), second.Destination.Trim(), StringComparison.OrdinalIgnoreCase)
            && first.StartDate?.Date == second.StartDate?.Date && first.EndDate?.Date == second.EndDate?.Date
            && first.TripType == second.TripType;

        private void EnsureTripLimit(SQLiteConnection db, TripDTO trip, TripDTO? current = null)
        {
            if (_sessionService.LocalUserId != trip.LocalUserId)
                throw new InvalidOperationException("The trip account has changed.");
            var trips = db.Table<SQLiteTrip>().Where(row => row.LocalUserId == trip.LocalUserId && !row.IsInTrash)
                .ToList().Select(Local.LocalTripRepository.ToTrip);
            TripPlanLimits.EnsureCanSave(trips, trip, current, _hasPremium(), DateTimeOffset.UtcNow);
        }

        private static void SaveQueuedTrip(SQLiteConnection db, TripDTO trip)
        {
            db.Update(Local.LocalTripRepository.ToRow(trip));
            var changes = db.Table<SQLitePendingTripChange>()
                .Where(x => x.LocalUserId == trip.LocalUserId).ToList()
                .Where(x => x.Operation is "Add" or "Update"
                    && JsonSerializer.Deserialize<TripDTO>(x.TripJson)?.LocalTripId == trip.LocalTripId).ToList();
            var pending = changes.FirstOrDefault() ?? new SQLitePendingTripChange { LocalUserId = trip.LocalUserId };
            pending.Operation = trip.RemoteTripId > 0 ? "Update" : "Add";
            pending.TripJson = JsonSerializer.Serialize(trip);
            db.InsertOrReplace(pending);
            foreach (var duplicate in changes.Skip(1))
                db.Delete(duplicate);
        }

        private async Task<TripDTO?> ResolveRemoteIdentityAsync(TripDTO trip)
        {
            var current = await _local.GetLocalTripAsync(trip.LocalTripId, trip.LocalUserId);
            if (trip.RemoteTripId <= 0)
                trip.RemoteTripId = current?.RemoteTripId ?? 0;
            return current;
        }

        public async Task SyncPendingChangesAsync()
        {
            await _pendingSyncGate.WaitAsync();
            try { await SyncPendingChangesCoreAsync(); }
            finally { _pendingSyncGate.Release(); }
        }

        private async Task SyncPendingChangesCoreAsync()
        {
            if (Connectivity.Current.NetworkAccess != NetworkAccess.Internet || !_sessionService.IsAuthenticated)
                return;

            var localUserId = _sessionService.LocalUserId;
            var remoteUserId = _sessionService.UserId;
            var pendingChanges = await _pendingDb.Table<SQLitePendingTripChange>().Where(x => x.LocalUserId == localUserId)
                .OrderBy(x => x.Id).ToListAsync();
            var syncedStructuralChange = false;
            var queue = new Queue<SQLitePendingTripChange>(pendingChanges);

            while (queue.TryDequeue(out var queuedChange))
            {
                if (_sessionService.LocalUserId != localUserId || _sessionService.UserId != remoteUserId
                    || !_sessionService.IsAuthenticated || Connectivity.Current.NetworkAccess != NetworkAccess.Internet)
                    break;
                // Edits can replace this queued snapshot while another request is in flight.
                var change = await _pendingDb.FindAsync<SQLitePendingTripChange>(queuedChange.Id);
                if (change is null)
                    continue;
                var tripDeserialized = JsonSerializer.Deserialize<TripDTO>(change.TripJson);

                if (tripDeserialized == null)
                    return;

                tripDeserialized.RemoteUserId = remoteUserId;
                tripDeserialized.LocalUserId = change.LocalUserId;

                try
                {
                    switch (change.Operation)
                    {
                        case "Add":
                            var remoteTripId = await _remote.AddTripAsync(tripDeserialized!);
                            tripDeserialized.RemoteTripId = remoteTripId;
                            syncedStructuralChange = true;
                            break;
                        case "Update":
                            await _remote.UpdateTripAsync(tripDeserialized!);
                            break;
                        case "Delete":
                            await _remote.DeleteTripAsync(tripDeserialized!);
                            syncedStructuralChange = true;
                            break;
                    }

                    SQLitePendingTripChange? followUp = null;
                    TripDTO? uploadedTrip = null;
                    await _pendingDb.RunInTransactionAsync(db =>
                    {
                        var current = db.Table<SQLiteTrip>().FirstOrDefault(x =>
                            x.LocalTripId == tripDeserialized.LocalTripId && x.LocalUserId == localUserId);
                        if (change.Operation == "Add" && current is not null)
                        {
                            // Assign only the server identity; the local fields may already be newer.
                            current.RemoteTripId = tripDeserialized.RemoteTripId;
                            current.RemoteUserId = remoteUserId;
                            db.Update(current);
                            uploadedTrip = Local.LocalTripRepository.ToTrip(current);
                        }
                        else if (change.Operation == "Update" && current is not null)
                            uploadedTrip = Local.LocalTripRepository.ToTrip(current);
                        var latest = db.Find<SQLitePendingTripChange>(change.Id);
                        if (latest is null)
                            return;
                        if (latest.TripJson == change.TripJson && latest.Operation == change.Operation)
                            db.Delete(latest);
                        else
                        {
                            if (change.Operation == "Add" && uploadedTrip is not null)
                            {
                                latest.Operation = "Update";
                                latest.TripJson = JsonSerializer.Serialize(uploadedTrip);
                                db.Update(latest);
                            }
                            followUp = latest;
                        }
                    });
                    if (uploadedTrip is not null)
                        WeakReferenceMessenger.Default.Send(new Packo.Messages.TripUpdatedMessage(uploadedTrip));
                    if (followUp is not null)
                        queue.Enqueue(followUp);
                }
                catch (Exception ex)
                {
                    // Jeśli nie uda się wysłać – zostaje w kolejce
                    System.Diagnostics.Debug.WriteLine($"Pending trip {change.Operation} failed: {ex}");
                }
            }

            // Metadata updates already patched the visible trips and their cached stats.
            if (syncedStructuralChange)
                WeakReferenceMessenger.Default.Send(new Packo.Messages.TripDataChangedMessage());
        }



        public async Task<IReadOnlyList<TripWithStats>> GetActiveTripsWithStatsAsync()
        {
            if (Connectivity.Current.NetworkAccess != NetworkAccess.Internet || !_sessionService.IsAuthenticated)
            {
                var localTrips = await _local.GetActiveTripsWithStatsAsync();
                return localTrips.ToList();
            }

            var localUserId = _sessionService.LocalUserId ?? string.Empty;
            var account = _sessionService.UserId;
            var beforeRequest = await PackingStatsSnapshot.ReadAsync(_pendingDb, localUserId);
            var pendingBeforeRequest = await _pendingDb.Table<SQLitePendingTripChange>()
                .Where(x => x.LocalUserId == localUserId).ToListAsync();
            var pendingTripIds = pendingBeforeRequest.Select(x => JsonSerializer.Deserialize<TripDTO>(x.TripJson)?.LocalTripId).ToHashSet();
            var rowsBeforeRequest = (await _pendingDb.Table<SQLiteTrip>().Where(x => x.LocalUserId == localUserId).ToListAsync())
                .ToDictionary(x => x.LocalTripId, x => JsonSerializer.Serialize(x));
            IReadOnlyList<TripWithStats> remoteTrips;
            try
            {
                remoteTrips = await _remote.GetActiveTripsWithStatsAsync();
            }
            catch when (Connectivity.Current.NetworkAccess != NetworkAccess.Internet)
            {
                return await _local.GetActiveTripsWithStatsAsync();
            }
            if (_sessionService.LocalUserId != localUserId || _sessionService.UserId != account)
                return await _local.GetActiveTripsWithStatsAsync();

            var removed = new List<int>();
            var mergedTrips = new List<TripWithStats>();
            await _pendingDb.RunInTransactionAsync(db =>
            {
                var cached = db.Table<SQLiteTrip>().Where(x => x.LocalUserId == localUserId).ToList();
                var pendingNow = db.Table<SQLitePendingTripChange>().Where(x => x.LocalUserId == localUserId).ToList();
                pendingTripIds.UnionWith(pendingNow.Select(x => JsonSerializer.Deserialize<TripDTO>(x.TripJson)?.LocalTripId));
                foreach (var entry in remoteTrips)
                {
                    var trip = entry.Trip;
                    var row = cached.FirstOrDefault(x => x.RemoteTripId == trip.RemoteTripId)
                        ?? cached.FirstOrDefault(x => trip.LocalUserId == localUserId && x.LocalTripId == trip.LocalTripId);
                    trip.LocalTripId = row?.LocalTripId ?? 0;
                    trip.LocalUserId = localUserId;
                    trip.IsJoinedTrip = trip.RemoteUserId != account;
                    // A cloud response may precede an offline edit or a save performed
                    // while this request was running. Keep the durable local metadata.
                    if (row is { IsJoinedTrip: false } && (pendingTripIds.Contains(row.LocalTripId)
                        || rowsBeforeRequest.TryGetValue(row.LocalTripId, out var before)
                            && before != JsonSerializer.Serialize(row)))
                    {
                        if (!row.IsInTrash)
                        {
                            if (row.RemoteTripId is not > 0)
                            {
                                row.RemoteTripId = trip.RemoteTripId;
                                db.Update(row);
                            }
                            var localTrip = Local.LocalTripRepository.ToTrip(row);
                            localTrip.Participants = trip.Participants;
                            mergedTrips.Add(new TripWithStats(localTrip, entry.PackingSummary));
                        }
                        continue;
                    }
                    var updated = Local.LocalTripRepository.ToRow(trip);
                    if (row is null)
                        db.Insert(updated);
                    else
                        db.Update(updated);
                    trip.LocalTripId = updated.LocalTripId;
                    mergedTrips.Add(entry);
                }

                var visible = remoteTrips.ToDictionary(x => x.Trip.RemoteTripId, x => x.Trip.LocalTripId);
                foreach (var pair in visible)
                {
                    db.Execute("UPDATE SQLitePackingItem SET LocalTripId = ? WHERE LocalUserId = ? AND RemoteTripId = ? AND LocalTripId <> ?",
                        pair.Value, localUserId, pair.Key, pair.Value);
                    db.Execute("UPDATE SQLitePackingList SET LocalTripId = ? WHERE LocalUserId = ? AND RemoteTripId = ? AND LocalTripId <> ?",
                        pair.Value, localUserId, pair.Key, pair.Value);
                }
                foreach (var change in db.Table<SQLitePendingPackingItemChange>().Where(x => x.LocalUserId == localUserId))
                {
                    var item = JsonSerializer.Deserialize<PackingItemDTO>(change.PackingItemJson);
                    var remoteId = item?.RemoteTripId ?? change.RemoteTripId;
                    if (item is null || !visible.TryGetValue(remoteId, out var localId) || localId == change.LocalTripId)
                        continue;
                    item.LocalTripId = change.LocalTripId = localId;
                    change.PackingItemJson = JsonSerializer.Serialize(item);
                    db.Update(change);
                }
                foreach (var row in cached.Where(x => x.IsJoinedTrip && x.RemoteTripId.HasValue && !visible.ContainsKey(x.RemoteTripId.Value)))
                {
                    if (db.ExecuteScalar<int>("SELECT count(*) FROM sqlite_master WHERE type = 'table' AND name = 'SQLiteTripPlaces'") > 0)
                        db.Execute("DELETE FROM SQLiteTripPlaces WHERE LocalUserId = ? AND LocalTripId = ?", localUserId, row.LocalTripId);
                    db.Table<SQLitePackingItem>().Where(x => x.LocalUserId == localUserId && x.LocalTripId == row.LocalTripId).Delete();
                    db.Table<SQLitePackingList>().Where(x => x.LocalUserId == localUserId && x.LocalTripId == row.LocalTripId).Delete();
                    db.Table<SQLitePendingPackingItemChange>().Where(x => x.LocalUserId == localUserId && x.LocalTripId == row.LocalTripId).Delete();
                    db.Delete(row);
                    removed.Add(row.RemoteTripId!.Value);
                }
            });
            foreach (var id in removed)
                WeakReferenceMessenger.Default.Send(new Packo.Messages.PackingSyncMessage(id, AccessRevoked: true));
            var latest = await PackingStatsSnapshot.ReadAsync(_pendingDb, localUserId);
            var result = latest.ApplyTo(mergedTrips, beforeRequest).ToList();
            var pendingLocalTrips = await _local.GetActiveTripsWithStatsAsync();
            if (_sessionService.LocalUserId != localUserId || _sessionService.UserId != account)
                return await _local.GetActiveTripsWithStatsAsync();

            // Unsynced trips are durable local data, even while signed in online.
            // Keep them visible until an upload assigns their remote identity.
            result.AddRange(pendingLocalTrips.Where(entry => entry.Trip.RemoteTripId <= 0
                && !entry.Trip.IsJoinedTrip));
            return result;
        }

        public async Task<IReadOnlyList<string>> GetActiveDestinationsAsync()
        {
            if (Connectivity.Current.NetworkAccess != NetworkAccess.Internet || !_sessionService.IsAuthenticated)
                return await _local.GetActiveDestinationsAsync();

            return await _remote.GetActiveDestinationsAsync();
        }

        public Task StartRealtimeAsync()
        {
            // delegujemy – BEZ sprawdzania internetu
            return _remote.StartRealtimeAsync();
        }

        public Task<bool> IsChannelCreatedAsync()
        {
            return _remote.IsChannelCreatedAsync();
        }

        public Task<TripDTO?> GetLocalTripAsync(int localTripId, string localUserId)
        {
            return _local.GetLocalTripAsync(localTripId, localUserId);
        }

        public Task DeleteLocalTrips()
        {
            return _local.DeleteLocalTrips();
        }

        public Task SaveDocAsync(TripDocumentDTO document)
        {
            return _local.SaveDocAsync(document);
        }

        public async Task<List<SQLiteTripDocument>> GetByTripDocsAsync()
        {
            return await _local.GetByTripDocsAsync();
        }

        public async Task DeleteDocAsync(Guid id)
        {
            await _local.DeleteDocAsync(id);
        }
    }
}
