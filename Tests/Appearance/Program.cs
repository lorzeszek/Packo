using System.Text.RegularExpressions;
using System.Xml.Linq;
using Packo.Helpers;
using Packo.Services;
using Packo.ViewModels;

var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../"));
var app = new Application();
Application.Current = app;
AppThemeManager.ApplySavedTheme();
Check(AppThemeManager.GetSavedColorTheme() == "warm", "Existing installations keep the warm palette.");
Check(AppThemeManager.GetSavedTheme() == "System", "The default appearance still follows the system.");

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
foreach (var language in new[] { "English", "Polski" })
{
    strings.SetLanguage(language);
    foreach (var theme in AppColorThemes.All)
    {
        var option = new ColorThemeOption(theme) { IsSelected = true };
        Check(!option.DisplayName.Contains('!'), "Every palette has a localized name.");
        Check(option.AccessibilityDescription.Contains(strings["ColorThemeSelected"]), "Selection has an accessible label.");
    }
    Check(AppThemeManager.GetSavedColorTheme() == "ocean" && AppThemeManager.GetSavedTheme() == "Light",
        "Changing language keeps both appearance preferences.");
}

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

Console.WriteLine($"PASS: {AppColorThemes.All.Count} palettes in both appearances; {usedColors.Count} UI resources; persistence, system changes, localization and contrast.");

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
