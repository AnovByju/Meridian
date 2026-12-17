using System.Numerics;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.UI.ViewManagement;

namespace Meridian.Shell;

public sealed partial class MainWindow
{
    private static readonly TimeSpan SidebarOpenMotion = MotionTokens.Extended(168);
    // Closing is intentionally snappy; leave the extended timing on opening.
    private static readonly TimeSpan SidebarCloseMotion = TimeSpan.FromMilliseconds(145);
    private static readonly TimeSpan AddressRevealMotion = MotionTokens.Extended(96);

    private static readonly TimeSpan ToolbarHistoryMotion = MotionTokens.Extended(105);

    private readonly UISettings _browserMotionSystem = new();
    private readonly AccessibilitySettings _browserMotionAccessibility = new();
    private bool _browserMotionObserved;
    private bool _sidebarTargetOpen;
    private bool _sidebarExitKeepsLayout;
    private long _sidebarMotionRevision;
    private Storyboard? _sidebarFade;
    private Visual? _sidebarSqueezeVisual;
    private CompositionClip? _sidebarOriginalClip;
    private float _sidebarExitTravel;
    private DispatcherTimer? _sidebarSettleTimer;
    private long _sidebarSettleDeadline;
    private FrameworkElement? _addressRevealTarget;
    private Visual? _addressRevealVisual;
    private bool _addressRevealStarted;
    private CompositionClip? _addressRevealRestClip;
    private float _addressRevealRestOpacity;


    private bool SidebarExitIsAnimating => !_sidebarTargetOpen && _sidebarFade is not null;
    private bool SidebarLayoutOpen => _sidebarTargetOpen || _sidebarExitKeepsLayout;
    private bool AllowsBrowserMotion() => !_isSelfTest && MotionTokens.ShouldAnimate(Store);

    private void InitializeBrowserMotion()
    {
        InitializeUtilityPopupMotion();
        RootGrid.Loaded += (_, _) =>
        {
            if (!_browserMotionObserved)
            {
                _browserMotionObserved = true;
                try { _browserMotionSystem.AnimationsEnabledChanged += OnBrowserMotionSettingChanged; } catch { }
                try { _browserMotionAccessibility.HighContrastChanged += OnBrowserMotionContrastChanged; } catch { }
            }
            RefreshBrowserMotion();
        };
        RootGrid.Unloaded += (_, _) => StopBrowserMotionObservation();
        Closed += (_, _) => StopBrowserMotionObservation();
        Activated += (_, e) =>
        {
            if (e.WindowActivationState != WindowActivationState.Deactivated) RefreshBrowserMotion();
        };

        MotionTokens.AttachWindowButtonFeedback(RootGrid, Store);
        RootGrid.PreviewKeyDown += (_, _) => ClearTabHandoffPointers();
    }

    private void StopBrowserMotionObservation()
    {
        if (_browserMotionObserved)
        {
            _browserMotionObserved = false;
            try { _browserMotionSystem.AnimationsEnabledChanged -= OnBrowserMotionSettingChanged; } catch { }
            try { _browserMotionAccessibility.HighContrastChanged -= OnBrowserMotionContrastChanged; } catch { }
        }
        StopUtilityPopupMotion();
        SettleSidebarPresentation();
        if (_addressRevealTarget is { } panel) ResetAddressResultsMotion(panel);
        StopTabHandoff();
        StopTabPageSwipe();
    }

    private void OnBrowserMotionSettingChanged(UISettings _, UISettingsAnimationsEnabledChangedEventArgs args) =>
        RootGrid.DispatcherQueue.TryEnqueue(RefreshBrowserMotion);

    private void OnBrowserMotionContrastChanged(AccessibilitySettings _, object args) =>
        RootGrid.DispatcherQueue.TryEnqueue(RefreshBrowserMotion);

    private void RefreshBrowserMotion()
    {
        var animate = AllowsBrowserMotion();
        RefreshUtilityPopupMotion(animate);
        if (animate) return;
        if (_tabHoverCard is not null) StopUtilitySqueeze(_tabHoverCard);
        SettleSidebarPresentation();
        StopAddressRevealPresentation();
        StopTabHandoff();
        StopTabPageSwipe();
    }

