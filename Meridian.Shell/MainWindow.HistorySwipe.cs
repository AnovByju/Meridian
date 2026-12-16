using System.Globalization;
using Meridian.Shell.Engine;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;

namespace Meridian.Shell;

public sealed partial class MainWindow
{
    private long _historySwipeRevision;

    private Action<HistorySwipeDirection>? PrepareHistorySwipe(int screenX, int screenY)
    {
        if (!_precisionHistorySwipeEnabled || IsTabOverviewOpen || _readerOverlay is not null || ActiveTab is not { Engine: WebView2TabEngine view } tab ||
            !view.CustomHistorySwipeReady || tab.Engine.State.IsLoading ||
            tab.Engine.State.Uri is not { } uri || !(uri.Scheme is "http" or "https" || IsStartPageUri(uri)) ||
            !(tab.Engine.State.CanGoBack || tab.Engine.State.CanGoForward) ||
            RootGrid.XamlRoot is not { RasterizationScale: > 0 } root)
            return null;

        var client = new PrecisionTouchpadOverview.NativePoint { X = screenX, Y = screenY };
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        if (!PrecisionTouchpadOverview.ScreenToClient(hwnd, ref client)) return null;
        var point = new Point(client.X / root.RasterizationScale, client.Y / root.RasterizationScale);
        bool Covers(FrameworkElement element) => element.Visibility == Visibility.Visible &&
            element.TransformToVisual(RootGrid).TransformBounds(
                new Rect(0, 0, element.ActualWidth, element.ActualHeight)).Contains(point);
        if (!Covers(WebViewHost) || Covers(TitleBarGrid) || Covers(TabStripContainer) || Covers(SidebarPanel) ||
            Covers(FindBar) || VisualTreeHelper.GetOpenPopupsForXamlRoot(root).Any(p => p.IsOpen && p.IsHitTestVisible))
            return null;

        var local = RootGrid.TransformToVisual(WebViewHost).TransformPoint(point);
        if (WebViewHost.ActualWidth < 5 || WebViewHost.ActualHeight < 5 ||
            !double.IsFinite(local.X + local.Y)) return null;
        var normalizedX = local.X / WebViewHost.ActualWidth;
        var normalizedY = local.Y / WebViewHost.ActualHeight;
        var document = view.CustomHistoryDocument;
        var generation = ++_historySwipeRevision;

        return direction => DispatcherQueue.TryEnqueue(() =>
        {
            _ = CommitHistorySwipeAsync(tab, view, direction, uri, document, generation, normalizedX, normalizedY);
        });
    }

    private async Task CommitHistorySwipeAsync(BrowserTab tab, WebView2TabEngine view, HistorySwipeDirection direction,
        Uri originalUri, long document, long generation, double normalizedX, double normalizedY)
    {
        var now = Environment.TickCount64;
        bool Current() => _precisionHistorySwipeEnabled && _precisionOverview?.CanUseHistorySwipeNow == true &&
            generation == _historySwipeRevision &&
            !IsTabOverviewOpen && _readerOverlay is null && ReferenceEquals(ActiveTab, tab) && view.CustomHistorySwipeReady &&
            document == view.CustomHistoryDocument && tab.Engine.State.Uri == originalUri && !tab.Engine.State.IsLoading &&
            (direction == HistorySwipeDirection.Back ? tab.Engine.State.CanGoBack : tab.Engine.State.CanGoForward);
        try
        {
            if (!Current() || !await CanNavigateWithHistorySwipeAsync(view, normalizedX, normalizedY).WaitAsync(TimeSpan.FromMilliseconds(350)) ||
                !Current() || Environment.TickCount64 - now > 350) return;

            // No synthetic input or wheel interception: the browser's normal
            // navigation methods still enforce the actual history availability.
            if (!NavigateHistoryWithMotion(tab, direction == HistorySwipeDirection.Forward)) return;
            PresentHistoryPageSwipe(tab, direction);
            Diagnostics.Log("INFO", $"Precision touchpad horizontal history swipe: {direction}");
        }
        catch { /* This is optional input feedback; never override native page scroll on failure. */ }
    }

    internal static async Task<bool> CanNavigateWithHistorySwipeAsync(WebView2TabEngine view, double x, double y)
    {
        if (x is < 0 or >= 1 || y is < 0 or >= 1 || !double.IsFinite(x + y)) return false;
        var normalizedX = x.ToString("R", CultureInfo.InvariantCulture);
        var normalizedY = y.ToString("R", CultureInfo.InvariantCulture);
        var script = $$"""
            (() => {
              if (document.visibilityState !== 'visible') return false;
              const x = innerWidth * {{normalizedX}}, y = innerHeight * {{normalizedY}};
              let target = document.elementFromPoint(x, y);
              if (!target) return false;
              for (let i = 0; i < 8 && target.shadowRoot; i++) {
                const child = target.shadowRoot.elementFromPoint(x, y);
                if (!child || child === target) break;
                target = child;
              }
              for (let node = target, hops = 0; node && hops < 128; hops++) {
                if (node.matches('iframe,frame,embed,object,canvas,input,textarea,select,[role="slider"]') ||
                    node.isContentEditable) return false;
                const style = getComputedStyle(node);
                if (style.overscrollBehaviorX === 'none' || style.overscrollBehaviorX === 'contain') return false;
                if (/^(auto|scroll|overlay)$/.test(style.overflowX) &&
                    node.scrollWidth > node.clientWidth + 2) return false;
                node = node.parentElement || node.getRootNode().host;
              }
              const layout = document.scrollingElement;
              return !!layout && layout.scrollWidth <= layout.clientWidth + 2;
            })()
            """;
        return string.Equals(await view.ExecuteScriptAsync(script), "true", StringComparison.Ordinal);
    }
}
