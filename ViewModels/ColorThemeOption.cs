using CommunityToolkit.Mvvm.ComponentModel;
using Packo.Helpers;
using Packo.Models;
using Packo.Services;

namespace Packo.ViewModels;

public partial class ColorThemeOption(AppColorTheme theme) : ObservableObject
{
    public string Id => theme.Id;
    public string DisplayName => LocalizationResourceManager.Instance[theme.NameKey];
    private AppColorPalette Palette => AppThemeManager.IsDarkMode ? theme.Dark : theme.Light;
    public Color PreviewBackground => Color.FromArgb(Palette.PageBackground);
    public Color PreviewSurface => Color.FromArgb(Palette.AccentSoft);
    public Color PreviewAccent => Color.FromArgb(Palette.Accent);
    public Color PreviewText => Color.FromArgb(Palette.PrimaryText);
    public string AccessibilityDescription => IsSelected
        ? $"{DisplayName}, {LocalizationResourceManager.Instance["ColorThemeSelected"]}"
        : DisplayName;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AccessibilityDescription))]
    public partial bool IsSelected { get; set; }

    [ObservableProperty]
    public partial bool IsEnabled { get; set; } = true;

    public void Refresh() => OnPropertyChanged(string.Empty);
}
