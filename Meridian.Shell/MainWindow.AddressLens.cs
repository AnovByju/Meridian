using System.Numerics;
using System.Runtime.CompilerServices;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Windows.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.UI.ViewManagement;

namespace Meridian.Shell;

public sealed partial class MainWindow
{
    private readonly ConditionalWeakTable<Border, AddressLensEdge> _addressLensEdges = new();

    private sealed class AddressLensEdge(ShapeVisual visual, CompositionRoundedRectangleGeometry geometry,
        CompositionLinearGradientBrush light)
    {
        public ShapeVisual Visual { get; } = visual;
        public CompositionRoundedRectangleGeometry Geometry { get; } = geometry;
        public CompositionLinearGradientBrush Light { get; } = light;
        public bool? Dark { get; set; }
    }

    private void ApplyPopupRustGlass(Border panel, ElementTheme theme, bool highContrast = false, bool bevel = true, bool strongerBackdrop = false, bool pageFrostFirstPaint = false)
    {
        if (!pageFrostFirstPaint)
        {
            var binding = _tintPopupBindings.GetOrCreateValue(panel);
            binding.Theme = theme;
            binding.HighContrast = highContrast;
            binding.Bevel = bevel;
            binding.Stronger = strongerBackdrop;
        }
        panel.RequestedTheme = theme;
        var dark = theme == ElementTheme.Dark;
        try { highContrast |= new AccessibilitySettings().HighContrast; } catch { }
        var neutral = dark ? Color.FromArgb(255, 44, 45, 47) : Color.FromArgb(255, 244, 244, 245);
        if (highContrast || !OpticalGlassAllowed())
        {
            SetPopupLensDepth(panel, enabled: false, dark);
            var ui = highContrast ? new UISettings() : null;
            panel.Background = new SolidColorBrush(ui?.GetColorValue(UIColorType.Background) ?? neutral);
            panel.BorderBrush = new SolidColorBrush(ui?.GetColorValue(UIColorType.Foreground) ??
                (dark ? Color.FromArgb(255, 105, 106, 109) : Color.FromArgb(255, 157, 158, 160)));
            return;
        }

        if (pageFrostFirstPaint)
        {
            var first = UtilityDesktopAcrylicBackdrop.UtilityPopupNeutral(dark);
            if (panel.Background is not SolidColorBrush fill || fill.Color != first)
                panel.Background = new SolidColorBrush(first);
        }
        else if (panel.Background is not PopupGaussianBrush glass || !glass.FallbackColor.Equals(neutral) || glass.UseStrongerBackdrop != strongerBackdrop || glass.TintStrength != _glassTintStrength)
            panel.Background = new PopupGaussianBrush { FallbackColor = neutral, UseStrongerBackdrop = strongerBackdrop, TintStrength = _glassTintStrength };
        var rim = new LinearGradientBrush { StartPoint = new Point(.08, 0), EndPoint = new Point(.91, 1) };
        rim.GradientStops.Add(new GradientStop { Offset = 0, Color = Color.FromArgb(dark ? (byte)176 : (byte)247, 255, 255, 255) });
        rim.GradientStops.Add(new GradientStop { Offset = .28, Color = Color.FromArgb(dark ? (byte)91 : (byte)155, 228, 231, 235) });
        rim.GradientStops.Add(new GradientStop { Offset = .68, Color = Color.FromArgb(dark ? (byte)120 : (byte)112, 77, 78, 82) });
        rim.GradientStops.Add(new GradientStop { Offset = 1, Color = Color.FromArgb(dark ? (byte)133 : (byte)173, 232, 233, 235) });
        panel.BorderBrush = rim;
        SetPopupLensDepth(panel, bevel, dark);

        // Native Flyouts may not expose a child-visual host until Opening completes.
        if (bevel && panel.XamlRoot is null)
            _ = panel.DispatcherQueue.TryEnqueue(() =>
            {
                if (panel.XamlRoot is not null && panel.Background is PopupGaussianBrush current &&
                    current.FallbackColor.Equals(neutral))
                    SetPopupLensDepth(panel, enabled: true, dark);
            });
    }


    private void SetPopupLensDepth(Border panel, bool enabled, bool dark)
    {
        try
        {
            if (!enabled)
            {
                if (_addressLensEdges.TryGetValue(panel, out var prior) &&
                    ReferenceEquals(ElementCompositionPreview.GetElementChildVisual(panel), prior.Visual))
                    ElementCompositionPreview.SetElementChildVisual(panel, null);
                return;
            }

            var existing = ElementCompositionPreview.GetElementChildVisual(panel);
            var edge = _addressLensEdges.GetValue(panel, CreateAddressLensDepth);
            if (existing is not null && !ReferenceEquals(existing, edge.Visual)) return;
            if (edge.Dark != dark)
            {
                edge.Dark = dark;
                var comp = edge.Visual.Compositor;
                var stops = edge.Light.ColorStops;
                stops.Clear();
                stops.Add(comp.CreateColorGradientStop(0f, Color.FromArgb(dark ? (byte)132 : (byte)218, 255, 255, 255)));
                stops.Add(comp.CreateColorGradientStop(.29f, Color.FromArgb(dark ? (byte)37 : (byte)75, 252, 252, 253)));
                stops.Add(comp.CreateColorGradientStop(.65f, Color.FromArgb(dark ? (byte)42 : (byte)49, 48, 51, 55)));
                stops.Add(comp.CreateColorGradientStop(1f, Color.FromArgb(dark ? (byte)91 : (byte)159, 255, 255, 255)));
            }
            FitAddressLensDepth(panel, edge);
            if (existing is null)
                ElementCompositionPreview.SetElementChildVisual(panel, edge.Visual);
        }
        catch { /* Keep the readable single rim if a compositor target is not available. */ }
    }

    private static AddressLensEdge CreateAddressLensDepth(Border panel)
    {
        var comp = ElementCompositionPreview.GetElementVisual(panel).Compositor;
        var visual = comp.CreateShapeVisual();
        visual.IsHitTestVisible = false;
        var geometry = comp.CreateRoundedRectangleGeometry();
        var shape = comp.CreateSpriteShape(geometry);
        var light = comp.CreateLinearGradientBrush();
        light.StartPoint = new Vector2(.10f, 0);
        light.EndPoint = new Vector2(.88f, 1);
        shape.StrokeBrush = light;
        shape.StrokeThickness = .8f;
        visual.Shapes.Add(shape);
        var edge = new AddressLensEdge(visual, geometry, light);
        panel.SizeChanged += (_, _) => FitAddressLensDepth(panel, edge);
        return edge;
    }

    private static void FitAddressLensDepth(Border panel, AddressLensEdge edge)
    {
        const float inset = 2.1f;
        var size = new Vector2((float)panel.ActualWidth, (float)panel.ActualHeight);
        edge.Visual.Size = size;
        edge.Geometry.Offset = new Vector2(inset);
        edge.Geometry.Size = Vector2.Max(Vector2.Zero, size - new Vector2(inset * 2));
        edge.Geometry.CornerRadius = new Vector2(Math.Max(0, (float)panel.CornerRadius.TopLeft - inset));
    }
}
