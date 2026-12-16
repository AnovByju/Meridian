using System.Runtime.InteropServices;
using Meridian.Core.Data;
using Meridian.Core.Engine;

namespace Meridian.Shell;

public sealed partial class MainWindow
{
    private VaultDownloadCatalog? _vaultCatalog;
    private int _activeVaultTransfers;
    internal bool VaultTransferIndicatorsVisibleForTest =>
        DownloadsProgressRing.IsActive && SidebarDownloadProgressPanel.Visibility == Microsoft.UI.Xaml.Visibility.Visible &&
        SidebarDownloadingBadge.Visibility == Microsoft.UI.Xaml.Visibility.Visible;
    private VaultDownloadCatalog VaultCatalog =>
        _vaultCatalog ??= new(Path.Combine(Store.RootDir, "vault.sqlite3"));

    private static string DownloadsRoot =>
        IsTestRun || RequestedDataRoot is not null ? Path.Combine(AppDataRoot, "Downloads") : WindowsDownloadsFolder();

    // Compatibility for legacy callers while Findings UI is removed. Normal
    // browser transfers below never route to or modify this old folder.

    private static string WindowsDownloadsFolder()
    {
        var folder = new Guid("374DE290-123F-4565-9164-39C4925E467B");
        nint path = 0;
        try
        {
            if (SHGetKnownFolderPath(ref folder, 0, 0, out path) == 0 &&
                Marshal.PtrToStringUni(path) is { Length: > 0 } result && Path.IsPathFullyQualified(result))
                return result;
        }
        finally { if (path != 0) Marshal.FreeCoTaskMem(path); }
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
    }

    [DllImport("shell32.dll", ExactSpelling = true)]
    private static extern int SHGetKnownFolderPath(ref Guid folder, uint flags, nint token, out nint path);

