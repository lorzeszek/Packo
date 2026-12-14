using Packo.Models.DTO;
using Packo.Models.SQLite;
using Packo.Models.Enums;
using Packo.Repositories.Models;

namespace Packo.Repositories.Interfaces
{
    public interface ITripRepository
    {
        Task<int> AddTripAsync(TripDTO trip, bool deferRemoteSync = false);
        Task<bool> CanCreateActiveTripAsync() => Task.FromResult(true);
        Task<bool> UpdateTripCoverAsync(TripDTO trip, CoverThemeType coverTheme) => Task.FromResult(false);
        Task<TripDTO?> GetTripAsync(TripDTO trip);
        Task<TripDTO?> GetLocalTripAsync(int localTripId, string localUserId);
        Task UpdateTripAsync(TripDTO trip, bool deferRemoteSync = false);
        Task<IReadOnlyList<string>> GetActiveDestinationsAsync();
        Task<IReadOnlyList<TripWithStats>> GetActiveTripsWithStatsAsync();
        Task DeleteTripAsync(TripDTO trip);
        Task DeleteLocalTrips();
        Task UnsubscribeFromTripChangesAsync(); // opcjonalnie
        Task SyncPendingChangesAsync();
        Task StartRealtimeAsync();
        Task<bool> IsChannelCreatedAsync();
        Task SaveDocAsync(TripDocumentDTO document);
        Task<List<SQLiteTripDocument>> GetByTripDocsAsync();
        Task DeleteDocAsync(Guid id);
        event Action<TripDTO, string>? TripChanged;
    }
}
