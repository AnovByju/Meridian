using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace Meridian.Shell;

internal static class ScreenshotRunner
{
    public static async Task<int> RunAsync(MainWindow window)
    {
        var shotsDir = Path.Combine(Directory.GetCurrentDirectory(), "reports", "m2", "after");
        Directory.CreateDirectory(shotsDir);

        await Task.Delay(1200);
        await WaitForTabsReadyAsync(window);
        await window.UpdateExtensionsButtonVisibilityAsync();
        var hWnd = WinRT.Interop.WindowNative.GetWindowHandle(window);
        var toolbarCropHeight = (int)Math.Ceiling(
            44 * ((window.Content as FrameworkElement)?.XamlRoot?.RasterizationScale ?? 1.0) + 16);

        window.Store.SetSetting("startpage_bg_enabled", "0");
        var originalSize = window.AppWindow.Size;
        var originalPosition = window.AppWindow.Position;
        foreach (var (theme, themeName) in new[]
                 {
                     (ElementTheme.Light, "light"),
                     (ElementTheme.Dark, "dark")
                 })
        {
            await window.SetThemeAsync(theme);
            await WaitForTabsReadyAsync(window);
            foreach (var (sizeName, width) in new[] { ("narrow", 900), ("normal", 1280), ("wide", 1400) })
            {
                window.AppWindow.MoveAndResize(new Windows.Graphics.RectInt32(0, 0, width, originalSize.Height));
                await Task.Delay(350);
                await WaitForTabsReadyAsync(window);
                var centerOffset = window.AddressFieldCenterOffsetForTest;
                if (Math.Abs(centerOffset) > 1)
                    throw new InvalidOperationException($"Address field is off-center at {sizeName} width: {centerOffset:F1} DIPs.");
                await CaptureWindowAsync(
                    hWnd, Path.Combine(shotsDir, $"toolbar-{sizeName}-{themeName}-2x.png"),
                    toolbarCropHeight, 2);
            }
        }
        window.AppWindow.MoveAndResize(new Windows.Graphics.RectInt32(
            originalPosition.X, originalPosition.Y, originalSize.Width, originalSize.Height));
        await Task.Delay(350);
        await window.SetThemeAsync(ElementTheme.Light);
        await WaitForTabsReadyAsync(window);
        await CaptureWindowAsync(hWnd, Path.Combine(shotsDir, "start-light.png"));

        await window.SetThemeAsync(ElementTheme.Dark);
        await WaitForTabsReadyAsync(window);
        await CaptureWindowAsync(hWnd, Path.Combine(shotsDir, "start-dark.png"));

        window.Store.SetSetting("startpage_bg_enabled", "1");
        window.Store.SetSetting("startpage_bg", "tahoe-dunes");
        await window.SetThemeAsync(ElementTheme.Light);
        await WaitForTabsReadyAsync(window);
        await CaptureWindowAsync(hWnd, Path.Combine(shotsDir, "start-bg-light.png"));

        window.Store.SetSetting("startpage_bg", "aurora-arc");
        await window.SetThemeAsync(ElementTheme.Dark);
        await WaitForTabsReadyAsync(window);
        await CaptureWindowAsync(hWnd, Path.Combine(shotsDir, "start-bg-dark.png"));
        window.Store.SetSetting("startpage_bg_enabled", "0");

        window.SetTrafficLightActiveStateForTest(false);
        await Task.Delay(200);
        await CaptureWindowAsync(hWnd, Path.Combine(shotsDir, "start-inactive.png"));
        window.SetTrafficLightActiveStateForTest(true);

        await window.SetThemeAsync(ElementTheme.Light);
        var siteHtml = "<html><head><title>Example Site</title><link rel='icon' href='data:image/svg+xml,%3Csvg xmlns=%27http://www.w3.org/2000/svg%27 viewBox=%270 0 16 16%27%3E%3Ccircle cx=%278%27 cy=%278%27 r=%277%27 fill=%27%233475b8%27/%3E%3C/svg%3E'></head><body style='font-family:Segoe UI;padding:40px'><h1>Meridian Loaded Site</h1><p>M2 screenshot verification.</p></body></html>";
        var site = new Uri("data:text/html," + Uri.EscapeDataString(siteHtml));
        if (window.ActiveTab is not null)
            await window.ActiveTab.Engine.NavigateAsync(site);
        await WaitForTabsReadyAsync(window);
        await CaptureWindowAsync(hWnd, Path.Combine(shotsDir, "loaded-site.png"));

        await window.ActiveTab!.Engine.NavigateAsync(window.StartPageUri);
        await window.OpenTabAsync(window.StartPageUri, activate: true);
        await window.OpenTabAsync(window.StartPageUri, activate: true);
        await WaitForTabsReadyAsync(window);
        window.SelectTab(window.Tabs[1]);
        await Task.Delay(250);
        window.Tabs[1].SetLoadingForTest(true);
        await Task.Delay(900);
        await CaptureWindowAsync(hWnd, Path.Combine(shotsDir, "loading-ring-light.png"));
        window.Tabs[1].SetLoadingForTest(false);
        window.SetAddressLoadingProgressForTest(0.20);
        await Task.Delay(100);
        await CaptureWindowAsync(hWnd, Path.Combine(shotsDir, "address-loading-20-light.png"));
        window.SetAddressLoadingProgressForTest(0.60);
        await Task.Delay(100);
        await CaptureWindowAsync(hWnd, Path.Combine(shotsDir, "address-loading-60-light.png"));
        window.SetAddressLoadingProgressForTest(1.0);
        await Task.Delay(100);
        await CaptureWindowAsync(hWnd, Path.Combine(shotsDir, "address-loading-100-light.png"));
        await window.FadeAddressLoadingForTestAsync();
        await Task.Delay(100);
        await CaptureWindowAsync(hWnd, Path.Combine(shotsDir, "address-loading-faded-light.png"));
        await CaptureWindowAsync(hWnd, Path.Combine(shotsDir, "three-tabs.png"));

        await window.SetThemeAsync(ElementTheme.Dark);
        await WaitForTabsReadyAsync(window);
        window.Tabs[1].SetLoadingForTest(true);
        await Task.Delay(900);
        await CaptureWindowAsync(hWnd, Path.Combine(shotsDir, "loading-ring-dark.png"));
        window.Tabs[1].SetLoadingForTest(false);
        window.SetAddressLoadingProgressForTest(0.20);
        await Task.Delay(100);
        await CaptureWindowAsync(hWnd, Path.Combine(shotsDir, "address-loading-20-dark.png"));
        window.SetAddressLoadingProgressForTest(0.60);
        await Task.Delay(100);
        await CaptureWindowAsync(hWnd, Path.Combine(shotsDir, "address-loading-60-dark.png"));
        window.SetAddressLoadingProgressForTest(1.0);
        await Task.Delay(100);
        await CaptureWindowAsync(hWnd, Path.Combine(shotsDir, "address-loading-100-dark.png"));
        await window.FadeAddressLoadingForTestAsync();
        await Task.Delay(100);
        await CaptureWindowAsync(hWnd, Path.Combine(shotsDir, "address-loading-faded-dark.png"));
        await CaptureWindowAsync(hWnd, Path.Combine(shotsDir, "three-tabs-dark.png"));

        await window.SetThemeAsync(ElementTheme.Light);
        await WaitForTabsReadyAsync(window);
        window.FocusAddressBarForTest();
        await Task.Delay(400);
        await CaptureWindowAsync(hWnd, Path.Combine(shotsDir, "address-focused.png"));
        await CaptureWindowAsync(hWnd, Path.Combine(shotsDir, "address-focused-light.png"));
        await window.SetThemeAsync(ElementTheme.Dark);
        await WaitForTabsReadyAsync(window);
        window.FocusAddressBarForTest();
        await Task.Delay(400);
        await CaptureWindowAsync(hWnd, Path.Combine(shotsDir, "address-focused-dark.png"));

        window.EnterFullScreen();
        await Task.Delay(500);
        await CaptureWindowAsync(hWnd, Path.Combine(shotsDir, "start-fullscreen.png"));
        window.ExitFullScreen();
        await Task.Delay(300);

        var sw = window.OpenSettingsWindow("General");
        var swHwnd = WinRT.Interop.WindowNative.GetWindowHandle(sw);
        foreach (var pane in new[] { "General", "Appearance", "Tabs", "Search", "Privacy", "Websites", "Extensions", "Advanced", "About" })
        {
            sw.SelectPane(pane);
            await Task.Delay(250);
            await CaptureWindowAsync(swHwnd, Path.Combine(shotsDir, $"settings-{pane.ToLowerInvariant()}.png"));
        }
        sw.Close();

        return 0;
    }

