namespace Meridian.Core.Engine;

public static class AddressBarParser
{
    public const string GoogleSearchTemplate = "https://www.google.com/search?q={0}";

    private static readonly string[] KnownTlds =
    [
        ".com", ".org", ".net", ".edu", ".gov", ".io", ".dev", ".app", ".co", ".uk", ".de", ".jp", ".fr", ".ai"
    ];

    public static bool IsUrl(string input)
    {
        var trimmed = input.Trim();
        if (string.IsNullOrEmpty(trimmed) || trimmed.Contains(' '))
            return false;

        if (trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("file://", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("data:", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("about:", StringComparison.OrdinalIgnoreCase))
        {
            return Uri.TryCreate(trimmed, UriKind.Absolute, out _);
        }

        if (trimmed.StartsWith("localhost", StringComparison.OrdinalIgnoreCase) &&
            (trimmed.Length == 9 || trimmed[9] == ':' || trimmed[9] == '/'))
        {
            return true;
        }

        var hostPart = trimmed.Split('/')[0].Split(':')[0];
        foreach (var tld in KnownTlds)
        {
            if (hostPart.EndsWith(tld, StringComparison.OrdinalIgnoreCase) && hostPart.Length > tld.Length)
                return true;
        }

        return System.Net.IPAddress.TryParse(hostPart, out _);
    }

    public static Uri Resolve(string input, string searchTemplate = GoogleSearchTemplate)
    {
        var trimmed = input.Trim();
        if (IsUrl(trimmed))
        {
            if (Uri.TryCreate(trimmed, UriKind.Absolute, out var abs))
                return abs;
            if (Uri.TryCreate("https://" + trimmed, UriKind.Absolute, out var https))
                return https;
        }

        return new Uri(string.Format(searchTemplate, Uri.EscapeDataString(trimmed)));
    }
}
