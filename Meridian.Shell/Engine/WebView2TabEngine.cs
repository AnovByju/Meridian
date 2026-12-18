using System.Runtime.InteropServices.WindowsRuntime;
using Meridian.Core.Engine;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;
using Windows.Storage.Streams;

namespace Meridian.Shell.Engine;

public sealed class WebView2EngineFactory : IEngineFactory
{
    public const string Id = "webview2";
    private static readonly SemaphoreSlim EnvGate = new(1, 1);
    private static readonly Dictionary<string, CoreWebView2Environment> Environments = new(StringComparer.OrdinalIgnoreCase);

    internal bool PagePinchZoomEnabled { get; set; } = true;
    internal HistorySwipeRoute HistorySwipeMode { get; set; }

    public string EngineId => Id;

    public EngineCapabilities Capabilities =>
        EngineCapabilities.ScriptInjection |
        EngineCapabilities.PreviewCapture |
        EngineCapabilities.RequestFiltering |
        EngineCapabilities.PerProfileIsolation |
        EngineCapabilities.PrivateMode |
        EngineCapabilities.DevTools |
        EngineCapabilities.MediaMute |
        EngineCapabilities.Printing;

    public bool IsAvailable(out string? reason)
    {
        try
        {
            var ver = CoreWebView2Environment.GetAvailableBrowserVersionString();
            if (!string.IsNullOrEmpty(ver))
            {
                reason = null;
                return true;
            }
        }
        catch (Exception ex)
        {
            reason = ex.Message;
            return false;
        }
        reason = "WebView2 runtime not found.";
        return false;
    }

    public static bool ExtensionsEnvironmentEnabled { get; private set; }
    public static string LastExtensionInitError { get; private set; } = "";

    public static async Task<CoreWebView2Environment> GetSharedEnvironmentAsync(string? userDataFolder, CancellationToken ct)
    {
        await EnvGate.WaitAsync(ct);
        try
        {
            var key = userDataFolder is null ? "" : Path.GetFullPath(userDataFolder);
            if (Environments.TryGetValue(key, out var existing))
                return existing;
            CoreWebView2Environment environment;

            var envOptions = new CoreWebView2EnvironmentOptions { AreBrowserExtensionsEnabled = true };
            try
            {
                environment = await CoreWebView2Environment.CreateWithOptionsAsync(null, userDataFolder, envOptions);
                ExtensionsEnvironmentEnabled = true;
                LastExtensionInitError = "";
            }
            catch (Exception ex)
            {
                LastExtensionInitError = $"HRESULT 0x{ex.HResult:X8}: {ex.Message}";
                Diagnostics.Log("WARN", $"WebView2 extensions init failed ({LastExtensionInitError}); retrying with dedicated folder.");
                var dedicated = string.IsNullOrWhiteSpace(userDataFolder)
                    ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Meridian", "ext_udf")
                    : userDataFolder + "_ext";
                environment = await CoreWebView2Environment.CreateWithOptionsAsync(null, dedicated, envOptions);
                ExtensionsEnvironmentEnabled = true;
            }
            Environments[key] = environment;
            return environment;
        }
        finally
        {
            EnvGate.Release();
        }
    }

    public async Task<IBrowserTabEngine> CreateAsync(TabEngineOptions options, CancellationToken ct = default)
    {
        var engine = new WebView2TabEngine
        {
            PagePinchZoomEnabled = PagePinchZoomEnabled,
            InitialHistorySwipeRoute = HistorySwipeMode
        };
        await engine.InitializeAsync(options, ct);
        return engine;
    }
}

public sealed partial class WebView2TabEngine : IBrowserTabEngine
{
    private readonly MeridianCursorWebView _webView = new();
    private CoreWebView2? _core;
    private bool _pagePinchZoomEnabled = true;

    internal bool PagePinchZoomEnabled
    {
        get => _pagePinchZoomEnabled;
        set
        {
            _pagePinchZoomEnabled = value;
            UpdatePagePinchZoom();
        }
    }

