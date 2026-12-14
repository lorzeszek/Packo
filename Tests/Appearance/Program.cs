using System.Text.RegularExpressions;
using System.Xml.Linq;
using Packo.Helpers;
using Packo.Services;
using Packo.ViewModels;

var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../"));
var app = new Application();
Application.Current = app;
AppThemeManager.ApplySavedTheme();
AppFontManager.ApplySavedFont();
Check(AppFontManager.GetSavedFont().Id == "open-sans", "Existing installations keep Open Sans.");
Check(AppThemeManager.GetSavedColorTheme() == "warm", "Existing installations keep the warm palette.");
Check(AppThemeManager.GetSavedTheme() == "System", "The default appearance still follows the system.");
AppFontManager.SetFont("lato");
AppThemeManager.SetColorTheme("ocean");
Check(AppFontManager.GetSavedFont().Id == "open-sans" && AppThemeManager.GetSavedColorTheme() == "warm",
    "Free users cannot save a Premium font or color theme.");
AppFontManager.SetCustomizationAllowed(true);
AppThemeManager.SetCustomizationAllowed(true);

var xamlFiles = new[] { Path.Combine(root, "AppShell.xaml"), Path.Combine(root, "Resources/Styles/Styles.xaml") }
    .Concat(Directory.EnumerateFiles(Path.Combine(root, "Views"), "*.xaml"))
    .Concat(Directory.EnumerateFiles(Path.Combine(root, "Popups"), "*.xaml"));
var usedColors = xamlFiles.SelectMany(path => Regex.Matches(File.ReadAllText(path), @"\{DynamicResource (Packo\w+)\}")
    .Select(match => match.Groups[1].Value)).ToHashSet();

foreach (var theme in AppColorThemes.All)
{
    AppThemeManager.SetColorTheme(theme.Id);
    foreach (var mode in new[] { "Light", "Dark" })
    {
        AppThemeManager.SaveTheme(mode);
        AppThemeManager.ApplyTheme(mode);
        var palette = mode == "Dark" ? theme.Dark : theme.Light;
        Check(usedColors.All(app.Resources.ContainsKey), $"{theme.Id}/{mode}: every UI color is supplied.");
        Check(ColorValue("PackoPageBackground").Equals(Color.FromArgb(palette.PageBackground)), "The page uses the chosen palette.");
        Check(ColorValue("PackoAccent").Equals(Color.FromArgb(palette.Accent)), "The accent follows the appearance mode.");
        Check(Contrast(palette.PrimaryText, palette.PageBackground) >= 7, "Main text remains legible.");
        Check(Contrast("#FFFFFF", palette.PrimaryButtonBackground) >= 4.5, "Primary button labels remain legible.");
        var option = new ColorThemeOption(theme);
        Check(option.PreviewAccent.Equals(ColorValue("PackoAccent")), "Swatches match the actual active variant.");

        // A new app instance represents a restart, retaining preferences but no previous resources.
        app = new Application();
        Application.Current = app;
        AppThemeManager.ApplySavedTheme();
        AppFontManager.ApplySavedFont();
        Check(AppThemeManager.GetSavedColorTheme() == theme.Id && AppThemeManager.GetSavedTheme() == mode,
            "Color theme and appearance mode survive restart independently.");
        Check(ColorValue("PackoPageBackground").Equals(Color.FromArgb(palette.PageBackground)), "Saved colors are applied at startup.");
    }
}

AppThemeManager.SetColorTheme("ocean");
AppThemeManager.SaveTheme("System");
AppThemeManager.ApplyTheme("System");
app.PlatformTheme = AppTheme.Dark;
Check(ColorValue("PackoPageBackground").Equals(Color.FromArgb(AppColorThemes.Find("ocean").Dark.PageBackground)),
    "System appearance changes update the current palette.");
AppThemeManager.SaveTheme("Light");
AppThemeManager.ApplyTheme("Light");
app.PlatformTheme = AppTheme.Light;
app.PlatformTheme = AppTheme.Dark;
Check(!AppThemeManager.IsDarkMode, "A fixed appearance ignores system changes.");

var strings = LocalizationResourceManager.Instance;
var systemOption = new SettingsOption("System", "SystemTheme", true) { IsSelected = true };
foreach (var language in new[] { "English", "Polski" })
{
    strings.SetLanguage(language);
    systemOption.Refresh();
    Check(systemOption.Id == "System" && systemOption.DisplayName == strings["SystemTheme"],
        "Appearance options keep stable IDs while their names follow the language.");
    Check(systemOption.AccessibilityDescription.Contains(strings["SettingsOptionSelected"]),
        "Dropdown selections have localized accessible labels.");
    foreach (var key in new[] { "Font", "SelectFont", "CloseSettingsOptions", "SettingsOptionSelected",
        "PremiumBenefitFonts", "PremiumBenefitTrips", "PlacesFreeSearchesRemaining", "PlacesFreeSearchesExhausted",
        "TripLimitReachedTitle", "TripLimitReachedMessage" })
        Check(!strings[key].Contains('!'), "New dropdown text exists in both languages.");
    foreach (var theme in AppColorThemes.All)
    {
        var option = new ColorThemeOption(theme) { IsSelected = true };
        Check(!option.DisplayName.Contains('!'), "Every palette has a localized name.");
        Check(option.AccessibilityDescription.Contains(strings["ColorThemeSelected"]), "Selection has an accessible label.");
    }
    Check(AppThemeManager.GetSavedColorTheme() == "ocean" && AppThemeManager.GetSavedTheme() == "Light",
        "Changing language keeps both appearance preferences.");
}

