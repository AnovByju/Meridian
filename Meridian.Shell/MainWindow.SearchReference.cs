using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.UI;

namespace Meridian.Shell;

public sealed partial class MainWindow
{
    private (BrowserTab Tab, Uri Uri, double X, double Y, double Width, double Height)? _addressPageFrost;
    private long _addressPageFrostSerial;
    private bool _addressPageFrostReady;
    private (BrowserTab Tab, Uri Uri, double Width, double Height, int Tint)? _searchBitmapSpec;
    private long _searchBitmapRevision;

    private bool HasCurrentSearchBitmap(Border panel) =>
        _searchBitmapSpec is { } spec && ReferenceEquals(spec.Tab, ActiveTab) &&
        spec.Tab.Engine.State.Uri == spec.Uri && panel.Background is ImageBrush;

    private async void QueueWebsiteSearchFrost(Border panel)
    {
        if (_isHighContrast || !OpticalGlassAllowed() || ActiveTab is not { } tab ||
            tab.Engine.State is not { IsLoading: false, Uri: { } uri } || IsOwnStartPageDocument(uri)) return;
        var spec = (tab, uri, Math.Round(panel.ActualWidth), Math.Round(panel.ActualHeight), _glassTintStrength);
        if (_searchBitmapSpec == spec) return;
        _searchBitmapSpec = spec;
        var revision = ++_searchBitmapRevision;
        await SetOpticalGlassAsync(panel, () => revision == _searchBitmapRevision &&
            _opticalPopup is { IsOpen: true, Child: Border child } && ReferenceEquals(panel, child));
        if (revision == _searchBitmapRevision && panel.Background is not ImageBrush) _searchBitmapSpec = null;
    }


    private bool AddressFrostDocumentIsCurrent() =>
        _addressPageFrost is { } current && ReferenceEquals(current.Tab, ActiveTab) &&
        current.Tab.Engine.State.Uri == current.Uri;

    private static LinearGradientBrush CreateSearchGlassOverStartPage(bool dark, int strength)
    {
        byte Alpha(int value) => (byte)Math.Clamp(value + (strength - 50) / 2, 118, 205);
        LinearGradientBrush material = new() { StartPoint = new Point(0, 0), EndPoint = new Point(1, .48) };
        material.GradientStops.Add(new GradientStop { Offset = 0, Color = dark
            ? Color.FromArgb(Alpha(151), 55, 57, 62) : Color.FromArgb(Alpha(193), 250, 251, 252) });
        material.GradientStops.Add(new GradientStop { Offset = .47, Color = dark
            ? Color.FromArgb(Alpha(135), 34, 37, 42) : Color.FromArgb(Alpha(181), 243, 245, 248) });
        material.GradientStops.Add(new GradientStop { Offset = 1, Color = dark
            ? Color.FromArgb(Alpha(162), 24, 26, 31) : Color.FromArgb(Alpha(200), 233, 235, 238) });
        return material;
    }

    internal static bool VerifySearchGlassHasLowBlueTintForTest() =>
        new[] { false, true }.All(dark =>
            CreateSearchGlassOverStartPage(dark, 50).GradientStops
                .Concat(CreateAddressEditorGlass(dark).GradientStops)
                .All(stop => stop.Color.B - stop.Color.R <= 9));

