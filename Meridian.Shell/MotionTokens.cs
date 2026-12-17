using System.Numerics;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using System.Runtime.CompilerServices;
using Microsoft.UI.Input;
using Windows.UI.ViewManagement;

namespace Meridian.Shell;

/// <summary>
/// Single source of truth for Meridian's render-thread Composition motion tokens.
/// </summary>
internal static class MotionTokens
{
    internal static TimeSpan Extended(double milliseconds) => TimeSpan.FromMilliseconds(milliseconds + 300);

    public static readonly TimeSpan Fast = Extended(120);
    public static readonly TimeSpan Normal = Extended(200);
    public static readonly TimeSpan Slow = Extended(320);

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

    private sealed class ButtonFeedbackState
    {
        public uint? Pointer;
        public long PressedAt;
        public long ReleasedAt;
        public int Pulses;
        public bool Hovered;
    }

    internal const float ButtonZoomHover = 1.02f;
    internal const float ButtonZoomPress = 1.04f;

    private static readonly ConditionalWeakTable<ButtonBase, ButtonFeedbackState> FeedbackButtons = new();
    private static readonly ConditionalWeakTable<UIElement, object> FeedbackRoots = new();
    private static readonly ConditionalWeakTable<FrameworkElement, object> ChromeFeedbackSurfaces = new();
    private sealed class ZoomProbe
    {
        internal bool Hover;
        internal bool Press;
    }
    private static readonly ConditionalWeakTable<FrameworkElement, ZoomProbe> ZoomProbes = new();

    internal static void ObserveChromeZoomForTest(FrameworkElement face)
    {
        ZoomProbes.Remove(face);
        ZoomProbes.Add(face, new ZoomProbe());
    }
    internal static bool ObservedFullChromeZoomForTest(FrameworkElement face) =>
        ZoomProbes.TryGetValue(face, out var probe) && probe.Hover && probe.Press;

    internal static int ReadButtonClickPulsesForTest(ButtonBase button) =>
        FeedbackButtons.TryGetValue(button, out var state) ? state.Pulses : 0;

    private static ButtonBase? FindFeedbackButton(DependencyObject? source)
    {
        for (var node = source; node is not null; node = VisualTreeHelper.GetParent(node))
            if (node is ButtonBase button) return button;
        return null;
    }

    private static bool IsPrimaryButtonPress(PointerRoutedEventArgs args, ButtonBase button)
    {
        var point = args.GetCurrentPoint(button);
        return button.IsEnabled && (point.Properties.PointerUpdateKind == PointerUpdateKind.LeftButtonPressed ||
            point.Properties.IsLeftButtonPressed ||
            (args.Pointer.PointerDeviceType != PointerDeviceType.Mouse && point.IsInContact &&
             !point.Properties.IsRightButtonPressed));
    }

