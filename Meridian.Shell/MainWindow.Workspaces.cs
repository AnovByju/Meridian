using Microsoft.UI.Xaml;

namespace Meridian.Shell;

public sealed partial class MainWindow
{
    private static readonly Dictionary<string, List<MainWindow>> WorkspaceWindows = new(StringComparer.Ordinal);
    private static bool _quittingWorkspace;
    private readonly WorkspaceWindow? _initialWorkspaceWindow;
    private bool _workspaceReady;
    private BrowserWorkspace? _previousWorkspace;
    private bool _manualRestoreInProgress;

    private void AttachWorkspaceSession()
    {
        if (IsTestRun || Store.SafeMode) return;
        if (!WorkspaceWindows.TryGetValue(_profileId, out var windows))
            WorkspaceWindows[_profileId] = windows = [];
        windows.Add(this);
        Closed += (_, _) =>
        {
            _suspendTimer.Stop();
            _tooltipTimer.Stop();
            if (WorkspaceWindows.TryGetValue(_profileId, out var open))
            {
                if (!_quittingWorkspace && open.Count == 1) PersistWorkspaceSession();
                open.Remove(this);
                if (open.Count == 0) WorkspaceWindows.Remove(_profileId);
                else if (!_quittingWorkspace) open[0].PersistWorkspaceSession();
            }
        };
    }

    private WorkspaceWindow DescribeWorkspaceWindow() =>
        new(Tabs.Select(tab => new WorkspaceTab(
            IsStartPageUri(tab.Engine.State.Uri) ? WorkspaceSessions.StartPage :
            WorkspaceSessions.NormalizeUrl(tab.Engine.State.Uri?.AbsoluteUri),
            WorkspaceSessions.NormalizeGroup(tab.TabGroupName))).ToArray(), TabStrip.SelectedIndex);

    private void PersistWorkspaceSession(bool force = false)
    {
        if (IsTestRun || Store.SafeMode || (_quittingWorkspace && !force) ||
            !WorkspaceWindows.TryGetValue(_profileId, out var windows) ||
            (!force && windows.Any(window => !window._workspaceReady))) return;
        WorkspaceSessions.Save(Store, windows.Where(window => window._workspaceReady)
            .Select(window => window.DescribeWorkspaceWindow()));
    }

    private async Task RestoreWorkspaceWindowAsync(WorkspaceWindow session)
    {
        var restored = new List<BrowserTab>();
        foreach (var tab in session.Tabs)
        {
            var raw = WorkspaceSessions.NormalizeUrl(tab.Url);
            var uri = raw == WorkspaceSessions.StartPage || !Uri.TryCreate(raw, UriKind.Absolute, out var parsed)
                ? StartPageUri : parsed;
            try
            {
                var opened = await OpenTabAsync(uri, activate: false);
                opened.TabGroupName = WorkspaceSessions.NormalizeGroup(tab.Group);
                restored.Add(opened);
            }
            catch (Exception ex)
            {
                Diagnostics.Log("WARN", $"A saved tab could not be reopened: {ex.GetType().Name}");
            }
        }
        if (restored.Count == 0)
            await OpenTabAsync(StartPageUri);
        else
            SelectTab(restored[Math.Clamp(session.Selected, 0, restored.Count - 1)]);
        RestoreOrganizationAfterWindowSession();
    }

    internal void QuitAndSaveWindows()
    {
        if (_quittingWorkspace) return;
        if (!WorkspaceWindows.TryGetValue(_profileId, out _) || IsTestRun) return;
        _quittingWorkspace = true;
        var all = WorkspaceWindows.Values.Select(group => group.ToArray()).ToArray();
        foreach (var group in all)
            group.FirstOrDefault()?.PersistWorkspaceSession(force: true);
        // Close secondary windows first. No process termination, reset, or profile replacement.
        foreach (var group in all)
            foreach (var window in group.Reverse())
                window.Close();
    }

    internal bool CanRestorePreviousWorkspace =>
        _previousWorkspace is { Windows.Length: > 0 } && !_manualRestoreInProgress;

    internal async Task RestorePreviousWorkspaceAsync()
    {
        if (!CanRestorePreviousWorkspace || _previousWorkspace is not { } previous) return;
        _manualRestoreInProgress = true;
        _previousWorkspace = null;
        try
        {
            var profile = GetCurrentProfile();
            foreach (var saved in previous.Windows)
                new MainWindow(profile, trackSession: false, settings: Store, workspaceWindow: saved).Activate();
            await Task.Yield();
        }
        finally { _manualRestoreInProgress = false; }
    }

    private static MainWindow? FindWorkspaceWindow(string profileId) =>
        WorkspaceWindows.TryGetValue(profileId, out var group) ? group.FirstOrDefault() : null;

    internal async Task<bool> VerifyWorkspaceWindowRestoreForTestAsync(Uri first, Uri second)
    {
        if (!IsTestRun) return false;
        var profile = GetCurrentProfile();
        var a = new WorkspaceWindow([new(first.AbsoluteUri, "Research"), new(second.AbsoluteUri, "Research")], 1);
        var b = new WorkspaceWindow([new(first.AbsoluteUri, "Work")], 0);
        var windows = new List<MainWindow>();
        try
        {
            windows.Add(new MainWindow(profile, trackSession: false, settings: Store, workspaceWindow: a));
            windows.Add(new MainWindow(profile, trackSession: false, settings: Store, workspaceWindow: b));
            foreach (var w in windows) w.Activate();
            for (var i = 0; i < 110 && windows.Any(w => !w._workspaceReady || w.ActiveTab?.Engine.State.Uri is null); i++)
                await Task.Delay(100);
            return windows[0].Tabs.Count == 2 && windows[1].Tabs.Count == 1 &&
                windows[0].ActiveTab?.Engine.State.Uri == second &&
                windows[1].ActiveTab?.Engine.State.Uri == first &&
                windows[0].Tabs.All(tab => tab.TabGroupName == "Research") &&
                windows[1].ActiveTab?.TabGroupName == "Work";
        }
        finally
        {
            foreach (var w in windows)
            {
                w._suspendTimer.Stop();
                w._tooltipTimer.Stop();
                w.Close();
            }
            Activate();
        }
    }

    internal static bool VerifyWorkspaceSessionForTest(string root)
    {
        var primary = new LocalDataStore(Path.Combine(root, "one"));
        var another = new LocalDataStore(Path.Combine(root, "two"));
        var sample = new WorkspaceWindow[]
        {
            new([new("https://example.invalid/a", "  Research "), new("about:blank")], 1),
            new([new("https://example.invalid/b", "Work"), new("https://user:secret@example.invalid"),
                 new("javascript:alert(1)")], 12)
        };
        if (!WorkspaceSessions.Save(primary, sample) || WorkspaceSessions.Read(another) is not null ||
            WorkspaceSessions.Read(new LocalDataStore(primary.RootDir)) is not { Windows.Length: 2 } saved)
            return false;
        var launch = saved.Windows;
        return launch[0].Selected == 1 && launch[0].Tabs[0].Group == "Research" &&
            launch[1].Selected == 2 && launch[1].Tabs[0].Url == "https://example.invalid/b" &&
            launch[1].Tabs[0].Group == "Work" && launch[1].Tabs.Skip(1).All(tab => tab.Url == WorkspaceSessions.StartPage);
    }
}
