using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Foundation;
using Windows.UI;
using Windows.UI.ViewManagement;

namespace Meridian.Shell;

internal sealed class PointerSpot
{
    private const double Proximity = 17;
    private static readonly bool RenderProbeOnly = Environment.GetCommandLineArgs().Contains("--spotlight-smoke", StringComparer.OrdinalIgnoreCase);
    private const int StampPixels = 72;
    internal const int PeakAlpha = 18;
    private const double EdgeFeather = 9;
    private static readonly Lazy<WriteableBitmap> DarkStamp = new(() => CreateStamp(true));
    private static readonly Lazy<WriteableBitmap> LightStamp = new(() => CreateStamp(false));
    private static readonly ConditionalWeakTable<FrameworkElement, SharedSpotlight> WindowSurfaces = new();
    private static readonly ConditionalWeakTable<Border, PointerSpot> Spots = new();
    private SharedSpotlight? _sharedSpot;

    // The input target only decides when to light up. Drawing is independent,
    // on a topmost input-transparent layer the size of the window, not the button.
    private sealed class SharedSpotlight(Border surface)
    {
        private readonly TranslateTransform _translation = new();
        private readonly RectangleGeometry _clip = new();
        private Image? _image;
        private PointerSpot? _owner;
        internal Border Layer => surface;

        internal void Draw(PointerSpot owner, Point point, double opacity, bool dark)
        {
            if (_image is null)
            {
                _image = new Image
                {
                    Width = StampPixels, Height = StampPixels, IsHitTestVisible = false,
                    HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
                    RenderTransform = _translation
                };
                surface.Child = _image;
                surface.Clip = _clip;
            }
            var width = surface.ActualWidth;
            var height = surface.ActualHeight;
            var bitmap = dark ? DarkStamp.Value : LightStamp.Value;
            if (!ReferenceEquals(bitmap, _image.Source)) _image.Source = bitmap;
            _clip.Rect = new Rect(0, 0, width, height);
            // Near the physical window frame, keep the entire circle in the
            // window rather than cutting its peak in half at the desktop edge.
            var radius = StampPixels * .5;
            _translation.X = Math.Clamp(point.X - radius, 0, Math.Max(0, width - StampPixels));
            _translation.Y = Math.Clamp(point.Y - radius, 0, Math.Max(0, height - StampPixels));
            _owner = owner;
            surface.Opacity = opacity;
        }

        internal void Clear(PointerSpot owner)
        {
            if (!ReferenceEquals(_owner, owner)) return;
            _owner = null;
            surface.Opacity = 0;
        }
    }

    internal static void RegisterWindowSurface(FrameworkElement root, Border surface) =>
        WindowSurfaces.GetValue(root, _ => new SharedSpotlight(surface));

    private SharedSpotlight? FindWindowSurface()
    {
        for (DependencyObject? node = _target; node is not null; node = VisualTreeHelper.GetParent(node))
            if (node is FrameworkElement element && WindowSurfaces.TryGetValue(element, out var shared)) return shared;
        return null;
    }
    private static readonly ConditionalWeakTable<FrameworkElement, PointerSpot> Targets = new();
    private static readonly Lazy<AccessibilitySettings> Accessibility = new(() => new AccessibilitySettings());
    private readonly FrameworkElement _target;
    private readonly Border _layer;
    private readonly Image _image = new()
    {
        Width = StampPixels, Height = StampPixels,
        HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
        IsHitTestVisible = false
    };
    private readonly TranslateTransform _offset = new();
    private readonly RectangleGeometry _clip = new();
    private WriteableBitmap? _feathered;
    private readonly byte[] _edgePixels = new byte[StampPixels * StampPixels * 4];
    private (int X, int Y, int W, int H, bool Dark)? _lastFeather;

