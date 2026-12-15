using Microsoft.Data.Sqlite;

namespace Meridian.Core.Data;

public sealed record VaultDownloadEntry(string FullPath, Uri? SourcePageUri, DateTimeOffset DownloadedUtc,
    VaultFileType FileType, string Organization);

/// <summary>A local catalog for completed downloads in one regular browser profile.</summary>
public sealed partial class VaultDownloadCatalog
{
    private static readonly Lazy<IReadOnlyList<Migration>> Migrations = new(() => Migrator.LoadEmbedded());
    private static readonly object MigrationLock = new();
    private readonly string _databasePath;
    private readonly string _connectionString;

    public VaultDownloadCatalog(string databasePath)
    {
        if (string.IsNullOrWhiteSpace(databasePath) || !Path.IsPathFullyQualified(databasePath))
            throw new ArgumentException("An absolute profile database path is required.", nameof(databasePath));

        _databasePath = Path.GetFullPath(databasePath);
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = _databasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false,
            DefaultTimeout = 5
        }.ToString();
    }

    public VaultDownloadEntry Record(string fullPath, Uri? sourcePageUri, DateTimeOffset downloadedUtc,
        string organization = "Unsorted")
    {
        if (string.IsNullOrWhiteSpace(fullPath) || !Path.IsPathFullyQualified(fullPath))
            throw new ArgumentException("An absolute download path is required.", nameof(fullPath));
        if (string.IsNullOrWhiteSpace(organization) || organization.Length > 120)
            throw new ArgumentException("A Vault organization label must be 1–120 characters.", nameof(organization));

        fullPath = Path.GetFullPath(fullPath);
        if (!File.Exists(fullPath)) throw new FileNotFoundException("The completed download does not exist.", fullPath);
        var entry = new VaultDownloadEntry(fullPath, SafeSourcePage(sourcePageUri), downloadedUtc.ToUniversalTime(),
            VaultFileClassifier.Classify(fullPath), organization);

        using var connection = OpenCatalog();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO vault_downloads(path, source_page_url, downloaded_utc_ticks, file_type, organization)
            VALUES ($path, $source, $time, $type, $org)
            ON CONFLICT(path) DO UPDATE SET source_page_url = excluded.source_page_url,
                downloaded_utc_ticks = excluded.downloaded_utc_ticks, file_type = excluded.file_type,
                organization = excluded.organization
            """;
        command.Parameters.AddWithValue("$path", entry.FullPath);
        command.Parameters.AddWithValue("$source", (object?)entry.SourcePageUri?.AbsoluteUri ?? DBNull.Value);
        command.Parameters.AddWithValue("$time", entry.DownloadedUtc.UtcTicks);
        command.Parameters.AddWithValue("$type", entry.FileType.ToString());
        command.Parameters.AddWithValue("$org", entry.Organization);
        command.ExecuteNonQuery();
        return entry;
    }

    public IReadOnlyList<VaultDownloadEntry> ReadRecent(int limit = 100)
    {
        if (limit is < 1 or > 1000) throw new ArgumentOutOfRangeException(nameof(limit));
        if (!File.Exists(_databasePath)) return Array.Empty<VaultDownloadEntry>();
        using var connection = OpenCatalog();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT path, source_page_url, downloaded_utc_ticks, file_type, organization FROM vault_downloads
            ORDER BY downloaded_utc_ticks DESC, path LIMIT $limit
            """;
        command.Parameters.AddWithValue("$limit", limit);
        using var reader = command.ExecuteReader();
        return ReadDownloadEntries(reader);
    }

    private static IReadOnlyList<VaultDownloadEntry> ReadDownloadEntries(SqliteDataReader reader)
    {
        var entries = new List<VaultDownloadEntry>();
        while (reader.Read())
        {
            Uri? sourcePage = !reader.IsDBNull(1) && Uri.TryCreate(reader.GetString(1), UriKind.Absolute, out var uri)
                ? SafeSourcePage(uri) : null;
            var fileType = Enum.TryParse<VaultFileType>(reader.GetString(3), out var value) ? value : VaultFileType.Unknown;
            entries.Add(new VaultDownloadEntry(reader.GetString(0), sourcePage,
                new DateTimeOffset(reader.GetInt64(2), TimeSpan.Zero), fileType, reader.GetString(4)));
        }
        return entries;
    }

    private SqliteConnection OpenCatalog()
    {
        var connection = new SqliteConnection(_connectionString);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_databasePath)!);
            connection.Open();
            lock (MigrationLock) Migrator.Apply(connection, Migrations.Value);
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    private static Uri? SafeSourcePage(Uri? source)
    {
        if (source is not { IsAbsoluteUri: true } || source.Scheme is not ("http" or "https") ||
            string.IsNullOrWhiteSpace(source.Host)) return null;
        return new UriBuilder(source)
        {
            UserName = "",
            Password = "",
            Query = RemoveSecretFields(source.Query.TrimStart('?')),
            Fragment = SanitizeFragment(source.Fragment.TrimStart('#'))
        }.Uri;
    }

    private static string SanitizeFragment(string fragment)
    {
        var question = fragment.IndexOf('?');
        // Preserve ordinary document anchors and SPA paths, scrubbing only named secret fields.
        if (question < 0) return RemoveSecretFields(fragment);
        var tail = RemoveSecretFields(fragment[(question + 1)..]);
        return tail.Length == 0 ? fragment[..question] : fragment[..(question + 1)] + tail;
    }

    private static string RemoveSecretFields(string parameters) =>
        string.Join('&', parameters.Split('&').Where(static field =>
        {
            int equals = field.IndexOf('=');
            if (equals < 0) return true;
            string name = Uri.UnescapeDataString(field[..equals]).Trim().ToLowerInvariant();
            return name is not ("access_token" or "refresh_token" or "id_token" or "auth_token" or
                "token" or "password" or "passwd" or "client_secret" or "api_key" or "apikey" or
                "authorization" or "signature" or "sig" or "code" or "oauth_token" or "oauth_verifier") &&
                !name.StartsWith("x-amz-", StringComparison.Ordinal) &&
                !name.StartsWith("x-goog-", StringComparison.Ordinal);
        }));
}
