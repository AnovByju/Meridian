using System.Text.Json;

namespace Meridian.Shell.Engine;

internal enum PictureInPictureResult { Entered, Exited, NoVideo, Blocked, Unavailable, ActivationRequired, Failed }

public sealed partial class WebView2TabEngine
{
    private bool _nativePictureInPictureCandidate;

    internal async Task<PictureInPictureResult> TogglePictureInPictureAsync()
    {
        if (_core is null) return PictureInPictureResult.Unavailable;

        // Call only from an explicit native UI action. Chromium still enforces
        // site policy and owns both the floating window and the original player.
        const string expression = """
            (async () => {
                try {
                    if (document.pictureInPictureElement) {
                        await document.exitPictureInPicture();
                        return 'Exited';
                    }
                    const visibleArea = v => {
                        if (getComputedStyle(v).visibility !== 'visible') return 0;
                        const r = v.getBoundingClientRect();
                        const width = Math.max(0, Math.min(innerWidth, r.right) - Math.max(0, r.left));
                        const height = Math.max(0, Math.min(innerHeight, r.bottom) - Math.max(0, r.top));
                        return width * height;
                    };
                    const videos = Array.from(document.querySelectorAll('video'))
                        .filter(v => v.isConnected && v.readyState >= 1 && v.videoWidth > 0 && !v.ended)
                        .slice(0, 32)
                        .map(v => ({ video: v, area: visibleArea(v), playing: !v.paused }))
                        .filter(v => v.area > 0);
                    if (!videos.length) return 'NoVideo';
                    const video = videos.filter(v => !v.video.disablePictureInPicture)
                        .sort((a, b) => Number(b.playing) - Number(a.playing) || b.area - a.area)[0]?.video;
                    if (!video) return 'Blocked';
                    if (!document.pictureInPictureEnabled ||
                        typeof video.requestPictureInPicture !== 'function') return 'Unavailable';
                    await video.requestPictureInPicture();
                    return document.pictureInPictureElement === video ? 'Entered' : 'Failed';
                } catch (e) {
                    if (e.name === 'NotAllowedError') return 'ActivationRequired';
                    if (e.name === 'SecurityError' || e.name === 'InvalidStateError') return 'Blocked';
                    if (e.name === 'NotSupportedError') return 'Unavailable';
                    return 'Failed';
                }
            })()
            """;

        try
        {
            var value = await EvaluatePictureInPictureAsync(expression, userGesture: true);
            if (value.ValueKind != JsonValueKind.String ||
                !Enum.TryParse<PictureInPictureResult>(value.GetString(), out var parsed))
                return PictureInPictureResult.Failed;

            if (parsed == PictureInPictureResult.Entered)
            {
                _nativePictureInPictureCandidate = true;
                SetBackgroundMemoryMode(low: false);
            }
            else if (parsed == PictureInPictureResult.Exited)
                _nativePictureInPictureCandidate = false;

            return parsed;
        }
        catch (Exception ex)
        {
            Diagnostics.Log("INFO", $"Picture-in-Picture request unavailable: {ex.GetType().Name}");
            return PictureInPictureResult.Failed;
        }
    }

    private async Task<JsonElement> EvaluatePictureInPictureAsync(string expression, bool userGesture)
    {
        var source = _core?.Source;
        if (source is null) return default;

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        using var frames = JsonDocument.Parse(await CallDevToolsProtocolAsync("Page.getFrameTree", "{}")
            .WaitAsync(timeout.Token));
        var frameId = frames.RootElement.GetProperty("frameTree").GetProperty("frame").GetProperty("id").GetString();
        if (string.IsNullOrEmpty(frameId) || _core?.Source != source) return default;

        // Use the top document's isolated script world so page-overridden DOM
        // methods cannot receive the activation reserved for the native button.
        // Omit universal access: normal site permissions and origins still apply.
        var request = JsonSerializer.Serialize(new { frameId, worldName = "MeridianPictureInPicture" });
        using var world = JsonDocument.Parse(await CallDevToolsProtocolAsync("Page.createIsolatedWorld", request)
            .WaitAsync(timeout.Token));
        var contextId = world.RootElement.GetProperty("executionContextId").GetInt32();
        if (_core?.Source != source) return default;

        var parameters = JsonSerializer.Serialize(new
        {
            expression, contextId, userGesture, awaitPromise = true, returnByValue = true
        });
        using var response = JsonDocument.Parse(await CallDevToolsProtocolAsync("Runtime.evaluate", parameters)
            .WaitAsync(timeout.Token));
        return response.RootElement.TryGetProperty("result", out var result) &&
            result.TryGetProperty("value", out var value) ? value.Clone() : default;
    }

    internal async Task<bool> HasActivePictureInPictureAsync()
    {
        if (!_nativePictureInPictureCandidate) return false;
        try
        {
            var active = await EvaluatePictureInPictureAsync("!!document.pictureInPictureElement", userGesture: false);
            if (active.ValueKind is JsonValueKind.True or JsonValueKind.False)
                _nativePictureInPictureCandidate = active.GetBoolean();
        }
        catch
        {
            // If the result is unknown, don't suspend a possible playing PiP tab.
        }
        return _nativePictureInPictureCandidate;
    }
}
