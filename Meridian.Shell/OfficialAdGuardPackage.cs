using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;

namespace Meridian.Shell;

internal static class OfficialAdGuardPackage
{
    internal const string Version = "5.6.3";
    private const string ManifestVersion = "5.6.3.12";
    private const string Digest = "51AE829F5A53C02D3EE88651D949D9005620894071390D64E2700EECA8381FA1";
    private const long ArchiveLength = 31720194;
    private const long ExpandedLimit = 256L * 1024 * 1024;
    private static readonly Uri Archive = new($"https://github.com/AdguardTeam/AdguardBrowserExtension/releases/download/v{Version}/chrome-mv3.zip");
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly HttpClient Client = new() { Timeout = Timeout.InfiniteTimeSpan };

    internal static async Task<string> GetUnpackedAsync(string root, CancellationToken ct)
    {
        await Gate.WaitAsync(ct);
        try
        {
            var cache = Path.Combine(root, "OfficialExtensions", "AdGuard");
            var release = Path.Combine(cache, Version);
            var final = Path.Combine(release, "unpacked");
            var verified = Path.Combine(release, "sha256");
            if (File.Exists(verified) &&
                string.Equals(await File.ReadAllTextAsync(verified, ct), Digest, StringComparison.Ordinal) &&
                File.Exists(Path.Combine(final, "manifest.json")))
            {
                ValidateManifest(final);
                return final;
            }
            if (Directory.Exists(release))
                throw new IOException("The cached AdGuard package is incomplete. Meridian will not install it.");
            Directory.CreateDirectory(cache);
            var pending = Path.Combine(cache, ".pending-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(pending);
            try
            {
                var zip = Path.Combine(pending, "download.zip");
                await DownloadVerifiedAsync(zip, ct);
                var unpacked = Path.Combine(pending, "unpacked");
                await Task.Run(() => ExtractChecked(zip, unpacked, ct), ct);
                ValidateManifest(unpacked);
                File.Delete(zip);
                await File.WriteAllTextAsync(Path.Combine(pending, "sha256"), Digest, ct);
                Directory.Move(pending, release);
                return final;
            }
            finally
            {
                if (Directory.Exists(pending))
                {
                    try { Directory.Delete(pending, recursive: true); }
                    catch (IOException ex) { Diagnostics.Log("WARN", $"AdGuard temporary cleanup: {ex.Message}"); }
                    catch (UnauthorizedAccessException ex) { Diagnostics.Log("WARN", $"AdGuard temporary cleanup: {ex.Message}"); }
                }
            }
        }
        finally { Gate.Release(); }
    }

    private static async Task DownloadVerifiedAsync(string path, CancellationToken ct)
    {
        using var response = await Client.GetAsync(Archive, HttpCompletionOption.ResponseHeadersRead, ct);
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength is { } length && length != ArchiveLength)
            throw new InvalidDataException("AdGuard package size does not match the official release.");
        await using var input = await response.Content.ReadAsStreamAsync(ct);
        await using var output = File.Create(path);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[64 * 1024];
        long written = 0;
        for (int read; (read = await input.ReadAsync(buffer, ct)) != 0;)
        {
            written += read;
            if (written > ArchiveLength) throw new InvalidDataException("AdGuard package exceeded the expected size.");
            hash.AppendData(buffer, 0, read);
            await output.WriteAsync(buffer.AsMemory(0, read), ct);
        }
        if (written != ArchiveLength || !string.Equals(Convert.ToHexString(hash.GetHashAndReset()), Digest, StringComparison.Ordinal))
            throw new InvalidDataException("AdGuard package did not match the official SHA-256 digest.");
    }

    private static void ExtractChecked(string zip, string folder, CancellationToken ct)
    {
        using var archive = ZipFile.OpenRead(zip);
        if (archive.Entries.Count > 10000 || archive.Entries.Sum(entry => entry.Length) > ExpandedLimit)
            throw new InvalidDataException("AdGuard archive exceeded extraction limits.");
        var root = Path.GetFullPath(folder) + Path.DirectorySeparatorChar;
        foreach (var entry in archive.Entries)
        {
            ct.ThrowIfCancellationRequested();
            if (entry.FullName.Contains(':') || Path.IsPathRooted(entry.FullName) ||
                ((entry.ExternalAttributes >> 16) & 0xF000) == 0xA000 ||
                (entry.ExternalAttributes & (int)FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("Unsafe entry in the AdGuard archive.");
            var dest = Path.GetFullPath(Path.Combine(folder, entry.FullName));
            if (!dest.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("AdGuard archive entry escaped its extraction folder.");
            if (string.IsNullOrEmpty(entry.Name)) Directory.CreateDirectory(dest);
            else
            {
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                entry.ExtractToFile(dest, overwrite: false);
            }
        }
    }

    private static void ValidateManifest(string folder)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(folder, "manifest.json")));
        var manifest = doc.RootElement;
        if (manifest.GetProperty("manifest_version").GetInt32() != 3 ||
            manifest.GetProperty("version").GetString() != ManifestVersion ||
            manifest.GetProperty("name").GetString() != "__MSG_name__")
            throw new InvalidDataException("Unexpected AdGuard extension manifest.");
    }
}
