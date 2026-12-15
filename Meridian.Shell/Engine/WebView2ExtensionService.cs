using System.Text.Json;
using Meridian.Core.Extensions;
using Microsoft.Web.WebView2.Core;

namespace Meridian.Shell.Engine;

public sealed class WebView2ExtensionService : IExtensionService
{
    private readonly Func<CoreWebView2Profile?> _getProfile;
    private readonly string _metaPath;
    private Dictionary<string, string?> _popupById;

    public WebView2ExtensionService(Func<CoreWebView2Profile?> getProfile, string appDataRoot)
    {
        _getProfile = getProfile;
        _metaPath = Path.Combine(appDataRoot, "extensions-meta.json");
        _popupById = LoadMeta();
    }

    public async Task<IReadOnlyList<InstalledExtensionInfo>> ListAsync(CancellationToken ct = default)
    {
        var profile = RequireProfile();
        var list = await profile.GetBrowserExtensionsAsync();
        var result = new List<InstalledExtensionInfo>(list.Count);
        foreach (var ext in list)
        {
            _popupById.TryGetValue(ext.Id, out var popup);
            result.Add(new InstalledExtensionInfo(ext.Id, ext.Name, ext.IsEnabled, popup));
        }
        return result;
    }

    public async Task<InstalledExtensionInfo> InstallFromFolderAsync(string folderPath, CancellationToken ct = default)
    {
        var manifest = ExtensionManifestParser.ParseFile(Path.Combine(folderPath, "manifest.json"));
        var profile = RequireProfile();
        var ext = await profile.AddBrowserExtensionAsync(folderPath);
        if (!string.IsNullOrWhiteSpace(manifest.DefaultPopup))
        {
            _popupById[ext.Id] = manifest.DefaultPopup;
            SaveMeta();
        }
        return new InstalledExtensionInfo(ext.Id, ext.Name, ext.IsEnabled, manifest.DefaultPopup);
    }

    public async Task SetEnabledAsync(string extensionId, bool enabled, CancellationToken ct = default)
    {
        var profile = RequireProfile();
        var list = await profile.GetBrowserExtensionsAsync();
        var ext = list.FirstOrDefault(e => string.Equals(e.Id, extensionId, StringComparison.OrdinalIgnoreCase))
            ?? throw new KeyNotFoundException($"Extension '{extensionId}' not found.");
        await ext.EnableAsync(enabled);
    }

    public async Task RemoveAsync(string extensionId, CancellationToken ct = default)
    {
        var profile = RequireProfile();
        var list = await profile.GetBrowserExtensionsAsync();
        var ext = list.FirstOrDefault(e => string.Equals(e.Id, extensionId, StringComparison.OrdinalIgnoreCase));
        if (ext is not null)
            await ext.RemoveAsync();

        if (_popupById.Remove(extensionId))
            SaveMeta();
    }

    private CoreWebView2Profile RequireProfile() =>
        _getProfile() ?? throw new InvalidOperationException("No active WebView2 profile is initialized yet.");

    private Dictionary<string, string?> LoadMeta()
    {
        try
        {
            if (File.Exists(_metaPath))
            {
                var json = File.ReadAllText(_metaPath);
                return JsonSerializer.Deserialize<Dictionary<string, string?>>(json) ?? new();
            }
        }
        catch { }
        return new();
    }

    private void SaveMeta()
    {
        try
        {
            var dir = Path.GetDirectoryName(_metaPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllText(_metaPath, JsonSerializer.Serialize(_popupById));
        }
        catch { }
    }
}
