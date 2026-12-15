using System.Numerics;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Windows.UI.ViewManagement;

namespace Meridian.Shell;

public sealed partial class MainWindow
{
    private static readonly TimeSpan ChromePress = TimeSpan.FromMilliseconds(72);
    private static readonly TimeSpan ChromeRelease = TimeSpan.FromMilliseconds(108);
    private static readonly TimeSpan SidebarReveal = TimeSpan.FromMilliseconds(164);
    private static readonly TimeSpan SidebarDismiss = TimeSpan.FromMilliseconds(124);

    private readonly UISettings _chromeMotionSystem = new();
    private readonly AccessibilitySettings _chromeMotionAccessibility = new();
    private bool? _sidebarMotionEnabled;
    private bool _observingChromeMotion;

    private void InitializeChromeMotion()
    {
        RootGrid.Loaded += (_, _) =>
        {
            if (!_observingChromeMotion)
            {
                _observingChromeMotion = true;
                try { _chromeMotionSystem.AnimationsEnabledChanged += OnSystemMotionChanged; } catch { }
                try { _chromeMotionAccessibility.HighContrastChanged += OnChromeContrastChanged; } catch { }
            }
            RefreshChromeMotionSettings();
        };
        RootGrid.Unloaded += (_, _) =>
        {
            if (!_observingChromeMotion) return;
            _observingChromeMotion = false;
            try { _chromeMotionSystem.AnimationsEnabledChanged -= OnSystemMotionChanged; } catch { }
            try { _chromeMotionAccessibility.HighContrastChanged -= OnChromeContrastChanged; } catch { }
        };

        // Returning from Settings picks up the profile's motion preference immediately.
        Activated += (_, e) =>
        {
            if (e.WindowActivationState != WindowActivationState.Deactivated)
                RefreshChromeMotionSettings();
        };
        SidebarButton.AddHandler(UIElement.PointerPressedEvent,
            new PointerEventHandler((_, _) => RefreshChromeMotionSettings()), true);
        SidebarButton.PreviewKeyDown += (_, _) => RefreshChromeMotionSettings();
        SidebarPanel.SizeChanged += (_, e) =>
        {
            if (_sidebarMotionEnabled == true)
                SetSidebarMotionAnchor((float)e.NewSize.Height);
        };

        // Keep the WinUI anchor, focus restoration and light dismissal for native menus.
        foreach (var flyout in new FlyoutBase[] { DownloadsFlyout, HistoryFlyout, ShareFlyout, ExtensionsFlyout })
        {
            flyout.AreOpenCloseAnimationsEnabled = AllowsChromeMotion();
            flyout.Opening += (_, _) => flyout.AreOpenCloseAnimationsEnabled = AllowsChromeMotion();
        }
    }

    private bool AllowsChromeMotion() => !_isSelfTest && MotionTokens.ShouldAnimate(Store);

    private void OnSystemMotionChanged(UISettings _, UISettingsAnimationsEnabledChangedEventArgs args) =>
        RootGrid.DispatcherQueue.TryEnqueue(RefreshChromeMotionSettings);

    private void OnChromeContrastChanged(AccessibilitySettings _, object args) =>
        RootGrid.DispatcherQueue.TryEnqueue(RefreshChromeMotionSettings);

    private void RefreshChromeMotionSettings()
    {
        var enabled = AllowsChromeMotion();
        if (_sidebarMotionEnabled == enabled) return;
        _sidebarMotionEnabled = enabled;
        try
        {
            if (!enabled)
            {
                ElementCompositionPreview.SetImplicitShowAnimation(SidebarPanel, null);
                ElementCompositionPreview.SetImplicitHideAnimation(SidebarPanel, null);
                ResetMotionVisual(ElementCompositionPreview.GetElementVisual(SidebarPanel));
                return;
            }

            SetSidebarMotionAnchor((float)SidebarPanel.ActualHeight);
            var compositor = ElementCompositionPreview.GetElementVisual(SidebarPanel).Compositor;
            ElementCompositionPreview.SetImplicitShowAnimation(SidebarPanel,
                CreateSidebarTransition(compositor, reveal: true));
            ElementCompositionPreview.SetImplicitHideAnimation(SidebarPanel,
                CreateSidebarTransition(compositor, reveal: false));
        }
        catch { /* Motion must never determine whether the sidebar can open. */ }
    }

