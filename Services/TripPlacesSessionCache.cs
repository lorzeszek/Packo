using System.ComponentModel;
using Packo.Models;
using Packo.Models.DTO;
using Packo.Services.Interfaces;

namespace Packo.Services;

public sealed record TripPlacesSessionSnapshot(
    string SuggestionsContext, IReadOnlyList<TripPlace> Suggestions, IReadOnlyList<TripPlace> LivePlaces,
    string? SearchBatchContext, IReadOnlyList<string> SavedAtSearch,
    bool ShowSaved, SavedPlacesSort Sort);

// Shared by pages, never serialized. Closing the process or changing accounts
// discards fetched Google content. SQLite remains the source of saved user data.
public sealed class TripPlacesSessionCache : IDisposable
{
    private readonly ISessionService _session;
    private readonly Dictionary<(int Trip, string Context), TripPlacesSessionSnapshot> _entries = [];
    private readonly List<(int Trip, string Context)> _recent = [];
    private readonly Dictionary<(string Language, string Id), TripPlace> _places = [];
    private readonly Dictionary<(string Language, string Id), PendingName> _pendingNames = [];
    private SemaphoreSlim _nameGate = new(1, 1);
    private readonly object _gate = new();
    private (string? Local, string? Remote) _owner;
    private long _generation;
    private const int Capacity = 32;

    public TripPlacesSessionCache(ISessionService session)
    {
        _session = session;
        _owner = (session.LocalUserId, session.UserId);
        if (session is INotifyPropertyChanged changes) changes.PropertyChanged += SessionChanged;
    }

    public TripPlacesSessionSnapshot? Get(TripDTO trip, string context)
    {
        lock (_gate)
        {
            EnsureOwner();
            var key = (trip.LocalTripId, context);
            if (trip.LocalUserId != _owner.Local || !_entries.TryGetValue(key, out var entry)) return null;
            Touch(key);
            return entry;
        }
    }

    public long Generation { get { lock (_gate) { EnsureOwner(); return _generation; } } }

    public TripPlace? GetPlace(string placeId, string language)
    {
        lock (_gate) { EnsureOwner(); return _places.GetValueOrDefault((language, placeId)); }
    }

    public Task<TripPlace?> GetOrLoadPlaceAsync(string placeId, string language, long generation,
        Func<CancellationToken, Task<TripPlace?>> load, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var key = (language, placeId);
        PendingName pending;
        SemaphoreSlim nameGate;
        var start = false;
        lock (_gate)
        {
            EnsureOwner();
            if (generation != _generation) return Task.FromCanceled<TripPlace?>(new CancellationToken(true));
            if (_places.TryGetValue(key, out var cached)) return Task.FromResult<TripPlace?>(cached);
            if (!_pendingNames.TryGetValue(key, out pending!))
            {
                pending = new PendingName();
                _pendingNames[key] = pending;
                start = true;
            }
            pending.Waiters++;
            nameGate = _nameGate;
        }
        if (start) _ = LoadNameAsync(key, pending, nameGate, generation, load);
        return WaitForNameAsync(key, pending, token);
    }

    private async Task<TripPlace?> WaitForNameAsync((string Language, string Id) key, PendingName pending, CancellationToken token)
    {
        try { return await pending.Result.Task.WaitAsync(token).ConfigureAwait(false); }
        finally
        {
            lock (_gate)
            {
                pending.Waiters--;
                if (pending.Waiters == 0 && !pending.Result.Task.IsCompleted)
                {
                    if (_pendingNames.GetValueOrDefault(key) == pending) _pendingNames.Remove(key);
                    pending.Request.Cancel();
                    pending.Result.TrySetCanceled();
                }
            }
        }
    }

    private async Task LoadNameAsync((string Language, string Id) key, PendingName pending, SemaphoreSlim nameGate,
        long generation, Func<CancellationToken, Task<TripPlace?>> load)
    {
        var entered = false;
        var token = pending.Request.Token;
        try
        {
            await nameGate.WaitAsync(token).ConfigureAwait(false);
            entered = true;
            TripPlace? place;
            lock (_gate)
            {
                EnsureOwner();
                token.ThrowIfCancellationRequested();
                if (generation != _generation || _session.GlobalIsBusy) throw new OperationCanceledException();
                place = _places.GetValueOrDefault(key);
            }
            place ??= await load(token).ConfigureAwait(false);
            lock (_gate)
            {
                EnsureOwner();
                token.ThrowIfCancellationRequested();
                if (generation != _generation) throw new OperationCanceledException();
                if (_places.TryGetValue(key, out var newer)) place = newer;
                else if (place?.Id == key.Id && !string.IsNullOrWhiteSpace(place.Name))
                {
                    place = place with { UserLabel = "", UserNote = "" };
                    _places[key] = place;
                    TrimPlaces();
                }
                else place = null;
                pending.Result.TrySetResult(place);
            }
        }
        catch (OperationCanceledException) { pending.Result.TrySetCanceled(); }
        catch (Exception ex) { pending.Result.TrySetException(ex); }
        finally
        {
            if (entered) nameGate.Release();
            lock (_gate)
            {
                if (_pendingNames.GetValueOrDefault(key) == pending) _pendingNames.Remove(key);
                pending.Request.Dispose();
            }
        }
    }

    private sealed class PendingName
    {
        public TaskCompletionSource<TripPlace?> Result { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public CancellationTokenSource Request { get; } = new(TimeSpan.FromSeconds(75));
        public int Waiters;
    }

    public void RememberPlaces(IEnumerable<TripPlace> places, string language, long generation)
    {
        lock (_gate)
        {
            EnsureOwner();
            if (generation != _generation) return;
            foreach (var place in places.Where(x => x.IsGoogle && !string.IsNullOrWhiteSpace(x.Name)))
                _places[(language, place.Id)] = place with { UserLabel = "", UserNote = "" };
            TrimPlaces();
        }
    }

    private void TrimPlaces() { while (_places.Count > 512) _places.Remove(_places.Keys.First()); }

    public void Put(TripDTO trip, string context, TripPlacesSessionSnapshot snapshot, long generation)
    {
        lock (_gate)
        {
            EnsureOwner();
            if (trip.LocalUserId != _owner.Local || generation != _generation) return;
            var key = (trip.LocalTripId, context);
            _entries[key] = snapshot;
            Touch(key);
            if (_recent.Count <= Capacity) return;
            _entries.Remove(_recent[0]);
            _recent.RemoveAt(0);
        }
    }

    private void Touch((int Trip, string Context) key) { _recent.Remove(key); _recent.Add(key); }
    private void SessionChanged(object? sender, PropertyChangedEventArgs e) { lock (_gate) EnsureOwner(); }
    private void EnsureOwner()
    {
        var owner = (_session.LocalUserId, _session.UserId);
        if (_owner == owner) return;
        _entries.Clear();
        _recent.Clear();
        _places.Clear();
        CancelNames();
        _nameGate = new SemaphoreSlim(1, 1);
        _generation++;
        _owner = owner;
    }

    public void Dispose()
    {
        if (_session is INotifyPropertyChanged changes) changes.PropertyChanged -= SessionChanged;
        lock (_gate) { _entries.Clear(); _recent.Clear(); _places.Clear(); CancelNames(); }
    }

    private void CancelNames()
    {
        foreach (var pending in _pendingNames.Values.ToArray())
        {
            pending.Request.Cancel();
            pending.Result.TrySetCanceled();
        }
        _pendingNames.Clear();
    }
}
