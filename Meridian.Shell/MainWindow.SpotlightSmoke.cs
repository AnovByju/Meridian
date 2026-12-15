using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Foundation;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace Meridian.Shell;

public sealed partial class MainWindow
{
    internal async Task<int> RunSpotlightSmokeAsync()
    {
        var log = Path.Combine(AppDataRoot, "spotlight-smoke.txt");
        var report = new List<string>();
        try
        {
            for (var i = 0; i < 60 && (ActiveTab is null || RootGrid.ActualWidth < 400); i++) await Task.Delay(50);
            await OpenTabAsync(StartPageUri);
            await Task.Delay(300);
            await RunRenderedSpotlightChecksAsync(report);
        }
        catch (Exception ex) { report.Add("FAIL: " + ex.Message); }
        await File.WriteAllLinesAsync(log, report);
        return report.Count == 5 && report.All(line => line.StartsWith("PASS:", StringComparison.Ordinal)) ? 0 : 1;
    }

    private async Task RunRenderedSpotlightChecksAsync(List<string> report)
    {
        var captures = new List<(byte[] Pixels, int Width, int Height)>();
        foreach (var target in new[] { (FrameworkElement)ToolbarTabGroup, NavPill, SidebarButton, AddressFieldBorder, TabStripContainer })
        {
            var bounds = PointerSpot.TargetForSmoke(target) ?? throw new InvalidOperationException("No spotlight target.");
            var layer = PointerSpot.LayerForSmoke(target) ?? throw new InvalidOperationException("No spotlight layer.");
            var edgeX = ReferenceEquals(target, TabStripContainer)
                ? FindTabSpot(TabStripContainer)?.TransformToVisual(bounds).TransformPoint(
                    new Point(FindTabSpot(TabStripContainer)!.ActualWidth + 2, 0)).X
                    ?? throw new InvalidOperationException("No realized tab boundary.")
                : 2.0;
            var at = new Point(edgeX, bounds.ActualHeight * 0.5);
            var nearSet = PointerSpot.SetForRenderSmoke(target, new Point(at.X, -4));
            var nearOpacity = layer.Opacity;
            var directSet = PointerSpot.SetForRenderSmoke(target, at);
            var frame = new RenderTargetBitmap();
            await frame.RenderAsync(layer);
            var pixels = (await frame.GetPixelsAsync()).ToArray();
            var toLayer = bounds.TransformToVisual(layer).TransformPoint(at);
            var seam = (int)Math.Round(toLayer.X * frame.PixelWidth / layer.ActualWidth);
            int MaxAtColumn(int col)
            {
                if (col < 0 || col >= frame.PixelWidth) return 0;
                var peak = 0;
                for (var row = 0; row < frame.PixelHeight; row++)
                    peak = Math.Max(peak, pixels[(row * frame.PixelWidth + col) * 4 + 3]);
                return peak;
            }
            var left = MaxAtColumn(seam - 10);
            var right = MaxAtColumn(seam + 10);
            var full = pixels.Where((_, i) => i % 4 == 3).Select(x => (int)x).DefaultIfEmpty().Max();
            try
            {
                var view = new RenderTargetBitmap();
                await view.RenderAsync(RootGrid);
                var slice = (await view.GetPixelsAsync()).ToArray();
                var top = Math.Min(view.PixelHeight, (int)Math.Ceiling(103 * view.PixelHeight / RootGrid.ActualHeight));
                captures.Add((slice, view.PixelWidth, top));
            }
            catch (Exception ex) { Diagnostics.Log("INFO", $"Spotlight screenshot not available: {ex.GetType().Name}"); }
            PointerSpot.ClearForRenderSmoke(target);
            var ok = nearSet && nearOpacity is > 0 and < 1 && directSet &&
                !ReferenceEquals(bounds, layer) && left >= 5 && right >= 5 && full >= PointerSpot.PeakAlpha * 0.53 && full <= PointerSpot.PeakAlpha && layer.Opacity == 0;
            report.Add($"{(ok ? "PASS" : "FAIL")}: {target.Name} alpha on both sides={left}/{right}, peak={full}, cleared={layer.Opacity == 0}");
        }
        if (captures.Count > 0)
        {
            var width = captures[0].Width;
            var matching = captures.Where(x => x.Width == width).ToArray();
            var height = matching.Sum(x => x.Height);
            var output = new byte[width * height * 4];
            var row = 0;
            foreach (var capture in matching)
            {
                System.Buffer.BlockCopy(capture.Pixels, 0, output, row * width * 4, capture.Height * width * 4);
                row += capture.Height;
            }
            using var stream = new InMemoryRandomAccessStream();
            var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
            encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied,
                (uint)width, (uint)height, 96, 96, output);
            await encoder.FlushAsync();
            stream.Seek(0);
            using var reader = new DataReader(stream.GetInputStreamAt(0));
            await reader.LoadAsync((uint)stream.Size);
            var bytes = new byte[(int)stream.Size];
            reader.ReadBytes(bytes);
            await File.WriteAllBytesAsync(Path.Combine(AppDataRoot, "Meridian spotlight check.png"), bytes);
        }
    }

    private static FrameworkElement? FindTabSpot(DependencyObject node)
    {
        if (node is FrameworkElement { Name: "TabSpotTarget" } target && target.ActualWidth > 30) return target;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
            if (FindTabSpot(VisualTreeHelper.GetChild(node, i)) is { } found) return found;
        return null;
    }
}
