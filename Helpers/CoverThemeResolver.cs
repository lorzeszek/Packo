using Packo.Models.Enums;
using Packo.Services.ResponseObjects;

namespace Packo.Helpers;

/// <summary>Chooses artwork from destination climate and travel dates, never today's weather.</summary>
public static class CoverThemeResolver
{
    // No location is known yet. Avoid promising either tropical heat or snow.
    public static CoverThemeType ResolveFallback(TripType tripType) => tripType switch
    {
        TripType.Business => CoverThemeType.business_trip,
        TripType.WinterSports => CoverThemeType.winter_sports,
        TripType.Wellness => CoverThemeType.wellness_retreat,
        TripType.Family => CoverThemeType.family_trip,
        TripType.Romantic => CoverThemeType.romantic_escape,
        TripType.FestivalOrEvent => CoverThemeType.festival_event,
        TripType.Celebration => CoverThemeType.celebration,
        _ => CoverThemeType.big_city
    };

    // These illustrations show a specific activity or a season-neutral interior.
    // Outdoor purposes such as Camping and RoadTrip still need the local climate.
    public static bool HasDedicatedCover(TripType tripType) => tripType is
        TripType.Business or TripType.WinterSports or TripType.Wellness or TripType.Family
        or TripType.Romantic or TripType.FestivalOrEvent or TripType.Celebration;

    public static CoverThemeType Resolve(TripClassificationData destination, DateTime start, DateTime end, TripType tripType)
    {
        if (HasDedicatedCover(tripType))
            return ResolveFallback(tripType);

        var season = GetSeason(destination, start, end);
        var kind = Normalize(destination.DestinationKind);
        if (season == Season.Unknown || kind is not ("city" or "coast" or "lake" or "mountains" or "nature"))
            return ResolveFallback(tripType);

        if (tripType == TripType.Camping)
            return season == Season.Summer ? CoverThemeType.camping : NatureCover(season);
        if (tripType == TripType.RoadTrip)
            return season == Season.Summer ? CoverThemeType.road_trip : NatureCover(season);

        return kind switch
        {
            "city" => season switch
            {
                Season.Spring => CoverThemeType.city_spring,
                Season.Autumn => CoverThemeType.city_autumn,
                Season.Winter => CoverThemeType.city_winter,
                Season.Summer => CoverThemeType.weekend_city_break,
                _ => CoverThemeType.big_city
            },
            // Palm-tree artwork is reserved for a positively identified tropical coast.
            // A lake, even in summer, must never turn into a tropical beach.
            "coast" => Normalize(destination.Climate) == "warm_year_round"
                ? CoverThemeType.summer_beach_01 : CoverThemeType.coast_temperate,
            "mountains" => season switch
            {
                Season.Winter => CoverThemeType.mountains_winter,
                Season.Summer or Season.Mild => CoverThemeType.mountains_summer_01,
                // The evergreen alpine scene also fits the shoulder seasons.
                _ => CoverThemeType.mountains_summer_02
            },
            _ => NatureCover(season)
        };
    }

    private static CoverThemeType NatureCover(Season season) => season switch
    {
        Season.Spring => CoverThemeType.nature_spring,
        Season.Autumn => CoverThemeType.nature_autumn,
        Season.Winter => CoverThemeType.nature_winter,
        _ => CoverThemeType.nature_summer
    };

    private static Season GetSeason(TripClassificationData destination, DateTime start, DateTime end)
    {
        if (end.Date < start.Date)
            return Season.Unknown;

        var climate = Normalize(destination.Climate);
        if (climate == "warm_year_round") return Season.Summer;
        if (climate == "cold_year_round") return Season.Winter;
        if (climate is not ("four_seasons" or "mild_winter")) return Season.Unknown;

        var hemisphere = Normalize(destination.Hemisphere);
        if (hemisphere is not ("north" or "south")) return Season.Unknown;

        // Use the middle calendar day for stays crossing a season or year boundary.
        // Trip dates are local wall-clock dates; the device's time zone is irrelevant.
        var month = start.Date.AddDays((end.Date - start.Date).Days / 2).Month;
        if (hemisphere == "south") month = (month + 5) % 12 + 1;

        var season = month switch
        {
            3 or 4 or 5 => Season.Spring,
            6 or 7 or 8 => Season.Summer,
            9 or 10 or 11 => Season.Autumn,
            _ => Season.Winter
        };
        return climate == "mild_winter" && season == Season.Winter ? Season.Mild : season;
    }

    private static string Normalize(string? value) => value?.Trim().ToLowerInvariant() ?? "unknown";
    private enum Season { Unknown, Spring, Summer, Autumn, Winter, Mild }
}
