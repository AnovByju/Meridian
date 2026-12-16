using Microsoft.Graphics.Canvas.Effects;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml.Media;
using Windows.UI.ViewManagement;

namespace Meridian.Shell;

public sealed class PopupGaussianBrush : XamlCompositionBrushBase
{
    internal const float Radius = 24f;
    private CompositionBackdropBrush? _source;

    internal bool IsGaussianActive => CompositionBrush is CompositionEffectBrush;

    protected override void OnConnected()
    {
        if (CompositionBrush is not null) return;
        try
        {
            if (new AccessibilitySettings().HighContrast || !new UISettings().AdvancedEffectsEnabled) return;
            var compositor = CompositionTarget.GetCompositorForCurrentThread();
            if (compositor is null) return;
            var gaussian = new GaussianBlurEffect
            {
                BlurAmount = Radius,
                BorderMode = EffectBorderMode.Hard,
                Source = new CompositionEffectSourceParameter("backdrop")
            };
            // Limit bright-page bleed so foreground commands stay readable.
            // The system compositor samples the backdrop without exposing any pixels to Meridian.
            var tint = new ArithmeticCompositeEffect
            {
                Source1 = gaussian,
                Source1Amount = .23f,
                Source2Amount = .77f,
                Source2 = new ColorSourceEffect { Color = FallbackColor },
                MultiplyAmount = 0
            };
            using var factory = compositor.CreateEffectFactory(tint);
            var brush = factory.CreateBrush();
            try
            {
                _source = compositor.CreateBackdropBrush();
                brush.SetSourceParameter("backdrop", _source);
                CompositionBrush = brush;
            }
            catch { brush.Dispose(); throw; }
        }
        catch (Exception ex)
        {
            _source?.Dispose();
            _source = null;
            Diagnostics.Log("INFO", $"Popup blur unavailable; using solid material ({ex.GetType().Name}).");
        }
    }

    protected override void OnDisconnected()
    {
        var brush = CompositionBrush;
        CompositionBrush = null;
        brush?.Dispose();
        _source?.Dispose();
        _source = null;
    }
}
