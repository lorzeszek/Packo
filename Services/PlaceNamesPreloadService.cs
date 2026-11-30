using Packo.Repositories.Interfaces;
using Packo.Services.Interfaces;

namespace Packo.Services;

// Warms only IDs already chosen by this account. It never discovers new places,
// downloads photos, writes Google content to disk, or holds up app startup/sync.
public sealed class PlaceNamesPreloadService(ITripPlacesRepository repository, IPlaceSuggestionService places,
    TripPlacesSessionCache cache, ISessionService session, Func<bool> isOnline) : IPlaceNamesPreloadService
{
    private readonly object _gate = new();
    private Task _run = Task.CompletedTask;
    private CancellationTokenSource? _request;
    private volatile bool _active = true;
    private (string? Local, string? Remote, string Language, long Generation) _scope;

    public Task PrefetchAsync()
    {
        lock (_gate)
        {
            if (!_active || !isOnline() || !session.IsAuthenticated || session.GlobalIsBusy || string.IsNullOrWhiteSpace(session.LocalUserId))
                return Task.CompletedTask;
            var scope = (session.LocalUserId, session.UserId, LocalizationResourceManager.Instance.CurrentLanguage, cache.Generation);
            if (_request is not null && _scope == scope) return _run;
            _request?.Cancel();
            _scope = scope;
            var request = new CancellationTokenSource(TimeSpan.FromMinutes(2));
            _request = request;
            return _run = LoadAsync(request, scope);
        }
    }

    private async Task LoadAsync(CancellationTokenSource request,
        (string? Local, string? Remote, string Language, long Generation) scope)
    {
        // Return control before even reading SQLite so optional warming never
        // becomes part of the startup or synchronization critical path.
        await Task.Yield();
        var token = request.Token;
        bool IsCurrent() => _active && !token.IsCancellationRequested && isOnline() && session.IsAuthenticated && !session.GlobalIsBusy
            && scope.Local == session.LocalUserId && scope.Remote == session.UserId && scope.Generation == cache.Generation
            && scope.Language == LocalizationResourceManager.Instance.CurrentLanguage;
        try
        {
            var attempted = new HashSet<string>(StringComparer.Ordinal);
            while (IsCurrent())
            {
                // Re-read local IDs so clearing/removing Saved also removes queued work.
                var ids = await repository.GetSavedGooglePlaceIdsAsync(scope.Local!).WaitAsync(token);
                if (!IsCurrent()) return;
                var id = ids.FirstOrDefault(id => !attempted.Contains(id) && cache.GetPlace(id, scope.Language) is null);
                if (id is null) return;
                attempted.Add(id);
                try
                {
                    await cache.GetOrLoadPlaceAsync(id, scope.Language, scope.Generation,
                        callToken => places.GetSummaryAsync(id, scope.Language, callToken), token);
                }
                catch (PlacesApiException ex) when (ex.Code == "place_not_found") { }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            // A limit or failure stops the batch. Saved can explicitly retry later.
            System.Diagnostics.Debug.WriteLine($"Saved place names prefetch: {ex.GetType().Name}");
        }
        finally
        {
            lock (_gate)
            {
                if (ReferenceEquals(_request, request)) _request = null;
                request.Dispose();
            }
        }
    }

    public void Cancel() { lock (_gate) { _request?.Cancel(); _request = null; } }
    public void SetActive(bool active) { lock (_gate) { _active = active; if (!active) Cancel(); } }
}
