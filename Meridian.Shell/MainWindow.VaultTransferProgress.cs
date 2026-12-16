using System.Globalization;
using Meridian.Core.Engine;
using Microsoft.UI.Xaml;

namespace Meridian.Shell;

public sealed partial class MainWindow
{
    private sealed record VaultTransferProgress(string FileName, long Received = 0, long? Total = null, bool Paused = false,
        DownloadTransferControls? Controls = null);

    private readonly object _vaultTransferProgressGate = new();
    private readonly SortedDictionary<long, VaultTransferProgress> _vaultTransferProgress = new();
    private long _vaultTransferProgressSequence;
    private int _vaultTransferProgressPosted;

    private void SetVaultTransferProgressActive(long id, string fileName, bool active)
    {
        lock (_vaultTransferProgressGate)
        {
            if (active) _vaultTransferProgress.TryAdd(id, new(fileName));
            else _vaultTransferProgress.Remove(id);
        }
        QueueVaultTransferProgress();
    }

    private void SetVaultTransferProgressBytes(long id, long received, long? total)
    {
        lock (_vaultTransferProgressGate)
        {
            if (!_vaultTransferProgress.TryGetValue(id, out var progress)) return;
            var next = progress with { Received = Math.Max(0, received), Total = total is > 0 ? total : null };
            if (progress == next) return;
            _vaultTransferProgress[id] = next;
        }
        QueueVaultTransferProgress();
    }

    private void SetVaultTransferControls(long id, DownloadTransferControls controls)
    {
        lock (_vaultTransferProgressGate)
            if (_vaultTransferProgress.TryGetValue(id, out var current))
                _vaultTransferProgress[id] = current with { Controls = controls };
        QueueVaultTransferProgress();
    }

    private void SetVaultTransferPaused(long id, bool paused)
    {
        lock (_vaultTransferProgressGate)
            if (_vaultTransferProgress.TryGetValue(id, out var current))
                _vaultTransferProgress[id] = current with { Paused = paused };
        QueueVaultTransferProgress();
    }
    private void QueueVaultTransferProgress()
    {
        if (Interlocked.Exchange(ref _vaultTransferProgressPosted, 1) != 0) return;
        if (!DispatcherQueue.TryEnqueue(() =>
        {
            Interlocked.Exchange(ref _vaultTransferProgressPosted, 0);
            UpdateActiveVaultTransferPresentation();
        })) Interlocked.Exchange(ref _vaultTransferProgressPosted, 0);
    }

    private void UpdateActiveVaultTransferPresentation()
    {
        VaultTransferProgress? progress;
        lock (_vaultTransferProgressGate) progress = _vaultTransferProgress.Values.FirstOrDefault();
        if (_downloadsPopupOpen) RefreshPopupActiveDownloads();
        SidebarDownloadProgressPanel.Visibility = progress is null ? Visibility.Collapsed : Visibility.Visible;
        if (progress is null)
        {
            SidebarDownloadFileName.Text = "";
            SidebarDownloadAmount.Text = "";
            SidebarDownloadProgressBar.Visibility = Visibility.Collapsed;
            SidebarDownloadProgressBar.Value = 0;
            return;
        }

        SidebarDownloadFileName.Text = progress.FileName;
        var percent = VaultTransferPercent(progress.Received, progress.Total);
        SidebarDownloadAmount.Text = progress.Paused ? "Paused" : percent is { } n
            ? (n / 100d).ToString("P0", CultureInfo.CurrentCulture)
            : progress.Received > 0 ? FormatReceivedBytes(progress.Received) : "Downloading";
        SidebarDownloadProgressBar.Value = percent ?? 0;
        SidebarDownloadProgressBar.Visibility = percent is null ? Visibility.Collapsed : Visibility.Visible;
    }

    internal static int? VaultTransferPercent(long received, long? total) =>
        total is > 0 ? (int)Math.Clamp(Math.Floor(100d * Math.Max(0, received) / total.Value), 0, 100) : null;

    private static string FormatReceivedBytes(long received)
    {
        if (received >= 1L << 30) return $"{received / (double)(1L << 30):0.#} GB";
        if (received >= 1L << 20) return $"{received / (double)(1L << 20):0.#} MB";
        if (received >= 1L << 10) return $"{received / (double)(1L << 10):0.#} KB";
        return $"{received} B";
    }

    internal bool VaultTransferProgressVisibleForTest(string fileName, int percent) =>
        SidebarDownloadProgressPanel.Visibility == Visibility.Visible &&
        SidebarDownloadFileName.Text.Equals(fileName, StringComparison.Ordinal) &&
        SidebarDownloadProgressBar.Visibility == Visibility.Visible &&
        SidebarDownloadProgressBar.Value == percent;
}