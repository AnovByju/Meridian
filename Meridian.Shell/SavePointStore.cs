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
        if (!File.Exists(path)) return null;
        if (new FileInfo(path).Length > MaxBytes) throw new InvalidDataException("Draft is too large.");
        var bytes = await File.ReadAllBytesAsync(path);
        var provider = new DataProtectionProvider();
        var clear = await provider.UnprotectAsync(CryptographicBuffer.CreateFromByteArray(bytes));
        CryptographicBuffer.CopyToByteArray(clear, out var json);
        try
        {
            var draft = JsonSerializer.Deserialize<SavedCheckpoint>(json);
            if (draft is not { Fields.Length: > 0 and <= SavePoint.MaxFields } || draft.Key != key ||
                !draft.Fields.All(SavePoint.Valid) || draft.Fields.Select(field => field.Key).Distinct().Count() != draft.Fields.Length)
                throw new InvalidDataException("Draft does not match this page.");
            return draft;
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
        Directory.CreateDirectory(_directory);
        var temporary = Path.Combine(_directory, Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write,
                FileShare.None, 4096, FileOptions.Asynchronous | FileOptions.WriteThrough))
            {
                await stream.WriteAsync(encrypted);
                await stream.FlushAsync();
            }
            File.Move(temporary, PathFor(key), overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }

    internal void Forget(Uri page) => File.Delete(PathFor(Key(page)));
}
