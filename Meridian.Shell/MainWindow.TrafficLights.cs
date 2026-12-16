using System.Runtime.InteropServices;
using Microsoft.UI;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;
using Windows.UI;
using Windows.UI.Core;
using Windows.UI.ViewManagement;

namespace Meridian.Shell;

public sealed partial class MainWindow
{
    private DispatcherTimer? _captionHoverTimer;
    private bool _isWindowActive = true;
    private bool _isHighContrast;
    private bool _isFullScreen;
    private bool _fullScreenToolbarVisible;
    private PointerSpot? _chromeSpot;
    private readonly WindowCornerMask _windowCornerMask = new();

    private static readonly SolidColorBrush MinActiveBrush = new(Color.FromArgb(255, 254, 188, 46));
    private static readonly SolidColorBrush MaxActiveBrush = new(Color.FromArgb(255, 40, 200, 64));
    private static readonly SolidColorBrush CloseActiveBrush = new(Color.FromArgb(255, 255, 95, 87));
    private static readonly SolidColorBrush InactiveCircleBrush = new(Color.FromArgb(255, 142, 142, 147));

    internal bool IsFullScreen => _isFullScreen;

    internal bool UseSafariWindowButtons
    {
        get
        {
            if (_isHighContrast) return false;
            return !string.Equals(Store.GetSetting("window_buttons", "safari"), "native", StringComparison.OrdinalIgnoreCase);
        }
    }

    internal void InitTrafficLights()
    {
        ApplyWindowButtonStyle();
        AppWindow.Changed += (_, args) =>
        {
            if (args.DidSizeChange || args.DidPositionChange || args.DidPresenterChange)
                UpdateRoundedWindowOutline();
        };
        Closed += (_, _) =>
        {
            _captionHoverTimer?.Stop();
            PointerSpot.ClearPolled(ref _chromeSpot);
        };
        Activated += (_, args) =>
        {
            _isWindowActive = args.WindowActivationState != WindowActivationState.Deactivated;
            UpdateTrafficLightColors();
            if (!_isWindowActive) PointerSpot.ClearPolled(ref _chromeSpot);
        };

        _captionHoverTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
        _captionHoverTimer.Tick += (_, _) => PollCaptionHover();
        _captionHoverTimer.Start();
    }