    private ImageSource SpotlightImage(double x, double y, double width, double height, bool dark)
    {
        if (x >= EdgeFeather && y >= EdgeFeather &&
            x + StampPixels <= width - EdgeFeather && y + StampPixels <= height - EdgeFeather)
            return dark ? DarkStamp.Value : LightStamp.Value;

        // Stop the reflection before its viewport clips. The alpha mask is rounded
        // to a DIP and reused while stationary to avoid repainting the same pixels.
        var key = ((int)Math.Round(x), (int)Math.Round(y), Math.Max(1, (int)Math.Round(width)),
            Math.Max(1, (int)Math.Round(height)), dark);
        if (_lastFeather != key)
        {
            _lastFeather = key;
            _feathered ??= new WriteableBitmap(StampPixels, StampPixels);
            PaintStamp(_edgePixels, dark, key.Item1, key.Item2, key.Item3, key.Item4);
            WriteStamp(_feathered, _edgePixels);
        }
        return _feathered!;
    }

    internal static double EdgeGainForTest(double distance) =>
        Math.Pow(Math.Clamp(distance / EdgeFeather, 0, 1), 1.6);

    private static WriteableBitmap CreateStamp(bool dark)
    {
        var image = new WriteableBitmap(StampPixels, StampPixels);
        var bytes = new byte[StampPixels * StampPixels * 4];
        PaintStamp(bytes, dark);
        WriteStamp(image, bytes);
        return image;
    }

    private static void PaintStamp(byte[] bytes, bool dark, int xOffset = 0, int yOffset = 0,
        int width = 0, int height = 0)
    {
        for (var y = 0; y < StampPixels; y++)
        for (var x = 0; x < StampPixels; x++)
        {
            var dx = (x + 0.5 - StampPixels * 0.5) / (StampPixels * 0.5);
            var dy = (y + 0.5 - StampPixels * 0.5) / (StampPixels * 0.5);
            var distance = Math.Sqrt(dx * dx + dy * dy);
            var strength = Math.Pow(Math.Max(0, 1 - distance), 1.50);
            if (width > 0 && height > 0)
            {
                var px = x + xOffset;
                var py = y + yOffset;
                var edge = Math.Min(Math.Min(px, width - 1 - px), Math.Min(py, height - 1 - py));
                strength *= EdgeGainForTest(edge);
            }
            var alpha = (byte)Math.Round(PeakAlpha * strength);
            var neutral = (byte)(dark ? alpha : alpha * 30 / 255);
            var index = (y * StampPixels + x) * 4;
            bytes[index] = bytes[index + 1] = bytes[index + 2] = neutral;
            bytes[index + 3] = alpha;
        }
    }

    private static void WriteStamp(WriteableBitmap image, byte[] bytes)
    {
        using (var pixels = image.PixelBuffer.AsStream()) pixels.Write(bytes, 0, bytes.Length);
        image.Invalidate();
    }

    internal static Border? TargetForSmoke(FrameworkElement target) =>
        Targets.TryGetValue(target, out var spot) ? spot._layer : null;

    internal static Border? LayerForSmoke(FrameworkElement target) =>
        Targets.TryGetValue(target, out var spot) ? spot.FindWindowSurface()?.Layer ?? spot._layer : null;
    private readonly DispatcherTimer _watchdog = new() { Interval = TimeSpan.FromMilliseconds(35) };
    private POINT _last;
    private IntPtr _foreground, _surface;

    internal static void Attach(FrameworkElement target, Border layer)
    {
        var spot = Spots.GetValue(layer, _ => new PointerSpot(target, layer));
        Targets.Remove(target);
        Targets.Add(target, spot);
    }

    internal static void ClearPolled(ref PointerSpot? polled)
    {
        polled?.Clear();
        polled = null;
    }

