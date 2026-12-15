using Packo.Models;
using Packo.Models.DTO;
using Packo.Popups;
using Packo.Services;
using Packo.Services.Interfaces;
using Packo.ViewModels;

namespace Packo.Views;

public partial class TripPlacesPage : ContentPage, IQueryAttributable
{
    public const string Route = "TripPlaces";
    private readonly TripPlacesViewModel _viewModel;
    private readonly IPlaceSuggestionService _places;
    private readonly IPlaceNamesPreloadService _namesPreload;
    private TripDTO? _trip;
    private readonly HashSet<VisualElement> _placeCards = [];
    private CancellationTokenSource? _thumbnailLayoutRequest;
    private bool _active, _adding, _showingMessage, _opening;
    private bool _openingPremium;
    private static LocalizationResourceManager Strings => LocalizationResourceManager.Instance;

    private async void OnPremiumClicked(object? sender, EventArgs e)
    {
        if (_openingPremium) return;
        _openingPremium = true;
        try { await Shell.Current.GoToAsync(PremiumPage.Route); }
        finally { _openingPremium = false; }
    }

    public TripPlacesPage(TripPlacesViewModel viewModel, IPlaceSuggestionService places, IPlaceNamesPreloadService namesPreload)
    {
        InitializeComponent();
        BindingContext = _viewModel = viewModel;
        _places = places;
        _namesPreload = namesPreload;
    }

