using System.ComponentModel;
using Packo.Models.Pages;
using Packo.Services.Interfaces;
using Packo.ViewModels;

namespace Packo.Views;

public partial class SettingsPage : BasePage
{
    private readonly SettingsViewModel _viewModel;
    private bool _openingPremium;
    private bool _active;

    public SettingsPage(SettingsViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        BindingContext = _viewModel;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        if (_active) return;
        _active = true;
        _viewModel.Premium.Activate();
        if (_viewModel.Session is INotifyPropertyChanged session) session.PropertyChanged += OnSessionChanged;
        Connectivity.Current.ConnectivityChanged += OnConnectivityChanged;
        _viewModel.Premium.SetOnline(Connectivity.Current.NetworkAccess == NetworkAccess.Internet);
        await _viewModel.Premium.RefreshAsync();
    }

    protected override void OnDisappearing()
    {
        _active = false;
        Connectivity.Current.ConnectivityChanged -= OnConnectivityChanged;
        if (_viewModel.Session is INotifyPropertyChanged session) session.PropertyChanged -= OnSessionChanged;
        _viewModel.Premium.Deactivate();
        base.OnDisappearing();
    }

    private void OnConnectivityChanged(object? sender, ConnectivityChangedEventArgs e) =>
        MainThread.BeginInvokeOnMainThread(async () =>
        {
            if (!_active) return;
            var online = e.NetworkAccess == NetworkAccess.Internet;
            _viewModel.Premium.SetOnline(online);
            if (online) await _viewModel.Premium.RefreshAsync();
        });

    private void OnSessionChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is not (null or "" or nameof(ISessionService.UserId)
            or nameof(ISessionService.LocalUserId) or nameof(ISessionService.IsAuthenticated)
            or nameof(ISessionService.GlobalIsBusy))) return;
        MainThread.BeginInvokeOnMainThread(async () =>
        {
            if (_active && _viewModel.Premium.CanRefresh) await _viewModel.Premium.RefreshAsync();
        });
    }

    private async void OnPremiumClicked(object? sender, EventArgs e)
    {
        if (_openingPremium) return;
        _openingPremium = true;
        try { await Shell.Current.GoToAsync(PremiumPage.Route); }
        finally { _openingPremium = false; }
    }
}
