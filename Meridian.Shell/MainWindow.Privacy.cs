
using Meridian.Shell.Engine;
using Microsoft.Web.WebView2.Core;

namespace Meridian.Shell;

public sealed partial class MainWindow
{
    private static readonly HashSet<string> ClearingProfiles = new(StringComparer.Ordinal);

    private MainWindow[] WindowsSharingPrivacyProfile() =>
        WorkspaceWindows.TryGetValue(_profileId, out var open)
            ? open.Append(this).Distinct().ToArray() : [this];

    private IEnumerable<CoreWebView2Profile> LiveWebProfiles() =>
        WindowsSharingPrivacyProfile().SelectMany(w => w.Tabs)
            .Select(t => (t.Engine as WebView2TabEngine)?.Profile)
            .OfType<CoreWebView2Profile>()
            .GroupBy(p => p.ProfilePath, StringComparer.OrdinalIgnoreCase).Select(p => p.First());

    internal void ApplyTrackingPreference(string value)
    {
        foreach (var profile in LiveWebProfiles())
            profile.PreferredTrackingPreventionLevel = WebView2TabEngine.ResolveTrackingPreference(value);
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
            var kinds = CoreWebView2BrowsingDataKinds.BrowsingHistory;
            if (clearSiteData)
                kinds |= CoreWebView2BrowsingDataKinds.AllSite |
                         CoreWebView2BrowsingDataKinds.DiskCache |
                         CoreWebView2BrowsingDataKinds.ServiceWorkers;
            foreach (var profile in profiles)
            {
                if (!clearSiteData && historyAge is { } age)
                {
                    var now = DateTime.UtcNow;
                    await profile.ClearBrowsingDataAsync(kinds, now - age, now);
                }
                else await profile.ClearBrowsingDataAsync(kinds);
            }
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