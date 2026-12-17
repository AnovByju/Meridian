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
        if (!e.GetCurrentPoint(source).Properties.IsLeftButtonPressed) return;
        _tabHandoffPointerTab = tab;
        _tabHandoffPointerDeadline = Environment.TickCount64 + 380;
    }

    private void PresentTabPointerSelection(BrowserTab? previous)
    {
        var tab = _tabHandoffPointerTab;
        _tabHandoffPointerTab = null;
        if (previous is not null && tab is not null && ReferenceEquals(tab, ActiveTab) &&
            Environment.TickCount64 <= _tabHandoffPointerDeadline)
            PresentTabPageSwipe(previous, tab);
    }

    private void OnTabActionFeedbackLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is Microsoft.UI.Xaml.Controls.Primitives.ButtonBase button)
            MotionTokens.AttachGlassButtonFeedback(button, Store);
    }

    private void OnTabCloseMotionLoaded(object sender, RoutedEventArgs e)
    {
        OnTabActionFeedbackLoaded(sender, e);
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

    private enum TabHandoffKind { New, CloseActive, CloseBackground }

    private void PresentNewTabGlassRipple(Point origin)
    {
        try
        {
            var page = WebViewHost.TransformToVisual(TabHandoffLayer)
                .TransformBounds(new Rect(0, 0, WebViewHost.ActualWidth, WebViewHost.ActualHeight));
            var source = new Vector2((float)origin.X, (float)origin.Y);
            // A drop starts at +, rolls into the near edge, and unfolds into a
            // pair of thin refracted contours. No fill or snapshot hides the live page.
            var landing = new Vector2((float)Math.Clamp(origin.X, page.Left + 30, page.Right - 30),
                (float)page.Top + 20);
            var finalSize = new Vector2((float)Math.Min(page.Width - 32, 380), (float)Math.Min(page.Height * .44, 210));
            var finalCenter = new Vector2(
                Math.Clamp(landing.X, (float)page.Left + finalSize.X / 2 + 10, (float)page.Right - finalSize.X / 2 - 10),
                (float)page.Top + finalSize.Y / 2 + 12);
            var host = ElementCompositionPreview.GetElementVisual(TabHandoffLayer);
            var comp = host.Compositor;
            var visual = comp.CreateShapeVisual();
            visual.Size = new Vector2((float)TabHandoffLayer.ActualWidth, (float)TabHandoffLayer.ActualHeight);
            var dark = RootGrid.ActualTheme != ElementTheme.Light;
            var duration = MotionTokens.Extended(220);
            var ease = MotionTokens.ChromeEase(comp);
            var batch = comp.CreateScopedBatch(CompositionBatchTypes.Animation);
            for (var pass = 0; pass < 3; pass++)
            {
                var lag = pass * .075f;
                var geo = comp.CreateRoundedRectangleGeometry();
                var seed = new Vector2(16);
                var middle = new Vector2(39f + 12 * pass, 13f);
                var end = finalSize * (1 - .14f * pass);
                geo.Size = seed;
                geo.Offset = source - seed / 2;
                geo.CornerRadius = new Vector2(8);
                var contour = comp.CreateSpriteShape(geo);
                var ink = comp.CreateColorBrush(dark
                    ? Color.FromArgb(0, 161, 213, 255)
                    : Color.FromArgb(0, 10, 100, 210));
                contour.StrokeBrush = ink;
                contour.StrokeThickness = pass == 0 ? 1.4f : .8f;
                visual.Shapes.Add(contour);
                var path = comp.CreateVector2KeyFrameAnimation();
                var size = comp.CreateVector2KeyFrameAnimation();
                var corners = comp.CreateVector2KeyFrameAnimation();
                var tint = comp.CreateColorKeyFrameAnimation();
                path.Duration = size.Duration = corners.Duration = tint.Duration = duration;
                var peak = dark
                    ? Color.FromArgb((byte)(210 - 42 * pass), 161, 213, 255)
                    : Color.FromArgb((byte)(188 - 38 * pass), 10, 100, 210);
                path.InsertKeyFrame(0, geo.Offset);
                path.InsertKeyFrame(lag + .01f, geo.Offset);
                path.InsertKeyFrame(lag + .32f, landing - middle / 2, ease);
                path.InsertKeyFrame(1, finalCenter - end / 2, ease);
                size.InsertKeyFrame(0, seed);
                size.InsertKeyFrame(lag + .01f, seed);
                size.InsertKeyFrame(lag + .32f, middle, ease);
                size.InsertKeyFrame(1, end, ease);
                corners.InsertKeyFrame(0, new Vector2(8));
                corners.InsertKeyFrame(.47f + lag, new Vector2(8));
                corners.InsertKeyFrame(1, new Vector2(22), ease);
                tint.InsertKeyFrame(0, ink.Color);
                tint.InsertKeyFrame(lag + .01f, ink.Color);
                tint.InsertKeyFrame(lag + .19f, peak, ease);
                tint.InsertKeyFrame(1, Color.FromArgb(0, peak.R, peak.G, peak.B), ease);
                geo.StartAnimation("Size", size);
                geo.StartAnimation("Offset", path);
                geo.StartAnimation("CornerRadius", corners);
                ink.StartAnimation("Color", tint);
            }
            batch.Completed += (_, _) => DispatcherQueue.TryEnqueue(() =>
            {
                if (ReferenceEquals(ElementCompositionPreview.GetElementChildVisual(TabHandoffLayer), visual))
                    StopTabHandoff();
            });
            ElementCompositionPreview.SetElementChildVisual(TabHandoffLayer, visual);
            batch.End();
        }
        catch { StopTabHandoff(); }
    }

    private void PresentTabHandoff(Point origin, TabHandoffKind kind)
    {
        if (!AllowsBrowserMotion() || _isFullScreen || IsTabOverviewOpen || _readerOverlay is not null ||
            TabHandoffLayer.XamlRoot is null || WebViewHost.ActualWidth < 100 || WebViewHost.ActualHeight < 100)
            return;
        if (kind == TabHandoffKind.New)
        {
            PresentNewTabGlassRipple(origin);
            return;
        }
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
            var duration = MotionTokens.Extended(longReveal ? 190 : 145);
            var from = kind == TabHandoffKind.CloseActive ? page : source;
            var to = kind switch
            {
                TabHandoffKind.CloseActive => source,
                TabHandoffKind.CloseBackground => source + new Vector2(0, -5),
                _ => page
            };
            var fromSize = kind == TabHandoffKind.CloseActive ? new Vector2(58, 20) : longReveal ? new Vector2(7, 17) : new Vector2(24, 24);
            var toSize = close ? new Vector2(13, 13) : new Vector2(108, 20);
            var host = ElementCompositionPreview.GetElementVisual(TabHandoffLayer);
            var compositor = host.Compositor;
            var ease = close ? MotionTokens.ChromeExitEase(compositor) : MotionTokens.ChromeEase(compositor);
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

            // New tabs unfold as two short glass edges alongside the central
            // pill. Closing never draws these accents or covers the live page.
            var accents = new List<(CompositionRoundedRectangleGeometry Geometry, float Direction)>();
            if (longReveal)
            {
                foreach (var direction in new[] { -1f, 1f })
                {
                    var accent = compositor.CreateRoundedRectangleGeometry();
                    accent.CornerRadius = new Vector2(5);
                    accent.Size = new Vector2(7, 7);
                    accent.Offset = source - accent.Size / 2;
                    var edge = compositor.CreateSpriteShape(accent);
                    edge.FillBrush = compositor.CreateColorBrush(light
                        ? Color.FromArgb(73, 61, 112, 184) : Color.FromArgb(95, 169, 215, 255));
                    visual.Shapes.Add(edge);
                    accents.Add((accent, direction));
                }
            }

            var size = compositor.CreateVector2KeyFrameAnimation();
            size.Duration = duration;
            size.InsertKeyFrame(0, fromSize);
            if (longReveal)
            {
                size.InsertKeyFrame(.17f, new Vector2(26, 17), ease);
                size.InsertKeyFrame(.60f, new Vector2(81, 21), ease);
            }
            size.InsertKeyFrame(1, toSize, ease);
            var offset = compositor.CreateVector2KeyFrameAnimation();
            offset.Duration = duration;
            offset.InsertKeyFrame(0, geometry.Offset);
            if (longReveal)
            {
                offset.InsertKeyFrame(.17f, Vector2.Lerp(from, to, .20f) - new Vector2(13, 8.5f), ease);
                offset.InsertKeyFrame(.60f, Vector2.Lerp(from, to, .83f) - new Vector2(40.5f, 10.5f), ease);
            }
            offset.InsertKeyFrame(1, to - toSize / 2, ease);
            var opacity = compositor.CreateScalarKeyFrameAnimation();
            opacity.Duration = duration;
            opacity.InsertKeyFrame(0, 0.86f);
            opacity.InsertKeyFrame(0.43f, longReveal ? 0.76f : 0.54f, ease);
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
            foreach (var (accent, direction) in accents)
            {
                var accentOffset = compositor.CreateVector2KeyFrameAnimation();
                accentOffset.Duration = duration;
                accentOffset.InsertKeyFrame(0, accent.Offset);
                accentOffset.InsertKeyFrame(.46f, Vector2.Lerp(source, page, .85f) + new Vector2(direction * 47, -4), ease);
                accentOffset.InsertKeyFrame(1, page + new Vector2(direction * 65, 1), ease);
                accent.StartAnimation("Offset", accentOffset);
                var accentSize = compositor.CreateVector2KeyFrameAnimation();
                accentSize.Duration = duration;
                accentSize.InsertKeyFrame(0, accent.Size);
                accentSize.InsertKeyFrame(.48f, new Vector2(21, 3), ease);
                accentSize.InsertKeyFrame(1, new Vector2(7, 1), ease);
                accent.StartAnimation("Size", accentSize);
            }
            visual.StartAnimation("Opacity", opacity);
            batch.End();
        }
        catch { StopTabHandoff(); }
    }
}
