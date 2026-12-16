using System.Runtime.InteropServices;
using System.Text;
using Microsoft.UI.Xaml;
using Meridian.Shell.Engine;
using Microsoft.Win32;
using Windows.Foundation;

namespace Meridian.Shell;

public sealed partial class MainWindow
{
    private PrecisionTouchpadOverview? _precisionOverview;
    private DispatcherTimer? _precisionBridgeTimer;
    private int _precisionBridgeChecks;
    private bool _precisionPinchEnabled, _precisionHistorySwipeEnabled;
    internal bool PrecisionTouchpadOverviewAttachedForTest => _precisionPinchEnabled && _precisionOverview?.IsEnabled == true;

    internal void RefreshPrecisionTouchpadOverview()
    {
        // Preview opt-in until the native path has been exercised on real hardware.
        const string setting = "precision_touchpad_overview";
        _precisionPinchEnabled = string.IsNullOrEmpty(Store.GetSetting(setting))
            ? Environment.GetCommandLineArgs().Contains("--precision-touchpad-overview", StringComparer.OrdinalIgnoreCase)
            : Store.GetBoolSetting(setting, false);
        _precisionHistorySwipeEnabled = Store.GetBoolSetting("precision_touchpad_history_swipe", true);
        if (!_precisionPinchEnabled && !_precisionHistorySwipeEnabled)
        {
            _precisionBridgeTimer?.Stop();
            if (_precisionOverview?.Detach() == true)
                _precisionOverview = null;
            UpdateWebViewTouchpadRoutes();
            return;
        }

        _precisionOverview ??= PrecisionTouchpadOverview.TryAttach(
            WinRT.Interop.WindowNative.GetWindowHandle(this), TouchpadOverviewTarget, QueueTouchpadOverview,
            PrepareHistorySwipe, () => _precisionPinchEnabled);
        UpdateWebViewTouchpadRoutes();
        if (_precisionOverview is null)
            return;

        if (_precisionBridgeTimer is null)
        {
            _precisionBridgeTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
            _precisionBridgeTimer.Tick += (_, _) =>
            {
                _precisionOverview?.AttachWinUiInputBridges();
                if (++_precisionBridgeChecks >= 12 || _precisionOverview is null)
                    _precisionBridgeTimer.Stop();
            };
            RootGrid.Loaded += (_, _) => RefreshPrecisionInputBridges();
            RootGrid.AddHandler(UIElement.PointerWheelChangedEvent,
                new Microsoft.UI.Xaml.Input.PointerEventHandler(OnOverviewPointerWheel), handledEventsToo: true);
            Tabs.CollectionChanged += (_, _) => RefreshPrecisionInputBridges();
            Activated += (_, e) =>
            {
                if (e.WindowActivationState != WindowActivationState.Deactivated)
                    RefreshPrecisionInputBridges();
            };
            Closed += (_, _) =>
            {
                _precisionBridgeTimer.Stop();
                if (_precisionOverview?.Detach() == true)
                    _precisionOverview = null;
            };
        }

        RefreshPrecisionInputBridges();
    }

    // The root HWND exists in the constructor, but WinUI can create or
    // replace its native input children after XAML loads or the app activates.
    private void RefreshPrecisionInputBridges()
    {
        if (_precisionOverview?.IsEnabled != true || _precisionBridgeTimer is null)
            return;

        _precisionOverview.AttachWinUiInputBridges();
        _precisionBridgeChecks = 0;
        if (!_precisionBridgeTimer.IsEnabled)
            _precisionBridgeTimer.Start();
    }

    private void UpdateWebViewTouchpadRoutes()
    {
        var attached = _precisionOverview?.IsEnabled == true;
        var nativePinch = !(_precisionPinchEnabled && attached);
        var history = !_precisionHistorySwipeEnabled ? HistorySwipeRoute.Disabled :
            attached ? HistorySwipeRoute.Meridian : HistorySwipeRoute.Native;
        if (_registry.Get(WebView2EngineFactory.Id) is WebView2EngineFactory factory)
        {
            factory.PagePinchZoomEnabled = nativePinch;
            factory.HistorySwipeMode = history;
        }
        foreach (var tab in Tabs)
            if (tab.Engine is WebView2TabEngine webView)
            {
                if (webView.PagePinchZoomEnabled != nativePinch)
                    webView.PagePinchZoomEnabled = nativePinch;
                webView.SetHistorySwipeRoute(history);
            }
    }

