namespace Meridian.Core.Engine;

[Flags]
public enum EngineCapabilities
{
    None = 0, ScriptInjection = 1, PreviewCapture = 2, RequestFiltering = 4,
    PerProfileIsolation = 8, PrivateMode = 16, DevTools = 32, MediaMute = 64, Printing = 128,
}

/// <summary>Private profiles must never touch disk: the engine gets an ephemeral data folder.</summary>
public enum ProfileKind { Persistent, Private }

public sealed record TabEngineOptions(
    string ProfileId,
    ProfileKind Kind,
    string? UserDataFolder,          // null for Private
    Uri? InitialUri = null,
    string? UserAgent = null,
    IRequestFilter? RequestFilter = null, bool UseStartPageBackgrounds = true,
    string TrackingPreference = "balanced");

public sealed record TabState(
    Uri? Uri, string Title, bool CanGoBack, bool CanGoForward,
    bool IsLoading, bool IsAudible, bool IsMuted, Uri? FaviconUri, bool LoadedOverHttps = false)
{
    public static readonly TabState Empty = new(null, "", false, false, false, false, false, null);
}

public enum NewWindowDisposition { ForegroundTab, BackgroundTab, Window, Popup }
public enum PermissionKind { Camera, Microphone, Geolocation, Notifications, Clipboard, Other }
public enum PermissionDecision { Ask, Allow, Deny }
public enum ResourceKind { Document, Script, Stylesheet, Image, Media, Font, Xhr, WebSocket, Other }
public enum FilterAction { Allow, Block, UpgradeToHttps }

public sealed class TabStateChangedEventArgs(TabState state) : EventArgs { public TabState State { get; } = state; }
public sealed class NavigationStartingEventArgs(Uri uri, bool userInitiated) : EventArgs
{ public Uri Uri { get; } = uri; public bool IsUserInitiated { get; } = userInitiated; public bool Cancel { get; set; } }
public sealed class LoadCompletedEventArgs(Uri uri, string title, bool success) : EventArgs
{ public Uri Uri { get; } = uri; public string Title { get; } = title; public bool Success { get; } = success; }
public sealed class NewWindowRequestedEventArgs(Uri uri, NewWindowDisposition disposition) : EventArgs
{ public Uri Uri { get; } = uri; public NewWindowDisposition Disposition { get; } = disposition; public bool Handled { get; set; } }
public enum DownloadTermination { Failed, Canceled, UnsafeFile, BlockedByPolicy, SecurityCheckFailed }
public sealed record DownloadTransferControls(Action Pause, Action Resume, Action Cancel);
public sealed class DownloadRequestedEventArgs(Uri uri, string suggestedName) : EventArgs
{
    public Uri Uri { get; } = uri;
    public Uri? SourcePageUri { get; init; }
    public string SuggestedName { get; } = suggestedName;
    public bool Cancel { get; set; }
    public bool SuppressDefaultUi { get; set; }
    public string? ResultPath { get; set; }
    public Action? OnCompleted { get; set; }
    public Action? OnInterrupted { get; set; }
    public Action<DownloadTermination>? OnTerminated { get; set; }
    public Action<bool>? OnBrowserFinalizationDelayed { get; set; }
    public Func<bool>? OnResuming { get; set; }
    public Action<long, long?>? OnProgress { get; set; }
    public Action<DownloadTransferControls>? OnTransferControls { get; set; }
    public Action<bool>? OnPaused { get; set; }
}
public sealed class PermissionRequestedEventArgs(string origin, PermissionKind kind) : EventArgs
{ public string Origin { get; } = origin; public PermissionKind Kind { get; } = kind; public PermissionDecision Decision { get; set; } = PermissionDecision.Ask; }

/// <summary>Engine-agnostic request filter. Content blocking, tracker stats and HTTPS upgrade all plug in here,
/// so WebView2 today and WebKit later share one rule engine.</summary>
public interface IRequestFilter { FilterVerdict Evaluate(in RequestInfo request); }
public readonly record struct RequestInfo(Uri Url, Uri? PageUrl, ResourceKind Kind, bool IsThirdParty);
public readonly record struct FilterVerdict(FilterAction Action, string? RuleId = null, string? TrackerDomain = null)
{ public static readonly FilterVerdict Allow = new(FilterAction.Allow); }
