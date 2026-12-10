using Packo.Models;

namespace Packo.Helpers;

public static class AppColorThemes
{
    private static readonly AppColorPalette WarmLight = new();
    private static readonly AppColorPalette WarmDark = new()
    {
        PageBackground = "#151515", Surface = "#242321", RaisedSurface = "#302F2C",
        PrimaryText = "#F7F4EF", SecondaryText = "#B6B3AC", SecondaryTextAlt = "#C4BEB6",
        Accent = "#F3A886", AccentStrong = "#F3A886", AccentSoft = "#382A24",
        Border = "#383632", ControlBorder = "#48453F", SubtleSurface = "#363431",
        InsetSurfaceDeep = "#1D1C1A", ShellAccent = "#F3A886",
        ShellUnselected = "#8B8780", ShellDisabled = "#5C5954"
    };

    public static IReadOnlyList<AppColorTheme> All { get; } = Array.AsReadOnly<AppColorTheme>(
    [
        new("warm", "ColorThemeWarm", WarmLight, WarmDark),
        new("ocean", "ColorThemeOcean", WarmLight with
        {
            PageBackground = "#F2F7FA", Surface = "#FAFDFF", RaisedSurface = "#E9F1F6",
            PrimaryText = "#203442", SecondaryText = "#617786", SecondaryTextAlt = "#4E6575",
            Accent = "#3685AD", AccentStrong = "#246A92", AccentSoft = "#DEEFF8",
            Border = "#DEE8EF", ControlBorder = "#D1E0EA", SubtleSurface = "#E7EFF5",
            ShellAccent = "#246A92", ShellUnselected = "#8094A2", ShellDisabled = "#C5D4DE",
            PrimaryButtonBackground = "#246A92"
        }, WarmDark with
        {
            PageBackground = "#111B23", Surface = "#1B2A35", RaisedSurface = "#263947",
            PrimaryText = "#EFF7FC", SecondaryText = "#A8BECD", SecondaryTextAlt = "#BED2DF",
            Accent = "#83C8EE", AccentStrong = "#83C8EE", AccentSoft = "#213E51",
            Border = "#304653", ControlBorder = "#425C6C", SubtleSurface = "#2C414F",
            InsetSurfaceDeep = "#16232D", ShellAccent = "#83C8EE",
            ShellUnselected = "#839CAC", ShellDisabled = "#4D6473", PrimaryButtonBackground = "#246A92"
        }),
        new("forest", "ColorThemeForest", WarmLight with
        {
            PageBackground = "#F3F7F2", Surface = "#FBFDF9", RaisedSurface = "#EBF1E8",
            PrimaryText = "#25382B", SecondaryText = "#637766", SecondaryTextAlt = "#4E6554",
            Accent = "#51805E", AccentStrong = "#35664C", AccentSoft = "#E1EEE0",
            Border = "#DEE8DB", ControlBorder = "#D0DECD", SubtleSurface = "#E7EFE4",
            ShellAccent = "#35664C", ShellUnselected = "#849681", ShellDisabled = "#CBD7C6",
            PrimaryButtonBackground = "#35664C"
        }, WarmDark with
        {
            PageBackground = "#141D17", Surface = "#202C23", RaisedSurface = "#2D3C30",
            PrimaryText = "#EFF6EB", SecondaryText = "#AFC2AD", SecondaryTextAlt = "#C1D2BB",
            Accent = "#9CCC9D", AccentStrong = "#9CCC9D", AccentSoft = "#2A422F",
            Border = "#354838", ControlBorder = "#48604C", SubtleSurface = "#334737",
            InsetSurfaceDeep = "#19241C", ShellAccent = "#9CCC9D",
            ShellUnselected = "#8A9F87", ShellDisabled = "#52654F", PrimaryButtonBackground = "#35664C"
        }),
        new("lavender", "ColorThemeLavender", WarmLight with
        {
            PageBackground = "#F7F4FB", Surface = "#FDFBFF", RaisedSurface = "#F0EAF7",
            PrimaryText = "#342A43", SecondaryText = "#796A88", SecondaryTextAlt = "#62526F",
            Accent = "#9470BE", AccentStrong = "#6B4C9A", AccentSoft = "#ECE2F7",
            Border = "#E8DFEF", ControlBorder = "#DCCFE8", SubtleSurface = "#EDE6F4",
            ShellAccent = "#6B4C9A", ShellUnselected = "#9C8BA9", ShellDisabled = "#D5C9E0",
            PrimaryButtonBackground = "#6B4C9A"
        }, WarmDark with
        {
            PageBackground = "#1B1622", Surface = "#2A2235", RaisedSurface = "#3A2F48",
            PrimaryText = "#F7F0FD", SecondaryText = "#C1AFCF", SecondaryTextAlt = "#D2C0DF",
            Accent = "#C7A6EE", AccentStrong = "#C7A6EE", AccentSoft = "#423052",
            Border = "#473852", ControlBorder = "#5D4A6B", SubtleSurface = "#41344F",
            InsetSurfaceDeep = "#221C2B", ShellAccent = "#C7A6EE",
            ShellUnselected = "#A18CB2", ShellDisabled = "#655372", PrimaryButtonBackground = "#6B4C9A"
        }),
        new("rose", "ColorThemeRose", WarmLight with
        {
            PageBackground = "#FBF4F5", Surface = "#FFFAFB", RaisedSurface = "#F7EAEE",
            PrimaryText = "#432C34", SecondaryText = "#876B76", SecondaryTextAlt = "#70535E",
            Accent = "#C77490", AccentStrong = "#9B435C", AccentSoft = "#F8E1E9",
            Border = "#EFDEE4", ControlBorder = "#E7CDD7", SubtleSurface = "#F5E6EC",
            ShellAccent = "#9B435C", ShellUnselected = "#AA8B96", ShellDisabled = "#E0C9D1",
            PrimaryButtonBackground = "#9B435C"
        }, WarmDark with
        {
            PageBackground = "#22171C", Surface = "#33232B", RaisedSurface = "#46303B",
            PrimaryText = "#FDEFF4", SecondaryText = "#D0AFBE", SecondaryTextAlt = "#DFC0CD",
            Accent = "#F0A5C0", AccentStrong = "#F0A5C0", AccentSoft = "#522D3D",
            Border = "#523843", ControlBorder = "#6A4A59", SubtleSurface = "#4D3440",
            InsetSurfaceDeep = "#2B1D24", ShellAccent = "#F0A5C0",
            ShellUnselected = "#B18C9C", ShellDisabled = "#725361", PrimaryButtonBackground = "#9B435C"
        })
    ]);

    public static AppColorTheme Find(string? id) => All.FirstOrDefault(theme => theme.Id == id) ?? All[0];
}
