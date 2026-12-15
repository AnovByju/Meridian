namespace Meridian.Core.Engine;

/// <summary>
/// One browser tab's web surface. The shell never touches CoreWebView2 (or WebKit) directly,
/// so engines are swappable. Keep this interface small: every member is a promise every engine must keep.
/// </summary>
public interface IBrowserTabEngine : IAsyncDisposable
{
    string EngineId { get; }
    EngineCapabilities Capabilities { get; }
    TabState State { get; }

    /// <summary>The UI element to place in the tab host (e.g. a WinUI WebView2 control). Shell casts it.</summary>
    object Surface { get; }

    Task InitializeAsync(TabEngineOptions options, CancellationToken ct = default);
    Task NavigateAsync(Uri uri, CancellationToken ct = default);
    void GoBack();
    void GoForward();
    void Reload(bool bypassCache = false);
    void Stop();

    /// <summary>Runs JS in the page and returns the result as a JSON string (WebView2's native shape).</summary>
    Task<string> ExecuteScriptAsync(string script, CancellationToken ct = default);

    /// <summary>PNG bytes for tab overview thumbnails.</summary>
    Task<byte[]> CapturePreviewAsync(CancellationToken ct = default);

    Task SetMutedAsync(bool muted, CancellationToken ct = default);
    Task<bool> TrySuspendAsync(CancellationToken ct = default);
    void SetBackgroundMemoryMode(bool low);

    event EventHandler<TabStateChangedEventArgs>? StateChanged;
    event EventHandler<NavigationStartingEventArgs>? NavigationStarting;
    event EventHandler<LoadCompletedEventArgs>? LoadCompleted;
    event EventHandler<NewWindowRequestedEventArgs>? NewWindowRequested;
    event EventHandler<DownloadRequestedEventArgs>? DownloadRequested;
    event EventHandler<PermissionRequestedEventArgs>? PermissionRequested;
    event EventHandler<string>? WebMessageReceived;
}

public interface IEngineFactory
{
    string EngineId { get; }
    EngineCapabilities Capabilities { get; }
    bool IsAvailable(out string? reason);
    Task<IBrowserTabEngine> CreateAsync(TabEngineOptions options, CancellationToken ct = default);
}

public sealed class EngineRegistry
{
    private readonly Dictionary<string, IEngineFactory> _factories = new(StringComparer.OrdinalIgnoreCase);
    public string DefaultEngineId { get; private set; } = "";

    public void Register(IEngineFactory factory, bool makeDefault = false)
    {
        _factories[factory.EngineId] = factory;
        if (makeDefault || DefaultEngineId.Length == 0) DefaultEngineId = factory.EngineId;
    }

    public IEngineFactory Get(string? engineId = null)
    {
        var id = string.IsNullOrEmpty(engineId) ? DefaultEngineId : engineId;
        if (!_factories.TryGetValue(id, out var f)) throw new KeyNotFoundException($"Engine '{id}' not registered.");
        if (!f.IsAvailable(out var why)) throw new InvalidOperationException($"Engine '{id}' unavailable: {why}");
        return f;
    }

    public IEnumerable<IEngineFactory> All => _factories.Values;
}
