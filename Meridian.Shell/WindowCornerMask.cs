using System.Runtime.InteropServices;
using Windows.Graphics;

namespace Meridian.Shell;

/// <summary>Owns only the native silhouette of the restored custom-chrome window.</summary>
internal sealed class WindowCornerMask
{
    internal const int RadiusDip = 21;
    private (int Width, int Height, int Diameter) _applied;
    private bool _changing;

    internal bool Apply(nint hwnd, SizeInt32 size, bool round)
    {
        if (hwnd == 0 || _changing) return _applied.Diameter != 0;
        var dpi = GetDpiForWindow(hwnd);
        var width = size.Width;
        var height = size.Height;
        round &= width > 64 && height > 64;
        var diameter = round ? Math.Min(Math.Min(width, height),
            (int)Math.Round(RadiusDip * 2 * (dpi == 0 ? 1 : dpi / 96.0))) : 0;
        if (diameter == 0 && _applied.Diameter == 0) return false;
        var next = diameter == 0 ? default : (width, height, diameter);
        if (next == _applied) return diameter != 0;
        _changing = true;
        nint region = 0;
        try
        {
            if (diameter > 0)
            {
                region = CreateRoundRectRgn(0, 0, width + 1, height + 1, diameter, diameter);
                if (region == 0) return _applied.Diameter != 0;
            }
            if (SetWindowRgn(hwnd, region, true) == 0) return _applied.Diameter != 0;
            region = 0; // Windows owns a region successfully applied with SetWindowRgn.
            _applied = next;
            return diameter != 0;
        }
        finally
        {
            if (region != 0) DeleteObject(region);
            _changing = false;
        }
    }

    // Snap layouts generally join two work-area edges. Leave their native geometry
    // to Windows, including the invisible margins of its resize frame.
    internal static bool MightBeSnapped(PointInt32 position, SizeInt32 size, RectInt32 area, double scale)
    {
        var tolerance = Math.Max(4, (int)Math.Ceiling(9 * scale));
        bool Near(int first, int second) => Math.Abs((long)first - second) <= tolerance;
        var atLeft = Near(position.X, area.X);
        var atRight = Near(position.X + size.Width, area.X + area.Width);
        var atTop = Near(position.Y, area.Y);
        var atBottom = Near(position.Y + size.Height, area.Y + area.Height);
        return ((atLeft || atRight) && (atTop || atBottom)) || (atTop && atBottom) || (atLeft && atRight);
    }

    internal bool VerifyShape(nint hwnd, bool expectedRound)
    {
        var region = CreateRoundRectRgn(0, 0, 1, 1, 1, 1);
        if (region == 0) return false;
        try
        {
            var type = GetWindowRgn(hwnd, region);
            if (!expectedRound) return type == 0;
            var (w, h, diameter) = _applied;
            if (type < 2 || diameter < 24) return false;
            return !PtInRegion(region, 0, 0) && !PtInRegion(region, w - 1, 0) &&
                !PtInRegion(region, 0, h - 1) && !PtInRegion(region, w - 1, h - 1) &&
                PtInRegion(region, w / 2, 1) && PtInRegion(region, 1, h / 2) &&
                PtInRegion(region, w - 2, h / 2) && PtInRegion(region, w / 2, h - 2) &&
                PtInRegion(region, w / 2, h / 2);
        }
        finally { DeleteObject(region); }
    }

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(nint hwnd);
    [DllImport("user32.dll")]
    private static extern int SetWindowRgn(nint hwnd, nint region, [MarshalAs(UnmanagedType.Bool)] bool redraw);
    [DllImport("user32.dll")]
    private static extern int GetWindowRgn(nint hwnd, nint region);
    [DllImport("gdi32.dll")]
    private static extern nint CreateRoundRectRgn(int left, int top, int right, int bottom, int width, int height);
    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PtInRegion(nint region, int x, int y);
    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteObject(nint objectHandle);
}
