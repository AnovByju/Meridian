using System.Buffers.Binary;
using System.Text.Json;
using Meridian.Core.Engine;
using Microsoft.Web.WebView2.Core;

namespace Meridian.Shell.Engine;

public sealed partial class WebView2TabEngine
{
    private sealed record ImageSaveTarget(string Document, Uri Image);
    private const int MaxContextImageBytes = 8 * 1024 * 1024;

    private static ImageSaveTarget? TryGetImageSaveTarget(CoreWebView2 web, CoreWebView2ContextMenuRequestedEventArgs args)
    {
        try
        {
            var target = args.ContextMenuTarget;
            // Some WebView runtimes throw when querying image metadata for a
            // non-image target, even if HasSourceUri reports true.
            if (target.Kind != CoreWebView2ContextMenuTargetKind.Image || !target.HasSourceUri ||
                !Uri.TryCreate(target.SourceUri, UriKind.Absolute, out var source))
                return null;
            // Embedded PNG bytes belong to the hit target and need no fetch.
            if (source.Scheme == "data" && source.OriginalString.StartsWith("data:image/png;base64,", StringComparison.OrdinalIgnoreCase))
                return new(web.Source, source);
            if (source.Scheme is not ("http" or "https" or "data" or "blob") ||
                (!string.IsNullOrEmpty(target.FrameUri) && !StringComparer.Ordinal.Equals(target.FrameUri, target.PageUri)))
                return null;
            return new(web.Source, source);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            // Missing optional image metadata must never reject the entire menu.
            // Save Image As can use the existing WebView command instead.
            return null;
        }
    }

    private async Task<ImageSaveTarget?> TryFindContextPngAtClickAsync(CoreWebView2 web, Windows.Foundation.Point point, string document)
    {
        if (web.Source != document || !double.IsFinite(point.X + point.Y)) return null;
        try
        {
            var position = JsonSerializer.Serialize(new { x = point.X, y = point.Y });
            var expression = $$"""
                (() => {
                    const physical = {{position}};
                    const scale = Math.max(1e-3, window.devicePixelRatio);
                    const image = document.elementFromPoint(physical.x / scale, physical.y / scale);
                    if (!(image instanceof HTMLImageElement) || !image.complete || !image.naturalWidth) return null;
                    const url = image.currentSrc;
                    return url.startsWith('data:image/png;base64,') && url.length < 11200000 ? url : null;
                })()
                """;
            var raw = await web.CallDevToolsProtocolMethodAsync("Runtime.evaluate",
                JsonSerializer.Serialize(new { expression, returnByValue = true })).AsTask().WaitAsync(TimeSpan.FromSeconds(1));
            using var result = JsonDocument.Parse(raw);
            var value = result.RootElement.GetProperty("result");
            if (web.Source == document && value.TryGetProperty("value", out var data) && data.ValueKind == JsonValueKind.String &&
                Uri.TryCreate(data.GetString(), UriKind.Absolute, out var png))
                return new(document, png);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or TimeoutException or System.Runtime.InteropServices.COMException) { }
        return null;
    }

    private async Task<bool> TrySaveMenuImageAsync(CoreWebView2 web, ImageSaveTarget target)
    {
        try
        {
            bool Current() => ReferenceEquals(_core, web) && StringComparer.Ordinal.Equals(web.Source, target.Document);
            if (!Current()) return false;
            var source = target.Image.OriginalString;
            var scheme = target.Image.Scheme;
            // Chromium may suppress a generated anchor download after another
            // download from the same document. A clicked embedded PNG already
            // contains the complete bytes, so stage it through the usual save
            // pipeline without another Chromium download or HTTP request.
            if (source.StartsWith("data:image/png", StringComparison.OrdinalIgnoreCase))
                return TryDecodeContextPng(source, out var png) && Current() &&
                    await SaveEmbeddedContextPngAsync(target, png);
            var direct = scheme == "blob" || scheme == "data" &&
                source.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase) &&
                source.Length <= MaxContextImageBytes * 4 / 3 + 256;
            if (scheme is "http" or "https" && Uri.TryCreate(target.Document, UriKind.Absolute, out var document))
                direct = target.Image.Scheme == document.Scheme && target.Image.IdnHost == document.IdnHost &&
                    target.Image.Port == document.Port && string.IsNullOrEmpty(target.Image.UserInfo);

            string? mime = null, base64 = null;
            string? frameId;
            if (direct)
            {
                using var frames = await CallAsync("Page.getFrameTree", new { });
                frameId = frames.RootElement.GetProperty("frameTree").GetProperty("frame").GetProperty("id").GetString();
                if (scheme == "data") mime = source[5..source.IndexOfAny([';', ','], 5)];
            }
            else if (scheme is "http" or "https")
            {
                // A cross-origin anchor ignores the download attribute. Read
                // only the exact visible Image already loaded in this WebView's
                // top frame cache. No second request, cookie access, or .NET fetch.
                using var resources = await CallAsync("Page.getResourceTree", new { });
                var frame = resources.RootElement.GetProperty("frameTree");
                frameId = frame.GetProperty("frame").GetProperty("id").GetString();
                var image = frame.GetProperty("resources").EnumerateArray().FirstOrDefault(resource =>
                    resource.GetProperty("type").GetString() == "Image" &&
                    resource.GetProperty("url").GetString() == source &&
                    resource.TryGetProperty("contentSize", out var size) &&
                    size.TryGetInt64(out var length) && length is > 0 and <= MaxContextImageBytes);
                if (image.ValueKind != JsonValueKind.Object || string.IsNullOrEmpty(frameId) || !Current())
                    return false;
                mime = image.GetProperty("mimeType").GetString();
                if (mime?.StartsWith("image/", StringComparison.OrdinalIgnoreCase) != true) return false;
                using var resourceContents = await CallAsync("Page.getResourceContent", new { frameId, url = source });
                var body = resourceContents.RootElement;
                if (!body.GetProperty("base64Encoded").GetBoolean()) return false;
                base64 = body.GetProperty("content").GetString();
                if (string.IsNullOrEmpty(base64) || base64.Length > MaxContextImageBytes * 4 / 3 + 4) return false;
            }
            else return false;

            if (string.IsNullOrEmpty(frameId) || !Current()) return false;
            using var world = await CallAsync("Page.createIsolatedWorld", new { frameId, worldName = "MeridianSaveImage" });
            var contextId = world.RootElement.GetProperty("executionContextId").GetInt32();
            if (!Current()) return false;

            var suggested = SaveImageName(target.Image, mime);
            var input = JsonSerializer.Serialize(new { source, suggested, mime, base64 });
            const string inRenderer = """
                ({ source, suggested, mime, base64 }) => {
                    // Reconfirm the actual visible image; do not issue arbitrary
                    // URL downloads on behalf of the page.
                    if (!Array.from(document.images).some(img => img.complete && img.naturalWidth > 0 &&
                            img.currentSrc === source)) return false;
                    const link = document.createElement('a');
                    let objectUrl = null;
                    if (base64 !== null) {
                        const text = atob(base64);
                        const bytes = Uint8Array.from(text, ch => ch.charCodeAt(0));
                        objectUrl = URL.createObjectURL(new Blob([bytes], {type: mime}));
                    }
                    link.href = objectUrl ?? source;
                    link.download = suggested;
                    link.referrerPolicy = 'no-referrer';
                    link.click();
                    if (objectUrl !== null) setTimeout(() => URL.revokeObjectURL(objectUrl), 60000);
                    return true;
                }
                """;
            using var result = await CallAsync("Runtime.evaluate", new
            {
                expression = $"({inRenderer})({input})",
                contextId,
                userGesture = true,
                returnByValue = true
            });
            return result.RootElement.GetProperty("result").TryGetProperty("value", out var value) &&
                value.ValueKind == JsonValueKind.True;
        }
        catch (Exception ex)
        {
            // Fall back to the browser's own command, without logging image URLs
            // (which can contain signed query parameters or inline image content).
            Diagnostics.Log("INFO", $"WebView direct image save unavailable ({ex.GetType().Name}); trying the native command.");
            return false;
        }

