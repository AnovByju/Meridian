using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.Storage.Streams;

namespace Meridian.Shell;

internal sealed record VaultCapturedImage(byte[] Bytes, string SuggestedName);

/// <summary>Extracts actual image data after a deliberate Vault paste or drop. Never dereferences an image URL.</summary>
internal static class VaultImageCapture
{
    private const int MaxInputBytes = 32 * 1024 * 1024;
    private const int MaxMarkupChars = 3 * 1024 * 1024;
    private const uint MaxEdge = 4096;
    private const ulong MaxPixels = 12_000_000;
    private const uint CfDib = 8, CfDibV5 = 17;
    private const string NativePng = "PNG";
    private static readonly SemaphoreSlim DecodeSlot = new(1, 1);
    private static readonly Regex EmbeddedImage = new(
        """<img\b[^>]*?[\t\r\n ]src[\t\r\n ]*=[\t\r\n ]*["'](?<data>data:image/(?:png|jpeg);base64,[a-z0-9+/=]+)["']""",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private enum ImageKind { Png, Jpeg, Gif, Bmp, WebP }

    internal static async Task<VaultCapturedImage?> ReadAsync(DataPackageView data, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(data);
        ct.ThrowIfCancellationRequested();
        if (data.Contains(NativePng))
        {
            var image = await TryFormat(async () =>
            {
                var payload = await data.GetDataAsync(NativePng).AsTask(ct);
                var bytes = payload switch
                {
                    byte[] raw when raw.Length is > 0 and <= MaxInputBytes => raw.ToArray(),
                    IBuffer buffer when buffer.Length is > 0 and <= MaxInputBytes => buffer.ToArray(0, (int)Math.Min(buffer.Length, MaxInputBytes)),
                    InMemoryRandomAccessStream memory when memory.Size is > 0 and <= MaxInputBytes =>
                        await CopyMemoryAsync(memory, ct),
                    _ => null
                };
                return bytes is null ? null : await DecodeAsync(bytes, ImageKind.Png, "Image.png", ct);
            }, ct);
            if (image is not null) return image;
        }

        if (data.Contains(StandardDataFormats.StorageItems))
        {
            var image = await TryFormat(async () =>
            {
                var items = await data.GetStorageItemsAsync().AsTask(ct);
                // Do not pick a single image out of a mixed selection of files.
                if (items.Count != 1 || items[0] is not StorageFile item) return null;
                var path = item.Path;
                var kind = Path.GetExtension(path).ToLowerInvariant() switch
                {
                    ".png" => (ImageKind?)ImageKind.Png,
                    ".jpg" or ".jpeg" => ImageKind.Jpeg,
                    ".gif" => ImageKind.Gif,
                    ".bmp" => ImageKind.Bmp,
                    ".webp" => ImageKind.WebP,
                    _ => null
                };
                if (kind is null) return null;
                var bytes = await Task.Run(() => ReadLocalAsync(path, ct), ct);
                return bytes is null ? null : await DecodeAsync(bytes, kind.Value, SuggestName(path), ct);
            }, ct);
            if (image is not null) return image;
        }

        if (data.Contains(StandardDataFormats.Html))
        {
            var image = await TryFormat(async () =>
            {
                var html = await data.GetHtmlFormatAsync().AsTask(ct);
                if (html.Length is 0 or > MaxMarkupChars) return null;
                var match = EmbeddedImage.Match(html);
                return match.Success ? await ReadDataUriAsync(match.Groups["data"].Value, ct) : null;
            }, ct);
            if (image is not null) return image;
        }

        if (data.Contains(StandardDataFormats.WebLink))
        {
            return await TryFormat(async () =>
            {
                var link = await data.GetWebLinkAsync().AsTask(ct);
                return await ReadDataUriAsync(link.OriginalString, ct);
            }, ct);
        }

        // GetBitmapAsync returns an opaque RandomAccessStreamReference. It can point at
        // an HTTP URI (or remote StorageFile); never open it. Explicit paste reads OS
        // bitmap bytes via ReadClipboardBitmapAsync instead.
        return null;
    }

    /// <summary>Explicit Paste Image only. Does not access text, links, or file lists.</summary>
    internal static Task<VaultCapturedImage?> ReadClipboardBitmapAsync(CancellationToken ct = default) =>
        TryFormat(async () =>
        {
            ct.ThrowIfCancellationRequested();
            var image = ReadClipboardSnapshot();
            return image is { } snapshot ? await DecodeAsync(snapshot.Bytes, snapshot.Kind, "Image.png", ct) : null;
        }, ct);

    private static async Task<VaultCapturedImage?> TryFormat(Func<Task<VaultCapturedImage?>> read, CancellationToken ct)
    {
        try { return await read(); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) when (ex is not (OutOfMemoryException or StackOverflowException))
        {
            // Clipboard owners can disappear during paste; malformed and unsupported data is not imported.
            return null;
        }
    }

    private static async Task<VaultCapturedImage?> ReadDataUriAsync(string value, CancellationToken ct)
    {
        const string png = "data:image/png;base64,";
        const string jpeg = "data:image/jpeg;base64,";
        if (value.Length > MaxMarkupChars) return null;
        var kind = value.StartsWith(png, StringComparison.OrdinalIgnoreCase) ? (ImageKind?)ImageKind.Png :
            value.StartsWith(jpeg, StringComparison.OrdinalIgnoreCase) ? ImageKind.Jpeg : null;
        if (kind is null) return null;
        int offset = kind == ImageKind.Png ? png.Length : jpeg.Length;
        int encodedLength = value.Length - offset;
        if (encodedLength == 0 || encodedLength % 4 != 0) return null;
        byte[] bytes = new byte[encodedLength / 4 * 3];
        if (!Convert.TryFromBase64Chars(value.AsSpan(offset), bytes, out int count) || count == 0) return null;
        if (count != bytes.Length) Array.Resize(ref bytes, count);
        return await DecodeAsync(bytes, kind.Value, "Image.png", ct);
    }

    private static async Task<byte[]?> CopyMemoryAsync(InMemoryRandomAccessStream memory, CancellationToken ct)
    {
        using var view = memory.GetInputStreamAt(0);
        using var stream = view.AsStreamForRead();
        var size = memory.Size;
        if (size is 0 or > MaxInputBytes) return null;
        var bytes = new byte[(int)size];
        await stream.ReadExactlyAsync(bytes, ct);
        return bytes;
    }

    private static async Task<byte[]?> ReadLocalAsync(string path, CancellationToken ct)
    {
        if (!IsPlainLocalFile(path, ct)) return null;
        await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        var resolved = new StringBuilder(4096);
        uint length = GetFinalPathNameByHandle(file.SafeFileHandle, resolved, (uint)resolved.Capacity, 0);
        if (length == 0 || length >= resolved.Capacity ||
            !string.Equals(resolved.ToString(), @"\\?\" + path, StringComparison.OrdinalIgnoreCase) ||
            !IsPlainLocalFile(path, ct))
            return null;
        var size = file.Length;
        if (size is < 1 or > MaxInputBytes) return null;
        var bytes = new byte[(int)size];
        await file.ReadExactlyAsync(bytes, ct);
        return bytes;
    }

    private static bool IsPlainLocalFile(string path, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path) ||
            !string.Equals(path, Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase)) return false;
        string? root = Path.GetPathRoot(path);
        // Reject UNC, devices, and mapped network drives before any file access.
        if (root is null || root.Length != 3 || root[1] != ':' || root[2] != '\\' ||
            new DriveInfo(root).DriveType is not (DriveType.Fixed or DriveType.Removable or DriveType.Ram)) return false;
        var rest = path[root.Length..];
        if (rest.Length == 0 || rest.IndexOfAny([':', '<', '>', '"', '|', '?', '*', '/']) >= 0) return false;
        var segments = rest.Split('\\');
        for (var i = 0; i < segments.Length; i++)
        {
            ct.ThrowIfCancellationRequested();
            var part = segments[i];
            if (part.Length == 0 || part.EndsWith('.') || part.EndsWith(' ') || part.Any(char.IsControl)) return false;
            root = Path.Combine(root, part);
            var attr = File.GetAttributes(root);
            if ((attr & (System.IO.FileAttributes.ReparsePoint | System.IO.FileAttributes.Offline | System.IO.FileAttributes.Device)) != 0 ||
                attr.HasFlag(System.IO.FileAttributes.Directory) != (i < segments.Length - 1)) return false;
        }
        return true;
    }