    // Only the visible Meridian HWND physically under the pointer responds. This works
    // when Windows owns hit testing around the window's non-client toolbar.
    internal static void PollWindow(IntPtr hwnd, FrameworkElement root, ref PointerSpot? polled)
    {
        if (RenderProbeOnly) return;
        if (!GetCursorPos(out var cursor))
        { ClearPolled(ref polled); return; }
        var surface = WindowFromPoint(cursor);
        if (!OwnsWindow(hwnd, surface) || (GetKeyState(1) & 0x8000) != 0)
        { ClearPolled(ref polled); return; }
        var client = cursor;
        if (!ScreenToClient(hwnd, ref client) || root.XamlRoot is not { RasterizationScale: > 0 } xr)
        { ClearPolled(ref polled); return; }
        var p = new Point(client.X / xr.RasterizationScale, client.Y / xr.RasterizationScale);
        var target = FindWindowSpot(root, p) ?? FindNearSpot(root, p);
        if (target is null || (target._target is Control { IsEnabled: false }))
        { ClearPolled(ref polled); return; }
        try
        {
            if (!target.Show(root.TransformToVisual(target._layer).TransformPoint(p), allowProximity: true))
            { ClearPolled(ref polled); return; }
        }
        catch (InvalidOperationException) { ClearPolled(ref polled); return; }
        if (!ReferenceEquals(polled, target)) ClearPolled(ref polled);
        polled = target;
        target._last = cursor;
        target._foreground = GetForegroundWindow();
        target._surface = surface;
    }

    private static bool OwnsWindow(IntPtr hwnd, IntPtr candidate) =>
        candidate != IntPtr.Zero && (candidate == hwnd || GetAncestor(candidate, 2) == hwnd ||
            GetAncestor(candidate, 3) == hwnd);

    internal static bool SetForRenderSmoke(FrameworkElement target, Point location) =>
        Targets.TryGetValue(target, out var spot) && spot.Show(location, allowProximity: true);

    internal static void ClearForRenderSmoke(FrameworkElement target)
    {
        if (Targets.TryGetValue(target, out var spot)) spot.Clear();
    }

    private static PointerSpot? FindWindowSpot(FrameworkElement root, Point point)
    {
        if (point.X < 0 || point.Y < 0 || point.X >= root.ActualWidth || point.Y >= root.ActualHeight) return null;
        var hit = VisualTreeHelper.FindElementsInHostCoordinates(point, root).FirstOrDefault();
        for (DependencyObject? node = hit; node is not null; node = VisualTreeHelper.GetParent(node))
            if (node is FrameworkElement element && Targets.TryGetValue(element, out var spot)) return spot;
        return null;
    }

    private static PointerSpot? FindNearSpot(FrameworkElement root, Point point)
    {
        if (point.X < 0 || point.Y < 0 || point.X >= root.ActualWidth || point.Y >= root.ActualHeight) return null;
        var around = new Rect(point.X - Proximity, point.Y - Proximity, Proximity * 2, Proximity * 2);
        PointerSpot? nearest = null;
        var distance = Proximity;
        foreach (var hit in VisualTreeHelper.FindElementsInHostCoordinates(around, root))
        {
            for (DependencyObject? node = hit; node is not null; node = VisualTreeHelper.GetParent(node))
            {
                if (node is not FrameworkElement element || !Targets.TryGetValue(element, out var spot)) continue;
                if (element.Visibility != Visibility.Visible || element is Control { IsEnabled: false } ||
                    spot._layer.ActualWidth <= 0 || spot._layer.ActualHeight <= 0) break;
                Point relative;
                try { relative = root.TransformToVisual(spot._layer).TransformPoint(point); }
                catch (InvalidOperationException) { break; }
                var d = OutsideDistance(relative, spot._layer.ActualWidth, spot._layer.ActualHeight);
                if (d < distance) { distance = d; nearest = spot; }
                break;
            }
        }
        return nearest;
    }

    private static double OutsideDistance(Point point, double width, double height)
    {
        var x = point.X - Math.Clamp(point.X, 0, width);
        var y = point.Y - Math.Clamp(point.Y, 0, height);
        return Math.Sqrt(x * x + y * y);
    }

    internal static bool VerifyWindowHitForTest(FrameworkElement root, FrameworkElement target)
    {
        if (!Targets.TryGetValue(target, out var found)) return false;
        var p = target.TransformToVisual(root).TransformPoint(new Point(target.ActualWidth / 2, target.ActualHeight / 2));
        return ReferenceEquals(FindWindowSpot(root, p), found) &&
            FindWindowSpot(root, new Point(-1, -1)) is null;
    }

