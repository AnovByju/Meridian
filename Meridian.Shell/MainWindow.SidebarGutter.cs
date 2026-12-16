using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.UI;
using ShapePath = Microsoft.UI.Xaml.Shapes.Path;

namespace Meridian.Shell;

public sealed partial class MainWindow
{
    private ShapePath? _sidebarGutter;
    private (Rect Slot, Rect Pane, double Radius)? _sidebarGutterGeometry;

    private void RefreshSidebarGutter(Color? tint)
    {
        if (ChooseSidebarGutterTone(_sidebarDocked, _isHighContrast, ActiveTab?.Engine.State.Uri, tint) is not { } color)
        {
            if (_sidebarGutter is not null) _sidebarGutter.Visibility = Visibility.Collapsed;
            return;
        }

        var margin = SidebarPanel.Margin;
        double height = RootGrid.ActualHeight;
        double width = SidebarDockInset;
        var slot = new Rect(0, 0, width, height);
        var pane = new Rect(margin.Left, margin.Top, SidebarPanel.Width, Math.Max(0, height - margin.Top - margin.Bottom));
        if (pane.Width <= 0 || pane.Height <= 0 || pane.Right > slot.Right || pane.Bottom > slot.Bottom)
        {
            if (_sidebarGutter is not null) _sidebarGutter.Visibility = Visibility.Collapsed;
            return;
        }
        if (_sidebarGutter is null)
        {
            _sidebarGutter = new ShapePath
            {
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top,
                Stretch = Stretch.None,
                IsHitTestVisible = false
            };
            Grid.SetRowSpan(_sidebarGutter, RootGrid.RowDefinitions.Count);
            Canvas.SetZIndex(_sidebarGutter, -1);
            RootGrid.Children.Add(_sidebarGutter);
            RootGrid.SizeChanged += (_, _) => RefreshSidebarGutter(_chromePageTint);
        }

        var dimensions = (slot, pane, SidebarPanel.CornerRadius.TopLeft);
        if (_sidebarGutterGeometry != dimensions)
        {
            _sidebarGutterGeometry = dimensions;
            _sidebarGutter.Data = CreateSidebarGutterGeometry(slot, pane, dimensions.TopLeft);
        }
        if (_sidebarGutter.Fill is SolidColorBrush fill) fill.Color = color;
        else _sidebarGutter.Fill = new SolidColorBrush(color);
        _sidebarGutter.Visibility = Visibility.Visible;
    }

    internal static Color? ChooseSidebarGutterTone(bool docked, bool highContrast, Uri? uri, Color? tint) =>
        docked && !highContrast && uri is { IsAbsoluteUri: true, Scheme: "http" or "https" } ? tint : null;

    internal static GeometryGroup CreateSidebarGutterGeometry(Rect slot, Rect pane, double radius)
    {
        var gutter = new GeometryGroup { FillRule = FillRule.EvenOdd };
        gutter.Children.Add(new RectangleGeometry { Rect = slot });
        radius = Math.Clamp(radius, 0, Math.Min(pane.Width, pane.Height) / 2);
        if (radius == 0)
        {
            gutter.Children.Add(new RectangleGeometry { Rect = pane });
            return gutter;
        }

        var figure = new PathFigure { StartPoint = new Point(pane.Left + radius, pane.Top), IsClosed = true };
        void Line(double x, double y) => figure.Segments.Add(new LineSegment { Point = new Point(x, y) });
        void Arc(double x, double y) => figure.Segments.Add(new ArcSegment
        {
            Point = new Point(x, y),
            Size = new Size(radius, radius),
            SweepDirection = SweepDirection.Clockwise
        });
        Line(pane.Right - radius, pane.Top);
        Arc(pane.Right, pane.Top + radius);
        Line(pane.Right, pane.Bottom - radius);
        Arc(pane.Right - radius, pane.Bottom);
        Line(pane.Left + radius, pane.Bottom);
        Arc(pane.Left, pane.Bottom - radius);
        Line(pane.Left, pane.Top + radius);
        Arc(pane.Left + radius, pane.Top);
        var cutout = new PathGeometry();
        cutout.Figures.Add(figure);
        gutter.Children.Add(cutout);
        return gutter;
    }
}
