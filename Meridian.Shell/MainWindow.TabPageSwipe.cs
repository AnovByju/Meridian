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
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _tabPageSwipeSettle;

    private static readonly Vector2 PageSwitchEaseStart = new(.28f, 0);
    private static readonly Vector2 PageSwitchEaseEnd = new(.22f, 1);
    private static readonly Vector2 HistorySwipeEaseStart = new(.39f, 0);
    private static readonly Vector2 HistorySwipeEaseEnd = new(.27f, 1);

    private static float GetTabPageSwipeStart(double width, int oldIndex, int newIndex)
    {
        // A tab to the right enters from the right and moves left into place.
        // A tab to the left enters from the left. History keeps its own direction.
        if (oldIndex < 0 || newIndex < 0 || oldIndex == newIndex || !double.IsFinite(width) || width < 100) return 0;
        return Math.Sign(newIndex - oldIndex) * (float)Math.Clamp(width * 0.095, 38, 105);
    }

    private static float GetHistoryPageSwipeStart(double width, HistorySwipeDirection direction)
    {
        if (!double.IsFinite(width) || width < 100) return 0;
        var distance = (float)Math.Clamp(width * 0.065, 30, 76);
        return direction switch
        {
            HistorySwipeDirection.Back => distance,      // incoming page enters from the right
            HistorySwipeDirection.Forward => -distance,  // incoming page enters from the left
            _ => 0
        };
    }

    private void PresentTabPageSwipe(BrowserTab previous, BrowserTab selected) =>
        PresentPageSlide(selected,
            GetTabPageSwipeStart(WebViewHost.ActualWidth, Tabs.IndexOf(previous), Tabs.IndexOf(selected)),
            historyGesture: false);

    private void PresentKeyboardPageSwipe(BrowserTab selected, int direction) =>
        PresentPageSlide(selected,
            GetTabPageSwipeStart(WebViewHost.ActualWidth, direction < 0 ? 1 : 0, direction < 0 ? 0 : 1),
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
            animation.Duration = TimeSpan.FromMilliseconds(historyGesture ? 214 : 188);
            animation.StopBehavior = AnimationStopBehavior.SetToFinalValue;
            animation.InsertKeyFrame(0, baseline + new Vector3(start, 0, 0));
            // Both curves begin and end at rest. History eases in a little
            // longer so a fling after lift-off does not fight the finger motion.
            var ease = compositor.CreateCubicBezierEasingFunction(
                historyGesture ? HistorySwipeEaseStart : PageSwitchEaseStart,
                historyGesture ? HistorySwipeEaseEnd : PageSwitchEaseEnd);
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

            // An occluded native surface can defer the compositor completion.
            // Drop the temporary clip on a deadline as well as on normal settle.
            var settle = DispatcherQueue.CreateTimer();
            settle.IsRepeating = false;
            settle.Interval = animation.Duration + TimeSpan.FromMilliseconds(90);
            settle.Tick += (_, _) =>
            {
                if (_tabPageSwipeRevision == revision) StopTabPageSwipe();
            };
            _tabPageSwipeSettle = settle;
            settle.Start();
        }
        catch { StopTabPageSwipe(); }
    }

    internal static bool VerifyPageSlideTimingForTest() =>
        PageSwitchEaseStart.Y == 0 && PageSwitchEaseEnd.Y == 1 &&
        HistorySwipeEaseStart.Y == 0 && HistorySwipeEaseEnd.Y == 1 &&
        HistorySwipeEaseStart.X > PageSwitchEaseStart.X &&
        GetTabPageSwipeStart(1200, 0, 1) > 0 && GetTabPageSwipeStart(1200, 1, 0) < 0 &&
        GetTabPageSwipeStart(double.NaN, 0, 1) == 0 &&
        GetHistoryPageSwipeStart(1200, HistorySwipeDirection.Back) > 0 &&
        GetHistoryPageSwipeStart(1200, HistorySwipeDirection.Forward) < 0 &&
        GetHistoryPageSwipeStart(0, HistorySwipeDirection.Back) == 0;

    private void StopTabPageSwipe()
    {
        ++_tabPageSwipeRevision;
        _tabPageSwipeSettle?.Stop();
        _tabPageSwipeSettle = null;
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
