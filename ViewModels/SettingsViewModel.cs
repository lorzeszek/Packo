using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using Packo.Messages;
using Packo.Popups;
using Packo.Helpers;
using Packo.Services;
using Packo.Interfaces;
using Packo.Repositories.Interfaces;
using Packo.Services.Interfaces;

namespace Packo.ViewModels;

public partial class SettingsViewModel : BaseViewModel
{
    private readonly TripReminderService _reminders;
    private readonly ITripListPreloadService _tripPreload;
    private readonly IWeatherPreloadService _weatherPreload;
    private readonly IDocumentPreloadService _documentPreload;
    public PremiumViewModel Premium { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDeleteAccountError))]
    private string? deleteAccountError;

    public bool HasDeleteAccountError => !string.IsNullOrWhiteSpace(DeleteAccountError);

    public IReadOnlyList<SettingsOption> LanguageOptions { get; } = (SettingsOption[])
        [new("en", "English"), new("pl", "Polski")];

    public IReadOnlyList<SettingsOption> ThemeOptions { get; } = (SettingsOption[])
        [new("System", "SystemTheme", true), new("Light", "LightTheme", true), new("Dark", "DarkTheme", true)];

    public IReadOnlyList<SettingsOption> FontOptions { get; } = AppFontManager.Fonts
        .Select(font => new SettingsOption(font.Id, font.DisplayName, fontFamily: font.Family)).ToArray();

    [ObservableProperty]
    public partial SettingsOption? SelectedLanguage { get; set; }

    [ObservableProperty]
    public partial SettingsOption? SelectedTheme { get; set; }

    [ObservableProperty]
    public partial SettingsOption? SelectedFont { get; set; }

    [ObservableProperty]
    public partial bool IsThemeExpanded { get; set; }

    [ObservableProperty]
    public partial bool IsLanguageExpanded { get; set; }

    [ObservableProperty]
    public partial bool IsFontExpanded { get; set; }

    public IReadOnlyList<ColorThemeOption> ColorThemeOptions { get; } =
        AppColorThemes.All.Select(theme => new ColorThemeOption(theme)).ToArray();

    [ObservableProperty]
    public partial ColorThemeOption SelectedColorTheme { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ColorThemeDropdownIcon))]
    [NotifyPropertyChangedFor(nameof(ColorThemeDropdownHint))]
    public partial bool IsColorThemeExpanded { get; set; }

    public string ColorThemeDropdownIcon => IsColorThemeExpanded ? "⌃" : "⌄";
    public string ColorThemeDropdownHint => LocalizationResourceManager.Instance[
        IsColorThemeExpanded ? "CloseColorThemes" : "SelectColorTheme"];

    public SettingsViewModel(ILocalUserService localUserService, ISupabaseService supabase, ISessionService sessionService, IPackingItemRepository packingItemRepository, ITripRepository tripRepository, IGoogleAuthService googleAuthService,
        TripReminderService reminders, ITripListPreloadService tripPreload, IWeatherPreloadService weatherPreload, IDocumentPreloadService documentPreload,
        PremiumViewModel premium) : base(localUserService, supabase, sessionService, packingItemRepository, tripRepository, googleAuthService)
    {
        (_reminders, _tripPreload, _weatherPreload, _documentPreload) = (reminders, tripPreload, weatherPreload, documentPreload);
        Premium = premium;
        SelectedTheme = ThemeOptions.FirstOrDefault(option => option.Id == AppThemeManager.GetSavedTheme()) ?? ThemeOptions[0];
        AppThemeManager.ApplySavedTheme();
        SelectedColorTheme = ColorThemeOptions.First(option => option.Id == AppThemeManager.CurrentColorTheme);
        SelectedColorTheme.IsSelected = true;
        SelectedLanguage = LanguageOptions.FirstOrDefault(option => option.Id == LocalizationResourceManager.Instance.CurrentLanguage) ?? LanguageOptions[0];
        _refreshingAppearanceAccess = true;
        SelectedFont = FontOptions.First(option => option.Id == AppFontManager.CurrentFont.Id);
        RefreshAppearanceAccess();
        LocalizationResourceManager.Instance.PropertyChanged += OnLanguageChanged;
    }

    [RelayCommand]
    private async Task DeleteAccountAsync()
    {
        if (Session.UserId is not { } account || Session.GlobalIsBusy)
            return;
        var strings = LocalizationResourceManager.Instance;
        DeleteAccountError = null;
        if (!await NoInternetPopup.EnsureOnlineAsync() || Session.UserId != account || Session.GlobalIsBusy)
            return;
        if (!await ConfirmPopup.AskAsync(strings["DeleteAccountConfirmTitle"], strings["DeleteAccountConfirmMessage"],
            strings["DeleteAccount"], strings["Cancel"]))
            return;
        if (!await NoInternetPopup.EnsureOnlineAsync() || Session.UserId != account || Session.GlobalIsBusy)
            return;
        if (!Session.IsAuthenticated)
        {
            DeleteAccountError = strings["DeleteAccountConnectionRequired"];
            return;
        }

        var deleted = false;
        try
        {
            Session.GlobalIsBusy = true;
            await _tripRepository.UnsubscribeFromTripChangesAsync();
            await _packingItemRepository.UnsubscribeFromPackingItemChangesAsync();
            try { await Session.DeleteAccountAsync(); }
            catch when (Session.UserId != account)
            {
                // The server committed but device credential storage reported an error.
                DeleteAccountError = strings["DeleteAccountLocalCleanupFailed"];
            }
            deleted = true;
            // Wait for in-flight reminder sync to finish after changing the account,
            // then cancel alarms before removing its cached rows and pending uploads.
            try { await _reminders.ResetAfterLogoutAsync(); }
            finally { await _localUserService.DeleteAccountDataAsync(account); }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Account deletion: {ex.GetType().Name}");
            DeleteAccountError = strings[deleted ? "DeleteAccountLocalCleanupFailed" : "DeleteAccountFailed"];
            if (!deleted && Session.IsAuthenticated)
            {
                try
                {
                    await _tripRepository.StartRealtimeAsync();
                    await _packingItemRepository.StartRealtimeAsync();
                }
                catch (Exception recoveryError) { System.Diagnostics.Debug.WriteLine(recoveryError.GetType().Name); }
            }
        }
        finally
        {
            Session.GlobalIsBusy = false;
        }

        if (deleted)
        {
            _tripPreload.Invalidate();
            _weatherPreload.Invalidate();
            _documentPreload.Invalidate();
            WeakReferenceMessenger.Default.Send(new LogoutCompletedMessage());
            await Shell.Current.GoToAsync("//TripList");
            if (DeleteAccountError is not null)
                await ConfirmPopup.ShowMessageAsync(strings["DeleteAccount"], DeleteAccountError);
        }
    }

    partial void OnSelectedThemeChanged(SettingsOption? value)
    {
        if (value is null)
            return;

        AppThemeManager.SaveTheme(value.Id);
        AppThemeManager.ApplyTheme(value.Id);
    }

    partial void OnSelectedLanguageChanged(SettingsOption? value)
    {
        if (value is not null)
            LocalizationResourceManager.Instance.SetLanguage(value.Id);
    }

    partial void OnSelectedFontChanged(SettingsOption? value)
    {
        if (value is not null)
        {
            if (!Premium.IsPremium && value != FontOptions[0])
            {
                SelectedFont = FontOptions[0];
                return;
            }
            if (_refreshingAppearanceAccess) return;
            AppFontManager.SetFont(value.Id);
        }
    }

    private bool _refreshingAppearanceAccess;

    public void RefreshAppearanceAccess()
    {
        _refreshingAppearanceAccess = true;
        try
        {
            AppFontManager.SetCustomizationAllowed(Premium.IsPremium);
            AppThemeManager.SetCustomizationAllowed(Premium.IsPremium);
            foreach (var option in FontOptions)
                option.IsEnabled = Premium.IsPremium || option == FontOptions[0];
            foreach (var option in ColorThemeOptions)
                option.IsEnabled = Premium.IsPremium || option == ColorThemeOptions[0];
            SelectedFont = FontOptions.First(option => option.Id == AppFontManager.CurrentFont.Id);
            SelectedColorTheme = ColorThemeOptions.First(option => option.Id == AppThemeManager.CurrentColorTheme);
            foreach (var option in ColorThemeOptions) option.IsSelected = option == SelectedColorTheme;
        }
        finally { _refreshingAppearanceAccess = false; }
    }

    partial void OnIsThemeExpandedChanged(bool value)
    {
        if (value) CollapseDropdowns(nameof(IsThemeExpanded));
    }

    partial void OnIsLanguageExpandedChanged(bool value)
    {
        if (value) CollapseDropdowns(nameof(IsLanguageExpanded));
    }

    partial void OnIsFontExpandedChanged(bool value)
    {
        if (value) CollapseDropdowns(nameof(IsFontExpanded));
    }

    partial void OnIsColorThemeExpandedChanged(bool value)
    {
        if (value) CollapseDropdowns(nameof(IsColorThemeExpanded));
    }

    public void CollapseDropdowns(string? except = null)
    {
        if (except != nameof(IsThemeExpanded)) IsThemeExpanded = false;
        if (except != nameof(IsColorThemeExpanded)) IsColorThemeExpanded = false;
        if (except != nameof(IsFontExpanded)) IsFontExpanded = false;
        if (except != nameof(IsLanguageExpanded)) IsLanguageExpanded = false;
    }

    [RelayCommand]
    private void ToggleColorTheme() => IsColorThemeExpanded = !IsColorThemeExpanded;

    [RelayCommand]
    private void SelectColorTheme(ColorThemeOption? option)
    {
        if (option is null || !option.IsEnabled || (!Premium.IsPremium && option != ColorThemeOptions[0]))
            return;

        AppThemeManager.SetColorTheme(option.Id);
        SelectedColorTheme = option;
        foreach (var item in ColorThemeOptions)
            item.IsSelected = item == option;
        IsColorThemeExpanded = false;
    }

    public void RefreshColorThemePreviews()
    {
        foreach (var option in ColorThemeOptions)
            option.Refresh();
    }

    private void OnLanguageChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (string.IsNullOrEmpty(e.PropertyName))
        {
            foreach (var option in ThemeOptions.Concat(LanguageOptions).Concat(FontOptions))
                option.Refresh();
            RefreshColorThemePreviews();
            OnPropertyChanged(nameof(ColorThemeDropdownHint));
        }
    }
}
