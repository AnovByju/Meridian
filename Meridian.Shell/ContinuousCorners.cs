using System.Numerics;
using System.Runtime.CompilerServices;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Geometry;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;

namespace Meridian.Shell;

// Smooth tangent and curvature at the boundary between a flat edge and its corner.
// Only Meridian surfaces participate. Native window framing, intentional pills/circles
// and WebView content retain their existing geometry.
internal static class ContinuousCorners
{
    private static readonly ConditionalWeakTable<Border, Entry> Entries = new();
    private static readonly Lazy<Windows.UI.ViewManagement.AccessibilitySettings> Accessibility =
        new(() => new Windows.UI.ViewManagement.AccessibilitySettings());
    private static readonly Lazy<Windows.UI.ViewManagement.UISettings> SystemUi =
        new(() => new Windows.UI.ViewManagement.UISettings());
    private static bool _loggedFallback;

    internal static void Observe(FrameworkElement root)
    {
        if (root is WebView2) return;
        var stamp = long.MinValue / 2;
        void Scan()
        {
            var now = Environment.TickCount64;
            if (now - stamp < 100) return;
            stamp = now;
            Discover(root);
        }
        root.Loaded += (_, _) => Scan();
        root.LayoutUpdated += (_, _) => Scan();
        Scan();
    }

    private static void Discover(DependencyObject element)
    {
        if (element is WebView2) return;
        // Do not recolor native editable fields, focus chrome or system flyouts.
        if (element is Border border && border.CornerRadius.TopLeft >= 6)
            Attach(border);
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(element); i++)
            Discover(VisualTreeHelper.GetChild(element, i));
    }

    internal static void Attach(Border border)
    {
        Entries.GetValue(border, static b => new Entry(b)).Update();
    }

    internal static bool IsApplied(Border border) =>
        Entries.TryGetValue(border, out var entry) && entry.Applied;

    internal static bool Enabled
    {
        get
        {
            try { return !Accessibility.Value.HighContrast; }
            catch { return false; }
        }
    }

    private sealed class Entry
    {
        private readonly Border _border;
        private Microsoft.UI.Composition.CompositionClip? _clip;
        internal bool Applied => _clip is not null;
        private Microsoft.UI.Composition.CompositionPathGeometry? _geometry;
        private Microsoft.UI.Composition.CompositionClip? _nativeClip;
        private (double Width, double Height, CornerRadius Corners)? _previous;

        internal Entry(Border border)
        {
            _border = border;
            border.Loaded += Load;
            border.Unloaded += Unload;
            border.ActualThemeChanged += (_, _) => Update();
            border.SizeChanged += (_, _) => Update();
            border.RegisterPropertyChangedCallback(Border.CornerRadiusProperty, (_, _) => Update());
            if (border.IsLoaded) Load(border, new RoutedEventArgs());
        }

        private void Load(object sender, RoutedEventArgs args)
        {
            try { SystemUi.Value.ColorValuesChanged += SystemColorsChanged; }
            catch { }
            Update();
        }

        private void Unload(object sender, RoutedEventArgs args)
        {
            try { SystemUi.Value.ColorValuesChanged -= SystemColorsChanged; }
            catch { }
            Clear();
        }

        private void SystemColorsChanged(Windows.UI.ViewManagement.UISettings _, object __) =>
            _border.DispatcherQueue.TryEnqueue(Update);

        private void Clear()
        {
            if (_clip is null) return;
            var visual = ElementCompositionPreview.GetElementVisual(_border);
            if (visual.Clip == _clip) visual.Clip = _nativeClip;
            _nativeClip = null;
            _clip.Dispose();
            _clip = null;
            _geometry?.Dispose();
            _geometry = null;
            _previous = null;
        }

        internal void Update()
        {
            var popup = _border.Name == "SuggestionsContainer";
            var cr = popup ? new CornerRadius(18) : _border.CornerRadius;
            var w = (float)_border.ActualWidth;
            var h = (float)_border.ActualHeight;
            if ((!_border.IsLoaded && !popup) || Math.Min(w, h) < 10 || !Enabled ||
                Math.Min(Math.Min(cr.TopLeft, cr.TopRight), Math.Min(cr.BottomLeft, cr.BottomRight)) < 6 ||
                (!popup && Math.Max(Math.Max(cr.TopLeft, cr.TopRight), Math.Max(cr.BottomLeft, cr.BottomRight)) >= Math.Min(w, h) * 0.47))
            {
                Clear();
                return;
            }
            var signature = (_border.ActualWidth, _border.ActualHeight, cr);
            if (_previous.HasValue && _previous.Value.Equals(signature)) return;
            try
            {
                var visual = ElementCompositionPreview.GetElementVisual(_border);
                if (visual.Clip is not null && visual.Clip != _clip)
                {
                    if (!popup) return;
                    _nativeClip = visual.Clip;
                }
                using var builder = new CanvasPathBuilder(CanvasDevice.GetSharedDevice());
                float Curve(double radius) => Math.Min((float)radius * 1.28f, Math.Min(w, h) * 0.49f);
                var tl = Curve(cr.TopLeft);
                var tr = Curve(cr.TopRight);
                var br = Curve(cr.BottomRight);
                var bl = Curve(cr.BottomLeft);
                builder.BeginFigure(new Vector2(tl, 0));

                void Corner(Vector2 edge, Vector2 horizontal, Vector2 vertical, float span)
                {
                    Vector2 At(float x, float y) => edge + horizontal * (x * span) + vertical * (y * span);
                    // First three points lie on the incoming edge (zero curvature).
                    // The two cubic segments mirror at the diagonal for a smooth join.
                    builder.AddLine(At(-1, 0));
                    builder.AddCubicBezier(At(-0.71f, 0), At(-0.56f, 0), At(-0.28f, 0.28f));
                    builder.AddCubicBezier(At(0, 0.56f), At(0, 0.71f), At(0, 1));
                }

                Corner(new(w, 0), Vector2.UnitX, Vector2.UnitY, tr);
                Corner(new(w, h), Vector2.UnitY, -Vector2.UnitX, br);
                Corner(new(0, h), -Vector2.UnitX, -Vector2.UnitY, bl);
                Corner(Vector2.Zero, -Vector2.UnitY, Vector2.UnitX, tl);
                builder.EndFigure(CanvasFigureLoop.Closed);
                using var geometry = CanvasGeometry.CreatePath(builder);
                var comp = visual.Compositor;
                var path = comp.CreatePathGeometry(new Microsoft.UI.Composition.CompositionPath(geometry));
                var clip = comp.CreateGeometricClip(path);
                var old = _clip;
                visual.Clip = _clip = clip;
                old?.Dispose();
                _geometry?.Dispose();
                _geometry = path;
                _previous = signature;
            }
            catch (Exception ex)
            {
                if (!_loggedFallback)
                {
                    _loggedFallback = true;
                    Diagnostics.Log("WARN", $"Continuous corners kept native radii: {ex.GetType().Name}");
                }
            }
        }
    }
}
