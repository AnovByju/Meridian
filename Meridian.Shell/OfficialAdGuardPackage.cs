using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using Meridian.Core.Extensions;

namespace Meridian.Shell;

internal static class OfficialAdGuardPackage
{
    internal const string Version = "5.6.3";
    private const string ManifestVersion = "5.6.3.12";
    private const string Digest = "51AE829F5A53C02D3EE88651D949D9005620894071390D64E2700EECA8381FA1";
    private const long ArchiveLength = 31720194;
    private static readonly Uri Archive = new($"https://github.com/AdguardTeam/AdguardBrowserExtension/releases/download/v{Version}/chrome-mv3.zip");
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly HttpClient Client = new() { Timeout = Timeout.InfiniteTimeSpan };

    internal static async Task<string> GetUnpackedAsync(string root, CancellationToken ct)
    {
        await Gate.WaitAsync(ct);
        try
        {
            var cache = Path.Combine(root, "OfficialExtensions", "AdGuard");
            Directory.CreateDirectory(cache);

            // Do not trust the legacy unpacked cache or a saved checksum marker. Only
            // reuse archive bytes that still match the pin, and extract for each install.
            var cachedArchive = Path.Combine(cache, $"package-{Version}.zip");
            var nonce = Guid.NewGuid().ToString("N");
            var pending = Path.Combine(cache, ".pending-" + nonce);
            Directory.CreateDirectory(pending);
            try
            {
                var fresh = Path.Combine(pending, "download.zip");
                var source = File.Exists(cachedArchive) ? cachedArchive : fresh;
                if (source == fresh) await DownloadVerifiedAsync(fresh, ct);
                var unpacked = Path.Combine(pending, "unpacked");
                try
                {
                    await ExtractVerifiedAsync(source, unpacked, ct);
                }
                catch (InvalidDataException) when (source == cachedArchive && !Directory.Exists(unpacked))
                {
                    await DownloadVerifiedAsync(fresh, ct);
                    await ExtractVerifiedAsync(fresh, unpacked, ct);
                }
                ValidateManifest(unpacked);
                if (File.Exists(fresh)) File.Move(fresh, cachedArchive, overwrite: true);

                // Existing extension registrations keep their original on-disk paths.
                var install = Path.Combine(cache, $"verified-{Version}-{nonce}");
                Directory.Move(unpacked, install);
                return install;
            }
            finally
            {
                if (Directory.Exists(pending))
                {
                    try { Directory.Delete(pending, recursive: true); }
                    catch (IOException ex) { Diagnostics.Log("WARN", $"AdGuard temporary cleanup: {ex.GetType().Name}"); }
                    catch (UnauthorizedAccessException ex) { Diagnostics.Log("WARN", $"AdGuard temporary cleanup: {ex.GetType().Name}"); }
                }
            }
        }
        finally { Gate.Release(); }
    }

    private static async Task ExtractVerifiedAsync(string path, string destination, CancellationToken ct)
    {
        // Authenticate and extract through the very same handle. Do not allow concurrent
        // writers or replacement to turn this into a hash-one-file, extract-a-different-file operation.
        await using var source = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (source.Length != ArchiveLength ||
            !string.Equals(Convert.ToHexString(await SHA256.HashDataAsync(source, ct)), Digest, StringComparison.Ordinal))
            throw new InvalidDataException("AdGuard archive no longer matches the official digest.");
        source.Position = 0;
        Directory.CreateDirectory(destination);
        await Task.Run(() =>
        {
            using var archive = new ZipArchive(source, ZipArchiveMode.Read, leaveOpen: true);
            ExtensionUnpacker.ExtractChecked(archive, destination, ct);
        }, ct);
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
