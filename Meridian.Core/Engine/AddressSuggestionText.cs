using System.Net;
using System.Text.Json;

namespace Meridian.Core.Engine;

public static class AddressSuggestionText
{
    public static (string Before, string Match, string After) Match(string text, string query)
    {
        query = query.Trim();
        int index = query.Length == 0 ? -1 : text.IndexOf(query, StringComparison.OrdinalIgnoreCase);
        return index < 0 ? (text, "", "") : (text[..index], text.Substring(index, query.Length), text[(index + query.Length)..]);
    }

    public static int Step(int selected, int direction, int count)
    {
        if (count == 0) return -1;
        return selected < 0 ? (direction < 0 ? count - 1 : 0) : Math.Clamp(selected + direction, 0, count - 1);
    }
}

public sealed class AddressSuggestionProvider
{
    private static readonly HttpClient Http = new(new HttpClientHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
    }) { Timeout = TimeSpan.FromSeconds(2) };

    public static bool AllowsWebQuery(string query, string provider)
    {
        query = query.Trim();
        return provider.Equals("google", StringComparison.OrdinalIgnoreCase) &&
            query.Length is > 0 and <= 120 &&
            !query.Any(c => char.IsControl(c) || c is '@' or '/' or '\\' or ':') &&
            !AddressBarParser.IsUrl(query) &&
            !AddressBarParser.TrySiteShortcut(query, out _) &&
            !AddressBarParser.TryCalculate(query, out _);
    }

    public static IReadOnlyList<string> ParseGoogleResponse(Stream body, string expected)
    {
        using var json = JsonDocument.Parse(body, new JsonDocumentOptions { MaxDepth = 12 });
        var root = json.RootElement;
        if (root.ValueKind != JsonValueKind.Array || root.GetArrayLength() < 2 ||
            root[0].ValueKind != JsonValueKind.String || root[1].ValueKind != JsonValueKind.Array ||
            !string.Equals(root[0].GetString(), expected, StringComparison.OrdinalIgnoreCase))
            return Array.Empty<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        return root[1].EnumerateArray()
            .Where(p => p.ValueKind == JsonValueKind.String)
            .Select(p => p.GetString()!.Trim())
            .Where(s => s.Length is > 0 and <= 160 && !s.Any(char.IsControl) &&
                        !s.Contains(':') && !AddressBarParser.IsUrl(s) && seen.Add(s))
            .Take(10).ToArray();
    }

    public static async Task<IReadOnlyList<string>> GoogleAsync(string query, CancellationToken token)
    {
        if (!AllowsWebQuery(query, "google")) return Array.Empty<string>();
        query = query.Trim();
        const int limit = 32768;
        try
        {
            using var response = await Http.GetAsync(
                "https://www.google.com/complete/search?output=chrome&q=" + Uri.EscapeDataString(query),
                HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode || response.Content.Headers.ContentLength > limit)
                return Array.Empty<string>();
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromSeconds(2));
            await using var input = await response.Content.ReadAsStreamAsync(deadline.Token).ConfigureAwait(false);
            using var output = new MemoryStream();
            var buffer = new byte[4096];
            while (true)
            {
                var read = await input.ReadAsync(buffer.AsMemory(), deadline.Token).ConfigureAwait(false);
                if (read == 0) break;
                if (output.Length + read > limit) return Array.Empty<string>();
                output.Write(buffer, 0, read);
            }
            output.Position = 0;
            return ParseGoogleResponse(output, query);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or JsonException or OperationCanceledException)
        {
            return Array.Empty<string>();
        }
    }
}