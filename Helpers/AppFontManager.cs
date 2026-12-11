namespace Packo.Helpers;

public sealed record AppFont(string Id, string DisplayName, string FileName, string Family);

public static class AppFontManager
{
    private const string PreferenceKey = "app_font";
    public const string ResourceKey = "PackoFontFamily";

    public static event EventHandler? FontChanged;

    public static IReadOnlyList<AppFont> Fonts { get; } = (AppFont[])
    [
        new("open-sans", "Open Sans", "OpenSans-Regular.ttf", "OpenSansRegular"),
        new("lato", "Lato", "Lato-Regular.ttf", "LatoRegular"),
        new("pt-serif", "PT Serif", "PT_Serif-Web-Regular.ttf", "PTSerifRegular"),
        new("varela-round", "Varela Round", "VarelaRound-Regular.ttf", "VarelaRoundRegular"),
        new("space-mono", "Space Mono", "SpaceMono-Regular.ttf", "SpaceMonoRegular")
    ];

    public static AppFont GetSavedFont() => Find(Preferences.Get(PreferenceKey, Fonts[0].Id));

    public static void SetFont(string id)
    {
        var font = Find(id);
        Preferences.Set(PreferenceKey, font.Id);
        Apply(font);
    }

    public static void ApplySavedFont() => Apply(GetSavedFont());

    private static AppFont Find(string id) => Fonts.FirstOrDefault(font => font.Id == id) ?? Fonts[0];

    private static void Apply(AppFont font)
    {
        if (Application.Current is { } app)
        {
            app.Resources[ResourceKey] = font.Family;
            FontChanged?.Invoke(null, EventArgs.Empty);
        }
    }
}
