using System.Globalization;
using Packo.Helpers;
using Packo.Models.Enums;
using Packo.Services;
using Packo.Services.Interfaces;
using Packo.Services.ResponseObjects;
using Packo.Models.DTO;
using Packo.ViewModels;

internal static class TripCoverChecks
{
    public static async Task RunAsync()
    {
        var lake = Profile("lake", "four_seasons", "north");
        foreach (var (month, expected) in new[]
        {
            (4, CoverThemeType.nature_spring), (7, CoverThemeType.nature_summer),
            (10, CoverThemeType.nature_autumn), (12, CoverThemeType.nature_winter)
        })
            Check(Resolve(lake, month) == expected, $"A Polish lakeside trip in month {month} uses the local season without palms");

        Check(Resolve(Profile("coast", "warm_year_round", "north"), 12) == CoverThemeType.summer_beach_01,
            "A tropical coastal destination such as Phuket stays warm in December");
        Check(Resolve(Profile("city", "warm_year_round", "north"), 12) == CoverThemeType.weekend_city_break,
            "A tropical city such as Bangkok does not become a beach");
        Check(Resolve(Profile("coast", "four_seasons", "north"), 7) == CoverThemeType.coast_temperate
            && Resolve(Profile("coast", "four_seasons", "north"), 12) == CoverThemeType.coast_temperate,
            "The Baltic coast uses palm-free artwork in summer and winter");
        Check(Resolve(Profile("city", "four_seasons", "south"), 12) == CoverThemeType.weekend_city_break
            && Resolve(Profile("city", "four_seasons", "south"), 7) == CoverThemeType.city_winter
            && Resolve(Profile("city", "four_seasons", "south"), 4) == CoverThemeType.city_autumn
            && Resolve(Profile("city", "four_seasons", "south"), 10) == CoverThemeType.city_spring,
            "All four calendar seasons are reversed in the southern hemisphere");
        Check(Resolve(Profile("city", "mild_winter", "north"), 12) == CoverThemeType.big_city,
            "A mild Mediterranean winter does not imply snow or a tropical beach");
        Check(Resolve(Profile("mountains", "cold_year_round", "south"), 12) == CoverThemeType.mountains_winter,
            "Persistently cold high-altitude destinations override the calendar season");
        Check(Resolve(Profile("mountains", "four_seasons", "north"), 10) == CoverThemeType.mountains_summer_02,
            "Mountain shoulder seasons preserve the mountain setting rather than becoming a lowland lake");
        Check(Resolve(lake, 12, TripType.Camping) == CoverThemeType.nature_winter
            && Resolve(lake, 12, TripType.RoadTrip) == CoverThemeType.nature_winter
            && Resolve(lake, 7, TripType.Camping) == CoverThemeType.camping
            && Resolve(lake, 7, TripType.RoadTrip) == CoverThemeType.road_trip,
            "Camping and driving purposes cannot force summer scenery on a winter destination");
        Check(Resolve(new(), 12) == CoverThemeType.big_city
            && Resolve(Profile("lake", "four_seasons", "unknown"), 12) == CoverThemeType.big_city
            && Resolve(Profile("invalid", "warm_year_round", "north"), 12) == CoverThemeType.big_city,
            "Unknown, ambiguous or invalid destination facts use neutral artwork");
        Check(CoverThemeResolver.Resolve(lake, new(2026, 11, 29), new(2026, 12, 9), TripType.Leisure)
                == CoverThemeType.nature_winter
            && CoverThemeResolver.Resolve(lake, new(2026, 12, 29), new(2027, 1, 7), TripType.Leisure)
                == CoverThemeType.nature_winter,
            "Trips across a month, season or year use their middle local calendar day");
        Check((int)CoverThemeType.big_city == 0 && (int)CoverThemeType.weekend_city_break == 9
            && (int)CoverThemeType.coast_temperate == 17,
            "Adding seasonal covers preserves historical SQLite enum identifiers");

        var ai = new AI { Response = """
            Here is the profile:
            ```json
            {"destinationKind":"lake","climate":"four_seasons","hemisphere":"north","coverTheme":"summer_beach_01"}
            ```
            """ };
        var service = new TripClassificationService(ai);
        var oldCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("ar-SA");
            var result = await service.ClassifyTripAsync("Ostróda", new(2026, 12, 1), new(2026, 12, 10), ["Car"], TripType.ActiveAndSport);
            Check(result.CoverTheme == "nature_winter" && ai.Prompt!.Contains("2026-12-01")
                && ai.Prompt.Contains("2026-12-10") && ai.Prompt.Contains("ActiveAndSport") && ai.Prompt.Contains("Ostróda"),
                "Classification receives actual destination dates and purpose and cannot choose an incompatible cover");
        }
        finally { CultureInfo.CurrentCulture = oldCulture; }

