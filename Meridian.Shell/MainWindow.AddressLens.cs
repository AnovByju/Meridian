using System.Numerics;
using System.Runtime.CompilerServices;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Windows.UI;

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

    private void SetAddressLensDepth(Border panel, bool enabled, bool dark)
    {
        if (!ReferenceEquals(panel, _opticalPopup?.Child)) return;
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
