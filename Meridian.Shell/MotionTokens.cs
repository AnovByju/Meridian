using System.Numerics;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Hosting;
using Windows.UI.ViewManagement;

namespace Meridian.Shell;

/// <summary>
/// Single source of truth for Meridian's render-thread Composition motion tokens.
/// </summary>
internal static class MotionTokens
{
    public static readonly TimeSpan Fast = TimeSpan.FromMilliseconds(120);
    public static readonly TimeSpan Normal = TimeSpan.FromMilliseconds(200);
    public static readonly TimeSpan Slow = TimeSpan.FromMilliseconds(320);

    public static bool ShouldAnimate(LocalDataStore? store = null)
    {
        var mode = store?.GetSetting("animations_mode", "system") ?? "system";
        if (string.Equals(mode, "off", StringComparison.OrdinalIgnoreCase)) return false;
        if (string.Equals(mode, "on", StringComparison.OrdinalIgnoreCase)) return true;
        try { return new UISettings().AnimationsEnabled; }
        catch { return true; }
    }

    public static void EnableImplicitOffsetAndScale(UIElement element, LocalDataStore? store = null)
    {
        if (!ShouldAnimate(store)) return;
        try
        {
            var visual = ElementCompositionPreview.GetElementVisual(element);
            var comp = visual.Compositor;
            var ease = comp.CreateCubicBezierEasingFunction(new Vector2(0.22f, 1.0f), new Vector2(0.36f, 1.0f));

            var offsetAnim = comp.CreateVector3KeyFrameAnimation();
            offsetAnim.Target = "Offset";
            offsetAnim.InsertExpressionKeyFrame(1.0f, "this.FinalValue", ease);
            offsetAnim.Duration = Normal;

            var scaleAnim = comp.CreateVector3KeyFrameAnimation();
            scaleAnim.Target = "Scale";
            scaleAnim.InsertExpressionKeyFrame(1.0f, "this.FinalValue", ease);
            scaleAnim.Duration = Fast;

            var implicitAnims = comp.CreateImplicitAnimationCollection();
            implicitAnims["Offset"] = offsetAnim;
            implicitAnims["Scale"] = scaleAnim;
            visual.ImplicitAnimations = implicitAnims;
        }
        catch { }
    }

    public static void AnimateFadeIn(UIElement element, TimeSpan? duration = null, LocalDataStore? store = null)
    {
        if (!ShouldAnimate(store)) return;
        try
        {
            var visual = ElementCompositionPreview.GetElementVisual(element);
            var comp = visual.Compositor;
            var anim = comp.CreateScalarKeyFrameAnimation();
            anim.InsertKeyFrame(0.0f, 0.0f);
            anim.InsertKeyFrame(1.0f, 1.0f, comp.CreateCubicBezierEasingFunction(new Vector2(0.22f, 1.0f), new Vector2(0.36f, 1.0f)));
            anim.Duration = duration ?? Normal;
            visual.StartAnimation("Opacity", anim);
        }
        catch { }
    }

    public static void AnimateHoverLift(UIElement element, bool lifted, LocalDataStore? store = null)
    {
        try
        {
            var visual = ElementCompositionPreview.GetElementVisual(element);
            var targetScale = lifted ? new Vector3(1.025f, 1.025f, 1.0f) : Vector3.One;
            if (!ShouldAnimate(store))
            {
                visual.Scale = Vector3.One;
                return;
            }
            var comp = visual.Compositor;
            var anim = comp.CreateVector3KeyFrameAnimation();
            anim.InsertKeyFrame(1.0f, targetScale, comp.CreateCubicBezierEasingFunction(new Vector2(0.22f, 1.0f), new Vector2(0.36f, 1.0f)));
            anim.Duration = Normal;
            visual.StartAnimation("Scale", anim);
        }
        catch { }
    }
}
