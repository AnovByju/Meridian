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

    public void ClearHistory(TimeSpan? maxAge = null, bool requirePersistence = false)
    {
        RecentSearches.Clear(maxAge, requirePersistence);
        if (maxAge is null)
            History.Clear();
        else
        {
            var cutoff = DateTime.UtcNow - maxAge.Value;
            History.RemoveAll(h => h.VisitedUtc >= cutoff);
        }
        if (requirePersistence) File.WriteAllText(_historyPath, JsonSerializer.Serialize(History));
        else SaveJson(_historyPath, History);
    }

    public string GetFaviconCachePath(string pageUrl)
    {
        var host = Uri.TryCreate(pageUrl, UriKind.Absolute, out var u) ? u.Host.ToLowerInvariant() : pageUrl;
        var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(host))).ToLowerInvariant();
        var dir = Path.Combine(_root, "favicons");
        Directory.CreateDirectory(dir);
        return Path.Combine(dir, $"{hash}.ico");
    }

    private static readonly string YouTubeStartPageIcon = "data:image/svg+xml;base64," +
        Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(
            """<svg xmlns="http://www.w3.org/2000/svg" width="64" height="64" viewBox="0 0 64 64"><rect x="4" y="13" width="56" height="38" rx="11" fill="#ff0033"/><path d="M27 23.8 43 32 27 40.2Z" fill="white"/></svg>"""));

    private static bool HasYouTubeStartPageIcon(string pageUrl) =>
        Uri.TryCreate(pageUrl, UriKind.Absolute, out var page) && page.Scheme is "http" or "https" &&
        page.IdnHost.ToLowerInvariant() is "youtube.com" or "www.youtube.com" or "m.youtube.com" or "youtu.be" or "www.youtu.be";

    public string? GetCachedFaviconDataUri(string pageUrl)
    {
        // A branded local icon also repairs installations with an older mixed-up cache entry.
        if (HasYouTubeStartPageIcon(pageUrl)) return YouTubeStartPageIcon;
        try
        {
            var path = GetFaviconCachePath(pageUrl);
            if (!File.Exists(path)) return null;
            if (new FileInfo(path).Length >= FaviconByteLimit) return null;
            var bytes = File.ReadAllBytes(path);
            var mime = FaviconMimeType(bytes);
            return mime is null ? null : $"data:{mime};base64,{Convert.ToBase64String(bytes)}";
        }
        catch { return null; }
    }

    private const int FaviconByteLimit = 512 * 1024;

    private static string? FaviconMimeType(byte[] bytes)
    {
        ReadOnlySpan<byte> data = bytes;
        if (data.Length < 6 || data.Length >= FaviconByteLimit) return null;
        if (data.StartsWith(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 })) return "image/png";
        if (data.StartsWith(new byte[] { 0, 0, 1, 0 })) return "image/x-icon";
        if (data.StartsWith(new byte[] { 255, 216, 255 })) return "image/jpeg";
        if (data.StartsWith("GIF87a"u8) || data.StartsWith("GIF89a"u8)) return "image/gif";
        if (data.Length >= 12 && data.StartsWith("RIFF"u8) && data[8..].StartsWith("WEBP"u8)) return "image/webp";
        if (data.StartsWith("BM"u8)) return "image/bmp";
        // Preserve real SVGs, not HTML error pages or unsupported downloads.
        try
        {
            using var stream = new MemoryStream(bytes, writable: false);
            using var xml = System.Xml.XmlReader.Create(stream, new System.Xml.XmlReaderSettings
            {
                DtdProcessing = System.Xml.DtdProcessing.Prohibit, XmlResolver = null,
                MaxCharactersInDocument = FaviconByteLimit
            });
            xml.MoveToContent();
            return xml.LocalName == "svg" && xml.NamespaceURI == "http://www.w3.org/2000/svg"
                ? "image/svg+xml" : null;
        }
        catch (System.Xml.XmlException) { return null; }
    }

    private static readonly HttpClient FaviconClient = new(new HttpClientHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        UseDefaultCredentials = false,
        AutomaticDecompression = System.Net.DecompressionMethods.None
    }) { Timeout = Timeout.InfiniteTimeSpan };

    public async Task CacheFaviconAsync(string pageUrl, Uri faviconUri)
    {
        if (SafeMode || HasYouTubeStartPageIcon(pageUrl) ||
            !Uri.TryCreate(pageUrl, UriKind.Absolute, out var page) ||
            !faviconUri.IsAbsoluteUri || faviconUri.Scheme is not ("https" or "http") ||
            !string.IsNullOrEmpty(faviconUri.UserInfo) ||
            !page.Scheme.Equals(faviconUri.Scheme, StringComparison.OrdinalIgnoreCase) ||
            !page.IdnHost.Equals(faviconUri.IdnHost, StringComparison.OrdinalIgnoreCase) ||
            page.Port != faviconUri.Port)
            return;

        string? temp = null;
        try
        {
            var path = GetFaviconCachePath(pageUrl);
            if (File.Exists(path) && GetCachedFaviconDataUri(pageUrl) is not null) return;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            using var response = await FaviconClient.GetAsync(faviconUri, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            if (!response.IsSuccessStatusCode || response.Content.Headers.ContentLength is >= FaviconByteLimit)
                return;
            await using var input = await response.Content.ReadAsStreamAsync(timeout.Token);
            using var output = new MemoryStream();
            var buffer = new byte[8192];
            for (int read; (read = await input.ReadAsync(buffer, timeout.Token)) != 0;)
            {
                if (output.Length + read >= FaviconByteLimit) return;
                output.Write(buffer, 0, read);
            }
            var bytes = output.ToArray();
            if (FaviconMimeType(bytes) is null) return;
            temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            await File.WriteAllBytesAsync(temp, bytes, timeout.Token);
            File.Move(temp, path, overwrite: true);
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException or UnauthorizedAccessException)
        { /* An icon is optional; browsing and bookmarks still work. */ }
        finally
        {
            if (temp is not null)
            {
                try { File.Delete(temp); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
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
        var state = new SessionState(urls.Select(WorkspaceSessions.NormalizeUrl).ToList(), activeIndex, RestoreSessionOnLaunch);
        SaveJson(_sessionPath, state);
    }

    internal void ForgetLegacySession() => File.Delete(_sessionPath);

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
