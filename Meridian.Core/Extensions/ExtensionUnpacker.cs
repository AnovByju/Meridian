using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace Meridian.Core.Extensions;

public static class ExtensionUnpacker
{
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

        var root = targetRoot ?? GetExtensionsRootDirectory();
        Directory.CreateDirectory(root);

        var extId = GenerateInstallId(packagePath);
        var destDir = Path.Combine(root, extId);
        if (Directory.Exists(destDir))
            Directory.Delete(destDir, recursive: true);
        Directory.CreateDirectory(destDir);

        var extension = Path.GetExtension(packagePath).ToLowerInvariant();
        if (extension == ".crx")
            ExtractCrx(packagePath, destDir);
        else if (extension == ".zip")
            ZipFile.ExtractToDirectory(packagePath, destDir, overwriteFiles: true);
        else
            throw new InvalidDataException($"Unsupported extension package type '{extension}'. Expected .zip or .crx.");

        var manifestDir = FindManifestDirectory(destDir);
        if (manifestDir is null)
            throw new InvalidDataException("No manifest.json found inside the unpacked extension.");

        return manifestDir;
    }

    private static void ExtractCrx(string crxPath, string destDir)
    {
        using var fs = File.OpenRead(crxPath);
        Span<byte> header = stackalloc byte[12];
        if (fs.Read(header) < 12)
            throw new InvalidDataException("Invalid CRX file: too short.");

        if (header[0] != 'C' || header[1] != 'r' || header[2] != '2' || header[3] != '4')
            throw new InvalidDataException("Invalid CRX magic header.");

        var version = BinaryPrimitives.ReadUInt32LittleEndian(header.Slice(4, 4));
        long zipOffset;
        if (version == 3)
        {
            var headerSize = BinaryPrimitives.ReadUInt32LittleEndian(header.Slice(8, 4));
            zipOffset = 12L + headerSize;
        }
        else if (version == 2)
        {
            Span<byte> extra = stackalloc byte[4];
            if (fs.Read(extra) < 4)
                throw new InvalidDataException("Invalid CRX2 header.");
            var pubKeyLen = BinaryPrimitives.ReadUInt32LittleEndian(header.Slice(8, 4));
            var sigLen = BinaryPrimitives.ReadUInt32LittleEndian(extra);
            zipOffset = 16L + pubKeyLen + sigLen;
        }
        else
        {
            throw new InvalidDataException($"Unsupported CRX version {version}.");
        }

        if (zipOffset >= fs.Length)
            throw new InvalidDataException("Invalid CRX header length.");

        fs.Position = zipOffset;
        using var archive = new ZipArchive(fs, ZipArchiveMode.Read, leaveOpen: false);
        archive.ExtractToDirectory(destDir, overwriteFiles: true);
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

        var hashBytes = SHA256.HashData(Encoding.UTF8.GetBytes($"{packagePath}|{DateTime.UtcNow.Ticks}"));
        var suffix = Convert.ToHexString(hashBytes.AsSpan(0, 4)).ToLowerInvariant();
        return $"{clean}-{suffix}";
    }
}
