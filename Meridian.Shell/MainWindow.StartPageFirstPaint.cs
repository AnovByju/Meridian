using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.UI;

namespace Meridian.Shell;

public sealed partial class MainWindow
{
    private Border? _startPagePaintCover;
    private BrowserTab? _startPagePaintTab;
    private BrowserTab? _startPagePaintOrigin;
    private long _startPagePaintRevision;

    private bool IsOwnStartPageDocument(Uri? uri) =>
        uri is { IsFile: true } && string.Equals(uri.LocalPath,
            Path.Combine(Store.RootDir, "startpage.html"), StringComparison.OrdinalIgnoreCase);

    private static Color? BuiltInStartPageColor(string id, bool dark)
    {
        uint color = id switch
        {
            "tahoe-dunes" => dark ? 0x9c8498u : 0xe6d3ec,
            "coastal-mist" => dark ? 0x8899a3u : 0xe0eff8,
            "alpine-glow" => dark ? 0xa08a9eu : 0xf2d8ed,
            "nordic-slate" => dark ? 0x28364du : 0x71819a,
            "forest-canopy" => dark ? 0x155347u : 0x68a69a,
            "aurora-arc" => dark ? 0x272555u : 0x756d9f,
            _ => 0u
        };
        return color == 0 ? null : Color.FromArgb(255, (byte)(color >> 16), (byte)(color >> 8), (byte)color);
    }

    private long BeginStartPageFirstPaint()
    {
        EndStartPageFirstPaint(_startPagePaintRevision);
        var revision = ++_startPagePaintRevision;
        var dark = CurrentTheme == ElementTheme.Dark;
        var enabled = Store.GetBoolSetting("startpage_bg_enabled", false);
        var id = Store.GetSetting("startpage_bg", "tahoe-dunes");
        var palette = enabled ? BuiltInStartPageColor(id, dark) : null;
        var baseColor = palette ?? (dark ? Color.FromArgb(255, 28, 28, 30) : Color.FromArgb(255, 245, 245, 247));
        var cover = new Border
        {
            IsHitTestVisible = false,
            Background = new SolidColorBrush(baseColor)
        };
        if (enabled && StartPageManager.GetCustomBackgrounds(Store).FirstOrDefault(item => item.Id == id) is { } custom &&
            File.Exists(custom.ThumbPath))
        {
            try
            {
                cover.Child = new Border { Background = new ImageBrush
                {
                    ImageSource = new BitmapImage(new Uri(custom.ThumbPath)), Stretch = Stretch.UniformToFill,
                    Opacity = dark ? 0.62 : 0.78
                }};
            }
            catch { /* Solid fallback already covers every pixel. */ }
        }

        _startPagePaintCover = cover;
        _startPagePaintOrigin = ActiveTab;
        WebViewHost.Children.Add(cover);
        if (_startPagePaintOrigin?.Engine.Surface is UIElement previous)
            previous.Visibility = Visibility.Collapsed;
        return revision;
    }

    private void SetStartPageFirstPaintTab(long revision, BrowserTab tab, Uri destination)
    {
        if (revision != _startPagePaintRevision || _startPagePaintCover is null) return;
        _startPagePaintTab = tab;
        _ = WaitForStartPageFirstPaintAsync(revision, tab, destination);
    }

    private void CheckStartPageFirstPaintSelection()
    {
        if (_startPagePaintCover is not null && !ReferenceEquals(ActiveTab, _startPagePaintTab))
            EndStartPageFirstPaint(_startPagePaintRevision);
    }

    private async Task WaitForStartPageFirstPaintAsync(long revision, BrowserTab tab, Uri destination)
    {
        var deadline = Environment.TickCount64 + 3250;
        try
        {
            if (tab.Engine is not Engine.WebView2TabEngine engine) return;
            // NavigationCompleted alone is not presented paint. Run the
            // probe only in this exact local Start Page, not on network pages.
            while (revision == _startPagePaintRevision && Environment.TickCount64 < deadline)
            {
                if (IsOwnStartPageDocument(tab.Engine.State.Uri) && !tab.Engine.State.IsLoading)
                {
                    var href = System.Text.Json.JsonSerializer.Serialize(destination.AbsoluteUri);
                    var request = System.Text.Json.JsonSerializer.Serialize(new
                    {
                        expression = "(async () => { if (location.href !== " + href +
                            " || !document.querySelector('.content')?.getClientRects().length) return false;" +
                            " await new Promise(resolve => requestAnimationFrame(() => requestAnimationFrame(resolve)));" +
                            " return location.href === " + href + "; })()",
                        awaitPromise = true,
                        returnByValue = true
                    });
                    var remaining = Math.Max(1, deadline - Environment.TickCount64);
                    using var reply = System.Text.Json.JsonDocument.Parse(
                        await engine.CallDevToolsProtocolAsync("Runtime.evaluate", request)
                            .WaitAsync(TimeSpan.FromMilliseconds(remaining)));
                    if (reply.RootElement.TryGetProperty("result", out var result) &&
                        result.TryGetProperty("value", out var painted) &&
                        painted.ValueKind == System.Text.Json.JsonValueKind.True)
                        return;
                }
                await Task.Delay(25);
            }
        }
        catch { /* Don't strand a failed/closed/occluded WebView behind a cover. */ }
        finally { EndStartPageFirstPaint(revision); }
    }

    private void EndStartPageFirstPaint(long revision)
    {
        if (revision != _startPagePaintRevision || _startPagePaintCover is not { } cover) return;
        ++_startPagePaintRevision;
        WebViewHost.Children.Remove(cover);
        if (_startPagePaintTab is null && ReferenceEquals(ActiveTab, _startPagePaintOrigin) &&
            _startPagePaintOrigin?.Engine.Surface is UIElement previous)
            previous.Visibility = Visibility.Visible;
        _startPagePaintCover = null;
        _startPagePaintTab = null;
        _startPagePaintOrigin = null;
    }
}
