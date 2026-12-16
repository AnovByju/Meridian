using System.Numerics;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Input;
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

    private static readonly Lazy<UISettings> MotionSettings = new(() => new UISettings());
    private static readonly Lazy<AccessibilitySettings> Accessibility = new(() => new AccessibilitySettings());

    public static bool ShouldAnimate(LocalDataStore? store = null)
    {
        var mode = store?.GetSetting("animations_mode", "system") ?? "system";
        if (string.Equals(mode, "off", StringComparison.OrdinalIgnoreCase)) return false;

        // Windows accessibility is authoritative, even when in-app motion is enabled.
        try { return MotionSettings.Value.AnimationsEnabled && !Accessibility.Value.HighContrast; }
        catch { return false; }
    }

    internal static CompositionEasingFunction ChromeEase(Compositor compositor) =>
        compositor.CreateCubicBezierEasingFunction(new Vector2(0.18f, 0.73f), new Vector2(0.31f, 1));

    internal static CompositionEasingFunction ChromeExitEase(Compositor compositor) =>
        compositor.CreateCubicBezierEasingFunction(new Vector2(.42f, 0), new Vector2(.82f, .34f));

    public static void AttachGlassButtonFeedback(ButtonBase button, LocalDataStore? store = null)
    {
        const float pressedScale = 0.981f;
        var pressTime = TimeSpan.FromMilliseconds(66);
        var releaseTime = TimeSpan.FromMilliseconds(101);
        uint? pressedPointer = null;

        // Keep the existing native hover, focus, and pressed states. A tiny
        // compression belongs only to a real press, never to pointer proximity.
        button.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, e) =>
        {
            if (!button.IsEnabled || pressedPointer is not null ||
                !e.GetCurrentPoint(button).Properties.IsLeftButtonPressed) return;
            pressedPointer = e.Pointer.PointerId;
            AnimateCenteredScale(button, pressedScale, pressTime, store);
        }), true);
        button.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler((_, e) =>
            ResetPress(e.Pointer.PointerId)), true);
        button.PointerExited += (_, e) => ResetPress(e.Pointer.PointerId);
        button.PointerCanceled += (_, e) => ResetPress(e.Pointer.PointerId);
        button.PointerCaptureLost += (_, e) => ResetPress(e.Pointer.PointerId);
        button.IsEnabledChanged += (_, _) =>
        {
            if (button.IsEnabled) return;
            pressedPointer = null;
            AnimateCenteredScale(button, 1, TimeSpan.Zero, store);
        };

        void ResetPress(uint pointer)
        {
            if (pressedPointer != pointer) return;
            pressedPointer = null;
            AnimateCenteredScale(button, 1, releaseTime, store);
        }
    }

    private static void AnimateCenteredScale(
        FrameworkElement element, float target, TimeSpan duration, LocalDataStore? store)
    {
        try
        {
            var visual = ElementCompositionPreview.GetElementVisual(element);
            if (duration == TimeSpan.Zero || !ShouldAnimate(store))
            {
                visual.StopAnimation("Scale");
                visual.Scale = Vector3.One;
                return;
            }

            visual.CenterPoint = new Vector3((float)element.ActualWidth / 2, (float)element.ActualHeight / 2, 0);
            var comp = visual.Compositor;
            var animation = comp.CreateVector3KeyFrameAnimation();
            animation.InsertExpressionKeyFrame(0, "this.StartingValue");
            animation.InsertKeyFrame(1, new Vector3(target, target, 1), ChromeEase(comp));
            animation.Duration = duration;
            visual.StartAnimation("Scale", animation);
        }
        catch { /* Composition feedback is optional; leave the native control usable. */ }
    }

    internal static void RevealChromeOpacity(UIElement target, float start, TimeSpan duration)
    {
        try
        {
            var visual = ElementCompositionPreview.GetElementVisual(target);
            var comp = visual.Compositor;
            var animation = comp.CreateScalarKeyFrameAnimation();
            animation.Duration = duration;
            animation.StopBehavior = AnimationStopBehavior.SetToInitialValue;
            animation.InsertKeyFrame(0, start);
            animation.InsertKeyFrame(1, 1, ChromeEase(comp));
            visual.StartAnimation("Opacity", animation);
        }
        catch { }
    }

    internal static void StopChromeOpacity(UIElement target)
    {
        try { ElementCompositionPreview.GetElementVisual(target).StopAnimation("Opacity"); }
        catch { }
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
