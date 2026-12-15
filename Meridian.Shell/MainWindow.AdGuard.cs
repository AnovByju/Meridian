using Meridian.Core.Extensions;
using Meridian.Shell.Engine;

namespace Meridian.Shell;

public sealed partial class MainWindow
{
    private const string AdGuardMarker = "adguard-default-v1";
    // Exact locale display names from the SHA-pinned official MV3 manifest bundle.
    private static readonly HashSet<string> AdGuardBlockerNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "AdGuard AdBlocker",
        "AdGuard Advertentieblokker",
        "AdGuard blokator reklama",
        "AdGuard blokova\u010d reklamy",
        "AdGuard Hirdet\u00e9sblokkol\u00f3",
        "AdGuard Mainosesto",
        "AdGuard Reklam Engelleyici",
        "AdGuard Werbeblocker",
        "AdGuard Zaviralec oglasov",
        "AdGuard \u0410\u043d\u0442\u0438\u0431\u0430\u043d\u0435\u0440",
        "AdGuard \u0410\u043d\u0442\u0438\u0431\u0430\u043d\u043d\u0435\u0440",
        "AdGuard \u0410\u043d\u0442\u044b\u0431\u0430\u043d\u0430\u0440",
        "AdGuard \u0440\u0435\u043a\u043b\u0430\u043c\u0435\u043d \u0431\u043b\u043e\u043a\u0435\u0440",
        "AdGuard \uad11\uace0\ucc28\ub2e8\uae30",
        "AdGuard \u5e7f\u544a\u62e6\u622a\u5668",
        "AdGuard \u5e83\u544a\u30d6\u30ed\u30c3\u30ab\u30fc",
        "AdGuard \u5ee3\u544a\u5c01\u9396\u5668",
        "AdGuard-annonseblokkerer",
        "AdGuardi reklaamiblokeerija",
        "Blok\u00e1tor reklam AdGuard",
        "Bloker reklam AdGuard",
        "Bloqueador AdGuard",
        "Bloqueador de publicidade do AdGuard",
        "Filtre de publicitat d'AdGuard",
        "Penghalang Iklan AdGuard",
        "\u0645\u0633\u062f\u0648\u062f\u0633\u0627\u0632 \u062a\u0628\u0644\u06cc\u063a AdGuard",
        "\u090f\u0921\u0935\u0930\u094d\u0921 \u091f\u092c\u094d\u0932\u093f\u0915\u0930",
    };
    private static readonly Dictionary<string, AdGuardProvisionState> AdGuardProvisioning = new(StringComparer.OrdinalIgnoreCase);

    private sealed class AdGuardProvisionState
    {
        public string Status = "";
        public bool Tried;
        public bool Running;
        public CancellationTokenSource? Attempt;
    }

    private AdGuardProvisionState AdGuardState
    {
        get
        {
            if (!AdGuardProvisioning.TryGetValue(Store.RootDir, out var state))
                AdGuardProvisioning[Store.RootDir] = state = new AdGuardProvisionState();
            return state;
        }
    }

    internal static bool IsAdGuardBlocker(InstalledExtensionInfo extension) => AdGuardBlockerNames.Contains(extension.Name) ||
        extension.Id is "bgnkhhnnamicmpeenaelnjfhikgbkllg" or "apjcbfpjihpedihablmalmbbhjpklbdf";

    private string AdGuardMarkerPath => Path.Combine(Store.RootDir, AdGuardMarker + ".txt");
    internal bool AdGuardWasProvisioned => ReadAdGuardMarker() == "handled";
    internal bool AdGuardSkipped => ReadAdGuardMarker() == "skipped";
    internal bool AdGuardIsInstalling => AdGuardState.Running;
    internal string AdGuardDisplayStatus => AdGuardWasProvisioned
        ? "Default setup completed. Manage installed AdGuard in Extensions; Meridian will not restore it after removal."
        : AdGuardSkipped ? "Automatic installation is off for this profile."
        : AdGuardState.Status.Length != 0 ? AdGuardState.Status : "AdGuard has not been set up yet.";

    private string ReadAdGuardMarker()
    {
        if (!File.Exists(AdGuardMarkerPath)) return "";
        try { return File.ReadAllText(AdGuardMarkerPath).Trim(); }
        catch (IOException) { return "skipped"; }
        catch (UnauthorizedAccessException) { return "skipped"; }
    }

    private void WriteAdGuardMarker(string value)
    {
        var temp = Path.Combine(Store.RootDir, ".adguard-" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            File.WriteAllText(temp, value);
            File.Move(temp, AdGuardMarkerPath, overwrite: true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    internal void SkipAdGuardProvisioning()
    {
        WriteAdGuardMarker("skipped");
        AdGuardState.Attempt?.Cancel();
    }

    private void QueueDefaultAdGuard()
    {
        if (IsTestRun || Store.SafeMode || ActiveTab?.Engine is not WebView2TabEngine { Profile: not null })
            return;
        if (AdGuardState.Tried || ReadAdGuardMarker().Length != 0) return;
        _ = ProvisionAdGuardAsync(explicitRequest: false);
    }

    internal async Task<bool> ProvisionAdGuardAsync(bool explicitRequest)
    {
        var state = AdGuardState;
        if (AdGuardWasProvisioned || state.Running || !explicitRequest && AdGuardSkipped)
            return AdGuardWasProvisioned;
        if (ActiveTab?.Engine is not WebView2TabEngine { Profile: not null })
        {
            state.Status = "Open a browser tab in this profile, then try again.";
            return false;
        }

        state.Tried = true;
        state.Running = true;
        state.Status = $"Preparing the official AdGuard v{OfficialAdGuardPackage.Version} extension…";
        using var attempt = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        state.Attempt = attempt;
        try
        {
            var extensions = await ExtensionService.ListAsync(attempt.Token);
            if (extensions.Any(IsAdGuardBlocker))
            {
                // A manual install (including a disabled one) must not be modified.
                WriteAdGuardMarker("handled");
                return true;
            }
            var folder = await OfficialAdGuardPackage.GetUnpackedAsync(AppDataRoot, attempt.Token);
            attempt.Token.ThrowIfCancellationRequested();
            if (!explicitRequest && AdGuardSkipped) return false;
            var extension = await ExtensionService.InstallFromFolderAsync(folder, attempt.Token);
            if (!explicitRequest && AdGuardSkipped)
            {
                await ExtensionService.RemoveAsync(extension.Id);
                return false;
            }
            WriteAdGuardMarker("handled");
            await UpdateExtensionsButtonVisibilityAsync();
            state.Status = extension.IsEnabled ? "AdGuard is installed and enabled." : "AdGuard is installed but disabled.";
            return true;
        }
        catch (Exception ex)
        {
            Diagnostics.Log("WARN", $"Default AdGuard setup: {ex.GetType().Name}: {ex.Message}");
            state.Status = "AdGuard setup did not finish. You can retry from Settings > Extensions.";
            return false;
        }
        finally
        {
            state.Attempt = null;
            state.Running = false;
        }
    }
}
