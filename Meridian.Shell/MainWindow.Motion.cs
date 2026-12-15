using System.Numerics;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.UI;
using Windows.UI.ViewManagement;

namespace Meridian.Shell;

public sealed partial class MainWindow
{
    private static readonly TimeSpan SidebarOpenMotion = TimeSpan.FromMilliseconds(156);
    private static readonly TimeSpan SidebarCloseMotion = TimeSpan.FromMilliseconds(112);
    private static readonly TimeSpan AddressRevealMotion = TimeSpan.FromMilliseconds(76);
    private static readonly TimeSpan NewTabRevealMotion = TimeSpan.FromMilliseconds(110);
    private static readonly TimeSpan HistoryCueMotion = TimeSpan.FromMilliseconds(180);
    private readonly UISettings _browserMotionSystem = new();
    private readonly AccessibilitySettings _browserMotionAccessibility = new();
    private bool? _sidebarMotionEnabled;
    private bool _browserMotionObserved;
    private long _newTabPointerTime = -1;
    private Border? _historyMotionCue;
    private FontIcon? _historyMotionArrow;
    private DispatcherTimer? _historyMotionTimer;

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
        TabStrip.SelectionChanged += (_, _) => ResetHistoryMotionCue();
        Closed += (_, _) => StopBrowserMotionObservation();
        Activated += (_, e) =>
        {
            if (e.WindowActivationState != WindowActivationState.Deactivated) RefreshBrowserMotion();
        };
        SidebarButton.AddHandler(UIElement.PointerPressedEvent,
            new PointerEventHandler((_, _) => RefreshBrowserMotion()), true);
        SidebarButton.PreviewKeyDown += (_, _) => RefreshBrowserMotion();
        SidebarPanel.SizeChanged += (_, e) =>
        {
            if (_sidebarMotionEnabled == true) SetSidebarMotionAnchor((float)e.NewSize.Height);
        };

