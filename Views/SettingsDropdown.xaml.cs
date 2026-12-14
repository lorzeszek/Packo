using Packo.ViewModels;

namespace Packo.Views;

public partial class SettingsDropdown : ContentView
{
    public static readonly BindableProperty ItemsSourceProperty = BindableProperty.Create(
        nameof(ItemsSource), typeof(IReadOnlyList<SettingsOption>), typeof(SettingsDropdown),
        propertyChanged: OnSelectionChanged);

    public static readonly BindableProperty SelectedItemProperty = BindableProperty.Create(
        nameof(SelectedItem), typeof(SettingsOption), typeof(SettingsDropdown), defaultBindingMode: BindingMode.TwoWay,
        propertyChanged: OnSelectionChanged);

    public static readonly BindableProperty IsExpandedProperty = BindableProperty.Create(
        nameof(IsExpanded), typeof(bool), typeof(SettingsDropdown), false, BindingMode.TwoWay);

    public static readonly BindableProperty SelectionHintProperty = BindableProperty.Create(
        nameof(SelectionHint), typeof(string), typeof(SettingsDropdown));

    public static readonly BindableProperty DropdownAutomationIdProperty = BindableProperty.Create(
        nameof(DropdownAutomationId), typeof(string), typeof(SettingsDropdown));

    public IReadOnlyList<SettingsOption>? ItemsSource
    {
        get => (IReadOnlyList<SettingsOption>?)GetValue(ItemsSourceProperty);
        set => SetValue(ItemsSourceProperty, value);
    }

    public SettingsOption? SelectedItem
    {
        get => (SettingsOption?)GetValue(SelectedItemProperty);
        set => SetValue(SelectedItemProperty, value);
    }

    public bool IsExpanded
    {
        get => (bool)GetValue(IsExpandedProperty);
        set => SetValue(IsExpandedProperty, value);
    }

    public string? SelectionHint
    {
        get => (string?)GetValue(SelectionHintProperty);
        set => SetValue(SelectionHintProperty, value);
    }

    public string? DropdownAutomationId
    {
        get => (string?)GetValue(DropdownAutomationIdProperty);
        set => SetValue(DropdownAutomationIdProperty, value);
    }

    public SettingsDropdown() => InitializeComponent();

    private static void OnSelectionChanged(BindableObject bindable, object oldValue, object newValue)
    {
        var dropdown = (SettingsDropdown)bindable;
        if (dropdown.ItemsSource is not { } options) return;
        foreach (var option in options)
            option.IsSelected = ReferenceEquals(option, dropdown.SelectedItem);
    }

    private void OnDropdownClicked(object? sender, EventArgs e) => IsExpanded = !IsExpanded;

    private void OnOptionClicked(object? sender, EventArgs e)
    {
        if (sender is not Button { CommandParameter: SettingsOption { IsEnabled: true } option }) return;
        SelectedItem = option;
        IsExpanded = false;
    }
}
