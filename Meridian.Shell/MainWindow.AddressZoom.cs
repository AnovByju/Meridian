using System.Globalization;
using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace Meridian.Shell;

public sealed partial class MainWindow
{
    private DispatcherQueueTimer? _addressZoomTimer;
    private BrowserTab? _zoomChipTab;
    private bool _measuringAddressZoom;
    private bool _resettingAddressZoom;
    private int _zoomChipPercent = 100;

    private void InitializeAddressZoomChip()
    {
        AddressBrowsingContent.SizeChanged += (_, _) =>
        {
            if (AddressZoomResetButton.Visibility == Visibility.Visible) UpdateAddressTextAlignment();
        };
        _addressZoomTimer = DispatcherQueue.CreateTimer();
        _addressZoomTimer.Interval = TimeSpan.FromMilliseconds(420);
        _addressZoomTimer.Tick += (_, _) => _ = MeasureAddressZoomAsync();
        _addressZoomTimer.Start();
        Closed += (_, _) => _addressZoomTimer.Stop();
    }

    private void SyncAddressZoomTab(BrowserTab? tab)
    {
        if (ReferenceEquals(_zoomChipTab, tab)) return;
        _zoomChipTab = tab;
        ApplyAddressZoomChip(100);
    }

    private async Task MeasureAddressZoomAsync()
    {
        if (_measuringAddressZoom || IsTabOverviewOpen || IsVaultListOpen || RootGrid.XamlRoot is not { RasterizationScale: > 0 } root ||
            GetZoomForegroundWindow() != WinRT.Interop.WindowNative.GetWindowHandle(this))
            return;
        var tab = ActiveTab;
        SyncAddressZoomTab(tab);
        if (tab is null || tab.Engine.State.IsLoading || tab.IsSuspended) return;
        _measuringAddressZoom = true;
        try
        {
            // Use browser layout zoom (DPR relative to the window DPI), not
            // window bounds or visualViewport pinch scale.
            var json = await tab.Engine.ExecuteScriptAsync("Number(window.devicePixelRatio)");
            if (ReferenceEquals(tab, ActiveTab) && ReferenceEquals(tab, _zoomChipTab) &&
                double.TryParse(json, NumberStyles.Float, CultureInfo.InvariantCulture, out var ratio))
                ApplyAddressZoomChip(NormalizeAddressZoom(ratio, root.RasterizationScale));
        }
        catch { /* A navigating or closed WebView is ignored. */ }
        finally { _measuringAddressZoom = false; }
    }

    private static int NormalizeAddressZoom(double dpiRatio, double displayScale)
    {
        var zoom = dpiRatio / displayScale;
        if (!double.IsFinite(zoom) || zoom < .25 || zoom > 5) return 100;
        return Math.Abs(zoom - 1) < .018 ? 100 : (int)Math.Round(zoom * 100);
    }

    private void ApplyAddressZoomChip(int percent)
    {
        if (_zoomChipPercent == percent) return;
        _zoomChipPercent = percent;
        var visibility = percent == 100 ? Visibility.Collapsed : Visibility.Visible;
        if (AddressZoomResetButton.Visibility != visibility)
        {
            AddressZoomResetButton.Visibility = visibility;
            UpdateAddressTextAlignment();
        }
        var label = $"Reset to 100% (page zoom is {percent}%)";
        AutomationProperties.SetName(AddressZoomResetButton, label);
        ToolTipService.SetToolTip(AddressZoomResetButton, label);
    }

    private async void OnAddressZoomResetClick(object sender, RoutedEventArgs args)
    {
        if (_resettingAddressZoom || ActiveTab is not { Engine.Surface: WebView2 page } tab ||
            _zoomChipPercent == 100 || IsTabOverviewOpen || IsVaultListOpen ||
            page.XamlRoot is not { } root) return;
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        if (GetZoomForegroundWindow() != hwnd) return;

        _resettingAddressZoom = true;
        try
        {
            // A pointer click should leave focus where it was. A keyboard
            // invocation (or a click while editing) must return it to WebView2.
            if (!ReferenceEquals(FocusManager.GetFocusedElement(root), page))
                await FocusManager.TryFocusAsync(page, FocusState.Programmatic);

            // The XAML focus change reaches the browser process asynchronously.
            // Wait a frame rather than dispatching to the old focused control.
            await Task.Delay(32);
            if (GetZoomForegroundWindow() != hwnd || !ReferenceEquals(tab, ActiveTab) ||
                !ReferenceEquals(FocusManager.GetFocusedElement(root), page) ||
                IsTabOverviewOpen || IsVaultListOpen ||
                (GetZoomKeyState(0x11) & 0x8000) != 0 ||
                (GetZoomKeyState(0x10) & 0x8000) != 0 ||
                (GetZoomKeyState(0x12) & 0x8000) != 0) return;

            // WinUI hides the WebView2 controller; Ctrl+0 is its documented
            // native page-zoom reset, not a page style or device-scale change.
            var input = new[] { ZoomKey(0x11, false), ZoomKey(0x30, false), ZoomKey(0x30, true), ZoomKey(0x11, true) };
            if (SendZoomInput((uint)input.Length, input, Marshal.SizeOf<ZoomInput>()) != (uint)input.Length)
                return;
            for (var attempt = 0; attempt < 4 && ReferenceEquals(tab, ActiveTab); attempt++)
            {
                await Task.Delay(60);
                await MeasureAddressZoomAsync();
                if (_zoomChipPercent == 100) break;
            }
        }
        finally { _resettingAddressZoom = false; }
    }

    private static ZoomInput ZoomKey(ushort key, bool up) => new()
    {
        Type = 1,
        Data = new() { Keyboard = new() { VirtualKey = key, Flags = up ? 2u : 0u } }
    };

    [StructLayout(LayoutKind.Sequential)]
    private struct ZoomInput { public uint Type; public ZoomInputData Data; }
    [StructLayout(LayoutKind.Explicit)]
    private struct ZoomInputData
    {
        [FieldOffset(0)] public ZoomKeyboardInput Keyboard;
        [FieldOffset(0)] public ZoomMouseInput Mouse;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct ZoomKeyboardInput
    {
        public ushort VirtualKey, ScanCode;
        public uint Flags, Time;
        public nuint ExtraInfo;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct ZoomMouseInput
    {
        public int X, Y;
        public uint MouseData, Flags, Time;
        public nuint ExtraInfo;
    }

    [DllImport("user32.dll", EntryPoint = "GetForegroundWindow")]
    private static extern nint GetZoomForegroundWindow();
    [DllImport("user32.dll", EntryPoint = "GetAsyncKeyState")]
    private static extern short GetZoomKeyState(int key);
    [DllImport("user32.dll", EntryPoint = "SendInput")]
    private static extern uint SendZoomInput(uint count, ZoomInput[] inputs, int size);

    internal bool VerifyAddressZoomChipForTest()
    {
        var previous = _zoomChipPercent;
        try
        {
            ApplyAddressZoomChip(NormalizeAddressZoom(1.875, 1.5));
            var shows = _zoomChipPercent == 125 && AddressZoomResetButton.Visibility == Visibility.Visible &&
                AddressBar.Margin.Right >= 80;
            ApplyAddressZoomChip(NormalizeAddressZoom(1.5, 1.5));
            return shows && _zoomChipPercent == 100 && AddressZoomResetButton.Visibility == Visibility.Collapsed &&
                AddressBar.Margin.Right < 80;
        }
        finally { ApplyAddressZoomChip(previous); }
    }
}
