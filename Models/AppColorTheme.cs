using Microsoft.Maui.Graphics;

namespace Packo.Models;

public sealed record AppColorTheme(string Id, string NameKey, AppColorPalette Light, AppColorPalette Dark);

public sealed record AppColorPalette
{
    public string PageBackground { get; init; } = "#F8F7F4";
    public string Surface { get; init; } = "#FFFDF9";
    public string RaisedSurface { get; init; } = "#F5F2ED";
    public string PrimaryText { get; init; } = "#282723";
    public string SecondaryText { get; init; } = "#77756F";
    public string Accent { get; init; } = "#E88D68";
    public string AccentStrong { get; init; } = "#A85D3C";
    public string AccentSoft { get; init; } = "#FCE9DE";
    public string Border { get; init; } = "#EEEAE3";
    public string ControlBorder { get; init; } = "#EEEAE3";
    public string SubtleSurface { get; init; } = "#F1EFEA";
    public string InsetSurfaceDeep { get; init; } = "#FFFFFF";
    public string SecondaryTextAlt { get; init; } = "#5E5B55";
    public string ShellAccent { get; init; } = "#D97855";
    public string ShellUnselected { get; init; } = "#9A948C";
    public string ShellDisabled { get; init; } = "#D4D0C9";
    public string PrimaryButtonBackground { get; init; } = "#A85D3C";

    public IReadOnlyDictionary<string, Color> ToResources() => new Dictionary<string, string>
    {
        ["PackoPageBackground"] = PageBackground,
        ["PackoSurface"] = Surface,
        ["PackoRaisedSurface"] = RaisedSurface,
        ["PackoPrimaryText"] = PrimaryText,
        ["PackoSecondaryText"] = SecondaryText,
        ["PackoAccent"] = Accent,
        ["PackoAccentStrong"] = AccentStrong,
        ["PackoAccentSoft"] = AccentSoft,
        ["PackoBorder"] = Border,
        ["PackoControlBorder"] = ControlBorder,
        ["PackoSubtleSurface"] = SubtleSurface,
        ["PackoFieldBackground"] = InsetSurfaceDeep,
        ["PackoSecondaryTextAlt"] = SecondaryTextAlt,
        ["PackoShellAccent"] = ShellAccent,
        ["PackoShellUnselected"] = ShellUnselected,
        ["PackoShellDisabled"] = ShellDisabled,
        ["PackoPrimaryButtonBackground"] = PrimaryButtonBackground
    }.ToDictionary(pair => pair.Key, pair => Color.FromArgb(pair.Value));
}