    private TouchpadOverviewMode TouchpadOverviewTarget(int screenX, int screenY)
    {
        if (!_precisionPinchEnabled) return TouchpadOverviewMode.None;
        var point = new PrecisionTouchpadOverview.NativePoint { X = screenX, Y = screenY };
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        if (RootGrid.XamlRoot is not { RasterizationScale: > 0 } root ||
            !PrecisionTouchpadOverview.ScreenToClient(hwnd, ref point))
            return TouchpadOverviewMode.None;

        var position = new Point(point.X / root.RasterizationScale, point.Y / root.RasterizationScale);
        if (!new Rect(0, 0, RootGrid.ActualWidth, RootGrid.ActualHeight).Contains(position))
            return TouchpadOverviewMode.None;
        if (IsTabOverviewOpen) return TouchpadOverviewMode.Close;
        return Tabs.Count > 0 ? TouchpadOverviewMode.Open : TouchpadOverviewMode.None;
    }

    private void RouteWebViewPinch(BrowserTab tab, bool inward)
    {
        if (!ReferenceEquals(ActiveTab, tab) || _precisionOverview?.CanUseWebViewPinch != true)
            return;
        Diagnostics.Log("INFO", inward
            ? "Precision touchpad routed webpage pinch in to overview"
            : "Precision touchpad routed webpage pinch out to overview");
        QueueTouchpadOverview(inward ? TouchpadOverviewMode.Open : TouchpadOverviewMode.Close);
    }

    private void QueueTouchpadOverview(TouchpadOverviewMode mode)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            if (!_precisionPinchEnabled) return;
            if (mode == TouchpadOverviewMode.Open && Tabs.Count > 0 &&
                !IsTabOverviewOpen)
            {
                SetTabOverviewOpen(true, select: null, preservePageInput: true);
                Diagnostics.Log("INFO", "Precision touchpad opened tab overview");
            }
            else if (mode == TouchpadOverviewMode.Close && IsTabOverviewOpen)
            {
                SetTabOverviewOpen(false, select: null, pinchClose: true);
                Diagnostics.Log("INFO", "Precision touchpad closed tab overview");
            }
        });
    }
}

internal enum TouchpadOverviewMode { None, Open, Close }

// This class watches opt-in raw Precision Touchpad frames on Meridian and its WinUI input bridges.
// It never registers a global hook or consumes raw pointer messages; only the OS-translated touchpad pinch zoom is suppressed.
internal sealed class PrecisionTouchpadOverview
{
    private const uint HandleDestroy = 0x0082;
    private const uint MouseWheel = 0x020A, ControlModifier = 0x0008, TouchpadMessageDevice = 0x0010;
    private const int VirtualControl = 0x11;
    private const uint NonClientPointerUpdate = 0x0241, NonClientPointerDown = 0x0242, NonClientPointerUp = 0x0243;
    private const uint PointerUpdate = 0x0245, PointerDown = 0x0246, PointerUp = 0x0247, PointerCaptureChanged = 0x024C;
    private const uint TouchpadType = 5;
    private const uint InContact = 0x00000004, Canceled = 0x00008000;
    private const int RegisterTouchpadCapableThreadOrdinal = 2688;
    private const int RegisterTouchpadCapableWindowOrdinal = 2689, GetPointerFrameTouchpadInfoOrdinal = 2693;
    private const string PrecisionTouchpadSettings = @"Software\Microsoft\Windows\CurrentVersion\PrecisionTouchPad";
    private static readonly nuint SubclassId = 0x4D50; // MP

