using Packo.Models;
using Packo.Services.Interfaces;
using System.Text.Json;

namespace Packo.Services;

// One transient image per place. Only the current viewport supplies work; scrolling
// replaces the queue instead of starting a request for every search result.
public sealed class PlaceThumbnailLoader(IPlaceSuggestionService service)
{
    private readonly Dictionary<string, TripPlacePhotoPreview> _loaded = [];
    private readonly HashSet<string> _attempted = [];
    private IReadOnlyList<TripPlacePhoto> _visible = [];
    private CancellationTokenSource? _request;
    private long _generation;
    private bool _stopped;
    private int _bytes;
    private const int MemoryLimit = 12 * 1024 * 1024;

    public event Action<TripPlacePhotoPreview>? Loaded;
    public Task Pending { get; private set; } = Task.CompletedTask;
    public TripPlacePhotoPreview? Get(TripPlacePhoto? photo) => photo is null ? null : _loaded.GetValueOrDefault(photo.Reference);

    public void SetVisible(IEnumerable<TripPlace> places)
    {
        _visible = places.Where(x => x.IsGoogle).Select(x => x.Thumbnail)
            .OfType<TripPlacePhoto>().Where(x => !string.IsNullOrWhiteSpace(x.Reference))
            .DistinctBy(x => x.Reference).ToArray();
        Start();
    }

    private void Start()
    {
        if (_request is not null || _stopped || !_visible.Any(x => !_attempted.Contains(x.Reference))) return;
        _request = new CancellationTokenSource();
        Pending = LoadAsync(_request, _generation);
    }

    private async Task LoadAsync(CancellationTokenSource request, long generation)
    {
        // Let the list finish binding and painting before starting image traffic.
        await Task.Yield();
        var consecutiveFailures = 0;
        try
        {
            while (!request.IsCancellationRequested && generation == _generation && !_stopped)
            {
                var photo = _visible.FirstOrDefault(x => !_attempted.Contains(x.Reference));
                if (photo is null) return;
                _attempted.Add(photo.Reference);
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(request.Token);
                timeout.CancelAfter(TimeSpan.FromSeconds(25));
                try
                {
                    var bytes = await service.GetPhotoAsync(photo.Reference, timeout.Token);
                    request.Token.ThrowIfCancellationRequested();
                    if (generation != _generation) return;
                    if (bytes is not { Length: > 0 }) continue;
                    if (_bytes + bytes.Length > MemoryLimit)
                    {
                        _stopped = true;
                        return;
                    }
                    var preview = new TripPlacePhotoPreview(photo, bytes);
                    _loaded[photo.Reference] = preview;
                    _bytes += bytes.Length;
                    consecutiveFailures = 0;
                    Loaded?.Invoke(preview);
                }
                catch (OperationCanceledException) when (request.IsCancellationRequested) { throw; }
                catch (Exception ex)
                {
                    if (generation != _generation) return;
                    // Skip a broken individual image without retrying its paid request.
                    // Quota/auth/network failures stop immediately; repeated upstream
                    // failures stop after three images to avoid draining the allowance.
                    var imageFailure = ex is PlacesApiException { Code: "place_not_found" or "unavailable" }
                        or JsonException or InvalidDataException;
                    _stopped = !imageFailure || ++consecutiveFailures >= 3;
                    System.Diagnostics.Debug.WriteLine($"Place thumbnail: {(ex as PlacesApiException)?.Code ?? ex.GetType().Name}");
                }
            }
        }
        catch (OperationCanceledException) { }
        finally
        {
            _request = null;
            request.Dispose();
            Start();
        }
    }

    public void Suspend()
    {
        _visible = [];
        _request?.Cancel();
    }

    public void Reset()
    {
        Suspend();
        _generation++;
        _loaded.Clear();
        _attempted.Clear();
        _stopped = false;
        _bytes = 0;
    }
}
