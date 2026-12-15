using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace Meridian.Core.Extensions;

public static class ChromeStoreClient
{
    public const string DefaultStoreBaseUrl = "https://clients2.google.com/service/update2/crx";
    private static readonly Regex IdRegex = new(@"^[a-p]{32}$", RegexOptions.Compiled);
    private static readonly Regex DetailUrlRegex = new(
        @"^https?://(?:chromewebstore\.google\.com|chrome\.google\.com/webstore)/detail/(?:[^/]+/)?([a-p]{32})(?:[/?#]|$)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    public static bool TryParseExtensionId(string? input, out string id)
    {
        id = "";
        if (string.IsNullOrWhiteSpace(input)) return false;
        var trimmed = input.Trim();
        if (IdRegex.IsMatch(trimmed.ToLowerInvariant()))
        {
            id = trimmed.ToLowerInvariant();
            return true;
        }
        var m = DetailUrlRegex.Match(trimmed);
        if (m.Success)
        {
            id = m.Groups[1].Value.ToLowerInvariant();
            return true;
        }
        return false;
    }

    public static string BuildUpdateUrl(string? storeBaseUrl, string extensionId, string prodVersion)
    {
        var baseUrl = string.IsNullOrWhiteSpace(storeBaseUrl) ? DefaultStoreBaseUrl : storeBaseUrl.TrimEnd('?', '&', '/');
        var ver = string.IsNullOrWhiteSpace(prodVersion) ? "130.0.0.0" : Uri.EscapeDataString(prodVersion);
        return $"{baseUrl}?response=redirect&prodversion={ver}&acceptformat=crx3&x=id%3D{extensionId}%26uc";
    }

    public static bool VerifyCrx3AndDeriveId(byte[] crxBytes, out string derivedId, out string? error)
    {
        derivedId = "";
        error = null;
        if (crxBytes.Length < 12 || crxBytes[0] != 'C' || crxBytes[1] != 'r' || crxBytes[2] != '2' || crxBytes[3] != '4')
        {
            error = "Not a valid CRX3 package (bad magic).";
            return false;
        }
        var version = BitConverter.ToUInt32(crxBytes, 4);
        if (version != 3)
        {
            error = $"Unsupported CRX version {version}; only CRX3 is supported.";
            return false;
        }
        var headerLen = BitConverter.ToInt32(crxBytes, 8);
        if (headerLen <= 0 || 12 + headerLen > crxBytes.Length)
        {
            error = "Invalid CRX3 header length.";
            return false;
        }

        // Parse CrxFileHeader protobuf: field 2 (sha256_with_rsa) or 3 (sha256_with_ecdsa) -> AsymmetricKeyProof.public_key (field 1)
        var header = crxBytes.AsSpan(12, headerLen);
        var pubKey = ExtractFirstPublicKey(header);
        if (pubKey is null || pubKey.Length == 0)
        {
            error = "CRX3 header missing signing public key.";
            return false;
        }

        var hash = SHA256.HashData(pubKey);
        var chars = new char[32];
        for (var i = 0; i < 16; i++)
        {
            chars[i * 2] = (char)('a' + (hash[i] >> 4));
            chars[i * 2 + 1] = (char)('a' + (hash[i] & 0x0F));
        }
        derivedId = new string(chars);
        return true;
    }

    private static byte[]? ExtractFirstPublicKey(ReadOnlySpan<byte> data)
    {
        var pos = 0;
        while (pos < data.Length)
        {
            if (!TryReadVarint(data, ref pos, out var tag)) break;
            var field = (int)(tag >> 3);
            var wire = (int)(tag & 7);
            if (wire == 2)
            {
                if (!TryReadVarint(data, ref pos, out var len) || pos + (int)len > data.Length) break;
                var slice = data.Slice(pos, (int)len);
                pos += (int)len;
                if (field == 2 || field == 3)
                {
                    var key = ExtractField1Bytes(slice);
                    if (key is not null) return key;
                }
            }
            else if (!SkipField(data, ref pos, wire)) break;
        }
        return null;
    }

    private static byte[]? ExtractField1Bytes(ReadOnlySpan<byte> data)
    {
        var pos = 0;
        while (pos < data.Length)
        {
            if (!TryReadVarint(data, ref pos, out var tag)) break;
            var field = (int)(tag >> 3);
            var wire = (int)(tag & 7);
            if (wire == 2)
            {
                if (!TryReadVarint(data, ref pos, out var len) || pos + (int)len > data.Length) break;
                var slice = data.Slice(pos, (int)len);
                pos += (int)len;
                if (field == 1) return slice.ToArray();
            }
            else if (!SkipField(data, ref pos, wire)) break;
        }
        return null;
    }

    private static bool TryReadVarint(ReadOnlySpan<byte> data, ref int pos, out ulong value)
    {
        value = 0;
        var shift = 0;
        while (pos < data.Length && shift < 64)
        {
            var b = data[pos++];
            value |= (ulong)(b & 0x7F) << shift;
            if ((b & 0x80) == 0) return true;
            shift += 7;
        }
        return false;
    }

    private static bool SkipField(ReadOnlySpan<byte> data, ref int pos, int wire)
    {
        switch (wire)
        {
            case 0: return TryReadVarint(data, ref pos, out _);
            case 1: pos += 8; return pos <= data.Length;
            case 5: pos += 4; return pos <= data.Length;
            default: return false;
        }
    }
}
