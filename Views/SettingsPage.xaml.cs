using System.ComponentModel;
using Packo.Helpers;
using Packo.Models.Pages;
using Packo.Popups;
using Packo.Services;
using Packo.Services.Interfaces;
using Packo.ViewModels;

namespace Packo.Views;

public partial class SettingsPage : BasePage
{
    private readonly SettingsViewModel _viewModel;
    private bool _openingPremium;
    private bool _openingSupportEmail;
    private bool _openingGooglePlay;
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
        _viewModel.RefreshAppearanceAccess();
        _viewModel.Premium.PropertyChanged += OnPremiumPropertyChanged;
        _viewModel.RefreshColorThemePreviews();
        AppThemeManager.AppearanceChanged += OnAppearanceChanged;
        _viewModel.Premium.Activate();
        if (_viewModel.Session is INotifyPropertyChanged session) session.PropertyChanged += OnSessionChanged;
        Connectivity.Current.ConnectivityChanged += OnConnectivityChanged;
        _viewModel.Premium.SetOnline(Connectivity.Current.NetworkAccess == NetworkAccess.Internet);
        await _viewModel.Premium.RefreshAsync();
    }

    protected override void OnDisappearing()
    {
        _active = false;
        _viewModel.Premium.PropertyChanged -= OnPremiumPropertyChanged;
        AppThemeManager.AppearanceChanged -= OnAppearanceChanged;
        _viewModel.CollapseDropdowns();
        Connectivity.Current.ConnectivityChanged -= OnConnectivityChanged;
        if (_viewModel.Session is INotifyPropertyChanged session) session.PropertyChanged -= OnSessionChanged;
        _viewModel.Premium.Deactivate();
        base.OnDisappearing();
    }

    private void OnAppearanceChanged(object? sender, EventArgs e) => _viewModel.RefreshColorThemePreviews();

    private void OnPremiumPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PremiumViewModel.IsPremium)) _viewModel.RefreshAppearanceAccess();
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

    private async void OnReportIssueClicked(object? sender, EventArgs e)
    {
        if (_openingSupportEmail) return;
        _openingSupportEmail = true;
        try
        {
            await Email.Default.ComposeAsync(new EmailMessage
            {
                To = ["itlorzeszek@gmail.com"],
                Subject = "TravelSet issue",
                Body = "Problem description:",
                BodyFormat = EmailBodyFormat.PlainText
            });
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Support email: {ex.GetType().Name}");
            var strings = LocalizationResourceManager.Instance;
            await ConfirmPopup.ShowMessageAsync(strings["ReportIssue"], strings["SupportEmailUnavailable"]);
        }
        finally { _openingSupportEmail = false; }
    }

    private async void OnRateUsClicked(object? sender, EventArgs e)
    {
        if (_openingGooglePlay) return;
        _openingGooglePlay = true;
        try
        {
            if (!await NoInternetPopup.EnsureOnlineAsync()) return;
#if ANDROID
            // Open the store home until TravelSet has a published Google Play listing.
            var context = Android.App.Application.Context;
            var intent = context.PackageManager?.GetLaunchIntentForPackage("com.android.vending");
            if (intent is not null)
            {
                intent.AddFlags(Android.Content.ActivityFlags.NewTask);
                try
                {
                    context.StartActivity(intent);
                    return;
                }
                catch (Android.Content.ActivityNotFoundException) { }
            }
#endif
            if (await Launcher.Default.OpenAsync("https://play.google.com/store/apps")) return;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Google Play: {ex.GetType().Name}");
        }
        finally { _openingGooglePlay = false; }

        var strings = LocalizationResourceManager.Instance;
        await ConfirmPopup.ShowMessageAsync(strings["RateUs"], strings["SupportStoreUnavailable"]);
    }
}
