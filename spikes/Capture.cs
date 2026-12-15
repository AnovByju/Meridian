using System.Runtime.InteropServices;

namespace Meridian.GlassSpikes;

internal sealed record CapturedBitmap(int Width, int Height, byte[] Pixels);

internal static class Capture
{
    internal static CapturedBitmap Window(IntPtr hwnd)
    {
        if (!GetWindowRect(hwnd, out var rect))
            throw new InvalidOperationException("GetWindowRect failed.");

        var width = rect.Right - rect.Left;
        var height = rect.Bottom - rect.Top;
        var screenDc = GetDC(IntPtr.Zero);
        var memoryDc = CreateCompatibleDC(screenDc);
        var bitmap = CreateCompatibleBitmap(screenDc, width, height);
        var oldBitmap = SelectObject(memoryDc, bitmap);

        if (!BitBlt(memoryDc, 0, 0, width, height, screenDc, rect.Left, rect.Top, Srccopy | Captureblt))
            throw new InvalidOperationException("BitBlt failed.");

        var info = new BitmapInfo { Header = new BitmapInfoHeader
        {
            Size = Marshal.SizeOf<BitmapInfoHeader>(),
            Width = width,
            Height = -height,
            Planes = 1,
            BitCount = 32,
            Compression = 0
        }};
        var pixels = new byte[width * height * 4];
        if (GetDIBits(memoryDc, bitmap, 0, (uint)height, pixels, ref info, 0) == 0)
            throw new InvalidOperationException("GetDIBits failed.");

        SelectObject(memoryDc, oldBitmap);
        DeleteObject(bitmap);
        DeleteDC(memoryDc);
        ReleaseDC(IntPtr.Zero, screenDc);
        return new CapturedBitmap(width, height, pixels);
    }

    private const int Srccopy = 0x00CC0020;
    private const int Captureblt = 0x40000000;

    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hWnd, out Rect rect);
    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr hDc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleBitmap(IntPtr hDc, int width, int height);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr hDc, IntPtr hObject);
    [DllImport("gdi32.dll")] private static extern bool BitBlt(IntPtr hDc, int x, int y, int cx, int cy, IntPtr hDcSrc, int x1, int y1, int rop);
    [DllImport("gdi32.dll")] private static extern int GetDIBits(IntPtr hDc, IntPtr bitmap, uint startScan, uint scanLines, byte[] bits, ref BitmapInfo bmi, uint usage);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr objectHandle);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr hDc);

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfoHeader
    {
        public int Size;
        public int Width;
        public int Height;
        public short Planes;
        public short BitCount;
        public int Compression;
        public int SizeImage;
        public int XPelsPerMeter;
        public int YPelsPerMeter;
        public int ClrUsed;
        public int ClrImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfo
    {
        public BitmapInfoHeader Header;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 256)]
        public int[] Colors;
    }
}