    private void SetSidebarOpenWithMotion(bool open, bool animate = true, bool verifyAnimatedPath = false)
    {
        if (_sidebarTargetOpen == open)
        {
            if (!animate) SettleSidebarPresentation();
            return;
        }

        // Keep near-term interactions tied to intent, not to the last rendered frame.
        // In particular, closing releases the webpage's input before anything fades.
        var physicallyVisible = SidebarPanel.Visibility == Visibility.Visible;
        var useMotion = animate && SidebarPanel.XamlRoot is not null && (AllowsBrowserMotion() || (_isSelfTest && verifyAnimatedPath)) &&
            (open || physicallyVisible);
        if (open)
        {
            CloseAddressSuggestionsForSidebar();
            SidebarGlass.Refresh(SidebarPanel);
        }
        _sidebarTargetOpen = open;
        if (open || !useMotion) UpdateToolbarCustomizationVisibility();
        _sidebarExitKeepsLayout = useMotion && !open && (_appliedVerticalTabs || _sidebarDocked);
        SidebarPanel.IsHitTestVisible = open;
        if (!open) ReturnSidebarFocus();
        UpdateDockHeaderInteractivity();
        ++_sidebarMotionRevision;
        _sidebarSettleTimer?.Stop();

        if (!useMotion)
        {
            SettleSidebarPresentation();
            RefreshOpticalSidebar();
            return;
        }

        try
        {
            // Reuse the running clip when direction changes, so its first frame
            // begins at the compositor's current edge instead of jumping.
            var from = open ? 1 : SidebarPanel.Opacity;
            if (open)
                MotionTokens.RevealChromeOpacity(SidebarSurfaceRoot, .94f, SidebarOpenMotion);
            else
                MotionTokens.StopChromeOpacity(SidebarSurfaceRoot);
            _sidebarFade?.Stop();
            SidebarPanel.Opacity = from;
            SidebarPanel.Visibility = Visibility.Visible;
            if (open)
            {
                ApplyTabOrganization();
                StartSidebarSqueeze(open: true);
            }
            else StartSidebarSqueeze(open: false);
            var duration = open ? SidebarOpenMotion : SidebarCloseMotion;
            var revision = _sidebarMotionRevision;
            var storyboard = new Storyboard();
            Timeline fade;
            if (open)
            {
                fade = new DoubleAnimation
                {
                    From = from, To = 1, Duration = new Duration(duration),
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                    EnableDependentAnimation = true
                };
            }
            else
            {
                // Hold the frosted surface as its edge retracts; soften only the
                // last few pixels instead of fading out the whole open sidebar.
                var tail = new DoubleAnimationUsingKeyFrames { EnableDependentAnimation = true };
                tail.KeyFrames.Add(new DiscreteDoubleKeyFrame { KeyTime = KeyTime.FromTimeSpan(TimeSpan.Zero), Value = from });
                tail.KeyFrames.Add(new DiscreteDoubleKeyFrame
                {
                    KeyTime = KeyTime.FromTimeSpan(SidebarCloseMotion * (_sidebarExitTravel > 0 ? .74 : .25)),
                    Value = from
                });
                tail.KeyFrames.Add(new EasingDoubleKeyFrame
                {
                    KeyTime = KeyTime.FromTimeSpan(duration), Value = 0,
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn }
                });
                fade = tail;
            }
            Storyboard.SetTarget(fade, SidebarPanel);
            Storyboard.SetTargetProperty(fade, "Opacity");
            storyboard.Children.Add(fade);
            if (!open && _sidebarDocked)
            {
                var headerFade = new DoubleAnimation
                {
                    From = 1, To = 0, Duration = new Duration(duration * .56),
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn },
                    EnableDependentAnimation = true
                };
                Storyboard.SetTarget(headerFade, SidebarDockHeader);
                Storyboard.SetTargetProperty(headerFade, "Opacity");
                storyboard.Children.Add(headerFade);
            }
            storyboard.Completed += (_, _) =>
            {
                if (_sidebarMotionRevision == revision) SettleSidebarPresentation();
            };
            _sidebarFade = storyboard;
            storyboard.Begin();
            if (open) RefreshOpticalSidebar();

