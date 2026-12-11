using Microsoft.Maui.Controls;
using Microsoft.Maui.Graphics;

namespace Packo.Views;

public class TripStatusLabel : Label
{
    private const string PulseAnimation = "TripStartingSoonPulse";
    private static readonly Color NormalTextColor = Color.FromArgb("#5D514B");
    private Page? _page;
    private bool _pageVisible;
    private bool _isLoaded;

    public static readonly BindableProperty IsStartingSoonProperty = BindableProperty.Create(
        nameof(IsStartingSoon), typeof(bool), typeof(TripStatusLabel), false,
        propertyChanged: (bindable, _, _) => ((TripStatusLabel)bindable).UpdatePulse());

    public static readonly BindableProperty AccentTextColorProperty = BindableProperty.Create(
        nameof(AccentTextColor), typeof(Color), typeof(TripStatusLabel), Color.FromArgb("#A85D3C"),
        propertyChanged: (bindable, _, _) => ((TripStatusLabel)bindable).UpdatePulse());

    public bool IsStartingSoon
    {
        get => (bool)GetValue(IsStartingSoonProperty);
        set => SetValue(IsStartingSoonProperty, value);
    }

    public Color AccentTextColor
    {
        get => (Color)GetValue(AccentTextColorProperty);
        set => SetValue(AccentTextColorProperty, value);
    }

    public TripStatusLabel()
    {
        SetDynamicResource(FontFamilyProperty, "PackoFontFamily");
        TextColor = NormalTextColor;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnLoaded(object? sender, EventArgs e)
    {
        _isLoaded = true;
        DetachPage();
        for (Element? ancestor = Parent; ancestor is not null; ancestor = ancestor.Parent)
        {
            if (ancestor is not Page page)
                continue;
            _page = page;
            _page.Appearing += OnPageAppearing;
            _page.Disappearing += OnPageDisappearing;
            break;
        }

        _pageVisible = true;
        // Wait until the native view has completed its Loaded event before starting.
        Dispatcher.Dispatch(UpdatePulse);
    }

    private void OnUnloaded(object? sender, EventArgs e)
    {
        _isLoaded = false;
        _pageVisible = false;
        UpdatePulse();
        DetachPage();
    }

    private void DetachPage()
    {
        if (_page is null)
            return;
        _page.Appearing -= OnPageAppearing;
        _page.Disappearing -= OnPageDisappearing;
        _page = null;
    }

    private void OnPageAppearing(object? sender, EventArgs e)
    {
        _pageVisible = true;
        Dispatcher.Dispatch(UpdatePulse);
    }

    private void OnPageDisappearing(object? sender, EventArgs e)
    {
        _pageVisible = false;
        UpdatePulse();
    }

    protected override void OnHandlerChanged()
    {
        base.OnHandlerChanged();
        if (_isLoaded)
            Dispatcher.Dispatch(UpdatePulse);
    }

    private void UpdatePulse()
    {
        this.AbortAnimation(PulseAnimation);
        var restingColor = IsStartingSoon ? AccentTextColor : NormalTextColor;
        TextColor = restingColor;
        if (!IsStartingSoon || !_isLoaded || !_pageVisible || Handler is null)
            return;

        // Keep the color change visible even for the pale accents of dark themes.
        var darkestChannel = Math.Min(restingColor.Red, Math.Min(restingColor.Green, restingColor.Blue));
        var peakTint = Math.Min(0.7f, 0.24f / Math.Max(0.01f, 1 - darkestChannel));

        // A smooth two-second cycle: one second towards the lighter tint, one back.
        // Only the glyph color changes; the text stays fully opaque and the badge stays still.
        new Animation(progress =>
        {
            var amount = (float)((1 - Math.Cos(progress * 2 * Math.PI)) * 0.5) * peakTint;
            TextColor = new Color(
                restingColor.Red + (1 - restingColor.Red) * amount,
                restingColor.Green + (1 - restingColor.Green) * amount,
                restingColor.Blue + (1 - restingColor.Blue) * amount,
                restingColor.Alpha);
        }).Commit(this, PulseAnimation, rate: 32, length: 2000, easing: Easing.Linear,
            repeat: () => IsStartingSoon && _isLoaded && _pageVisible && Handler is not null);
    }
}
