using Packo.Models.Enums;

using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Packo.Models.DTO
{
    public class TripDTO
    {
        public int RemoteTripId { get; set; }
        public int LocalTripId { get; set; }
        public string LocalUserId { get; set; }
        public string RemoteUserId { get; set; }
        public bool IsJoinedTrip { get; set; }
        public List<TripParticipant> Participants { get; set; } = [];
        public DateTime CreatedDate { get; set; }
        [JsonConverter(typeof(TripWallTimeJsonConverter))]
        public DateTime? StartDate { get; set; }
        [JsonConverter(typeof(TripWallTimeJsonConverter))]
        public DateTime? EndDate { get; set; }
        public string? TimeZoneId { get; set; }
        public string Destination { get; set; } = string.Empty;
        public int AdultsCount { get; set; } = 1;
        public List<int> ChildrenAges { get; set; } = [];
        public List<string> SelectedTransportTypes { get; set; } = [];
        public TripType TripType { get; set; } = TripType.Leisure;
        public bool IsActive { get; set; }
        public bool IsInTrash { get; set; }
        public CoverThemeType CoverTheme { get; set; }
        public string CoverImagePath { get; set; }

        public TripDTO CopyForEditing()
        {
            var copy = (TripDTO)MemberwiseClone();
            copy.ChildrenAges = [.. ChildrenAges];
            copy.SelectedTransportTypes = [.. SelectedTransportTypes];
            copy.Participants = [.. Participants];
            return copy;
        }
    }

    // Trip schedule values are clock readings in TimeZoneId, not UTC instants.
    public sealed class TripWallTimeJsonConverter : JsonConverter<DateTime?>
    {
        internal static DateTime Parse(string value) =>
            DateTimeOffset.Parse(value, CultureInfo.InvariantCulture, DateTimeStyles.None).DateTime;

        public override DateTime? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            reader.TokenType == JsonTokenType.Null ? null : Parse(reader.GetString()!);

        public override void Write(Utf8JsonWriter writer, DateTime? value, JsonSerializerOptions options)
        {
            if (value is { } time)
                writer.WriteStringValue(DateTime.SpecifyKind(time, DateTimeKind.Unspecified));
            else
                writer.WriteNullValue();
        }
    }

    public sealed record TripParticipant(int TripId, string UserId, bool IsOwner, string Name, string AvatarUrl)
    {
        public string Initial => string.IsNullOrWhiteSpace(Name) ? "?" : Name.Trim()[0].ToString().ToUpperInvariant();
        public Uri? Avatar => Uri.TryCreate(AvatarUrl, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps
            && (uri.Host == "googleusercontent.com" || uri.Host.EndsWith(".googleusercontent.com", StringComparison.OrdinalIgnoreCase))
            ? uri : null;
        public bool HasAvatar => Avatar is not null;
    }
}
