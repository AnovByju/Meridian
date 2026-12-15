using System.Diagnostics;
using System.Text.Json;
using Meridian.Core.Engine;
using Meridian.Shell.Engine;
using Microsoft.UI;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;
using Windows.UI;

namespace Meridian.GlassSpikes;

internal enum ProbeMode { S1, S2 }

internal sealed class ProbeWindow : Window
{
    private readonly ProbeMode _mode;
    private readonly Grid _root = new();
    private bool _runStarted;

    internal ProbeWindow(ProbeMode mode)
    {
        _mode = mode;
        AppWindow.Resize(new SizeInt32(1920, 1080));
        Content = _root;
        Activated += async (_, _) => await RunAsync();
    }

    private async Task RunAsync()
    {
        if (_runStarted) return;
        _runStarted = true;
        if (_mode == ProbeMode.S1)
            await RunS1Async();
        else
            await RunS2Async();
        Close();
    }

    private async Task RunS1Async()
    {
        var webView = new WebView2();
        _root.Children.Add(webView);
        var solid = new Border
        {
            Height = 80,
            VerticalAlignment = VerticalAlignment.Top,
            Background = new SolidColorBrush(Color.FromArgb(102, 0, 255, 0)),
            IsHitTestVisible = false
        };
        var acrylic = new Border
        {
            Height = 80,
            Margin = new Thickness(0, 80, 0, 0),
            VerticalAlignment = VerticalAlignment.Top,
            Background = new AcrylicBrush
            {
                TintColor = Color.FromArgb(255, 246, 246, 248),
                TintOpacity = 0.35,
                TintLuminosityOpacity = 0.65,
                FallbackColor = Color.FromArgb(255, 246, 246, 248)
            },
            IsHitTestVisible = false
        };
        Canvas.SetZIndex(solid, 1);
        Canvas.SetZIndex(acrylic, 2);
        _root.Children.Add(solid);
        _root.Children.Add(acrylic);

        await webView.EnsureCoreWebView2Async();
        webView.Source = new Uri("data:text/html," + Uri.EscapeDataString(TestPageHtml));
        await Task.Delay(2500);

        var bitmap = Capture.Window(WinRT.Interop.WindowNative.GetWindowHandle(this));
        var solidStats = AnalyzeRegion(bitmap, 0, 0, bitmap.Width, 80);
        var acrylicStats = AnalyzeRegion(bitmap, 0, 80, bitmap.Width, 80);
        var pageStats = AnalyzeRegion(bitmap, 0, 160, bitmap.Width, 80);
        var patternRatio = pageStats.PatternStrength <= 0
            ? 0
            : acrylicStats.PatternStrength / pageStats.PatternStrength;

        var metrics = new
        {
            spike = "S1",
            xamlAboveWebView2 = solidStats.MeanDifference(pageStats) > 12,
            backdropSamplesWebView2 = patternRatio > 0.12,
            solidOverlayMeanDifference = solidStats.MeanDifference(pageStats),
            acrylicPatternStrength = acrylicStats.PatternStrength,
            pagePatternStrength = pageStats.PatternStrength,
            acrylicPagePatternRatio = patternRatio,
            captureWidth = bitmap.Width,
            captureHeight = bitmap.Height
        };
        WriteMetrics("S1", metrics);
    }

