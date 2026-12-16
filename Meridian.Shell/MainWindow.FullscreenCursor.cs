using System.Runtime.InteropServices;
using Meridian.Shell.Engine;
using Microsoft.UI.Xaml;
using Microsoft.UI.Input;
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
        if (!_isFullScreen || _fullScreenToolbarVisible ||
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
            RestoreFullscreenSurfaceCursor();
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
        ApplyFullscreenSurfaceCursor(point, hwnd);
    }

    private void RestoreFullscreenVideoCursor()
    {
        _fullscreenMousePoint = null;
        RestoreFullscreenSurfaceCursor();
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
    private WebView2TabEngine? _fullscreenCursorOwner;
    private InputCursor? _fullscreenNormalCursor;
    private InputCursor? _fullscreenBlankCursor;
    private nint _fullscreenCursorOwnerHandle;
    private bool _fullscreenCursorFactoryFailed, _fullscreenCursorSourceFailed;

    private void ApplyFullscreenSurfaceCursor(POINT p, nint hwnd)
    {
        if (_fullscreenCursorFactoryFailed || _fullscreenCursorSourceFailed) return;
        var owner = FullscreenCursorWindowFromPoint(p);
        if (owner == 0 || !CursorOverThisWindow(hwnd, p)) return;
        if (_fullscreenCursorOwner is not null && owner != _fullscreenCursorOwnerHandle)
            RestoreFullscreenSurfaceCursor();
        if (_fullscreenBlankCursor is null)
        {
            try { _fullscreenBlankCursor = CreateFullscreenBlankCursor(); }
            catch (Exception ex)
            {
                _fullscreenCursorFactoryFailed = true;
                Diagnostics.Log("INFO", $"Fullscreen pointer resource unavailable ({ex.GetType().Name})");
                return;
            }
        }

        try
        {
            if (_fullscreenCursorOwner is null)
            {
                if (ActiveTab?.Engine is not WebView2TabEngine engine) return;
                _fullscreenNormalCursor = engine.FullscreenSurfaceCursor;
                _fullscreenCursorOwner = engine;
                _fullscreenCursorOwnerHandle = owner;
            }
            if (!ReferenceEquals(_fullscreenCursorOwner.FullscreenSurfaceCursor, _fullscreenBlankCursor))
                _fullscreenCursorOwner.FullscreenSurfaceCursor = _fullscreenBlankCursor;
            _ownsFullscreenCursor = true;
        }
        catch (Exception ex)
        {
            _fullscreenCursorSourceFailed = true;
            RestoreFullscreenSurfaceCursor();
            Diagnostics.Log("INFO", $"Fullscreen pointer surface unavailable ({ex.GetType().Name})");
        }
    }

    private void RestoreFullscreenSurfaceCursor()
    {
        var source = _fullscreenCursorOwner;
        var previous = _fullscreenNormalCursor;
        _fullscreenCursorOwner = null;
        _fullscreenNormalCursor = null;
        _fullscreenCursorOwnerHandle = 0;
        _ownsFullscreenCursor = false;
        if (source is null) return;
        try
        {
            // Do not undo a control's newer cursor choice (for example, a toolbar hover).
            if (ReferenceEquals(source.FullscreenSurfaceCursor, _fullscreenBlankCursor)) source.FullscreenSurfaceCursor = previous;
        }
        catch (Exception ex) { Diagnostics.Log("INFO", $"Fullscreen pointer surface closed ({ex.GetType().Name})"); }
    }

    private static InputCursor CreateFullscreenBlankCursor()
    {
        // A monochrome cursor with AND=1 and XOR=0 is transparent on every background.
        var and = new byte[32 * 32 / 8];
        Array.Fill(and, (byte)255);
        var xor = new byte[and.Length];
        var hcursor = CreateBlankNativeCursor(0, 0, 0, 32, 32, and, xor);
        if (hcursor == 0) throw new InvalidOperationException("Could not allocate a transparent cursor.");
        nint name = 0, factory = 0, abiCursor = 0;
        try
        {
            const string runtimeClass = "Microsoft.UI.Input.InputCursor";
            Marshal.ThrowExceptionForHR(CursorWindowsCreateString(runtimeClass, (uint)runtimeClass.Length, out name));
            var iid = new Guid("ac6f5065-90c4-46ce-beb7-05e138e54117");
            Marshal.ThrowExceptionForHR(CursorRoGetActivationFactory(name, ref iid, out factory));
            // IUnknown (3), IInspectable (3), then the interop method.
            var slot = Marshal.ReadIntPtr(Marshal.ReadIntPtr(factory), 6 * IntPtr.Size);
            var create = Marshal.GetDelegateForFunctionPointer<CursorFromHandleDelegate>(slot);
            Marshal.ThrowExceptionForHR(create(factory, hcursor, out abiCursor));
            return WinRT.MarshalInspectable<InputCursor>.FromAbi(abiCursor) ??
                throw new InvalidOperationException("No cursor was returned.");
        }
        finally
        {
            if (abiCursor != 0) Marshal.Release(abiCursor);
            if (factory != 0) Marshal.Release(factory);
            if (name != 0) CursorWindowsDeleteString(name);
            DestroyBlankNativeCursor(hcursor);
        }
    }

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int CursorFromHandleDelegate(nint self, nint cursor, out nint result);
    [DllImport("combase.dll", EntryPoint = "WindowsCreateString", CharSet = CharSet.Unicode)]
    private static extern int CursorWindowsCreateString(string value, uint length, out nint result);
    [DllImport("combase.dll", EntryPoint = "WindowsDeleteString")]
    private static extern int CursorWindowsDeleteString(nint value);
    [DllImport("combase.dll", EntryPoint = "RoGetActivationFactory")]
    private static extern int CursorRoGetActivationFactory(nint name, ref Guid iid, out nint factory);
    [DllImport("user32.dll", EntryPoint = "CreateCursor")]
    private static extern nint CreateBlankNativeCursor(nint instance, int hotX, int hotY, int width, int height, byte[] andMask, byte[] xorMask);
    [DllImport("user32.dll", EntryPoint = "DestroyCursor")]
    private static extern bool DestroyBlankNativeCursor(nint cursor);

}
