using Packo.Popups;
using Packo.ViewModels;

namespace Packo.Views;

public partial class PremiumPage : ContentPage
{
    public const string Route = "Premium";
    private readonly PremiumViewModel _viewModel;
    private bool _showingPopup;
    public PremiumPage(PremiumViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = _viewModel = viewModel;
    }
    protected override async void OnAppearing()
    {
        base.OnAppearing();
        if (_showingPopup) return;
        _viewModel.Activate();
        Connectivity.Current.ConnectivityChanged += ConnectivityChanged;
        _viewModel.SetOnline(Connectivity.Current.NetworkAccess == NetworkAccess.Internet);
        await _viewModel.RefreshAsync();
    }
    protected override void OnDisappearing()
    {
        if (_showingPopup) { base.OnDisappearing(); return; }
        Connectivity.Current.ConnectivityChanged -= ConnectivityChanged;
        _viewModel.Deactivate();
        base.OnDisappearing();
    }
    private void ConnectivityChanged(object? sender, ConnectivityChangedEventArgs e) => MainThread.BeginInvokeOnMainThread(async () =>
    {
        _viewModel.SetOnline(e.NetworkAccess == NetworkAccess.Internet);
        if (!_showingPopup && _viewModel.CanRefresh) await _viewModel.RefreshAsync();
    });

    private async void OnRefreshClicked(object? sender, EventArgs e)
    {
        if (_showingPopup) return;
        _showingPopup = true;
        try
        {
            if (!await NoInternetPopup.EnsureOnlineAsync()) return;
        }
        finally { _showingPopup = false; }
        _viewModel.SetOnline(true);
        await _viewModel.RefreshAsync();
    }

    private async void OnChoosePremiumClicked(object? sender, EventArgs e)
    {
        if (_showingPopup) return;
        _showingPopup = true;
        try
        {
            if (await NoInternetPopup.EnsureOnlineAsync())
                await ConfirmPopup.ShowMessageAsync("Premium", Services.LocalizationResourceManager.Instance["PremiumOfferPreview"]);
        }
        finally { _showingPopup = false; }
    }
}
