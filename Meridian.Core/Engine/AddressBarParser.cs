using System.Diagnostics.CodeAnalysis;

namespace Meridian.Core.Engine;

public static partial class AddressBarParser
{
    public const string GoogleSearchTemplate = "https://www.google.com/search?q={0}";

    private static readonly string[] KnownTlds =
    [
        ".com", ".org", ".net", ".edu", ".gov", ".io", ".dev", ".app", ".co", ".uk", ".de", ".jp", ".fr", ".ai"
    ];

    public static bool IsUrl(string input) => TryResolveUrl(input.Trim(), out _);

    private static bool TryResolveUrl(string trimmed, [NotNullWhen(true)] out Uri? uri)
    {
        uri = null;
        if (trimmed.Length == 0 || trimmed.Any(char.IsWhiteSpace))
            return false;
        if (Uri.TryCreate(trimmed, UriKind.Absolute, out var absolute) &&
            absolute.Scheme is "http" or "https" or "file" or "data" or "about")
        {
            if ((absolute.Scheme is "http" or "https") && string.IsNullOrEmpty(absolute.Host))
                return false;
            uri = absolute;
            return true;
        }

        if (!Uri.TryCreate("https://" + trimmed, UriKind.Absolute, out var candidate) ||
            !string.IsNullOrEmpty(candidate.UserInfo))
            return false;
        var host = candidate.IdnHost;
        if (host.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
            candidate.HostNameType is UriHostNameType.IPv4 or UriHostNameType.IPv6 ||
            KnownTlds.Any(tld => host.Length > tld.Length && host.EndsWith(tld, StringComparison.OrdinalIgnoreCase)))
        {
            uri = candidate;
            return true;
        }
        return false;
    }

    public static bool TrySiteShortcut(string input, [NotNullWhen(true)] out Uri? uri)
    {
        uri = null;
        var text = input.Trim();
        var separator = 0;
        while (separator < text.Length && !char.IsWhiteSpace(text[separator])) separator++;
        var rest = text[separator..].Trim();
        var (home, search) = text[..separator].ToLowerInvariant() switch
        {
            "yt" => ("https://www.youtube.com/", "https://www.youtube.com/results?search_query={0}"),
            "wiki" => ("https://en.wikipedia.org/", "https://en.wikipedia.org/w/index.php?search={0}"),
            "amazon" => ("https://www.amazon.in/", "https://www.amazon.in/s?k={0}"),
            _ => ("", "")
        };

        if (home.Length == 0) return false;
        uri = rest.Length == 0 ? new Uri(home) : CreateSearch(search, rest);
        return true;
    }

    // Existing callers may still pass a legacy {0} search template.
    public static Uri Resolve(string input, string searchTemplate = GoogleSearchTemplate) =>
        ResolveWithTemplate(input, searchTemplate);

    public static Uri Resolve(string input, string? searchEngine, string? customSearchUrl)
    {
        var template = searchEngine?.Trim().ToLowerInvariant() switch
        {
            "bing" => "https://www.bing.com/search?q={0}",
            "duckduckgo" => "https://duckduckgo.com/?q={0}",
            "custom" => customSearchUrl,
            _ => GoogleSearchTemplate
        };
        return ResolveWithTemplate(input, template);
    }

    private static Uri ResolveWithTemplate(string input, string? template)
    {
        var trimmed = input.Trim();
        if (TryResolveUrl(trimmed, out var url) || TrySiteShortcut(trimmed, out url))
            return url;
        return CreateSearch(template, trimmed);
    }

    private static Uri CreateSearch(string? template, string query)
    {
        var encoded = Uri.EscapeDataString(query);
        var value = template?.Trim().Replace("{0}", "{query}", StringComparison.Ordinal);
        if (value is { Length: > 0 and <= 2048 } && !value.Any(char.IsControl) &&
            !value.Contains('\\') && value.IndexOf("://", StringComparison.Ordinal) is var schemeEnd && schemeEnd >= 0)
        {
            var marker = value.IndexOf("{query}", StringComparison.Ordinal);
            var afterAuthority = value.IndexOfAny(['/', '?', '#'], schemeEnd + 3);
            var fragment = value.IndexOf('#');
            if (marker >= 0 && afterAuthority >= 0 && marker >= afterAuthority &&
                (fragment < 0 || marker < fragment) &&
                !value.Replace("{query}", "", StringComparison.Ordinal).Contains('{') &&
                !value.Replace("{query}", "", StringComparison.Ordinal).Contains('}') &&
                Uri.TryCreate(value.Replace("{query}", encoded, StringComparison.Ordinal), UriKind.Absolute, out var uri) &&
                uri.Scheme is "http" or "https" && uri.Host.Length > 0 && uri.UserInfo.Length == 0)
                return uri;
        }
        return new Uri(GoogleSearchTemplate.Replace("{0}", encoded, StringComparison.Ordinal));
    }
}
