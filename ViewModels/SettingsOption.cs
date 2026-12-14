using CommunityToolkit.Mvvm.ComponentModel;
using Packo.Services;

namespace Packo.ViewModels;

public partial class SettingsOption(string id, string name, bool localize = false, string? fontFamily = null) : ObservableObject
{
    public string Id => id;
    public string DisplayName => localize ? LocalizationResourceManager.Instance[name] : name;
    public string? FontFamily => fontFamily;
    public bool HasFontPreview => fontFamily is not null;
    public string AccessibilityDescription => IsSelected
        ? $"{DisplayName}, {LocalizationResourceManager.Instance["SettingsOptionSelected"]}"
        : DisplayName;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AccessibilityDescription))]
    public partial bool IsSelected { get; set; }

    [ObservableProperty]
    public partial bool IsEnabled { get; set; } = true;

    public void Refresh() => OnPropertyChanged(string.Empty);
}
