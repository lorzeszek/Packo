internal sealed class NoPlaceNamesPreloadService : Packo.Services.Interfaces.IPlaceNamesPreloadService
{
    public Task PrefetchAsync() => Task.CompletedTask;
    public void Cancel() { }
    public void SetActive(bool active) { }
}
