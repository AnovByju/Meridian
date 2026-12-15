using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.UI;
using Windows.UI.ViewManagement;

namespace Meridian.Shell;

internal sealed class PointerSpot
{
    private static readonly ConditionalWeakTable<Border, PointerSpot> Spots = new();
    private static readonly Lazy<AccessibilitySettings> Accessibility = new(() => new AccessibilitySettings());
    private readonly FrameworkElement _target;
    private readonly Border _layer;
    private readonly RadialGradientBrush _brush = new();
    private readonly DispatcherTimer _watchdog = new() { Interval = TimeSpan.FromMilliseconds(35) };
    private POINT _last;
    private IntPtr _foreground, _surface;

    internal static void Attach(FrameworkElement target, Border layer) =>
        Spots.GetValue(layer, _ => new PointerSpot(target, layer));

    private PointerSpot(FrameworkElement target, Border layer)
    {
        _target = target;
        _layer = layer;
        _brush.GradientStops.Add(new GradientStop { Offset = 0 });
        _brush.GradientStops.Add(new GradientStop { Offset = 0.45 });
        _brush.GradientStops.Add(new GradientStop { Offset = 1, Color = Color.FromArgb(0, 255, 255, 255) });
        layer.Background = _brush;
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

    private bool Show(Point p)
    {
        var w = _layer.ActualWidth;
        var h = _layer.ActualHeight;
        if (Accessibility.Value.HighContrast || w <= 0 || h <= 0 || !double.IsFinite(p.X + p.Y) ||
            p.X < 0 || p.Y < 0 || p.X > w || p.Y > h) return false;
        var dark = _target.ActualTheme == ElementTheme.Dark;
        var radius = Math.Clamp(Math.Min(w, h) * 0.57, 9, 19);
        _brush.Center = _brush.GradientOrigin = new Point(p.X / w, p.Y / h);
        _brush.RadiusX = radius / w;
        _brush.RadiusY = radius / h;
        _brush.GradientStops[0].Color = dark ? Color.FromArgb(70, 255, 255, 255) : Color.FromArgb(43, 62, 62, 62);
        _brush.GradientStops[1].Color = dark ? Color.FromArgb(28, 255, 255, 255) : Color.FromArgb(16, 62, 62, 62);
        _layer.Opacity = 1;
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
    }

    internal static bool VerifyForTest(Border layer)
    {
        if (!Spots.TryGetValue(layer, out var spot)) return false;
        if (Accessibility.Value.HighContrast) return !spot.Show(new Point(4, 4)) && layer.Opacity == 0;
        try
        {
            var w = layer.ActualWidth;
            var h = layer.ActualHeight;
            if (!spot.Show(new Point(w * 0.20, h * 0.5)) || layer.Opacity != 1) return false;
            var x = spot._brush.Center.X;
            if (!spot.Show(new Point(w * 0.80, h * 0.5)) || spot._brush.Center.X <= x ||
                spot._brush.RadiusX * w > 19.1) return false;
            spot._last = new POINT { X = 100, Y = 100 };
            spot._foreground = (IntPtr)1;
            spot._surface = (IntPtr)2;
            spot.Check(spot._last, (IntPtr)1, (IntPtr)2);
            if (layer.Opacity != 1) return false;
            spot.Check(new POINT { X = 140, Y = 100 }, (IntPtr)1, (IntPtr)3);
            return layer.Opacity == 0 && !spot.Show(new Point(-1, 5));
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
                if (node is Microsoft.UI.Xaml.Controls.Primitives.ButtonBase ||
                    node is FrameworkElement { Name: "AddressSuggestionRow" })
                {
                    PointerSpot.Attach((FrameworkElement)node, layer);
                    return;
                }
            }
        };
    }
}