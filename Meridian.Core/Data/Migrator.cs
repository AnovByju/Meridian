using System.Data.Common;
using System.Reflection;

namespace Meridian.Core.Data;

public sealed record Migration(int Version, string Name, string Sql);

/// <summary>Applies embedded NNN_name.sql files in order, tracked via PRAGMA user_version. Provider-agnostic (DbConnection).</summary>
public static class Migrator
{
    public static IReadOnlyList<Migration> LoadEmbedded(Assembly? asm = null)
    {
        asm ??= typeof(Migrator).Assembly;
        var list = new List<Migration>();
        foreach (var name in asm.GetManifestResourceNames().Where(n => n.StartsWith("Meridian.Migrations.") && n.EndsWith(".sql")))
        {
            var file = name["Meridian.Migrations.".Length..];
            var digits = new string(file.TakeWhile(char.IsDigit).ToArray());
            if (digits.Length == 0) throw new InvalidOperationException($"Migration '{file}' must start with a number.");
            using var s = asm.GetManifestResourceStream(name)!;
            using var r = new StreamReader(s);
            list.Add(new Migration(int.Parse(digits), file, r.ReadToEnd()));
        }
        var ordered = list.OrderBy(m => m.Version).ToList();
        for (var i = 1; i < ordered.Count; i++)
            if (ordered[i].Version == ordered[i - 1].Version) throw new InvalidOperationException($"Duplicate migration version {ordered[i].Version}");
        return ordered;
    }

    /// <summary>Returns the resulting schema version. Each migration runs in its own transaction.</summary>
    public static int Apply(DbConnection conn, IReadOnlyList<Migration> migrations)
    {
        if (conn.State != System.Data.ConnectionState.Open) conn.Open();
        var current = GetVersion(conn);
        foreach (var m in migrations.Where(m => m.Version > current).OrderBy(m => m.Version))
        {
            using var tx = conn.BeginTransaction();
            using (var cmd = conn.CreateCommand()) { cmd.Transaction = tx; cmd.CommandText = m.Sql; cmd.ExecuteNonQuery(); }
            using (var cmd = conn.CreateCommand()) { cmd.Transaction = tx; cmd.CommandText = $"PRAGMA user_version = {m.Version}"; cmd.ExecuteNonQuery(); }
            tx.Commit();
            current = m.Version;
        }
        return current;
    }

    public static int GetVersion(DbConnection conn)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "PRAGMA user_version";
        return Convert.ToInt32(cmd.ExecuteScalar());
    }
}