    public void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        if (query.TryGetValue("trip", out var value) && value is TripDTO trip) _trip = trip;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        if (_active) return;
        _active = true;
        _viewModel.Activate();
        Connectivity.Current.ConnectivityChanged += OnConnectivityChanged;
        _viewModel.SetOnline(Connectivity.Current.NetworkAccess == NetworkAccess.Internet);
        if (_trip is not null) await _viewModel.LoadAsync(_trip);
    }

    protected override void OnDisappearing()
    {
        if (_adding || _showingMessage) { base.OnDisappearing(); return; }
        Connectivity.Current.ConnectivityChanged -= OnConnectivityChanged;
        _viewModel.Deactivate();
        _thumbnailLayoutRequest?.Cancel();
        _active = false;
        base.OnDisappearing();
    }

    private void OnConnectivityChanged(object? sender, ConnectivityChangedEventArgs e) =>
        MainThread.BeginInvokeOnMainThread(async () =>
        {
            if (!_active) return;
            _viewModel.SetOnline(e.NetworkAccess == NetworkAccess.Internet);
            if (e.NetworkAccess == NetworkAccess.Internet) await _viewModel.RestoreSavedNamesAsync();
        });

    // Toolkit popups temporarily hide the page. Keep the current trip, sort and search results.
    private async Task<bool> EnsureOnlineAsync()
    {
        _showingMessage = true;
        try { return await NoInternetPopup.EnsureOnlineAsync(); }
        finally { _showingMessage = false; }
    }

    private async void OnFindClicked(object? sender, EventArgs e)
    {
        if (!_viewModel.CanRequestSearch || !await EnsureOnlineAsync()) return;
        if (_viewModel.IsOffline) _viewModel.SetOnline(true);
        if (_viewModel.FindCommand.CanExecute(null)) await _viewModel.FindCommand.ExecuteAsync(null);
    }

    private void OnViewSavedRequested(object? sender, EventArgs e) => _viewModel.ShowSaved = true;

    private async void OnAddManualClicked(object? sender, EventArgs e)
    {
        if (!_viewModel.CanEdit || _adding) return;
        _adding = true;
        try
        {
            var place = await TripPlaceEditorPopup.ShowAsync(_viewModel.Destination);
            if (place is not null) await _viewModel.AddManualAsync(place);
        }
        finally { _adding = false; }
    }

    private async void OnSaveClicked(object? sender, EventArgs e)
    {
        if ((sender as BindableObject)?.BindingContext is TripPlaceCardViewModel card && !card.IsSaved
            && _viewModel.SaveCommand.CanExecute(card)) await _viewModel.SaveCommand.ExecuteAsync(card);
    }
    private async void OnRemoveClicked(object? sender, EventArgs e)
    {
        if (_adding || (sender as BindableObject)?.BindingContext is not TripPlaceCardViewModel card
            || !_viewModel.RemoveCommand.CanExecute(card)) return;
        _adding = true;
        try
        {
            var confirmed = await ConfirmPopup.AskAsync(Strings["PlacesRemoveTitle"],
                string.Format(System.Globalization.CultureInfo.CurrentUICulture, Strings["PlacesRemoveConfirm"], card.DisplayName),
                Strings["PlacesRemove"], Strings["Cancel"]);
            if (confirmed && _viewModel.RemoveCommand.CanExecute(card)) await _viewModel.RemoveCommand.ExecuteAsync(card);
        }
        finally { _adding = false; }
    }
    private async void OnClearListClicked(object? sender, EventArgs e)
    {
        if (_adding || !_viewModel.CanClearSaved) return;
        _adding = true;
        try
        {
            var confirmed = await ConfirmPopup.AskAsync(Strings["PlacesClearList"],
                string.Format(System.Globalization.CultureInfo.CurrentUICulture, Strings["PlacesClearListConfirm"], _viewModel.SavedCount),
                Strings["PlacesClearList"], Strings["Cancel"]);
            if (confirmed) await _viewModel.ClearSavedAsync();
        }
        finally { _adding = false; }
    }
    private async void OnVisitClicked(object? sender, EventArgs e)
    {
        if ((sender as BindableObject)?.BindingContext is TripPlaceCardViewModel card
            && _viewModel.VisitCommand.CanExecute(card)) await _viewModel.VisitCommand.ExecuteAsync(card);
    }

    private async void OnSortClicked(object? sender, EventArgs e)
    {
        if (_adding || !_viewModel.CanEdit) return;
        _adding = true;
        try
        {
            var modes = Enum.GetValues<SavedPlacesSort>();
            var options = modes.Select(mode => (mode == _viewModel.Sort ? "✓  " : "")
                + Strings["PlacesSort" + mode]).ToArray();
            var selection = await OptionsPopup.ChooseAsync(Strings["PlacesSortTitle"], options);
            var index = Array.IndexOf(options, selection);
            if (index >= 0 && _viewModel.CanEdit) _viewModel.Sort = modes[index];
        }
        finally { _adding = false; }
    }
    private async void OnMapClicked(object? sender, EventArgs e) => await OpenAsync(sender, place => place.MapUri);
    private async void OnWebsiteClicked(object? sender, EventArgs e)
    {
        if ((sender as BindableObject)?.BindingContext is not TripPlaceCardViewModel { Place.IsGoogle: true } card)
        {
            await OpenAsync(sender, place => TripPlace.WebUri(place.WebsiteUrl));
            return;
        }
        if (_opening) return;
        _opening = true;
        try
        {
            if (!await EnsureOnlineAsync()) return;
            using var request = new CancellationTokenSource(TimeSpan.FromSeconds(25));
            var uri = await _places.GetWebsiteAsync(card.Place.Id, request.Token);
            if (uri is null) await ShowMessageAsync("PlacesNoWebsite");
            else await OpenUriAsync(uri);
        }
        catch (PlacesApiException ex) when (ex.IsLimitReached) { }
        catch (Exception ex) { await ShowMessageAsync(ex is PlacesApiException api ? api.ResourceKey : "PlacesLinkFailed"); }
        finally { _opening = false; }
    }
    private async void OnSourceClicked(object? sender, EventArgs e) => await OpenAsync(sender, place => TripPlace.WebUri(place.SourceUrl));

    private async void OnThumbnailTapped(object? sender, TappedEventArgs e)
    {
        if (_adding || (sender as BindableObject)?.BindingContext is not TripPlaceCardViewModel { Thumbnail: { } preview } card) return;
        _adding = true;
        _viewModel.SuspendThumbnails();
        try
        {
            await TripPlaceDetailsPopup.ShowAsync(this, card.Place, preview);
        }
        finally
        {
            _adding = false;
            QueueVisibleThumbnails();
        }
    }

    private void OnPlaceCardLoaded(object? sender, EventArgs e)
    {
        if (sender is VisualElement card) _placeCards.Add(card);
        QueueVisibleThumbnails();
    }

    private void OnPlaceCardUnloaded(object? sender, EventArgs e)
    {
        if (sender is VisualElement card) _placeCards.Remove(card);
        QueueVisibleThumbnails();
    }

    private void OnPlaceCardLayoutChanged(object? sender, EventArgs e) => QueueVisibleThumbnails();
    private void OnPlaceListSizeChanged(object? sender, EventArgs e) => QueueVisibleThumbnails();
    private void OnPlaceListScrolled(object? sender, ItemsViewScrolledEventArgs e)
    {
        // Clear queued work immediately, then wait briefly for scrolling to settle.
        _viewModel.SetVisibleThumbnails([]);
        QueueVisibleThumbnails();
    }

    private async void QueueVisibleThumbnails()
    {
        _thumbnailLayoutRequest?.Cancel();
        if (!_active || _adding) return;
        using var request = new CancellationTokenSource();
        _thumbnailLayoutRequest = request;
        try
        {
            await Task.Delay(180, request.Token);
            if (!_active || _adding) return;
            _viewModel.SetVisibleThumbnails(_placeCards.Where(IsVisibleInPlaceList)
                .Select(x => x.BindingContext).OfType<TripPlaceCardViewModel>());
        }
        catch (OperationCanceledException) { }
        finally { if (ReferenceEquals(_thumbnailLayoutRequest, request)) _thumbnailLayoutRequest = null; }
    }

    private bool IsVisibleInPlaceList(VisualElement card)
    {
#if ANDROID
        if (card.Handler?.PlatformView is not Android.Views.View nativeCard
            || PlaceList.Handler?.PlatformView is not Android.Views.View nativeList) return false;
        using var cardBounds = new Android.Graphics.Rect();
        using var listBounds = new Android.Graphics.Rect();
        return nativeCard.IsShown && nativeCard.GetGlobalVisibleRect(cardBounds)
            && nativeList.GetGlobalVisibleRect(listBounds) && Android.Graphics.Rect.Intersects(cardBounds, listBounds);
#elif WINDOWS
        if (card.Handler?.PlatformView is not Microsoft.UI.Xaml.FrameworkElement nativeCard
            || PlaceList.Handler?.PlatformView is not Microsoft.UI.Xaml.FrameworkElement nativeList
            || !nativeCard.IsLoaded || nativeCard.ActualHeight <= 0) return false;
        try
        {
            var bounds = nativeCard.TransformToVisual(nativeList).TransformBounds(
                new Windows.Foundation.Rect(0, 0, nativeCard.ActualWidth, nativeCard.ActualHeight));
            return bounds.Bottom > 0 && bounds.Top < nativeList.ActualHeight
                && bounds.Right > 0 && bounds.Left < nativeList.ActualWidth;
        }
        catch (ArgumentException) { return false; }
#else
        return false;
#endif
    }

    private async void OnEditPlaceClicked(object? sender, EventArgs e)
    {
        if (_adding || !_viewModel.CanEdit || (sender as BindableObject)?.BindingContext is not TripPlaceCardViewModel card) return;
        _adding = true;
        try
        {
            var place = await TripPlaceEditorPopup.EditAsync(card.Place);
            if (place is not null) await _viewModel.EditSavedPlaceAsync(place);
        }
        finally { _adding = false; }
    }

    private async void OnAttributionTapped(object? sender, TappedEventArgs e)
    {
        if ((sender as BindableObject)?.BindingContext is PlaceAttribution attribution && TripPlace.WebUri(attribution.Url) is { } uri)
            await OpenUriAsync(uri);
    }

    private async Task OpenAsync(object? sender, Func<TripPlace, Uri?> selectUri)
    {
        if ((sender as BindableObject)?.BindingContext is not TripPlaceCardViewModel card || selectUri(card.Place) is not { } uri) return;
        await OpenUriAsync(uri);
    }

    private async void OnGoogleMapsClicked(object? sender, EventArgs e) => await OpenUriAsync(new Uri(
        "https://www.google.com/maps/search/?api=1&query=" + Uri.EscapeDataString(_viewModel.Destination)));

    private async Task OpenUriAsync(Uri uri)
    {
        if (!await EnsureOnlineAsync()) return;
        try
        {
            // Known web links can be launched directly. Android package visibility can
            // make TryOpenAsync's preliminary handler check return a false negative.
            if (!await Launcher.Default.OpenAsync(uri))
                await ShowMessageAsync("PlacesLinkFailed");
        }
        catch { await ShowMessageAsync("PlacesLinkFailed"); }
    }

    private async Task ShowMessageAsync(string key)
    {
        _showingMessage = true;
        try { await ConfirmPopup.ShowMessageAsync(Strings["PlacesTitle"], Strings[key]); }
        finally { _showingMessage = false; }
    }
}
