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
    private long _opticalSidebarRevision;

    private void DiscardOpticalBackdrop()
    {
        ++_opticalSidebarRevision;
        ClearSidebarOpticalFrame();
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
            // Retain the previous placement correction throughout the next
            // native opening; the measured position will absorb layout changes.
            if (popup.Child is Border panel)
            {
                ResetAddressResultsMotion(panel, animateExit: true);
                panel.Opacity = 0;
                ApplyAddressMenuMaterial(panel);
            }
        };
        if (popup.IsOpen) Open();
    }

    private void RefreshOpticalSidebar()
    {
        var ticket = ++_opticalSidebarRevision;
        if (!IsSidebarVisible) return;
        _ = SetOpticalGlassAsync(SidebarPanel, () => IsSidebarVisible && ticket == _opticalSidebarRevision);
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
                    if (_opticalPopup?.Child is Border { Background: PopupGaussianBrush { IsGaussianActive: true } } && AddressMenuIsAligned) return (sidebar, true, false);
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

    private async Task SetOpticalGlassAsync(Border panel, Func<bool> visible, bool addressMenu = false,
        Windows.UI.Color? downloadsTone = null)
    {
        var tab = ActiveTab;
        var uri = tab?.Engine.State.Uri;
        if (tab is null || uri is null || !OpticalGlassAllowed()) return;
        bool Current() => visible() && ActiveTab == tab && tab.Engine.State.Uri == uri;
        var locked = false;
        try
        {
            await Task.Delay(addressMenu ? 178 : 75);
            if (!Current() || !(locked = await _opticalCapture.WaitAsync(900))) return;
            if (!Current()) return;
            for (var attempt = 0; attempt < 8 && panel.ActualHeight < 8; attempt++)
            {
                await Task.Delay(45);
                if (!Current()) return;
            }
            var bounds = panel.TransformToVisual(WebViewHost).TransformPoint(new Point(0, 0));
            if (_sidebarDocked && ReferenceEquals(panel, SidebarPanel))
                bounds = new Point(0, 0); // Docked glass borrows nearby page colors, never sharp pixels.
            var pw = panel.ActualWidth;
            var ph = panel.ActualHeight;
            var vw = WebViewHost.ActualWidth;
            var vh = WebViewHost.ActualHeight;
            if (!double.IsFinite(bounds.X + bounds.Y) || Math.Min(Math.Min(pw, ph), Math.Min(vw, vh)) < 8 ||
                bounds.X >= vw || bounds.Y >= vh || bounds.X + pw <= 0 || bounds.Y + ph <= 0)
            {
                if (_isSelfTest) Diagnostics.Log("INFO", $"Optical glass empty bounds: {panel.Name} ({pw:F0}x{ph:F0}) at ({bounds.X:F0},{bounds.Y:F0}), host {vw:F0}x{vh:F0}.");
                return;
            }

            // Use the active WebView only. This frame stays in memory and is abandoned
            // if the panel closes or the tab navigates while capture is pending.
            var bytes = await tab.Engine.CapturePreviewAsync();
            if (!Current() || bytes.Length == 0)
            {
                if (_isSelfTest) Diagnostics.Log("INFO", $"Optical glass capture rejected: {panel.Name}, current={Current()}, nonempty={bytes.Length > 0}.");
                return;
            }
            using var data = new InMemoryRandomAccessStream();
            await data.WriteAsync(bytes.AsBuffer());
            data.Seek(0);
            var decoder = await BitmapDecoder.CreateAsync(data);
            if (decoder.PixelWidth == 0 || decoder.PixelHeight == 0) return;
            // These full panels should carry page color, not a second readable page.
            var backdropLimit = downloadsTone.HasValue ? 46.0 :
                ReferenceEquals(panel, SidebarPanel) || ReferenceEquals(panel, TabOverviewRefraction) ? 24.0 : 480.0;
            var scale = Math.Min(1, backdropLimit / Math.Max(decoder.PixelWidth, decoder.PixelHeight));
            var sw = (uint)Math.Max(1, Math.Round(scale * decoder.PixelWidth));
            var sh = (uint)Math.Max(1, Math.Round(scale * decoder.PixelHeight));
            var decoded = await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore,
                new BitmapTransform { ScaledWidth = sw, ScaledHeight = sh, InterpolationMode = BitmapInterpolationMode.Fant },
                ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage);
            if (!Current()) return;

            var dark = panel.ActualTheme == ElementTheme.Dark;
            var source = decoded.DetachPixelData();
            var ratio = Math.Min(1, (downloadsTone.HasValue ? 84 : 480) / Math.Max(pw, ph));
            var w = Math.Max(1, (int)Math.Round(pw * ratio));
            var h = Math.Max(1, (int)Math.Round(ph * ratio));
            var corner = panel.CornerRadius.TopLeft;
            var isSidebarFrame = ReferenceEquals(panel, SidebarPanel);
            var pixels = await Task.Run(() => isSidebarFrame
                ? DrawSidebarOpticalTint(source, w, h, pw, ph, corner, dark)
                : downloadsTone is { } tone
                    ? DrawDownloadsFrost(source, (int)sw, (int)sh, w, h, pw, ph, bounds.X, bounds.Y, vw, vh, tone, dark)
                    : DrawOpticalRim(source, (int)sw, (int)sh, w, h,
                        pw, ph, bounds.X, bounds.Y, vw, vh, corner, dark, addressMenu));
            if (!Current()) return;
            using var output = new InMemoryRandomAccessStream();
            var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, output);
            encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, (uint)w, (uint)h, 96, 96, pixels);
            await encoder.FlushAsync();
            output.Seek(0);
            var image = new BitmapImage();
            await image.SetSourceAsync(output);
            if (Current() && OpticalGlassAllowed() && dark == (panel.ActualTheme == ElementTheme.Dark) &&
                Math.Abs(panel.ActualWidth - pw) < 2 && Math.Abs(panel.ActualHeight - ph) < 2)
            {
                if (ReferenceEquals(panel, SidebarPanel)) PresentSidebarOpticalFrame(image);
                else panel.Background = new ImageBrush
                {
                    ImageSource = image,
                    Stretch = Stretch.Fill,
                    // Let a thin layer of the live page show through the frosted capture
                    // on Downloads only. Other surfaces retain their existing material.
                    Opacity = downloadsTone.HasValue ? .94 : 1
                };
            }
        }
        catch (Exception ex)
        {
            Diagnostics.Log("WARN", $"Optical glass kept acrylic fallback: {ex.GetType().Name}");
        }
        finally { if (locked) _opticalCapture.Release(); }
    }

    internal static byte[] DrawDownloadsFrost(byte[] source, int sw, int sh, int w, int h,
        double panelWidth, double panelHeight, double left, double top, double sourceWidth, double sourceHeight,
        Windows.UI.Color tone, bool dark)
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
                var wash = dark ? .60 : .64;
                var upper = Math.Max(0, 1 - (y + .5) / h / .26);
                var cornerLight = upper * upper * (1 - (x + .5) / w);
                // Cap the brightest dark swirls and the darkest light swirls for text contrast.
                var color = tint[c] + (page - tint[c]) * wash + (dark ? 11 : 15) * cornerLight;
                pixels[index + c] = (byte)Math.Clamp(color, dark ? 20 : 191, dark ? 84 : 254);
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
