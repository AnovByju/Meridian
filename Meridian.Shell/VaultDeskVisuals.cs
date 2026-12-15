using System.Globalization;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text;
using Meridian.Core.Data;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics.Imaging;
using Windows.UI;

namespace Meridian.Shell;

internal sealed record VaultDeskVisual(ImageSource? Artwork, IReadOnlyList<Color> Swatches, string? Note = null);

internal static class VaultDeskVisuals
{
    private const int MaxImageBytes = 32 * 1024 * 1024;
    private const int MaxPaletteBytes = 128 * 1024;
    private const int MaxFontBytes = 12 * 1024 * 1024;
    private const int MaxSwatches = 24;
    private static readonly SemaphoreSlim Slots = new(2);
    private static readonly VaultDeskVisual NoPreview = new(null, []);
    private sealed record Rendered(SoftwareBitmap? Bitmap = null, IReadOnlyList<Color>? Swatches = null);

    /// <summary>Call from the UI thread. The local load/decoding is bounded and runs off the UI thread.</summary>
    internal static async Task<VaultDeskVisual> LoadAsync(VaultDownloadEntry item, CancellationToken cancellationToken)
    {
        var extension = Path.GetExtension(item.FullPath).ToLowerInvariant();
        bool image = extension is ".png" or ".jpg" or ".jpeg" or ".gif" or ".bmp" or ".tif" or ".tiff" or ".ico" or ".webp";
        bool palette = extension is ".hex" or ".gpl";
        bool font = extension is ".ttf" or ".otf" or ".ttc";
        if (!image && !palette && !font) return NoPreview;

        await Slots.WaitAsync(cancellationToken);
        try
        {
            var rendered = await Task.Run(async () =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!IsPlainLocalFile(item.FullPath)) return new Rendered();
                using var file = new FileStream(item.FullPath, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.Asynchronous);
                if (file.Length == 0 || file.Length > (image ? MaxImageBytes : palette ? MaxPaletteBytes : MaxFontBytes))
                    return new Rendered();

                if (image)
                    return new Rendered(Bitmap: await DecodePhotoAsync(file, extension, cancellationToken).ConfigureAwait(false));

                var bytes = new byte[checked((int)file.Length)];
                await file.ReadExactlyAsync(bytes, cancellationToken).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                if (palette) return new Rendered(Swatches: ReadSwatches(bytes, extension == ".gpl"));
                byte[]? raster = VaultDeskFontSample.Render(bytes);
                return raster is null ? new Rendered() : new Rendered(Bitmap: SoftwareBitmap.CreateCopyFromBuffer(
                    raster.AsBuffer(), BitmapPixelFormat.Bgra8, VaultDeskFontSample.Width,
                    VaultDeskFontSample.Height, BitmapAlphaMode.Premultiplied));
            }, cancellationToken);

            using var bitmap = rendered.Bitmap;
            cancellationToken.ThrowIfCancellationRequested();
            ImageSource? artwork = null;
            if (bitmap is not null)
            {
                var source = new SoftwareBitmapSource();
                await source.SetBitmapAsync(bitmap).AsTask(cancellationToken);
                artwork = source;
            }

