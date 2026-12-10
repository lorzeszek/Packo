namespace Packo.Helpers;

public static class AppThemeManager
{
    private const string ThemePreferenceKey = "app_theme";
    private const string DefaultTheme = "System";
    private const string ColorThemePreferenceKey = "app_color_theme";
    private static Application? _application;

    public static event EventHandler? AppearanceChanged;

    public static bool IsDarkMode => Application.Current?.RequestedTheme == AppTheme.Dark;

    public static string GetSavedColorTheme() =>
        AppColorThemes.Find(Preferences.Get(ColorThemePreferenceKey, "warm")).Id;

    public static void SetColorTheme(string id)
    {
        var theme = AppColorThemes.Find(id);
        Preferences.Set(ColorThemePreferenceKey, theme.Id);
        ApplyColorTheme();
    }

    public static string GetSavedTheme()
    {
        return Preferences.Get(ThemePreferenceKey, DefaultTheme);
    }

    public static void SaveTheme(string theme)
    {
        Preferences.Set(ThemePreferenceKey, theme);
    }

    public static void ApplyTheme(string theme)
    {
        if (Application.Current is null)
            return;

        Application.Current.UserAppTheme = theme switch
        {
            "Light" => AppTheme.Light,
            "Dark" => AppTheme.Dark,
            _ => AppTheme.Unspecified
        };
        ApplyColorTheme();
    }

    public static void ApplySavedTheme()
    {
        if (Application.Current is { } app && !ReferenceEquals(_application, app))
        {
            if (_application is not null)
                _application.RequestedThemeChanged -= OnRequestedThemeChanged;
            _application = app;
            app.RequestedThemeChanged += OnRequestedThemeChanged;
        }
        ApplyTheme(GetSavedTheme());
    }

    private static void OnRequestedThemeChanged(object? sender, AppThemeChangedEventArgs e) => ApplyColorTheme();

    private static void ApplyColorTheme()
    {
        if (Application.Current is not { } app)
            return;

        var theme = AppColorThemes.Find(GetSavedColorTheme());
        var palette = IsDarkMode ? theme.Dark : theme.Light;
        foreach (var (key, color) in palette.ToResources())
            app.Resources[key] = color;

        // These two surfaces used different light/dark combinations in the original UI.
        app.Resources["PackoInputSurface"] = IsDarkMode
            ? Microsoft.Maui.Graphics.Color.FromArgb(palette.SubtleSurface)
            : Microsoft.Maui.Graphics.Color.FromArgb(palette.RaisedSurface);
        app.Resources["PackoDetailText"] = IsDarkMode
            ? Microsoft.Maui.Graphics.Color.FromArgb(palette.SecondaryTextAlt)
            : Microsoft.Maui.Graphics.Color.FromArgb(palette.SecondaryText);
        AppearanceChanged?.Invoke(null, EventArgs.Empty);
    }
}
