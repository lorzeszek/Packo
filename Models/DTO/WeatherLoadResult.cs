namespace Packo.Models.DTO;

public sealed record WeatherLoadResult(
    IReadOnlyList<DestinationWeatherDTO> Forecasts,
    IReadOnlyList<string> UnavailableDestinations,
    bool IsOffline = false)
{
    public bool HasFailures => UnavailableDestinations.Count > 0;
}
