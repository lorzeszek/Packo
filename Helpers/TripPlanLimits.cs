using Packo.Models.DTO;
using Packo.Models.Enums;

namespace Packo.Helpers;

public static class TripPlanLimits
{
    public const int FreeActiveTrips = 3;

    public static bool UsesActiveSlot(TripDTO trip, DateTimeOffset now)
    {
        if (trip.IsInTrash) return false;
        var zone = TripSchedule.DeviceTimeZone;
        if (!string.IsNullOrWhiteSpace(trip.TimeZoneId))
        {
            try { zone = TimeZoneInfo.FindSystemTimeZoneById(trip.TimeZoneId); }
            catch (TimeZoneNotFoundException) { }
            catch (InvalidTimeZoneException) { }
        }
        var localNow = TimeZoneInfo.ConvertTime(now, zone).DateTime;
        // Undated drafts occupy a slot as well, so removing dates cannot bypass the limit.
        return TripSchedule.GetStatus(trip.StartDate, trip.EndDate, localNow) != TripStatus.Completed;
    }

    public static void EnsureCanSave(IEnumerable<TripDTO> trips, TripDTO proposed, TripDTO? current,
        bool hasPremium, DateTimeOffset now)
    {
        if (hasPremium || !UsesActiveSlot(proposed, now)) return;
        // Keep existing trips editable after a downgrade, including accounts already over the limit.
        if (current is not null && UsesActiveSlot(current, now)) return;
        if (trips.Count(trip => trip.LocalUserId == proposed.LocalUserId && UsesActiveSlot(trip, now)) >= FreeActiveTrips)
            throw new TripLimitReachedException();
    }
}

public sealed class TripLimitReachedException() : InvalidOperationException("The free active-trip limit has been reached.");
