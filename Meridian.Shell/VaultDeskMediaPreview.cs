using Meridian.Core.Data;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Storage;
using Windows.Storage.Streams;

namespace Meridian.Shell;

/// <summary>One transient local media preview per Vault Desk. Call on its UI thread.</summary>
internal sealed class VaultDeskMediaPreview
{
    private sealed class Preview(MediaPlayerElement surface)
    {
        public readonly MediaPlayerElement Surface = surface;
        public readonly CancellationTokenSource Hover = new();
        public MediaPlayer? Player;
        public MediaSource? Source;
        public IRandomAccessStream? Stream;
        public DispatcherQueueTimer? Timer;
        public bool Opened;
    }

    private Preview? _current;

    internal bool IsPlaying => _current?.Opened == true;

    internal static bool CanPreview(VaultDownloadEntry item) =>
        TryGetFormat(item, out _, out _);

    public async Task EnterAsync(VaultDownloadEntry item, MediaPlayerElement surface)
    {
        if (_current?.Surface == surface) return;
        Stop();
        if (!TryGetFormat(item, out var mimeType, out bool video)) return;

        var preview = new Preview(surface);
        _current = preview;
        try
        {
            await Task.Delay(350, preview.Hover.Token);
            if (_current != preview || !IsLocalMediaPath(item.FullPath)) { Finish(preview); return; }

            // Also release a preview whose source never finishes opening.
            var queue = surface.DispatcherQueue;
            preview.Timer = queue.CreateTimer();
            preview.Timer.Interval = TimeSpan.FromSeconds(12);
            preview.Timer.IsRepeating = false;
            preview.Timer.Tick += (_, _) => Finish(preview);
            preview.Timer.Start();

            var file = await StorageFile.GetFileFromPathAsync(item.FullPath);
            if (_current != preview) return;

            var stream = await file.OpenAsync(FileAccessMode.Read);
            if (_current != preview) { stream.Dispose(); return; }
            preview.Stream = stream;
            if (!await HasMediaHeaderAsync(stream, mimeType) || _current != preview)
            {
                Finish(preview);
                return;
            }
            stream.Seek(0);

            var player = new MediaPlayer { AutoPlay = false, IsMuted = video, Volume = video ? 0 : .15 };
            preview.Player = player;
            player.CommandManager.IsEnabled = false;
            player.MediaFailed += (_, _) => queue.TryEnqueue(() => Finish(preview));
            player.MediaEnded += (_, _) => queue.TryEnqueue(() => Finish(preview));
            player.MediaOpened += (_, _) => queue.TryEnqueue(() =>
            {
                if (_current != preview) return;
                try
                {
                    if (video && player.PlaybackSession.NaturalVideoWidth == 0) { Finish(preview); return; }
                    if (video) surface.Visibility = Visibility.Visible;
                    player.Play();
                    preview.Opened = true;
                    preview.Timer!.Stop();
                    preview.Timer.Interval = TimeSpan.FromSeconds(8);
                    preview.Timer.Start();
                }
                catch (Exception) { Finish(preview); }
            });

            // A probe-validated byte stream has no remote source URI or playlist base URL.
            preview.Source = MediaSource.CreateFromStream(stream, mimeType);
            surface.AreTransportControlsEnabled = false;
            surface.SetMediaPlayer(player);
            player.Source = preview.Source;
        }
        catch (Exception)
        {
            // Includes cancellation, file disappearance, and Windows media codec failures.
            Finish(preview);
        }
    }

    public void Leave(MediaPlayerElement surface)
    {
        if (_current?.Surface == surface) Stop();
    }

    public void Stop()
    {
        if (_current is not { } preview) return;
        _current = null;
        preview.Hover.Cancel();
        preview.Hover.Dispose();
        preview.Timer?.Stop();
        preview.Surface.Visibility = Visibility.Collapsed;
        if (preview.Player is { } player)
        {
            try { player.Pause(); } catch (Exception) { }
            try { preview.Surface.SetMediaPlayer(null); } catch (Exception) { }
            try { player.Dispose(); } catch (Exception) { }
        }
        try { preview.Source?.Dispose(); } catch (Exception) { }
        try { preview.Stream?.Dispose(); } catch (Exception) { }
    }

    private void Finish(Preview preview)
    {
        if (_current == preview) Stop();
    }

    private static bool TryGetFormat(VaultDownloadEntry item, out string mimeType, out bool video)
    {
        video = item.FileType == VaultFileType.Video;
        mimeType = (item.FileType, Path.GetExtension(item.FullPath)?.ToLowerInvariant()) switch
        {
            (VaultFileType.Video, ".mp4" or ".m4v") => "video/mp4",
            (VaultFileType.Video, ".webm") => "video/webm",
            (VaultFileType.Audio, ".mp3") => "audio/mpeg",
            (VaultFileType.Audio, ".m4a") => "audio/mp4",
            (VaultFileType.Audio, ".wav") => "audio/wav",
            (VaultFileType.Audio, ".flac") => "audio/flac",
            _ => "",
        };
        if (mimeType.Length == 0 || string.IsNullOrEmpty(item.FullPath)) return false;
        string? root = Path.GetPathRoot(item.FullPath);
        // Accept drive-letter paths only (no relative, device, URL or UNC paths).
        return root is { Length: 3 } && char.IsAsciiLetter(root[0]) && root[1] == ':' &&
            root[2] is '\\' or '/' && item.FullPath.AsSpan(2).IndexOf(':') < 0;
    }

    private static bool IsLocalMediaPath(string path)
    {
        string current = Path.GetFullPath(path);
        var drive = new DriveInfo(Path.GetPathRoot(current)!);
        if (drive.DriveType is not (DriveType.Fixed or DriveType.Removable or DriveType.CDRom or DriveType.Ram))
            return false;

        // Walk from the drive down, so even inspecting a child does not first
        // follow a parent reparse point or try to hydrate a cloud placeholder.
        var components = new Stack<string>();
        for (string? segment = current; segment is not null; segment = Path.GetDirectoryName(segment))
            components.Push(segment);
        foreach (string segment in components)
        {
            const System.IO.FileAttributes forbidden = System.IO.FileAttributes.ReparsePoint | System.IO.FileAttributes.Offline;
            if ((File.GetAttributes(segment) & forbidden) != 0) return false;
        }
        return true;
    }

    private static async Task<bool> HasMediaHeaderAsync(IRandomAccessStream stream, string mimeType)
    {
        // Reject a renamed playlist, webpage, or arbitrary text before passing bytes to the decoder.
        using var reader = new DataReader(stream.GetInputStreamAt(0));
        if (await reader.LoadAsync(12) != 12) return false;
        byte[] header = new byte[12];
        reader.ReadBytes(header);
        return mimeType switch
        {
            "video/mp4" or "audio/mp4" => header.AsSpan(4).StartsWith("ftyp"u8),
            "video/webm" => header.AsSpan().StartsWith(new byte[] { 0x1a, 0x45, 0xdf, 0xa3 }),
            "audio/mpeg" => header.AsSpan().StartsWith("ID3"u8) ||
                (header[0] == 0xff && (header[1] & 0xe0) == 0xe0 && (header[1] & 0x06) != 0),
            "audio/wav" => header.AsSpan().StartsWith("RIFF"u8) && header.AsSpan(8).StartsWith("WAVE"u8),
            "audio/flac" => header.AsSpan().StartsWith("fLaC"u8),
            _ => false,
        };
    }
}
