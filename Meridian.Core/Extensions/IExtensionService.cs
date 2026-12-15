namespace Meridian.Core.Extensions;

public sealed record InstalledExtensionInfo(
    string Id,
    string Name,
    bool IsEnabled,
    string? DefaultPopup);

public interface IExtensionService
{
    Task<IReadOnlyList<InstalledExtensionInfo>> ListAsync(CancellationToken ct = default);
    Task<InstalledExtensionInfo> InstallFromFolderAsync(string folderPath, CancellationToken ct = default);
    Task SetEnabledAsync(string extensionId, bool enabled, CancellationToken ct = default);
    Task RemoveAsync(string extensionId, CancellationToken ct = default);
}
