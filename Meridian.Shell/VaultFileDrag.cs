using Meridian.Core.Data;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;

namespace Meridian.Shell;

/// <summary>Publishes a real local Vault file as copy-only Windows drag data.</summary>
internal static class VaultFileDrag
{
    internal static async Task<bool> SetCopyFileAsync(DataPackage data, VaultDownloadEntry entry,
        CancellationToken cancellationToken = default)
    {
        try
        {
            string path = entry.FullPath;
            if (!await Task.Run(() => IsPlainLocalFile(path, cancellationToken), cancellationToken)) return false;
            var file = await StorageFile.GetFileFromPathAsync(path).AsTask(cancellationToken);
            if (!string.Equals(file.Path, path, StringComparison.OrdinalIgnoreCase) ||
                !await Task.Run(() => IsPlainLocalFile(path, cancellationToken), cancellationToken)) return false;

            cancellationToken.ThrowIfCancellationRequested();
            data.RequestedOperation = DataPackageOperation.Copy;
            data.SetStorageItems([file], readOnly: true);
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or
            System.Runtime.InteropServices.COMException or OperationCanceledException or NotSupportedException)
        {
            // The user may move/delete the file while starting the drag; give the target no substitute/text payload.
            return false;
        }
    }

    private static bool IsPlainLocalFile(string path, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path) ||
            !string.Equals(path, Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase))
            return false;
        string? root = Path.GetPathRoot(path);
        if (root is null || root.Length != 3 || root[1] != ':' ||
            root[2] != Path.DirectorySeparatorChar ||
            new DriveInfo(root).DriveType is not (DriveType.Fixed or DriveType.Removable or DriveType.Ram))
            return false;

        string relative = path[root.Length..];
        if (relative.Length == 0 || relative.Contains(':') ||
            relative.IndexOfAny(['<', '>', '"', '|', '?', '*']) >= 0) return false;
        string[] parts = relative.Split(Path.DirectorySeparatorChar);
        string current = root;
        for (int i = 0; i < parts.Length; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (parts[i].Length == 0 || parts[i].EndsWith('.') || parts[i].EndsWith(' ') ||
                parts[i].Any(char.IsControl)) return false;
            current = Path.Combine(current, parts[i]);
            var attributes = File.GetAttributes(current);
            if ((attributes & (System.IO.FileAttributes.ReparsePoint | System.IO.FileAttributes.Offline |
                               System.IO.FileAttributes.Device)) != 0 ||
                attributes.HasFlag(System.IO.FileAttributes.Directory) != (i < parts.Length - 1))
                return false;
        }
        return true;
    }
}
