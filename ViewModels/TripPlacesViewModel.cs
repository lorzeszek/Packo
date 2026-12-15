using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Packo.Extensions;
using Packo.Models;
using Packo.Models.DTO;
using Packo.Repositories.Interfaces;
using Packo.Services;
using Packo.Services.Interfaces;

namespace Packo.ViewModels;

public sealed class TripPlaceCardViewModel(TripPlace place, bool saved, bool visited, bool savedView = false) : ObservableObject
{
    private bool _canEdit;
    private TripPlacePhotoPreview? _thumbnail;
    public TripPlacePhotoPreview? Thumbnail
    {
        get => _thumbnail;
        set
        {
            if (!SetProperty(ref _thumbnail, value)) return;
            OnPropertyChanged(nameof(HasThumbnail));
        }
    }
    public bool HasThumbnail => Thumbnail is not null;
    public TripPlace Place { get; } = place;
    public string DisplayName => !string.IsNullOrWhiteSpace(Place.Name) ? Place.Name
        : !string.IsNullOrWhiteSpace(Place.UserLabel) ? Place.UserLabel : LocalizationResourceManager.Instance["PlacesSavedGoogle"];
    public string DisplayDescription => Place.IsGoogle ? Place.LocationText : Place.Description;
    public bool IsGoogle => Place.IsGoogle;
    public bool IsManual => Place.IsManual;
    public bool HasNote => !string.IsNullOrWhiteSpace(Place.UserNote);
    public bool IsSaved { get; } = saved;
    public bool IsVisited { get; } = visited;
    public bool ShowSaveAction => !savedView;
    public bool ShowSavedActions => savedView;
    public bool CanEdit
    {
        get => _canEdit;
        set { if (SetProperty(ref _canEdit, value)) OnPropertyChanged(nameof(CanSave)); }
    }
    public bool CanSave => CanEdit && !IsSaved;
    public string SaveLabel => LocalizationResourceManager.Instance[IsSaved ? "PlacesAlreadySaved" : "PlacesSave"];
    public string VisitLabel => LocalizationResourceManager.Instance[IsVisited ? "PlacesVisited" : "PlacesMarkVisited"];
    public string CategoryLabel => LocalizationResourceManager.Instance["PlacesCategory" + (Place.Category switch
    {
        "culture" => "Culture", "nature" => "Nature", "family" => "Family", "manual" => "Manual", _ => "Landmark"
    })];
    public bool HasDescription => !string.IsNullOrWhiteSpace(DisplayDescription);
    public bool HasWebsite => Place.IsGoogle || TripPlace.WebUri(Place.WebsiteUrl) is not null;
    public bool HasSource => !Place.IsGoogle && TripPlace.WebUri(Place.SourceUrl) is not null;
}

public sealed class TripPlacesViewModel : ObservableObject
{
    private readonly ITripPlacesRepository _repository;
    private readonly IPlaceSuggestionService _suggestions;
    private readonly ISessionService _session;
    private readonly PremiumViewModel? _premium;
    private readonly TripPlacesSessionCache _cache;
    private readonly PlaceThumbnailLoader _thumbnails;
    private HashSet<string> _visibleThumbnailIds = [];
    private bool _thumbnailsActive;
    private TripPlacesState _state = TripPlacesState.Empty;
    private TripDTO? _trip;
    private readonly Dictionary<string, TripPlace> _livePlaces = new(StringComparer.Ordinal);
    private CancellationTokenSource? _request;
    private CancellationTokenSource? _namesRequest;
    private Task _namesTask = Task.CompletedTask;
    private bool _loadingSavedNames;
    private string _liveLanguage = LocalizationResourceManager.Instance.CurrentLanguage;
    private int _loadVersion;
    private long _cacheGeneration;
    private bool _online, _working, _showSaved, _loaded;
    private string _message = string.Empty;
    private string? _searchBatchContext;
    private HashSet<string> _savedAtSearch = new(StringComparer.Ordinal);
    private bool _demoExhausted;
    private SavedPlacesSort _sort;
    private static LocalizationResourceManager Strings => LocalizationResourceManager.Instance;