    private void PrepareVaultDownload(DownloadRequestedEventArgs request)
    {
        // Private windows do not use this normal-profile handler.
        request.SuppressDefaultUi = true;
        try
        {
            var destination = DownloadsRoot;
            var fileName = SafeVaultFileName(request.SuggestedName);
            // Stage on the destination volume. WebView2 gets an isolated
            // scratch name; completed transfers alone get their final name.
            var stagingDirectory = Path.Combine(destination, ".meridian-downloads-incoming");
            Directory.CreateDirectory(stagingDirectory);
            if (!IsDownloadStagingDirectory(stagingDirectory))
                throw new IOException("The download staging folder is unavailable.");
            var stagingPath = Path.Combine(stagingDirectory, Guid.NewGuid().ToString("N") + Path.GetExtension(fileName));
            var catalog = VaultCatalog; // Reuse local history, including older Findings records.

            var sourcePage = request.SourcePageUri;
            request.ResultPath = stagingPath;
            var progressId = Interlocked.Increment(ref _vaultTransferProgressSequence);
            var visibleTransfer = 0;
            void UpdateTransfer(bool active)
            {
                var next = active ? 1 : 0;
                var prior = Interlocked.Exchange(ref visibleTransfer, next);
                if (prior == next) return;
                Interlocked.Add(ref _activeVaultTransfers, next - prior);
                SetVaultTransferProgressActive(progressId, fileName, active);
                DispatcherQueue.TryEnqueue(UpdateDownloadsIndicator);
            }
            request.OnProgress = (received, total) => SetVaultTransferProgressBytes(progressId, received, total);
            request.OnTransferControls = controls => SetVaultTransferControls(progressId, controls);
            request.OnPaused = paused => SetVaultTransferPaused(progressId, paused);
            request.OnInterrupted = () => UpdateTransfer(false);
            request.OnBrowserFinalizationDelayed = delayed => SetVaultTransferBrowserDelayed(progressId, delayed);
            request.OnTerminated = reason => DispatcherQueue.TryEnqueue(() =>
                ReportVaultDownload(fileName, "", reason switch
                {
                    DownloadTermination.Canceled => "Canceled",
                    DownloadTermination.UnsafeFile => "Blocked: unsafe file",
                    DownloadTermination.BlockedByPolicy => "Blocked by security policy",
                    DownloadTermination.SecurityCheckFailed => "Could not verify file safety",
                    _ => "Download failed"
                }));
            request.OnResuming = () =>
            {
                if (!Directory.Exists(destination) || !IsDownloadStagingDirectory(stagingDirectory)) return false;
                UpdateTransfer(true);
                return true;
            };
            request.OnCompleted = () =>
            {
                MarkDownloadFinalizing(progressId);
                _ = FinishDownloadAsync(catalog, sourcePage, stagingPath, destination, fileName,
                    () => UpdateTransfer(false));
            };
            UpdateTransfer(true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or Microsoft.Data.Sqlite.SqliteException)
        {
            request.Cancel = true;
            Diagnostics.Log("Vault", $"Download location unavailable ({ex.GetType().Name})");
            DispatcherQueue.TryEnqueue(() => ReportVaultDownload(
                SafeVaultFileName(request.SuggestedName), "", "Downloads folder unavailable"));
        }
    }

    private static bool IsDownloadStagingDirectory(string path)
    {
        try
        {
            var attributes = File.GetAttributes(path);
            return (attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) == FileAttributes.Directory;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    private async Task FinishDownloadAsync(VaultDownloadCatalog catalog, Uri? sourcePage,
        string stagingPath, string destination, string fileName, Action stopProgress)
    {
        var completedUtc = DateTimeOffset.UtcNow;
        string finalPath;
        try
        {
            finalPath = await Task.Run(async () =>
            {
                if (Path.GetDirectoryName(stagingPath) is not { } stagingDirectory || !IsDownloadStagingDirectory(stagingDirectory))
                    throw new IOException("The staging folder changed.");
                return await MoveCompletedDownloadWithRetryAsync(stagingPath, destination, fileName);
            });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or NotSupportedException)
        {
            Diagnostics.Log("Vault", $"Download could not be filed ({ex.GetType().Name})");
            // Preserve any completed bytes if the destination was moved, locked, or removed.
            var recoveryPath = File.Exists(stagingPath) ? stagingPath : "";
            DispatcherQueue.TryEnqueue(() =>
            {
                stopProgress();
                ReportVaultDownload(fileName, recoveryPath, "Could not save to Downloads");
            });
            return;
        }

        // The downloaded file is now usable. Do not delay the completion state or opening the
        // file while SQLite waits for another window, a migration, or a temporarily locked index.
        DownloadItem? item = null;
        DispatcherQueue.TryEnqueue(() =>
        {
            stopProgress();
            item = ReportVaultDownload(Path.GetFileName(finalPath), finalPath, "Saved to Vault", reloadHistory: false);
        });
        try
        {
            await Task.Run(() => catalog.Record(finalPath, sourcePage, completedUtc, "Downloads"));
            DispatcherQueue.TryEnqueue(() =>
            {
                if (_downloadsPopupOpen) _ = RefreshDownloadsPopupHistoryAsync();
            });
        }
        catch (Exception ex)
        {
            Diagnostics.Log("Vault", $"Download saved without an index record ({ex.GetType().Name})");
            DispatcherQueue.TryEnqueue(() =>
            {
                if (item is not null) item.Status = "Saved; download history unavailable";
                if (_downloadsPopupOpen) RenderDownloadsPopup();
            });
        }
    }
    private static bool IsFinishedDownloadsStatus(string status) =>
        status is "Saved to Vault" or "Saved; download history unavailable";

    private DownloadItem ReportVaultDownload(string fileName, string filePath, string status, bool reloadHistory = true)
    {
        if (IsFinishedDownloadsStatus(status) && !_downloadsPopupOpen)
            _downloadCompletionUnseen = true;
        var item = new DownloadItem(fileName, filePath, "") { Status = status };
        Store.Downloads.Insert(0, item);
        UpdateDownloadsIndicator();
        if (_downloadsPopupOpen)
        {
            RenderDownloadsPopup();
            if (reloadHistory && status == "Saved to Vault") _ = RefreshDownloadsPopupHistoryAsync();
        }
        return item;
    }

    internal static string SafeVaultFileName(string suggestedName)
    {
        var filename = Path.GetFileName(suggestedName).Trim().TrimEnd('.', ' ');
        var invalid = Path.GetInvalidFileNameChars();
        filename = new string(filename.Select(c => invalid.Contains(c) || char.IsControl(c) ? '_' : c).ToArray());
        if (filename.Length == 0 || filename is "." or "..") return "download.bin";

        var stem = Path.GetFileNameWithoutExtension(filename).TrimEnd('.', ' ');
        var ext = Path.GetExtension(filename);
        var device = stem.Split('.')[0].TrimEnd(' ').ToUpperInvariant();
        if (device is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$" ||
            (device.Length == 4 && (device.StartsWith("COM") || device.StartsWith("LPT")) &&
             "0123456789\u00b9\u00b2\u00b3".Contains(device[3])))
            stem = "_" + stem;
        if (stem.Length == 0) stem = "download";
        if (stem.Length > 110) stem = stem[..110].TrimEnd('.', ' ');
        if (ext.Length > 20) ext = ext[..20].TrimEnd('.', ' ');
        if (char.IsHighSurrogate(stem[^1])) stem = stem[..^1];
        if (ext.Length > 0 && char.IsHighSurrogate(ext[^1])) ext = ext[..^1];
        return stem + ext;
    }

    internal static async Task<string> MoveCompletedDownloadWithRetryAsync(string stagingPath, string directory, string fileName)
    {
        for (var attempt = 0; ; attempt++)
        {
            try { return MoveCompletedVaultFile(stagingPath, directory, fileName); }
            catch (IOException ex) when (attempt < 4 && (ex.HResult & 0xFFFF) is 32 or 33)
            {
                // Windows scanners can briefly hold a completed file without sharing deletion.
                // Retry only sharing/lock violations, never arbitrary errors or a replacement.
                await Task.Delay(100 * (attempt + 1));
            }
        }
    }

    internal static string MoveCompletedVaultFile(string stagingPath, string directory, string fileName)
    {
        var stem = Path.GetFileNameWithoutExtension(fileName);
        var ext = Path.GetExtension(fileName);
        for (var number = 0; number <= 10000; number++)
        {
            var target = Path.Combine(directory, number == 0 ? fileName : $"{stem} ({number}){ext}");
            try
            {
                File.Move(stagingPath, target, overwrite: false);
                return target;
            }
            catch (IOException) when (File.Exists(target) || Directory.Exists(target)) { }
        }
        throw new IOException("No free download file name was available.");
    }

    internal string DownloadsRootForTest => DownloadsRoot;
    internal IReadOnlyList<VaultDownloadEntry> ReadVaultForTest() => VaultCatalog.ReadRecent();
}
