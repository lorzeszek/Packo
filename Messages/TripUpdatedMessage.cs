using Packo.Models.DTO;

namespace Packo.Messages;

// A committed local edit changes the trip metadata, not its packing counters.
public sealed record TripUpdatedMessage(TripDTO Trip)
{
    public bool MatchesTrip(TripDTO trip) => Trip.LocalUserId == trip.LocalUserId
        && (Trip.LocalTripId > 0 && Trip.LocalTripId == trip.LocalTripId
            || Trip.RemoteTripId > 0 && Trip.RemoteTripId == trip.RemoteTripId);
}