        NewTabButton.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, e) =>
        {
            if (e.GetCurrentPoint(NewTabButton).Properties.IsLeftButtonPressed)
                _newTabPointerTime = Environment.TickCount64;
        }), true);
        NewTabButton.PointerCanceled += (_, _) => _newTabPointerTime = -1;
        NewTabButton.PointerExited += (_, _) => _newTabPointerTime = -1;
        NewTabButton.PreviewKeyDown += (_, _) => _newTabPointerTime = -1;
    }

    private void StopBrowserMotionObservation()
    {
        if (_browserMotionObserved)
        {
            _browserMotionObserved = false;
            try { _browserMotionSystem.AnimationsEnabledChanged -= OnBrowserMotionSettingChanged; } catch { }
            try { _browserMotionAccessibility.HighContrastChanged -= OnBrowserMotionContrastChanged; } catch { }
        }
        ResetHistoryMotionCue();
    }

    private void OnBrowserMotionSettingChanged(UISettings _, UISettingsAnimationsEnabledChangedEventArgs args) =>
        RootGrid.DispatcherQueue.TryEnqueue(RefreshBrowserMotion);

    private void OnBrowserMotionContrastChanged(AccessibilitySettings _, object args) =>
        RootGrid.DispatcherQueue.TryEnqueue(RefreshBrowserMotion);

    private void RefreshBrowserMotion()
    {
        var enabled = AllowsBrowserMotion();
        if (_sidebarMotionEnabled == enabled) return;
        _sidebarMotionEnabled = enabled;
        try
        {
            if (!enabled)
            {
                ElementCompositionPreview.SetImplicitShowAnimation(SidebarPanel, null);
                ElementCompositionPreview.SetImplicitHideAnimation(SidebarPanel, null);
                var visual = ElementCompositionPreview.GetElementVisual(SidebarPanel);
                visual.StopAnimation("Scale");
                visual.StopAnimation("Opacity");
                visual.Scale = Vector3.One;
                visual.Opacity = 1;
                if (_opticalPopup?.Child is UIElement panel) ResetAddressResultsMotion(panel);
                ResetHistoryMotionCue();
                return;
            }

            SetSidebarMotionAnchor((float)SidebarPanel.ActualHeight);
            var compositor = ElementCompositionPreview.GetElementVisual(SidebarPanel).Compositor;
            ElementCompositionPreview.SetImplicitShowAnimation(SidebarPanel, SidebarMotion(compositor, true));
            ElementCompositionPreview.SetImplicitHideAnimation(SidebarPanel, SidebarMotion(compositor, false));
        }
        catch { /* An unavailable composition layer must not affect native UI state. */ }
    }

    private void SetSidebarMotionAnchor(float height)
    {
        try
        {
            ElementCompositionPreview.GetElementVisual(SidebarPanel).CenterPoint = new Vector3(0, height / 2, 0);
        }
        catch { }
    }

    private static CompositionAnimationGroup SidebarMotion(Compositor compositor, bool open)
    {
        var duration = open ? SidebarOpenMotion : SidebarCloseMotion;
        var ease = MotionEase(compositor);
        var folded = new Vector3(0.965f, 0.996f, 1);
        var opacity = compositor.CreateScalarKeyFrameAnimation();
        opacity.Target = "Opacity";
        opacity.Duration = duration;
        opacity.StopBehavior = AnimationStopBehavior.SetToInitialValue;
        var scale = compositor.CreateVector3KeyFrameAnimation();
        scale.Target = "Scale";
        scale.Duration = duration;
        scale.StopBehavior = AnimationStopBehavior.SetToInitialValue;
        if (open)
        {
            opacity.InsertKeyFrame(0, 0.82f);
            scale.InsertKeyFrame(0, folded);
        }
        opacity.InsertKeyFrame(1, open ? 1 : 0, ease);
        scale.InsertKeyFrame(1, open ? Vector3.One : folded, ease);
        var group = compositor.CreateAnimationGroup();
        group.Add(opacity);
        group.Add(scale);
        return group;
    }

    private void RevealAddressResults(UIElement panel)
    {
        if (AllowsBrowserMotion()) RevealChromeOpacity(panel, 0.88f, AddressRevealMotion);
    }

    private static void ResetAddressResultsMotion(UIElement panel)
    {
        try { ElementCompositionPreview.GetElementVisual(panel).StopAnimation("Opacity"); }
        catch { }
    }

    private async Task OpenProfileNewTabWithMotionAsync()
    {
        var sincePointer = Environment.TickCount64 - _newTabPointerTime;
        var pointerClick = _newTabPointerTime >= 0 && sincePointer is >= 0 and <= 850;
        _newTabPointerTime = -1;
        var tab = await OpenProfileNewTabAsync();
        if (!pointerClick || !AllowsBrowserMotion() || !ReferenceEquals(tab, ActiveTab)) return;

        // A newly realized tab may need the next layout pass. Selection and
        // address focus are already complete; neither waits for this feedback.
        DispatcherQueue.TryEnqueue(() =>
        {
            if (!AllowsBrowserMotion() || !ReferenceEquals(tab, ActiveTab)) return;
            var item = TabStrip.ContainerFromItem(tab) as UIElement;
            RevealChromeOpacity(item ?? NewTabButton, 0.82f, NewTabRevealMotion);
        });
    }

    private bool NavigateHistoryWithMotion(BrowserTab? tab, bool forward)
    {
        if (tab is null || !ReferenceEquals(tab, ActiveTab) ||
            !(forward ? tab.Engine.State.CanGoForward : tab.Engine.State.CanGoBack)) return false;
        if (forward) tab.Engine.GoForward();
        else tab.Engine.GoBack();
        if (AllowsBrowserMotion() && !IsTabOverviewOpen && _readerOverlay is null)
            ShowHistoryMotionCue(forward);
        return true;
    }

    private void ShowHistoryMotionCue(bool forward)
    {
        try
        {
            if (_historyMotionCue is null)
            {
                _historyMotionArrow = new FontIcon
                {
                    FontSize = 16,
                    Foreground = new SolidColorBrush(Color.FromArgb(255, 255, 255, 255))
                };
                _historyMotionCue = new Border
                {
                    Width = 34,
                    Height = 34,
                    CornerRadius = new CornerRadius(17),
                    Margin = new Thickness(9, 0, 9, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                    IsHitTestVisible = false,
                    Background = new SolidColorBrush(Color.FromArgb(235, 30, 36, 48)),
                    BorderBrush = new SolidColorBrush(Color.FromArgb(125, 255, 255, 255)),
                    BorderThickness = new Thickness(1),
                    Child = _historyMotionArrow,
                    Visibility = Visibility.Collapsed
                };
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetAccessibilityView(_historyMotionCue,
                    Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw);
                var webIndex = RootGrid.Children.IndexOf(WebViewHost);
                RootGrid.Children.Insert(Math.Max(0, webIndex + 1), _historyMotionCue);
                _historyMotionTimer = new DispatcherTimer { Interval = HistoryCueMotion };
                _historyMotionTimer.Tick += (_, _) => ResetHistoryMotionCue();
            }

            ResetHistoryMotionCue();
            var cue = _historyMotionCue;
            Grid.SetRow(cue, Math.Max(0, RootGrid.RowDefinitions.Count - 1));
            cue.HorizontalAlignment = forward ? HorizontalAlignment.Right : HorizontalAlignment.Left;
            _historyMotionArrow!.Glyph = forward ? "\uE76C" : "\uE76B";
            cue.Visibility = Visibility.Visible;
            var visual = ElementCompositionPreview.GetElementVisual(cue);
            var comp = visual.Compositor;
            var fade = comp.CreateScalarKeyFrameAnimation();
            fade.Duration = HistoryCueMotion;
            fade.StopBehavior = AnimationStopBehavior.SetToInitialValue;
            fade.InsertKeyFrame(0, 0.87f);
            fade.InsertKeyFrame(0.36f, 0.87f);
            fade.InsertKeyFrame(1, 0, MotionEase(comp));
            visual.StartAnimation("Opacity", fade);
            _historyMotionTimer!.Start();
        }
        catch { ResetHistoryMotionCue(); }
    }

    private void ResetHistoryMotionCue()
    {
        _historyMotionTimer?.Stop();
        if (_historyMotionCue is not { } cue) return;
        cue.Visibility = Visibility.Collapsed;
        ResetAddressResultsMotion(cue);
    }

    private static void RevealChromeOpacity(UIElement target, float start, TimeSpan duration)
    {
        try
        {
            var visual = ElementCompositionPreview.GetElementVisual(target);
            var comp = visual.Compositor;
            var animation = comp.CreateScalarKeyFrameAnimation();
            animation.Duration = duration;
            animation.StopBehavior = AnimationStopBehavior.SetToInitialValue;
            animation.InsertKeyFrame(0, start);
            animation.InsertKeyFrame(1, 1, MotionEase(comp));
            visual.StartAnimation("Opacity", animation);
        }
        catch { }
    }

    private static CompositionEasingFunction MotionEase(Compositor compositor) =>
        compositor.CreateCubicBezierEasingFunction(new Vector2(0.18f, 0.78f), new Vector2(0.34f, 1));
}