    private void SetSidebarMotionAnchor(float height)
    {
        var visual = ElementCompositionPreview.GetElementVisual(SidebarPanel);
        visual.CenterPoint = new Vector3(0, height / 2, 0);
    }

    private static CompositionAnimationGroup CreateSidebarTransition(Compositor comp, bool reveal)
    {
        var time = reveal ? SidebarReveal : SidebarDismiss;
        var ease = reveal ? SettleEase(comp) :
            comp.CreateCubicBezierEasingFunction(new Vector2(0.42f, 0), new Vector2(0.82f, 0.56f));
        var folded = new Vector3(0.955f, 0.992f, 1);
        var opacity = comp.CreateScalarKeyFrameAnimation();
        opacity.Target = "Opacity";
        opacity.Duration = time;
        opacity.StopBehavior = AnimationStopBehavior.SetToInitialValue;
        var scale = comp.CreateVector3KeyFrameAnimation();
        scale.Target = "Scale";
        scale.Duration = time;
        scale.StopBehavior = AnimationStopBehavior.SetToInitialValue;
        if (reveal)
        {
            opacity.InsertKeyFrame(0, 0.78f);
            scale.InsertKeyFrame(0, folded);
        }
        // No hard-coded start on dismissal: the compositor can reverse from the
        // frame already being rendered if the sidebar was just opened.
        opacity.InsertKeyFrame(1, reveal ? 1 : 0, ease);
        scale.InsertKeyFrame(1, reveal ? Vector3.One : folded, ease);
        var group = comp.CreateAnimationGroup();
        group.Add(opacity);
        group.Add(scale);
        return group;
    }

    private void AttachImmediateChromeButtonFeedback(Button button)
    {
        uint? pressed = null;
        button.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, e) =>
        {
            if (pressed is not null || !button.IsEnabled ||
                !e.GetCurrentPoint(button).Properties.IsLeftButtonPressed) return;
            pressed = e.Pointer.PointerId;
            AnimateButton(0.977f, ChromePress);
        }), true);
        button.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler((_, e) => Release(e.Pointer.PointerId)), true);
        button.PointerCaptureLost += (_, e) => Release(e.Pointer.PointerId);
        button.PointerCanceled += (_, e) => Release(e.Pointer.PointerId);
        button.IsEnabledChanged += (_, _) =>
        {
            if (button.IsEnabled) return;
            pressed = null;
            AnimateButton(1, TimeSpan.Zero);
        };

        void Release(uint pointer)
        {
            if (pressed != pointer) return;
            pressed = null;
            AnimateButton(1, ChromeRelease);
        }

        void AnimateButton(float amount, TimeSpan time)
        {
            try
            {
                var visual = ElementCompositionPreview.GetElementVisual(button);
                if (time == TimeSpan.Zero || !AllowsChromeMotion())
                {
                    visual.StopAnimation("Scale");
                    visual.Scale = Vector3.One;
                    return;
                }
                visual.CenterPoint = new Vector3((float)button.ActualWidth / 2, (float)button.ActualHeight / 2, 0);
                var comp = visual.Compositor;
                var scale = comp.CreateVector3KeyFrameAnimation();
                scale.Duration = time;
                scale.InsertKeyFrame(1, new Vector3(amount, amount, 1), SettleEase(comp));
                visual.StartAnimation("Scale", scale);
            }
            catch { /* Native pointer/click handling remains in control. */ }
        }
    }

    private static CompositionEasingFunction SettleEase(Compositor comp) =>
        comp.CreateCubicBezierEasingFunction(new Vector2(0.20f, 0.78f), new Vector2(0.34f, 1));

    private static void ResetMotionVisual(Visual visual)
    {
        visual.StopAnimation("Opacity");
        visual.StopAnimation("Scale");
        visual.Opacity = 1;
        visual.Scale = Vector3.One;
    }
}
