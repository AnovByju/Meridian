using System.Text.Json;

namespace Meridian.Shell;

internal sealed record WorkspaceTab(string Url, string Group = "");
internal sealed record WorkspaceWindow(WorkspaceTab[] Tabs, int Selected);
internal sealed record BrowserWorkspace(int Version, WorkspaceWindow[] Windows);

internal static class WorkspaceSessions
{
    private const int LimitWindows = 12;
    private const int LimitTabs = 80;
    internal const string StartPage = "about:meridian-start";

    internal static string NormalizeUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url) || url.Length > 8192 ||
            !Uri.TryCreate(url, UriKind.Absolute, out var uri)) return StartPage;
        if ((uri.Scheme is "http" or "https") && uri.UserInfo.Length == 0) return uri.AbsoluteUri;
        if (uri.IsFile && !uri.IsUnc && !Path.GetFileName(uri.LocalPath).Equals("startpage.html", StringComparison.OrdinalIgnoreCase))
            return uri.AbsoluteUri;
        if (uri.AbsoluteUri == "about:blank") return "about:blank";
        return StartPage;
    }

    internal static string NormalizeGroup(string? value) => string.IsNullOrWhiteSpace(value)
        ? "" : new string(value.Trim().Where(c => !char.IsControl(c)).Take(56).ToArray());

    private static BrowserWorkspace Sanitize(IEnumerable<WorkspaceWindow> windows) =>
        new(1, windows.Where(w => w?.Tabs is { Length: > 0 }).Take(LimitWindows).Select(window =>
        {
            var tabs = window.Tabs.Where(t => t is not null).Take(LimitTabs)
                .Select(t => new WorkspaceTab(NormalizeUrl(t.Url), NormalizeGroup(t.Group))).ToArray();
            return new WorkspaceWindow(tabs, Math.Clamp(window.Selected, 0, Math.Max(0, tabs.Length - 1)));
        }).Where(window => window.Tabs.Length > 0).ToArray());

    private static string Location(LocalDataStore store) => Path.Combine(store.RootDir, "window-session-v1.json");

    internal static void Forget(LocalDataStore store) => File.Delete(Location(store));

    internal static BrowserWorkspace? Read(LocalDataStore store)
    {
        if (store.SafeMode || !store.RestoreSessionOnLaunch) return null;
        try
        {
            var file = new FileInfo(Location(store));
            if (!file.Exists || file.Length > 9_000_000) return null;
            var data = JsonSerializer.Deserialize<BrowserWorkspace>(File.ReadAllText(file.FullName));
            return data is { Version: 1, Windows.Length: > 0 } ? Sanitize(data.Windows) : null;
        }
        catch (Exception ex)
        {
            Diagnostics.Log("WARN", $"Could not read saved window session: {ex.GetType().Name}");
            return null;
        }
    }

    internal static bool Save(LocalDataStore store, IEnumerable<WorkspaceWindow> windows)
    {
        if (store.SafeMode || !store.RestoreSessionOnLaunch) return false;
        var session = Sanitize(windows);
        if (session.Windows.Length == 0) return false;
        var file = Location(store);
        var temp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(store.RootDir);
            File.WriteAllText(temp, JsonSerializer.Serialize(session));
            File.Move(temp, file, overwrite: true);
            return true;
        }
        catch (Exception ex)
        {
            Diagnostics.Log("WARN", $"Could not save window session: {ex.GetType().Name}");
            try { File.Delete(temp); } catch { }
            return false;
        }
    }
}
