using System.Numerics;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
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
    private CompositionPropertySet? _sidebarPresentation;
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
        SidebarPanel.SizeChanged += (_, e) => SetSidebarMotionAnchor((float)e.NewSize.Height);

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

    private void SetSidebarOpenWithMotion(bool open, bool animate = true)
    {
        if (_sidebarTargetOpen == open)
        {
            if (!animate) SettleSidebarPresentation();
            return;
        }

        // Keep near-term interactions tied to intent, not to the last rendered frame.
        // In particular, closing releases the webpage's input before anything fades.
        var physicallyVisible = SidebarPanel.Visibility == Visibility.Visible;
        var useMotion = animate && SidebarPanel.XamlRoot is not null && AllowsBrowserMotion() &&
            (open || physicallyVisible);
        _sidebarTargetOpen = open;
        _sidebarExitKeepsLayout = useMotion && !open && _appliedVerticalTabs;
        if (open) SidebarGlass.SetLiveBackdrop(SidebarPanel, CanShowLiveGlassBackdrop());
        SidebarPanel.IsHitTestVisible = open;
        if (!open) ReturnSidebarFocus();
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
            var presentation = GetSidebarPresentation();
            // A fresh opening reveals an already-painted material. Fading its whole
            // container up from near zero mixed it with a black page at the first frame.
            if (open && !physicallyVisible)
                presentation.InsertScalar("SurfaceOpacity", 1);
            SidebarPanel.Visibility = Visibility.Visible;
            if (open) ApplyTabOrganization();
            RefreshOpticalSidebar();
            var duration = open ? SidebarOpenMotion : SidebarCloseMotion;
            var revision = _sidebarMotionRevision;
            var comp = presentation.Compositor;
            var motion = comp.CreateScalarKeyFrameAnimation();
            motion.Duration = duration;
            motion.StopBehavior = AnimationStopBehavior.LeaveCurrentValue;
            // StartingValue is the compositor's currently displayed phase, including
            // an in-flight reveal or dismissal. Never snap to an endpoint on reversal.
            motion.InsertExpressionKeyFrame(0, "this.StartingValue");
            motion.InsertKeyFrame(1, open ? 1 : 0, MotionTokens.ChromeEase(comp));
            var batch = comp.CreateScopedBatch(CompositionBatchTypes.Animation);
            batch.Completed += (_, _) => DispatcherQueue.TryEnqueue(() =>
            {
                if (_sidebarMotionRevision == revision) SettleSidebarPresentation();
            });
            presentation.StartAnimation("Phase", motion);
            if (!open || physicallyVisible)
            {
                var fade = comp.CreateScalarKeyFrameAnimation();
                fade.Duration = duration;
                fade.StopBehavior = AnimationStopBehavior.LeaveCurrentValue;
                fade.InsertExpressionKeyFrame(0, "this.StartingValue");
                fade.InsertKeyFrame(1, open ? 1 : 0, MotionTokens.ChromeEase(comp));
                presentation.StartAnimation("SurfaceOpacity", fade);
            }
            batch.End();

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

    private CompositionPropertySet GetSidebarPresentation()
    {
        if (_sidebarPresentation is not null) return _sidebarPresentation;
        var visual = ElementCompositionPreview.GetElementVisual(SidebarPanel);
        var comp = visual.Compositor;
        var presentation = comp.CreatePropertySet();
        presentation.InsertScalar("Phase", SidebarPanel.Visibility == Visibility.Visible ? 1 : 0);
        presentation.InsertScalar("SurfaceOpacity", SidebarPanel.Visibility == Visibility.Visible ? 1 : 0);
        var opacity = comp.CreateExpressionAnimation("motion.SurfaceOpacity");
        opacity.SetReferenceParameter("motion", presentation);
        var scale = comp.CreateExpressionAnimation("Vector3(0.923 + 0.077 * motion.Phase, 1, 1)");
        scale.SetReferenceParameter("motion", presentation);
        visual.StartAnimation("Opacity", opacity);
        visual.StartAnimation("Scale", scale);
        _sidebarPresentation = presentation;
        SetSidebarMotionAnchor((float)SidebarPanel.ActualHeight);
        return presentation;
    }

    private void SetSidebarMotionAnchor(float height)
    {
        if (_sidebarPresentation is null) return;
        try
        {
            ElementCompositionPreview.GetElementVisual(SidebarPanel).CenterPoint = new Vector3(0, height * 0.5f, 0);
        }
        catch { }
    }

    private void SettleSidebarPresentation()
    {
        ++_sidebarMotionRevision;
        _sidebarSettleTimer?.Stop();
        _sidebarExitKeepsLayout = false;
        try
        {
            if (_sidebarPresentation is { } presentation)
            {
                presentation.StopAnimation("Phase");
                presentation.StopAnimation("SurfaceOpacity");
                presentation.InsertScalar("Phase", _sidebarTargetOpen ? 1 : 0);
                presentation.InsertScalar("SurfaceOpacity", _sidebarTargetOpen ? 1 : 0);
            }
        }
        catch { /* Native state is still set below. */ }
        SidebarPanel.IsHitTestVisible = _sidebarTargetOpen;
        SidebarPanel.Visibility = _sidebarTargetOpen ? Visibility.Visible : Visibility.Collapsed;
        ApplyTabOrganization();
    }

    private void ReturnSidebarFocus()
    {
        if (RootGrid.XamlRoot is not { } root || FocusManager.GetFocusedElement(root) is not DependencyObject focused) return;
        for (DependencyObject? parent = focused; parent is not null; parent = VisualTreeHelper.GetParent(parent))
        {
            if (!ReferenceEquals(parent, SidebarPanel)) continue;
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
