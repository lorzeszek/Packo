using System.Globalization;
using System.Reflection;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Packo.Helpers;
using Packo.Models.DTO;
using Packo.Models.Supabase;
using Supabase.Realtime.PostgresChanges;
using Supabase.Realtime.Socket;

internal static class TripTimestampChecks
{
    private static readonly JsonSerializerSettings RestSettings =
        Supabase.Postgrest.Client.SerializerSettings(new Supabase.Postgrest.ClientOptions());
    private static readonly JsonSerializerSettings RealtimeSettings =
        new Supabase.Realtime.Client("ws://127.0.0.1/realtime/v1").SerializerSettings;

    public static void Run()
    {
        foreach (var day in new[] { new DateTime(2026, 12, 12), new DateTime(2026, 7, 12), new DateTime(2027, 3, 28), new DateTime(2027, 10, 31) })
        foreach (var suffix in new[] { "+00:00", "Z", "", "+05:30", "-07:00" })
        {
            var start = day.AddHours(23).AddMinutes(30).AddTicks(1234560);
            var end = day.AddDays(1).AddMinutes(15);
            var json = ServerJson(new TripDTO { StartDate = start, EndDate = end }, suffix);
            var rest = JsonConvert.DeserializeObject<TripSupabase>(json, RestSettings)!;
            Check(rest.StartDate == start && rest.EndDate == end
                && rest.StartDate.Value.Kind == DateTimeKind.Unspecified && rest.EndDate.Value.Kind == DateTimeKind.Unspecified,
                $"REST preserves both entered clock times and calendar dates for {day:yyyy-MM-dd} ({suffix})");
            var response = RealtimeResponse(json);
            var realtime = response.Model<TripSupabase>()!;
            var old = response.OldModel<TripSupabase>()!;
            Check(realtime.StartDate == start && realtime.EndDate == end && old.StartDate == start && old.EndDate == end,
                $"Realtime INSERT/UPDATE/DELETE models preserve trip clock times for {day:yyyy-MM-dd} ({suffix})");
            var snapshotJson = System.Text.Json.JsonSerializer.Serialize(new
            {
                StartDate = start.ToString("yyyy-MM-dd'T'HH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture) + suffix,
                EndDate = end.ToString("yyyy-MM-dd'T'HH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture) + suffix
            });
            var snapshot = System.Text.Json.JsonSerializer.Deserialize<TripDTO>(snapshotJson)!;
            Check(snapshot.StartDate == start && snapshot.EndDate == end
                && snapshot.StartDate.Value.Kind == DateTimeKind.Unspecified && snapshot.EndDate.Value.Kind == DateTimeKind.Unspecified,
                "Reminder snapshots and the durable sync queue preserve the trip's clock times too");
            var outgoing = JsonConvert.SerializeObject(Mappers.MapToTripSupabase(Mappers.MapToTripDTO(realtime)), RestSettings);
            using var reader = new JsonTextReader(new StringReader(outgoing)) { DateParseHandling = DateParseHandling.None };
            var written = JObject.Load(reader);
            Check(written.Value<string>("StartDate") == start.ToString("yyyy-MM-dd HH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture)
                && written.Value<string>("EndDate") == end.ToString("yyyy-MM-dd HH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture),
                "Saving a hydrated trip does not introduce a UTC conversion or timezone suffix");
        }
        foreach (var settings in new[] { RestSettings, RealtimeSettings })
        {
            var nullable = JsonConvert.DeserializeObject<TripSupabase>("{\"StartDate\":null,\"EndDate\":null}", settings)!;
            var missing = JsonConvert.DeserializeObject<TripSupabase>("{\"Id\":51}", settings)!;
            Check(nullable.StartDate is null && nullable.EndDate is null && missing.StartDate is null && missing.EndDate is null,
                "Incomplete historical trip dates remain empty when reading server responses");
        }
    }

    public static TripDTO RealtimeSnapshot(TripDTO trip) =>
        Mappers.MapToTripDTO(RealtimeResponse(ServerJson(trip, "+00:00")).Model<TripSupabase>()!);

    public static TripDTO RestSnapshot(TripDTO trip) =>
        Mappers.MapToTripDTO(JsonConvert.DeserializeObject<TripSupabase>(ServerJson(trip, "+00:00"), RestSettings)!);

    private static string ServerJson(TripDTO trip, string suffix)
    {
        var json = JObject.FromObject(Mappers.MapToTripSupabase(trip));
        json["StartDate"] = trip.StartDate?.ToString("yyyy-MM-dd'T'HH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture) + suffix;
        json["EndDate"] = trip.EndDate?.ToString("yyyy-MM-dd'T'HH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture) + suffix;
        return json.ToString(Formatting.None);
    }

    private static PostgresChangesResponse RealtimeResponse(string tripJson)
    {
        var raw = "{\"payload\":{\"data\":{\"type\":\"UPDATE\",\"record\":" + tripJson + ",\"old_record\":" + tripJson + "}}}";
        var response = new PostgresChangesResponse(RealtimeSettings);
        JsonConvert.PopulateObject(raw, response, RealtimeSettings);
        // The socket sets this internal property before Model<T>() hydrates the raw record.
        typeof(SocketResponse).GetProperty("Json", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(response, raw);
        return response;
    }

    private static void Check(bool passed, string message)
    {
        if (!passed) throw new Exception(message);
        Console.WriteLine("PASS: " + message);
    }
}
