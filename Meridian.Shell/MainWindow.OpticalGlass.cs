using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Foundation;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;
using Windows.UI.ViewManagement;

namespace Meridian.Shell;

public sealed partial class MainWindow
{
    private Popup? _opticalPopup;
    private readonly SemaphoreSlim _opticalCapture = new(1, 1);

    private void DiscardOpticalBackdrop()
    {
        if (_opticalPopup?.IsOpen == true) AddressBar.IsSuggestionListOpen = false;
    }

    private void ObserveOpticalPopup()
    {
        var popup = AddressBar.FindName("SuggestionsPopup") as Popup;
        if (popup is null && RootGrid.XamlRoot is { } root)
            popup = VisualTreeHelper.GetOpenPopupsForXamlRoot(root)
                .FirstOrDefault(p => p.Name == "SuggestionsPopup" && p.Child is Border { Name: "SuggestionsContainer" });
        if (popup is null) return;
        if (popup == _opticalPopup)
        {
            if (popup.IsOpen && !AddressMenuIsAligned) QueueAddressMenuPosition();
            return;
        }
        _opticalPopup = popup;
        if (popup.Child is Border sizedPanel) AttachAddressMenuLayout(sizedPanel);
        long revision = 0;
        async void Open()
        {
            if (popup.Child is not Border panel) return;
            ApplyAddressMenuMaterial(panel);
            PrepareAddressMenuGeometry(panel);
            var ticket = ++revision;
            AlignAddressMenu();
            QueueAddressMenuPosition();
            // A template with deferred native layout must never leave results
            // invisible. The fill is already painted even on this fallback.
            await Task.Delay(84);
            if (ticket != revision || !popup.IsOpen || !ReferenceEquals(popup, _opticalPopup) || panel.Opacity >= 1) return;
            AlignAddressMenu();
            if (panel.Opacity < 1)
            {
                panel.Opacity = 1;
                RevealAddressResults(panel);
            }
        }
        popup.Opened += (_, _) => Open();
        popup.Closed += (_, _) =>
        {
            if (popup.IsOpen)
            {
                QueueAddressMenuPosition();
                return;
            }
            ++revision;
            ClearStartPageSearchFrost();
            SelectSearchRow(-1, scroll: false);
            // Retain the previous placement correction throughout the next
            // native opening; the measured position will absorb layout changes.
            if (popup.Child is Border panel)
            {
                ResetAddressResultsMotion(panel);
                panel.Opacity = 0;
                ApplyAddressMenuMaterial(panel);
            }
        };
        if (popup.IsOpen) Open();
    }

    internal async Task<(bool Sidebar, bool Dropdown, bool Fallback)> CheckOpticalSurfacesAsync()
    {
        if (!OpticalGlassAllowed()) return (false, false, true);
        ToggleSidebar();
        try
        {
            for (var i = 0; i < 30 && !HasSidebarOpticalFrame; i++) await Task.Delay(60);
            var sidebar = HasSidebarOpticalFrame;
            ToggleSidebar();
            AddressBar.ItemsSource = GetAddressSuggestions("=2+2");
            try
            {
                AddressBar.IsSuggestionListOpen = true;
                for (var i = 0; i < 40; i++)
                {
                    ObserveOpticalPopup();
                    if (_opticalPopup is { SystemBackdrop: null, Child: Border menu } && HasExpectedAddressPaint(menu) && AddressMenuIsAligned) return (sidebar, true, false);
                    await Task.Delay(60);
                }
                return (sidebar, false, false);
            }
            finally
            {
                AddressBar.IsSuggestionListOpen = false;
                AddressBar.ItemsSource = null;
            }
        }
        finally { if (IsSidebarVisible) ToggleSidebar(); }
    }

    private static bool OpticalGlassAllowed()
    {
        try { return !new AccessibilitySettings().HighContrast && new UISettings().AdvancedEffectsEnabled; }
        catch { return false; }
    }

    private sealed record FrostFrame(byte[] Pixels, int Width, int Height);
    private (BrowserTab Tab, Uri Uri)? _warmFrostDocument;
    private Task<FrostFrame?>? _warmFrost;

