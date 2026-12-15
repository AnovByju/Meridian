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
    private Brush? _sidebarGlassFallback;

    private void DiscardOpticalBackdrop()
    {
        ++_opticalSidebarRevision;
        if (SidebarPanel.Background is ImageBrush) SidebarPanel.Background = _sidebarGlassFallback;
        if (_opticalPopup?.IsOpen == true) AddressBar.IsSuggestionListOpen = false;
    }

    private readonly TranslateTransform _addressPopupAlignment = new();
    private long _addressPopupPositionRevision;

    private async void QueueAddressPopupPosition()
    {
        if (_opticalPopup is not { IsOpen: true, Child: Border panel }) return;
        var revision = ++_addressPopupPositionRevision;
        bool Current() => revision == _addressPopupPositionRevision && _opticalPopup?.IsOpen == true;
        try
        {
            if (RootGrid.ActualWidth < 20 || RootGrid.ActualHeight < 20 || AddressFieldBorder.ActualWidth < 20) return;
            var anchor = AddressFieldBorder.TransformToVisual(RootGrid).TransformPoint(new Point());
            var w = Math.Min(Math.Max(AddressFieldBorder.ActualWidth, 236), RootGrid.ActualWidth - 16);
            var wantedX = Math.Clamp(anchor.X + (AddressFieldBorder.ActualWidth - w) / 2,
                8, Math.Max(8, RootGrid.ActualWidth - w - 8));
            var wantedY = anchor.Y + AddressFieldBorder.ActualHeight + 5;
            panel.Width = w;
            panel.MaxHeight = Math.Max(40, RootGrid.ActualHeight - wantedY - 8);
            _addressPopupAlignment.X = _addressPopupAlignment.Y = 0;
            panel.RenderTransform = _addressPopupAlignment;
            // Let AutoSuggestBox finish its own native popup measurement first.
            // Measure the unshifted origin once, then apply an absolute correction.
            await Task.Delay(45);
            if (!Current()) return;
            ContinuousCorners.Attach(panel);
            var origin = panel.TransformToVisual(RootGrid).TransformPoint(new Point());
            var x = wantedX - origin.X;
            var y = wantedY - origin.Y;
            if (double.IsFinite(x + y))
            {
                _addressPopupAlignment.X = x;
                _addressPopupAlignment.Y = y;
            }
        }
        catch (InvalidOperationException) { /* Popup is between native layout passes. */ }
        catch (ArgumentException) { /* The window is being detached. */ }
    }

    internal string AddressPopupAlignmentDetailsForTest
    {
        get
        {
            if (_opticalPopup is not { IsOpen: true, Child: Border panel }) return "popup not open";
            var anchor = AddressFieldBorder.TransformToVisual(RootGrid).TransformPoint(new Point());
            var position = panel.TransformToVisual(RootGrid).TransformPoint(new Point());
            return $"root={RootGrid.ActualWidth:F1} field={anchor.X:F1},{anchor.Y:F1}/{AddressFieldBorder.ActualWidth:F1}x{AddressFieldBorder.ActualHeight:F1} panel={position.X:F1},{position.Y:F1}/{panel.ActualWidth:F1} offset={_addressPopupAlignment.X:F1},{_addressPopupAlignment.Y:F1} sidebarCorner={ContinuousCorners.IsApplied(SidebarPanel)} menuCorner={ContinuousCorners.IsApplied(panel)}";
        }
    }

    internal bool AddressPopupIsAlignedForTest
    {
        get
        {
            if (_opticalPopup is not { IsOpen: true, Child: Border panel }) return false;
            var anchor = AddressFieldBorder.TransformToVisual(RootGrid).TransformPoint(new Point());
            var location = panel.TransformToVisual(RootGrid).TransformPoint(new Point());
            return Math.Abs(location.Y - (anchor.Y + AddressFieldBorder.ActualHeight + 5)) <= 2 &&
                location.X >= 6 && location.X + panel.ActualWidth <= RootGrid.ActualWidth - 6 &&
                (panel.ActualWidth + 2 < AddressFieldBorder.ActualWidth ||
                 Math.Abs(location.X + panel.ActualWidth / 2 - anchor.X - AddressFieldBorder.ActualWidth / 2) <= 3 ||
                 Math.Abs(location.X - 8) <= 2 || Math.Abs(location.X + panel.ActualWidth - RootGrid.ActualWidth + 8) <= 2);
        }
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
            if (popup.IsOpen && !AddressPopupIsAlignedForTest) QueueAddressPopupPosition();
            return;
        }
        _opticalPopup = popup;
        if (popup.Child is Border sizedPanel)
        {
            sizedPanel.SizeChanged += (_, _) => QueueAddressPopupPosition();
            ContinuousCorners.Attach(sizedPanel);
        }
        RootGrid.SizeChanged += (_, _) => QueueAddressPopupPosition();
        AddressFieldBorder.SizeChanged += (_, _) => QueueAddressPopupPosition();
        long revision = 0;
        Brush? fallback = null;
        void Open()
        {
            if (popup.Child is not Border panel) return;
            fallback = panel.Background;
            QueueAddressPopupPosition();
            var ticket = ++revision;
            _ = SetOpticalGlassAsync(panel, () => popup.IsOpen && ticket == revision);
        }
        popup.Opened += (_, _) => Open();
        popup.Closed += (_, _) =>
        {
            if (popup.IsOpen)
            {
                QueueAddressPopupPosition();
                return;
            }
            ++revision;
            ++_addressPopupPositionRevision;
            _addressPopupAlignment.X = _addressPopupAlignment.Y = 0;
            if (popup.Child is Border { Background: ImageBrush } panel) panel.Background = fallback;
        };
        if (popup.IsOpen) Open();
    }

    private void RefreshOpticalSidebar()
    {
        var ticket = ++_opticalSidebarRevision;
        if (!IsSidebarVisible) return;
        if (SidebarPanel.Background is not ImageBrush) _sidebarGlassFallback = SidebarPanel.Background;
        _ = SetOpticalGlassAsync(SidebarPanel, () => IsSidebarVisible && ticket == _opticalSidebarRevision);
    }

    internal async Task<(bool Sidebar, bool Dropdown, bool Fallback, bool Aligned, bool Corners)> CheckOpticalSurfacesAsync()
    {
        var canSample = OpticalGlassAllowed();
        ToggleSidebar();
        try
        {
            for (var i = 0; i < 30 && SidebarPanel.Background is not ImageBrush; i++) await Task.Delay(60);
            var sidebar = SidebarPanel.Background is ImageBrush;
            var sidebarCorners = ContinuousCorners.IsApplied(SidebarPanel);
            ToggleSidebar();
            AddressBar.ItemsSource = GetAddressSuggestions("=2+2");
            try
            {
                AddressBar.IsSuggestionListOpen = true;
                for (var i = 0; i < 40; i++)
                {
                    ObserveOpticalPopup();
                    if (_opticalPopup?.Child is Border panel && AddressPopupIsAlignedForTest &&
                        (panel.Background is ImageBrush || !canSample))
                        return (sidebar, panel.Background is ImageBrush, !canSample, true,
                            !ContinuousCorners.Enabled || sidebarCorners && ContinuousCorners.IsApplied(panel));
                    await Task.Delay(60);
                }
                Diagnostics.Log("INFO", $"Address dropdown smoke: {AddressPopupAlignmentDetailsForTest}");
                return (sidebar, _opticalPopup?.Child is Border { Background: ImageBrush }, !canSample, AddressPopupIsAlignedForTest,
                    !ContinuousCorners.Enabled || sidebarCorners && _opticalPopup?.Child is Border popupPanel && ContinuousCorners.IsApplied(popupPanel));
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

    private async Task SetOpticalGlassAsync(Border panel, Func<bool> visible)
    {
        var tab = ActiveTab;
        var uri = tab?.Engine.State.Uri;
        if (tab is null || uri is null || !OpticalGlassAllowed()) return;
        bool Current() => visible() && ActiveTab == tab && tab.Engine.State.Uri == uri;
        var locked = false;
        try
        {
            await Task.Delay(75);
            if (!Current() || !(locked = await _opticalCapture.WaitAsync(900))) return;
            if (!Current()) return;
            for (var attempt = 0; attempt < 8 && panel.ActualHeight < 8; attempt++)
            {
                await Task.Delay(45);
                if (!Current()) return;
            }
            var bounds = panel.TransformToVisual(WebViewHost).TransformPoint(new Point(0, 0));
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
            var scale = Math.Min(1, 480.0 / Math.Max(decoder.PixelWidth, decoder.PixelHeight));
            var sw = (uint)Math.Max(1, Math.Round(scale * decoder.PixelWidth));
            var sh = (uint)Math.Max(1, Math.Round(scale * decoder.PixelHeight));
            var decoded = await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore,
                new BitmapTransform { ScaledWidth = sw, ScaledHeight = sh, InterpolationMode = BitmapInterpolationMode.Fant },
                ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage);
            if (!Current()) return;

            var dark = panel.ActualTheme == ElementTheme.Dark;
            var source = decoded.DetachPixelData();
            var ratio = Math.Min(1, 480 / Math.Max(pw, ph));
            var w = Math.Max(1, (int)Math.Round(pw * ratio));
            var h = Math.Max(1, (int)Math.Round(ph * ratio));
            var corner = panel.CornerRadius.TopLeft;
            var pixels = await Task.Run(() => DrawOpticalRim(source, (int)sw, (int)sh, w, h,
                pw, ph, bounds.X, bounds.Y, vw, vh, corner, dark));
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
                panel.Background = new ImageBrush { ImageSource = image, Stretch = Stretch.Fill };
        }
        catch (Exception ex)
        {
            Diagnostics.Log("WARN", $"Optical glass kept acrylic fallback: {ex.GetType().Name}");
        }
        finally { if (locked) _opticalCapture.Release(); }
    }

    internal static byte[] DrawOpticalRim(byte[] source, int sw, int sh, int w, int h, double pw, double ph,
        double left, double top, double vw, double vh, double radius, bool dark)
    {
        var bgra = new byte[w * h * 4];
        var tint = dark ? new[] { 40, 34, 28 } : new[] { 253, 249, 242 };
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
            // A clear flat center, curved near the edge. The normal drives both
            // color dispersion and the angle-dependent reflection.
            var bevel = Math.Clamp(radius * 0.83, 8, 23);
            var d = Math.Clamp(depth / bevel, 0, 1);
            var bend = (1 - d) * (1 - d);
            var normalSlope = bend * 2.5;
            var facing = 1 / Math.Sqrt(1 + normalSlope * normalSlope);
            var fresnel = 0.035 + 0.965 * Math.Pow(1 - facing, 4);
            var key = Math.Clamp(0.58 - ny * 0.37 - nx * 0.19, 0.13, 1);
            var ring = Math.Clamp(1 - Math.Abs(depth - 1.05) / 1.45, 0, 1);
            var reflect = fresnel * (0.22 + key * 0.27) + ring * (0.06 + key * 0.31);
            var weight = (dark ? 0.72 : 0.61) + (1 - bend) * (dark ? 0.02 : 0.01);
            var sampleBlur = 1.55 * (1 - bend);
            var i = (row * w + col) * 4;
            for (var c = 0; c < 3; c++)
            {
                var shift = bend * (19 + (c - 1) * 2.75);
                var sx = (left + hw + x - nx * shift) * sw / vw;
                var sy = (top + hh + y - ny * shift) * sh / vh;
                var clear = Sample(sx, sy, c);
                var softened = 0.52 * clear + 0.12 *
                    (Sample(sx - sampleBlur, sy, c) + Sample(sx + sampleBlur, sy, c) +
                     Sample(sx, sy - sampleBlur, c) + Sample(sx, sy + sampleBlur, c));
                var shade = softened * (1 - weight) + tint[c] * weight;
                var lit = shade + (255 - shade) * reflect;
                // Keep the underlying material legible with the native theme's
                // text even at a grazing edge over strongly contrasting sites.
                bgra[i + c] = (byte)Math.Clamp(lit, dark ? 0 : 147, dark ? 130 : 255);
            }
            bgra[i + 3] = 255;
        }
        return bgra;
    }
}
