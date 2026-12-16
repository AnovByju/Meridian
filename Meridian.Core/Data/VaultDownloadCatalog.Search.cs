using System.Globalization;
using System.Text;

namespace Meridian.Core.Data;

public sealed partial class VaultDownloadCatalog
{
    /// <summary>Finds completed downloads in this profile by basename, type, organization or source host.</summary>
    public IReadOnlyList<VaultDownloadEntry> Search(string? query, int limit = 100, int offset = 0, VaultFileSort sort = VaultFileSort.Newest)
    {
        if (limit is < 1 or > 1000) throw new ArgumentOutOfRangeException(nameof(limit));
        if (offset < 0) throw new ArgumentOutOfRangeException(nameof(offset));
        if (!File.Exists(_databasePath)) return Array.Empty<VaultDownloadEntry>();

        string? needle = query?.Trim();
        using var connection = OpenCatalog();
        using var command = connection.CreateCommand();
        var order = GetFileSortClause(connection, sort);
        if (!string.IsNullOrEmpty(needle))
        {
            needle = NormalizeSearchText(needle);
            connection.CreateFunction<string, string, string, string?, string, bool>(
                "vault_matches", MatchesVaultSearch, isDeterministic: true);
            command.Parameters.AddWithValue("$query", needle);
            command.CommandText = $"""
                SELECT path, source_page_url, downloaded_utc_ticks, file_type, organization FROM vault_downloads
                WHERE vault_matches(path, file_type, organization, source_page_url, $query)
                ORDER BY {order} LIMIT $limit OFFSET $offset
                """;
        }
        else
        {
            command.CommandText = $"""
                SELECT path, source_page_url, downloaded_utc_ticks, file_type, organization FROM vault_downloads
                ORDER BY {order} LIMIT $limit OFFSET $offset
                """;
        }

        command.Parameters.AddWithValue("$limit", limit);
        command.Parameters.AddWithValue("$offset", offset);
        using var reader = command.ExecuteReader();
        return ReadDownloadEntries(reader);
    }

    private static bool MatchesVaultSearch(string path, string type, string organization, string? source, string needle)
    {
        var name = path.AsSpan();
        int separator = name.LastIndexOfAny('\\', '/');
        if (name[(separator + 1)..].Contains(needle, StringComparison.OrdinalIgnoreCase) ||
            type.Contains(needle, StringComparison.OrdinalIgnoreCase) ||
            SearchTextContains(organization, needle))
            return true;

        // Try the normalized basename only on non-ASCII names; most rows avoid a string allocation.
        var basename = name[(separator + 1)..];
        foreach (char c in basename)
        {
            if (c <= 127) continue;
            if (SearchTextContains(basename.ToString(), needle)) return true;
            break;
        }

        if (source is null || !Uri.TryCreate(source, UriKind.Absolute, out var uri) ||
            uri.Scheme is not ("http" or "https")) return false;

        string host = uri.IdnHost;
        if (SearchTextContains(uri.Host, needle) || SearchTextContains(host, needle)) return true;
        if (!host.Contains("xn--", StringComparison.OrdinalIgnoreCase)) return false;
        try { return SearchTextContains(new IdnMapping().GetUnicode(host), needle); }
        catch (ArgumentException) { return false; }
    }

    private static bool SearchTextContains(string text, string needle) =>
        text.Contains(needle, StringComparison.OrdinalIgnoreCase) ||
        NormalizeSearchText(text).Contains(needle, StringComparison.OrdinalIgnoreCase);

    private static string NormalizeSearchText(string text)
    {
        try { return text.Normalize(NormalizationForm.FormC); }
        catch (ArgumentException) { return text; }
    }
}
