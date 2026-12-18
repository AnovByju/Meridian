using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Meridian.Core.Engine;
using Windows.Security.Cryptography;
using Windows.Security.Cryptography.DataProtection;

namespace Meridian.Shell;

internal sealed record SavedCheckpoint(string Key, DateTimeOffset SavedAt, SavePointField[] Fields);

internal sealed class SavePointStore(string profileDirectory)
{
    private readonly string _directory = Path.Combine(profileDirectory, "save-points");
    private const int MaxBytes = 1200000;
    internal static readonly TimeSpan Retention = TimeSpan.FromHours(24);
    private static readonly object FileGate = new();

    internal void PruneExpired()
    {
        lock (FileGate)
        {
            try
            {
                var directory = new DirectoryInfo(_directory);
                if (!PrivateSessionDirectory.PlainDirectory(directory)) return;
                var cutoff = DateTime.UtcNow - Retention;
                foreach (var entry in directory.EnumerateFiles())
                {
                    var stem = Path.GetFileNameWithoutExtension(entry.Name);
                    var owned = (entry.Extension.Equals(".draft", StringComparison.OrdinalIgnoreCase) &&
                                 stem.Length == 64 && stem.All(char.IsAsciiHexDigit)) ||
                                (entry.Extension.Equals(".tmp", StringComparison.OrdinalIgnoreCase) &&
                                 Guid.TryParseExact(stem, "N", out _));
                    if (!owned) continue;
                    try
                    {
                        if ((entry.Attributes & FileAttributes.ReparsePoint) == 0 && entry.LastWriteTimeUtc <= cutoff)
                            entry.Delete();
                    }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private string Key(Uri page)
    {
        if (!SavePoint.Supports(page)) throw new ArgumentException("Unsupported Save Point page.");
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            Path.GetFullPath(profileDirectory).ToUpperInvariant() + "\n" + page.AbsoluteUri)));
    }

    private string PathFor(string key) => Path.Combine(_directory, key + ".draft");

    internal async Task<SavedCheckpoint?> ReadAsync(Uri page)
    {
        var key = Key(page);
        var path = PathFor(key);
        byte[] bytes;
        lock (FileGate)
        {
            if (!PrivateSessionDirectory.PlainDirectory(new DirectoryInfo(_directory))) return null;
            var file = new FileInfo(path);
            if (!file.Exists || (file.Attributes & FileAttributes.ReparsePoint) != 0) return null;
            if (file.LastWriteTimeUtc <= DateTime.UtcNow - Retention)
            {
                file.Delete();
                return null;
            }
            if (file.Length > MaxBytes) throw new InvalidDataException("Draft is too large.");
            bytes = File.ReadAllBytes(path);
        }
        var provider = new DataProtectionProvider();
        var clear = await provider.UnprotectAsync(CryptographicBuffer.CreateFromByteArray(bytes));
        CryptographicBuffer.CopyToByteArray(clear, out var json);
        try
        {
            var draft = JsonSerializer.Deserialize<SavedCheckpoint>(json);
            if (draft is not { Fields.Length: > 0 and <= SavePoint.MaxFields } || draft.Key != key ||
                !draft.Fields.All(SavePoint.Valid) || draft.Fields.Select(field => field.Key).Distinct().Count() != draft.Fields.Length)
                throw new InvalidDataException("Draft does not match this page.");
            var age = DateTimeOffset.UtcNow - draft.SavedAt;
            return age >= TimeSpan.Zero && age < Retention ? draft : null;
        }
        finally { CryptographicOperations.ZeroMemory(json); }
    }

    internal async Task WriteAsync(Uri page, SavePointField[] fields)
    {
        var key = Key(page);
        if (fields.Length == 0 || fields.Length > SavePoint.MaxFields || !fields.All(SavePoint.Valid) ||
            fields.Select(field => field.Key).Distinct().Count() != fields.Length)
            throw new ArgumentException("Invalid draft fields.");
        var json = JsonSerializer.SerializeToUtf8Bytes(new SavedCheckpoint(key, DateTimeOffset.UtcNow, fields));
        byte[] encrypted;
        try
        {
            var provider = new DataProtectionProvider("LOCAL=user");
            var protectedBuffer = await provider.ProtectAsync(CryptographicBuffer.CreateFromByteArray(json));
            CryptographicBuffer.CopyToByteArray(protectedBuffer, out encrypted);
        }
        finally { CryptographicOperations.ZeroMemory(json); }

        if (encrypted.Length > MaxBytes) throw new InvalidDataException("Draft is too large.");
        if (!PrivateSessionDirectory.PlainDirectory(new DirectoryInfo(profileDirectory)))
            throw new UnauthorizedAccessException("Draft profile directory is not a local directory.");
        Directory.CreateDirectory(_directory);
        if (!PrivateSessionDirectory.PlainDirectory(new DirectoryInfo(_directory)))
            throw new UnauthorizedAccessException("Draft directory is not a local directory.");
        var temporary = Path.Combine(_directory, Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write,
                FileShare.None, 4096, FileOptions.Asynchronous | FileOptions.WriteThrough))
            {
                await stream.WriteAsync(encrypted);
                await stream.FlushAsync();
            }
            lock (FileGate)
            {
                if (!PrivateSessionDirectory.PlainDirectory(new DirectoryInfo(_directory)))
                    throw new UnauthorizedAccessException("Draft directory changed.");
                File.Move(temporary, PathFor(key), overwrite: true);
            }
        }
        finally
        {
            if (PrivateSessionDirectory.PlainDirectory(new DirectoryInfo(_directory)) && File.Exists(temporary))
                File.Delete(temporary);
        }
    }

    internal void Forget(Uri page)
    {
        lock (FileGate)
        {
            if (!PrivateSessionDirectory.PlainDirectory(new DirectoryInfo(_directory))) return;
            var file = new FileInfo(PathFor(Key(page)));
            if (file.Exists && (file.Attributes & FileAttributes.ReparsePoint) == 0) file.Delete();
        }
    }
}