    public TripPlacesViewModel(ITripPlacesRepository repository, IPlaceSuggestionService suggestions, ISessionService session,
        TripPlacesSessionCache cache, PremiumViewModel? premium = null)
    {
        (_repository, _suggestions, _session, _cache) = (repository, suggestions, session, cache);
        _premium = premium;
        _thumbnails = new(suggestions);
        _thumbnails.Loaded += preview =>
        {
            foreach (var card in Items.Where(x => x.Place.Thumbnail?.Reference == preview.Photo.Reference))
                card.Thumbnail = preview;
        };
        FindCommand = new AsyncRelayCommand(FindAsync, () => CanFind);
        SaveCommand = new AsyncRelayCommand<TripPlaceCardViewModel>(card => ChangeAsync(card, "save"),
            card => CanEdit && card is { IsSaved: false } && !_state.Saved.Any(x => x.Place.Id == card.Place.Id));
        RemoveCommand = new AsyncRelayCommand<TripPlaceCardViewModel>(card => ChangeAsync(card, "remove"), _ => CanEdit);
        VisitCommand = new AsyncRelayCommand<TripPlaceCardViewModel>(card => ChangeAsync(card, "visit"), _ => CanEdit);
        ShowSuggestionsCommand = new RelayCommand(() => ShowSaved = false);
        ShowSavedCommand = new RelayCommand(() => ShowSaved = true);
    }

    public ObservableRangeCollection<TripPlaceCardViewModel> Items { get; } = new();
    public IAsyncRelayCommand FindCommand { get; }
    public IAsyncRelayCommand<TripPlaceCardViewModel> SaveCommand { get; }
    public IAsyncRelayCommand<TripPlaceCardViewModel> RemoveCommand { get; }
    public IAsyncRelayCommand<TripPlaceCardViewModel> VisitCommand { get; }
    public IRelayCommand ShowSuggestionsCommand { get; }
    public IRelayCommand ShowSavedCommand { get; }
    public string Destination => _trip?.Destination ?? string.Empty;
    public bool IsOffline => !_online;
    public bool IsWorking => _working;
    public bool CanEdit => _loaded && !_working && IsCurrentAccount;
    public bool NeedsSignIn => _suggestions.RequiresSignIn && !_session.IsAuthenticated;
    public bool CanFind => CanEdit && _online && !NeedsSignIn;
    public bool ShowOfflineSearch => _loaded && ShowSuggestions && !_online && Items.Count == 0;
    public bool ShowSearchControls => ShowSuggestions && !ShowOfflineSearch;
    public bool CanRequestSearch => CanEdit && (!_online || !NeedsSignIn);
    public bool ShowSuggestions => !_showSaved;
    public bool ShowSaved
    {
        get => _showSaved;
        set
        {
            if (!SetProperty(ref _showSaved, value)) return;
            if (!value) CancelSavedNames();
            Refresh();
            if (value) _ = RestoreSavedNamesAsync();
        }
    }
    public string SavedTabLabel => string.Format(Strings["PlacesSavedCount"], _state.Saved.Count);
    public string SuggestionsTabLabel => string.Format(Strings["PlacesSuggestionsCount"], CurrentSuggestions.Count);
    public SavedPlacesSort Sort
    {
        get => _sort;
        set { if (Enum.IsDefined(value) && SetProperty(ref _sort, value)) Refresh(); }
    }
    public string SortLabel => Strings["PlacesSort" + Sort];
    public string EmptyText => Strings[ShowSaved ? "PlacesSavedEmpty"
        : _trip is not null && _searchBatchContext == PlaceSuggestionService.ContextKey(_trip, Strings.CurrentLanguage)
            ? "PlacesBatchEmpty" : "PlacesSuggestionsEmpty"];
    public string Message { get => _message; private set { SetProperty(ref _message, value); OnPropertyChanged(nameof(HasMessage)); } }
    public bool HasMessage => !string.IsNullOrWhiteSpace(Message);
    public int SavedCount => _state.Saved.Count;
    public bool HasSaved => SavedCount > 0;
    public bool CanClearSaved => CanEdit && HasSaved;
    public bool HasGooglePlaces => Items.Any(x => x.IsGoogle);
    public bool ShowBuyPremium => _demoExhausted || ShowFreeSearchAllowance && _premium?.FreeSearchesRemaining == 0;
    public bool ShowFreeSearchAllowance => IsCurrentAccount && _session.IsAuthenticated && _premium?.FreeSearchesRemaining is not null;
    public string FreeSearchAllowanceText => string.Format(Strings["PlacesFreeSearchesRemaining"], _premium?.FreeSearchesRemaining);
    public bool IsLoadingSavedNames => _loadingSavedNames;
    public bool HasMissingSavedNames => _state.Saved.Any(x => x.Place.IsGoogle && string.IsNullOrWhiteSpace(Hydrate(x.Place).Name));
    public bool CanRestoreSavedNames => CanEdit && ShowSaved && _online && !NeedsSignIn && !_loadingSavedNames && HasMissingSavedNames;
    private bool IsCurrentAccount => _trip is not null && _session.LocalUserId == _trip.LocalUserId && !_session.GlobalIsBusy;
    private IReadOnlyList<TripPlace> CurrentSuggestions => _trip is not null
        && _state.ContextKey == PlaceSuggestionService.ContextKey(_trip, Strings.CurrentLanguage)
        ? _state.Suggestions.Where(x => (!_state.Saved.Any(saved => saved.Place.Id == x.Id))
            && (!x.IsGoogle || _livePlaces.ContainsKey(x.Id))).ToList() : [];

