using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Text.Json;

namespace Meridian.Shell;

public sealed record HistoryEntry(string Title, string Url, DateTime VisitedUtc, bool Deleted = false);

public sealed class BookmarkEntry : INotifyPropertyChanged
{
    private string _title;
    public string Title { get => _title; set { _title = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Title))); } }
    public string Url { get; set; }
    public event PropertyChangedEventHandler? PropertyChanged;

    public BookmarkEntry(string title, string url)
    {
        _title = title;
        Url = url;
    }
}

public sealed record SessionState(List<string> TabUrls, int ActiveIndex, bool RestoreSessionOnLaunch = true);

public sealed class DownloadItem : INotifyPropertyChanged
{
    private string _status = "Downloading";
    public string FileName { get; }
    public string FilePath { get; }
    public string Url { get; }
    public Action? CancelAction { get; set; }
    public DateTimeOffset AddedUtc { get; } = DateTimeOffset.UtcNow;
    public string Status { get => _status; set { _status = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Status))); } }
    public event PropertyChangedEventHandler? PropertyChanged;

    public DownloadItem(string fileName, string filePath, string url)
    {
        FileName = fileName;
        FilePath = filePath;
        Url = url;
    }
}

internal sealed class LocalDataStore
{
    private readonly string _root;
    public string RootDir => _root;
    public bool SafeMode { get; }
    public List<string> StartupWarnings { get; } = [];
    private readonly string _historyPath;
    private readonly string _bookmarksPath;
    private readonly string _sessionPath;
    private readonly string _settingsPath;
    private Dictionary<string, string> _settings = new();
    private AddressSearchHistory? _recentSearches;
    internal AddressSearchHistory RecentSearches => _recentSearches ??= new(_root, SafeMode);

    public List<HistoryEntry> History { get; private set; } = [];
    public ObservableCollection<BookmarkEntry> Bookmarks { get; } = [];
    public ObservableCollection<DownloadItem> Downloads { get; } = [];
    public bool RestoreSessionOnLaunch { get; set; } = true;

    public string GetSetting(string key, string defaultValue = "") =>
        _settings.TryGetValue(key, out var v) ? v : defaultValue;

    public bool GetBoolSetting(string key, bool defaultValue = true) =>
        _settings.TryGetValue(key, out var v) ? v != "0" && !string.Equals(v, "false", StringComparison.OrdinalIgnoreCase) : defaultValue;

    public void SetSetting(string key, string value)
    {
        _settings[key] = value;
        try { File.WriteAllText(_settingsPath, JsonSerializer.Serialize(_settings)); } catch { }
    }

    public void ClearHistory(TimeSpan? maxAge = null)
    {
        RecentSearches.Clear(maxAge);
        if (maxAge is null)
            History.Clear();
        else
        {
            var cutoff = DateTime.UtcNow - maxAge.Value;
            History.RemoveAll(h => h.VisitedUtc >= cutoff);
        }
        try { File.WriteAllText(_historyPath, JsonSerializer.Serialize(History)); } catch { }
    }

