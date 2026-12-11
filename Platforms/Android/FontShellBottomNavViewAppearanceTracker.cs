using Android.Graphics;
using Android.Views;
using Android.Widget;
using Google.Android.Material.BottomNavigation;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Maui.Controls.Platform.Compatibility;
using Packo.Helpers;
using NativeView = Android.Views.View;

namespace Packo.Platforms.Android;

public sealed class FontShellBottomNavViewAppearanceTracker : ShellBottomNavViewAppearanceTracker
{
    private readonly IShellContext _shellContext;
    private BottomNavigationView? _bottomView;

    public FontShellBottomNavViewAppearanceTracker(IShellContext shellContext, ShellItem shellItem)
        : base(shellContext, shellItem)
    {
        _shellContext = shellContext;
        AppFontManager.FontChanged += OnFontChanged;
    }

    public override void SetAppearance(BottomNavigationView bottomView, IShellAppearanceElement appearance)
    {
        base.SetAppearance(bottomView, appearance);
        _bottomView = bottomView;
        ApplyFont();
    }

    public override void ResetAppearance(BottomNavigationView bottomView)
    {
        base.ResetAppearance(bottomView);
        _bottomView = bottomView;
        ApplyFont();
    }

    private void OnFontChanged(object? sender, EventArgs e) => MainThread.BeginInvokeOnMainThread(ApplyFont);

    private void ApplyFont()
    {
        if (_bottomView is not { } bottomView
            || _shellContext.Shell.Handler?.MauiContext?.Services.GetService<IFontManager>() is not { } fontManager)
            return;

        var font = Microsoft.Maui.Font.OfSize(AppFontManager.GetSavedFont().Family, 12);
        var regular = fontManager.GetTypeface(font);
        var bold = fontManager.GetTypeface(font.WithWeight(FontWeight.Bold));
        ApplyToLabels(bottomView, regular, bold);
    }

    private static void ApplyToLabels(NativeView view, Typeface? regular, Typeface? bold)
    {
        // Material keeps separate labels for the selected and unselected states.
        if (view is TextView label)
        {
            var typeface = label.Typeface?.IsBold == true ? bold : regular;
            if (typeface is not null)
                label.Typeface = typeface;
        }
        else if (view is ViewGroup group)
        {
            for (var index = 0; index < group.ChildCount; index++)
            {
                if (group.GetChildAt(index) is { } child)
                    ApplyToLabels(child, regular, bold);
            }
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            AppFontManager.FontChanged -= OnFontChanged;
            _bottomView = null;
        }
        base.Dispose(disposing);
    }
}