    private static async Task WaitForTabsReadyAsync(MainWindow window)
    {
        for (var i = 0; i < 50; i++)
        {
            var ready = window.Tabs.All(tab =>
                !tab.Engine.State.IsLoading &&
                !string.IsNullOrWhiteSpace(tab.Engine.State.Title) &&
                tab.Engine.State.Title != "New Tab" &&
                tab.Engine.State.FaviconUri is not null);
            if (ready) return;
            await Task.Delay(100);
        }
        throw new TimeoutException("Timed out waiting for screenshot tabs to finish loading with title and favicon.");
    }

    private static async Task CaptureWindowAsync(IntPtr hWnd, string path, int cropHeight = 0, int scale = 1)
    {
        if (!GetWindowRect(hWnd, out var rect))
            return;

        int sourceWidth = rect.Right - rect.Left;
        int sourceHeight = rect.Bottom - rect.Top;
        if (sourceWidth <= 0 || sourceHeight <= 0) return;
        int copyHeight = cropHeight > 0 ? Math.Min(sourceHeight, cropHeight) : sourceHeight;
        int width = sourceWidth * scale;
        int height = copyHeight * scale;

        IntPtr hdcScreen = GetDC(IntPtr.Zero);
        IntPtr hdcMem = CreateCompatibleDC(hdcScreen);
        IntPtr hBitmap = CreateCompatibleBitmap(hdcScreen, width, height);
        IntPtr hOld = SelectObject(hdcMem, hBitmap);

        // Capture real window pixels from screen (includes Mica, Acrylic glass, caption, and WebView2)
        if (scale == 1 && copyHeight == sourceHeight)
            BitBlt(hdcMem, 0, 0, width, height, hdcScreen, rect.Left, rect.Top, SRCCOPY | CAPTUREBLT);
        else
            StretchBlt(hdcMem, 0, 0, width, height, hdcScreen, rect.Left, rect.Top, sourceWidth, copyHeight, SRCCOPY | CAPTUREBLT);

        var bmi = new BITMAPINFO
        {
            biSize = Marshal.SizeOf<BITMAPINFOHEADER>(),
            biWidth = width,
            biHeight = -height, // top-down
            biPlanes = 1,
            biBitCount = 32,
            biCompression = 0 // BI_RGB
        };

        var pixels = new byte[width * height * 4];
        GetDIBits(hdcMem, hBitmap, 0, (uint)height, pixels, ref bmi, 0);

        SelectObject(hdcMem, hOld);
        DeleteObject(hBitmap);
        DeleteDC(hdcMem);
        ReleaseDC(IntPtr.Zero, hdcScreen);

        using var stream = new FileStream(path, FileMode.Create, FileAccess.Write);
        using var ras = stream.AsRandomAccessStream();
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, ras);
        encoder.SetPixelData(
            BitmapPixelFormat.Bgra8,
            BitmapAlphaMode.Ignore,
            (uint)width,
            (uint)height,
            96, 96,
            pixels);
        await encoder.FlushAsync();
    }

    private const int SRCCOPY = 0x00CC0020;
    private const int CAPTUREBLT = 0x40000000;

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFOHEADER
    {
        public int biSize, biWidth, biHeight;
        public short biPlanes, biBitCount;
        public int biCompression, biSizeImage, biXPelsPerMeter, biYPelsPerMeter, biClrUsed, biClrImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFO
    {
        public int biSize, biWidth, biHeight;
        public short biPlanes, biBitCount;
        public int biCompression, biSizeImage, biXPelsPerMeter, biYPelsPerMeter, biClrUsed, biClrImportant;
        public uint bmiColors;
    }

    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);
    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr hdc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleBitmap(IntPtr hdc, int nWidth, int nHeight);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr hdc, IntPtr hgdiobj);
    [DllImport("gdi32.dll")] private static extern bool BitBlt(IntPtr hdcDest, int xDest, int yDest, int wDest, int hDest, IntPtr hdcSrc, int xSrc, int ySrc, int rop);
    [DllImport("gdi32.dll")] private static extern bool StretchBlt(IntPtr hdcDest, int xDest, int yDest, int wDest, int hDest, IntPtr hdcSrc, int xSrc, int ySrc, int wSrc, int hSrc, int rop);
    [DllImport("gdi32.dll")] private static extern int GetDIBits(IntPtr hdc, IntPtr hbm, uint start, uint cLines, [Out] byte[] lpvBits, ref BITMAPINFO lpbmi, uint usage);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr ho);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr hdc);
}