    public async Task LoadAsync(TripDTO trip)
    {
        RememberSession();
        var version = ++_loadVersion;
        Cancel();
        _thumbnails.Reset();
        _visibleThumbnailIds.Clear();
        _request = null;
        _working = false;
        _trip = trip.CopyForEditing();
        _cacheGeneration = _cache.Generation;
        _state = TripPlacesState.Empty;
        _livePlaces.Clear();
        _liveLanguage = Strings.CurrentLanguage;
        _searchBatchContext = null;
        _savedAtSearch.Clear();
        _demoExhausted = false;
        _sort = SavedPlacesSort.NotVisitedFirst;
        _loaded = false;
        Message = string.Empty;
        Refresh();
        if (!IsCurrentAccount) { Message = Strings["PlacesUnavailable"]; return; }
        SetWorking(true);
        try
        {
            var state = await _repository.LoadAsync(_trip);
            if (version != _loadVersion || !IsCurrentAccount) return;
            _state = state;
            _loaded = true;
            _showSaved = state.Saved.Count > 0;
            if (_cache.Get(_trip, PlaceSuggestionService.ContextKey(_trip, Strings.CurrentLanguage)) is { } cached)
            {
                _state = state with { ContextKey = cached.SuggestionsContext, Suggestions = cached.Suggestions };
                foreach (var place in cached.LivePlaces) _livePlaces[place.Id] = place;
                _searchBatchContext = cached.SearchBatchContext;
                _savedAtSearch = cached.SavedAtSearch.ToHashSet(StringComparer.Ordinal);
                _showSaved = cached.ShowSaved && state.Saved.Count > 0;
                _sort = cached.Sort;
            }
            RestoreCachedNames();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Places load: {ex.GetType().Name}");
            if (version == _loadVersion && IsCurrentAccount) Message = Strings["PlacesLoadFailed"];
        }
        finally { if (version == _loadVersion) { SetWorking(false); Refresh(); } }
        if (version == _loadVersion && IsCurrentAccount)
        {
            _ = RefreshAccessAsync();
            await RestoreSavedNamesAsync();
        }
    }

    public void SetOnline(bool online)
    {
        _online = online;
        _premium?.SetOnline(online);
        if (!online) Cancel();
        else _ = RefreshAccessAsync();
        Refresh();
    }

