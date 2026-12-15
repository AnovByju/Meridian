using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Windows.ApplicationModel.DataTransfer;

namespace Meridian.Shell;

public sealed partial class MainWindow
{
    // A URL alone is not permission to fetch something. If it belongs to an
    // already-loaded image in the current tab, use the page's own canvas rules
    // to read those pixels. Cross-origin images that disallow it stay blocked.
    private async Task<(VaultCapturedImage Image, Uri Page)?> ReadRenderedVaultImageAsync(DataPackageView data)
    {
        var tab = ActiveTab;
        if (tab?.Engine.State.Uri is not { Scheme: "http" or "https" } page) return null;

        Uri? candidate = null;
        if (data.Contains(StandardDataFormats.WebLink))
            candidate = await data.GetWebLinkAsync();
        if (candidate is null && data.Contains(StandardDataFormats.Html))
        {
            var html = await data.GetHtmlFormatAsync();
            if (html.Length <= 65536)
            {
                var image = Regex.Match(html, """<img\b[^>]*?\bsrc\s*=\s*["']([^"']+)["']""",
                    RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(80));
                if (image.Success) Uri.TryCreate(WebUtility.HtmlDecode(image.Groups[1].Value), UriKind.Absolute, out candidate);
            }
        }
        if (candidate is not { Scheme: "http" or "https" } || candidate.AbsoluteUri.Length > 4096 ||
            !ReferenceEquals(tab, ActiveTab) || tab.Engine.State.Uri != page) return null;

        var uri = JsonSerializer.Serialize(candidate.AbsoluteUri);
        var json = await tab.Engine.ExecuteScriptAsync("""
            (wanted => {
              try {
                const image = Array.from(document.images).find(x => x.complete &&
                  x.naturalWidth > 0 && (x.currentSrc === wanted || x.src === wanted));
                if (!image || image.naturalWidth * image.naturalHeight > 24000000) return null;
                const ratio = Math.min(1, 2048 / Math.max(image.naturalWidth, image.naturalHeight));
                const canvas = document.createElement('canvas');
                canvas.width = Math.max(1, Math.round(image.naturalWidth * ratio));
                canvas.height = Math.max(1, Math.round(image.naturalHeight * ratio));
                canvas.getContext('2d').drawImage(image, 0, 0, canvas.width, canvas.height);
                const png = canvas.toDataURL('image/png');
                return png.startsWith('data:image/png;base64,') && png.length <= 12000000 ? png.slice(22) : null;
              } catch { return null; }
            })
            """ + $"({uri})");
        if (json.Length > 12000010 || !ReferenceEquals(tab, ActiveTab) || tab.Engine.State.Uri != page) return null;
        var encoded = JsonSerializer.Deserialize<string?>(json);
        if (string.IsNullOrEmpty(encoded)) return null;
        var bytes = Convert.FromBase64String(encoded);
        var stem = Path.GetFileNameWithoutExtension(Uri.UnescapeDataString(candidate.AbsolutePath));
        var name = string.IsNullOrWhiteSpace(stem) ? "Vault image.png" : stem + ".png";
        return (new VaultCapturedImage(bytes, name), page);
    }
}
