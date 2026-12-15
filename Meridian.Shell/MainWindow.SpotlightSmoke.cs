using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Foundation;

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
        return report.Count == 3 && report.All(line => line.StartsWith("PASS:", StringComparison.Ordinal)) ? 0 : 1;
    }

    private async Task RunRenderedSpotlightChecksAsync(List<string> report)
    {
        foreach (var target in new[] { (FrameworkElement)ToolbarTabGroup, AddressFieldBorder,
            TabStripContainer })
        {
            var layer = PointerSpot.LayerForSmoke(target) ?? throw new InvalidOperationException("No spotlight layer.");
            async Task<int> RenderAlpha()
            {
                var bitmap = new RenderTargetBitmap();
                await bitmap.RenderAsync(layer);
                var pixels = (await bitmap.GetPixelsAsync()).ToArray();
                int alpha = 0;
                for (var i = 3; i < pixels.Length; i += 4) alpha = Math.Max(alpha, pixels[i]);
                return alpha;
            }
            var nearSet = PointerSpot.SetForRenderSmoke(target, new Point(layer.ActualWidth / 2, layer.ActualHeight + 4));
            var near = await RenderAlpha();
            var overSet = PointerSpot.SetForRenderSmoke(target, new Point(layer.ActualWidth * .62, layer.ActualHeight * .55));
            var over = await RenderAlpha();
            var crossesDivider = true;
            if (ReferenceEquals(target, ToolbarTabGroup) || ReferenceEquals(target, TabStripContainer))
            {
                var divide = ReferenceEquals(target, ToolbarTabGroup)
                    ? NewTabOverviewDivider.TransformToVisual(layer)
                        .TransformPoint(new Point(NewTabOverviewDivider.ActualWidth / 2, 0)).X
                    : FindTabSpot(TabStripContainer)?.TransformToVisual(layer)
                        .TransformPoint(new Point(FindTabSpot(TabStripContainer)!.ActualWidth + 2, 0)).X
                        ?? throw new InvalidOperationException("No realized tab boundary.");
                crossesDivider = PointerSpot.SetForRenderSmoke(target, new Point(divide, layer.ActualHeight / 2));
                var frame = new RenderTargetBitmap();
                await frame.RenderAsync(layer);
                var data = (await frame.GetPixelsAsync()).ToArray();
                var stride = frame.PixelWidth * 4;
                var seam = (int)Math.Round(divide * frame.PixelWidth / layer.ActualWidth);
                int MaxAtColumn(int column)
                {
                    if (column < 0 || column >= frame.PixelWidth) return 0;
                    var peak = 0;
                    for (var row = 0; row < frame.PixelHeight; row++)
                        peak = Math.Max(peak, data[row * stride + column * 4 + 3]);
                    return peak;
                }
                crossesDivider &= MaxAtColumn(seam - 4) >= 10 && MaxAtColumn(seam + 4) >= 10;
                int MaxAtRow(int row)
                {
                    var peak = 0;
                    for (var col = 0; col < frame.PixelWidth; col++)
                        peak = Math.Max(peak, data[row * stride + col * 4 + 3]);
                    return peak;
                }
                crossesDivider &= MaxAtRow(0) <= 3 && MaxAtRow(frame.PixelHeight - 1) <= 3;
            }
            PointerSpot.ClearForRenderSmoke(target);
            var ok = nearSet && overSet && near >= 3 && over >= 13 && over <= 26 &&
                crossesDivider && layer.Opacity == 0;
            report.Add($"{(ok ? "PASS" : "FAIL")}: {target.Name} rendered near alpha={near}, direct alpha={over}, cleared={layer.Opacity == 0}");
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