    private static string SuggestName(string path)
    {
        var stem = new string(Path.GetFileNameWithoutExtension(path)
            .Where(c => char.IsLetterOrDigit(c) || c is '-' or '_' or ' ').Take(80).ToArray()).Trim();
        return (stem.Length == 0 ? "Image" : stem) + ".png";
    }

    private static async Task<VaultCapturedImage?> DecodeAsync(byte[] bytes, ImageKind kind, string name, CancellationToken ct)
    {
        if (bytes.Length is 0 or > MaxInputBytes || !Matches(bytes, kind)) return null;
        if (kind == ImageKind.Bmp)
        {
            if (bytes.Length < 54) return null;
            var clean = DibToBmp(bytes.AsSpan(14));
            if (clean is null || BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(10)) !=
                BinaryPrimitives.ReadInt32LittleEndian(clean.AsSpan(10))) return null;
            bytes = clean;
        }
        await DecodeSlot.WaitAsync(ct);
        try
        {
            using var source = new MemoryStream(bytes, writable: false);
            using var input = source.AsRandomAccessStream();
            var codec = kind switch
            {
                ImageKind.Png => BitmapDecoder.PngDecoderId,
                ImageKind.Jpeg => BitmapDecoder.JpegDecoderId,
                ImageKind.Gif => BitmapDecoder.GifDecoderId,
                ImageKind.Bmp => BitmapDecoder.BmpDecoderId,
                _ => Guid.Empty // Header-verified WebP, if the installed Windows codec supports it.
            };
            var opening = codec == Guid.Empty ? BitmapDecoder.CreateAsync(input) : BitmapDecoder.CreateAsync(codec, input);
            var decoder = await opening.AsTask(ct);
            if (!SafeDimensions(decoder.PixelWidth, decoder.PixelHeight) ||
                !SafeDimensions(decoder.OrientedPixelWidth, decoder.OrientedPixelHeight)) return null;
            // Decode one bounded frame, and drop source metadata or any trailing payload.
            var pixelData = await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Straight,
                new BitmapTransform(), ExifOrientationMode.RespectExifOrientation, ColorManagementMode.DoNotColorManage).AsTask(ct);
            var pixels = pixelData.DetachPixelData();
            if ((ulong)pixels.Length != 4 * (ulong)decoder.OrientedPixelWidth * decoder.OrientedPixelHeight) return null;
            using var output = new InMemoryRandomAccessStream();
            var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, output).AsTask(ct);
            encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Straight, decoder.OrientedPixelWidth,
                decoder.OrientedPixelHeight, 96, 96, pixels);
            await encoder.FlushAsync().AsTask(ct);
            if (output.Size is 0 or > MaxInputBytes) return null;
            output.Seek(0);
            var result = new byte[(int)output.Size];
            using var outputStream = output.AsStreamForRead();
            await outputStream.ReadExactlyAsync(result, ct);
            return Matches(result, ImageKind.Png) ? new VaultCapturedImage(result, name) : null;
        }
        finally { DecodeSlot.Release(); }
    }

    private static bool SafeDimensions(uint width, uint height) =>
        width is > 0 and <= MaxEdge && height is > 0 and <= MaxEdge && (ulong)width * height <= MaxPixels;

    private static bool Matches(ReadOnlySpan<byte> input, ImageKind kind) => kind switch
    {
        ImageKind.Png => input.StartsWith<byte>([0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a]),
        ImageKind.Jpeg => input.StartsWith<byte>([0xff, 0xd8, 0xff]),
        ImageKind.Gif => input.StartsWith("GIF87a"u8) || input.StartsWith("GIF89a"u8),
        ImageKind.Bmp => input.StartsWith("BM"u8),
        ImageKind.WebP => input.Length >= 12 && input.StartsWith("RIFF"u8) && input[8..].StartsWith("WEBP"u8),
        _ => false
    };

    private static (byte[] Bytes, ImageKind Kind)? ReadClipboardSnapshot()
    {
        if (!OpenClipboard(IntPtr.Zero)) return null;
        try
        {
            uint png = RegisterClipboardFormat(NativePng);
            if (png != 0 && ReadGlobal(png) is { } pngData && Matches(pngData, ImageKind.Png))
                return (pngData, ImageKind.Png);
            if (ReadGlobal(CfDibV5) is { } dibV5 && DibToBmp(dibV5) is { } bmpV5)
                return (bmpV5, ImageKind.Bmp);
            return ReadGlobal(CfDib) is { } dib && DibToBmp(dib) is { } bmp ? (bmp, ImageKind.Bmp) : null;
        }
        finally { CloseClipboard(); }
    }

    private static byte[]? ReadGlobal(uint format)
    {
        var handle = GetClipboardData(format);
        if (handle == IntPtr.Zero) return null;
        var size = GlobalSize(handle).ToUInt64();
        if (size is 0 or > MaxInputBytes) return null;
        var address = GlobalLock(handle);
        if (address == IntPtr.Zero) return null;
        try
        {
            var result = new byte[(int)size];
            Marshal.Copy(address, result, 0, result.Length);
            return result;
        }
        finally { GlobalUnlock(handle); }
    }

    // Clipboard DIB bitmaps have no BMP file header. Accept only well-bounded
    // uncompressed RGB or BITFIELDS with 24/32-bit pixels and no profile/palette.
    internal static byte[]? DibToBmp(ReadOnlySpan<byte> dib)
    {
        if (dib.Length is < 40 or > MaxInputBytes - 14) return null;
        uint header = BinaryPrimitives.ReadUInt32LittleEndian(dib);
        if (header is not (40 or 52 or 56 or 108 or 124) || header > dib.Length) return null;
        var width = BinaryPrimitives.ReadInt32LittleEndian(dib[4..]);
        var height = BinaryPrimitives.ReadInt32LittleEndian(dib[8..]);
        var bpp = BinaryPrimitives.ReadUInt16LittleEndian(dib[14..]);
        var compression = BinaryPrimitives.ReadUInt32LittleEndian(dib[16..]);
        if (width <= 0 || height == int.MinValue || !SafeDimensions((uint)width, (uint)Math.Abs(height)) ||
            BinaryPrimitives.ReadUInt16LittleEndian(dib[12..]) != 1 || bpp is not (24 or 32) ||
            compression is not (0 or 3) || BinaryPrimitives.ReadUInt32LittleEndian(dib[32..]) != 0)
            return null;
        if (header >= 108 && BinaryPrimitives.ReadUInt32LittleEndian(dib[56..]) is 0x4C494E4B or 0x4D424544)
            return null; // Reject linked/embedded color profiles in native DIB fallback.
        if (header == 124 && (BinaryPrimitives.ReadUInt32LittleEndian(dib[112..]) != 0 ||
            BinaryPrimitives.ReadUInt32LittleEndian(dib[116..]) != 0))
            return null;
        int offset = (int)header + (header == 40 && compression == 3 ? 12 : 0);
        long stride = ((long)width * bpp + 31) / 32 * 4;
        long length = offset + stride * Math.Abs(height);
        if (length > dib.Length || length > MaxInputBytes - 14) return null;
        var bmp = new byte[14 + (int)length];
        bmp[0] = (byte)'B';
        bmp[1] = (byte)'M';
        BinaryPrimitives.WriteInt32LittleEndian(bmp.AsSpan(2), bmp.Length);
        BinaryPrimitives.WriteInt32LittleEndian(bmp.AsSpan(10), offset + 14);
        dib[..(int)length].CopyTo(bmp.AsSpan(14));
        return bmp;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetFinalPathNameByHandle(SafeFileHandle file, StringBuilder path, uint length, uint flags);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenClipboard(IntPtr window);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseClipboard();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern uint RegisterClipboardFormat(string format);
    [DllImport("user32.dll")]
    private static extern IntPtr GetClipboardData(uint format);
    [DllImport("kernel32.dll")]
    private static extern UIntPtr GlobalSize(IntPtr handle);
    [DllImport("kernel32.dll")]
    private static extern IntPtr GlobalLock(IntPtr handle);
    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalUnlock(IntPtr handle);
}
