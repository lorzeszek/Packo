using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Packo.Helpers;
using Packo.Models.DTO;
using Packo.Models.Enums;
using Packo.Models.Supabase;

internal static class TripTimestampTransportChecks
{
    public static async Task RunAsync()
    {
        var trip = new TripDTO
        {
            RemoteTripId = 51, LocalTripId = 14, LocalUserId = "clock-test", RemoteUserId = "owner",
            Destination = "Clock test", CreatedDate = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc),
            StartDate = new DateTime(2026, 12, 10, 8, 0, 0), EndDate = new DateTime(2026, 12, 12, 12, 2, 0),
            TimeZoneId = "Europe/Warsaw"
        };
        trip.AdultsCount = 3;
        trip.ChildrenAges = [4, 9];
        trip.SelectedTransportTypes = ["Car"];
        trip.TripType = TripType.Family;
        var start = trip.StartDate;
        var end = trip.EndDate;
        for (var pass = 0; pass < 4; pass++)
        {
            var (body, returned) = await CaptureWriteAsync(Mappers.MapToTripSupabase(trip), insert: pass == 0);
            Console.WriteLine($"HTTP edit {pass + 1}: {body.Value<string>("StartDate")} -> {body.Value<string>("EndDate")}");
            if (DateTimeOffset.Parse(body.Value<string>("StartDate")!, CultureInfo.InvariantCulture).DateTime != start
                || DateTimeOffset.Parse(body.Value<string>("EndDate")!, CultureInfo.InvariantCulture).DateTime != end)
                throw new Exception("A real Postgrest PATCH must send 08:00 and 12:02 without shifting them in its second serialization pass.");
            if (body.Value<int>("LocalTripId") != 14 || body.Value<string>("ClientId") != "clock-test"
                || body.Value<int>("AdultsCount") != 3 || body.Value<string>("TimeZoneId") != "Europe/Warsaw"
                || !body["ChildrenAges"]!.Values<int>().SequenceEqual([4, 9])
                || !body["SelectedTransportTypes"]!.Values<string>().SequenceEqual(["Car"])
                || body.Value<string>("TripType") != "Family" || pass == 0 && body.ContainsKey("Id"))
                throw new Exception("Clock-safe writes must preserve trip columns, arrays and database-generated primary keys.");
            trip = Mappers.MapToTripDTO(returned);
            trip.RemoteTripId = 51;
            if (trip.StartDate != start || trip.EndDate != end)
                throw new Exception("A saved trip must retain its clock times after parsing the actual HTTP response.");
        }
        Console.WriteLine("PASS: A real Postgrest INSERT and three PATCH requests keep 08:00, 12:02 and all other trip fields unchanged");
    }

    public static async Task<TripDTO> SaveThroughHttpAsync(TripDTO trip)
    {
        var (_, returned) = await CaptureWriteAsync(Mappers.MapToTripSupabase(trip), insert: false);
        var saved = Mappers.MapToTripDTO(returned);
        saved.RemoteTripId = trip.RemoteTripId;
        return saved;
    }

    private static async Task<(JObject Body, TripSupabase Returned)> CaptureWriteAsync(TripSupabase trip, bool insert)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;
            var capture = Task.Run(async () =>
            {
                using var socket = await listener.AcceptTcpClientAsync(timeout.Token);
                await using var stream = socket.GetStream();
                using var headerBytes = new MemoryStream();
                var one = new byte[1];
                while (headerBytes.Length < 64 * 1024)
                {
                    await stream.ReadExactlyAsync(one, timeout.Token);
                    headerBytes.WriteByte(one[0]);
                    if (headerBytes.Length >= 4 && Encoding.ASCII.GetString(headerBytes.GetBuffer(), (int)headerBytes.Length - 4, 4) == "\r\n\r\n") break;
                }
                var header = Encoding.ASCII.GetString(headerBytes.ToArray());
                var lengthLine = header.Split("\r\n").First(x => x.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase));
                var length = int.Parse(lengthLine[(lengthLine.IndexOf(':') + 1)..].Trim());
                var bytes = new byte[length];
                await stream.ReadExactlyAsync(bytes, timeout.Token);
                var body = Encoding.UTF8.GetString(bytes);
                var response = Encoding.UTF8.GetBytes(body.StartsWith('[') ? body : "[" + body + "]");
                await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {response.Length}\r\nConnection: close\r\n\r\n"), timeout.Token);
                await stream.WriteAsync(response, timeout.Token);
                await stream.FlushAsync(timeout.Token);
                return body;
            }, timeout.Token);
            var client = new Supabase.Postgrest.Client($"http://127.0.0.1:{port}");
            var result = await (insert ? client.Table<TripSupabase>().Insert(trip) : client.Table<TripSupabase>().Update(trip)).WaitAsync(timeout.Token);
            using var reader = new JsonTextReader(new StringReader(await capture)) { DateParseHandling = DateParseHandling.None };
            var body = JToken.Load(reader);
            return (body is JArray rows ? (JObject)rows.Single() : (JObject)body, result.Models.Single());
        }
        finally { listener.Stop(); }
    }
}