    public void Activate()
    {
        _thumbnailsActive = true;
        if (_premium is not null) _premium.PropertyChanged += PremiumChanged;
        Strings.PropertyChanged += LanguageChanged;
        if (_session is INotifyPropertyChanged session) session.PropertyChanged += SessionChanged;
    }

    public void Deactivate()
    {
        _thumbnailsActive = false;
        if (_premium is not null) _premium.PropertyChanged -= PremiumChanged;
        _thumbnails.Suspend();
        RememberSession();
        Strings.PropertyChanged -= LanguageChanged;
        if (_session is INotifyPropertyChanged session) session.PropertyChanged -= SessionChanged;
        Cancel();
    }

    private void LanguageChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_liveLanguage != Strings.CurrentLanguage)
        {
            _thumbnails.Reset();
            CancelSavedNames();
            _livePlaces.Clear();
            _liveLanguage = Strings.CurrentLanguage;
            RestoreCachedNames();
        }
        Message = string.Empty;
        Refresh();
        _ = RestoreSavedNamesAsync();
    }

    private Task RefreshAccessAsync(bool afterSearch = false)
    {
        if (_premium is null || !_loaded || !_online || !IsCurrentAccount || !_session.IsAuthenticated)
            return Task.CompletedTask;
        return afterSearch ? _premium.RefreshAfterPlacesRequestAsync() : _premium.RefreshAsync();
    }

    private void PremiumChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(PremiumViewModel.FreeSearchesRemaining)) return;
        if (_premium?.IsPremium == true)
        {
            _demoExhausted = false;
            if (Message == Strings["PlacesFreeSearchesExhausted"]) Message = string.Empty;
        }
        OnPropertyChanged(nameof(ShowFreeSearchAllowance));
        OnPropertyChanged(nameof(FreeSearchAllowanceText));
        OnPropertyChanged(nameof(ShowBuyPremium));
    }
    private void SessionChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_trip is not null && _session.LocalUserId != _trip.LocalUserId)
        {
            _thumbnails.Reset();
            Cancel();
            _loaded = false;
            _state = TripPlacesState.Empty;
            _livePlaces.Clear();
            _searchBatchContext = null;
            _savedAtSearch.Clear();
            _demoExhausted = false;
            Message = Strings["PlacesUnavailable"];
        }
        Refresh();
    }

    public void Cancel() { _request?.Cancel(); CancelSavedNames(); _thumbnails.Suspend(); }

    public void SetVisibleThumbnails(IEnumerable<TripPlaceCardViewModel> cards)
    {
        _visibleThumbnailIds = cards.Select(x => x.Place.Id).ToHashSet(StringComparer.Ordinal);
        UpdateVisibleThumbnails();
    }

    public void SuspendThumbnails() => _thumbnails.SetVisible([]);

    private void UpdateVisibleThumbnails() => _thumbnails.SetVisible(
        _thumbnailsActive && CanFind && ShowSuggestions && !_session.GlobalIsBusy
            ? Items.Where(x => _visibleThumbnailIds.Contains(x.Place.Id)).Select(x => x.Place)
            : []);

    private void CancelSavedNames()
    {
        var request = _namesRequest;
        _namesRequest = null;
        _namesTask = Task.CompletedTask;
        _loadingSavedNames = false;
        request?.Cancel();
        NotifySavedNames();
    }

    private void RestoreCachedNames()
    {
        foreach (var place in _state.Suggestions.Concat(_state.Saved.Select(x => x.Place)).Where(x => x.IsGoogle))
            if (!_livePlaces.ContainsKey(place.Id) && _cache.GetPlace(place.Id, _liveLanguage) is { } cached)
                _livePlaces[place.Id] = cached;
    }

    public Task RestoreSavedNamesAsync()
    {
        if (_namesRequest is not null) return _namesTask;
        if (!CanRestoreSavedNames) return Task.CompletedTask;
        return _namesTask = RestoreSavedNamesCoreAsync();
    }

    private async Task RestoreSavedNamesCoreAsync()
    {
        using var request = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        _namesRequest = request;
        var version = _loadVersion;
        var account = _session.UserId;
        var language = Strings.CurrentLanguage;
        var generation = _cacheGeneration;
        bool IsCurrent() => version == _loadVersion && IsCurrentAccount && account == _session.UserId
            && generation == _cache.Generation && _online && ShowSaved && Strings.CurrentLanguage == language
            && ReferenceEquals(_namesRequest, request);
        _loadingSavedNames = true;
        Message = string.Empty;
        NotifySavedNames();
        try
        {
            foreach (var id in _state.Saved.Where(x => x.Place.IsGoogle).Select(x => x.Place.Id).Distinct().ToArray())
            {
                request.Token.ThrowIfCancellationRequested();
                if (!IsCurrent()) return;
                if (!_state.Saved.Any(x => x.Place.Id == id)
                    || !string.IsNullOrWhiteSpace(Hydrate(_state.Saved.First(x => x.Place.Id == id).Place).Name)) continue;
                if (_cache.GetPlace(id, language) is { } cached)
                {
                    _livePlaces[id] = cached;
                    Refresh();
                    continue;
                }
                TripPlace? place;
                try { place = await _cache.GetOrLoadPlaceAsync(id, language, generation,
                    token => _suggestions.GetSummaryAsync(id, language, token), request.Token); }
                catch (PlacesApiException ex) when (ex.Code == "place_not_found") { continue; }
                request.Token.ThrowIfCancellationRequested();
                if (!IsCurrent()) return;
                if (place is null) continue;
                // A photo preview may have supplied richer details while this name was loading.
                if (!_livePlaces.TryGetValue(id, out var live) || string.IsNullOrWhiteSpace(live.Name)) _livePlaces[id] = place;
                Refresh();
            }
            if (IsCurrent() && HasMissingSavedNames) Message = Strings["PlacesSavedNamesUnavailable"];
        }
        catch (OperationCanceledException) { if (IsCurrent()) Message = Strings["PlacesSavedNamesFailed"]; }
        catch (PlacesApiException ex) when (ex.IsLimitReached)
        {
            // Stop optional name loading quietly; local edits and cached names remain available.
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Saved place names: {ex.GetType().Name}");
            if (IsCurrent())
            {
                Message = Strings[ex is PlacesApiException api ? api.ResourceKey : "PlacesSavedNamesFailed"];
            }
        }
        finally
        {
            if (ReferenceEquals(_namesRequest, request))
            {
                _namesRequest = null;
                _loadingSavedNames = false;
                Refresh();
            }
        }
    }

    private void NotifySavedNames()
    {
        OnPropertyChanged(nameof(IsLoadingSavedNames));
        OnPropertyChanged(nameof(HasMissingSavedNames));
        OnPropertyChanged(nameof(CanRestoreSavedNames));
    }

    public void NotifyDemoExhausted()
    {
        if (!IsCurrentAccount) return;
        _demoExhausted = true;
        OnPropertyChanged(nameof(ShowBuyPremium));
    }

    private async Task FindAsync()
    {
        if (!CanFind || _trip is null) return;
        var language = Strings.CurrentLanguage;
        var context = PlaceSuggestionService.ContextKey(_trip, language);
        var savedIds = _state.Saved.Select(x => x.Place.Id).ToHashSet(StringComparer.Ordinal);
        // Reuse the currently displayed batch, including empty responses. A removed
        // place excluded from the original fetch permits one fresh search.
        if (_searchBatchContext == context && !_savedAtSearch.Except(savedIds).Any())
        {
            Message = Strings[CurrentSuggestions.Count > 0 ? "PlacesBatchLoaded" : "PlacesNoMore"];
            Refresh();
            return;
        }
        using var request = new CancellationTokenSource(TimeSpan.FromSeconds(75));
        _request = request;
        var version = _loadVersion;
        var trip = _trip.CopyForEditing();
        _demoExhausted = false;
        Message = string.Empty;
        SetWorking(true);
        try
        {
            var excluded = savedIds.ToList();
            var results = await _suggestions.FindAsync(trip, language, excluded, request.Token);
            // Keep saved places out of cards even if an upstream exclusion list is truncated.
            var places = results.Where(x => !excluded.Contains(x.Id)).ToList();
            request.Token.ThrowIfCancellationRequested();
            if (version != _loadVersion || !IsCurrentAccount || !ReferenceEquals(_request, request) || Strings.CurrentLanguage != language) return;
            foreach (var place in places.Where(x => x.IsGoogle)) _livePlaces[place.Id] = place;
            var state = await _repository.ReplaceSuggestionsAsync(trip, context, places);
            if (version == _loadVersion && IsCurrentAccount && ReferenceEquals(_request, request))
            {
                _state = state;
                _searchBatchContext = context;
                _savedAtSearch = savedIds.Where(x => !x.StartsWith("manual:", StringComparison.Ordinal)).ToHashSet(StringComparer.Ordinal);
                if (places.Count == 0) Message = Strings["PlacesNoMore"];
            }
        }
        catch (OperationCanceledException)
        {
            if (ReferenceEquals(_request, request) && _online && IsCurrentAccount) Message = Strings["PlacesSearchFailed"];
        }
        catch (PlacesApiException ex) when (ex.IsLimitReached)
        {
            // The server has already rejected this operation before any paid Google call.
            if (ReferenceEquals(_request, request) && IsCurrentAccount && ex.Code == "demo_exhausted")
            {
                _demoExhausted = true;
                Message = Strings["PlacesFreeSearchesExhausted"];
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Places search: {ex.GetType().Name}");
            if (ReferenceEquals(_request, request) && IsCurrentAccount)
            {
                Message = Strings[!_online ? "PlacesOffline" : ex is PlacesApiException api ? api.ResourceKey : "PlacesSearchFailed"];
            }
        }
        finally
        {
            if (ReferenceEquals(_request, request))
            {
                _request = null;
                SetWorking(false);
                Refresh();
                _ = RefreshAccessAsync(afterSearch: true);
            }
        }
    }

    public async Task AddManualAsync(TripPlace place)
    {
        if (!CanEdit || _trip is null) return;
        await ChangeAsync(new TripPlaceCardViewModel(place, false, false), "save");
        ShowSaved = true;
    }

    public async Task EditSavedPlaceAsync(TripPlace place)
    {
        if (!CanEdit || !_state.Saved.Any(x => x.Place.Id == place.Id) || !place.IsGoogle && !place.IsManual) return;
        await ChangeAsync(new TripPlaceCardViewModel(place, true, false), "edit");
    }

    public async Task ClearSavedAsync()
    {
        if (!CanClearSaved || _trip is null) return;
        var version = _loadVersion;
        var trip = _trip.CopyForEditing();
        Message = string.Empty;
        CancelSavedNames();
        SetWorking(true);
        try
        {
            var state = await _repository.ClearSavedAsync(trip);
            if (version == _loadVersion && IsCurrentAccount) _state = state;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Places clear: {ex.GetType().Name}");
            if (version == _loadVersion && IsCurrentAccount) Message = Strings["PlacesSaveFailed"];
        }
        finally { if (version == _loadVersion) { SetWorking(false); Refresh(); } }
    }

    public void RememberDetails(TripPlace place)
    {
        if (!IsCurrentAccount || !place.IsGoogle) return;
        _livePlaces[place.Id] = place;
        Refresh();
    }

    private TripPlace Hydrate(TripPlace place) => place.IsGoogle && _livePlaces.TryGetValue(place.Id, out var live)
        ? live with { UserLabel = place.UserLabel, UserNote = place.UserNote } : place;

    private async Task ChangeAsync(TripPlaceCardViewModel? card, string action)
    {
        if (!CanEdit || _trip is null || card is null) return;
        // A queued tap can carry an old card after the collection has refreshed.
        if (action == "save" && (card.IsSaved || _state.Saved.Any(x => x.Place.Id == card.Place.Id))) return;
        var version = _loadVersion;
        Message = string.Empty;
        SetWorking(true);
        try
        {
            var state = action switch
            {
                "remove" => await _repository.RemoveAsync(_trip, card.Place.Id),
                "visit" => await _repository.SetVisitedAsync(_trip, card.Place.Id, !card.IsVisited),
                _ => await _repository.SaveAsync(_trip, card.Place)
            };
            if (version == _loadVersion && IsCurrentAccount) _state = state;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Places save: {ex.GetType().Name}");
            if (version == _loadVersion && IsCurrentAccount) Message = Strings["PlacesSaveFailed"];
        }
        finally { if (version == _loadVersion) { SetWorking(false); Refresh(); } }
    }

    private void SetWorking(bool value) { _working = value; RefreshCommands(); }
    private void RefreshCommands()
    {
        OnPropertyChanged(nameof(IsWorking)); OnPropertyChanged(nameof(CanEdit)); OnPropertyChanged(nameof(CanFind));
        OnPropertyChanged(nameof(CanRequestSearch));
        OnPropertyChanged(nameof(CanClearSaved));
        NotifySavedNames();
        FindCommand.NotifyCanExecuteChanged(); SaveCommand.NotifyCanExecuteChanged();
        RemoveCommand.NotifyCanExecuteChanged(); VisitCommand.NotifyCanExecuteChanged();
        foreach (var item in Items) item.CanEdit = CanEdit;
    }
    private void Refresh()
    {
        var savedCards = _state.Saved.Select(x => new TripPlaceCardViewModel(Hydrate(x.Place), true, x.Visited, savedView: true));
        var sorted = Sort switch
        {
            SavedPlacesSort.VisitedFirst => savedCards.OrderByDescending(x => x.IsVisited),
            SavedPlacesSort.NameAscending => savedCards.OrderBy(x => x.IsVisited)
                .ThenBy(x => x.DisplayName, StringComparer.CurrentCultureIgnoreCase),
            SavedPlacesSort.NameDescending => savedCards.OrderBy(x => x.IsVisited)
                .ThenByDescending(x => x.DisplayName, StringComparer.CurrentCultureIgnoreCase),
            _ => savedCards.OrderBy(x => x.IsVisited)
        };
        Items.ReplaceRange(ShowSaved ? sorted
            : CurrentSuggestions.Select(x => new TripPlaceCardViewModel(Hydrate(x), false, false)));
        foreach (var card in Items) card.Thumbnail = _thumbnails.Get(card.Place.Thumbnail);
        foreach (var name in new[] { nameof(Destination), nameof(IsOffline), nameof(ShowSaved), nameof(ShowSuggestions),
            nameof(ShowOfflineSearch), nameof(ShowSearchControls),
            nameof(SavedTabLabel), nameof(SuggestionsTabLabel), nameof(Sort), nameof(SortLabel), nameof(EmptyText), nameof(NeedsSignIn),
            nameof(SavedCount), nameof(HasSaved), nameof(HasGooglePlaces), nameof(ShowBuyPremium),
            nameof(ShowFreeSearchAllowance), nameof(FreeSearchAllowanceText) }) OnPropertyChanged(name);
        RememberSession();
        RefreshCommands();
        UpdateVisibleThumbnails();
    }

    private void RememberSession()
    {
        if (!_loaded || !IsCurrentAccount || _trip is null) return;
        _cache.RememberPlaces(_livePlaces.Values, _liveLanguage, _cacheGeneration);
        _cache.Put(_trip, PlaceSuggestionService.ContextKey(_trip, Strings.CurrentLanguage),
            new(_state.ContextKey, _state.Suggestions.ToArray(), _livePlaces.Values.ToArray(),
                _searchBatchContext, _savedAtSearch.ToArray(), _showSaved, Sort), _cacheGeneration);
    }
}
