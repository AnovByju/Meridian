using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Effects;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml.Media;
using Windows.UI.ViewManagement;

namespace Meridian.Shell;

public sealed class PopupGaussianBrush : XamlCompositionBrushBase
{
    internal const float Radius = 24f;
    private CompositionBackdropBrush? _source;
    internal bool UseStrongerBackdrop { get; init; }
    internal bool UseAddressTint { get; init; }
    internal int TintStrength { get; init; } = 50;

    // Keep both ends of the possible backdrop readable, even over a solid
    // white or black page. The normal Address/Context recipe stays unchanged.
    internal float BackdropContribution => BackdropAmount(TintStrength, FallbackColor.R < 128, UseStrongerBackdrop);
    internal static float BackdropAmount(int tint, bool dark, bool stronger)
    {
        var middle = stronger ? (dark ? .32f : .26f) : .23f;
        var clearer = dark ? .42f : .38f;
        var value = Math.Clamp(tint, 0, 100) / 100f;
        return value <= .5f ? clearer + (middle - clearer) * (2 * value) : middle + (.10f - middle) * (2 * value - 1);
    }

    internal Windows.UI.Color OpticalTint
    {
        get
        {
            if (FallbackColor.R >= 128)
                return UseStrongerBackdrop ? Windows.UI.Color.FromArgb(255, 255, 255, 255) : FallbackColor;
            if (UseAddressTint) return Windows.UI.Color.FromArgb(255, 10, 18, 32);
            if (UseStrongerBackdrop) return Windows.UI.Color.FromArgb(255, 11, 12, 14);

            // A clearer dark menu can sit over a white page. Darken only the
            // tint used at the clear end so light text still has contrast.
            var level = Math.Clamp(TintStrength, 0, 50) / 50d;
            byte Channel(byte neutral) => (byte)Math.Round(15 + (neutral - 15) * level);
            return Windows.UI.Color.FromArgb(255, Channel(FallbackColor.R), Channel(FallbackColor.G), Channel(FallbackColor.B));
        }
    }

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
            // WebView2 and the window backdrop are external content: their pixels
            // are transparent black to an in-app composition brush. Backfill only
            // that missing alpha with a neutral color, leaving real XAML colors alone.
            var coveredBackdrop = new CompositeEffect { Mode = CanvasComposite.SourceOver };
            coveredBackdrop.Sources.Add(new ColorSourceEffect { Color = FallbackColor });
            coveredBackdrop.Sources.Add(gaussian);
            // Limit bright-page bleed so foreground commands stay readable.
            // The system compositor samples the backdrop without exposing any pixels to Meridian.
            var tint = new ArithmeticCompositeEffect
            {
                Source1 = coveredBackdrop,
                Source1Amount = BackdropContribution,
                Source2Amount = 1 - BackdropContribution,
                Source2 = new ColorSourceEffect { Color = OpticalTint },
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