    private void UpdatePagePinchZoom()
    {
        try
        {
            if (_core is not null)
            {
                _core.Settings.IsPinchZoomEnabled = _pagePinchZoomEnabled;
                if (_pageGestureInstalled)
                    _core.PostWebMessageAsString(_pageGestureToken + (_pagePinchZoomEnabled ? ":off" : ":on"));
            }
        }
        catch (Exception ex)
        {
            Diagnostics.Log("WARN", $"WebView2 pinch zoom setting unavailable: {ex.GetType().Name}");
        }
    }
    private TabState _state = TabState.Empty;

    public string EngineId => WebView2EngineFactory.Id;
    internal CoreWebView2Profile? Profile => _core?.Profile;
    public EngineCapabilities Capabilities => new WebView2EngineFactory().Capabilities;
    public TabState State => _state;
    public object Surface => _webView;

    public event EventHandler<TabStateChangedEventArgs>? StateChanged;
    public event EventHandler<NavigationStartingEventArgs>? NavigationStarting;
    public event EventHandler<LoadCompletedEventArgs>? LoadCompleted;
    public event EventHandler<NewWindowRequestedEventArgs>? NewWindowRequested;
    private long _meridianImageDownloadQuietUntil;
    private static bool IsMeridianImageDownload(string? mimeType, string fileName) =>
        mimeType?.StartsWith("image/", StringComparison.OrdinalIgnoreCase) == true ||
        Path.GetExtension(fileName).ToLowerInvariant() is ".png" or ".jpg" or ".jpeg" or ".gif" or ".webp" or ".bmp" or ".avif" or ".svg";

    internal bool NativeDownloadsPanelOpenForTest => _core?.IsDefaultDownloadDialogOpen == true;
    internal void OpenNativeDownloadsPanelForTest() => _core?.OpenDefaultDownloadDialog();
    public event EventHandler<DownloadRequestedEventArgs>? DownloadRequested;
    public event EventHandler<PermissionRequestedEventArgs>? PermissionRequested;
    public event EventHandler<string>? WebMessageReceived;
    public event EventHandler<bool>? FullScreenChanged;
    public bool IsFullScreen => _core?.ContainsFullScreenElement ?? false;
    public Task<string> CallDevToolsProtocolAsync(string method, string parametersJson) =>
        _core is null ? Task.FromResult("") : _core.CallDevToolsProtocolMethodAsync(method, parametersJson).AsTask();

    internal string? PrivacyProfilePath => _core?.Profile.ProfilePath;

    internal void ApplyProfileTrackingPreference(string value)
    {
        if (_core is { } core)
            core.Profile.PreferredTrackingPreventionLevel = ResolveTrackingPreference(value);
    }

    internal async Task ClearProfileBrowsingDataAsync(TimeSpan? historyAge, bool clearSiteData)
    {
        var profile = _core?.Profile ?? throw new InvalidOperationException("No active browser profile is available.");
        var kinds = CoreWebView2BrowsingDataKinds.BrowsingHistory;
        if (clearSiteData)
            kinds |= CoreWebView2BrowsingDataKinds.AllSite |
                     CoreWebView2BrowsingDataKinds.DiskCache |
                     CoreWebView2BrowsingDataKinds.ServiceWorkers;
        if (!clearSiteData && historyAge is { } age)
        {
            var now = DateTime.UtcNow;
            await profile.ClearBrowsingDataAsync(kinds, now - age, now);
        }
        else await profile.ClearBrowsingDataAsync(kinds);
    }

    private static CoreWebView2TrackingPreventionLevel ResolveTrackingPreference(string value) => value switch
    {
        "off" => CoreWebView2TrackingPreventionLevel.None,
        "basic" => CoreWebView2TrackingPreventionLevel.Basic,
        "strict" => CoreWebView2TrackingPreventionLevel.Strict,
        _ => CoreWebView2TrackingPreventionLevel.Balanced
    };

