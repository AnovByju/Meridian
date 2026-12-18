using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace Meridian.Core.Extensions;

public static class ExtensionUnpacker
{
    private const long MaxPackageBytes = 64L * 1024 * 1024;
    private const long MaxExpandedBytes = 256L * 1024 * 1024;
    private const int MaxEntries = 10000;

    public static string GetExtensionsRootDirectory()
    {
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Path.Combine(localAppData, "Meridian", "extensions");
    }

    /// <summary>
    /// Unpacks a .zip or .crx archive into %LOCALAPPDATA%\Meridian\extensions\&lt;id&gt;\
    /// and returns the path to the folder containing manifest.json.
    /// Never edits the installed folder once written.
    /// </summary>
    public static string UnpackPackage(string packagePath, string? targetRoot = null)
    {
        if (!File.Exists(packagePath))
            throw new FileNotFoundException("Extension package not found.", packagePath);

        var extension = Path.GetExtension(packagePath).ToLowerInvariant();
        if (extension is not (".zip" or ".crx"))
            throw new InvalidDataException("Expected an extension package in .zip or .crx format.");

        using var source = File.OpenRead(packagePath);
        if (source.Length > MaxPackageBytes)
            throw new InvalidDataException("Extension package is larger than 64 MB.");
        using var payload = extension == ".crx" ? OpenCrxPayload(source) : null;
        using var archive = new ZipArchive(payload ?? source, ZipArchiveMode.Read);
        var root = targetRoot ?? GetExtensionsRootDirectory();
        Directory.CreateDirectory(root);
        var destDir = Path.Combine(root, GenerateInstallId(packagePath));
        if (Directory.Exists(destDir))
            throw new IOException("Extension destination already exists.");
        Directory.CreateDirectory(destDir);
        try
        {
            ExtractChecked(archive, destDir);
            return FindManifestDirectory(destDir) ??
                throw new InvalidDataException("No manifest.json found inside the unpacked extension.");
        }
        catch
        {
            // This is the unique directory created above. Never replace existing installations.
            try { Directory.Delete(destDir, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            throw;
        }
    }

    private static Stream OpenCrxPayload(FileStream source)
    {
        Span<byte> header = stackalloc byte[12];
        source.ReadExactly(header);
        if (!header[..4].SequenceEqual("Cr24"u8))
            throw new InvalidDataException("Invalid CRX magic header.");
        var version = BinaryPrimitives.ReadUInt32LittleEndian(header[4..8]);
        var size = BinaryPrimitives.ReadUInt32LittleEndian(header[8..12]);
        long zipOffset;
        if (version == 3)
            zipOffset = 12L + size;
        else if (version == 2)
        {
            Span<byte> extra = stackalloc byte[4];
            source.ReadExactly(extra);
            zipOffset = 16L + size + BinaryPrimitives.ReadUInt32LittleEndian(extra);
        }
        else
            throw new InvalidDataException($"Unsupported CRX version {version}.");

        if (zipOffset >= source.Length)
            throw new InvalidDataException("Invalid CRX header length.");

        // ZIP offsets are relative to the payload; the input has already been size-limited.
        source.Position = zipOffset;
        var payload = new MemoryStream((int)(source.Length - zipOffset));
        try
        {
            source.CopyTo(payload);
            payload.Position = 0;
            return payload;
        }
        catch
        {
            payload.Dispose();
            throw;
        }
    }

    /// <summary>Extract into a newly created empty directory owned by the caller.</summary>
    public static void ExtractChecked(ZipArchive archive, string destination, CancellationToken ct = default)
    {
        if (archive.Entries.Count > MaxEntries)
            throw new InvalidDataException("Extension archive has too many entries.");

        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(destination)) + Path.DirectorySeparatorChar;
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var buffer = new byte[16 * 1024];
        long remaining = MaxExpandedBytes;
        foreach (var entry in archive.Entries)
        {
            ct.ThrowIfCancellationRequested();
            if (entry.Length < 0 || entry.Length > remaining)
                throw new InvalidDataException("Extension archive exceeds its expanded size limit.");
            if (entry.FullName.Contains(':') || Path.IsPathRooted(entry.FullName) ||
                ((entry.ExternalAttributes >> 16) & 0xF000) == 0xA000 ||
                (entry.ExternalAttributes & (int)FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("Unsafe entry in extension archive.");

            var file = Path.GetFullPath(Path.Combine(destination, entry.FullName));
            if (!file.StartsWith(root, comparison) || file.Equals(root, comparison))
                throw new InvalidDataException("Extension archive entry escaped its extraction folder.");

            if (string.IsNullOrEmpty(entry.Name))
            {
                if (entry.Length != 0) throw new InvalidDataException("Directory entry contains file data.");
                Directory.CreateDirectory(file);
                continue;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            using var input = entry.Open();
            using var output = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            long expected = entry.Length;
            for (int read; (read = input.Read(buffer)) != 0;)
            {
                ct.ThrowIfCancellationRequested();
                if (read > expected)
                    throw new InvalidDataException("Extension archive entry exceeds its stated size.");
                expected -= read;
                remaining -= read;
                output.Write(buffer, 0, read);
            }
            if (expected != 0)
                throw new InvalidDataException("Extension archive entry is incomplete.");
        }
    }

    private static string? FindManifestDirectory(string rootDir)
    {
        if (File.Exists(Path.Combine(rootDir, "manifest.json")))
            return rootDir;

        var subDirs = Directory.GetDirectories(rootDir);
        if (subDirs.Length == 1 && File.Exists(Path.Combine(subDirs[0], "manifest.json")))
            return subDirs[0];

        return null;
    }

    private static string GenerateInstallId(string packagePath)
    {
        var baseName = Path.GetFileNameWithoutExtension(packagePath);
        var clean = new StringBuilder();
        foreach (var ch in baseName)
        {
            if (char.IsLetterOrDigit(ch) || ch == '-' || ch == '_')
                clean.Append(char.ToLowerInvariant(ch));
        }
        if (clean.Length == 0) clean.Append("ext");
        if (clean.Length > 24) clean.Length = 24;

        return $"{clean}-{Guid.NewGuid():N}";
    }
}