        async Task<JsonDocument> CallAsync(string method, object parameters)
        {
            var response = await web.CallDevToolsProtocolMethodAsync(method, JsonSerializer.Serialize(parameters)).AsTask()
                .WaitAsync(TimeSpan.FromMilliseconds(900));
            return JsonDocument.Parse(response);
        }
    }

    private static bool TryDecodeContextPng(string source, out byte[] png)
    {
        const string prefix = "data:image/png;base64,";
        png = [];
        if (!source.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ||
            source.Length > prefix.Length + MaxContextImageBytes * 4 / 3 + 4)
            return false;
        try
        {
            var data = Convert.FromBase64String(source[prefix.Length..]);
            ReadOnlySpan<byte> signature = [137, 80, 78, 71, 13, 10, 26, 10];
            if (data.Length is < 33 or > MaxContextImageBytes ||
                !data.AsSpan(0, 8).SequenceEqual(signature) ||
                !data.AsSpan(12, 4).SequenceEqual("IHDR"u8)) return false;
            var w = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(16, 4));
            var h = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(20, 4));
            if (w is 0 or > 8192 || h is 0 or > 8192 || (ulong)w * h > 32_000_000) return false;
            png = data;
            return true;
        }
        catch (FormatException) { return false; }
    }

    private async Task<bool> SaveEmbeddedContextPngAsync(ImageSaveTarget target, byte[] png)
    {
        if (DownloadRequested is not { } notify) return false;
        var request = new DownloadRequestedEventArgs(target.Image, "image.png")
        {
            SourcePageUri = Uri.TryCreate(target.Document, UriKind.Absolute, out var owner) ? owner : null
        };
        notify(this, request);
        if (request.Cancel) return true;
        if (request.ResultPath is not { Length: > 0 } path || request.OnCompleted is not { } done)
        {
            request.OnInterrupted?.Invoke();
            return false;
        }

        try
        {
            await using (var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                bufferSize: 4096, useAsync: true))
                await file.WriteAsync(png);
            try { await File.WriteAllTextAsync(path + ":Zone.Identifier", "[ZoneTransfer]\\r\\nZoneId=3\\r\\n"); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
            { /* Filesystems without stream support keep the PNG as a regular file. */ }
            request.OnProgress?.Invoke(png.Length, png.Length);
            done();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            request.OnInterrupted?.Invoke();
            request.OnTerminated?.Invoke(DownloadTermination.Failed);
            Diagnostics.Log("WARN", $"Could not stage embedded image ({ex.GetType().Name}).");
        }
        return true;
    }

    private static string SaveImageName(Uri uri, string? mime)
    {
        var extension = (mime ?? "").ToLowerInvariant() switch
        {
            "image/png" => ".png", "image/jpeg" => ".jpg", "image/webp" => ".webp",
            "image/gif" => ".gif", "image/avif" => ".avif", "image/svg+xml" => ".svg",
            "image/bmp" => ".bmp", "image/x-icon" or "image/vnd.microsoft.icon" => ".ico",
            _ => ""
        };
        if (uri.Scheme is not ("http" or "https")) return "image" + extension;
        var leaf = Path.GetFileName(uri.LocalPath);
        if (string.IsNullOrWhiteSpace(leaf)) return "image" + extension;
        if (leaf.Length > 120) return "image" + extension;
        return Path.HasExtension(leaf) ? leaf : leaf + extension;
    }
}
