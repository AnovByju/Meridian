using Microsoft.Data.Sqlite;

namespace Meridian.Core.Data;

public sealed partial class VaultDownloadCatalog
{
    /// <summary>Removes this profile's exact path record. Does not touch the downloaded file.</summary>
    public bool RemoveFileRecord(string fullPath)
    {
        fullPath = NormalizeRemovalPath(fullPath, nameof(fullPath));
        if (!File.Exists(_databasePath)) return false;
        using var connection = OpenCatalog();
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM vault_downloads WHERE path = $path COLLATE BINARY";
        command.Parameters.AddWithValue("$path", fullPath);
        return command.ExecuteNonQuery() == 1;
    }

    /// <summary>
    /// Removes a project and its records from this catalog after its folder is recycled.
    /// Records must match both the project's name and its literal directory in the supplied Vault root.
    /// </summary>
    public bool RemoveProjectAndRecords(string projectId, string vaultRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectId);
        vaultRoot = NormalizeRemovalPath(vaultRoot, nameof(vaultRoot));
        if (!File.Exists(_databasePath)) return false;

        using var connection = OpenCatalog();
        using var transaction = connection.BeginTransaction();
        VaultProject project;
        using (var read = connection.CreateCommand())
        {
            read.Transaction = transaction;
            read.CommandText = "SELECT id, name, folder_name FROM vault_projects WHERE id = $id";
            read.Parameters.AddWithValue("$id", projectId);
            using var reader = read.ExecuteReader();
            if (!reader.Read()) return false;
            project = ReadProject(reader);
        }

        if (!IsValidProjectSegment(project.FolderName) || !IsValidProjectSegment(project.Name))
            throw new InvalidOperationException("The Vault project has invalid metadata.");

        var folderPrefix = Path.Combine(vaultRoot, project.FolderName) + Path.DirectorySeparatorChar;
        using (var files = connection.CreateCommand())
        {
            files.Transaction = transaction;
            files.CommandText = """
                DELETE FROM vault_downloads
                WHERE organization = $name COLLATE BINARY
                  AND substr(path, 1, length($folderPrefix)) = $folderPrefix COLLATE BINARY
                """;
            files.Parameters.AddWithValue("$name", project.Name);
            files.Parameters.AddWithValue("$folderPrefix", folderPrefix);
            files.ExecuteNonQuery();
        }

        using (var selection = connection.CreateCommand())
        {
            selection.Transaction = transaction;
            selection.CommandText = "DELETE FROM vault_project_selection WHERE singleton = 1 AND project_id = $id";
            selection.Parameters.AddWithValue("$id", projectId);
            selection.ExecuteNonQuery();
        }

        using (var remove = connection.CreateCommand())
        {
            remove.Transaction = transaction;
            remove.CommandText = "DELETE FROM vault_projects WHERE id = $id";
            remove.Parameters.AddWithValue("$id", projectId);
            if (remove.ExecuteNonQuery() != 1) return false;
        }

        transaction.Commit();
        return true;
    }

    private static string NormalizeRemovalPath(string path, string parameter)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))
            throw new ArgumentException("An absolute Vault path is required.", parameter);
        return Path.GetFullPath(path);
    }
}
