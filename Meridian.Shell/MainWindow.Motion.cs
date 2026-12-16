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
    private static readonly TimeSpan SidebarOpenMotion = TimeSpan.FromMilliseconds(168);
    private static readonly TimeSpan SidebarCloseMotion = TimeSpan.FromMilliseconds(132);
    private static readonly TimeSpan AddressRevealMotion = TimeSpan.FromMilliseconds(138);

    private static readonly TimeSpan ToolbarHistoryMotion = TimeSpan.FromMilliseconds(105);

    private readonly UISettings _browserMotionSystem = new();
    private readonly AccessibilitySettings _browserMotionAccessibility = new();
    private bool _browserMotionObserved;
    private bool _sidebarTargetOpen;
    private bool _sidebarExitKeepsLayout;
    private long _sidebarMotionRevision;
    private Storyboard? _sidebarFade;
    private DispatcherTimer? _sidebarSettleTimer;
    private long _sidebarSettleDeadline;
    private FrameworkElement? _addressRevealTarget;
    private Visual? _addressRevealVisual;
    private bool _addressRevealStarted;
    private CompositionClip? _addressRevealRestClip;
    private float _addressRevealRestOpacity;
    private long _newTabPointerTime = -1;

    private bool SidebarLayoutOpen => _sidebarTargetOpen || _sidebarExitKeepsLayout;
    private bool AllowsBrowserMotion() => !_isSelfTest && MotionTokens.ShouldAnimate(Store);

    private void InitializeBrowserMotion()
    {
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
        _liveAddressResults.CollectionChanged += AddressRowsChangedForMotion;
        Closed += (_, _) => StopBrowserMotionObservation();
        Activated += (_, e) =>
        {
            if (e.WindowActivationState != WindowActivationState.Deactivated) RefreshBrowserMotion();
        };

        NewTabButton.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, e) =>
        {
            if (e.GetCurrentPoint(NewTabButton).Properties.IsLeftButtonPressed)
                _newTabPointerTime = Environment.TickCount64;
        }), true);
        NewTabButton.PointerCanceled += (_, _) => _newTabPointerTime = -1;
        NewTabButton.PointerExited += (_, _) => _newTabPointerTime = -1;
        NewTabButton.PreviewKeyDown += (_, _) => _newTabPointerTime = -1;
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
        SettleSidebarPresentation();
        CancelAddressExitFrame();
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
        if (AllowsBrowserMotion()) return;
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
        if (open) CloseAddressSuggestionsForSidebar();
        _sidebarTargetOpen = open;
        UpdateToolbarCustomizationVisibility();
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
            // Keep the painted material and its hit targets at their final geometry.
            // Animate native opacity only; an independent Composition scale moves
            // pixels without moving XAML's click targets.
            var from = open && !physicallyVisible ? 0.94 : SidebarPanel.Opacity;
            _sidebarFade?.Stop();
            SidebarPanel.Opacity = from;
            SidebarPanel.Visibility = Visibility.Visible;
            if (open) ApplyTabOrganization();
            RefreshOpticalSidebar();
            var duration = open ? SidebarOpenMotion : SidebarCloseMotion;
            var revision = _sidebarMotionRevision;
            var fade = new DoubleAnimation
            {
                From = from, To = open ? 1 : 0, Duration = new Duration(duration),
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                EnableDependentAnimation = true
            };
            Storyboard.SetTarget(fade, SidebarPanel);
            Storyboard.SetTargetProperty(fade, "Opacity");
            var storyboard = new Storyboard();
            storyboard.Children.Add(fade);
            storyboard.Completed += (_, _) =>
            {
                if (_sidebarMotionRevision == revision) SettleSidebarPresentation();
            };
            _sidebarFade = storyboard;
            storyboard.Begin();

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
                HitsCloseButton(point);
            await Task.Delay(45);
            var opening = visual.Scale == Vector3.One && HitsCloseButton(point);
            var inputOpening = SidebarPanel.IsHitTestVisible;
            SetSidebarOpenWithMotion(false, verifyAnimatedPath: true);
            var released = !SidebarPanel.IsHitTestVisible && !HitsCloseButton(point);
            SetSidebarOpenWithMotion(true, verifyAnimatedPath: true);
            var reversed = SidebarPanel.IsHitTestVisible && HitsCloseButton(point);
            await Task.Delay(320);
            var final = SidebarCloseButton.TransformToVisual(RootGrid).TransformPoint(local);
            var finalHit = HitsCloseButton(final);
            var stable = Math.Abs(final.X - point.X) < 0.5 && Math.Abs(final.Y - point.Y) < 0.5;
            return (initial && opening && released && reversed && finalHit && stable,
                $"first={initial}, opening={opening}, closingReleases={released}, reversal={reversed}, settled={finalHit}, openingInput={inputOpening}, finalInput={SidebarPanel.IsHitTestVisible}, nativeOpacity={SidebarPanel.Opacity}, stable={stable}, point={point}, final={final}, scale={visual.Scale}");
        }
        finally { SetSidebarOpenWithMotion(false, animate: false); }
    }

    private void SettleSidebarPresentation()
    {
        ++_sidebarMotionRevision;
        _sidebarSettleTimer?.Stop();
        _sidebarExitKeepsLayout = false;
        _sidebarFade?.Stop();
        _sidebarFade = null;
        SidebarPanel.Opacity = 1;
        SidebarPanel.IsHitTestVisible = _sidebarTargetOpen;
        SidebarPanel.Visibility = _sidebarTargetOpen ? Visibility.Visible : Visibility.Collapsed;
        ApplyTabOrganization();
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
        PrepareAddressRevealReversal();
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
        else QueueAddressExitSnapshot();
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
            clip.BottomInset = 6;
            visual.Clip = clip;
            var down = comp.CreateScalarKeyFrameAnimation();
            down.Duration = AddressRevealMotion;
            down.StopBehavior = AnimationStopBehavior.SetToFinalValue;
            down.InsertKeyFrame(0, 6);
            down.InsertKeyFrame(1, 0, curve);
            clip.StartAnimation("BottomInset", down);

            var fade = comp.CreateScalarKeyFrameAnimation();
            fade.Duration = AddressRevealMotion;
            fade.StopBehavior = AnimationStopBehavior.SetToFinalValue;
            fade.InsertKeyFrame(0, _addressRevealRestOpacity * _addressOpeningOpacity);
            fade.InsertKeyFrame(1, _addressRevealRestOpacity, curve);
            visual.StartAnimation("Opacity", fade);
            QueueAddressExitSnapshot();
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

    private void ResetAddressResultsMotion(UIElement panel, bool animateExit = false)
    {
        if (!ReferenceEquals(_addressRevealTarget, panel)) return;
        if (animateExit) ShowAddressExitFrame();
        _addressExitBitmap = null;
        ++_addressPixelsRevision;
        _addressRevealTarget!.SizeChanged -= OnAddressRevealSizeChanged;
        _addressRevealTarget = null;
        _addressRevealStarted = false;
        StopAddressRevealPresentation();
        CancelAddressExitFrame();
    }

    private async Task OpenProfileNewTabWithMotionAsync()
    {
        var sincePointer = Environment.TickCount64 - _newTabPointerTime;
        var pointerClick = _newTabPointerTime >= 0 && sincePointer is >= 0 and <= 850;
        _newTabPointerTime = -1;
        if (pointerClick && TryTabHandoffOrigin(NewTabButton, out var origin))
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
