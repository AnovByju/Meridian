using Meridian.Core.Data;

namespace Meridian.Shell;

/// <summary>Explicit Findings-only relocation. No replacement, out-of-Vault move, or destructive fallback.</summary>
internal static class VaultRelocation
{
    internal static VaultDownloadEntry RenameFile(VaultDownloadCatalog catalog, string root, VaultDownloadEntry expected, string newName)
    {
        ValidateFileName(newName);
        var source = ResolveFolder(catalog, root, expected.Organization);
        return TransferFile(catalog, root, expected, source, source, newName);
    }

    internal static VaultDownloadEntry MoveFile(VaultDownloadCatalog catalog, string root, VaultDownloadEntry expected, string? targetProjectId)
    {
        var source = ResolveFolder(catalog, root, expected.Organization);
        var target = targetProjectId is null ? Folder.Unsorted(root) :
            DescribeFolder(root, catalog.ReadProjects().SingleOrDefault(p => p.Id == targetProjectId) ??
                throw new InvalidOperationException("That Findings destination no longer exists."));
        var name = Path.GetFileName(expected.FullPath);
        ValidateFileName(name);
        return TransferFile(catalog, root, expected, source, target, name);
    }

    internal static VaultProject RenameProject(VaultDownloadCatalog catalog, string root, VaultProject expected, string newName)
    {
        if (!VaultDownloadCatalog.IsValidProjectSegment(newName))
            throw new ArgumentException("Choose a valid Findings folder name. Unsorted is reserved.", nameof(newName));
        var source = DescribeFolder(root, expected);
        var target = Path.Combine(root, newName);
        if (string.Equals(source.Path, target, StringComparison.OrdinalIgnoreCase))
            throw new IOException("Choose a different folder name; changing only letter case is not supported.");
        using var heldFrom = Acquire(source.Path);
        using var heldTo = Acquire(target);
        EnsureCurrentRoute(catalog, expected);
        // Full descendant walk refuses reparse points and bounds large/deep trees.
        _ = VaultRecycle.GetSafePath(root, source.Path, directory: true);
        EnsureVacant(target);
        return catalog.RenameProjectAndRecords(expected, root, newName, newName,
            () =>
            {
                _ = VaultRecycle.GetSafePath(root, source.Path, directory: true);
                EnsureVacant(target);
                Directory.Move(source.Path, target);
            },
            () =>
            {
                _ = VaultRecycle.GetSafePath(root, target, directory: true);
                EnsureVacant(source.Path);
                Directory.Move(target, source.Path);
            });
    }

