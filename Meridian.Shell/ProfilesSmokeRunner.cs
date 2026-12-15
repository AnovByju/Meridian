using Meridian.Shell.Engine;

namespace Meridian.Shell;

internal static class ProfilesSmokeRunner
{
    internal static async Task<int> RunAsync(MainWindow personal)
    {
        var checks = new List<string>();
        void Check(bool passed, string name)
        {
            checks.Add($"{(passed ? "PASS" : "FAIL")}: {name}");
            if (!passed) throw new InvalidOperationException(name);
        }

        var result = 0;
        MainWindow? firstWindow = null;
        MainWindow? secondWindow = null;
        SettingsWindow? settings = null;
        try
        {
            Check(personal.Store.RootDir == MainWindow.AppDataRoot &&
                  BrowserProfiles.GetWebRoot(personal.Store.RootDir, BrowserProfile.DefaultId) ==
                      Path.Combine(personal.Store.RootDir, "Profiles", "Default"), "PersonalLegacyPaths");
            settings = personal.OpenSettingsWindow("Profiles");
            var first = MainWindow.Profiles.Create() with { Name = "Research Smoke", Symbol = "research", Color = "purple" };
            var second = MainWindow.Profiles.Create() with { Name = "Work Smoke", Symbol = "work", Color = "green" };
            MainWindow.Profiles.Update(first);
            MainWindow.Profiles.Update(second);
            var reloaded = new BrowserProfiles(personal.Store.RootDir).Read();
            Check(reloaded.Contains(first) && reloaded.Contains(second) && first.Id != second.Id, "CatalogReloadsWithStableIds");
            var firstStore = MainWindow.GetProfileSettings(first.Id);
            firstStore.SetSetting("profile_window_behavior", "empty");
            firstStore.SetSetting("new_tab_behavior", "empty");
            firstStore.RecordVisit("Research only", "https://research-smoke.invalid");
            firstStore.AddBookmark("Research bookmark", "https://research-smoke.invalid/");
            firstStore.SaveSession(["about:blank"], 0);
            var secondStore = MainWindow.GetProfileSettings(second.Id);
            Check(secondStore.History.Count == 0 && secondStore.Bookmarks.All(b => b.Title != "Research bookmark") &&
                secondStore.LoadSession() is null && firstStore.LoadSession()?.TabUrls.FirstOrDefault() == "about:blank",
                "SettingsBookmarksHistoryAndSessionsIsolated");

            firstWindow = MainWindow.OpenProfile(first);
            secondWindow = MainWindow.OpenProfile(second);
            var firstEngine = await WaitForEngineAsync(firstWindow);
            var secondEngine = await WaitForEngineAsync(secondWindow);
            Check(firstWindow.ResolveProfileDestination(firstWindow.Store.GetSetting("new_tab_behavior")).AbsoluteUri == "about:blank" &&
                firstEngine.State.Uri?.AbsoluteUri == "about:blank" &&
                secondWindow.IsStartPageUri(secondEngine.State.Uri),
                "OpeningPreferencesDriveRealWindows");
            var firstProfile = firstEngine.Profile!;
            var secondProfile = secondEngine.Profile!;
            Check(!string.Equals(firstProfile.ProfilePath, secondProfile.ProfilePath, StringComparison.OrdinalIgnoreCase), "SeparateWebViewProfiles");
            const string address = "https://meridian-profile-smoke.invalid/";
            var firstCookies = firstProfile.CookieManager;
            var cookie = firstCookies.CreateCookie("profile_smoke", "research", "meridian-profile-smoke.invalid", "/");
            firstCookies.AddOrUpdateCookie(cookie);
            var inFirst = await firstCookies.GetCookiesAsync(address);
            var inSecond = await secondProfile.CookieManager.GetCookiesAsync(address);
            Check(inFirst.Any(c => c.Name == "profile_smoke") && inSecond.All(c => c.Name != "profile_smoke"),
                "WebViewCookiesAreIsolated");
            MainWindow.Profiles.Update(second with { Archived = true });
            Check(MainWindow.Profiles.Read().Single(p => p.Id == second.Id).Archived &&
                Directory.Exists(secondWindow.Store.RootDir), "ArchiveDoesNotDeleteProfileData");
            MainWindow.Profiles.Update(second);
            Check(!MainWindow.Profiles.Read().Single(p => p.Id == second.Id).Archived, "ArchivedProfileCanBeRestored");
        }
        catch (Exception ex)
        {
            checks.Add($"FAIL: {ex.GetType().Name}: {ex.Message}");
            result = 1;
        }
        finally
        {
            firstWindow?.Close();
            secondWindow?.Close();
            settings?.Close();
            await File.WriteAllLinesAsync(Path.Combine(personal.Store.RootDir, "profiles-smoke.txt"), checks);
        }
        return result;
    }

    private static async Task<WebView2TabEngine> WaitForEngineAsync(MainWindow window)
    {
        for (var i = 0; i < 150; i++)
        {
            if (window.ActiveTab?.Engine is WebView2TabEngine { Profile: not null } engine &&
                engine.State.Uri is not null && !engine.State.IsLoading)
                return engine;
            await Task.Delay(100);
        }
        throw new TimeoutException($"The profile window {window.ProfileId} did not initialize.");
    }
}
