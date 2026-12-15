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

    private void PresentTabPageSwipe(BrowserTab previous, BrowserTab selected)
    {
        if (!AllowsBrowserMotion() || _isFullScreen || IsTabOverviewOpen || _readerOverlay is not null ||
            selected.Engine.Surface is not UIElement { Visibility: Visibility.Visible } surface ||
            surface.XamlRoot is null || WebViewHost.ActualHeight < 100)
            return;
        var width = WebViewHost.ActualWidth;
        var start = GetTabPageSwipeStart(width, Tabs.IndexOf(previous), Tabs.IndexOf(selected));
        if (start == 0) return;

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
            animation.Duration = TimeSpan.FromMilliseconds(182);
            animation.StopBehavior = AnimationStopBehavior.SetToFinalValue;
            animation.InsertKeyFrame(0, baseline + new Vector3(start, 0, 0));
            animation.InsertKeyFrame(1, baseline, MotionTokens.ChromeEase(compositor));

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