    public async Task InitializeAsync(TabEngineOptions options, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var userDataFolder = options.Kind == ProfileKind.Private ? null : options.UserDataFolder;
        var env = await WebView2EngineFactory.GetSharedEnvironmentAsync(userDataFolder, ct);
        await _webView.EnsureCoreWebView2Async(env);
        _core = _webView.CoreWebView2;
        InstallPageContextMenus(_core);
        await InstallFullscreenVideoCursorAsync(_core);
        UpdatePagePinchZoom();
        _core.ContainsFullScreenElementChanged += (_, _) =>
            FullScreenChanged?.Invoke(this, _core.ContainsFullScreenElement);
        if (options.UseStartPageBackgrounds)
            _core.SetVirtualHostNameToFolderMapping(
            "meridian.backgrounds",
            StartPageManager.GetBackgroundsDir(options.ProfileId),
            CoreWebView2HostResourceAccessKind.Allow);

        if (!string.IsNullOrEmpty(options.UserAgent))
            _core.Settings.UserAgent = options.UserAgent;

        _core.Profile.PreferredTrackingPreventionLevel = ResolveTrackingPreference(options.TrackingPreference);

        ulong? latestNavigation = null;
        _core.NavigationStarting += (_, e) =>
        {
            if (!Uri.TryCreate(e.Uri, UriKind.Absolute, out var uri)) return;
            var args = new NavigationStartingEventArgs(uri, e.IsUserInitiated);
            NavigationStarting?.Invoke(this, args);
            e.Cancel = args.Cancel;
            if (!args.Cancel) latestNavigation = e.NavigationId;
            UpdateState(_state with { IsLoading = !args.Cancel, LoadedOverHttps = args.Cancel && _state.LoadedOverHttps });
        };

        // SourceChanged fires when Chromium commits the address, before the
        // document can spend time painting or loading subresources.
        _core.SourceChanged += (_, changed) =>
        {
            if (Uri.TryCreate(_core.Source, UriKind.Absolute, out var source) && (source != _state.Uri || changed.IsNewDocument))
                UpdateState(_state with { Uri = source, FaviconUri = changed.IsNewDocument ? null : _state.FaviconUri });
        };

        _core.NavigationCompleted += (_, e) =>
        {
            var uri = Uri.TryCreate(_core.Source, UriKind.Absolute, out var u) ? u : null;
            UpdateState(_state with
            {
                Uri = uri,
                FaviconUri = uri == _state.Uri ? _state.FaviconUri : null,
                Title = _core.DocumentTitle,
                CanGoBack = _core.CanGoBack,
                CanGoForward = _core.CanGoForward,
                IsLoading = false,
                LoadedOverHttps = e.NavigationId == latestNavigation && e.IsSuccess && uri?.Scheme == Uri.UriSchemeHttps
            });
            if (uri is not null)
                LoadCompleted?.Invoke(this, new LoadCompletedEventArgs(uri, _core.DocumentTitle, e.IsSuccess));
        };

        _core.DocumentTitleChanged += (_, _) =>
            UpdateState(_state with { Title = _core.DocumentTitle });

        _core.FaviconChanged += (_, _) =>
        {
            if (!Uri.TryCreate(_core.Source, UriKind.Absolute, out var document) || document != _state.Uri) return;
            var fav = Uri.TryCreate(_core.FaviconUri, UriKind.Absolute, out var f) ? f : null;
            UpdateState(_state with { FaviconUri = fav });
        };

        _core.HistoryChanged += (_, _) =>
            UpdateState(_state with { CanGoBack = _core.CanGoBack, CanGoForward = _core.CanGoForward });

        _core.IsMutedChanged += (_, _) =>
            UpdateState(_state with { IsMuted = _core.IsMuted });

        _core.IsDocumentPlayingAudioChanged += (_, _) =>
            UpdateState(_state with { IsAudible = _core.IsDocumentPlayingAudio });

        _core.ProcessFailed += (_, e) =>
            Diagnostics.Log("WebView2.ProcessFailed", $"Kind={e.ProcessFailedKind} Reason={e.Reason} ExitCode={e.ExitCode}");

        _core.NewWindowRequested += OnPopupRequested;
        _core.WindowCloseRequested += (_, _) => PopupCloseRequested?.Invoke();

        _core.IsDefaultDownloadDialogOpenChanged += (_, _) =>
        {
            // Save Image As may ask Chromium to reopen its download bubble after
            // DownloadStarting. Close only that native surface, never the transfer.
            if (DownloadRequested is not null && Environment.TickCount64 < _meridianImageDownloadQuietUntil &&
                _core.IsDefaultDownloadDialogOpen)
                _core.CloseDefaultDownloadDialog();
        };
        _core.DownloadStarting += (_, e) =>
        {
            var download = e.DownloadOperation;
            var handler = DownloadRequested;
            if (handler is null) return;
            // The operation is still valid even if an image URI is missing or
            // can't be represented by System.Uri. Keep it on Meridian's route.
            e.Handled = true;
            var uri = Uri.TryCreate(download.Uri, UriKind.Absolute, out var parsed)
                ? parsed : _state.Uri ?? new Uri("about:blank");
            var name = Path.GetFileName(e.ResultFilePath);
            if (System.Net.Http.Headers.ContentDispositionHeaderValue.TryParse(download.ContentDisposition, out var disposition))
            {
                // The suggested Windows path can already be numbered against an
                // unrelated folder. Prefer the response's filename when supplied.
                var headerName = (disposition.FileNameStar ?? disposition.FileName)?.Trim('"');
                if (!string.IsNullOrWhiteSpace(headerName)) name = headerName;
            }
            var args = new DownloadRequestedEventArgs(uri, name)
            {
                // Track the preceding page, not the attachment returned by its navigation.
                SourcePageUri = _state.Uri
            };
            handler(this, args);
            e.Handled = args.SuppressDefaultUi;
            if (args.SuppressDefaultUi && IsMeridianImageDownload(download.MimeType, name))
                _meridianImageDownloadQuietUntil = Environment.TickCount64 + 8000;
            e.Cancel = args.Cancel;
            if (args.Cancel) return;
            if (!string.IsNullOrEmpty(args.ResultPath))
                e.ResultFilePath = args.ResultPath;

            if (args.OnCompleted is not { } completed) return;
            bool terminal = false, pauseRequested = false, paused = false;
            bool interrupted = false, notifiedInterruption = false;
            bool cancelRequested = false;
            Microsoft.UI.Dispatching.DispatcherQueueTimer? finalStateCheck = null;
            int finalChecksRemaining = 120;
            int stateReadFailures = 0;
            long? allBytesSince = null;
            bool browserFinalizationDelayed = false;

            download.StateChanged += OnDownloadStateChanged;
            if (args.OnProgress is not null)
                download.BytesReceivedChanged += OnBytesReceivedChanged;
            args.OnTransferControls?.Invoke(new DownloadTransferControls(
                () => OnUiThread(PauseDownload), () => OnUiThread(ResumeDownload), () => OnUiThread(CancelDownload)));
            // Read initial state after the subscriptions are in place so a fast
            // completion does not depend on a single early event delivery.
            OnDownloadStateChanged(download, EventArgs.Empty);

            void OnUiThread(Action action)
            {
                void Guarded()
                {
                    if (terminal) return;
                    try { action(); }
                    catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException)
                    {
                        pauseRequested = false;
                        Diagnostics.Log("WARN", $"Download control unavailable ({ex.GetType().Name})");
                    }
                }
                if (_webView.DispatcherQueue.HasThreadAccess) Guarded();
                else _webView.DispatcherQueue.TryEnqueue(Guarded);
            }

            void PauseDownload()
            {
                if (paused || pauseRequested || interrupted || cancelRequested ||
                    download.State != CoreWebView2DownloadState.InProgress) return;
                pauseRequested = true;
                download.Pause();
                if (download.State == CoreWebView2DownloadState.Interrupted)
                    OnDownloadStateChanged(download, EventArgs.Empty);
            }

            void ResumeDownload()
            {
                if (cancelRequested || !interrupted || !download.CanResume ||
                    download.State != CoreWebView2DownloadState.Interrupted) return;
                download.Resume();
                if (download.State == CoreWebView2DownloadState.InProgress)
                    OnDownloadStateChanged(download, EventArgs.Empty);
            }

            void CancelDownload()
            {
                if (terminal || cancelRequested || download.State == CoreWebView2DownloadState.Completed) return;
                cancelRequested = true;
                pauseRequested = false;
                try { download.Cancel(); }
                catch (InvalidOperationException) when (download.State == CoreWebView2DownloadState.Interrupted) { }
                catch (System.Runtime.InteropServices.COMException) when (download.State == CoreWebView2DownloadState.Interrupted) { }
                catch { cancelRequested = false; throw; }
                // On some runtime versions cancelling a paused item leaves its
                // state Interrupted, so there is no second StateChanged event.
                if (!terminal && download.State != CoreWebView2DownloadState.Completed)
                    FinishInterrupted(download);
            }

            void NotifyInterrupted()
            {
                if (notifiedInterruption) return;
                notifiedInterruption = true;
                args.OnInterrupted?.Invoke();
            }

            DownloadTermination GetInterruption(CoreWebView2DownloadOperation sender)
            {
                if (cancelRequested) return DownloadTermination.Canceled;
                var reason = sender.InterruptReason;
                Diagnostics.Log("WARN", $"Download interrupted ({reason})");
                return reason switch
                {
                    CoreWebView2DownloadInterruptReason.FileMalicious => DownloadTermination.UnsafeFile,
                    CoreWebView2DownloadInterruptReason.FileBlockedByPolicy => DownloadTermination.BlockedByPolicy,
                    CoreWebView2DownloadInterruptReason.FileSecurityCheckFailed => DownloadTermination.SecurityCheckFailed,
                    CoreWebView2DownloadInterruptReason.UserCanceled when !pauseRequested && !paused => DownloadTermination.Canceled,
                    _ => DownloadTermination.Failed
                };
            }

            void FinishInterrupted(CoreWebView2DownloadOperation sender, DownloadTermination reason = DownloadTermination.Failed)
            {
                if (terminal) return;
                terminal = true;
                StopObserving(sender);
                NotifyInterrupted();
                args.OnTerminated?.Invoke(cancelRequested ? DownloadTermination.Canceled : reason);
            }

            void OnBytesReceivedChanged(CoreWebView2DownloadOperation sender, object _)
            {
                if (!terminal && !cancelRequested && !paused &&
                    sender.State == CoreWebView2DownloadState.InProgress) ReportProgress(sender);
            }

            void ReportProgress(CoreWebView2DownloadOperation sender)
            {
                var total = sender.TotalBytesToReceive;
                var received = sender.BytesReceived;
                args.OnProgress?.Invoke(received, total is > 0 ? total : null);
                // Some downloads have no content length. Use the same bounded native
                // reconciliation for all transfers, and renew the window on progress.
                finalChecksRemaining = 120;
                if (total > 0 && received >= total)
                    allBytesSince ??= Environment.TickCount64;
                else
                    ResetBrowserFinalization();
                if (finalStateCheck is null)
                {
                    finalStateCheck = _webView.DispatcherQueue.CreateTimer();
                    finalStateCheck.Interval = TimeSpan.FromSeconds(1);
                    finalStateCheck.Tick += CheckFinalState;
                    finalStateCheck.Start();
                }
            }

            void CheckFinalState(Microsoft.UI.Dispatching.DispatcherQueueTimer timer, object _)
            {
                if (terminal || (allBytesSince is null && --finalChecksRemaining <= 0))
                { StopFinalStateCheck(); return; }
                try
                {
                    var current = download.State;
                    stateReadFailures = 0;
                    if (current != CoreWebView2DownloadState.InProgress)
                    {
                        OnDownloadStateChanged(download, EventArgs.Empty);
                        return;
                    }
                    // A late or dropped byte notification must not turn a fully
                    // received transfer into an unobserved download.
                    if (allBytesSince is null && download.TotalBytesToReceive is > 0 &&
                        download.BytesReceived >= download.TotalBytesToReceive)
                        ReportProgress(download);
                    if (!browserFinalizationDelayed && allBytesSince is long since &&
                        Environment.TickCount64 - since >= 15_000)
                    {
                        // Content-Length is not approval to publish. WebView2 alone
                        // owns security review and the final completion verdict.
                        browserFinalizationDelayed = true;
                        timer.Interval = TimeSpan.FromSeconds(5);
                        args.OnBrowserFinalizationDelayed?.Invoke(true);
                        Diagnostics.Log("WARN", "Download bytes received; WebView2 completion is still pending");
                    }
                }
                catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException)
                {
                    // If WebView2 has disposed the native operation, no future state event will
                    // arrive. Allow a brief transient failure before settling the progress row.
                    if (!terminal && ++stateReadFailures >= 3) FinishInterrupted(download);
                }
            }