    internal static IReadOnlyList<(VaultDownloadEntry Old, VaultDownloadEntry New)> PreviewBatchPrefixRename(
        VaultDownloadCatalog catalog, string root, VaultProject expected, string prefix)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(prefix);
        var source = DescribeFolder(root, expected);
        EnsureCurrentRoute(catalog, expected);
        _ = VaultRecycle.GetSafePath(root, source.Path, directory: true);
        var files = catalog.ReadDeskProject(expected.Name, limit: 21);
        if (files.Count is < 1 or > 20)
            throw new InvalidOperationException("Prefix rename needs one to twenty cataloged files in the folder. No files were renamed.");
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var planned = new List<(VaultDownloadEntry Old, VaultDownloadEntry New)>(files.Count);
        foreach (var file in files)
        {
            if (!string.Equals(Path.GetDirectoryName(file.FullPath), Path.GetFullPath(source.Path), StringComparison.OrdinalIgnoreCase))
                throw new IOException("Every cataloged file must be directly inside the selected folder. No files were renamed.");
            _ = VaultRecycle.GetSafePath(root, file.FullPath, directory: false);
            var name = prefix + Path.GetFileName(file.FullPath);
            ValidateFileName(name);
            var destination = Path.Combine(source.Path, name);
            if (!names.Add(destination))
                throw new IOException("Two files would get the same new name. No files were renamed.");
            EnsureVacant(destination);
            planned.Add((file, file with { FullPath = destination }));
        }
        return planned.AsReadOnly();
    }

    internal static IReadOnlyList<(VaultDownloadEntry Old, VaultDownloadEntry New)> BatchPrefixRename(
        VaultDownloadCatalog catalog, string root, VaultProject expected, string prefix,
        IReadOnlyList<(VaultDownloadEntry Old, VaultDownloadEntry New)>? confirmed = null)
    {
        var source = DescribeFolder(root, expected);
        using var lease = Acquire(source.Path);
        var planned = PreviewBatchPrefixRename(catalog, root, expected, prefix);
        if (confirmed is not null && !planned.SequenceEqual(confirmed))
            throw new InvalidOperationException("The folder changed after preview. No files were renamed.");

        void SafeMove(string from, string to)
        {
            _ = VaultRecycle.GetSafePath(root, from, directory: false);
            EnsureVacant(to);
            File.Move(from, to, overwrite: false);
        }

        catalog.RelocateFileRecords(planned,
            index => SafeMove(planned[index].Old.FullPath, planned[index].New.FullPath),
            index => SafeMove(planned[index].New.FullPath, planned[index].Old.FullPath));
        return planned;
    }


    // Exposes the exact existing, local destination to the host's confirmation
    // without moving anything or editing the catalog.
    internal static string PreviewMoveFileOut(VaultDownloadCatalog catalog, string root, VaultDownloadEntry expected,
        string destinationDirectory)
    {
        var source = ResolveFolder(catalog, root, expected.Organization);
        EnsureCurrentRoute(catalog, source.Project);
        var from = VaultRecycle.GetSafePath(root, expected.FullPath, directory: false);
        if (!string.Equals(Path.GetDirectoryName(from), Path.GetFullPath(source.Path), StringComparison.OrdinalIgnoreCase))
            throw new IOException("This file is not directly inside its managed Findings folder.");
        return ValidateExternalDestination(root, from, destinationDirectory);
    }

    private static string ValidateExternalDestination(string root, string from, string destinationDirectory)
    {
        if (destinationDirectory.Split(['\\', '/']).Any(component => component is "." or ".."))
            throw new IOException("Choose an actual folder, not a relative path.");
        var external = VaultRecycle.GetSafeExistingLocalPath(destinationDirectory, directory: true);
        var vault = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        if (string.Equals(external, vault, StringComparison.OrdinalIgnoreCase) ||
            external.StartsWith(vault + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new IOException("Use the Findings project move for folders inside Findings.");
        if (!string.Equals(Path.GetPathRoot(from), Path.GetPathRoot(external), StringComparison.OrdinalIgnoreCase))
            throw new IOException("Moving out of Findings is supported only on the same local drive.");
        var name = Path.GetFileName(from);
        ValidateFileName(name);
        var to = Path.Combine(external, name);
        EnsureVacant(to);
        return to;
    }

    // Only call after explicit confirmation of the previewed path and removal
    // from Findings. Same-volume File.Move avoids a cross-drive copy-delete.
    internal static string MoveFileOut(VaultDownloadCatalog catalog, string root, VaultDownloadEntry expected,
        string confirmedDestinationDirectory, string? confirmedPath = null)
    {
        var source = ResolveFolder(catalog, root, expected.Organization);
        using var lease = Acquire(source.Path);
        var destination = PreviewMoveFileOut(catalog, root, expected, confirmedDestinationDirectory);
        if (confirmedPath is not null && !string.Equals(confirmedPath, destination, StringComparison.Ordinal))
            throw new IOException("The destination changed after confirmation.");
        var from = Path.GetFullPath(expected.FullPath);
        catalog.UncatalogMovedFile(expected,
            () =>
            {
                _ = VaultRecycle.GetSafePath(root, from, directory: false);
                var verified = ValidateExternalDestination(root, from, confirmedDestinationDirectory);
                if (verified != destination) throw new IOException("The destination changed after confirmation.");
                File.Move(from, destination, overwrite: false);
            },
            () =>
            {
                _ = VaultRecycle.GetSafeExistingLocalPath(destination, directory: false);
                _ = VaultRecycle.GetSafePath(root, source.Path, directory: true);
                EnsureVacant(from);
                File.Move(destination, from, overwrite: false);
            });
        return destination;
    }

    internal static void EnsureCurrentRoute(VaultDownloadCatalog catalog, VaultProject? expected)
    {
        if (expected is not null && !catalog.ReadProjects().Contains(expected))
            throw new IOException("That Findings folder changed. Try again.");
    }

    private static VaultDownloadEntry TransferFile(VaultDownloadCatalog catalog, string root, VaultDownloadEntry expected,
        Folder source, Folder target, string newName)
    {
        var path = Path.GetFullPath(expected.FullPath);
        if (!string.Equals(Path.GetDirectoryName(path), Path.GetFullPath(source.Path), StringComparison.OrdinalIgnoreCase))
            throw new IOException("This file is not directly inside its managed Findings folder.");
        var destination = Path.Combine(target.Path, newName);
        if (string.Equals(path, destination, StringComparison.OrdinalIgnoreCase))
            throw new IOException("Choose a different name or folder; changing only letter case is not supported.");
        using var heldFrom = Acquire(source.Path);
        using var heldTo = string.Equals(source.Path, target.Path, StringComparison.OrdinalIgnoreCase) ? null : Acquire(target.Path);
        EnsureCurrentRoute(catalog, source.Project);
        EnsureCurrentRoute(catalog, target.Project);
        _ = VaultRecycle.GetSafePath(root, path, directory: false);
        // A known Unsorted folder may not exist until the first move/download.
        // Do not create missing named folders or adopt an arbitrary destination.
        if (target.Project is null && !ExistsAtPath(target.Path))
            Directory.CreateDirectory(target.Path);
        _ = VaultRecycle.GetSafePath(root, target.Path, directory: true);
        EnsureVacant(destination);
        return catalog.RelocateFileRecord(expected, destination, target.Name,
            () =>
            {
                _ = VaultRecycle.GetSafePath(root, path, directory: false);
                _ = VaultRecycle.GetSafePath(root, target.Path, directory: true);
                EnsureVacant(destination);
                File.Move(path, destination, overwrite: false);
            },
            () =>
            {
                _ = VaultRecycle.GetSafePath(root, destination, directory: false);
                _ = VaultRecycle.GetSafePath(root, source.Path, directory: true);
                EnsureVacant(path);
                File.Move(destination, path, overwrite: false);
            });
    }

    private static IDisposable Acquire(string folder) =>
        VaultFolderLease.TryStartRecycle(folder) ??
        throw new IOException("Wait for downloads or other Findings file operations in this folder to finish.");

    private static Folder ResolveFolder(VaultDownloadCatalog catalog, string root, string name)
    {
        if (name == "Unsorted") return Folder.Unsorted(root);
        return DescribeFolder(root, catalog.ReadProjects().SingleOrDefault(p => p.Name == name) ??
            throw new InvalidOperationException("Only cataloged files in managed Findings folders can be moved."));
    }

    private static Folder DescribeFolder(string root, VaultProject project)
    {
        if (!VaultDownloadCatalog.IsValidProjectSegment(project.Name) ||
            !VaultDownloadCatalog.IsValidProjectSegment(project.FolderName))
            throw new IOException("Findings has an invalid project path.");
        return new Folder(project.Name, Path.Combine(root, project.FolderName), project);
    }

    private static void ValidateFileName(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > 255 || name != name.Trim() || name.EndsWith('.') ||
            name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.Any(char.IsControl))
            throw new ArgumentException("Use a valid Windows filename, not a path.", nameof(name));
        var stem = name.Split('.', 2)[0].TrimEnd(' ').ToUpperInvariant();
        if (stem is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$" ||
            (stem.Length == 4 && stem[..3] is ("COM" or "LPT") &&
                "123456789\u00b9\u00b2\u00b3".Contains(stem[3])))
            throw new ArgumentException("Choose a filename that is not reserved by Windows.", nameof(name));
    }

    private static void EnsureVacant(string fileOrFolder)
    {
        if (ExistsAtPath(fileOrFolder))
            throw new IOException("An item with that name already exists. Nothing was overwritten.");
    }

    private static bool ExistsAtPath(string path)
    {
        try { _ = File.GetAttributes(path); return true; }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
    }

    private sealed record Folder(string Name, string Path, VaultProject? Project)
    {
        internal static Folder Unsorted(string root) => new("Unsorted", System.IO.Path.Combine(root, "Unsorted"), null);
    }
}
