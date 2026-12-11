using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Packo.Helpers;

namespace Packo;

public partial class AppShell
{
    protected override void OnHandlerChanging(HandlerChangingEventArgs args)
    {
        AppFontManager.FontChanged -= OnMenuFontChanged;
        if (args.OldHandler?.PlatformView is FrameworkElement view)
            view.Loaded -= OnNativeShellLoaded;
        base.OnHandlerChanging(args);
    }

    protected override void OnHandlerChanged()
    {
        base.OnHandlerChanged();
        if (Handler?.PlatformView is not FrameworkElement view) return;
        view.Loaded += OnNativeShellLoaded;
        AppFontManager.FontChanged += OnMenuFontChanged;
        ApplyMenuFont();
    }

    private void OnNativeShellLoaded(object sender, RoutedEventArgs e) => ApplyMenuFont();

    private void OnMenuFontChanged(object? sender, EventArgs e) => Dispatcher.Dispatch(ApplyMenuFont);

    private void ApplyMenuFont()
    {
        if (Handler?.PlatformView is not FrameworkElement view
            || Handler.MauiContext?.Services.GetService<IFontManager>() is not { } fontManager)
            return;

        var font = Microsoft.Maui.Font.OfSize(AppFontManager.GetSavedFont().Family, 12);
        ApplyMenuFont(view, fontManager.GetFontFamily(font));
    }

    private static void ApplyMenuFont(DependencyObject view, FontFamily fontFamily)
    {
        if (view is NavigationView navigation)
            navigation.FontFamily = fontFamily;
        else if (view is NavigationViewItem item)
            item.FontFamily = fontFamily;

        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(view); index++)
            ApplyMenuFont(VisualTreeHelper.GetChild(view, index), fontFamily);
    }
}