    internal static void AttachWindowButtonFeedback(UIElement root, LocalDataStore? store)
    {
        if (FeedbackRoots.TryGetValue(root, out _)) return;
        FeedbackRoots.Add(root, new object());
        root.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, e) =>
        {
            if (FindFeedbackButton(e.OriginalSource as DependencyObject) is { } button &&
                IsPrimaryButtonPress(e, button))
                AttachGlassButtonFeedback(button, store, e.Pointer.PointerId);
        }), true);
        // Lazily attach item-template buttons on first hover, not just first click.
        root.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler((sender, e) =>
        {
            if (e.Pointer.PointerDeviceType == PointerDeviceType.Mouse &&
                FindFeedbackButton(e.OriginalSource as DependencyObject) is { } button &&
                !FeedbackButtons.TryGetValue(button, out _))
                AttachGlassButtonFeedback(button, store, initiallyHovered: true);
        }), true);
        root.PreviewKeyDown += (_, e) =>
        {
            if ((e.Key is Windows.System.VirtualKey.Space or Windows.System.VirtualKey.Enter) &&
                FindFeedbackButton(e.OriginalSource as DependencyObject) is { } button)
                AttachGlassButtonFeedback(button, store);
        };
    }

    public static void AttachGlassButtonFeedback(ButtonBase button, LocalDataStore? store = null, uint? initialPointer = null, bool initiallyHovered = false)
    {
        if (FeedbackButtons.TryGetValue(button, out _)) return;
        var state = new ButtonFeedbackState();
        FeedbackButtons.Add(button, state);
        if (initialPointer is { } first) BeginPress(first);
        else if (initiallyHovered) SetHover(true);

        button.AddHandler(UIElement.PointerEnteredEvent, new PointerEventHandler((_, e) =>
        {
            if (e.Pointer.PointerDeviceType == PointerDeviceType.Mouse) SetHover(true);
        }), true);

        // Listen without handling input: commands, hover and focus are still
        // owned by the native control. A quick click gets a complete pulse
        // instead of canceling its press before any change is visible.
        button.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, e) =>
        {
            if (IsPrimaryButtonPress(e, button)) BeginPress(e.Pointer.PointerId);
        }), true);
        button.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler((_, e) =>
            ReleasePress(e.Pointer.PointerId)), true);
        button.PointerExited += (_, e) =>
        {
            if (e.Pointer.PointerDeviceType == PointerDeviceType.Mouse) SetHover(false);
            ReleasePress(e.Pointer.PointerId);
        };
        button.PointerCanceled += (_, e) => ReleasePress(e.Pointer.PointerId);
        button.PointerCaptureLost += (_, e) => ReleasePress(e.Pointer.PointerId);
        button.IsEnabledChanged += (_, _) => { if (!button.IsEnabled) Reset(); };
        button.Unloaded += (_, _) => Reset();

        button.Click += (_, _) =>
        {
            if (!ShouldAnimate(store) || !button.IsEnabled) return;
            var now = Environment.TickCount64;
            var wasHeld = state.Pointer.HasValue ? now - state.PressedAt >= 100 :
                state.ReleasedAt != 0 && now - state.ReleasedAt <= 120 && state.ReleasedAt - state.PressedAt >= 100;
            state.Pointer = null;
            state.ReleasedAt = 0;
            state.Pulses++;
            AnimateCenteredScale(button, state.Hovered ? ButtonZoomHover : 1, !wasHeld, store);
        };

        void BeginPress(uint pointer)
        {
            if (state.Pointer.HasValue || !button.IsEnabled || !ShouldAnimate(store)) return;
            state.Pointer = pointer;
            state.PressedAt = Environment.TickCount64;
            state.ReleasedAt = 0;
            AnimateCenteredScale(button, ButtonZoomPress, false, store);
        }

        void ReleasePress(uint pointer)
        {
            if (state.Pointer != pointer) return;
            state.Pointer = null;
            state.ReleasedAt = Environment.TickCount64;
            AnimateCenteredScale(button, state.Hovered ? ButtonZoomHover : 1, false, store);
        }

        void SetHover(bool hovered)
        {
            if (state.Hovered == hovered) return;
            state.Hovered = hovered;
            if (!state.Pointer.HasValue && button.IsEnabled)
                AnimateCenteredScale(button, hovered ? ButtonZoomHover : 1, false, store);
        }

        void Reset()
        {
            state.Hovered = false;
            state.Pointer = null;
            state.ReleasedAt = 0;
            try
            {
                var visual = ElementCompositionPreview.GetElementVisual(button);
                visual.StopAnimation("Scale");
                visual.Scale = Vector3.One;
            }
            catch { }
        }
    }

    // Tabs and custom caption controls are not WinUI Buttons. Give their painted
    // surface the same motion without replacing the native hit targets or handlers.
    internal static void AttachChromeSurfaceFeedback(FrameworkElement surface, FrameworkElement face, LocalDataStore store)
    {
        if (ChromeFeedbackSurfaces.TryGetValue(surface, out _)) return;
        ChromeFeedbackSurfaces.Add(surface, new object());
        uint? down = null;
        long pressedAt = 0;
        bool hovered = false;
        bool OwnPointer(PointerRoutedEventArgs e) => FindFeedbackButton(e.OriginalSource as DependencyObject) is null;
        void Hover(PointerRoutedEventArgs e)
        {
            if (e.Pointer.PointerDeviceType != PointerDeviceType.Mouse) return;
            var over = OwnPointer(e);
            if (hovered == over && ShouldAnimate(store)) return;
            hovered = over;
            if (!down.HasValue) AnimateCenteredScale(face, hovered ? ButtonZoomHover : 1, false, store);
        }
        void End(bool completed)
        {
            var pulse = completed && down.HasValue && Environment.TickCount64 - pressedAt < 100;
            down = null;
            AnimateCenteredScale(face, hovered ? ButtonZoomHover : 1, pulse, store);
        }
        surface.AddHandler(UIElement.PointerEnteredEvent, new PointerEventHandler((_, e) => Hover(e)), true);
        surface.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler((_, e) => Hover(e)), true);
        surface.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, e) =>
        {
            var point = e.GetCurrentPoint(surface);
            var primary = point.Properties.PointerUpdateKind == PointerUpdateKind.LeftButtonPressed ||
                (e.Pointer.PointerDeviceType != PointerDeviceType.Mouse && point.IsInContact &&
                 !point.Properties.IsRightButtonPressed);
            if (down.HasValue || !primary || !OwnPointer(e) || !ShouldAnimate(store)) return;
            down = e.Pointer.PointerId;
            pressedAt = Environment.TickCount64;
            AnimateCenteredScale(face, ButtonZoomPress, false, store);
        }), true);
        surface.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler((_, e) =>
        {
            if (down == e.Pointer.PointerId) End(OwnPointer(e));
        }), true);
        surface.AddHandler(UIElement.PointerExitedEvent, new PointerEventHandler((_, e) =>
        {
            if (e.Pointer.PointerDeviceType == PointerDeviceType.Mouse) hovered = false;
            End(false);
        }), true);
        surface.PointerCanceled += (_, e) => { if (down == e.Pointer.PointerId) End(false); };
        surface.PointerCaptureLost += (_, e) => { if (down == e.Pointer.PointerId) End(false); };
        surface.Unloaded += (_, _) =>
        {
            down = null;
            hovered = false;
            try
            {
                var visual = ElementCompositionPreview.GetElementVisual(face);
                visual.StopAnimation("Scale");
                visual.Scale = Vector3.One;
            }
            catch { }
        };
    }

    private static void AnimateCenteredScale(
        FrameworkElement element, float targetScale, bool clickPulse, LocalDataStore? store)
    {
        try
        {
            var visual = ElementCompositionPreview.GetElementVisual(element);
            if (!ShouldAnimate(store))
            {
                visual.StopAnimation("Scale");
                visual.Scale = Vector3.One;
                return;
            }

            visual.CenterPoint = new Vector3((float)element.ActualWidth / 2, (float)element.ActualHeight / 2, 0);
            var comp = visual.Compositor;
            var animation = comp.CreateVector3KeyFrameAnimation();
            animation.InsertExpressionKeyFrame(0, "this.StartingValue");
            var end = new Vector3(targetScale, targetScale, 1);
            // Reach the small zoom promptly, then ease back. Keep the added transition
            // time on a full click; hover and press should feel immediate.
            animation.Duration = clickPulse ? Extended(100) : TimeSpan.FromMilliseconds(135);
            if (clickPulse)
                animation.InsertKeyFrame(.20f, new Vector3(ButtonZoomPress, ButtonZoomPress, 1), ChromeEase(comp));
            animation.InsertKeyFrame(1, end, ChromeEase(comp));
            animation.StopBehavior = AnimationStopBehavior.SetToFinalValue;
            visual.StartAnimation("Scale", animation);
            if (ZoomProbes.TryGetValue(element, out var probe))
            {
                if (targetScale == ButtonZoomHover && !clickPulse) probe.Hover = true;
                if (targetScale == ButtonZoomPress || clickPulse) probe.Press = true;
            }
        }
        catch { /* Composition feedback is optional; leave the native control usable. */ }
    }

    internal static void RevealChromeOpacity(UIElement target, float start, TimeSpan duration, bool exit = false)
    {
        try
        {
            var visual = ElementCompositionPreview.GetElementVisual(target);
            var comp = visual.Compositor;
            var animation = comp.CreateScalarKeyFrameAnimation();
            animation.Duration = duration;
            animation.StopBehavior = AnimationStopBehavior.SetToInitialValue;
            if (exit) animation.InsertExpressionKeyFrame(0, "this.StartingValue");
            else animation.InsertKeyFrame(0, start);
            animation.InsertKeyFrame(1, exit ? 0 : 1, exit ? ChromeExitEase(comp) : ChromeEase(comp));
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