    private PointerSpot(FrameworkElement target, Border layer)
    {
        _target = target;
        _layer = layer;
        _image.RenderTransform = _offset;
        layer.Clip = _clip;
        layer.Child = _image;
        target.AddHandler(UIElement.PointerEnteredEvent, new PointerEventHandler(Follow), true);
        target.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler(Follow), true);
        target.PointerExited += (_, _) => Clear();
        target.PointerCanceled += (_, _) => Clear();
        target.PointerCaptureLost += (_, _) => Clear();
        target.Unloaded += (_, _) => Clear();
        target.ActualThemeChanged += (_, _) => Clear();
        target.RegisterPropertyChangedCallback(UIElement.VisibilityProperty, (_, _) => Clear());
        if (target is Control control) control.IsEnabledChanged += (_, _) => Clear();
        _watchdog.Tick += (_, _) =>
        {
            // WebView may take over before WinUI delivers PointerExited.
            if (GetCursorPos(out var cursor)) Check(cursor, GetForegroundWindow(), WindowFromPoint(cursor));
            else Clear();
        };
    }

    private void Follow(object sender, PointerRoutedEventArgs e)
    {
        if (RenderProbeOnly) return;
        if (e.Pointer.PointerDeviceType != PointerDeviceType.Mouse ||
            _target is Control { IsEnabled: false } || !GetCursorPos(out var cursor))
        { Clear(); return; }
        var point = e.GetCurrentPoint(_layer);
        if (point.Properties.IsLeftButtonPressed || !Show(point.Position)) { Clear(); return; }
        _last = cursor;
        _foreground = GetForegroundWindow();
        _surface = WindowFromPoint(cursor);
        _watchdog.Start();
    }

    private bool Show(Point p, bool allowProximity = false, bool useShared = true)
    {
        var w = _layer.ActualWidth;
        var h = _layer.ActualHeight;
        if (Accessibility.Value.HighContrast || w <= 0 || h <= 0 || !double.IsFinite(p.X + p.Y)) return false;
        var outside = OutsideDistance(p, w, h);
        if (outside > 0 && (!allowProximity || outside >= Proximity)) return false;
        var step = 1 - outside / Proximity;
        var opacity = step * step * (3 - 2 * step);
        if (useShared && FindWindowSurface() is { } shared &&
            shared.Layer.ActualWidth >= StampPixels && shared.Layer.ActualHeight >= StampPixels)
        {
            try
            {
                var location = _layer.TransformToVisual(shared.Layer).TransformPoint(p);
                if (double.IsFinite(location.X + location.Y))
                {
                    if (_sharedSpot is { } older && !ReferenceEquals(older, shared)) older.Clear(this);
                    _sharedSpot = shared;
                    _layer.Opacity = 0;
                    shared.Draw(this, location, opacity, _target.ActualTheme == ElementTheme.Dark);
                    return true;
                }
            }
            catch (InvalidOperationException) { /* A native popup may have its own root. */ }
        }
        _sharedSpot?.Clear(this);
        _sharedSpot = null;
        p = new Point(Math.Clamp(p.X, 0, w), Math.Clamp(p.Y, 0, h));
        _clip.Rect = new Rect(0, 0, w, h);
        var edgeY = p.Y <= h / 2 ? 0 : h;
        _offset.X = p.X - StampPixels * 0.5;
        _offset.Y = p.Y * 0.87 + edgeY * 0.13 - StampPixels * 0.5;
        var stamp = SpotlightImage(_offset.X, _offset.Y, w, h, _target.ActualTheme == ElementTheme.Dark);
        if (!ReferenceEquals(_image.Source, stamp)) _image.Source = stamp;
        _layer.Opacity = opacity;
        return true;
    }

    private void Check(POINT cursor, IntPtr foreground, IntPtr surface)
    {
        if (foreground != _foreground || surface != _surface || Math.Abs(cursor.X - _last.X) > 2 ||
            Math.Abs(cursor.Y - _last.Y) > 2 || _target.Visibility != Visibility.Visible) Clear();
    }

    private void Clear()
    {
        _watchdog.Stop();
        _layer.Opacity = 0;
        _sharedSpot?.Clear(this);
        _sharedSpot = null;
    }

    internal static bool VerifyForTest(Border layer)
    {
        if (!Spots.TryGetValue(layer, out var spot)) return false;
        if (Accessibility.Value.HighContrast) return !spot.Show(new Point(4, 4), useShared: false) && layer.Opacity == 0;
        try
        {
            var w = layer.ActualWidth;
            var h = layer.ActualHeight;
            if (!spot.Show(new Point(w * 0.20, h * 0.5), useShared: false) || layer.Opacity != 1) return false;
            var x = spot._offset.X;
            if (!spot.Show(new Point(w * 0.80, h * 0.5), useShared: false) || spot._offset.X <= x ||
                spot._image.Source is not WriteableBitmap { PixelWidth: StampPixels }) return false;
            spot._last = new POINT { X = 100, Y = 100 };
            spot._foreground = (IntPtr)1;
            spot._surface = (IntPtr)2;
            spot.Check(spot._last, (IntPtr)1, (IntPtr)2);
            if (layer.Opacity != 1) return false;
            spot.Check(new POINT { X = 140, Y = 100 }, (IntPtr)1, (IntPtr)3);
            if (layer.Opacity != 0 || spot.Show(new Point(-1, 5), useShared: false)) return false;
            return spot.Show(new Point(-4, h / 2), allowProximity: true, useShared: false) && layer.Opacity is > 0 and < 1 &&
                !spot.Show(new Point(-20, h / 2), allowProximity: true, useShared: false);
        }
        finally { spot.Clear(); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { internal int X; internal int Y; }
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorPos(out POINT point);
    [DllImport("user32.dll")]
    private static extern IntPtr WindowFromPoint(POINT point);
    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")]
    private static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);
    [DllImport("user32.dll")]
    private static extern short GetKeyState(int key);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ScreenToClient(IntPtr hwnd, ref POINT point);
}

