namespace Meridian.Core.Data;

public enum VaultFileSort { Newest, Oldest, NameAscending, NameDescending }

public sealed partial class VaultDownloadCatalog
{
    public IReadOnlyDictionary<string, int> CountDeskFilesByProject(VaultFileType? fileType = null)
    {
        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        if (!File.Exists(_databasePath)) return counts;
        using var connection = OpenCatalog();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT organization, COUNT(*) FROM vault_downloads WHERE ($type IS NULL OR file_type = $type) GROUP BY organization";
        command.Parameters.AddWithValue("$type", (object?)fileType?.ToString() ?? DBNull.Value);
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            var name = reader.GetString(0);
            counts[name] = counts.GetValueOrDefault(name) + reader.GetInt32(1);
        }
        return counts;
    }

    public IReadOnlyList<VaultDownloadEntry> ReadDeskProject(string project, int limit = 60, int offset = 0, VaultFileType? fileType = null, VaultFileSort sort = VaultFileSort.Newest)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(project);
        return ReadDeskFiles(project, limit, offset, fileType, sort);
    }
    public IReadOnlyList<VaultDownloadEntry> ReadDeskFiles(string? project, int limit, int offset, VaultFileType? fileType, VaultFileSort sort = VaultFileSort.Newest)
    {
        if (limit is < 1 or > 1000) throw new ArgumentOutOfRangeException(nameof(limit));
        if (offset < 0) throw new ArgumentOutOfRangeException(nameof(offset));
        if (!File.Exists(_databasePath)) return Array.Empty<VaultDownloadEntry>();
        using var connection = OpenCatalog();
        using var command = connection.CreateCommand();
        var order = GetFileSortClause(connection, sort);
        command.CommandText = $"""
            SELECT path, source_page_url, downloaded_utc_ticks, file_type, organization
            FROM vault_downloads WHERE ($project IS NULL OR organization = $project) AND ($type IS NULL OR file_type = $type)
            ORDER BY {order} LIMIT $limit OFFSET $offset
            """;
        command.Parameters.AddWithValue("$project", (object?)project ?? DBNull.Value);
        command.Parameters.AddWithValue("$type", (object?)fileType?.ToString() ?? DBNull.Value);
        command.Parameters.AddWithValue("$limit", limit);
        command.Parameters.AddWithValue("$offset", offset);
        using var reader = command.ExecuteReader();
        return ReadDownloadEntries(reader);
    }

    // Sort the whole result set before LIMIT/OFFSET. Use the display name, not
    // the path, so identically named files in different projects stay adjacent.
    // path is a unique stable final tie-breaker for both name and date.
    private static string GetFileSortClause(Microsoft.Data.Sqlite.SqliteConnection connection, VaultFileSort sort)
    {
        if (sort is VaultFileSort.NameAscending or VaultFileSort.NameDescending)
        {
            connection.CreateFunction<string, string>("vault_basename",
                path => path[(path.AsSpan().LastIndexOfAny('\\', '/') + 1)..], isDeterministic: true);
            connection.CreateCollation("vault_ordinal_name", StringComparer.OrdinalIgnoreCase.Compare);
            return sort == VaultFileSort.NameAscending
                ? "vault_basename(path) COLLATE vault_ordinal_name ASC, path ASC"
                : "vault_basename(path) COLLATE vault_ordinal_name DESC, path ASC";
        }

        return sort == VaultFileSort.Oldest
            ? "downloaded_utc_ticks ASC, path ASC"
            : "downloaded_utc_ticks DESC, path ASC";
    }
}
