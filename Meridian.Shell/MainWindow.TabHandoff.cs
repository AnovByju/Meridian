using System.Numerics;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Windows.Foundation;
using Windows.UI;

namespace Meridian.Shell;

public sealed partial class MainWindow
{
    private BrowserTab? _tabHandoffPointerTab;
    private Point _tabHandoffPointerOrigin;
    private long _tabHandoffPointerDeadline;
    private FrameworkElement? _tabHandoffCloseButton;
    private long _tabHandoffCloseDeadline;

    private bool TryTabHandoffOrigin(FrameworkElement source, out Point point)
    {
        point = default;
        if (source.XamlRoot is null || source.ActualWidth <= 0 || source.ActualHeight <= 0) return false;
        try
        {
            point = source.TransformToVisual(TabHandoffLayer).TransformPoint(
                new Point(source.ActualWidth / 2, source.ActualHeight / 2));
            return double.IsFinite(point.X) && double.IsFinite(point.Y);
        }
        catch { return false; }
    }

    private void PrepareTabPointerSelection(FrameworkElement source, BrowserTab tab, PointerRoutedEventArgs e)
    {
        if (!e.GetCurrentPoint(source).Properties.IsLeftButtonPressed ||
            !TryTabHandoffOrigin(source, out var origin)) return;
        _tabHandoffPointerTab = tab;
        _tabHandoffPointerOrigin = origin;
        _tabHandoffPointerDeadline = Environment.TickCount64 + 380;
    }

    private void PresentTabPointerSelection()
    {
        var tab = _tabHandoffPointerTab;
        _tabHandoffPointerTab = null;
        if (tab is not null && ReferenceEquals(tab, ActiveTab) &&
            Environment.TickCount64 <= _tabHandoffPointerDeadline)
            PresentTabHandoff(_tabHandoffPointerOrigin, TabHandoffKind.Select);
    }

    private void OnTabCloseMotionLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement button) return;
        var handler = new PointerEventHandler(OnTabCloseMotionPointerPressed);
        button.RemoveHandler(UIElement.PointerPressedEvent, handler);
        button.AddHandler(UIElement.PointerPressedEvent, handler, handledEventsToo: true);
    }

    private void OnTabCloseMotionPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (sender is FrameworkElement button && e.GetCurrentPoint(button).Properties.IsLeftButtonPressed)
        {
            _tabHandoffCloseButton = button;
            _tabHandoffCloseDeadline = Environment.TickCount64 + 600;
        }
    }

    private void PresentTabPointerClose(FrameworkElement source, BrowserTab tab, bool middleButton = false)
    {
        var pointerClose = middleButton || (ReferenceEquals(source, _tabHandoffCloseButton) &&
            Environment.TickCount64 <= _tabHandoffCloseDeadline);
        _tabHandoffCloseButton = null;
        _tabHandoffPointerTab = null;
        if (pointerClose && TryTabHandoffOrigin(source, out var origin))
            PresentTabHandoff(origin, ReferenceEquals(tab, ActiveTab) ? TabHandoffKind.CloseActive : TabHandoffKind.CloseBackground);
    }

    private void ClearTabHandoffPointers()
    {
        _tabHandoffPointerTab = null;
        _tabHandoffCloseButton = null;
    }

    private void StopTabHandoff()
    {
        try { ElementCompositionPreview.SetElementChildVisual(TabHandoffLayer, null); }
        catch { }
    }

    private enum TabHandoffKind { New, Select, CloseActive, CloseBackground }

    private void PresentTabHandoff(Point origin, TabHandoffKind kind)
    {
        if (!AllowsBrowserMotion() || _isFullScreen || IsTabOverviewOpen || _readerOverlay is not null ||
            TabHandoffLayer.XamlRoot is null || WebViewHost.ActualWidth < 100 || WebViewHost.ActualHeight < 100)
            return;
        try
        {
            var pageEdge = WebViewHost.TransformToVisual(TabHandoffLayer).TransformPoint(new Point(0, 0));
            // Begin at the actual pointer control, then reveal a light along the page's nearest
            // upper edge. The live WebView stays at full opacity, in place, and interactive.
            var page = new Vector2(
                (float)Math.Clamp(origin.X, pageEdge.X + 42, pageEdge.X + WebViewHost.ActualWidth - 42),
                (float)pageEdge.Y + 12);
            var source = new Vector2((float)origin.X, (float)origin.Y);
            var close = kind is TabHandoffKind.CloseActive or TabHandoffKind.CloseBackground;
            var longReveal = kind == TabHandoffKind.New;
            var duration = TimeSpan.FromMilliseconds(longReveal ? 190 : 145);
            var from = kind == TabHandoffKind.CloseActive ? page : source;
            var to = kind switch
            {
                TabHandoffKind.CloseActive => source,
                TabHandoffKind.CloseBackground => source + new Vector2(0, -5),
                _ => page
            };
            var fromSize = kind == TabHandoffKind.CloseActive ? new Vector2(58, 20) : new Vector2(24, 24);
            var toSize = close ? new Vector2(13, 13) : new Vector2(longReveal ? 82 : 59, 18);
            var host = ElementCompositionPreview.GetElementVisual(TabHandoffLayer);
            var compositor = host.Compositor;
            var ease = MotionTokens.ChromeEase(compositor);
            var visual = compositor.CreateShapeVisual();
            visual.Size = new Vector2((float)TabHandoffLayer.ActualWidth, (float)TabHandoffLayer.ActualHeight);
            var geometry = compositor.CreateRoundedRectangleGeometry();
            geometry.CornerRadius = new Vector2(9);
            geometry.Size = fromSize;
            geometry.Offset = from - fromSize / 2;
            var shape = compositor.CreateSpriteShape(geometry);
            var light = RootGrid.ActualTheme == ElementTheme.Light;
            shape.FillBrush = compositor.CreateColorBrush(light
                ? Color.FromArgb(42, 81, 122, 188) : Color.FromArgb(47, 186, 218, 255));
            shape.StrokeBrush = compositor.CreateColorBrush(light
                ? Color.FromArgb(111, 70, 105, 163) : Color.FromArgb(134, 205, 231, 255));
            shape.StrokeThickness = 1;
            visual.Shapes.Add(shape);

            var size = compositor.CreateVector2KeyFrameAnimation();
            size.Duration = duration;
            size.InsertKeyFrame(0, fromSize);
            size.InsertKeyFrame(1, toSize, ease);
            var offset = compositor.CreateVector2KeyFrameAnimation();
            offset.Duration = duration;
            offset.InsertKeyFrame(0, geometry.Offset);
            offset.InsertKeyFrame(1, to - toSize / 2, ease);
            var opacity = compositor.CreateScalarKeyFrameAnimation();
            opacity.Duration = duration;
            opacity.InsertKeyFrame(0, 0.86f);
            opacity.InsertKeyFrame(0.43f, 0.54f);
            opacity.InsertKeyFrame(1, 0, ease);

            var batch = compositor.CreateScopedBatch(CompositionBatchTypes.Animation);
            batch.Completed += (_, _) => DispatcherQueue.TryEnqueue(() =>
            {
                try
                {
                    if (ReferenceEquals(ElementCompositionPreview.GetElementChildVisual(TabHandoffLayer), visual))
                        StopTabHandoff();
                }
                catch { }
            });
            ElementCompositionPreview.SetElementChildVisual(TabHandoffLayer, visual);
            geometry.StartAnimation("Size", size);
            geometry.StartAnimation("Offset", offset);
            visual.StartAnimation("Opacity", opacity);
            batch.End();
        }
        catch { StopTabHandoff(); }
    }
}