    public string GetFaviconCachePath(string pageUrl)
    {
        var host = Uri.TryCreate(pageUrl, UriKind.Absolute, out var u) ? u.Host.ToLowerInvariant() : pageUrl;
        var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(host))).ToLowerInvariant();
        var dir = Path.Combine(_root, "favicons");
        Directory.CreateDirectory(dir);
        return Path.Combine(dir, $"{hash}.ico");
    }

    public string? GetCachedFaviconDataUri(string pageUrl)
    {
        try
        {
            var path = GetFaviconCachePath(pageUrl);
            if (!File.Exists(path)) return null;
            var bytes = File.ReadAllBytes(path);
            if (bytes.Length == 0) return null;
            return "data:image/png;base64," + Convert.ToBase64String(bytes);
        }
        catch { return null; }
    }

    public async Task CacheFaviconAsync(string pageUrl, Uri faviconUri)
    {
        try
        {
            var path = GetFaviconCachePath(pageUrl);
            if (File.Exists(path)) return;
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
            var bytes = await http.GetByteArrayAsync(faviconUri);
            if (bytes.Length > 0 && bytes.Length < 512 * 1024)
                await File.WriteAllBytesAsync(path, bytes);
        }
        catch { }
    }

    public LocalDataStore(string? rootDir = null, bool safeMode = false)
    {
        SafeMode = safeMode;
        _root = rootDir ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Meridian", "Shell");
        Directory.CreateDirectory(_root);
        _historyPath = Path.Combine(_root, "history.json");
        _bookmarksPath = Path.Combine(_root, "bookmarks.json");
        _sessionPath = Path.Combine(_root, "session.json");
        _settingsPath = Path.Combine(_root, "settings.json");
        if (!SafeMode)
        {
            _settings = LoadJsonOrQuarantine(_settingsPath, new Dictionary<string, string>());
            Load();
            RemoveStartPageEntries();
        }
        else
        {
            SeedDefaultBookmarks();
        }
    }

    private T LoadJsonOrQuarantine<T>(string path, T fallback) where T : class
    {
        if (!File.Exists(path)) return fallback;
        try
        {
            var text = File.ReadAllText(path);
            var val = JsonSerializer.Deserialize<T>(text);
            if (val is not null) return val;
            throw new InvalidDataException("Deserialized null.");
        }
        catch (Exception ex)
        {
            try
            {
                var badPath = $"{path}.bad-{DateTime.Now:yyyyMMddHHmmss}";
                File.Move(path, badPath, overwrite: true);
                StartupWarnings.Add($"{Path.GetFileName(path)} was corrupt and moved to {Path.GetFileName(badPath)}");
                Diagnostics.LogException($"LoadJsonOrQuarantine({Path.GetFileName(path)})", ex);
            }
            catch { }
            return fallback;
        }
    }

    private void Load()
    {
        try
        {
            if (File.Exists(_historyPath))
                History = JsonSerializer.Deserialize<List<HistoryEntry>>(File.ReadAllText(_historyPath)) ?? [];
            if (File.Exists(_bookmarksPath))
            {
                var list = JsonSerializer.Deserialize<List<BookmarkEntry>>(File.ReadAllText(_bookmarksPath)) ?? [];
                foreach (var b in list) Bookmarks.Add(b);
            }
            else
            {
                SeedDefaultBookmarks();
            }
        }
        catch { }
    }

    private void SeedDefaultBookmarks()
    {
        (string Title, string Url)[] defaults =
        [
            ("Wikipedia", "https://www.wikipedia.org"),
            ("Google", "https://www.google.com"),
            ("Bing", "https://www.bing.com"),
            ("GitHub", "https://github.com"),
            ("MDN", "https://developer.mozilla.org"),
            ("Weather", "https://weather.com"),
            ("Stack Overflow", "https://stackoverflow.com"),
            ("BBC", "https://www.bbc.com")
        ];
        foreach (var (t, u) in defaults)
            Bookmarks.Add(new BookmarkEntry(t, u));
        SaveJson(_bookmarksPath, Bookmarks);
    }

    public void RecordVisit(string title, string url)
    {
        if (string.IsNullOrWhiteSpace(url) ||
            url.StartsWith("data:", StringComparison.OrdinalIgnoreCase) ||
            IsStartPageUrl(url))
            return;
        History.Insert(0, new HistoryEntry(string.IsNullOrWhiteSpace(title) ? url : title, url, DateTime.UtcNow));
        if (History.Count > 1000) History.RemoveRange(1000, History.Count - 1000);
        SaveJson(_historyPath, History);
    }

    public IEnumerable<HistoryEntry> SearchHistory(string query) =>
        string.IsNullOrWhiteSpace(query)
            ? History.Where(h => !h.Deleted && !IsStartPageEntry(h)).Take(100)
            : History.Where(h => !h.Deleted && !IsStartPageEntry(h) &&
                                 (h.Title.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                                  h.Url.Contains(query, StringComparison.OrdinalIgnoreCase))).Take(100);

    public IEnumerable<HistoryEntry> GetFrequentlyVisited(int count) =>
        History.Where(h => !h.Deleted && !IsStartPageEntry(h))
            .GroupBy(h => Uri.TryCreate(h.Url, UriKind.Absolute, out var uri)
                ? uri.GetLeftPart(UriPartial.Authority)
                : h.Url, StringComparer.OrdinalIgnoreCase)
            .Select(group => new
            {
                Entry = group.OrderByDescending(h => h.VisitedUtc).First(),
                Visits = group.Count(),
                LastVisitedUtc = group.Max(h => h.VisitedUtc)
            })
            .OrderByDescending(site => site.Visits)
            .ThenByDescending(site => site.LastVisitedUtc)
            .Take(count)
            .Select(site => site.Entry);

    public void RemoveStartPageEntries()
    {
        var changed = false;
        History = History.Select(entry =>
        {
            if (entry.Deleted || !IsStartPageEntry(entry)) return entry;
            changed = true;
            return entry with { Deleted = true };
        }).ToList();
        if (changed) SaveJson(_historyPath, History);
    }

    private static bool IsStartPageEntry(HistoryEntry entry) =>
        string.Equals(entry.Title, "Start Page", StringComparison.OrdinalIgnoreCase) ||
        IsStartPageUrl(entry.Url);

    private static bool IsStartPageUrl(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || !uri.IsFile)
            return false;
        return string.Equals(Path.GetFileName(uri.LocalPath), "startpage.html", StringComparison.OrdinalIgnoreCase);
    }

    public void ClearHistory()
    {
        History.Clear();
        SaveJson(_historyPath, History);
    }

    public BookmarkEntry AddBookmark(string title, string url)
    {
        var entry = new BookmarkEntry(string.IsNullOrWhiteSpace(title) ? url : title, url);
        Bookmarks.Add(entry);
        SaveJson(_bookmarksPath, Bookmarks);
        return entry;
    }

    public void RemoveBookmark(BookmarkEntry entry)
    {
        Bookmarks.Remove(entry);
        SaveJson(_bookmarksPath, Bookmarks);
    }

    public void RenameBookmark(BookmarkEntry entry, string newTitle)
    {
        entry.Title = newTitle;
        SaveJson(_bookmarksPath, Bookmarks);
    }

    public void SaveSession(IEnumerable<string> urls, int activeIndex)
    {
        if (!RestoreSessionOnLaunch) return;
        var state = new SessionState(urls.ToList(), activeIndex, RestoreSessionOnLaunch);
        SaveJson(_sessionPath, state);
    }

    public SessionState? LoadSession()
    {
        try
        {
            if (!File.Exists(_sessionPath)) return null;
            return JsonSerializer.Deserialize<SessionState>(File.ReadAllText(_sessionPath));
        }
        catch { return null; }
    }

    private static void SaveJson<T>(string path, T data)
    {
        try { File.WriteAllText(path, JsonSerializer.Serialize(data)); }
        catch { }
    }
}
