namespace Packo.Services.ResponseObjects
{
    public class TripClassificationData
    {
        public string CoverTheme { get; set; } = string.Empty;
        public string DestinationKind { get; set; } = "unknown";
        public string Climate { get; set; } = "unknown";
        public string Hemisphere { get; set; } = "unknown";
    }
}