    private readonly nint _hwnd;
    private readonly RegisterWindow _register;
    private RegisterThread? _registerThread;
    private readonly ReadFrame _readFrame;
    private readonly SubclassProcedure _callback;
    private readonly Func<int, int, TouchpadOverviewMode> _target;
    private readonly Action<TouchpadOverviewMode> _dispatch;
    private readonly NativeTouchInfo[] _frame = new NativeTouchInfo[8];
    private readonly HashSet<nint> _attachedWindows = new();
    private readonly PrecisionPinchRecognizer _recognizer = new();
    private readonly PrecisionRawHidInput _rawContacts;
    private uint? _lastFrame;
    private nint _device;
    private long _lastContactAt;
    private bool _enabled = true;
    private bool _reportedNativeTouchpadFrame;
    private bool _reportedTranslatedPinch;
    internal bool IsEnabled => _enabled;
    private readonly Func<bool> _pinchEnabled;
    internal bool CanUseWebViewPinch => _pinchEnabled() && _enabled && GetForegroundWindow() == _hwnd &&
        (GetAsyncKeyState(VirtualControl) & 0x8000) == 0 && WindowsPinchEnabled();

    internal bool CanUseHistorySwipeNow => _enabled && GetForegroundWindow() == _hwnd &&
        (GetAsyncKeyState(VirtualControl) & 0x8000) == 0 && (GetAsyncKeyState(0x10) & 0x8000) == 0 &&
        (GetAsyncKeyState(0x12) & 0x8000) == 0;

    private PrecisionTouchpadOverview(nint hwnd, RegisterWindow register, ReadFrame readFrame,
        Func<int, int, TouchpadOverviewMode> target, Action<TouchpadOverviewMode> dispatch,
        Func<int, int, Action<HistorySwipeDirection>?> historyTarget, Func<bool> pinchEnabled)
    {
        _hwnd = hwnd;
        _register = register;
        _readFrame = readFrame;
        _target = target;
        _dispatch = dispatch;
        _pinchEnabled = pinchEnabled;
        _callback = WindowProc;
        _rawContacts = new PrecisionRawHidInput(hwnd,
            () => _enabled && GetForegroundWindow() == _hwnd && GetCursorPos(out var pointer) &&
                WindowsPinchEnabled() && (GetAsyncKeyState(VirtualControl) & 0x8000) == 0
                ? _target(pointer.X, pointer.Y) : TouchpadOverviewMode.None,
            _dispatch,
            () => CanUseHistorySwipeNow && GetCursorPos(out var cursor)
                ? historyTarget(cursor.X, cursor.Y) : null);
    }