            void ResetBrowserFinalization()
            {
                allBytesSince = null;
                if (!browserFinalizationDelayed) return;
                browserFinalizationDelayed = false;
                if (finalStateCheck is { } timer) timer.Interval = TimeSpan.FromSeconds(1);
                args.OnBrowserFinalizationDelayed?.Invoke(false);
            }

            void StopFinalStateCheck()
            {
                if (finalStateCheck is not { } timer) return;
                finalStateCheck = null;
                timer.Stop();
                timer.Tick -= CheckFinalState;
            }

            void StopObserving(CoreWebView2DownloadOperation sender)
            {
                StopFinalStateCheck();
                try { sender.StateChanged -= OnDownloadStateChanged; }
                catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException) { }
                if (args.OnProgress is not null)
                {
                    try { sender.BytesReceivedChanged -= OnBytesReceivedChanged; }
                    catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException) { }
                }
            }

            void OnDownloadStateChanged(CoreWebView2DownloadOperation sender, object _)
            {
                if (terminal) return;
                switch (sender.State)
                {
                    case CoreWebView2DownloadState.Completed:
                        terminal = true;
                        StopObserving(sender);
                        completed();
                        break;
                    case CoreWebView2DownloadState.Interrupted:
                        StopFinalStateCheck();
                        ResetBrowserFinalization();
                        var reason = !interrupted || cancelRequested ? GetInterruption(sender) : DownloadTermination.Failed;
                        if (reason != DownloadTermination.Failed || !sender.CanResume)
                        {
                            FinishInterrupted(sender, reason);
                            break;
                        }
                        if (interrupted) break;
                        interrupted = true;
                        if (pauseRequested)
                        {
                            pauseRequested = false;
                            paused = true;
                            args.OnPaused?.Invoke(true);
                        }
                        else NotifyInterrupted();
                        break;
                    case CoreWebView2DownloadState.InProgress:
                        if (interrupted)
                        {
                            interrupted = false;
                            if (args.OnResuming is { } resume && !resume())
                            {
                                CancelDownload();
                                break;
                            }
                            notifiedInterruption = false;
                            if (paused)
                            {
                                paused = false;
                                args.OnPaused?.Invoke(false);
                            }
                        }
                        ReportProgress(sender);
                        break;
                }
            }
        };

        _core.PermissionRequested += (_, e) =>
        {
            var kind = e.PermissionKind switch
            {
                CoreWebView2PermissionKind.Camera => PermissionKind.Camera,
                CoreWebView2PermissionKind.Microphone => PermissionKind.Microphone,
                CoreWebView2PermissionKind.Geolocation => PermissionKind.Geolocation,
                CoreWebView2PermissionKind.Notifications => PermissionKind.Notifications,
                CoreWebView2PermissionKind.ClipboardRead => PermissionKind.Clipboard,
                _ => PermissionKind.Other
            };
            var args = new PermissionRequestedEventArgs(e.Uri, kind);
            PermissionRequested?.Invoke(this, args);
            e.State = args.Decision switch
            {
                PermissionDecision.Allow => CoreWebView2PermissionState.Allow,
                PermissionDecision.Deny => CoreWebView2PermissionState.Deny,
                _ => CoreWebView2PermissionState.Default
            };
        };

        await InstallPageGestureRouteAsync(_core);
        await MiddleClickRoute.AttachAsync(_core, uri =>
            NewWindowRequested?.Invoke(this, new NewWindowRequestedEventArgs(uri, NewWindowDisposition.BackgroundTab)));
        _core.WebMessageReceived += (_, e) =>
        {
            // A previous document or a page racing a navigation must not send
            // a native UI command on behalf of the current Start Page.
            if (!Uri.TryCreate(e.Source, UriKind.Absolute, out var senderUri) ||
                !Uri.TryCreate(_core.Source, UriKind.Absolute, out var currentUri) ||
                senderUri != currentUri)
                return;

            string message;
            try { message = e.TryGetWebMessageAsString(); }
            catch (ArgumentException) { return; }
            if (!TryReceivePagePinch(message))
                WebMessageReceived?.Invoke(this, message);
        };

        if (options.InitialUri is not null)
            await NavigateAsync(options.InitialUri, ct);
    }

    public Task NavigateAsync(Uri uri, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        _core?.Navigate(uri.AbsoluteUri);
        return Task.CompletedTask;
    }

    public void GoBack() => _core?.GoBack();
    public void GoForward() => _core?.GoForward();

    public void Reload(bool bypassCache = false)
    {
        if (bypassCache)
            _core?.ExecuteScriptAsync("location.reload(true)");
        else
            _core?.Reload();
    }

    public void Stop() => _core?.Stop();

    public async Task<string> ExecuteScriptAsync(string script, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (_core is null) return "null";
        return await _core.ExecuteScriptAsync(script);
    }

    public async Task<byte[]> CapturePreviewAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (_core is null) return [];
        using var stream = new InMemoryRandomAccessStream();
        await _core.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, stream);
        stream.Seek(0);
        var length = checked((uint)stream.Size);
        if (length == 0) return [];
        using var reader = new DataReader(stream);
        var read = await reader.LoadAsync(length);
        return read == length ? ReadPreview(reader, read) : [];

        static byte[] ReadPreview(DataReader reader, uint length)
        {
            var bytes = new byte[length];
            reader.ReadBytes(bytes);
            return bytes;
        }
    }

    internal void SetPreferredColorScheme(bool? dark)
    {
        if (_core is null) return;
        var scheme = dark switch
        {
            true => CoreWebView2PreferredColorScheme.Dark,
            false => CoreWebView2PreferredColorScheme.Light,
            null => CoreWebView2PreferredColorScheme.Auto
        };
        if (_core.Profile.PreferredColorScheme != scheme)
            _core.Profile.PreferredColorScheme = scheme;
    }

    public Task SetMutedAsync(bool muted, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (_core is not null) _core.IsMuted = muted;
        return Task.CompletedTask;
    }

    public async Task<bool> TrySuspendAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (_core is null || await HasActivePictureInPictureAsync()) return false;
        try
        {
            return await _core.TrySuspendAsync();
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            await Task.Delay(250, ct);
            try { return await _core.TrySuspendAsync(); }
            catch { return false; }
        }
    }

    public void SetBackgroundMemoryMode(bool low)
    {
        if (_core is null) return;
        _core.MemoryUsageTargetLevel = low && !_nativePictureInPictureCandidate
            ? CoreWebView2MemoryUsageTargetLevel.Low
            : CoreWebView2MemoryUsageTargetLevel.Normal;
    }

    private void UpdateState(TabState next)
    {
        _state = next;
        StateChanged?.Invoke(this, new TabStateChangedEventArgs(next));
    }

    public ValueTask DisposeAsync()
    {
        _webView.Close();
        return ValueTask.CompletedTask;
    }
}
