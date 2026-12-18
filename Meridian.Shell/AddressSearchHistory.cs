using System.Text.Json;

namespace Meridian.Shell;

/// <summary>Recent explicit search submissions, stored only in the current profile.</summary>
internal sealed class AddressSearchHistory(string profileRoot, bool safeMode)
{
    private const int Limit = 32;
    private const int QueryLimit = 500;
    private static readonly object Gate = new();
    private readonly string _path = Path.Combine(profileRoot, "recent-searches.json");
    private List<Entry>? _entries;
    private sealed record Entry(string Query, DateTimeOffset SearchedUtc);

    internal IReadOnlyList<string> Match(string input)
    {
        lock (Gate) return Entries.Where(entry => entry.Query.Contains(input, StringComparison.OrdinalIgnoreCase))
            .Select(entry => entry.Query).ToArray();
    }

    internal void Record(string query)
    {
        query = query.Trim();
        if (safeMode || !IsValid(query)) return;
        lock (Gate)
        {
            Entries.RemoveAll(entry => entry.Query.Equals(query, StringComparison.OrdinalIgnoreCase));
            Entries.Insert(0, new Entry(query, DateTimeOffset.UtcNow));
            if (Entries.Count > Limit) Entries.RemoveRange(Limit, Entries.Count - Limit);
            Save();
        }
    }

    internal bool Remove(string query)
    {
        if (safeMode || !IsValid(query)) return false;
        lock (Gate)
        {
            if (Entries.RemoveAll(entry => entry.Query.Equals(query, StringComparison.OrdinalIgnoreCase)) == 0)
                return false;
            Save();
            return true;
        }
    }
    internal void Clear(TimeSpan? maxAge, bool requirePersistence = false)
    {
        if (safeMode) return;
        lock (Gate)
        {
            if (maxAge is null) Entries.Clear();
            else Entries.RemoveAll(entry => entry.SearchedUtc >= DateTimeOffset.UtcNow - maxAge.Value);
            Save(requirePersistence);
        }
    }

    private static bool IsValid(string? query) =>
        query is { Length: > 0 and <= QueryLimit } && !string.IsNullOrWhiteSpace(query) && !query.Any(char.IsControl);

    private List<Entry> Entries
    {
        get
        {
            if (_entries is not null) return _entries;
            _entries = [];
            if (safeMode) return _entries;
            try
            {
                if (!File.Exists(_path) || new FileInfo(_path).Length > 256 * 1024) return _entries;
                using var input = File.OpenRead(_path);
                _entries = (JsonSerializer.Deserialize<List<Entry>>(input) ?? [])
                    .Where(entry => entry is not null && IsValid(entry.Query)).Take(Limit).ToList();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                // This optional index must never prevent use of the address bar.
                Diagnostics.Log("WARN", $"Recent searches could not be loaded: {ex.GetType().Name}");
            }
            return _entries;
        }
    }

    private void Save(bool requirePersistence = false)
    {
        var temp = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                JsonSerializer.Serialize(output, Entries);
            File.Move(temp, _path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Diagnostics.Log("WARN", $"Recent searches could not be saved: {ex.GetType().Name}");
            if (requirePersistence) throw;
        }
        finally
        {
            try { if (File.Exists(temp)) File.Delete(temp); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }
}