        foreach (var response in new[] { "", "summer_beach_01", "{broken}", "{\"coverTheme\":\"summer_beach_01\"}",
            "{\"destinationKind\":null,\"climate\":null,\"hemisphere\":null}",
            "{\"destinationKind\":\"lake\",\"climate\":[],\"hemisphere\":\"north\"}" })
        {
            ai.Response = response;
            Check((await service.ClassifyTripAsync("Unknown", new(2026, 12, 1), new(2026, 12, 8), [])).CoverTheme == "big_city",
                "Malformed or legacy classification output cannot sneak in a tropical cover");
        }
        var calls = ai.Calls;
        foreach (var (type, cover) in new[]
        {
            (TripType.WinterSports, CoverThemeType.winter_sports),
            (TripType.Wellness, CoverThemeType.wellness_retreat),
            (TripType.Family, CoverThemeType.family_trip),
            (TripType.Romantic, CoverThemeType.romantic_escape),
            (TripType.FestivalOrEvent, CoverThemeType.festival_event),
            (TripType.Celebration, CoverThemeType.celebration),
            (TripType.Business, CoverThemeType.business_trip)
        })
        {
            Check((await service.ClassifyTripAsync("Unknown", new(2026, 12, 1), new(2026, 12, 8), [], type)).CoverTheme
                    == cover.ToString() && ai.Calls == calls
                && Resolve(lake, 12, type) == cover && Resolve(lake, 7, type) == cover,
                $"{type} uses its purpose artwork immediately, in either season, without an AI request");
            var oldTrip = new TripViewModel(new TripDTO { TripType = type, CoverTheme = CoverThemeType.summer_beach_01 });
            Check(oldTrip.CoverImageSource == cover + ".jpg" && oldTrip.CoverThumbnailSource == cover + "_thumb.jpg",
                $"Existing {type} trips use matching purpose images and smaller list thumbnails");
        }
        var invalidCover = new TripViewModel(new TripDTO { CoverTheme = (CoverThemeType)999 });
        Check(invalidCover.CoverImageSource == "big_city.jpg" && invalidCover.CoverThumbnailSource == "big_city_thumb.jpg",
            "An unknown stored cover identifier uses valid neutral detail and thumbnail assets");
    }

    private static TripClassificationData Profile(string kind, string climate, string hemisphere) =>
        new() { DestinationKind = kind, Climate = climate, Hemisphere = hemisphere };
    private static CoverThemeType Resolve(TripClassificationData profile, int month, TripType type = TripType.Leisure) =>
        CoverThemeResolver.Resolve(profile, new(2026, month, 5), new(2026, month, 12), type);
    private static void Check(bool passed, string message)
    {
        if (!passed) throw new Exception(message);
        Console.WriteLine("PASS: " + message);
    }

    private sealed class AI : IAIService
    {
        public string Response { get; set; } = "";
        public string? Prompt { get; private set; }
        public int Calls { get; private set; }
        public Task<string> GetCompletionAsync(string prompt)
        {
            Calls++;
            Prompt = prompt;
            return Task.FromResult(Response);
        }
    }
}
