using System.Globalization;
using System.Numerics;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text.RegularExpressions;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics.Imaging;

namespace Meridian.Shell;

public sealed partial class MainWindow
{
    private static string StartPageFrostFieldCss(bool dark) => dark
        ? "radial-gradient(ellipse at 12% 0%,#3b5367 0%,transparent 53%),radial-gradient(ellipse at 85% 100%,#283e48 0%,transparent 58%),linear-gradient(150deg,#272e39,#1e222c 68%,#242c35)"
        : "radial-gradient(ellipse at 14% 0%,#e0edf7 0%,transparent 53%),radial-gradient(ellipse at 88% 100%,#dcebe9 0%,transparent 58%),linear-gradient(150deg,#f8f9fc,#eef0f5 68%,#e8edf6)";

    private sealed record OverviewWallKey(string Css, string? Path, int Width, int Height);
    private OverviewWallKey? _overviewWallpaperPending;
    private (OverviewWallKey Key, ImageBrush Brush)? _overviewWallpaperCache;
    private readonly HashSet<FrameworkElement> _overviewShadowCards = new();

    private (string Css, string? Path) ResolveStartPageWallpaper(bool dark)
    {
        var enabled = Store.GetBoolSetting("startpage_bg_enabled", false);
        var id = Store.GetSetting("startpage_bg", "tahoe-dunes");
        var css = enabled ? GetBuiltInWallpaperCss(id) : StartPageFrostFieldCss(dark);
        var savedImage = enabled && id.StartsWith("custom-", StringComparison.Ordinal)
            ? StartPageManager.GetCustomBackgrounds(Store).FirstOrDefault(item => item.Id == id) : null;
        string? path = null;
        if (savedImage is not null)
        {
            try
            {
                var canonical = Path.GetFullPath(savedImage.FullPath);
                var root = Path.GetFullPath(ProfileBackgroundsRoot(_profileId));
                if (string.Equals(Path.GetDirectoryName(canonical), root, StringComparison.OrdinalIgnoreCase))
                    path = canonical;
            }
            catch (ArgumentException) { }
        }
        return (css, path);
    }

    private async void RequestOverviewWallpaper(bool dark)
    {
        if (!IsTabOverviewOpen || _isHighContrast) return;
        var (css, path) = ResolveStartPageWallpaper(dark);
        var ratio = Math.Clamp(Math.Max(100, RootGrid.ActualWidth - TabOverviewOverlay.Margin.Left) /
            Math.Max(100, RootGrid.ActualHeight - TitleBarGrid.ActualHeight), .55, 3.6);
        const int w = 320;
        var h = (int)Math.Round(w / ratio / 8) * 8;
        var key = new OverviewWallKey(css, path, w, h);
        if (_overviewWallpaperCache is { } cached && cached.Key == key)
        {
            _overviewWallpaperPending = null;
            if (!ReferenceEquals(TabOverviewWallpaper.Background, cached.Brush))
                TabOverviewWallpaper.Background = cached.Brush;
            return;
        }
        if (_overviewWallpaperPending == key) return;
        if (_overviewWallpaperCache is not { } previous || previous.Key.Css != css || previous.Key.Path != path)
            TabOverviewWallpaper.Background = null;
        _overviewWallpaperPending = key;
        try
        {
            var pixels = await Task.Run(async () =>
            {
                var raw = path is null ? RasterStartPageField(css, w, h) : await DecodeOverviewWallpaperAsync(path, w, h)
                    ?? RasterStartPageField(css, w, h);
                return GaussianOverviewWallpaper(raw, w, h, 6);
            });
            if (!ReferenceEquals(_overviewWallpaperPending, key) || _isHighContrast) return;
            var bitmap = new WriteableBitmap(w, h);
            using (var stream = bitmap.PixelBuffer.AsStream()) stream.Write(pixels, 0, pixels.Length);
            bitmap.Invalidate();
            var brush = new ImageBrush { ImageSource = bitmap, Stretch = Stretch.Fill };
            _overviewWallpaperCache = (key, brush);
            if (IsTabOverviewOpen) TabOverviewWallpaper.Background = brush;
        }
        catch (Exception ex)
        {
            Diagnostics.Log("INFO", $"Overview wallpaper kept its solid fallback ({ex.GetType().Name}).");
        }
        finally
        {
            if (ReferenceEquals(_overviewWallpaperPending, key)) _overviewWallpaperPending = null;
        }
    }

