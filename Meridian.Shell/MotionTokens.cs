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

    public static void AttachGlassButtonFeedback(ButtonBase button, LocalDataStore? store = null)
    {
        const float hoveredScale = 1.012f;
        const float pressedScale = 0.975f;
        var hovered = false;
        uint? pressedPointer = null;

        button.PointerEntered += (_, e) =>
        {
            if (e.Pointer.PointerDeviceType == PointerDeviceType.Touch) return;
            hovered = true;
            if (pressedPointer is null && button.IsEnabled)
                AnimateCenteredScale(button, hoveredScale, Fast, store);
        };
        button.PointerExited += (_, _) =>
        {
            hovered = false;
            if (pressedPointer is null)
                AnimateCenteredScale(button, 1, Fast, store);
        };
        // ButtonBase handles these routed events; observe them without changing capture or clicks.
        button.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, e) =>
        {
            if (!button.IsEnabled || pressedPointer is not null ||
                !e.GetCurrentPoint(button).Properties.IsLeftButtonPressed) return;
            pressedPointer = e.Pointer.PointerId;
            AnimateCenteredScale(button, pressedScale, TimeSpan.FromMilliseconds(85), store);
        }), true);
        button.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler((_, e) =>
        {
            if (pressedPointer != e.Pointer.PointerId) return;
            pressedPointer = null;
            AnimateCenteredScale(button, hovered ? hoveredScale : 1, Normal, store, settle: true);
        }), true);
        button.PointerCanceled += (_, e) => ResetPress(e);
        button.PointerCaptureLost += (_, e) => ResetPress(e);
        button.IsEnabledChanged += (_, _) =>
        {
            if (button.IsEnabled) return;
            hovered = false;
            pressedPointer = null;
            AnimateCenteredScale(button, 1, TimeSpan.Zero, store);
        };

        void ResetPress(PointerRoutedEventArgs e)
        {
            if (pressedPointer != e.Pointer.PointerId) return;
            pressedPointer = null;
            AnimateCenteredScale(button, hovered ? hoveredScale : 1, Fast, store);
        }
    }

    private static void AnimateCenteredScale(
        FrameworkElement element, float target, TimeSpan duration, LocalDataStore? store, bool settle = false)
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
            var ease = comp.CreateCubicBezierEasingFunction(new Vector2(0.22f, 1), new Vector2(0.36f, 1));
            if (settle)
                animation.InsertKeyFrame(0.68f, new Vector3(target + 0.007f, target + 0.007f, 1), ease);
            animation.InsertKeyFrame(1, new Vector3(target, target, 1), ease);
            animation.Duration = duration;
            visual.StartAnimation("Scale", animation);
        }
        catch { /* Composition feedback is optional; leave the native control usable. */ }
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
