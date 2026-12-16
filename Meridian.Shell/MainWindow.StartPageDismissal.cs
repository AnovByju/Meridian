using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Meridian.Shell;

public sealed partial class MainWindow
{
    private const int StartPageItemLimit = 6;
    private const string DismissedSuggestionSetting = "startpage_dismissed_suggestions_v1";
    private const string DismissedClosedSetting = "startpage_dismissed_closed_v1";
    private static readonly byte[] StartPageDismissKey = RandomNumberGenerator.GetBytes(32);

    private static string SuggestionDismissId(string url) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(url)));

    private static string ClosedDismissId(Guid id) => id.ToString("N");

    private HashSet<string> ReadStartPageDismissals(string setting)
    {
        var json = Store.GetSetting(setting);
        if (json.Length is 0 or > 36_000) return new(StringComparer.Ordinal);
        try
        {
            return new HashSet<string>((JsonSerializer.Deserialize<string[]>(json) ?? [])
                .Where(x => x is not null && x.Length is 32 or 64 && x.All(Uri.IsHexDigit)).TakeLast(512),
                StringComparer.Ordinal);
        }
        catch (JsonException) { return new(StringComparer.Ordinal); }
    }

    private string StartPageDismissGrant(string kind, string id, string url) =>
        Convert.ToHexString(HMACSHA256.HashData(StartPageDismissKey,
            Encoding.UTF8.GetBytes($"{Store.RootDir}\n{kind}\n{id}\n{url}")));

    private void AppendStartPageDismissibleItem(StringBuilder html, string kind, string id, string url,
        string safeTitle, string itemMarkup)
    {
        html.Append("<div class='startpage-dismissible-item'>");
        html.Append(itemMarkup);
        if (!Store.SafeMode && url.Length is > 0 and <= 8192)
        {
            var encodedUrl = WebUtility.HtmlEncode(url);
            var label = kind == "suggestion" ? "Hide suggestion" : "Hide recently closed tab";
            html.Append($"<button type='button' class='startpage-dismiss-item' aria-label='{label}: {safeTitle}' title='{label}' data-dismiss-kind='{kind}' data-dismiss-id='{id}' data-dismiss-url='{encodedUrl}' data-dismiss-grant='{StartPageDismissGrant(kind, id, url)}'>&#215;</button>");
        }
        html.Append("</div>");
    }

    private void DismissStartPageItem(JsonElement message, BrowserTab tab)
    {
        // A similarly named local file or a normal web tab is not entitled to edit this user's Start Page.
        var source = tab.Engine.State.Uri;
        if (Store.SafeMode || source is null || !source.IsFile || source.IsUnc ||
            source.Query.Length != 0 || source.Fragment.Length != 0 ||
            !string.Equals(source.LocalPath, Path.Combine(Store.RootDir, "startpage.html"),
                StringComparison.OrdinalIgnoreCase)) return;

        if (!GetString("kind", 16, out var kind) || !GetString("id", 64, out var id) ||
            !GetString("url", 8192, out var url) || !GetString("grant", 64, out var grant)) return;
        var settingsKey = kind switch
        {
            "suggestion" => DismissedSuggestionSetting,
            "closed" => DismissedClosedSetting,
            _ => null
        };
        if (settingsKey is null || grant.Length != 64 || !grant.All(Uri.IsHexDigit) ||
            !CryptographicOperations.FixedTimeEquals(Convert.FromHexString(grant),
                Convert.FromHexString(StartPageDismissGrant(kind, id, url)))) return;

        // A grant is useful only for the exact still-existing item it was generated for.
        var present = kind == "suggestion"
            ? string.Equals(id, SuggestionDismissId(url), StringComparison.Ordinal) &&
                Store.GetFrequentlyVisited(int.MaxValue).Any(item => string.Equals(item.Url, url, StringComparison.Ordinal))
            : Guid.TryParseExact(id, "N", out var closeId) &&
                _closedTabs.Any(item => item.Id == closeId &&
                    string.Equals(item.Uri.AbsoluteUri, url, StringComparison.Ordinal));
        if (!present) return;

        var seen = ReadStartPageDismissals(settingsKey);
        if (seen.Contains(id)) return;
        Store.SetSetting(settingsKey, JsonSerializer.Serialize(seen.TakeLast(511).Append(id)));
        _ = StartPageUri; // Regenerate the saved document for Reload without resetting this page.

        bool GetString(string name, int max, out string value)
        {
            value = "";
            if (!message.TryGetProperty(name, out var property) || property.ValueKind != JsonValueKind.String) return false;
            value = property.GetString() ?? "";
            return value.Length > 0 && value.Length <= max;
        }
    }

    private const string StartPageDismissStyles = """
        .startpage-dismissible-item{min-width:0;position:relative}
        .startpage-dismissible-item .suggestion-card,.startpage-dismissible-item .recently-closed-pill{padding-right:36px}
        .startpage-dismiss-item{display:grid;place-items:center;position:absolute;right:7px;top:50%;transform:translateY(-50%);
            width:24px;height:24px;border-radius:50%;border:0;padding:0;background:transparent;color:inherit;
            opacity:0;font:600 17px/1 system-ui;cursor:pointer}
        .startpage-dismissible-item:hover .startpage-dismiss-item,.startpage-dismissible-item:focus-within .startpage-dismiss-item,
        .startpage-dismiss-item:focus-visible{opacity:1}
        .startpage-dismiss-item:hover{background:rgba(128,128,128,.27)}
        .startpage-dismiss-item:focus-visible{outline:2px solid currentColor;outline-offset:1px}
        @media(hover:none){.startpage-dismiss-item{opacity:.75}}
        """;

    private const string StartPageDismissScript = """
        <script>(() => {
          if (!window.chrome?.webview) return;
          document.addEventListener("click", event => {
            const button = event.target instanceof Element ? event.target.closest(".startpage-dismiss-item") : null;
            if (!button) return;
            const row = button.closest(".startpage-dismissible-item");
            const list = row?.parentElement;
            if (!list) return;
            event.preventDefault();
            event.stopPropagation();
            const { dismissKind: kind, dismissId: id, dismissUrl: url, dismissGrant: grant } = button.dataset;
            window.chrome.webview.postMessage(JSON.stringify({ type: "dismissStartPageItem", kind, id, url, grant }));
            const next = row.nextElementSibling ?? row.previousElementSibling;
            const focused = button === document.activeElement;
            row.remove();
            if (list.querySelector(".startpage-dismissible-item")) {
              if (focused) next?.querySelector(".startpage-dismiss-item")?.focus({ preventScroll: true });
            } else {
              const message = document.createElement("div");
              message.className = "privacy";
              message.textContent = kind === "suggestion" ? "No suggestions to show." : "No recently closed tabs to show.";
              list.replaceWith(message);
              if (focused) { message.tabIndex = -1; message.focus({ preventScroll: true }); }
            }
          });
        })();</script>
        """;
}