    internal static PrecisionTouchpadOverview? TryAttach(nint hwnd, Func<int, int, TouchpadOverviewMode> target,
        Action<TouchpadOverviewMode> dispatch, Func<int, int, Action<HistorySwipeDirection>?> historyTarget, Func<bool> pinchEnabled)
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000) || hwnd == 0)
            return null;

        try
        {
            var user32 = GetModuleHandle("user32.dll");
            if (user32 == 0)
                return null;
            var register = GetProcAddress(user32, RegisterTouchpadCapableWindowOrdinal);
            var readFrame = GetProcAddress(user32, GetPointerFrameTouchpadInfoOrdinal);
            if (register == 0 || readFrame == 0)
                return null;

            var feature = new PrecisionTouchpadOverview(hwnd,
                Marshal.GetDelegateForFunctionPointer<RegisterWindow>(register),
                Marshal.GetDelegateForFunctionPointer<ReadFrame>(readFrame), target, dispatch, historyTarget, pinchEnabled);
            if (!feature.AttachWindow(hwnd))
                return null;

            // Real Precision Touchpads can deliver to WinUI's thread input site,
            // even when synthetic input already reaches the subclassed HWNDs.
            // This opt-in is balanced once per enabled browser window.
            var registerThread = GetProcAddress(user32, RegisterTouchpadCapableThreadOrdinal);
            if (registerThread != 0)
            {
                var registration = Marshal.GetDelegateForFunctionPointer<RegisterThread>(registerThread);
                if (registration(true))
                {
                    feature._registerThread = registration;
                    Diagnostics.Log("INFO", "Precision touchpad UI thread registered");
                }
            }
            feature.AttachWinUiInputBridges();
            Diagnostics.Log("INFO", "Precision touchpad overview attached");
            return feature;
        }
        catch (Exception ex)
        {
            Diagnostics.Log("WARN", $"Precision touchpad overview unavailable: {ex.GetType().Name}");
        }
        return null;
    }

    private bool AttachWindow(nint window)
    {
        if (_attachedWindows.Contains(window))
            return true;
        if (!SetWindowSubclass(window, _callback, SubclassId, 0))
            return false;

        if (_register(window, true))
        {
            _attachedWindows.Add(window);
            return true;
        }

        RemoveWindowSubclass(window, _callback, SubclassId);
        return false;
    }

    internal void AttachWinUiInputBridges()
    {
        if (!_enabled)
            return;

        if (GetForegroundWindow() == _hwnd)
            _rawContacts.Activate();

        // WinUI sends client input through its DesktopChildSiteBridge and
        // title-bar input through a separate non-client pointer window.
        // Windowed WebView2 input is registered only if the Chromium
        // child is owned by this same process and UI thread.
        var uiThread = GetWindowThreadProcessId(_hwnd, out var ownerProcess);
        if (uiThread == 0)
            return;

        EnumChildWindows(_hwnd, (window, _) =>
        {
            if (GetWindowThreadProcessId(window, out var process) != uiThread || process != ownerProcess)
                return true;

            var name = new StringBuilder(96);
            if (GetClassName(window, name, name.Capacity) == 0)
                return true;

            var className = name.ToString();
            if ((className == "InputNonClientPointerSource" ||
                 className == "Microsoft.UI.Content.DesktopChildSiteBridge" ||
                 className == "InputSiteWindowClass" ||
                 className == "Chrome_WidgetWin_0" ||
                 className == "Chrome_RenderWidgetHostHWND") &&
                !_attachedWindows.Contains(window) && AttachWindow(window))
                Diagnostics.Log("INFO", $"Precision touchpad input bridge attached: {className}");

            return true;
        }, 0);
    }

    private bool DetachWindow(nint window)
    {
        _register(window, false);
        if (!RemoveWindowSubclass(window, _callback, SubclassId))
            return false;

        _attachedWindows.Remove(window);
        return true;
    }

    private void ReleaseThreadRegistration()
    {
        var registration = _registerThread;
        _registerThread = null;
        registration?.Invoke(false);
    }

    internal bool Detach()
    {
        _enabled = false;
        _recognizer.Cancel();
        _rawContacts.Dispose();
        ReleaseThreadRegistration();
        foreach (var window in _attachedWindows.ToArray())
            DetachWindow(window);

        return _attachedWindows.Count == 0;
    }

    private nint WindowProc(nint hwnd, uint message, nuint wParam, nint lParam, nuint id, nuint data)
    {
        try
        {
            switch (message)
            {
                case 0x0006: // WM_ACTIVATE: only register for the foreground Meridian window.
                    if (hwnd == _hwnd && _enabled)
                    {
                        if ((wParam & 0xffff) == 0) _rawContacts.Deactivate();
                        else _rawContacts.Activate();
                    }
                    break;
                case 0x00ff: // WM_INPUT: foreground Precision Touchpad collection only.
                    if (_enabled && hwnd == _hwnd && wParam == 0 && GetForegroundWindow() == _hwnd)
                        _rawContacts.Observe(lParam);
                    break;
                case HandleDestroy:
                    if (hwnd == _hwnd)
                    {
                        _rawContacts.Dispose();
                        ReleaseThreadRegistration();
                    }
                    DetachWindow(hwnd);
                    _attachedWindows.Remove(hwnd);
                    break;
                case MouseWheel:
                    if (_enabled && GetForegroundWindow() == _hwnd &&
                        IsTranslatedPinchZoom(wParam, lParam))
                    {
                        if (!_reportedTranslatedPinch)
                        {
                            _reportedTranslatedPinch = true;
                            Diagnostics.Log("INFO", "Precision touchpad suppressed duplicate page zoom");
                        }
                        // Windows sends a positive wheel delta for an expanding
                        // pinch. This also handles overview surfaces that get the
                        // translated message but not the raw contact sequence.
                        if (unchecked((short)(wParam >> 16)) > 0 && GetCursorPos(out var pointer) &&
                            _target(pointer.X, pointer.Y) == TouchpadOverviewMode.Close)
                            _dispatch(TouchpadOverviewMode.Close);
                        return 0;
                    }
                    break;
                case PointerCaptureChanged:
                    _recognizer.Cancel();
                    break;
                case NonClientPointerDown:
                case NonClientPointerUpdate:
                case NonClientPointerUp:
                case PointerDown:
                case PointerUpdate:
                case PointerUp:
                    if (!_enabled || GetForegroundWindow() != _hwnd)
                    {
                        _recognizer.Cancel();
                        break;
                    }
                    ObservePointer((uint)(wParam & 0xffff));
                    break;
            }
        }
        catch
        {
            // Exceptions must never cross the native subclass boundary.
            _recognizer.Cancel();
        }
        return DefSubclassProc(hwnd, message, wParam, lParam);
    }

    private bool IsTranslatedPinchZoom(nuint wParam, nint lParam)
    {
        if ((wParam & ControlModifier) == 0 ||
            !GetCurrentInputMessageSource(out var source) ||
            source.DeviceType != TouchpadMessageDevice ||
            (GetAsyncKeyState(VirtualControl) & 0x8000) != 0)
            return false;

        // DefWindowProc can send a second, Ctrl-marked vertical wheel message
        // for a precision pinch. Use its original screen point and suppress it
        // only inside this browser window. Mouse and real Ctrl stay untouched.
        var packed = unchecked((uint)lParam);
        var x = unchecked((short)packed);
        var y = unchecked((short)(packed >> 16));
        return _target(x, y) != TouchpadOverviewMode.None;
    }

    private void ObservePointer(uint pointerId)
    {
        if (!GetPointerType(pointerId, out var type) || type != TouchpadType)
            return;
        var count = (uint)_frame.Length;
        if (!_readFrame(pointerId, ref count, _frame) || count == 0 || count > _frame.Length)
        {
            _recognizer.Cancel();
            return;
        }

        if (!_reportedNativeTouchpadFrame)
        {
            _reportedNativeTouchpadFrame = true;
            Diagnostics.Log("INFO", "Precision touchpad received a native contact frame");
        }

        var first = _frame[0].Info;
        if (_lastFrame == first.FrameId && _device == first.SourceDevice)
            return;
        var now = Environment.TickCount64;
        if (_device != first.SourceDevice || now - _lastContactAt > 650)
        {
            _recognizer.ContactCountChanged(0);
            _device = first.SourceDevice;
        }
        _lastFrame = first.FrameId;
        _lastContactAt = now;

        PointerInfo firstContact = default, secondContact = default;
        var active = 0;
        for (var i = 0; i < count; i++)
        {
            var info = _frame[i].Info;
            if (info.Type != TouchpadType || (info.Flags & Canceled) != 0)
            {
                _recognizer.Cancel();
                return;
            }
            if ((info.Flags & InContact) == 0)
                continue;
            if (++active == 1) firstContact = info;
            else if (active == 2) secondContact = info;
        }

        if (active != 2)
        {
            var result = _recognizer.ContactCountChanged(active);
            if (result != TouchpadOverviewMode.None)
                _dispatch(result);
            return;
        }

        var target = _recognizer.NeedsTarget && WindowsPinchEnabled()
            ? _target(firstContact.Pixel.X, firstContact.Pixel.Y)
            : TouchpadOverviewMode.None;
        _recognizer.Update(firstContact.PointerId, secondContact.PointerId,
            firstContact.HimetricRaw.X, firstContact.HimetricRaw.Y,
            secondContact.HimetricRaw.X, secondContact.HimetricRaw.Y, target);
    }

    private static bool WindowsPinchEnabled()
    {
        using var key = Registry.CurrentUser.OpenSubKey(PrecisionTouchpadSettings);
        return key?.GetValue("ZoomEnabled", 1) is not int value || value != 0;
    }

    // Winuser.h POINTER_INFO, POINTER_TOUCH_INFO, POINT, and RECT use sequential native layout.
    [StructLayout(LayoutKind.Sequential)]
    private struct InputMessageSource { public uint DeviceType, OriginId; }

    [StructLayout(LayoutKind.Sequential)]
    internal struct NativePoint { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct PointerInfo
    {
        public uint Type, PointerId, FrameId, Flags;
        public nint SourceDevice, HwndTarget;
        public NativePoint Pixel, Himetric, PixelRaw, HimetricRaw;
        public uint Timestamp, HistoryCount;
        public int InputData;
        public uint KeyStates;
        public ulong PerformanceCount;
        public uint ButtonChangeType;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeTouchInfo
    {
        public PointerInfo Info;
        public uint TouchFlags, TouchMask;
        public NativeRect Contact, ContactRaw;
        public uint Orientation, Pressure;
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private delegate bool RegisterWindow(nint hwnd, [MarshalAs(UnmanagedType.Bool)] bool enable);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private delegate bool RegisterThread([MarshalAs(UnmanagedType.Bool)] bool enable);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private delegate bool ReadFrame(uint pointerId, ref uint pointerCount,
        [Out] NativeTouchInfo[] frame);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate nint SubclassProcedure(nint hwnd, uint message, nuint wParam, nint lParam, nuint id, nuint data);

    private delegate bool EnumWindowCallback(nint hwnd, nint data);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumChildWindows(nint parent, EnumWindowCallback callback, nint data);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(nint hwnd, StringBuilder className, int maxCount);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern uint GetWindowThreadProcessId(nint hwnd, out uint processId);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern nint GetModuleHandle(string moduleName);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern nint GetProcAddress(nint module, nint ordinal);

    [DllImport("comctl32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowSubclass(nint hwnd, SubclassProcedure callback, nuint id, nuint data);

    [DllImport("comctl32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RemoveWindowSubclass(nint hwnd, SubclassProcedure callback, nuint id);

    [DllImport("comctl32.dll", ExactSpelling = true)]
    private static extern nint DefSubclassProc(nint hwnd, uint message, nuint wParam, nint lParam);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetPointerType(uint pointerId, out uint type);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorPos(out NativePoint point);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCurrentInputMessageSource(out InputMessageSource source);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern short GetAsyncKeyState(int virtualKey);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool ScreenToClient(nint hwnd, ref NativePoint point);
}

internal sealed class PrecisionPinchRecognizer
{
    private TouchpadOverviewMode _target;
    private bool _paired, _blocked;
    private uint _lowId, _highId;
    private double _firstDistance, _distance, _centerX, _centerY, _maxDrift;
    public bool NeedsTarget => !_paired && !_blocked;

    public void Update(uint id1, uint id2, double x1, double y1, double x2, double y2, TouchpadOverviewMode target)
    {
        if (_blocked) return;

        var low = Math.Min(id1, id2);
        var high = Math.Max(id1, id2);
        var x = (x1 + x2) / 2;
        var y = (y1 + y2) / 2;
        var distance = Magnitude(x1 - x2, y1 - y2);
        if (!_paired)
        {
            if (target == TouchpadOverviewMode.None || low == high || distance < 100)
            {
                _blocked = true;
                return;
            }
            _paired = true;
            _target = target;
            _lowId = low;
            _highId = high;
            _firstDistance = _distance = distance;
            _centerX = x;
            _centerY = y;
            _maxDrift = 0;
        }
        else if (_lowId != low || _highId != high)
        {
            Cancel();
        }
        else
        {
            _distance = distance;
            _maxDrift = Math.Max(_maxDrift, Magnitude(x - _centerX, y - _centerY));
        }
    }

    public TouchpadOverviewMode ContactCountChanged(int active)
    {
        var result = TouchpadOverviewMode.None;
        if (active > 2)
        {
            Cancel();
        }
        else if (_paired)
        {
            var ratio = _distance / _firstDistance;
            // Finger separation must dominate any midpoint drift, rejecting two-finger pan.
            if (Math.Abs(_distance - _firstDistance) >= _maxDrift * 1.4)
            {
                if (_target == TouchpadOverviewMode.Open && ratio <= 0.80) result = _target;
                if (_target == TouchpadOverviewMode.Close && ratio >= 1.25) result = _target;
            }
            Cancel();
        }
        if (active == 0) _blocked = false;
        return result;
    }

    public void Cancel()
    {
        _paired = false;
        _blocked = true;
        _target = TouchpadOverviewMode.None;
    }

    private static double Magnitude(double x, double y) => Math.Sqrt(x * x + y * y);
}