    private static async Task<byte[]?> DecodeOverviewWallpaperAsync(string path, int width, int height)
    {
        try
        {
            using var input = File.OpenRead(path);
            using var source = input.AsRandomAccessStream();
            var decoder = await BitmapDecoder.CreateAsync(source);
            double cover = Math.Max(width / (double)decoder.PixelWidth, height / (double)decoder.PixelHeight);
            var sw = (uint)Math.Max(width, Math.Ceiling(decoder.PixelWidth * cover));
            var sh = (uint)Math.Max(height, Math.Ceiling(decoder.PixelHeight * cover));
            if (sw > 8192 || sh > 8192) return null;
            var data = await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore,
                new BitmapTransform
                {
                    ScaledWidth = sw, ScaledHeight = sh, InterpolationMode = BitmapInterpolationMode.Fant,
                    Bounds = new BitmapBounds { X = (sw - (uint)width) / 2, Y = (sh - (uint)height) / 2,
                        Width = (uint)width, Height = (uint)height }
                }, ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.ColorManageToSRgb);
            return data.DetachPixelData();
        }
        catch { return null; }
    }

    // Only parse the built-in gradient recipes; no CSS or HTML from a website enters here.
    private static byte[] RasterStartPageField(string css, int w, int h)
    {
        static float N(string value) => float.Parse(value, CultureInfo.InvariantCulture);
        var layers = Regex.Matches(css, @"(radial|linear)-gradient\(([^)]*)\)")
            .Select(match =>
            {
                var items = match.Groups[2].Value.Split(',', StringSplitOptions.TrimEntries);
                var circle = items[0].StartsWith("circle", StringComparison.Ordinal);
                var coordinates = Regex.Matches(items[0], @"[0-9.]+").Select(m => N(m.Value)).ToArray();
                var radial = match.Groups[1].Value == "radial";
                var stops = items.Skip(1).Select((item, i) =>
                {
                    var split = item.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    var pos = split.Length == 2 ? N(split[1].TrimEnd('%')) / 100 : i == 0 ? 0 : 1;
                    var rgb = split[0] == "transparent" ? 0u : Convert.ToUInt32(split[0][1..], 16);
                    var alpha = split[0] == "transparent" ? 0 : 1;
                    return (Pos: pos, Color: new Vector4((rgb & 255) * alpha, ((rgb >> 8) & 255) * alpha,
                        ((rgb >> 16) & 255) * alpha, alpha));
                }).ToArray();
                var center = radial ? new Vector2(coordinates[0] / 100 * w, coordinates[1] / 100 * h) : new Vector2(w / 2f, h / 2f);
                var dx = Math.Max(center.X, w - center.X);
                var dy = Math.Max(center.Y, h - center.Y);
                var extent = circle ? new Vector2(MathF.Sqrt(dx * dx + dy * dy)) : new Vector2(dx, dy) * MathF.Sqrt(2);
                var angle = radial ? 0 : MathF.PI / 180 * coordinates[0];
                var slope = new Vector2(MathF.Sin(angle), -MathF.Cos(angle));
                var length = Math.Abs(slope.X) * w + Math.Abs(slope.Y) * h;
                return (Radial: radial, Center: center, Extent: extent, Slope: slope, Length: length, Stops: stops);
            }).Reverse().ToArray();
        var bytes = new byte[w * h * 4];
        for (var y = 0; y < h; y++)
        for (var x = 0; x < w; x++)
        {
            var value = new Vector3(30);
            foreach (var layer in layers)
            {
                var delta = new Vector2(x + .5f, y + .5f) - layer.Center;
                var position = layer.Radial ? (delta / layer.Extent).Length() :
                    .5f + Vector2.Dot(delta, layer.Slope) / layer.Length;
                var color = layer.Stops[^1].Color;
                for (var i = 1; i < layer.Stops.Length; i++)
                {
                    var end = layer.Stops[i];
                    if (position > end.Pos) continue;
                    var start = layer.Stops[i - 1];
                    color = Vector4.Lerp(start.Color, end.Color, Math.Clamp((position - start.Pos) / (end.Pos - start.Pos), 0, 1));
                    break;
                }
                value = value * (1 - color.W) + new Vector3(color.X, color.Y, color.Z);
            }
            var index = (y * w + x) * 4;
            bytes[index] = (byte)value.X;
            bytes[index + 1] = (byte)value.Y;
            bytes[index + 2] = (byte)value.Z;
            bytes[index + 3] = 255;
        }
        return bytes;
    }

    internal static byte[] GaussianOverviewWallpaper(byte[] source, int w, int h, int sigma)
    {
        var radius = 3 * sigma;
        var weights = Enumerable.Range(-radius, 2 * radius + 1)
            .Select(x => (float)Math.Exp(-x * x / (2.0 * sigma * sigma))).ToArray();
        var sum = weights.Sum();
        for (var i = 0; i < weights.Length; i++) weights[i] /= sum;
        var horizontal = new float[w * h * 3];
        var output = new byte[w * h * 4];
        for (var y = 0; y < h; y++)
        for (var x = 0; x < w; x++)
        for (var c = 0; c < 3; c++)
        {
            float value = 0;
            for (var k = -radius; k <= radius; k++)
                value += weights[k + radius] * source[(y * w + Math.Clamp(x + k, 0, w - 1)) * 4 + c];
            horizontal[(y * w + x) * 3 + c] = value;
        }
        for (var y = 0; y < h; y++)
        for (var x = 0; x < w; x++)
        {
            for (var c = 0; c < 3; c++)
            {
                float value = 0;
                for (var k = -radius; k <= radius; k++)
                    value += weights[k + radius] * horizontal[(Math.Clamp(y + k, 0, h - 1) * w + x) * 3 + c];
                output[(y * w + x) * 4 + c] = (byte)Math.Clamp(MathF.Round(value), 0, 255);
            }
            output[(y * w + x) * 4 + 3] = 255;
        }
        return output;
    }

    private void OnOverviewCardShadowLoaded(object sender, RoutedEventArgs args)
    {
        if (sender is not FrameworkElement card) return;
        if (_overviewShadowCards.Add(card)) card.Unloaded += OnOverviewShadowCardUnloaded;
        ApplyOverviewCardShadow(card);
    }

    private void OnOverviewShadowCardUnloaded(object sender, RoutedEventArgs args)
    {
        if (sender is not FrameworkElement card) return;
        card.Unloaded -= OnOverviewShadowCardUnloaded;
        _overviewShadowCards.Remove(card);
        card.Shadow = null;
        card.Translation = Vector3.Zero;
    }

    private void ApplyOverviewCardShadow(FrameworkElement card)
    {
        if (_isHighContrast)
        {
            card.Shadow = null;
            card.Translation = Vector3.Zero;
            return;
        }
        if (card.Shadow is ThemeShadow) return;
        var shadow = new ThemeShadow();
        shadow.Receivers.Add(TabOverviewWallpaper);
        card.Shadow = shadow;
        Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.SetIsTranslationEnabled(card, true);
        card.Translation = new Vector3(0, 0, 8);
    }
}