    private static LinearGradientBrush CreateAddressEditorGlass(bool dark)
    {
        var brush = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, .36) };
        brush.GradientStops.Add(new GradientStop { Offset = 0, Color = dark
            ? Color.FromArgb(232, 39, 43, 48) : Color.FromArgb(229, 239, 242, 246) });
        brush.GradientStops.Add(new GradientStop { Offset = 1, Color = dark
            ? Color.FromArgb(245, 28, 32, 37) : Color.FromArgb(239, 228, 232, 237) });
        return brush;
    }

    private void QueueStartPageSearchFrost(Border panel)
    {
        if (_isHighContrast || !OpticalGlassAllowed() ||
            ActiveTab is not { } tab || tab.Engine.State is not { IsLoading: false, Uri: { } uri } ||
            !IsOwnStartPageDocument(uri) || WebViewHost.ActualWidth < 1 || WebViewHost.ActualHeight < 1)
        {
            if (_addressPageFrost is not null) ClearStartPageSearchFrost();
            return;
        }
        var bounds = panel.TransformToVisual(WebViewHost)
            .TransformBounds(new Rect(0, 0, panel.ActualWidth, panel.ActualHeight));
        var request = (tab, uri, Math.Round(bounds.X / WebViewHost.ActualWidth, 4),
            Math.Round(bounds.Y / WebViewHost.ActualHeight, 4),
            Math.Round(bounds.Width / WebViewHost.ActualWidth, 4),
            Math.Round(bounds.Height / WebViewHost.ActualHeight, 4));
        if (_addressPageFrost == request) return;
        if (_addressPageFrost is { } previous && (!ReferenceEquals(previous.Tab, tab) || uri != previous.Uri))
            ClearStartPageSearchFrost();
        _addressPageFrost = request;
        _ = SetStartPageSearchFrostAsync(panel, request, ++_addressPageFrostSerial);
    }

    private async Task SetStartPageSearchFrostAsync(Border panel,
        (BrowserTab Tab, Uri Uri, double X, double Y, double Width, double Height) spec, long revision)
    {
        try
        {
            // This is a CSS filter in Meridian's own Start Page, not screenshot or WebView capture.
            // No code runs on other sites. The document guard also covers a navigation race.
            var script = """
                (() => {
                  if (location.href !== __URL__ || !document.getElementById('bgLayer')) return false;
                  const serial = __SERIAL__;
                  if ((window.meridianSearchFrostSerial || 0) > serial) return false;
                  window.meridianSearchFrostSerial = serial;
                  if (!CSS.supports('backdrop-filter', 'blur(16px)')) return false;
                  let layer = document.getElementById('meridian-search-live-frost');
                  if (!layer) {
                    layer = document.createElement('div');
                    layer.id = 'meridian-search-live-frost';
                    layer.setAttribute('aria-hidden','true');
                    layer.style.cssText = 'position:fixed;pointer-events:none;z-index:2147483000;border-radius:17px;backdrop-filter:blur(16px) saturate(135%);';
                    document.body.appendChild(layer);
                  }
                  const [x,y,w,h] = __RECT__;
                  layer.style.left = (100*x) + 'vw'; layer.style.top = (100*y) + 'vh';
                  layer.style.width = (100*w) + 'vw'; layer.style.height = (100*h) + 'vh';
                  return true;
                })()
                """
                .Replace("__URL__", JsonSerializer.Serialize(spec.Uri.AbsoluteUri), StringComparison.Ordinal)
                .Replace("__SERIAL__", JsonSerializer.Serialize(revision), StringComparison.Ordinal)
                .Replace("__RECT__", JsonSerializer.Serialize(new[] { spec.X, spec.Y, spec.Width, spec.Height }), StringComparison.Ordinal);
            var result = await spec.Tab.Engine.ExecuteScriptAsync(script);
            if (revision != _addressPageFrostSerial || !AddressFrostDocumentIsCurrent() ||
                _opticalPopup is not { IsOpen: true, Child: Border open } || !ReferenceEquals(open, panel)) return;
            var ready = result == "true";
            if (_addressPageFrostReady != ready)
            {
                _addressPageFrostReady = ready;
                ApplyAddressMenuMaterial(panel);
            }
        }
        catch { /* The normal single-panel glass remains available. */ }
    }

    private void ClearStartPageSearchFrost()
    {
        _searchBitmapSpec = null;
        ++_searchBitmapRevision;
        if (_addressPageFrost is not { } prior) return;
        _addressPageFrost = null;
        _addressPageFrostReady = false;
        var marker = JsonSerializer.Serialize(++_addressPageFrostSerial);
        _ = DropStartPageSearchFrostAsync(prior.Tab, prior.Uri, marker);
    }

    private static async Task DropStartPageSearchFrostAsync(BrowserTab tab, Uri uri, string marker)
    {
        try
        {
            if (tab.Engine.State.Uri != uri) return;
            await tab.Engine.ExecuteScriptAsync("""
                (() => {
                  if (location.href !== __URL__ || (window.meridianSearchFrostSerial || 0) > __SERIAL__) return;
                  window.meridianSearchFrostSerial = __SERIAL__;
                  document.getElementById('meridian-search-live-frost')?.remove();
                })()
                """.Replace("__URL__", JsonSerializer.Serialize(uri.AbsoluteUri), StringComparison.Ordinal)
                   .Replace("__SERIAL__", marker, StringComparison.Ordinal));
        }
        catch { /* The old Start Page may already have been disposed. */ }
    }
}