public sealed class SpotlightHook : DependencyObject
{
    public static readonly DependencyProperty EnabledProperty = DependencyProperty.RegisterAttached(
        "Enabled", typeof(bool), typeof(SpotlightHook), new PropertyMetadata(false, OnEnabled));
    public static bool GetEnabled(DependencyObject obj) => (bool)obj.GetValue(EnabledProperty);
    public static void SetEnabled(DependencyObject obj, bool enabled) => obj.SetValue(EnabledProperty, enabled);
    private static void OnEnabled(DependencyObject obj, DependencyPropertyChangedEventArgs args)
    {
        if (obj is not Border layer || args.NewValue is not true) return;
        layer.Loaded += (_, _) =>
        {
            for (var node = VisualTreeHelper.GetParent(layer); node is not null; node = VisualTreeHelper.GetParent(node))
            {
                if (node is FrameworkElement { Name: "ToolbarTabGroup" or "TabStripContainer" or "NavPill" } group)
                {
                    if (layer.Name is "ToolbarTabGroupGlow" or "TabStripSpotGlow" or "NavPillGlow") PointerSpot.Attach(group, layer);
                    return; // The divider and both controls share a single uncut surface.
                }
                if (node is Microsoft.UI.Xaml.Controls.Primitives.ButtonBase button)
                {
                    for (var parent = VisualTreeHelper.GetParent(button); parent is not null; parent = VisualTreeHelper.GetParent(parent))
                        if (parent is FrameworkElement { Name: "ToolbarTabGroup" or "TabStripContainer" or "NavPill" }) return;
                }
                if (node is Microsoft.UI.Xaml.Controls.Primitives.ButtonBase ||
                    node is FrameworkElement { Name: "AddressSuggestionRow" or "TabSpotTarget" })
                {
                    PointerSpot.Attach((FrameworkElement)node, layer);
                    return;
                }
            }
        };
    }
}