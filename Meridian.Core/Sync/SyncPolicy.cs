namespace Meridian.Core.Sync;

public enum OplogOp { Put, Delete }
public sealed record OplogEntry(Hlc Hlc, string Table, string RowId, OplogOp Op, string? PayloadJson);
public interface IOplogSink { void Append(OplogEntry entry); }

/// <summary>What may leave this machine via folder sync. Security-sensitive and bulky tables stay local.</summary>
public static class SyncPolicy
{
    public static readonly IReadOnlySet<string> Synced = new HashSet<string>
    { "profiles", "settings", "tab_groups", "tabs", "bookmarks", "reading_list", "site_settings", "distraction_rules" };

    public static readonly IReadOnlySet<string> LocalOnly = new HashSet<string>
    { "history_pages", "history_visits", "history_fts", "downloads", "tracker_stats", "mcp_grants", "mcp_audit", "oplog", "devices" };

    public static bool IsSynced(string table) => Synced.Contains(table);
}
