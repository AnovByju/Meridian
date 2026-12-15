using System.Runtime.InteropServices;

namespace Meridian.Shell;

/// <summary>Rasterizes a fixed label using a private in-memory Windows font, without installing or publishing it.</summary>
internal static class VaultDeskFontSample
{
    internal const int Width = 480;
    internal const int Height = 168;
    private const int PixelFormat32bppPArgb = 0x000E200B;
    private const int UnitPixel = 2;

    internal static byte[]? Render(byte[] fontBytes)
    {
        var header = fontBytes.AsSpan();
        if (header.Length < 12 ||
            !(header.StartsWith<byte>([0, 1, 0, 0]) || header.StartsWith("OTTO"u8) ||
              header.StartsWith("ttcf"u8) || header.StartsWith("true"u8)))
            return null;

        var pixels = new byte[Width * Height * 4];
        GCHandle fontMemory = default, bitmapMemory = default;
        IntPtr token = IntPtr.Zero, collection = IntPtr.Zero, family = IntPtr.Zero, font = IntPtr.Zero,
            smallFont = IntPtr.Zero, bitmap = IntPtr.Zero, graphics = IntPtr.Zero, brush = IntPtr.Zero;
        try
        {
            var startup = new StartupInput { Version = 1, SuppressExternalCodecs = 1 };
            if (GdiplusStartup(out token, in startup, IntPtr.Zero) != 0) return null;
            fontMemory = GCHandle.Alloc(fontBytes, GCHandleType.Pinned);
            bitmapMemory = GCHandle.Alloc(pixels, GCHandleType.Pinned);
            if (GdipNewPrivateFontCollection(out collection) != 0 ||
                GdipPrivateAddMemoryFont(collection, fontMemory.AddrOfPinnedObject(), fontBytes.Length) != 0 ||
                GdipGetFontCollectionFamilyList(collection, 1, out family, out var found) != 0 || found == 0)
                return null;

            int style;
            for (style = 0; style < 4; style++)
                if (GdipCreateFont(family, 59, style, UnitPixel, out font) == 0) break;
            if (font == IntPtr.Zero || GdipCreateFont(family, 27, style, UnitPixel, out smallFont) != 0 ||
                GdipCreateBitmapFromScan0(Width, Height, Width * 4, PixelFormat32bppPArgb,
                    bitmapMemory.AddrOfPinnedObject(), out bitmap) != 0 ||
                GdipGetImageGraphicsContext(bitmap, out graphics) != 0 ||
                GdipGraphicsClear(graphics, 0xFFF1F4FA) != 0 ||
                GdipCreateSolidFill(0xFF172238, out brush) != 0)
                return null;

            _ = GdipSetTextRenderingHint(graphics, 4); // antialiasing with grid fit
            var primary = new Rect { X = 23, Y = 12, Width = Width - 40, Height = 94 };
            var secondary = new Rect { X = 26, Y = 108, Width = Width - 42, Height = 46 };
            if (GdipDrawString(graphics, "Aa Bb Cc", -1, font, in primary, IntPtr.Zero, brush) != 0 ||
                GdipDrawString(graphics, "0123456789 · The quick brown fox", -1, smallFont, in secondary, IntPtr.Zero, brush) != 0)
                return null;
            return pixels;
        }
        finally
        {
            if (brush != IntPtr.Zero) _ = GdipDeleteBrush(brush);
            if (graphics != IntPtr.Zero) _ = GdipDeleteGraphics(graphics);
            if (bitmap != IntPtr.Zero) _ = GdipDisposeImage(bitmap);
            if (smallFont != IntPtr.Zero) _ = GdipDeleteFont(smallFont);
            if (font != IntPtr.Zero) _ = GdipDeleteFont(font);
            // The family returned by GdipGetFontCollectionFamilyList is owned by the collection.
            if (collection != IntPtr.Zero) _ = GdipDeletePrivateFontCollection(ref collection);
            if (bitmapMemory.IsAllocated) bitmapMemory.Free();
            if (fontMemory.IsAllocated) fontMemory.Free();
            if (token != IntPtr.Zero) GdiplusShutdown(token);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct StartupInput { internal uint Version; internal IntPtr DebugCallback; internal int SuppressBackgroundThread, SuppressExternalCodecs; }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { internal float X, Y, Width, Height; }

    [DllImport("gdiplus.dll", ExactSpelling = true)]
    private static extern int GdiplusStartup(out IntPtr token, in StartupInput input, IntPtr output);
    [DllImport("gdiplus.dll", ExactSpelling = true)]
    private static extern void GdiplusShutdown(IntPtr token);
    [DllImport("gdiplus.dll", ExactSpelling = true)]
    private static extern int GdipNewPrivateFontCollection(out IntPtr collection);
    [DllImport("gdiplus.dll", ExactSpelling = true)]
    private static extern int GdipDeletePrivateFontCollection(ref IntPtr collection);
    [DllImport("gdiplus.dll", ExactSpelling = true)]
    private static extern int GdipPrivateAddMemoryFont(IntPtr collection, IntPtr bytes, int length);
    [DllImport("gdiplus.dll", ExactSpelling = true)]
    private static extern int GdipGetFontCollectionFamilyList(IntPtr collection, int maximum, out IntPtr family, out int found);
    [DllImport("gdiplus.dll", ExactSpelling = true)]
    private static extern int GdipCreateFont(IntPtr family, float emSize, int style, int unit, out IntPtr font);
    [DllImport("gdiplus.dll", ExactSpelling = true)]
    private static extern int GdipDeleteFont(IntPtr font);
    [DllImport("gdiplus.dll", ExactSpelling = true)]
    private static extern int GdipCreateBitmapFromScan0(int width, int height, int stride, int pixelFormat, IntPtr scan, out IntPtr bitmap);
    [DllImport("gdiplus.dll", ExactSpelling = true)]
    private static extern int GdipDisposeImage(IntPtr bitmap);
    [DllImport("gdiplus.dll", ExactSpelling = true)]
    private static extern int GdipGetImageGraphicsContext(IntPtr bitmap, out IntPtr graphics);
    [DllImport("gdiplus.dll", ExactSpelling = true)]
    private static extern int GdipDeleteGraphics(IntPtr graphics);
    [DllImport("gdiplus.dll", ExactSpelling = true)]
    private static extern int GdipGraphicsClear(IntPtr graphics, uint color);
    [DllImport("gdiplus.dll", ExactSpelling = true)]
    private static extern int GdipSetTextRenderingHint(IntPtr graphics, int mode);
    [DllImport("gdiplus.dll", ExactSpelling = true)]
    private static extern int GdipCreateSolidFill(uint color, out IntPtr brush);
    [DllImport("gdiplus.dll", ExactSpelling = true)]
    private static extern int GdipDeleteBrush(IntPtr brush);
    [DllImport("gdiplus.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int GdipDrawString(IntPtr graphics, string text, int length, IntPtr font, in Rect layout, IntPtr format, IntPtr brush);
}
