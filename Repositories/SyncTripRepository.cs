using CommunityToolkit.Mvvm.Messaging;
using Packo.Models.DTO;
using Packo.Models.Enums;
using Packo.Models.SQLite;
using Packo.Repositories.Interfaces;
using Packo.Repositories.Models;
using Packo.Services.Interfaces;
using SQLite;
using System.Text.Json;

namespace Packo.Repositories
{
    public class SyncTripRepository : ITripRepository
    {
        private readonly ITripRepository _local;
        private readonly ITripRepository _remote;
        private readonly SQLiteAsyncConnection _pendingDb;
        private readonly ISessionService _sessionService;
        private readonly SemaphoreSlim _pendingSyncGate = new(1, 1);

        public event Action<TripDTO, string>? TripChanged
        {
            add => _remote.TripChanged += value;
            remove => _remote.TripChanged -= value;
        }

        public SyncTripRepository(ITripRepository local, ITripRepository remote, ISessionService sessionService, SQLiteAsyncConnection pendingDb)
        {
            _local = local;
            _remote = remote;
            _sessionService = sessionService;
            _pendingDb = pendingDb;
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

        private async Task<int> AddTripLocallyAsync(TripDTO trip)
        {
            // Commit the trip and its upload together before opening its details.
            // The queue survives closing the app or losing connectivity.
            await _pendingDb.RunInTransactionAsync(db =>
            {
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
            await _pendingSyncGate.WaitAsync();
            try
            {
                if (_sessionService.LocalUserId != trip.LocalUserId || _sessionService.UserId != trip.RemoteUserId)
                    return false;
                // Read after any upload/edit finishes, so an AI result cannot restore
                // a deleted trip or overwrite changes made while it was being selected.
                var current = await _local.GetLocalTripAsync(trip.LocalTripId, trip.LocalUserId);
                if (current is null || current.IsInTrash || current.CoverTheme == coverTheme)
                    return false;
                current.CoverTheme = coverTheme;
                await UpdateTripCoreAsync(current);
            }
            finally { _pendingSyncGate.Release(); }
            WeakReferenceMessenger.Default.Send(new Packo.Messages.TripDataChangedMessage());
            return true;
        }

        private async Task<int> AddTripCoreAsync(TripDTO trip)
        {
            int localTripId = await _local.AddTripAsync(trip);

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

        public async Task UpdateTripAsync(TripDTO trip)
        {
            if (trip.IsJoinedTrip)
                throw new InvalidOperationException("Only the trip owner can edit a trip.");
            await _pendingSyncGate.WaitAsync();
            try
            {
                var current = await ResolveRemoteIdentityAsync(trip);
                // The form does not edit the cover. Its older snapshot must not
                // undo an AI cover selected while the user was editing the trip.
                if (current is not null)
                    trip.CoverTheme = current.CoverTheme;
                await UpdateTripCoreAsync(trip);
            }
            finally { _pendingSyncGate.Release(); }
            CommunityToolkit.Mvvm.Messaging.WeakReferenceMessenger.Default.Send(new Packo.Messages.TripDataChangedMessage());
        }

        private async Task UpdateTripCoreAsync(TripDTO trip)
        {
            await _local.UpdateTripAsync(trip);

            if (trip.RemoteTripId <= 0)
            {
                var changes = await _pendingDb.Table<SQLitePendingTripChange>()
                    .Where(x => x.LocalUserId == trip.LocalUserId && x.Operation == "Add").ToListAsync();
                var pending = changes.FirstOrDefault(x => JsonSerializer.Deserialize<TripDTO>(x.TripJson)?.LocalTripId == trip.LocalTripId)
                    ?? new SQLitePendingTripChange { LocalUserId = trip.LocalUserId, Operation = "Add" };
                pending.TripJson = JsonSerializer.Serialize(trip);
                await _pendingDb.InsertOrReplaceAsync(pending);
                return;
            }

            if (Connectivity.Current.NetworkAccess == NetworkAccess.Internet && _sessionService.IsAuthenticated)
            {
                try
                {
                    await _remote.UpdateTripAsync(trip);
                }
                catch
                {
                    var pending = new SQLitePendingTripChange
                    {
                        LocalUserId = trip.LocalUserId,
                        Operation = "Update",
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
                    Operation = "Update",
                    TripJson = JsonSerializer.Serialize(trip)
                };
                await _pendingDb.InsertAsync(pending);
            }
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
            var synced = false;

            foreach (var change in pendingChanges)
            {
                if (_sessionService.LocalUserId != localUserId || _sessionService.UserId != remoteUserId
                    || !_sessionService.IsAuthenticated)
                    break;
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
                            await _local.UpdateTripAsync(tripDeserialized);
                            break;
                        case "Update":
                            await _remote.UpdateTripAsync(tripDeserialized!);
                            break;
                        case "Delete":
                            await _remote.DeleteTripAsync(tripDeserialized!);
                            break;
                    }

                    // Po sukcesie – usuń z kolejki
                    await _pendingDb.DeleteAsync(change);
                    synced = true;
                }
                catch (Exception ex)
                {
                    // Jeśli nie uda się wysłać – zostaje w kolejce
                    System.Diagnostics.Debug.WriteLine($"Pending trip {change.Operation} failed: {ex}");
                }
            }

            if (synced)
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
            await _pendingDb.RunInTransactionAsync(db =>
            {
                var cached = db.Table<SQLiteTrip>().Where(x => x.LocalUserId == localUserId).ToList();
                foreach (var entry in remoteTrips)
                {
                    var trip = entry.Trip;
                    var row = cached.FirstOrDefault(x => x.RemoteTripId == trip.RemoteTripId)
                        ?? cached.FirstOrDefault(x => trip.LocalUserId == localUserId && x.LocalTripId == trip.LocalTripId);
                    trip.LocalTripId = row?.LocalTripId ?? 0;
                    trip.LocalUserId = localUserId;
                    trip.IsJoinedTrip = trip.RemoteUserId != account;
                    var updated = Local.LocalTripRepository.ToRow(trip);
                    if (row is null)
                        db.Insert(updated);
                    else
                        db.Update(updated);
                    trip.LocalTripId = updated.LocalTripId;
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
            var result = latest.ApplyTo(remoteTrips, beforeRequest).ToList();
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