    private void PrimePageFrost(BrowserTab tab)
    {
        if (OpticalGlassAllowed() && ReferenceEquals(tab, ActiveTab) &&
            tab.Engine.State is { IsLoading: false, Uri: { } uri })
            _ = RequestPageFrost(tab, uri);
    }

    private Task<FrostFrame?> RequestPageFrost(BrowserTab tab, Uri uri)
    {
        if (_warmFrostDocument == (tab, uri) && _warmFrost is { } existing &&
            (!existing.IsCompletedSuccessfully || existing.Result is not null)) return existing;
        _warmFrostDocument = (tab, uri);
        return _warmFrost = CapturePageFrostAsync(tab, uri);
    }

    private void InvalidatePageFrost(BrowserTab tab)
    {
        if (_warmFrostDocument is not { } current || !ReferenceEquals(tab, current.Tab)) return;
        _warmFrostDocument = null;
        _warmFrost = null;
    }

    private async Task<FrostFrame?> CapturePageFrostAsync(BrowserTab tab, Uri uri)
    {
        bool Current() => ReferenceEquals(tab, ActiveTab) &&
            tab.Engine.State is { IsLoading: false, Uri: { } actual } && actual == uri &&
            _warmFrostDocument == (tab, uri) && OpticalGlassAllowed();
        if (!Current() || !await _opticalCapture.WaitAsync(500)) return null;
        try
        {
            if (!Current()) return null;
            // Keep only a tiny, unreadable color frame from the active WebView.
            // No desktop capture, disk write, or reuse across tabs or documents.
            var bytes = await tab.Engine.CapturePreviewAsync();
            if (!Current() || bytes.Length == 0) return null;
            using var data = new InMemoryRandomAccessStream();
            await data.WriteAsync(bytes.AsBuffer());
            data.Seek(0);
            var decoder = await BitmapDecoder.CreateAsync(data);
            if (decoder.PixelWidth == 0 || decoder.PixelHeight == 0) return null;
            var scale = Math.Min(1, 54.0 / Math.Max(decoder.PixelWidth, decoder.PixelHeight));
            var sw = (uint)Math.Max(1, Math.Round(scale * decoder.PixelWidth));
            var sh = (uint)Math.Max(1, Math.Round(scale * decoder.PixelHeight));
            var decoded = await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore,
                new BitmapTransform { ScaledWidth = sw, ScaledHeight = sh, InterpolationMode = BitmapInterpolationMode.Fant },
                ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage);
            return Current() ? new FrostFrame(decoded.DetachPixelData(), (int)sw, (int)sh) : null;
        }
        catch { return null; }
        finally { _opticalCapture.Release(); }
    }

    private async Task SetOpticalGlassAsync(FrameworkElement panel, Func<bool> visible,
        Windows.UI.Color? downloadsTone = null, bool sidebarGlass = false)
    {
        if (ActiveTab is not { } tab || tab.Engine.State.Uri is not { } uri || !OpticalGlassAllowed()) return;
        bool Current() => visible() && ActiveTab == tab && tab.Engine.State.Uri == uri;
        try
        {
            if (!Current()) return;
            var frame = await RequestPageFrost(tab, uri);
            if (frame is null || !Current()) return;
            for (var attempt = 0; attempt < 8 && panel.ActualHeight < 8; attempt++)
            {
                await Task.Delay(18);
                if (!Current()) return;
            }
            var bounds = panel.TransformToVisual(WebViewHost).TransformPoint(new Point());
            var pw = panel.ActualWidth;
            var ph = panel.ActualHeight;
            var vw = WebViewHost.ActualWidth;
            var vh = WebViewHost.ActualHeight;
            var sourceX = sidebarGlass ? Math.Clamp(bounds.X, 0, Math.Max(0, vw - pw)) : bounds.X;
            if (!double.IsFinite(bounds.X + bounds.Y) || Math.Min(Math.Min(pw, ph), Math.Min(vw, vh)) < 8 ||
                sourceX >= vw || bounds.Y >= vh || sourceX + pw <= 0 || bounds.Y + ph <= 0) return;

            var dark = panel.ActualTheme == ElementTheme.Dark;
            // This tiny raster uses the same shared frost for Search, Downloads,
            // History, and the dock. Avoid a delayed PNG encoder/decoder roundtrip.
            var ratio = Math.Min(1, 66 / Math.Max(pw, ph));
            var w = Math.Max(1, (int)Math.Round(pw * ratio));
            var h = Math.Max(1, (int)Math.Round(ph * ratio));
            var tone = downloadsTone ?? UtilityDesktopAcrylicBackdrop.DownloadsGlassTone(dark, GetUtilityBackdropTint(dark));
            var pixels = DrawDownloadsFrost(frame.Pixels, frame.Width, frame.Height, w, h, pw, ph,
                sourceX, bounds.Y, vw, vh, tone, dark, _glassTintStrength);
            if (!Current()) return;
            var image = new WriteableBitmap(w, h);
            using (var stream = image.PixelBuffer.AsStream()) stream.Write(pixels, 0, pixels.Length);
            image.Invalidate();
            var glass = new ImageBrush
            {
                ImageSource = image, Stretch = Stretch.Fill,
                Opacity = GlassSurfaceOpacity(dark, _glassTintStrength)
            };
            if (panel is Border border) border.Background = glass;
            else if (panel is Control presenter) presenter.Background = glass;
        }
        catch (Exception ex)
        {
            Diagnostics.Log("INFO", $"Frost panel retained its first paint ({ex.GetType().Name}).");
        }
    }

    internal static double GlassSurfaceOpacity(bool dark, int strength)
    {
        var amount = Math.Clamp(strength, 0, 100) / 100d;
        // Mix the blurred frame with actual live pixels; the very high-contrast
        // solid fallback is handled before this path, not stacked underneath.
        return dark ? .82 + .12 * amount : .78 + .14 * amount;
    }

    internal static byte[] DrawDownloadsFrost(byte[] source, int sw, int sh, int w, int h,
        double panelWidth, double panelHeight, double left, double top, double sourceWidth, double sourceHeight,
        Windows.UI.Color tone, bool dark, int tintStrength)
    {
        // An aggressively reduced frame + soft 5-sample kernel resolves broad page colors,
        // never legible text. Outside the viewport, blend with the existing chrome paint.
        ReadOnlySpan<int> weights = [1, 4, 6, 4, 1];
        int[] tint = [tone.B, tone.G, tone.R];
        var pixels = new byte[w * h * 4];
        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
        {
            double pageX = left + (x + .5) * panelWidth / w;
            double pageY = top + (y + .5) * panelHeight / h;
            var index = (y * w + x) * 4;
            for (int c = 0; c < 3; c++)
            {
                int sum = 0;
                for (int ky = -2; ky <= 2; ky++)
                for (int kx = -2; kx <= 2; kx++)
                {
                    var px = (pageX + kx * 16) / sourceWidth * sw - .5;
                    var py = (pageY + ky * 16) / sourceHeight * sh - .5;
                    sum += weights[kx + 2] * weights[ky + 2] * (int)Sample(px, py, c);
                }
                var page = sum / 256.0;
                var wash = .83 - (Math.Clamp(tintStrength, 0, 100) - 50) * .0025;
                // Compress the source smoothly into a readable range. Clamping
                // after a large mix previously turned many bright patches into
                // the same tone, hiding the detail that makes the blur visible.
                var frosted = dark ? 36 + page * (46d / 255) : 198 + page * (54d / 255);
                var upper = Math.Max(0, 1 - (y + .5) / h / .26);
                var cornerLight = upper * upper * (1 - (x + .5) / w);
                var color = tint[c] + (frosted - tint[c]) * wash + (dark ? 4 : 8) * cornerLight;
                pixels[index + c] = (byte)Math.Clamp(color, dark ? 35 : 194, dark ? 82 : 254);
            }
            pixels[index + 3] = 255;
        }
        return pixels;

        double Sample(double x, double y, int c)
        {
            if (x < -.5 || y < -.5 || x >= sw - .5 || y >= sh - .5) return tint[c];
            x = Math.Clamp(x, 0, sw - 1);
            y = Math.Clamp(y, 0, sh - 1);
            int px = (int)x, py = (int)y;
            int nx = Math.Min(px + 1, sw - 1), ny = Math.Min(py + 1, sh - 1);
            double fx = x - px, fy = y - py;
            double a = source[(py * sw + px) * 4 + c] * (1 - fx) + source[(py * sw + nx) * 4 + c] * fx;
            double b = source[(ny * sw + px) * 4 + c] * (1 - fx) + source[(ny * sw + nx) * 4 + c] * fx;
            return a * (1 - fy) + b * fy;
        }
    }
    internal static byte[] DrawOpticalRim(byte[] source, int sw, int sh, int w, int h, double pw, double ph,
        double left, double top, double vw, double vh, double radius, bool dark, bool addressMenu = false)
    {
        var bgra = new byte[w * h * 4];
        var glass = GlassSurface.PanelTone(dark);
        var tint = new[] { (int)glass.B, (int)glass.G, (int)glass.R };
        var hw = pw / 2;
        var hh = ph / 2;
        radius = Math.Clamp(radius, 0, Math.Min(hw, hh));
        double Sample(double x, double y, int c)
        {
            if (x < 0 || y < 0 || x >= sw || y >= sh) return tint[c];
            var ix = (int)x;
            var iy = (int)y;
            var nx = Math.Min(sw - 1, ix + 1);
            var ny = Math.Min(sh - 1, iy + 1);
            var fx = x - ix;
            var fy = y - iy;
            double At(int a, int b) => source[(b * sw + a) * 4 + c];
            return (At(ix, iy) * (1 - fx) + At(nx, iy) * fx) * (1 - fy) +
                   (At(ix, ny) * (1 - fx) + At(nx, ny) * fx) * fy;
        }
        for (var row = 0; row < h; row++)
        for (var col = 0; col < w; col++)
        {
            var x = (col + 0.5) * pw / w - hw;
            var y = (row + 0.5) * ph / h - hh;
            var qx = Math.Abs(x) - hw + radius;
            var qy = Math.Abs(y) - hh + radius;
            var ox = Math.Max(0, qx);
            var oy = Math.Max(0, qy);
            var length = Math.Sqrt(ox * ox + oy * oy);
            var depth = radius - length - Math.Min(0, Math.Max(qx, qy));
            var nx = Math.Sign(x) * (length > 0.001 ? ox / length : qx > qy ? 1 : 0);
            var ny = Math.Sign(y) * (length > 0.001 ? oy / length : qx > qy ? 0 : 1);
            var height = Math.Pow(Math.Clamp(depth / Math.Clamp(radius * 0.72, 8, 20), 0, 1), 0.34);
            var slope = 1 - Math.Sin(height * Math.PI / 2);
            var reflect = Math.Pow(1 - height, 3) * (0.09 - 0.045 * ny - 0.02 * nx);
            var ring = Math.Clamp(1 - Math.Abs(depth - 1) / 1.6, 0, 1) * 0.20 * (0.65 - 0.29 * ny - 0.14 * nx);
            var weight = addressMenu ? (dark ? 0.77 : 0.75) : dark ? 0.77 : 0.80;
            var i = (row * w + col) * 4;
            for (var c = 0; c < 3; c++)
            {
                var shift = slope * (17 + (c - 1) * 2.2);
                var sample = Sample((left + hw + x - nx * shift) * sw / vw,
                                    (top + hh + y - ny * shift) * sh / vh, c);
                var shade = sample * (1 - weight) + tint[c] * weight;
                var lit = shade + (255 - shade) * (reflect + ring);
                bgra[i + c] = (byte)Math.Clamp(lit, dark ? 0 : 200, dark ? 96 : 255);
            }
            bgra[i + 3] = 255;
        }
        return bgra;
    }
}
