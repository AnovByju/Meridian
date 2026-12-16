using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using FileAttributes = System.IO.FileAttributes;

namespace Meridian.Shell;

/// <summary>Offers an existing local file to Windows as a read-only, copy-only drag payload.</summary>
internal static class DownloadsFileDrag
{
    // Windows FILE_ATTRIBUTE_RECALL_ON_OPEN / FILE_ATTRIBUTE_RECALL_ON_DATA_ACCESS.
    private const FileAttributes DeferredStorage = (FileAttributes)0x40000 | (FileAttributes)0x400000;
    private const FileAttributes UnsafeAttributes =
        FileAttributes.ReparsePoint | FileAttributes.Offline | FileAttributes.Device | DeferredStorage;

    internal static async Task<bool> SetCopyFileAsync(DataPackage data, string path)
    {
        try
        {
            if (!await Task.Run(() => IsPlainLocalFile(path))) return false;
            var file = await StorageFile.GetFileFromPathAsync(path);
            if (!string.Equals(file.Path, path, StringComparison.OrdinalIgnoreCase) ||
                !await Task.Run(() => IsPlainLocalFile(path))) return false;

            // Do not offer text, URI or MOVE, even if the user holds Shift.
            data.SetStorageItems([file], readOnly: true);
            data.RequestedOperation = DataPackageOperation.Copy;
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or
            System.Runtime.InteropServices.COMException or OperationCanceledException or NotSupportedException)
        {
            return false;
        }
    }

    private static bool IsPlainLocalFile(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path) ||
            !string.Equals(path, Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase))
            return false;
        var root = Path.GetPathRoot(path);
        if (root is null || root.Length != 3 || !char.IsAsciiLetter(root[0]) || root[1] != ':' ||
            root[2] != Path.DirectorySeparatorChar ||
            new DriveInfo(root).DriveType is not (DriveType.Fixed or DriveType.Removable or DriveType.Ram))
            return false;
        var parts = path[root.Length..].Split(Path.DirectorySeparatorChar);
        var current = root;
        for (var i = 0; i < parts.Length; i++)
        {
            var part = parts[i];
            if (part.Length == 0 || part.EndsWith('.') || part.EndsWith(' ') ||
                part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || part.Any(char.IsControl) ||
                part.Equals(".meridian-downloads-incoming", StringComparison.OrdinalIgnoreCase) ||
                part.Equals(".incoming", StringComparison.OrdinalIgnoreCase)) return false;
            current = Path.Combine(current, part);
            var attributes = File.GetAttributes(current);
            if ((attributes & UnsafeAttributes) != 0 ||
                attributes.HasFlag(FileAttributes.Directory) != (i < parts.Length - 1)) return false;
        }
        return true;
    }
}
