namespace Meridian.Shell;

internal static class AdGuardSmokeRunner
{
    internal static async Task<int> RunAsync(MainWindow personal)
    {
        var lines = new List<string>();
        var code = 0;
        MainWindow? named = null;
        try
        {
            await WaitForTab(personal);
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
            var folder = await OfficialAdGuardPackage.GetUnpackedAsync(MainWindow.AppDataRoot, timeout.Token);
            Check(File.Exists(Path.Combine(folder, "manifest.json")), "OfficialArchiveVerifiedAndExtracted");
            Check(await personal.ProvisionAdGuardAsync(explicitRequest: false), "InstallsInPersonal");
            var first = (await personal.ExtensionService.ListAsync()).Where(MainWindow.IsAdGuardBlocker).ToArray().Single();
            Check(first.IsEnabled, "OfficialExtensionEnabled");
            Check(await personal.ProvisionAdGuardAsync(explicitRequest: false) &&
                (await personal.ExtensionService.ListAsync()).Where(MainWindow.IsAdGuardBlocker).ToArray().Length == 1, "NoDuplicateInstall");
            await personal.ExtensionService.SetEnabledAsync(first.Id, false);
            _ = await personal.ProvisionAdGuardAsync(explicitRequest: false);
            Check(!(await personal.ExtensionService.ListAsync()).Where(MainWindow.IsAdGuardBlocker).ToArray().Single().IsEnabled, "DisabledExtensionStaysDisabled");
            await personal.ExtensionService.RemoveAsync(first.Id);
            _ = await personal.ProvisionAdGuardAsync(explicitRequest: false);
            Check((await personal.ExtensionService.ListAsync()).Where(MainWindow.IsAdGuardBlocker).ToArray().Length == 0, "RemovedExtensionStaysRemoved");

            var profile = MainWindow.Profiles.Create();
            named = MainWindow.OpenProfile(profile);
            await WaitForTab(named);
            Check((await named.ExtensionService.ListAsync()).Where(MainWindow.IsAdGuardBlocker).ToArray().Length == 0, "NamedProfileHasIndependentExtensionList");
            named.SkipAdGuardProvisioning();
            Check(!await named.ProvisionAdGuardAsync(explicitRequest: false) &&
                (await named.ExtensionService.ListAsync()).Where(MainWindow.IsAdGuardBlocker).ToArray().Length == 0, "SkipPreventsAutomaticInstall");
            Check(await named.ProvisionAdGuardAsync(explicitRequest: true) &&
                (await named.ExtensionService.ListAsync()).Where(MainWindow.IsAdGuardBlocker).ToArray().Single().IsEnabled, "ExplicitInstallWorksInNamedProfile");
            Check((await personal.ExtensionService.ListAsync()).Where(MainWindow.IsAdGuardBlocker).ToArray().Length == 0, "NamedInstallDoesNotAffectPersonal");
        }
        catch (Exception ex)
        {
            lines.Add($"FAIL: {ex.GetType().Name}: {ex.Message}");
            code = 1;
        }
        finally
        {
            named?.Close();
            await File.WriteAllLinesAsync(Path.Combine(personal.Store.RootDir, "adguard-smoke.txt"), lines);
        }
        return code;

        void Check(bool condition, string label)
        {
            lines.Add($"{(condition ? "PASS" : "FAIL")}: {label}");
            if (!condition) throw new InvalidOperationException(label);
        }
    }

    private static async Task WaitForTab(MainWindow window)
    {
        for (var i = 0; i < 150; i++)
        {
            if (window.ActiveTab?.Engine is Engine.WebView2TabEngine { Profile: not null }) return;
            await Task.Delay(100);
        }
        throw new TimeoutException("The isolated WebView2 profile did not open.");
    }
}
