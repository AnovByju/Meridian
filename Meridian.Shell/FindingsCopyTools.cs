using System.IO.Compression;
using System.Runtime.InteropServices;

namespace Meridian.Shell;

internal sealed record FindingsItemInfo(string FullPath, bool IsDirectory, long SizeBytes,
    int FileCount, int FolderCount, DateTimeOffset CreatedUtc, DateTimeOffset ModifiedUtc);

/// <summary>Bounded, local-only copies of a user-selected item. These never replace existing files.</summary>
internal static class FindingsCopyTools
{
    private const int MaximumEntries = 10_000;
    private const int MaximumDepth = 48;
    private const long MaximumBytes = 8L * 1024 * 1024 * 1024;
    private const int BufferSize = 128 * 1024;
    private const FileAttributes UnsafeAttributes =
        FileAttributes.ReparsePoint | FileAttributes.Offline | FileAttributes.Device;
    private const string StagingPrefix = ".meridian-findings-";

    private sealed record Node(string Path, string Relative, bool IsDirectory, long Length);
    private sealed record Tree(string Source, bool IsDirectory, List<Node> Nodes, long Size);

    internal static string CopyTo(string vaultRoot, string sourcePath, string destinationDirectory,
        CancellationToken cancellationToken = default) =>
        CopyCore(vaultRoot, sourcePath, destinationDirectory, duplicate: false, cancellationToken);

    internal static string Duplicate(string vaultRoot, string sourcePath, CancellationToken cancellationToken = default)
    {
        var source = NormalizePath(sourcePath);
        return CopyCore(vaultRoot, source, Path.GetDirectoryName(source) ??
            throw new IOException("The Findings item has no parent folder."), duplicate: true, cancellationToken);
    }

