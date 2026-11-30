namespace Packo.Services.Interfaces;

public interface IPlaceNamesPreloadService
{
    Task PrefetchAsync();
    void Cancel();
    void SetActive(bool active);
}
