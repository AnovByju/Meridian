
using Meridian.Shell.Engine;

namespace Meridian.Shell;

public sealed partial class MainWindow
{
    private static readonly HashSet<string> ClearingProfiles = new(StringComparer.Ordinal);

    private MainWindow[] WindowsSharingPrivacyProfile() =>
        WorkspaceWindows.TryGetValue(_profileId, out var open)
            ? open.Append(this).Distinct().ToArray() : [this];

    private IEnumerable<WebView2TabEngine> LiveWebProfiles() =>
        WindowsSharingPrivacyProfile().SelectMany(w => w.Tabs)
            .Select(t => t.Engine).OfType<WebView2TabEngine>()
            .Where(engine => engine.PrivacyProfilePath is not null)
            .GroupBy(engine => engine.PrivacyProfilePath, StringComparer.OrdinalIgnoreCase).Select(group => group.First());

    internal void ApplyTrackingPreference(string value)
    {
        foreach (var profile in LiveWebProfiles())
            profile.ApplyProfileTrackingPreference(value);
    }

    private bool OnlyBlankTabsRemain() => WindowsSharingPrivacyProfile().All(window =>
        window.Tabs.Count == 1 && window.Tabs.All(tab =>
            (tab.Engine.State.Uri ?? tab.InitialTabAddress)?.AbsoluteUri == "about:blank"));

    internal async Task ClearPrivacyDataAsync(TimeSpan? historyAge, bool clearSiteData)
    {
        if (Store.SafeMode || !ClearingProfiles.Add(_profileId))
            throw new InvalidOperationException("The profile is unavailable or is already being cleared.");
        try
        {
            var windows = WindowsSharingPrivacyProfile();
            if (windows.Any(w => w._manualRestoreInProgress || !w._workspaceReady && !IsTestRun))
                throw new InvalidOperationException("Wait until Meridian has finished restoring its tabs.");
            if (clearSiteData)
            {
                // Do not keep old top-level contexts or back/forward lists alive.
                // In particular, clearing the profile storage does not reset sessionStorage in a live tab.
                foreach (var window in windows)
                {
                    var oldTabs = window.Tabs.ToArray();
                    await window.OpenTabAsync(new Uri("about:blank"));
                    foreach (var tab in oldTabs)
                        await window.CloseTabAsync(tab);
                    window._closedTabs.Clear();
                    window._previousWorkspace = null;
                }
                foreach (var window in windows)
                {
                    window.Store.ForgetLegacySession();
                    WorkspaceSessions.Forget(window.Store);
                }
            }

            if (clearSiteData && !OnlyBlankTabsRemain())
                throw new InvalidOperationException("A tab or window opened during the clear. Try again.");
            var profiles = LiveWebProfiles().ToArray();
            if (profiles.Length == 0)
                throw new InvalidOperationException("No active browser profile is available.");
            foreach (var profile in profiles)
                await profile.ClearProfileBrowsingDataAsync(historyAge, clearSiteData);
            if (clearSiteData && !OnlyBlankTabsRemain())
                throw new InvalidOperationException("A tab or window opened during the clear. Some data may have been recreated.");
            foreach (var store in windows.Select(w => w.Store).Distinct())
                store.ClearHistory(clearSiteData ? null : historyAge, requirePersistence: true);
            foreach (var window in windows)
                window.RefreshHistoryPopup();
        }
        finally { ClearingProfiles.Remove(_profileId); }
    }
}