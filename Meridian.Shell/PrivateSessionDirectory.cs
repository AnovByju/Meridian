using System.Diagnostics;
using System.Globalization;

namespace Meridian.Shell;

internal sealed class PrivateSessionDirectory
{
    private const string Prefix = "Meridian-Private-";
    private const string Marker = ".meridian-private-session-v1";
    private static readonly TimeSpan StaleAge = TimeSpan.FromHours(1);
    private static int _sweepQueued;
    private readonly object _gate = new();
    private FileStream? _lease;

    internal string Path { get; }

    private PrivateSessionDirectory(string path, FileStream lease)
    {
        Path = path;
        _lease = lease;
    }

    internal static PrivateSessionDirectory Create()
    {
        var parent = new DirectoryInfo(System.IO.Path.GetTempPath());
        if (!PlainDirectory(parent))
            throw new UnauthorizedAccessException("Private browser temporary location is not a local directory.");
        var path = System.IO.Path.Combine(parent.FullName, Prefix + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        var lease = new FileStream(System.IO.Path.Combine(path, Marker), FileMode.CreateNew,
            FileAccess.ReadWrite, FileShare.None);
        return new PrivateSessionDirectory(path, lease);
    }

    internal void RecordBrowser(uint processId)
    {
        lock (_gate)
        {
            if (_lease is not { } lease || processId == 0) return;
            var value = System.Text.Encoding.ASCII.GetBytes(processId.ToString(CultureInfo.InvariantCulture));
            lease.Position = 0;
            lease.Write(value);
            lease.SetLength(value.Length);
            lease.Flush(flushToDisk: true);
        }
    }

    internal void EraseAfterClose()
    {
        lock (_gate)
        {
            if (_lease is not { } lease) return;
            _lease = null;
            lease.Dispose();
        }
        _ = RetryEraseAsync(new DirectoryInfo(Path), requireStale: false);
    }

    internal static void QueueStaleSweep()
    {
        if (Interlocked.Exchange(ref _sweepQueued, 1) != 0) return;
        _ = Task.Run(() =>
        {
            try
            {
                var parent = new DirectoryInfo(System.IO.Path.GetTempPath());
                if (!PlainDirectory(parent)) return;
                foreach (var dir in parent.EnumerateDirectories(Prefix + "*"))
                    TryErase(dir, requireStale: true);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        });
    }

    private static async Task RetryEraseAsync(DirectoryInfo dir, bool requireStale)
    {
        // Let WebView2 release its remaining SQLite and cache handles after exit.
        for (var i = 0; i < 6; i++)
        {
            if (TryErase(dir, requireStale)) return;
            await Task.Delay(250 * (i + 1));
        }
    }

    private static bool TryErase(DirectoryInfo dir, bool requireStale)
    {
        try
        {
            dir.Refresh();
            if (!dir.Exists) return true;
            var parent = new DirectoryInfo(System.IO.Path.GetTempPath());
            if (!string.Equals(dir.Parent?.FullName.TrimEnd(System.IO.Path.DirectorySeparatorChar),
                               parent.FullName.TrimEnd(System.IO.Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase) ||
                !dir.Name.StartsWith(Prefix, StringComparison.Ordinal) ||
                !Guid.TryParseExact(dir.Name.AsSpan(Prefix.Length), "N", out _) ||
                !PlainDirectory(dir))
                return false;
            var marker = new FileInfo(System.IO.Path.Combine(dir.FullName, Marker));
            if (!marker.Exists || (marker.Attributes & FileAttributes.ReparsePoint) != 0 ||
                (requireStale && DateTime.UtcNow - marker.LastWriteTimeUtc < StaleAge))
                return false;
            // An active Meridian host keeps this marker exclusively open. After an
            // abnormal shutdown also refuse cleanup while its WebView2 PID exists.
            using (var lease = new FileStream(marker.FullName, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                if (requireStale)
                {
                    if (lease.Length == 0)
                    {
                        // An interrupted initialization could have started WebView2
                        // before recording its PID. Only remove a marker-only folder.
                        if (dir.EnumerateFileSystemInfos().Skip(1).Any()) return false;
                    }
                    else
                    {
                        if (lease.Length > 10) return false;
                        using var reader = new StreamReader(lease);
                        if (!int.TryParse(reader.ReadToEnd(), NumberStyles.None, CultureInfo.InvariantCulture, out var pid) ||
                            pid <= 0 || IsProcessPresent(pid)) return false;
                    }
                }
            }
            if (!CheckTree(dir)) return false;
            dir.Delete(recursive: true);
            return true;
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    private static bool IsProcessPresent(int pid)
    {
        try { using var process = Process.GetProcessById(pid); return !process.HasExited; }
        catch (ArgumentException) { return false; }
        catch (InvalidOperationException) { return true; }
        catch (System.ComponentModel.Win32Exception) { return true; }
    }

    private static bool CheckTree(DirectoryInfo root)
    {
        if ((root.Attributes & FileAttributes.ReparsePoint) != 0) return false;
        foreach (var item in root.EnumerateFileSystemInfos())
        {
            if ((item.Attributes & FileAttributes.ReparsePoint) != 0 ||
                item is DirectoryInfo child && !CheckTree(child)) return false;
        }
        return true;
    }

    internal static bool PlainDirectory(DirectoryInfo dir)
    {
        for (DirectoryInfo? current = dir; current is not null; current = current.Parent)
            if (!current.Exists || (current.Attributes & FileAttributes.ReparsePoint) != 0)
                return false;
        return true;
    }
}