    private void ApplyRoundedWindowCorners()
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000))
            return;

        const int dwmwaWindowCornerPreference = 33;
        const int dwmWindowCornerRound = 2;
        var preference = dwmWindowCornerRound;
        var result = DwmSetWindowAttribute(
            WinRT.Interop.WindowNative.GetWindowHandle(this),
            dwmwaWindowCornerPreference,
            ref preference,
            sizeof(int));
        if (result < 0)
            Diagnostics.Log("WARN", $"Could not set rounded window corners (HRESULT 0x{result:X8}).");
    }

    private void UpdateRoundedWindowOutline()
    {
        var custom = UseSafariWindowButtons && !_isFullScreen &&
            AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Restored };
        if (custom)
        {
            try
            {
                var display = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Nearest);
                custom = !WindowCornerMask.MightBeSnapped(AppWindow.Position, AppWindow.Size, display.WorkArea,
                    RootGrid.XamlRoot?.RasterizationScale ?? 1);
            }
            catch { custom = false; }
        }
        var clipped = _windowCornerMask.Apply(WinRT.Interop.WindowNative.GetWindowHandle(this), AppWindow.Size, custom);
        RoundedWindowOutline.Visibility = clipped ? Visibility.Visible : Visibility.Collapsed;
    }

    internal bool VerifyOuterWindowCornersForTest(bool rounded) =>
        _windowCornerMask.VerifyShape(WinRT.Interop.WindowNative.GetWindowHandle(this), rounded);

    internal bool WindowChromeMatchesReferenceForTest =>
        CloseTrafficLight.Width == 14 && MinTrafficLight.Width == 14 && MaxTrafficLight.Width == 14 &&
        TrafficLightsOverlay.Spacing == 8 && RoundedWindowOutline.CornerRadius.TopLeft == 20 &&
        !RoundedWindowOutline.IsHitTestVisible;

    internal void SetWindowButtonsStyle(string style)
    {
        Store.SetSetting("window_buttons", style);
        ApplyWindowButtonStyle();
        UpdateTitleBarInsets();
    }

    internal string[] GetTrafficLightOrderForTest()
    {
        return TrafficLightsOverlay.Children
            .OfType<FrameworkElement>()
            .Select(c => c.Name)
            .ToArray();
    }

    internal void SetTrafficLightActiveStateForTest(bool active)
    {
        _isWindowActive = active;
        UpdateTrafficLightColors();
    }

    private void ApplyWindowButtonStyle()
    {
        try
        {
            _isHighContrast = new AccessibilitySettings().HighContrast;
        }
        catch
        {
            _isHighContrast = false;
        }

        if (UseSafariWindowButtons)
        {
            if (AppWindow.Presenter is OverlappedPresenter op)
                op.SetBorderAndTitleBar(true, false);
            TrafficLightsOverlay.Visibility = Visibility.Visible;
            UpdateTrafficLightColors();
        }
        else
        {
            if (AppWindow.Presenter is OverlappedPresenter op)
                op.SetBorderAndTitleBar(true, true);
            ExtendsContentIntoTitleBar = true;
            TrafficLightsOverlay.Visibility = Visibility.Collapsed;
            var tb = AppWindow.TitleBar;
            tb.ButtonForegroundColor = null;
            tb.ButtonBackgroundColor = null;
            tb.ButtonHoverForegroundColor = null;
            tb.ButtonHoverBackgroundColor = null;
            tb.ButtonPressedForegroundColor = null;
            tb.ButtonPressedBackgroundColor = null;
            tb.ButtonInactiveForegroundColor = null;
            tb.ButtonInactiveBackgroundColor = null;
        }
        ApplyRoundedWindowCorners();
        UpdateRoundedWindowOutline();
        CloseCircle.StrokeThickness = MinCircle.StrokeThickness = MaxCircle.StrokeThickness = 0;
    }

    private void UpdateTrafficLightColors()
    {
        if (!UseSafariWindowButtons) return;
        MinCircle.Fill = _isWindowActive ? MinActiveBrush : InactiveCircleBrush;
        MaxCircle.Fill = _isWindowActive ? MaxActiveBrush : InactiveCircleBrush;
        CloseCircle.Fill = _isWindowActive ? CloseActiveBrush : InactiveCircleBrush;
    }

    private void OnTrafficLightsPointerEntered(object sender, PointerRoutedEventArgs e)
    {
        if (_isWindowActive && UseSafariWindowButtons)
            SetHoverGlyphs(true);
    }

    private void OnTrafficLightsPointerExited(object sender, PointerRoutedEventArgs e)
    {
        SetHoverGlyphs(false);
    }

    private void OnCloseTrafficLightPressed(object sender, PointerRoutedEventArgs e)
    {
        e.Handled = true;
        Close();
    }

    private void OnMinimizeTrafficLightPressed(object sender, PointerRoutedEventArgs e)
    {
        e.Handled = true;
        if (AppWindow.Presenter is OverlappedPresenter op)
            op.Minimize();
    }

    private void OnFullScreenTrafficLightPressed(object sender, PointerRoutedEventArgs e)
    {
        e.Handled = true;
        var altState = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Menu);
        if ((altState & CoreVirtualKeyStates.Down) == CoreVirtualKeyStates.Down)
        {
            ToggleMaximizeRestore();
            return;
        }
        ToggleFullScreen();
    }

    internal void ToggleMaximizeRestore()
    {
        if (AppWindow.Presenter is OverlappedPresenter op)
        {
            if (op.State == OverlappedPresenterState.Maximized)
                op.Restore();
            else
                op.Maximize();
        }
    }

    internal void ToggleFullScreen()
    {
        if (_isFullScreen)
            ExitFullScreen();
        else
            EnterFullScreen();
    }

    internal void EnterFullScreen()
    {
        if (_isFullScreen) return;
        _isFullScreen = true;
        _fullScreenToolbarVisible = false;
        UpdateRoundedWindowOutline();
        AppWindow.SetPresenter(AppWindowPresenterKind.FullScreen);
        UpdateRoundedWindowOutline();
        ApplyFullScreenChromeVisibility(showToolbar: false);
    }

    internal void ExitFullScreen()
    {
        if (!_isFullScreen) return;
        _isFullScreen = false;
        _fullScreenToolbarVisible = false;
        if (ActiveTab?.Engine is Engine.WebView2TabEngine { IsFullScreen: true } wv2)
            _ = wv2.ExecuteScriptAsync("if(document.fullscreenElement)document.exitFullscreen();");
        AppWindow.SetPresenter(AppWindowPresenterKind.Overlapped);
        ApplyWindowButtonStyle();
        ApplyFullScreenChromeVisibility(showToolbar: true);
        UpdateTabStripVisibility();
        UpdateTitleBarInsets();
    }

    private void ApplyFullScreenChromeVisibility(bool showToolbar)
    {
        if (!_isFullScreen)
        {
            RootGrid.RowDefinitions[0].Height = new GridLength(52);
            TitleBarGrid.Visibility = Visibility.Visible;
            UpdateToolbarBackdropVisibility(IsStartPageUri(ActiveTab?.Engine.State.Uri));
            return;
        }

        if (showToolbar)
        {
            RootGrid.RowDefinitions[0].Height = new GridLength(52);
            TitleBarGrid.Visibility = Visibility.Visible;
            UpdateToolbarBackdropVisibility(IsStartPageUri(ActiveTab?.Engine.State.Uri));
            UpdateTabStripVisibility();
        }
        else
        {
            RootGrid.RowDefinitions[0].Height = new GridLength(0);
            TitleBarGrid.Visibility = Visibility.Collapsed;
            UpdateToolbarBackdropVisibility(IsStartPageUri(ActiveTab?.Engine.State.Uri));
            TabStripContainer.Visibility = Visibility.Collapsed;
        }
    }

    private void PollCaptionHover()
    {
        if (RootGrid.XamlRoot is not null)
            PointerSpot.PollWindow(WinRT.Interop.WindowNative.GetWindowHandle(this), RootGrid, ref _chromeSpot);
        else
            PointerSpot.ClearPolled(ref _chromeSpot);
        if (!_isFullScreen || TitleBarGrid.XamlRoot is null)
            return;

        if (!GetCursorPos(out var pt))
            return;

        var hWnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        if (!ScreenToClient(hWnd, ref pt))
            return;

        if (pt.Y <= 6 && !_fullScreenToolbarVisible)
        {
            _fullScreenToolbarVisible = true;
            ApplyFullScreenChromeVisibility(showToolbar: true);
        }
        else if (pt.Y > 88 && _fullScreenToolbarVisible)
        {
            _fullScreenToolbarVisible = false;
            ApplyFullScreenChromeVisibility(showToolbar: false);
        }
    }

    private void SetHoverGlyphs(bool visible)
    {
        var vis = visible ? Visibility.Visible : Visibility.Collapsed;
        if (MinGlyph.Visibility != vis)
        {
            MinGlyph.Visibility = vis;
            MaxGlyph.Visibility = vis;
            CloseGlyph.Visibility = vis;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X, Y; }

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT lpPoint);

    [DllImport("user32.dll")]
    private static extern bool ScreenToClient(IntPtr hWnd, ref POINT lpPoint);

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmSetWindowAttribute(
        IntPtr hwnd,
        int dwAttribute,
        ref int pvAttribute,
        int cbAttribute);
}
