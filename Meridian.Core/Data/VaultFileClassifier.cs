namespace Meridian.Core.Data;

public enum VaultFileType { Unknown, Document, Image, Video, Audio, Archive, Installer, Font, Code, Other }

/// <summary>Best-effort catalog label, not a safety or content validation check.</summary>
public static class VaultFileClassifier
{
    public static VaultFileType Classify(string path)
    {
        var extension = Path.GetExtension(path).ToLowerInvariant();
        Span<byte> prefix = stackalloc byte[32];
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1);
            prefix = prefix[..stream.ReadAtLeast(prefix, prefix.Length, throwOnEndOfStream: false)];
        }
        catch (IOException) { prefix = []; }
        catch (UnauthorizedAccessException) { prefix = []; }

        if (prefix.StartsWith("MZ"u8) || prefix.StartsWith("\u007fELF"u8)) return VaultFileType.Installer;
        if (prefix.StartsWith("wOFF"u8) || prefix.StartsWith("wOF2"u8) || prefix.StartsWith("OTTO"u8) ||
            prefix.StartsWith("ttcf"u8) || prefix.StartsWith<byte>([0, 1, 0, 0])) return VaultFileType.Font;
        if (prefix.StartsWith("%PDF-"u8)) return VaultFileType.Document;
        if (prefix.StartsWith<byte>([ 0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a ]) ||
            prefix.StartsWith<byte>([ 0xff, 0xd8, 0xff ]) || prefix.StartsWith("GIF87a"u8) ||
            prefix.StartsWith("GIF89a"u8)) return VaultFileType.Image;
        if (prefix.StartsWith("fLaC"u8) || prefix.StartsWith("ID3"u8)) return VaultFileType.Audio;
        if (prefix.StartsWith("RIFF"u8) && prefix.Length >= 12)
        {
            if (prefix[8..].StartsWith("WEBP"u8)) return VaultFileType.Image;
            if (prefix[8..].StartsWith("WAVE"u8)) return VaultFileType.Audio;
            if (prefix[8..].StartsWith("AVI "u8)) return VaultFileType.Video;
        }
        if (prefix.StartsWith("PK\u0003\u0004"u8) || prefix.StartsWith("PK\u0005\u0006"u8))
            return extension switch
            {
                ".docx" or ".xlsx" or ".pptx" or ".odt" or ".ods" or ".odp" or ".epub" => VaultFileType.Document,
                ".msix" or ".msixbundle" or ".appx" or ".appxbundle" or ".apk" => VaultFileType.Installer,
                _ => VaultFileType.Archive
            };
        if (prefix.StartsWith("Rar!\u001a\u0007"u8) || prefix.StartsWith<byte>([ 0x1f, 0x8b ]) ||
            prefix.StartsWith<byte>([ 0x37, 0x7a, 0xbc, 0xaf, 0x27, 0x1c ])) return VaultFileType.Archive;

        return extension switch
        {
            ".pdf" or ".txt" or ".md" or ".rtf" or ".doc" or ".docx" or ".xls" or ".xlsx" or ".ppt" or ".pptx" or
                ".csv" or ".tsv" or ".odt" or ".ods" or ".odp" or ".epub" => VaultFileType.Document,
            ".png" or ".jpg" or ".jpeg" or ".gif" or ".webp" or ".svg" or ".avif" or ".heic" or ".bmp" or ".ico" or
                ".tif" or ".tiff" => VaultFileType.Image,
            ".mp4" or ".m4v" or ".mov" or ".webm" or ".mkv" or ".avi" or ".wmv" => VaultFileType.Video,
            ".mp3" or ".m4a" or ".wav" or ".flac" or ".ogg" or ".opus" or ".aac" => VaultFileType.Audio,
            ".zip" or ".7z" or ".rar" or ".tar" or ".gz" or ".bz2" or ".xz" or ".cab" => VaultFileType.Archive,
            ".exe" or ".msi" or ".msix" or ".msixbundle" or ".appx" or ".appxbundle" or ".apk" => VaultFileType.Installer,
            ".ttf" or ".otf" or ".ttc" or ".woff" or ".woff2" or ".eot" => VaultFileType.Font,
            ".c" or ".h" or ".cpp" or ".hpp" or ".cs" or ".java" or ".kt" or ".rs" or ".go" or ".py" or ".rb" or
                ".php" or ".swift" or ".js" or ".mjs" or ".jsx" or ".ts" or ".tsx" or ".json" or ".yaml" or ".yml" or
                ".toml" or ".sql" or ".html" or ".htm" or ".css" or ".scss" or ".sh" or ".ps1" => VaultFileType.Code,
            "" => VaultFileType.Unknown,
            _ => VaultFileType.Other
        };
    }
}