var fontNotifications = 0;
EventHandler onFontChanged = (_, _) =>
{
    fontNotifications++;
    Check((string)app.Resources[AppFontManager.ResourceKey] == AppFontManager.GetSavedFont().Family,
        "Native menu subscribers see the current saved font and the updated UI resource.");
};
AppFontManager.FontChanged += onFontChanged;
foreach (var font in AppFontManager.Fonts)
{
    Check(File.Exists(Path.Combine(root, "Resources/Fonts", font.FileName)), "Each selectable font is bundled for offline use.");
    var previousNotifications = fontNotifications;
    AppFontManager.SetFont(font.Id);
    Check(fontNotifications > previousNotifications, "Font changes notify native menu labels immediately.");
    Check((string)app.Resources[AppFontManager.ResourceKey] == font.Family, "Font changes update the active UI resource immediately.");
    app = new Application();
    Application.Current = app;
    previousNotifications = fontNotifications;
    AppFontManager.ApplySavedFont();
    Check(fontNotifications > previousNotifications, "Applying the saved font also notifies native controls.");
    AppThemeManager.ApplySavedTheme();
    strings.SetLanguage("Polski");
    Check(AppFontManager.GetSavedFont() == font && (string)app.Resources[AppFontManager.ResourceKey] == font.Family,
        "Font selection survives restart, palette application and language changes.");
    Check(AppThemeManager.GetSavedColorTheme() == "ocean" && AppThemeManager.GetSavedTheme() == "Light",
        "Changing fonts keeps the selected appearance and palette.");
}
AppFontManager.FontChanged -= onFontChanged;
AppFontManager.SetFont("lato");
AppThemeManager.SetColorTheme("ocean");
AppFontManager.SetCustomizationAllowed(false);
AppThemeManager.SetCustomizationAllowed(false);
Check(AppFontManager.CurrentFont.Id == "open-sans" && AppThemeManager.CurrentColorTheme == "warm"
    && (string)app.Resources[AppFontManager.ResourceKey] == "OpenSansRegular",
    "Logout or Premium expiry immediately applies the free font and theme.");
Check(AppFontManager.GetSavedFont().Id == "lato" && AppThemeManager.GetSavedColorTheme() == "ocean",
    "Losing Premium does not erase the saved appearance preference.");
app = new Application();
Application.Current = app;
AppFontManager.ApplySavedFont();
AppThemeManager.ApplySavedTheme();
Check((string)app.Resources[AppFontManager.ResourceKey] == "OpenSansRegular" && AppThemeManager.CurrentColorTheme == "warm",
    "A saved Premium appearance cannot bypass the access check after restart.");
AppFontManager.SetCustomizationAllowed(true);
AppThemeManager.SetCustomizationAllowed(true);
Check(AppFontManager.CurrentFont.Id == "lato" && AppThemeManager.CurrentColorTheme == "ocean",
    "Verified Premium restores the saved appearance.");
Preferences.Set("app_font", "removed-font");
AppFontManager.ApplySavedFont();
Check((string)app.Resources[AppFontManager.ResourceKey] == "OpenSansRegular", "Unknown saved fonts fall back safely.");
AppFontManager.SetFont("invalid");
Check(Preferences.Get("app_font", "") == "open-sans", "Invalid font IDs are normalized before saving.");

foreach (var suffix in new[] { "", ".pl" })
{
    var resources = XDocument.Load(Path.Combine(root, $"Resources/Strings/AppResources{suffix}.resx"));
    var names = resources.Root!.Elements("data").Select(element => (string)element.Attribute("name")!).ToArray();
    Check(names.Length == names.Distinct().Count(), "Localization keys stay unique.");
}

Preferences.Set("app_color_theme", "removed-theme");
AppThemeManager.ApplySavedTheme();
Check(AppThemeManager.GetSavedColorTheme() == "warm", "Unknown saved palettes fall back safely.");
AppThemeManager.SetColorTheme("invalid");
Check(Preferences.Get("app_color_theme", "") == "warm", "Invalid palette IDs are normalized before saving.");

Console.WriteLine($"PASS: {AppColorThemes.All.Count} palettes in both appearances; {AppFontManager.Fonts.Count} fonts; {usedColors.Count} UI resources; persistence, system changes, localization and contrast.");

Color ColorValue(string key) => (Color)app.Resources[key];
static void Check(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}
static double Contrast(string first, string second)
{
    static double Luminance(string hex)
    {
        var color = Color.FromArgb(hex);
        static double Linear(double channel) => channel <= 0.04045 ? channel / 12.92 : Math.Pow((channel + 0.055) / 1.055, 2.4);
        return 0.2126 * Linear(color.Red) + 0.7152 * Linear(color.Green) + 0.0722 * Linear(color.Blue);
    }
    var a = Luminance(first);
    var b = Luminance(second);
    return (Math.Max(a, b) + 0.05) / (Math.Min(a, b) + 0.05);
}
