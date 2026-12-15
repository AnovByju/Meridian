namespace Meridian.Core.Data;

public sealed partial class VaultDownloadCatalog
{
    public IReadOnlyDictionary<string, int> CountDeskFilesByProject()
    {
        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        if (!File.Exists(_databasePath)) return counts;
        using var connection = OpenCatalog();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT organization, COUNT(*) FROM vault_downloads GROUP BY organization";
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            var name = reader.GetString(0);
            counts[name] = counts.GetValueOrDefault(name) + reader.GetInt32(1);
        }
        return counts;
    }

    public IReadOnlyList<VaultDownloadEntry> ReadDeskProject(string project, int limit = 60, int offset = 0)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(project);
        if (limit is < 1 or > 1000) throw new ArgumentOutOfRangeException(nameof(limit));
        if (offset < 0) throw new ArgumentOutOfRangeException(nameof(offset));
        if (!File.Exists(_databasePath)) return Array.Empty<VaultDownloadEntry>();
        using var connection = OpenCatalog();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT path, source_page_url, downloaded_utc_ticks, file_type, organization
            FROM vault_downloads WHERE organization = $project
            ORDER BY downloaded_utc_ticks DESC, path LIMIT $limit OFFSET $offset
            """;
        command.Parameters.AddWithValue("$project", project);
        command.Parameters.AddWithValue("$limit", limit);
        command.Parameters.AddWithValue("$offset", offset);
        using var reader = command.ExecuteReader();
        return ReadDownloadEntries(reader);
    }
}