    private async Task RunS2Async()
    {
        var userData = Path.Combine(Path.GetTempPath(), "meridian-glass-s2");
        Directory.CreateDirectory(userData);
        var engine = new WebView2TabEngine();
        await engine.InitializeAsync(new TabEngineOptions(
            "glass-s2",
            ProfileKind.Persistent,
            userData));
        _root.Children.Add((UIElement)engine.Surface);

        await engine.NavigateAsync(new Uri("data:text/html," + Uri.EscapeDataString(TestPageHtml)));
        await Task.Delay(2500);

        var captureTimes = new List<double>();
        var captureSizes = new List<int>();
        var frameTimes = new List<double>();
        long lastRender = 0;
        void OnRendering(object? sender, object e)
        {
            var now = Stopwatch.GetTimestamp();
            if (lastRender != 0)
                frameTimes.Add((now - lastRender) * 1000.0 / Stopwatch.Frequency);
            lastRender = now;
        }
        CompositionTarget.Rendering += OnRendering;

        var process = Process.GetCurrentProcess();
        var cpuStart = process.TotalProcessorTime;
        var wall = Stopwatch.StartNew();
        for (var i = 0; i < 30; i++)
        {
            var capture = Stopwatch.StartNew();
            var bytes = await engine.CapturePreviewAsync();
            capture.Stop();
            captureTimes.Add(capture.Elapsed.TotalMilliseconds);
            captureSizes.Add(bytes.Length);
        }
        wall.Stop();
        var cpuDelta = process.TotalProcessorTime - cpuStart;
        CompositionTarget.Rendering -= OnRendering;

        var metrics = new
        {
            spike = "S2",
            captureCount = captureTimes.Count,
            captureLatencyAvgMs = Average(captureTimes),
            captureLatencyP95Ms = Percentile(captureTimes, .95),
            captureLatencyMaxMs = captureTimes.Max(),
            pngBytesAvg = captureSizes.Average(),
            cpuPercent = cpuDelta.TotalMilliseconds / wall.ElapsedMilliseconds * 100 / Environment.ProcessorCount,
            frameTimeAvgMs = Average(frameTimes),
            frameTimeP95Ms = Percentile(frameTimes, .95),
            frameCount = frameTimes.Count,
            gpuCostProxyFrameP95Ms = Percentile(frameTimes, .95)
        };
        WriteMetrics("S2", metrics);
        await engine.DisposeAsync();
    }

    private static void WriteMetrics(string spike, object metrics)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", $"glass-metrics-{spike.ToLowerInvariant()}.json");
        File.WriteAllText(path, JsonSerializer.Serialize(metrics, new JsonSerializerOptions { WriteIndented = true }));
    }

    private static double Average(List<double> values) =>
        values.Count == 0 ? 0 : values.Average();

    private static double Percentile(List<double> values, double percentile)
    {
        if (values.Count == 0) return 0;
        var sorted = values.OrderBy(v => v).ToArray();
        var index = Math.Clamp((int)Math.Ceiling(percentile * sorted.Length) - 1, 0, sorted.Length - 1);
        return sorted[index];
    }

    private static RegionStats AnalyzeRegion(CapturedBitmap bitmap, int x, int y, int width, int height)
    {
        var r = 0.0;
        var g = 0.0;
        var b = 0.0;
        var columnMeans = new double[width];
        for (var px = 0; px < width; px++)
        {
            var column = 0.0;
            for (var py = 0; py < height; py++)
            {
                var offset = ((y + py) * bitmap.Width + (x + px)) * 4;
                var blue = bitmap.Pixels[offset];
                var green = bitmap.Pixels[offset + 1];
                var red = bitmap.Pixels[offset + 2];
                r += red;
                g += green;
                b += blue;
                column += red + green + blue;
            }
            columnMeans[px] = column / height;
        }
        var count = width * height;
        var mean = (r + g + b) / (count * 3);
        var meanColumn = columnMeans.Average();
        var variance = columnMeans.Sum(v => Math.Pow(v - meanColumn, 2)) / columnMeans.Length;
        return new RegionStats(r / count, g / count, b / count, Math.Sqrt(variance), mean);
    }

    private sealed record RegionStats(double R, double G, double B, double PatternStrength, double Mean)
    {
        internal double MeanDifference(RegionStats other) =>
            Math.Abs(R - other.R) + Math.Abs(G - other.G) + Math.Abs(B - other.B);
    }

    private const string TestPageHtml = """
        <!doctype html><html><body style="margin:0;background:
        repeating-linear-gradient(90deg,#ff0000 0 80px,#0000ff 80px 160px);
        width:1920px;height:1080px"></body></html>
        """;
}
