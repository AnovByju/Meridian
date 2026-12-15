using System.Reflection;
using System.Text.Json;

namespace Meridian.Core.Engine;

public sealed record ReaderResult(string Title, string? Byline, string? SiteName, string? Lang,
    string Url, string Text, int WordCount, string Excerpt);

/// <summary>One reader/extraction script, any engine. Used by Reader mode, page indexing and the MCP tool.</summary>
public static class ReaderExtraction
{
    private static readonly Lazy<string> Script = new(() =>
    {
        using var s = typeof(ReaderExtraction).Assembly.GetManifestResourceStream("Meridian.Scripts.reader-extract.js")
            ?? throw new InvalidOperationException("reader-extract.js not embedded");
        using var r = new StreamReader(s);
        return r.ReadToEnd();
    });

    public static async Task<ReaderResult?> ExtractReaderAsync(this IBrowserTabEngine engine, CancellationToken ct = default)
    {
        var json = await engine.ExecuteScriptAsync(Script.Value, ct).ConfigureAwait(false);
        return ParseResult(json);
    }

    public static ReaderResult? ParseResult(string json)
    {
        if (string.IsNullOrWhiteSpace(json) || json == "null") return null;
        // WebView2 returns a JSON-encoded string when the script returns a string; we return a string of JSON.
        var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.ValueKind == JsonValueKind.String) root = JsonDocument.Parse(root.GetString()!).RootElement;
        if (root.ValueKind != JsonValueKind.Object) return null;
        string S(string n) => root.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
        string? N(string n) { var s = S(n); return s.Length == 0 ? null : s; }
        var wc = root.TryGetProperty("wordCount", out var w) && w.TryGetInt32(out var i) ? i : 0;
        return new ReaderResult(S("title"), N("byline"), N("siteName"), N("lang"), S("url"), S("text"), wc, S("excerpt"));
    }
}
