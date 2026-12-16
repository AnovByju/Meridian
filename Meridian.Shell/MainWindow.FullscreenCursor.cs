using System.Runtime.InteropServices;
using Meridian.Shell.Engine;
using Microsoft.UI.Xaml;
using Windows.Foundation;

namespace Meridian.Shell;

public sealed partial class MainWindow
{
    private POINT? _fullscreenMousePoint;
    private long _fullscreenMouseMoved;
    private bool _ownsFullscreenCursor;

    private void PollFullscreenVideoCursor()
    {
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        if (!_isFullScreen || !_isWindowActive || _fullScreenToolbarVisible ||
            ActiveTab?.Engine is not WebView2TabEngine { IsFullScreen: true, FullscreenVideoCursorIdle: true } ||
            IsTabOverviewOpen || IsVaultListOpen || _readerOverlay is not null ||
            RootGrid.XamlRoot is not { RasterizationScale: > 0 } root ||
            GetForegroundCursorWindow() != hwnd ||
            !GetCursorPos(out var point) || !CursorOverThisWindow(hwnd, point))
        {
            RestoreFullscreenVideoCursor();
            return;
        }

        var now = Environment.TickCount64;
        if (_fullscreenMousePoint is not { } old || old.X != point.X || old.Y != point.Y)
        {
            _fullscreenMouseMoved = now;
            _fullscreenMousePoint = point;
            RevealNativeFullscreenCursor(hwnd);
            return;
        }
        // Escape promptly even if WinUI / a player has not yet delivered the
        // next DOM pointer event. Another app never participates in our state.
        if (now - _fullscreenMouseMoved < 180) return;

        var client = point;
        if (!ScreenToClient(hwnd, ref client)) return;
        var bounds = WebViewHost.TransformToVisual(RootGrid).TransformBounds(new Rect(0, 0, WebViewHost.ActualWidth, WebViewHost.ActualHeight));
        if (!bounds.Contains(new Point(client.X / root.RasterizationScale, client.Y / root.RasterizationScale)))
        {
            RestoreFullscreenVideoCursor();
            return;
        }

        var info = new FullscreenCursorInfo { Size = Marshal.SizeOf<FullscreenCursorInfo>() };
        if (!ReadFullscreenCursorInfo(ref info) || (info.Flags & 2) != 0) return; // touch/pen suppressed
        if (info.Cursor != 0)
        {
            // WinUI's system-cursor switch maps unsupported cursor types to
            // Arrow, including Chromium's transparent fullscreen cursor.
            // Do not call ShowCursor: its ambient counter affects other UI.
            _ownsFullscreenCursor = true;
            SetFullscreenCursor(0);
        }
    }

    private void RestoreFullscreenVideoCursor()
    {
        _fullscreenMousePoint = null;
        if (_ownsFullscreenCursor) RevealNativeFullscreenCursor(WinRT.Interop.WindowNative.GetWindowHandle(this));
    }

    private void RevealNativeFullscreenCursor(nint hwnd)
    {
        if (!_ownsFullscreenCursor) return;
        _ownsFullscreenCursor = false;
        if (GetForegroundCursorWindow() != hwnd || !GetCursorPos(out var pos) || !CursorOverThisWindow(hwnd, pos))
            return; // the new pointer owner determines its own cursor
        var info = new FullscreenCursorInfo { Size = Marshal.SizeOf<FullscreenCursorInfo>() };
        if (ReadFullscreenCursorInfo(ref info) && info.Cursor == 0 && (info.Flags & 2) == 0)
            SetFullscreenCursor(LoadFullscreenArrow(0, 32512));
    }

    private static bool CursorOverThisWindow(nint hwnd, POINT point)
    {
        var owner = FullscreenCursorWindowFromPoint(point);
        return owner != 0 && (owner == hwnd || FullscreenCursorRoot(owner, 2) == hwnd);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FullscreenCursorInfo { public int Size, Flags; public nint Cursor; public POINT Position; }

    [DllImport("user32.dll", EntryPoint = "GetForegroundWindow")]
    private static extern nint GetForegroundCursorWindow();
    [DllImport("user32.dll", EntryPoint = "WindowFromPoint")]
    private static extern nint FullscreenCursorWindowFromPoint(POINT point);
    [DllImport("user32.dll", EntryPoint = "GetAncestor")]
    private static extern nint FullscreenCursorRoot(nint hwnd, uint kind);
    [DllImport("user32.dll", EntryPoint = "GetCursorInfo")]
    private static extern bool ReadFullscreenCursorInfo(ref FullscreenCursorInfo info);
    [DllImport("user32.dll", EntryPoint = "SetCursor")]
    private static extern nint SetFullscreenCursor(nint cursor);
    [DllImport("user32.dll", EntryPoint = "LoadCursorW")]
    private static extern nint LoadFullscreenArrow(nint instance, nint name);
}
