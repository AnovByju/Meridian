using System.Numerics;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;

namespace Meridian.Shell;

public sealed partial class MainWindow
{
    private UIElement? _tabPageSwipeSurface;
    private Vector3KeyFrameAnimation? _tabPageSwipeAnimation;
    private RectangleGeometry? _tabPageSwipeClip;
    private RectangleGeometry? _tabPageSwipeRestClip;
    private Vector3 _tabPageSwipeRestTranslation;
    private long _tabPageSwipeRevision;

    private static float GetTabPageSwipeStart(double width, int oldIndex, int newIndex)
    {
        // A page to the right travels right into its resting place. The reverse
        // transition travels left. Distance does not depend on skipped tab count.
        if (oldIndex < 0 || newIndex < 0 || oldIndex == newIndex || width < 100) return 0;
        return Math.Sign(oldIndex - newIndex) * (float)Math.Clamp(width * 0.12, 50, 128);
    }

    private static float GetHistoryPageSwipeStart(double width, HistorySwipeDirection direction)
    {
        if (!double.IsFinite(width) || width < 100) return 0;
        var distance = (float)Math.Clamp(width * 0.065, 30, 76);
        return direction switch
        {
            HistorySwipeDirection.Back => -distance,     // rightward gesture
            HistorySwipeDirection.Forward => distance,  // leftward gesture
            _ => 0
        };
    }

    private void PresentTabPageSwipe(BrowserTab previous, BrowserTab selected) =>
        PresentPageSlide(selected,
            GetTabPageSwipeStart(WebViewHost.ActualWidth, Tabs.IndexOf(previous), Tabs.IndexOf(selected)),
            historyGesture: false);

    private void PresentHistoryPageSwipe(BrowserTab selected, HistorySwipeDirection direction) =>
        PresentPageSlide(selected, GetHistoryPageSwipeStart(WebViewHost.ActualWidth, direction), historyGesture: true);

    private void PresentPageSlide(BrowserTab selected, float start, bool historyGesture)
    {
        if (start == 0 || !AllowsBrowserMotion() || _isFullScreen || IsTabOverviewOpen || _readerOverlay is not null ||
            !ReferenceEquals(ActiveTab, selected) ||
            selected.Engine.Surface is not UIElement { Visibility: Visibility.Visible } surface ||
            surface.XamlRoot is null || WebViewHost.ActualHeight < 100)
            return;
        var width = WebViewHost.ActualWidth;
        // A new swipe supersedes an older swipe or tab switch on the same renderer.
        StopTabPageSwipe();

        try
        {
            // Translate the live XAML WebView itself, not a screenshot or a cover.
            // It is already selected/visible, and WinUI keeps the transform in
            // its input path. The viewport remains stationary and clips overflow.
            var compositor = ElementCompositionPreview.GetElementVisual(WebViewHost).Compositor;
            var baseline = surface.Translation;
            var clip = new RectangleGeometry { Rect = new Rect(0, 0, width, WebViewHost.ActualHeight) };
            var animation = compositor.CreateVector3KeyFrameAnimation();
            animation.Target = nameof(UIElement.Translation);
            animation.Duration = TimeSpan.FromMilliseconds(historyGesture ? 220 : 182);
            animation.StopBehavior = AnimationStopBehavior.SetToFinalValue;
            animation.InsertKeyFrame(0, baseline + new Vector3(start, 0, 0));
            var ease = historyGesture
                ? compositor.CreateCubicBezierEasingFunction(new Vector2(0.42f, 0), new Vector2(0.58f, 1))
                : MotionTokens.ChromeEase(compositor);
            animation.InsertKeyFrame(1, baseline, ease);

            var revision = ++_tabPageSwipeRevision;
            _tabPageSwipeSurface = surface;
            _tabPageSwipeAnimation = animation;
            _tabPageSwipeRestTranslation = baseline;
            _tabPageSwipeRestClip = WebViewHost.Clip;
            _tabPageSwipeClip = clip;
            WebViewHost.Clip = clip;
            var batch = compositor.CreateScopedBatch(CompositionBatchTypes.Animation);
            batch.Completed += (_, _) => DispatcherQueue.TryEnqueue(() =>
            {
                if (_tabPageSwipeRevision == revision) StopTabPageSwipe();
            });
            surface.StartAnimation(animation);
            batch.End();
        }
        catch { StopTabPageSwipe(); }
    }

    private void StopTabPageSwipe()
    {
        ++_tabPageSwipeRevision;
        var surface = _tabPageSwipeSurface;
        var animation = _tabPageSwipeAnimation;
        var clip = _tabPageSwipeClip;
        _tabPageSwipeSurface = null;
        _tabPageSwipeAnimation = null;
        _tabPageSwipeClip = null;
        try
        {
            if (surface is not null && animation is not null)
            {
                surface.StopAnimation(animation);
                surface.Translation = _tabPageSwipeRestTranslation;
            }
        }
        catch { /* The old surface can already be detached. */ }
        try
        {
            if (clip is not null && ReferenceEquals(WebViewHost.Clip, clip))
                WebViewHost.Clip = _tabPageSwipeRestClip;
        }
        catch { /* The window can be shutting down. */ }
        _tabPageSwipeRestClip = null;
    }
}
