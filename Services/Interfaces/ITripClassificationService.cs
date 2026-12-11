using Packo.Services.ResponseObjects;

using Packo.Models.Enums;

namespace Packo.Services.Interfaces
{
    public interface ITripClassificationService
    {
        Task<TripClassificationData> ClassifyTripAsync(string destination, DateTime start, DateTime end, List<string> selectedTransportTypes, TripType tripType = TripType.Leisure);
    }
}