            // Minimized/occluded compositor targets may not report completion
            // promptly. A guarded UI timer only settles final visibility; it
            // never drives frames or delays logical visibility or hit testing.
            if (_sidebarSettleTimer is null)
            {
                _sidebarSettleTimer = new DispatcherTimer();
                _sidebarSettleTimer.Tick += (_, _) =>
                {
                    if (Environment.TickCount64 >= _sidebarSettleDeadline)
                        SettleSidebarPresentation();
                };
            }
            _sidebarSettleTimer.Interval = duration + TimeSpan.FromMilliseconds(115);
            _sidebarSettleDeadline = Environment.TickCount64 + (long)_sidebarSettleTimer.Interval.TotalMilliseconds;
            _sidebarSettleTimer.Start();
        }
        catch
        {
            SettleSidebarPresentation();
            RefreshOpticalSidebar();
        }
    }

    internal async Task<(bool Pass, string Detail)> VerifySidebarMotionHitTargetsAsync()
    {
        if (IsSidebarVisible || SidebarPanel.XamlRoot is null) return (false, "sidebar already open or XAML unavailable");
        var visual = ElementCompositionPreview.GetElementVisual(SidebarPanel);

        bool HitsCloseButton(Windows.Foundation.Point point)
        {
            if (!SidebarPanel.IsHitTestVisible || SidebarPanel.Visibility != Visibility.Visible) return false;
            UIElement hitRoot = _sidebarDocked ? SidebarDockHeader : SidebarPanel;
            foreach (var hit in VisualTreeHelper.FindElementsInHostCoordinates(point, hitRoot))
                for (DependencyObject? node = hit; node is not null; node = VisualTreeHelper.GetParent(node))
                    if (ReferenceEquals(node, SidebarCloseButton)) return true;
            return false;
        }

        try
        {
            SetSidebarOpenWithMotion(true, verifyAnimatedPath: true);
            await Task.Delay(32);
            RootGrid.UpdateLayout();
            var local = new Windows.Foundation.Point(SidebarCloseButton.ActualWidth / 2,
                SidebarCloseButton.ActualHeight / 2);
            var point = SidebarCloseButton.TransformToVisual(RootGrid).TransformPoint(local);
            var initial = _sidebarSettleTimer?.IsEnabled == true && visual.Scale == Vector3.One &&
                ReferenceEquals(_sidebarSqueezeVisual, visual) && visual.Clip is InsetClip &&
                HitsCloseButton(point);
            await Task.Delay(45);
            var opening = visual.Scale == Vector3.One && HitsCloseButton(point);
            var inputOpening = SidebarPanel.IsHitTestVisible;
            SetSidebarOpenWithMotion(false, verifyAnimatedPath: true);
            var released = !SidebarPanel.IsHitTestVisible && !HitsCloseButton(point) &&
                ReferenceEquals(_sidebarSqueezeVisual, visual) && visual.Clip is InsetClip;
            var closingClip = visual.Clip;
            SetSidebarOpenWithMotion(true, verifyAnimatedPath: true);
            var reversed = SidebarPanel.IsHitTestVisible && HitsCloseButton(point) &&
                ReferenceEquals(visual.Clip, closingClip);
            await Task.Delay(SidebarOpenMotion + TimeSpan.FromMilliseconds(155));
            var final = SidebarCloseButton.TransformToVisual(RootGrid).TransformPoint(local);
            var finalHit = HitsCloseButton(final) && _sidebarSqueezeVisual is null;
            var stable = Math.Abs(final.X - point.X) < 0.5 && Math.Abs(final.Y - point.Y) < 0.5;
            var glass = SidebarPanel.Background;
            var docked = _sidebarDocked;
            SetSidebarOpenWithMotion(false, verifyAnimatedPath: true);
            await Task.Delay(85);
            var closeStable = SidebarExitIsAnimating && SidebarPanel.Visibility == Visibility.Visible &&
                !SidebarPanel.IsHitTestVisible && SidebarPill.Visibility == Visibility.Collapsed &&
                _sidebarDocked == docked && ReferenceEquals(SidebarPanel.Background, glass) &&
                _sidebarSqueezeVisual == visual && _sidebarExitTravel >= SidebarPanel.ActualWidth - 1 &&
                SidebarPanel.Opacity >= .95;
            await Task.Delay(SidebarCloseMotion + TimeSpan.FromMilliseconds(130));
            var closed = !SidebarExitIsAnimating && SidebarPanel.Visibility == Visibility.Collapsed &&
                !_sidebarDocked && _sidebarSqueezeVisual is null;
            return (initial && opening && released && reversed && finalHit && stable && closeStable && closed,
                $"open={initial && opening && inputOpening}, inputReleased={released}, reversal={reversed}, openSettled={finalHit}, stable={stable}, fullWidthTuckAndStableGlass={closeStable}, closed={closed}");
        }
        finally { SetSidebarOpenWithMotion(false, animate: false); }
    }

    private void StartSidebarSqueeze(bool open)
    {
        _sidebarExitTravel = 0;
        var visual = ElementCompositionPreview.GetElementVisual(SidebarPanel);
        var comp = visual.Compositor;
        var property = SidebarPanel.FlowDirection == FlowDirection.RightToLeft ? "LeftInset" : "RightInset";
        var existing = ReferenceEquals(_sidebarSqueezeVisual, visual) ? visual.Clip as InsetClip : null;
        if (existing is null && visual.Clip is not null) return; // Preserve the host's own clip.
        var clip = existing ?? comp.CreateInsetClip();
        var distance = (float)Math.Min(24, SidebarPanel.Width * .09);
        var inset = comp.CreateScalarKeyFrameAnimation();
        inset.Duration = open ? SidebarOpenMotion : SidebarCloseMotion;
        inset.StopBehavior = AnimationStopBehavior.SetToFinalValue;
        if (existing is not null)
            inset.InsertExpressionKeyFrame(0, "this.StartingValue");
        else
        {
            var start = open ? distance : 0;
            inset.InsertKeyFrame(0, start);
            if (property == "LeftInset") clip.LeftInset = start;
            else clip.RightInset = start;
            _sidebarOriginalClip = visual.Clip;
            _sidebarSqueezeVisual = visual;
            visual.Clip = clip;
        }

        if (open)
        {
            // Preserve the opening curve exactly unless reversing a live exit.
            if (existing is null)
            {
                inset.InsertKeyFrame(.70f, .4f, MotionTokens.ChromeEase(comp));
                inset.InsertKeyFrame(.85f, 2f, MotionTokens.ChromeExitEase(comp));
            }
            inset.InsertKeyFrame(1, 0, MotionTokens.ChromeEase(comp));
        }
        else
        {
            // Retract the whole trailing edge without scaling text, resizing the page,
            // or capturing a new backdrop while the glass is moving.
            _sidebarExitTravel = (float)(SidebarPanel.ActualWidth > 0 ? SidebarPanel.ActualWidth : SidebarPanel.Width);
            var tuck = comp.CreateCubicBezierEasingFunction(new Vector2(.32f, .06f), new Vector2(.42f, 1));
            inset.InsertKeyFrame(1, _sidebarExitTravel, tuck);
        }
        clip.StartAnimation(property, inset);
    }

    private void ResetSidebarSqueeze()
    {
        var visual = _sidebarSqueezeVisual;
        if (visual is null) return;
        _sidebarSqueezeVisual = null;
        try
        {
            if (visual.Clip is InsetClip clip)
            {
                clip.StopAnimation("RightInset");
                clip.StopAnimation("LeftInset");
            }
            visual.Clip = _sidebarOriginalClip;
        }
        catch { }
        _sidebarOriginalClip = null;
    }

    private void SettleSidebarPresentation()
    {
        ++_sidebarMotionRevision;
        _sidebarSettleTimer?.Stop();
        _sidebarExitKeepsLayout = false;
        _sidebarExitTravel = 0;
        _sidebarFade?.Stop();
        _sidebarFade = null;
        SidebarPanel.Opacity = 1;
        ResetSidebarSqueeze();
        MotionTokens.StopChromeOpacity(SidebarSurfaceRoot);
        SidebarPanel.IsHitTestVisible = _sidebarTargetOpen;
        SidebarPanel.Visibility = _sidebarTargetOpen ? Visibility.Visible : Visibility.Collapsed;
        ApplyTabOrganization();
        UpdateToolbarCustomizationVisibility();
        if (!_sidebarTargetOpen) RefreshOpticalSidebar();
    }

    private void ReturnSidebarFocus()
    {
        if (RootGrid.XamlRoot is not { } root || FocusManager.GetFocusedElement(root) is not DependencyObject focused) return;
        for (DependencyObject? parent = focused; parent is not null; parent = VisualTreeHelper.GetParent(parent))
        {
            if (!ReferenceEquals(parent, SidebarPanel) && !ReferenceEquals(parent, SidebarDockHeader)) continue;
            SidebarButton.Focus(FocusState.Programmatic);
            break;
        }
    }

    private void RevealAddressResults(UIElement panel)
    {
        if (panel is not FrameworkElement surface || ReferenceEquals(_addressRevealTarget, surface)) return;
        if (_addressRevealTarget is { } previous) ResetAddressResultsMotion(previous);
        _addressRevealTarget = surface;
        // A reused popup can arrive already measured. On its first opening
        // use the natural size notification instead of waiting or faking layout.
        surface.SizeChanged += OnAddressRevealSizeChanged;
        TryStartAddressReveal();
    }

    private void OnAddressRevealSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (!ReferenceEquals(sender, _addressRevealTarget)) return;
        if (!_addressRevealStarted)
            TryStartAddressReveal();
    }

    private void TryStartAddressReveal()
    {
        if (_addressRevealStarted || _addressRevealTarget is not { ActualWidth: > 1, ActualHeight: > 1 } surface) return;
        _addressRevealStarted = true;
        if (!AllowsBrowserMotion()) return;

        try
        {
            // Composition sits on top of the native Popup's layout and its
            // XAML alignment transform. Never change popup offsets, layout,
            // focus or hit-test state to make this entrance happen.
            var visual = ElementCompositionPreview.GetElementVisual(surface);
            _addressRevealRestOpacity = visual.Opacity;
            _addressRevealRestClip = visual.Clip;
            _addressRevealVisual = visual;
            var comp = visual.Compositor;
            var curve = MotionTokens.ChromeEase(comp);

            // Reveal just the last few pixels at the bottom. The popup and
            // every text row retain their final position and size throughout.
            var clip = comp.CreateInsetClip();
            clip.BottomInset = 3;
            visual.Clip = clip;
            var down = comp.CreateScalarKeyFrameAnimation();
            down.Duration = AddressRevealMotion;
            down.StopBehavior = AnimationStopBehavior.SetToFinalValue;
            down.InsertKeyFrame(0, 3);
            down.InsertKeyFrame(1, 0, curve);
            clip.StartAnimation("BottomInset", down);

            var fade = comp.CreateScalarKeyFrameAnimation();
            fade.Duration = AddressRevealMotion;
            fade.StopBehavior = AnimationStopBehavior.SetToFinalValue;
            fade.InsertKeyFrame(0, _addressRevealRestOpacity * .90f);
            fade.InsertKeyFrame(1, _addressRevealRestOpacity, curve);
            visual.StartAnimation("Opacity", fade);
        }
        catch { StopAddressRevealPresentation(); }
    }

    private void StopAddressRevealPresentation()
    {
        var visual = _addressRevealVisual;
        _addressRevealVisual = null;
        if (visual is null) return;
        try
        {
            visual.StopAnimation("Opacity");
            if (visual.Clip is InsetClip reveal) reveal.StopAnimation("BottomInset");
            visual.Clip = _addressRevealRestClip;
            visual.Opacity = _addressRevealRestOpacity;
        }
        catch { /* The popup may already be detached; WinUI still owns its lifecycle. */ }
    }

    private void ResetAddressResultsMotion(UIElement panel)
    {
        if (!ReferenceEquals(_addressRevealTarget, panel)) return;
        _addressRevealTarget!.SizeChanged -= OnAddressRevealSizeChanged;
        _addressRevealTarget = null;
        _addressRevealStarted = false;
        StopAddressRevealPresentation();
    }

    private async Task OpenProfileNewTabWithMotionAsync(FrameworkElement? source = null)
    {
        // Begin opening immediately; the non-interactive glass handoff does not gate the tab.
        if (TryTabHandoffOrigin(source ?? NewTabButton, out var origin) ||
            TryTabHandoffOrigin(AddressBar, out origin))
            PresentTabHandoff(origin, TabHandoffKind.New);
        await OpenProfileNewTabAsync();
    }

    private bool NavigateHistoryWithMotion(BrowserTab? tab, bool forward)
    {
        if (tab is null || !ReferenceEquals(tab, ActiveTab) ||
            !(forward ? tab.Engine.State.CanGoForward : tab.Engine.State.CanGoBack)) return false;
        if (forward) tab.Engine.GoForward();
        else tab.Engine.GoBack();

        // Feedback stays on the directional actuator. Never cover/move live
        // webpage content, add synthetic progress, or delay navigation.
        var control = forward ? ForwardButton : BackButton;
        if (AllowsBrowserMotion() && control.Visibility == Visibility.Visible && control.IsEnabled &&
            !_isFullScreen && !IsTabOverviewOpen && _readerOverlay is null)
            MotionTokens.RevealChromeOpacity(control, 0.88f, ToolbarHistoryMotion);
        return true;
    }
}
