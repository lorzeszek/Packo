#if ANDROID
using Android.Graphics;
using Android.Views;
using Paint = Android.Graphics.Paint;
#elif WINDOWS
using Microsoft.Graphics.Canvas.Effects;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml.Hosting;
using System.Numerics;
#endif

namespace Packo.Views;

// Desaturate the rendered content, including nested images and animated icons.
public class GrayscaleGrid : Grid
{
    public static readonly BindableProperty IsGrayscaleProperty = BindableProperty.Create(
        nameof(IsGrayscale), typeof(bool), typeof(GrayscaleGrid), false,
        propertyChanged: (bindable, _, _) => ((GrayscaleGrid)bindable).UpdateGrayscale());

    public bool IsGrayscale
    {
        get => (bool)GetValue(IsGrayscaleProperty);
        set => SetValue(IsGrayscaleProperty, value);
    }

#if ANDROID
    private Paint? _grayscalePaint;
    private ColorMatrixColorFilter? _grayscaleFilter;
#elif WINDOWS
    private SpriteVisual? _grayscaleVisual;
    private CompositionEffectBrush? _grayscaleBrush;
    private CompositionBackdropBrush? _backdropBrush;
#endif

    protected override void OnHandlerChanged()
    {
        base.OnHandlerChanged();
        UpdateGrayscale();
    }

    protected override void OnHandlerChanging(HandlerChangingEventArgs args)
    {
        ClearGrayscale();
        base.OnHandlerChanging(args);
    }

    private void UpdateGrayscale()
    {
        if (!IsGrayscale)
        {
            ClearGrayscale();
            return;
        }

#if ANDROID
        if (Handler?.PlatformView is not Android.Views.View platformView || _grayscalePaint is not null)
            return;

        using var matrix = new ColorMatrix();
        matrix.SetSaturation(0);
        _grayscaleFilter = new ColorMatrixColorFilter(matrix);
        _grayscalePaint = new Paint();
        _grayscalePaint.SetColorFilter(_grayscaleFilter);
        platformView.SetLayerType(LayerType.Hardware, _grayscalePaint);
#elif WINDOWS
        if (Handler?.PlatformView is not Microsoft.UI.Xaml.UIElement platformView || _grayscaleVisual is not null)
            return;

        var compositor = ElementCompositionPreview.GetElementVisual(platformView).Compositor;
        using var effect = new SaturationEffect
        {
            Saturation = 0,
            Source = new CompositionEffectSourceParameter("Backdrop")
        };
        using var factory = compositor.CreateEffectFactory(effect);
        _backdropBrush = compositor.CreateBackdropBrush();
        _grayscaleBrush = factory.CreateBrush();
        _grayscaleBrush.SetSourceParameter("Backdrop", _backdropBrush);
        _grayscaleVisual = compositor.CreateSpriteVisual();
        _grayscaleVisual.RelativeSizeAdjustment = Vector2.One;
        _grayscaleVisual.Brush = _grayscaleBrush;
        // A composition overlay preserves hit testing of all the original controls.
        ElementCompositionPreview.SetElementChildVisual(platformView, _grayscaleVisual);
#endif
    }

    private void ClearGrayscale()
    {
#if ANDROID
        if (_grayscalePaint is null)
            return;

        if (Handler?.PlatformView is Android.Views.View platformView)
            platformView.SetLayerType(LayerType.None, null);
        _grayscalePaint.Dispose();
        _grayscalePaint = null;
        _grayscaleFilter?.Dispose();
        _grayscaleFilter = null;
#elif WINDOWS
        if (_grayscaleVisual is null)
            return;

        if (Handler?.PlatformView is Microsoft.UI.Xaml.UIElement platformView)
            ElementCompositionPreview.SetElementChildVisual(platformView, null);
        _grayscaleVisual.Dispose();
        _grayscaleVisual = null;
        _grayscaleBrush?.Dispose();
        _grayscaleBrush = null;
        _backdropBrush?.Dispose();
        _backdropBrush = null;
#endif
    }
}
