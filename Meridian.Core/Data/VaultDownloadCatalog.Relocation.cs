using Microsoft.Data.Sqlite;

namespace Meridian.Core.Data;

public sealed partial class VaultDownloadCatalog
{
    /// <summary>Coordinates an exclusive, same-volume file move prepared by the host.</summary>
    public VaultDownloadEntry RelocateFileRecord(VaultDownloadEntry expected, string destinationPath,
        string destinationOrganization, Action moveDisk, Action restoreDisk)
    {
        var sourcePath = NormalizeRemovalPath(expected.FullPath, nameof(expected));
        var targetPath = NormalizeRemovalPath(destinationPath, nameof(destinationPath));
        if (string.Equals(sourcePath, targetPath, StringComparison.OrdinalIgnoreCase))
            throw new IOException("Choose a different file path.");
        using var connection = OpenCatalog();
        using var transaction = connection.BeginTransaction();
        StageFileRelocation(connection, transaction, expected, sourcePath, targetPath, destinationOrganization);
        CommitWithDiskMove(transaction, moveDisk, restoreDisk);
        return expected with { FullPath = targetPath, Organization = destinationOrganization };
    }

    /// <summary>Removes exactly one matching record when its explicitly confirmed physical move succeeds.</summary>
    public void UncatalogMovedFile(VaultDownloadEntry expected, Action moveDisk, Action restoreDisk)
    {
        var path = NormalizeRemovalPath(expected.FullPath, nameof(expected));
        using var connection = OpenCatalog();
        using var transaction = connection.BeginTransaction();
        using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = """
                DELETE FROM vault_downloads
                WHERE path = $path COLLATE BINARY AND organization = $org COLLATE BINARY
                  AND downloaded_utc_ticks = $ticks AND file_type = $type
                  AND source_page_url IS $sourceUrl
                """;
            command.Parameters.AddWithValue("$path", path);
            command.Parameters.AddWithValue("$org", expected.Organization);
            command.Parameters.AddWithValue("$ticks", expected.DownloadedUtc.UtcTicks);
            command.Parameters.AddWithValue("$type", expected.FileType.ToString());
            command.Parameters.AddWithValue("$sourceUrl", (object?)expected.SourcePageUri?.AbsoluteUri ?? DBNull.Value);
            if (command.ExecuteNonQuery() != 1)
                throw new InvalidOperationException("The original Findings record changed. No file was moved.");
        }
        CommitWithDiskMove(transaction, moveDisk, restoreDisk);
    }

    /// <summary>Stages every confirmed file-path update in one catalog transaction.</summary>
    public void RelocateFileRecords(IReadOnlyList<(VaultDownloadEntry Old, VaultDownloadEntry New)> planned,
        Action<int> moveDisk, Action<int> restoreDisk)
    {
        ArgumentNullException.ThrowIfNull(planned);
        if (planned.Count is < 1 or > 20) throw new ArgumentException("Choose a batch with one to twenty files.", nameof(planned));
        using var connection = OpenCatalog();
        using var transaction = connection.BeginTransaction();
        foreach (var (old, next) in planned)
        {
            var source = NormalizeRemovalPath(old.FullPath, nameof(planned));
            var destination = NormalizeRemovalPath(next.FullPath, nameof(planned));
            if (string.Equals(source, destination, StringComparison.OrdinalIgnoreCase) ||
                old != (next with { FullPath = source }))
                throw new InvalidOperationException("Batch rename must change names without reclassifying or moving files to other projects.");
            StageFileRelocation(connection, transaction, old, source, destination, next.Organization);
        }
        CommitWithDiskMoves(transaction, planned.Count, moveDisk, restoreDisk);
    }

    private static void StageFileRelocation(SqliteConnection connection, SqliteTransaction transaction,
        VaultDownloadEntry expected, string sourcePath, string targetPath, string destinationOrganization)
    {
        using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = """
                UPDATE vault_downloads SET path = $destination, organization = $destinationOrg
                WHERE path = $source COLLATE BINARY AND organization = $sourceOrg COLLATE BINARY
                  AND downloaded_utc_ticks = $ticks AND file_type = $type
                  AND source_page_url IS $sourceUrl
                """;
            command.Parameters.AddWithValue("$destination", targetPath);
            command.Parameters.AddWithValue("$destinationOrg", destinationOrganization);
            command.Parameters.AddWithValue("$source", sourcePath);
            command.Parameters.AddWithValue("$sourceOrg", expected.Organization);
            command.Parameters.AddWithValue("$ticks", expected.DownloadedUtc.UtcTicks);
            command.Parameters.AddWithValue("$type", expected.FileType.ToString());
            command.Parameters.AddWithValue("$sourceUrl", (object?)expected.SourcePageUri?.AbsoluteUri ?? DBNull.Value);
            if (command.ExecuteNonQuery() != 1)
                throw new InvalidOperationException("This file's Findings record changed. Refresh and try again.");
        }
    }


    /// <summary>Changes the stable project's labels and indexed paths as one catalog transaction.</summary>
    public VaultProject RenameProjectAndRecords(VaultProject expected, string vaultRoot, string newName,
        string newFolderName, Action moveDisk, Action restoreDisk)
    {
        if (!IsValidProjectSegment(expected.Name) || !IsValidProjectSegment(expected.FolderName) ||
            !IsValidProjectSegment(newName) || !IsValidProjectSegment(newFolderName))
            throw new ArgumentException("Choose a valid Findings folder name. Unsorted is reserved.");
        var root = NormalizeRemovalPath(vaultRoot, nameof(vaultRoot));
        var oldPrefix = Path.Combine(root, expected.FolderName) + Path.DirectorySeparatorChar;
        var newPrefix = Path.Combine(root, newFolderName) + Path.DirectorySeparatorChar;
        if (string.Equals(oldPrefix, newPrefix, StringComparison.OrdinalIgnoreCase))
            throw new IOException("Choose a different folder name.");
        using var connection = OpenCatalog();
        using var transaction = connection.BeginTransaction();
        using (var check = connection.CreateCommand())
        {
            check.Transaction = transaction;
            // Don't orphan legacy/mismatched records during a folder rename.
            check.CommandText = """
                SELECT 1 FROM vault_downloads
                WHERE (organization = $org COLLATE NOCASE OR substr(path, 1, length($path)) = $path COLLATE NOCASE)
                  AND NOT (organization = $org COLLATE BINARY AND substr(path, 1, length($path)) = $path COLLATE BINARY)
                LIMIT 1
                """;
            check.Parameters.AddWithValue("$org", expected.Name);
            check.Parameters.AddWithValue("$path", oldPrefix);
            if (check.ExecuteScalar() is not null)
                throw new InvalidOperationException("Some files don't match this folder's Findings records. No files were moved.");
        }
        using (var project = connection.CreateCommand())
        {
            project.Transaction = transaction;
            project.CommandText = """
                UPDATE vault_projects SET name = $newName, name_key = $nameKey, folder_name = $newFolder, folder_key = $folderKey
                WHERE id = $id AND name = $name COLLATE BINARY AND folder_name = $folder COLLATE BINARY
                """;
            project.Parameters.AddWithValue("$newName", newName);
            project.Parameters.AddWithValue("$nameKey", ProjectKey(newName));
            project.Parameters.AddWithValue("$newFolder", newFolderName);
            project.Parameters.AddWithValue("$folderKey", ProjectKey(newFolderName));
            project.Parameters.AddWithValue("$id", expected.Id);
            project.Parameters.AddWithValue("$name", expected.Name);
            project.Parameters.AddWithValue("$folder", expected.FolderName);
            if (project.ExecuteNonQuery() != 1)
                throw new InvalidOperationException("This Findings folder changed. Refresh and try again.");
        }
        using (var files = connection.CreateCommand())
        {
            files.Transaction = transaction;
            files.CommandText = """
                UPDATE vault_downloads
                SET organization = $newName, path = $newPath || substr(path, length($path) + 1)
                WHERE organization = $name COLLATE BINARY AND substr(path, 1, length($path)) = $path COLLATE BINARY
                """;
            files.Parameters.AddWithValue("$newName", newName);
            files.Parameters.AddWithValue("$newPath", newPrefix);
            files.Parameters.AddWithValue("$name", expected.Name);
            files.Parameters.AddWithValue("$path", oldPrefix);
            files.ExecuteNonQuery();
        }
        // Selection holds the stable project ID, which this transaction never changes.
        CommitWithDiskMove(transaction, moveDisk, restoreDisk);
        return expected with { Name = newName, FolderName = newFolderName };
    }

    private static void CommitWithDiskMove(SqliteTransaction transaction, Action moveDisk, Action restoreDisk) =>
        CommitWithDiskMoves(transaction, 1, _ => moveDisk(), _ => restoreDisk());

    private static void CommitWithDiskMoves(SqliteTransaction transaction, int count, Action<int> moveDisk, Action<int> restoreDisk)
    {
        // SQL constraints are checked before touching disk. Each same-volume
        // move is atomic and must throw without partially moving that entry.
        var moved = 0;
        try
        {
            for (; moved < count; moved++) moveDisk(moved);
            transaction.Commit();
        }
        catch (Exception failure)
        {
            List<Exception>? errors = null;
            for (var index = moved - 1; index >= 0; index--)
            {
                try { restoreDisk(index); }
                catch (Exception restoreFailure) { (errors ??= [failure]).Add(restoreFailure); }
            }
            // Roll back every item we can, but never overwrite a path reclaimed by another app.
            if (errors is not null)
                throw new IOException("Findings could not restore all original paths. Check the original and new names in File Explorer.",
                    new AggregateException(errors));
            throw;
        }
    }
}
