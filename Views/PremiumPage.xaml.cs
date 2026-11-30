using Packo.ViewModels;

namespace Packo.Views;

public partial class PremiumPage : ContentPage
{
    public const string Route = "Premium";
    private readonly PremiumViewModel _viewModel;
    private bool _showingOfferNotice;
    public PremiumPage(PremiumViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = _viewModel = viewModel;
    }
    protected override async void OnAppearing()
    {
        base.OnAppearing();
        _viewModel.Activate();
        Connectivity.Current.ConnectivityChanged += ConnectivityChanged;
        _viewModel.SetOnline(Connectivity.Current.NetworkAccess == NetworkAccess.Internet);
        await _viewModel.RefreshAsync();
    }
    protected override void OnDisappearing()
    {
        Connectivity.Current.ConnectivityChanged -= ConnectivityChanged;
        _viewModel.Deactivate();
        base.OnDisappearing();
    }
    private void ConnectivityChanged(object? sender, ConnectivityChangedEventArgs e) => MainThread.BeginInvokeOnMainThread(() =>
        _viewModel.SetOnline(e.NetworkAccess == NetworkAccess.Internet));
    private async void OnChoosePremiumClicked(object? sender, EventArgs e)
    {
        if (_showingOfferNotice) return;
        _showingOfferNotice = true;
        try { await Packo.Popups.ConfirmPopup.ShowMessageAsync("Premium", Packo.Services.LocalizationResourceManager.Instance["PremiumOfferPreview"]); }
        finally { _showingOfferNotice = false; }
    }
}