            return new VaultDeskVisual(artwork, rendered.Swatches ?? []);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception ex) when (ex is not (OutOfMemoryException or StackOverflowException))
        {
            // Codec/format unavailable, permissions changed, corrupt file, or invalid UTF-8.
            // Keep the file usable through ordinary Vault actions, without displaying an error dialog.
            return NoPreview;
        }
        finally { Slots.Release(); }
    }

    private static bool IsPlainLocalFile(string path)
    {
        if (!Path.IsPathFullyQualified(path) || !string.Equals(path, Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase))
            return false;
        var root = Path.GetPathRoot(path);
        // Reject UNC/device/named-pipe or network-mapped paths before attempting any file operation.
        if (root is null || root.Length != 3 || root[1] != ':' || root[2] != (char)92 ||
            new DriveInfo(root).DriveType is not (DriveType.Fixed or DriveType.Removable or DriveType.Ram))
            return false;

        string relative = path[root.Length..];
        if (relative.Length == 0 || relative.Contains(':')) return false; // no NTFS alternate streams
        string[] segments = relative.Split(Path.DirectorySeparatorChar);
        string current = root;
        for (int i = 0; i < segments.Length; i++)
        {
            current = Path.Combine(current, segments[i]);
            var attributes = File.GetAttributes(current);
            if ((attributes & (FileAttributes.ReparsePoint | FileAttributes.Offline | FileAttributes.Device)) != 0 ||
                attributes.HasFlag(FileAttributes.Directory) != (i < segments.Length - 1)) return false;
        }
        return true;
    }

    private static async Task<SoftwareBitmap?> DecodePhotoAsync(FileStream file, string extension, CancellationToken token)
    {
        byte[] head = new byte[12];
        int headerLength = await file.ReadAtLeastAsync(head, head.Length, throwOnEndOfStream: false, token).ConfigureAwait(false);
        if (!IsImageHeader(head.AsSpan(0, headerLength), extension)) return null;
        file.Position = 0;
        using var stream = file.AsRandomAccessStream();
        Guid codec = extension switch
        {
            ".png" => BitmapDecoder.PngDecoderId,
            ".jpg" or ".jpeg" => BitmapDecoder.JpegDecoderId,
            ".gif" => BitmapDecoder.GifDecoderId,
            ".bmp" => BitmapDecoder.BmpDecoderId,
            ".tif" or ".tiff" => BitmapDecoder.TiffDecoderId,
            ".ico" => BitmapDecoder.IcoDecoderId,
            _ => Guid.Empty // WebP if the OS decoder is available; its verified header selects the codec.
        };
        var operation = codec == Guid.Empty ? BitmapDecoder.CreateAsync(stream) : BitmapDecoder.CreateAsync(codec, stream);
        var decoder = await operation.AsTask(token).ConfigureAwait(false);
        uint width = decoder.PixelWidth, height = decoder.PixelHeight;
        if (width is 0 or > 12000 || height is 0 or > 12000 || (ulong)width * height > 32_000_000)
            return null;

        var scale = Math.Min(1.0, 480.0 / Math.Max(width, height));
        var transform = new BitmapTransform
        {
            ScaledWidth = Math.Max(1, (uint)Math.Round(width * scale)),
            ScaledHeight = Math.Max(1, (uint)Math.Round(height * scale)),
            InterpolationMode = BitmapInterpolationMode.Fant
        };
        return await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied,
            transform, ExifOrientationMode.RespectExifOrientation, ColorManagementMode.DoNotColorManage)
            .AsTask(token).ConfigureAwait(false);
    }

    private static bool IsImageHeader(ReadOnlySpan<byte> prefix, string extension) => extension switch
    {
        ".png" => prefix.StartsWith<byte>([0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a]),
        ".jpg" or ".jpeg" => prefix.StartsWith<byte>([0xff, 0xd8, 0xff]),
        ".gif" => prefix.StartsWith("GIF87a"u8) || prefix.StartsWith("GIF89a"u8),
        ".bmp" => prefix.StartsWith("BM"u8),
        ".tif" or ".tiff" => prefix.StartsWith<byte>([0x49, 0x49, 42, 0]) || prefix.StartsWith<byte>([0x4d, 0x4d, 0, 42]),
        ".ico" => prefix.StartsWith<byte>([0, 0, 1, 0]),
        ".webp" => prefix.Length >= 12 && prefix.StartsWith("RIFF"u8) && prefix[8..].StartsWith("WEBP"u8),
        _ => false
    };

    // UTF-8 .hex is one RGB colour per line (#RRGGBB, RRGGBB, or their shorthand).
    // .gpl is a standard GIMP Palette header and whitespace-separated 8-bit R G B rows.
    internal static IReadOnlyList<Color> ReadSwatches(byte[] bytes, bool gpl)
    {
        if (bytes.Length is 0 or > MaxPaletteBytes) return [];
        using var reader = new StringReader(new UTF8Encoding(false, true).GetString(bytes).TrimStart('\uFEFF'));
        if (gpl && reader.ReadLine()?.Trim() != "GIMP Palette") return [];
        var swatches = new List<Color>();
        var seen = new HashSet<uint>();
        while (reader.ReadLine() is { } line && swatches.Count < MaxSwatches)
        {
            line = line.Trim();
            uint rgb;
            if (gpl)
            {
                if (line.Length == 0 || line[0] == '#' || char.IsLetter(line[0])) continue;
                var parts = line.Split([' ', '\t'], 4, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 3 ||
                    !byte.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out byte r) ||
                    !byte.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out byte g) ||
                    !byte.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out byte b))
                    continue;
                rgb = (uint)(r << 16 | g << 8 | b);
            }
            else
            {
                var value = line.AsSpan();
                if (!value.IsEmpty && value[0] == '#') value = value[1..];
                if (value.Length is not (3 or 6) ||
                    !uint.TryParse(value, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out rgb)) continue;
                if (value.Length == 3)
                    rgb = ((rgb >> 8) & 0xf) * 0x110000 | ((rgb >> 4) & 0xf) * 0x1100 | (rgb & 0xf) * 0x11;
            }
            if (seen.Add(rgb)) swatches.Add(Color.FromArgb(255, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb));
        }
        return swatches;
    }
}
