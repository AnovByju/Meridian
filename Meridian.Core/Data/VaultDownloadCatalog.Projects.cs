using System.Text;
using Microsoft.Data.Sqlite;

namespace Meridian.Core.Data;

public sealed record VaultProject(string Id, string Name, string FolderName);

public sealed partial class VaultDownloadCatalog
{
    /// <summary>Adds a project and optionally makes it active. Does not move any files.</summary>
    public VaultProject CreateProject(string name, string folderName, bool activate = true)
    {
        if (!IsValidProjectSegment(name))
            throw new ArgumentException("Choose a valid project name, up to 80 characters.", nameof(name));
        if (!IsValidProjectSegment(folderName))
            throw new ArgumentException("Choose a valid single Windows folder name.", nameof(folderName));

        var project = new VaultProject(Guid.NewGuid().ToString("N"), name, folderName);
        using var connection = OpenCatalog();
        using var transaction = connection.BeginTransaction();
        using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO vault_projects(id, name, name_key, folder_name, folder_key)
                VALUES ($id, $name, $nameKey, $folder, $folderKey)
                """;
            command.Parameters.AddWithValue("$id", project.Id);
            command.Parameters.AddWithValue("$name", project.Name);
            command.Parameters.AddWithValue("$nameKey", ProjectKey(project.Name));
            command.Parameters.AddWithValue("$folder", project.FolderName);
            command.Parameters.AddWithValue("$folderKey", ProjectKey(project.FolderName));
            try { command.ExecuteNonQuery(); }
            catch (SqliteException ex) when (ex.SqliteExtendedErrorCode == 2067) // SQLITE_CONSTRAINT_UNIQUE
            {
                throw new InvalidOperationException("A Vault project already uses that name or folder.", ex);
            }
        }

        if (activate) WriteActiveProject(connection, transaction, project.Id);
        transaction.Commit();
        return project;
    }

    public IReadOnlyList<VaultProject> ReadProjects()
    {
        if (!File.Exists(_databasePath)) return Array.Empty<VaultProject>();
        using var connection = OpenCatalog();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT id, name, folder_name FROM vault_projects ORDER BY name_key";
        using var reader = command.ExecuteReader();
        var projects = new List<VaultProject>();
        while (reader.Read()) projects.Add(ReadProject(reader));
        return projects;
    }

    public VaultProject? GetActiveProject()
    {
        if (!File.Exists(_databasePath)) return null;
        using var connection = OpenCatalog();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT project.id, project.name, project.folder_name
            FROM vault_project_selection AS selection
            JOIN vault_projects AS project ON selection.project_id = project.id
            WHERE selection.singleton = 1
            """;
        using var reader = command.ExecuteReader();
        return reader.Read() ? ReadProject(reader) : null;
    }

    public void SetActiveProject(string? id)
    {
        if (!File.Exists(_databasePath))
        {
            if (id is null) return;
            throw new ArgumentException("Unknown Vault project.", nameof(id));
        }

        using var connection = OpenCatalog();
        using var transaction = connection.BeginTransaction();
        if (id is not null)
        {
            using var check = connection.CreateCommand();
            check.Transaction = transaction;
            check.CommandText = "SELECT 1 FROM vault_projects WHERE id = $id";
            check.Parameters.AddWithValue("$id", id);
            if (check.ExecuteScalar() is null) throw new ArgumentException("Unknown Vault project.", nameof(id));
        }

        WriteActiveProject(connection, transaction, id);
        transaction.Commit();
    }

    private static void WriteActiveProject(SqliteConnection connection, SqliteTransaction transaction, string? id)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        if (id is null)
            command.CommandText = "DELETE FROM vault_project_selection WHERE singleton = 1";
        else
        {
            command.CommandText = """
                INSERT INTO vault_project_selection(singleton, project_id) VALUES (1, $id)
                ON CONFLICT(singleton) DO UPDATE SET project_id = excluded.project_id
                """;
            command.Parameters.AddWithValue("$id", id);
        }
        command.ExecuteNonQuery();
    }

    private static VaultProject ReadProject(SqliteDataReader reader) =>
        new(reader.GetString(0), reader.GetString(1), reader.GetString(2));

    private static string ProjectKey(string value) =>
        value.Normalize(NormalizationForm.FormC).ToUpperInvariant().Normalize(NormalizationForm.FormC);

    /// <summary>Project names and folder segments must be literal, usable Windows names.</summary>
    public static bool IsValidProjectSegment(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 80 || value != value.Trim() || value.EndsWith('.') ||
            value.IndexOfAny(['<', '>', ':', '"', '/', (char)92, '|', '?', '*']) >= 0)
            return false;

        try
        {
            var normalized = ProjectKey(value);
            if (normalized is "UNSORTED" or ".INCOMING") return false;
            foreach (char character in value)
                if (char.IsControl(character)) return false;
            var deviceName = normalized.Split('.', 2)[0].TrimEnd(' ');
            return deviceName is not ("CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$") &&
                !(deviceName.Length == 4 && deviceName[..3] is ("COM" or "LPT") &&
                  "123456789¹²³".Contains(deviceName[3]));
        }
        catch (ArgumentException)
        {
            return false; // Invalid UTF-16 cannot be represented as a reliable path or SQLite key.
        }
    }
}
