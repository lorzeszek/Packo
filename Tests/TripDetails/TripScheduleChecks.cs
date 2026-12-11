using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Packo.Helpers;
using Packo.Models.DTO;
using Packo.Models.Enums;
using Packo.Models.Supabase;
using Packo.Repositories.Interfaces;
using Packo.Services.Interfaces;
using Packo.Services.ResponseObjects;
using Packo.ViewModels;

internal static class TripScheduleChecks
{
    public static async Task RunAsync()
    {
        CheckStartingSoon();
        var day = new DateTime(2026, 11, 4);
        var tokyoTrip = Trip(day.AddHours(16), day.AddHours(20));
        tokyoTrip.TimeZoneId = "Asia/Tokyo";
        var tokyoVm = new TripViewModel(tokyoTrip, new Clock(day.AddHours(8)));
        Check(tokyoVm.Status == TripStatus.Current, "Trip status respects its zone while the device is in another zone");
        var changedZone = Trip(day.AddHours(16), day.AddHours(20));
        changedZone.TimeZoneId = "Europe/Warsaw";
        tokyoVm.UpdateFromTrip(changedZone);
        Check(tokyoVm.TripModel.TimeZoneId == "Europe/Warsaw" && tokyoVm.Status == TripStatus.Upcoming,
            "Editing a trip zone updates its existing tile and clock");
        var clock = new Clock(day.AddHours(8));
        var morning = new TripViewModel(Trip(day.AddHours(9), day.AddHours(11)), clock);
        var afternoon = new TripViewModel(Trip(day.AddHours(16), day.AddHours(19)), clock);
        Check(morning.Status == TripStatus.Upcoming && afternoon.Status == TripStatus.Upcoming,
            "Two trips on the same day remain upcoming before their individual start times");
        Check(morning.TripCountdown.Contains("09:00"), "An upcoming trip today shows its actual start time");
        var notifications = new HashSet<string?>();
        morning.PropertyChanged += (_, e) => notifications.Add(e.PropertyName);
        clock.Now = day.AddHours(9);
        morning.RefreshSchedule();
        afternoon.RefreshSchedule();
        Check(morning.Status == TripStatus.Current && afternoon.Status == TripStatus.Upcoming,
            "Exactly at the start only the first trip becomes current");
        Check(morning.TripCountdown.Contains("11:00"), "A current trip ending today shows its actual end time");
        Check(notifications.Contains(nameof(TripViewModel.StatusLabel)) && notifications.Contains(nameof(TripViewModel.IsCompleted)),
            "Clock updates notify the status bindings without reopening the screen");
        clock.Now = day.AddHours(11);
        morning.RefreshSchedule();
        afternoon.RefreshSchedule();
        Check(morning.IsCompleted && morning.TripCountdown == "TripEnded" && afternoon.Status == TripStatus.Upcoming,
            "Exactly at the end a same-day trip is completed while the later trip stays upcoming");
        clock.Now = day.AddHours(16);
        afternoon.RefreshSchedule();
        Check(afternoon.Status == TripStatus.Current && afternoon.StatusLabel == "TripStatusCurrent",
            "The afternoon trip becomes current at its own start time");
        clock.Now = day.AddHours(19);
        afternoon.RefreshSchedule();
        Check(afternoon.IsCompleted && afternoon.StatusLabel == "PastTrip",
            "The second trip receives the same completed label used by the list and details");
        Check(morning.TripDatesRange.Contains("09:00") && morning.TripDatesRange.Contains("11:00"),
            "Trip summaries show both times for trips on a single date");
        var crossYear = new TripViewModel(Trip(new(2026, 12, 31, 23, 30, 0), new(2027, 1, 1, 1, 15, 0)), clock);
        Check(crossYear.TripDatesRange.Contains("2026") && crossYear.TripDatesRange.Contains("2027")
            && crossYear.TripDatesRange.Contains("23:30") && crossYear.TripDatesRange.Contains("01:15"),
            "Overnight trips spanning years retain both dates and times");
        var endOnly = TripSchedule.FormatRange(null, day.AddHours(11));
        Check(TripSchedule.FormatRange(null, null) == string.Empty && endOnly.Contains("11:00")
            && endOnly == TripSchedule.FormatRange(day.AddHours(11), null),
            "Trips with incomplete schedules show only the date that is available");
        Check(TripSchedule.GetStatus(null, null, clock.Now) == TripStatus.Unknown,
            "Incomplete historical dates cannot be labelled as a current trip");

        var repository = new Trips();
        var classification = new Classification();
        var form = Form(repository, classification);
        Check(form.TimeZoneIds.Count == 1 && form.TimeZoneIds[0] == form.SelectedTimeZoneId,
            "Opening the trip form needs only the selected zone, before loading the full catalog");
        Check(form.StartTime == TimeSpan.Zero && form.EndTime == new TimeSpan(23, 59, 0),
            "New trips retain the familiar full-day defaults");
        form.Destination = "Same-day trip";
        form.StartDate = DateTime.Today.AddDays(2);
        form.EndDate = form.StartDate;
        form.StartTime = new(9, 15, 0);
        form.EndTime = new(17, 45, 0);
        Check(form.CreateTripCommand.CanExecute(null) && !form.HasScheduleError,
            "A same-day trip with a later end time can be saved");
        form.EndTime = form.StartTime;
        Check(!form.CreateTripCommand.CanExecute(null) && form.HasScheduleError,
            "Equal start and end times disable saving and expose a validation message");
        form.EndTime = new(8, 0, 0);
        Check(!form.CreateTripCommand.CanExecute(null), "An end earlier than the start is rejected");
        form.EndTime = new(17, 45, 0);
        await form.CreateTripCommand.ExecuteAsync(null);
        Check(repository.Added!.StartDate == form.StartDate.AddHours(9).AddMinutes(15)
            && repository.Added.EndDate == form.StartDate.AddHours(17).AddMinutes(45)
            && classification.Start == repository.Added.StartDate && classification.End == repository.Added.EndDate,
            "Creation passes the selected timestamps to storage and trip classification");
        Check(Shell.Current.Route == $"../{StartViewModel.Route}" && ReferenceEquals(Shell.Current.Query?["trip"], repository.Added)
            && repository.Added.LocalTripId == 1,
            "Creation opens the saved trip's details with its assigned local identity");

        var existing = Trip(day.AddHours(13).AddMinutes(20), day.AddHours(18).AddMinutes(50));
        existing.TimeZoneId = "Asia/Tokyo";
        existing.LocalTripId = 7;
        existing.RemoteTripId = 70;
        existing.CoverImagePath = "trip-cover.png";
        existing.ChildrenAges = [4, 9];
        existing.Participants = [new(70, "remote", true, "Owner", "")];
        var edit = Form(repository, classification);
        edit.ApplyQueryAttributes(new Dictionary<string, object> { ["editTrip"] = existing });
        Check(edit.SelectedTimeZoneId == "Asia/Tokyo" && edit.TimeZoneIds.Contains("Asia/Tokyo")
            && edit.TimeZoneIds.Count <= 2,
            "Editing shows the trip's zone immediately, even when it differs from the device zone");
        // Model the Picker clearing its two-way selection when ItemsSource is replaced.
        edit.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(edit.TimeZoneIds)) edit.SelectedTimeZoneId = null!;
        };
        await edit.LoadTimeZonesAsync();
        Check(edit.TimeZoneIds.Count > 2 && edit.SelectedTimeZoneId == "Asia/Tokyo",
            "Loading all zones preserves the selection after the Picker resets its binding");
        var anotherEdit = Form(repository, classification);
        anotherEdit.ApplyQueryAttributes(new Dictionary<string, object> { ["editTrip"] = existing });
        await anotherEdit.LoadTimeZonesAsync();
        Check(ReferenceEquals(edit.TimeZoneIds, anotherEdit.TimeZoneIds),
            "Reopening the trip editor reuses the cached time zone catalog");
        var aliasTrip = Trip(day, day.AddHours(1));
        aliasTrip.TimeZoneId = "US/Pacific";
        anotherEdit.ApplyQueryAttributes(new Dictionary<string, object> { ["editTrip"] = aliasTrip });
        await anotherEdit.LoadTimeZonesAsync();
        Check(anotherEdit.TimeZoneIds.Contains("US/Pacific") && anotherEdit.SelectedTimeZoneId == "US/Pacific",
            "Loading the catalog keeps a saved zone alias available and selected");
        Check(edit.StartTime == new TimeSpan(13, 20, 0) && edit.EndTime == new TimeSpan(18, 50, 0),
            "Editing restores existing clock times instead of resetting them to full-day defaults");
        edit.StartTime = new(14, 10, 0);
        var classificationCalls = classification.Calls;
        Check(existing.StartDate!.Value.TimeOfDay == new TimeSpan(13, 20, 0),
            "Changing an unsaved time does not mutate the trip being displayed");
        await edit.CreateTripCommand.ExecuteAsync(null);
        await edit.EditCompletion;
        Check(classification.Calls == classificationCalls,
            "Changing only the clock time preserves the cover without another classification");
        Check(repository.Updated!.StartDate!.Value.TimeOfDay == new TimeSpan(14, 10, 0)
            && repository.Updated.EndDate!.Value.TimeOfDay == new TimeSpan(18, 50, 0),
            "Saving an edit persists both the changed start time and the unchanged end time");
        Check(repository.Updated.TimeZoneId == "Asia/Tokyo" && repository.Updated.LocalTripId == 7
            && repository.Updated.RemoteTripId == 70 && repository.Updated.CoverImagePath == "trip-cover.png"
            && repository.Updated.Participants.SequenceEqual(existing.Participants)
            && repository.Updated.ChildrenAges.SequenceEqual([4, 9]),
            "The fast edit snapshot preserves the zone, trip identity, cover and participants when saved");
        existing.SelectedTransportTypes = ["Car"];
        var draft = existing.CopyForEditing();
        draft.ChildrenAges[0] = 12;
        draft.SelectedTransportTypes.Clear();
        draft.Participants.Clear();
        Check(existing.ChildrenAges.SequenceEqual([4, 9])
            && existing.SelectedTransportTypes.SequenceEqual(["Car"]) && existing.Participants.Count == 1,
            "Changing an edit snapshot's collections leaves the original trip untouched");
        var legacy = Trip(day, day.AddHours(23).AddMinutes(59));
        edit.ApplyQueryAttributes(new Dictionary<string, object> { ["editTrip"] = legacy });
        Check(edit.StartDateTime == legacy.StartDate && edit.EndDateTime == legacy.EndDate,
            "Historical 00:00–23:59 trips keep their original timestamps");

        var remote = Mappers.MapToTripSupabase(repository.Updated);
        Check(remote.StartDate!.Value.Kind == DateTimeKind.Unspecified && remote.EndDate!.Value.Kind == DateTimeKind.Unspecified,
            "Supabase timestamp fields are sent as wall-clock values without a false UTC marker");
        var settings = Supabase.Postgrest.Client.SerializerSettings(new Supabase.Postgrest.ClientOptions());
        var json = JsonConvert.SerializeObject(remote, settings);
        using var reader = new JsonTextReader(new StringReader(json)) { DateParseHandling = DateParseHandling.None };
        var payload = JObject.Load(reader);
        Check(payload["StartDate"]!.Value<string>()!.Contains("14:10:00")
            && !payload["StartDate"]!.Value<string>()!.EndsWith('Z'),
            "The real Postgrest serializer preserves the chosen hour without a timezone suffix");
        var returned = JsonConvert.DeserializeObject<TripSupabase>(json, settings)!;
        var local = Mappers.MapToTripDTO(returned);
        Check(local.StartDate == repository.Updated.StartDate && local.EndDate == repository.Updated.EndDate,
            "Supabase serialization and mapping round-trip both selected timestamps unchanged");

        var coverEdit = Form(repository, classification);
        var coverSource = existing.CopyForEditing();
        coverSource.SelectedTransportTypes = [];
        coverEdit.ApplyQueryAttributes(new Dictionary<string, object> { ["editTrip"] = coverSource });
        coverEdit.Destination = "Phuket";
        coverEdit.StartDate = new(2027, 12, 4);
        coverEdit.EndDate = new(2027, 12, 12);
        coverEdit.SelectedTripTypeOption = coverEdit.TripTypeOptions.Single(option => option.Value == TripType.Wellness);
        await coverEdit.CreateTripCommand.ExecuteAsync(null);
        await coverEdit.EditCompletion;
        Check(classification.Calls == classificationCalls + 1 && classification.Destination == "Phuket"
            && classification.Start.Date == new DateTime(2027, 12, 4) && classification.End.Date == new DateTime(2027, 12, 12)
            && classification.TripType == TripType.Wellness,
            "Editing destination, calendar dates or purpose reclassifies the saved snapshot in the background");
        await coverEdit.CreateTripCommand.ExecuteAsync(null);
        await coverEdit.EditCompletion;
        Check(classification.Calls == classificationCalls + 1,
            "Saving unchanged trip details does not repeat the optional cover request");
    }

    private static void CheckStartingSoon()
    {
        var start = new DateTime(2026, 12, 12, 10, 30, 30);
        var clock = new Clock(start.AddHours(-24).AddSeconds(-1));
        var trip = new TripViewModel(Trip(start, start.AddDays(2)), clock);
        Check(!trip.IsStartingSoon && trip.StatusLabel == "TripStatusUpcoming",
            "More than 24 hours before departure the ordinary upcoming badge is shown");

        var notifications = new HashSet<string?>();
        trip.PropertyChanged += (_, e) => notifications.Add(e.PropertyName);
        clock.Now = start.AddHours(-24);
        var regroup = trip.RefreshSchedule();
        Check(trip.IsStartingSoon && trip.StatusLabel == "TripStatusStartingSoon" && !regroup,
            "Exactly 24 hours before departure the badge changes within the same minute without regrouping");
        Check(notifications.Contains(nameof(TripViewModel.StatusLabel))
            && notifications.Contains(nameof(TripViewModel.IsStartingSoon)),
            "The tile and details bindings are notified when the soon badge and accent become active");

        clock.Now = start.AddSeconds(-1);
        trip.RefreshSchedule();
        Check(trip.IsStartingSoon, "The soon badge remains visible until the trip's start time");
        notifications.Clear();
        clock.Now = start;
        trip.RefreshSchedule();
        Check(!trip.IsStartingSoon && trip.StatusLabel == "TripStatusCurrent"
            && notifications.Contains(nameof(TripViewModel.IsStartingSoon)),
            "At the exact start time the ordinary current badge and its usual colors return");

        var edited = Trip(start.AddDays(3), start.AddDays(5));
        trip.UpdateFromTrip(edited);
        Check(!trip.IsStartingSoon && trip.StatusLabel == "TripStatusUpcoming",
            "Moving departure beyond 24 hours resets the soon badge on an existing trip");
        edited.StartDate = start.AddHours(1);
        trip.UpdateFromTrip(edited);
        Check(trip.IsStartingSoon, "Moving departure into the last 24 hours updates the existing badge");

        var tokyo = Trip(start, start.AddDays(2));
        tokyo.TimeZoneId = "Asia/Tokyo";
        clock.Now = start.AddHours(-30);
        var zoned = new TripViewModel(tokyo, clock);
        Check(zoned.IsStartingSoon, "The 24-hour badge uses the trip's saved time zone");
        Check(!new TripViewModel(new TripDTO(), clock).IsStartingSoon,
            "Trips without a start date do not show the soon badge");
        clock.Now = start.AddDays(3);
        zoned.RefreshSchedule();
        Check(!zoned.IsStartingSoon && zoned.StatusLabel == "PastTrip",
            "Completed trips retain their ordinary badge");
    }

    private static TripDTO Trip(DateTime start, DateTime end) => new()
    {
        Destination = "Trip", LocalUserId = "local", RemoteUserId = "remote",
        StartDate = start, EndDate = end
    };
    private static TripSetupViewModel Form(Trips repository, Classification classification)
        => new(null!, null!, new Session(), null!, repository, null!, classification);
    private static void Check(bool passed, string message)
    {
        if (!passed) throw new Exception(message);
        Console.WriteLine($"PASS: {message}");
    }
    private sealed class Clock(DateTime now) : TimeProvider
    {
        public DateTime Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => new(DateTime.SpecifyKind(Now, DateTimeKind.Utc));
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }
    private sealed class Trips : ITripRepository
    {
        public event Action<TripDTO, string>? TripChanged { add { } remove { } }
        public TripDTO? Added { get; private set; }
        public TripDTO? Updated { get; private set; }
        public Task<int> AddTripAsync(TripDTO trip, bool deferRemoteSync = false) { Added = trip; return Task.FromResult(1); }
        public Task UpdateTripAsync(TripDTO trip, bool deferRemoteSync = false) { Updated = trip; return Task.CompletedTask; }
        public Task DeleteTripAsync(TripDTO trip) => Task.CompletedTask;
    }
    private sealed class Classification : ITripClassificationService
    {
        public int Calls { get; private set; }
        public string? Destination { get; private set; }
        public TripType TripType { get; private set; }
        public DateTime Start { get; private set; }
        public DateTime End { get; private set; }
        public Task<TripClassificationData> ClassifyTripAsync(string destination, DateTime start, DateTime end, List<string> transports, Packo.Models.Enums.TripType tripType = Packo.Models.Enums.TripType.Leisure)
        {
            Calls++;
            Destination = destination;
            TripType = tripType;
            Start = start;
            End = end;
            return Task.FromResult(new TripClassificationData { CoverTheme = "big_city" });
        }
    }
}
