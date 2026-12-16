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

    private static string VaultRoot => Path.Combine(
        IsTestRun || RequestedDataRoot is not null ? Path.Combine(AppDataRoot, "Downloads") : WindowsDownloadsFolder(),
        "Meridian");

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
            var root = VaultRoot;
            var fileName = SafeVaultFileName(request.SuggestedName);
            var stagingDirectory = Path.Combine(root, ".incoming");
            // Snapshot the active project at start. Changing it during the
            // transfer cannot reroute this file or reclassify older files.
            var catalog = VaultCatalog;
            var project = catalog.GetActiveProject();
            var organization = project?.Name ?? "Unsorted";
            var folder = project?.FolderName ?? "Unsorted";
            if (project is not null && !VaultDownloadCatalog.IsValidProjectSegment(folder))
                throw new IOException("Vault project has an invalid folder.");
            var destination = Path.Combine(root, folder);
            Directory.CreateDirectory(stagingDirectory);
            // Chromium owns a fresh staging path. Only a completed transfer
            // can claim its final name, with a move that cannot overwrite.
            var stagingPath = Path.Combine(stagingDirectory, Guid.NewGuid().ToString("N") + Path.GetExtension(fileName));
            IDisposable? pending = VaultFolderLease.StartWrite(destination);
            try
            {
                VaultRelocation.EnsureCurrentRoute(catalog, project);
                Directory.CreateDirectory(destination);
            }
            catch { pending.Dispose(); throw; }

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
            request.OnInterrupted = () =>
            {
                Interlocked.Exchange(ref pending, null)?.Dispose();
                UpdateTransfer(false);
            };
            request.OnResuming = () =>
            {
                if (pending is not null) return true;
                try
                {
                    var lease = VaultFolderLease.StartWrite(destination);
                    try
                    {
                        VaultRelocation.EnsureCurrentRoute(catalog, project);
                        if (!Directory.Exists(destination)) { lease.Dispose(); return false; }
                        if (Interlocked.CompareExchange(ref pending, lease, null) is not null) lease.Dispose();
                    }
                    catch
                    {
                        lease.Dispose();
                        throw;
                    }
                    UpdateTransfer(true);
                    return true;
                }
                catch (Exception ex) when (ex is IOException or Microsoft.Data.Sqlite.SqliteException) { return false; }
            };
            request.OnCompleted = () =>
            {
                UpdateTransfer(false);
                _ = FinishVaultDownloadAsync(catalog, sourcePage, stagingPath, destination, fileName,
                    organization, Interlocked.Exchange(ref pending, null));
            };
            UpdateTransfer(true);
            if (_isSelfTest) _lastStartedVaultProjectForTest = organization;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or Microsoft.Data.Sqlite.SqliteException)
        {
            request.Cancel = true;
            Diagnostics.Log("Vault", $"Download location unavailable ({ex.GetType().Name})");
            DispatcherQueue.TryEnqueue(() => ReportVaultDownload(
                SafeVaultFileName(request.SuggestedName), "", "Vault folder unavailable"));
        }
    }

    private async Task FinishVaultDownloadAsync(VaultDownloadCatalog catalog, Uri? sourcePage,
        string stagingPath, string destination, string fileName, string organization, IDisposable? transfer = null)
    {
        using var activeWrite = transfer;
        var completedUtc = DateTimeOffset.UtcNow;
        var outcome = await Task.Run(() =>
        {
            string finalPath;
            try { finalPath = MoveCompletedVaultFile(stagingPath, destination, fileName); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                // Preserve the completed bytes if a user moves or locks the final folder.
                Diagnostics.Log("Vault", $"Download could not be filed ({ex.GetType().Name})");
                return (Path: File.Exists(stagingPath) ? stagingPath : "", Status: "Could not file in Vault");
            }

            try
            {
                catalog.Record(finalPath, sourcePage, completedUtc, organization);
                return (Path: finalPath, Status: "Saved to Vault");
            }
            catch (Exception ex)
            {
                // A database error must not take away a downloaded file.
                Diagnostics.Log("Vault", $"Download saved without an index record ({ex.GetType().Name})");
                return (Path: finalPath, Status: "Saved; Vault record unavailable");
            }
        });
        DispatcherQueue.TryEnqueue(() => ReportVaultDownload(
            outcome.Path.Length == 0 ? fileName : Path.GetFileName(outcome.Path), outcome.Path, outcome.Status));
    }

    private void ReportVaultDownload(string fileName, string filePath, string status)
    {
        if (status == "Saved to Vault" && !_downloadsPopupOpen)
            _downloadCompletionUnseen = true;
        Store.Downloads.Insert(0, new DownloadItem(fileName, filePath, "") { Status = status });
        UpdateDownloadsIndicator();
        if (status == "Saved to Vault")
        {
            RefreshVaultListIfOpen();
            if (_downloadsPopupOpen) _ = RefreshDownloadsPopupHistoryAsync();
        }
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
        throw new IOException("No free Vault file name was available.");
    }

    internal string VaultUnsortedForTest => Path.Combine(VaultRoot, "Unsorted");
    internal IReadOnlyList<VaultDownloadEntry> ReadVaultForTest() => VaultCatalog.ReadRecent();
}