    internal static string CompressZip(string vaultRoot, string sourcePath, string destinationDirectory,
        CancellationToken cancellationToken = default)
    {
        var tree = ReadTree(vaultRoot, sourcePath, cancellationToken);
        var destination = ValidateDestination(vaultRoot, tree, destinationDirectory);
        var leaf = Path.GetFileName(tree.Source);
        var archiveName = (tree.IsDirectory ? leaf : Path.GetFileNameWithoutExtension(leaf)) + ".zip";
        using var staging = new StagingFolder(destination);
        var zipPath = Path.Combine(staging.Path, "archive.zip");
        using (var stream = staging.CreateOutputFile(zipPath))
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create))
        {
            byte[] buffer = new byte[BufferSize];
            foreach (var node in tree.Nodes)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var name = node.Relative.Length == 0 ? leaf : leaf + "/" + node.Relative.Replace('\\', '/');
                if (node.IsDirectory)
                {
                    if (!CheckChain(node.Path).HasFlag(FileAttributes.Directory))
                        throw new IOException("A Findings folder changed while it was being compressed.");
                    archive.CreateEntry(name + "/");
                    continue;
                }
                var entry = archive.CreateEntry(name, CompressionLevel.Fastest);
                using var output = entry.Open();
                CopyFileContents(node, output, buffer, cancellationToken);
            }
        }
        cancellationToken.ThrowIfCancellationRequested();
        return Publish(zipPath, destination, archiveName, directory: false,
            duplicate: false, cancellationToken);
    }

    internal static FindingsItemInfo GetInfo(string vaultRoot, string sourcePath,
        CancellationToken cancellationToken = default)
    {
        var tree = ReadTree(vaultRoot, sourcePath, cancellationToken);
        FileSystemInfo info = tree.IsDirectory ? new DirectoryInfo(tree.Source) : new FileInfo(tree.Source);
        return new FindingsItemInfo(tree.Source, tree.IsDirectory, tree.Size,
            tree.Nodes.Count(n => !n.IsDirectory), tree.Nodes.Count(n => n.IsDirectory) - (tree.IsDirectory ? 1 : 0),
            info.CreationTimeUtc, info.LastWriteTimeUtc);
    }

    private static string CopyCore(string vaultRoot, string sourcePath, string destinationDirectory,
        bool duplicate, CancellationToken token)
    {
        var tree = ReadTree(vaultRoot, sourcePath, token);
        var destination = ValidateDestination(vaultRoot, tree, destinationDirectory);
        using var staging = new StagingFolder(destination);
        var payload = Path.Combine(staging.Path, "item");
        var buffer = new byte[BufferSize];
        foreach (var node in tree.Nodes)
        {
            token.ThrowIfCancellationRequested();
            string target = node.Relative.Length == 0 ? payload : Path.Combine(payload, node.Relative);
            if (node.IsDirectory)
            {
                if (!CheckChain(node.Path).HasFlag(FileAttributes.Directory))
                    throw new IOException("A Findings folder changed while it was being copied.");
                staging.NewDirectory(target);
                continue;
            }
            using (var output = staging.CreateOutputFile(target))
                CopyFileContents(node, output, buffer, token);
            File.SetLastWriteTimeUtc(target, File.GetLastWriteTimeUtc(node.Path));
        }
        token.ThrowIfCancellationRequested();
        return Publish(payload, destination, Path.GetFileName(tree.Source), tree.IsDirectory, duplicate, token);
    }

    private static Tree ReadTree(string vaultRoot, string sourcePath, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var root = NormalizePath(vaultRoot);
        var source = NormalizePath(sourcePath);
        // Preserve exact root case; a case-sensitive Windows directory may have a differently-cased sibling.
        var rootPrefix = Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar;
        if (!source.StartsWith(rootPrefix, StringComparison.Ordinal) || source.Equals(root, StringComparison.Ordinal) ||
            IsReservedVaultPath(root, source))
            throw new IOException("Select a file or folder inside Findings, not the vault root or incoming storage.");
        bool directory = CheckChain(source).HasFlag(FileAttributes.Directory);
        var nodes = new List<Node>();
        long size = 0;
        Add(source, "", directory, 0);
        return new Tree(source, directory, nodes, size);

        void Add(string path, string relative, bool isDirectory, int depth)
        {
            token.ThrowIfCancellationRequested();
            if (depth > MaximumDepth || nodes.Count >= MaximumEntries)
                throw new IOException("The Findings item contains too many files or nested folders.");
            long length = isDirectory ? 0 : new FileInfo(path).Length;
            if (length < 0 || length > MaximumBytes - size)
                throw new IOException("This operation supports up to 8 GB of local files at a time.");
            size += length;
            nodes.Add(new Node(path, relative, isDirectory, length));
            if (!isDirectory) return;
            // No recursive enumeration: inspect each directory entry before ever opening it.
            foreach (var child in Directory.EnumerateFileSystemEntries(path))
            {
                token.ThrowIfCancellationRequested();
                var name = Path.GetFileName(child);
                ValidateName(name);
                if (name.StartsWith(StagingPrefix, StringComparison.OrdinalIgnoreCase))
                    throw new IOException("A Findings operation is still in progress in this folder.");
                var attributes = CheckAttributes(child);
                Add(child, Path.Combine(relative, name), attributes.HasFlag(FileAttributes.Directory), depth + 1);
            }
        }
    }

    private static string ValidateDestination(string vaultRoot, Tree tree, string directory)
    {
        var destination = NormalizePath(directory);
        if (tree.IsDirectory && PrefixWithin(tree.Source, destination))
            throw new IOException("Choose a destination outside the folder being copied.");
        if (IsReservedVaultPath(NormalizePath(vaultRoot), destination))
            throw new IOException("The incoming staging area is not a copy destination.");
        if (!CheckChain(destination).HasFlag(FileAttributes.Directory))
            throw new IOException("The destination is not a folder.");
        return destination;
    }

    private static void CopyFileContents(Node node, Stream output, byte[] buffer, CancellationToken token)
    {
        if (CheckChain(node.Path).HasFlag(FileAttributes.Directory))
            throw new IOException("A Findings item changed type.");
        using var input = new FileStream(node.Path, FileMode.Open, FileAccess.Read, FileShare.Read, BufferSize,
            FileOptions.SequentialScan);
        if (input.Length != node.Length)
            throw new IOException("A Findings file changed size; retry after it finishes writing.");
        long remaining = node.Length;
        while (remaining > 0)
        {
            token.ThrowIfCancellationRequested();
            int count = input.Read(buffer, 0, (int)Math.Min(remaining, buffer.Length));
            if (count == 0) throw new IOException("A Findings file ended unexpectedly.");
            output.Write(buffer, 0, count);
            remaining -= count;
        }
    }

    private static string Publish(string payload, string destination, string originalName,
        bool directory, bool duplicate, CancellationToken token)
    {
        var stem = directory ? originalName : Path.GetFileNameWithoutExtension(originalName);
        var extension = directory ? "" : Path.GetExtension(originalName);
        for (int index = duplicate ? 1 : 0; index < 1000; index++)
        {
            token.ThrowIfCancellationRequested();
            _ = CheckChain(destination);
            _ = CheckChain(payload);
            var suffix = index == 0 ? "" : index == 1 ? " copy" : $" copy {index}";
            var name = index == 0 ? originalName : stem + suffix + extension;
            ValidateName(name);
            var candidate = Path.Combine(destination, name);
            if (Exists(candidate)) continue;
            try
            {
                if (directory) Directory.Move(payload, candidate);
                else File.Move(payload, candidate, overwrite: false);
                return candidate;
            }
            catch (IOException) when (Exists(candidate)) { /* A concurrent creator won; never overwrite. */ }
        }
        throw new IOException("Could not choose an unused copy name.");
    }

    private static string NormalizePath(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Length < 3 || !Path.IsPathFullyQualified(path) ||
            !char.IsAsciiLetter(path[0]) || path[1] != ':' || (path[2] != '\\' && path[2] != '/') ||
            path.AsSpan(2).IndexOf(':') >= 0)
            throw new IOException("Findings actions require an absolute local drive-letter path.");
        // Reject ambiguous names before Path.GetFullPath can normalize them away.
        foreach (var part in path[3..].Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries))
            ValidateName(part);
        var result = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        var driveRoot = Path.GetPathRoot(result)!;
        var type = new DriveInfo(driveRoot).DriveType;
        if (type is not (DriveType.Fixed or DriveType.Removable))
            throw new IOException("Choose a local fixed or removable drive, not a network location.");
        // Reject SUBST/volume aliases, where two lexical paths can name the same folder.
        var device = new char[1024];
        if (QueryDosDeviceW(driveRoot[..2], device, (uint)device.Length) == 0 ||
            !new string(device).StartsWith(@"\Device\", StringComparison.OrdinalIgnoreCase))
            throw new IOException("Choose a direct local drive rather than an alias.");
        return char.ToUpperInvariant(result[0]) + result[1..];
    }

    private static void ValidateName(string name)
    {
        if (name.Length is 0 or > 255 || name.EndsWith('.') || name.EndsWith(' ') ||
            name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            throw new IOException("The Findings path contains an unsupported file name.");
        var key = name.Split('.', 2)[0].TrimEnd(' ').ToUpperInvariant();
        if (key is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$" ||
            key.Length == 4 && (key.StartsWith("COM", StringComparison.Ordinal) ||
                key.StartsWith("LPT", StringComparison.Ordinal)) && "123456789¹²³".Contains(key[3]))
            throw new IOException("Findings cannot copy a Windows device name.");
    }

    private static bool PrefixWithin(string directory, string other) =>
        directory.Equals(other, StringComparison.OrdinalIgnoreCase) ||
        other.StartsWith(Path.EndsInDirectorySeparator(directory) ? directory : directory + Path.DirectorySeparatorChar,
            StringComparison.OrdinalIgnoreCase);

    private static bool IsReservedVaultPath(string root, string path) =>
        PrefixWithin(Path.Combine(root, ".incoming"), path) ||
        PrefixWithin(root, path) && Path.GetRelativePath(root, path).Split(Path.DirectorySeparatorChar)
            .Any(part => part.StartsWith(StagingPrefix, StringComparison.OrdinalIgnoreCase));

    private static FileAttributes CheckChain(string path)
    {
        var parents = new Stack<string>();
        for (string? part = path; part is not null; part = Path.GetDirectoryName(part)) parents.Push(part);
        FileAttributes attributes = default;
        while (parents.TryPop(out var part)) attributes = CheckAttributes(part);
        return attributes;
    }

    private static FileAttributes CheckAttributes(string path)
    {
        var attrs = File.GetAttributes(path);
        if ((attrs & UnsafeAttributes) != 0)
            throw new IOException("Findings cannot use links, offline locations, or devices for this action.");
        return attrs;
    }

    private static bool Exists(string path)
    {
        try { _ = File.GetAttributes(path); return true; }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    private static extern uint QueryDosDeviceW(string deviceName, [Out] char[] targetPath, uint maxLength);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateDirectoryW(string path, IntPtr securityAttributes);

    private static void CreateNewDirectory(string path)
    {
        if (!CreateDirectoryW(path, IntPtr.Zero))
            throw new IOException("Could not create an unused Findings staging folder.",
                new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error()));
    }
    private sealed class StagingFolder : IDisposable
    {
        private readonly List<(string Path, bool Directory)> _created = [];
        public string Path { get; }

        public StagingFolder(string destination)
        {
            Path = System.IO.Path.Combine(destination, StagingPrefix + Guid.NewGuid().ToString("N"));
            _ = CheckChain(destination);
            CreateNewDirectory(Path);
            _created.Add((Path, true));
        }

        public FileStream CreateOutputFile(string path)
        {
            _ = CheckChain(System.IO.Path.GetDirectoryName(path)!);
            var result = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            _created.Add((path, false));
            return result;
        }

        public void NewDirectory(string path)
        {
            _ = CheckChain(System.IO.Path.GetDirectoryName(path)!);
            CreateNewDirectory(path);
            _created.Add((path, true));
        }

        public void Dispose()
        {
            // Only the uniquely named staging tree and explicitly recorded output paths are eligible.
            // Never recursively delete: if something appeared or was replaced, leave it alone.
            for (int i = _created.Count - 1; i >= 0; i--)
            {
                var (path, directory) = _created[i];
                try
                {
                    if (CheckChain(path).HasFlag(FileAttributes.Directory) != directory) continue;
                    if (directory) Directory.Delete(path, recursive: false);
                    else File.Delete(path);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
    }
}
