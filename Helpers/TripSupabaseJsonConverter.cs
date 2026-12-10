using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Newtonsoft.Json.Serialization;
using Packo.Models.Supabase;
using Packo.Models.DTO;
using System.Globalization;

namespace Packo.Helpers;

// StartDate/EndDate describe the trip's clock, with its zone stored separately.
// Read them before Newtonsoft or Supabase can convert an offset to device time.
public sealed class TripSupabaseJsonConverter : JsonConverter<TripSupabase>
{
    public override TripSupabase? ReadJson(JsonReader reader, Type objectType, TripSupabase? existingValue,
        bool hasExistingValue, JsonSerializer serializer)
    {
        if (reader.TokenType == JsonToken.Null)
            return null;

        var dateHandling = reader.DateParseHandling;
        JObject json;
        try
        {
            reader.DateParseHandling = DateParseHandling.None;
            json = JObject.Load(reader);
        }
        finally { reader.DateParseHandling = dateHandling; }

        var start = TakeWallTime(json, nameof(TripSupabase.StartDate));
        var end = TakeWallTime(json, nameof(TripSupabase.EndDate));
        var trip = existingValue ?? new TripSupabase();
        using var remaining = json.CreateReader();
        serializer.Populate(remaining, trip);
        trip.StartDate = start;
        trip.EndDate = end;
        return trip;
    }

    private static DateTime? TakeWallTime(JObject json, string name)
    {
        var property = json.Property(name, StringComparison.OrdinalIgnoreCase);
        if (property is null)
            return null;
        var value = property.Value;
        property.Remove();
        if (value.Type == JTokenType.Null)
            return null;
        return TripWallTimeJsonConverter.Parse(value.Value<string>()!);
    }

    public override void WriteJson(JsonWriter writer, TripSupabase? value, JsonSerializer serializer)
    {
        if (value is null)
        {
            writer.WriteNull();
            return;
        }

        var contract = (JsonObjectContract)serializer.ContractResolver.ResolveContract(value.GetType());
        writer.WriteStartObject();
        foreach (var property in contract.Properties)
        {
            // Keep Postgrest's column names and INSERT/UPDATE primary-key rules.
            if (property.Ignored || !property.Readable || property.ShouldSerialize?.Invoke(value) == false)
                continue;
            var field = property.ValueProvider!.GetValue(value);
            if (field is null && (property.NullValueHandling ?? serializer.NullValueHandling) == NullValueHandling.Ignore)
                continue;

            writer.WritePropertyName(property.PropertyName!);
            if (field is DateTime time && property.UnderlyingName is nameof(TripSupabase.StartDate) or nameof(TripSupabase.EndDate))
            {
                // Postgrest serializes the model, parses it into a dictionary, then
                // serializes it again. SQL's space separator prevents Json.NET from
                // turning these clock strings back into dates and shifting them to UTC.
                writer.WriteValue(time.ToString("yyyy-MM-dd HH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture));
            }
            else
                serializer.Serialize(writer, field, property.PropertyType);
        }
        writer.WriteEndObject();
    }
}
