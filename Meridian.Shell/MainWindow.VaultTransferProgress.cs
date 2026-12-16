using System.Globalization;
using Meridian.Core.Engine;
using Microsoft.UI.Xaml;

namespace Meridian.Shell;

public sealed partial class MainWindow
{
    private sealed record VaultTransferProgress(string FileName, long Received = 0, long? Total = null, bool Paused = false,
        DownloadTransferControls? Controls = null, bool Finalizing = false, bool BrowserDelayed = false);

    private readonly object _vaultTransferProgressGate = new();
    private readonly SortedDictionary<long, VaultTransferProgress> _vaultTransferProgress = new();
    private long _vaultTransferProgressSequence;
    private int _vaultTransferProgressPosted;
    private bool _downloadCompletionUnseen;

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
    private void SetVaultTransferBrowserDelayed(long id, bool delayed)
    {
        lock (_vaultTransferProgressGate)
            if (_vaultTransferProgress.TryGetValue(id, out var current))
                _vaultTransferProgress[id] = current with { BrowserDelayed = delayed };
        QueueVaultTransferProgress();
    }

    private void MarkDownloadFinalizing(long id)
    {
        lock (_vaultTransferProgressGate)
            if (_vaultTransferProgress.TryGetValue(id, out var current))
                _vaultTransferProgress[id] = current with { Finalizing = true, Paused = false, Controls = null };
        QueueVaultTransferProgress();
    }

    private static string DownloadTransferStatus(VaultTransferProgress transfer, int? percent) =>
        transfer.Finalizing ? "Saving…" : transfer.Paused ? "Paused" :
        transfer.BrowserDelayed ? "Browser is still finishing the download" :
        percent == 100 ? "Waiting for browser…" : "Downloading";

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
        UpdateToolbarDownloadRing(progress);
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
        SidebarDownloadAmount.Text = progress.Finalizing || progress.Paused || percent == 100
            ? DownloadTransferStatus(progress, percent) : percent is { } n
            ? (n / 100d).ToString("P0", CultureInfo.CurrentCulture)
            : progress.Received > 0 ? FormatReceivedBytes(progress.Received) : "Downloading";
        SidebarDownloadProgressBar.Value = percent ?? 0;
        SidebarDownloadProgressBar.Visibility = percent is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private void UpdateToolbarDownloadRing(VaultTransferProgress? transfer)
    {
        var percent = transfer is null ? null : VaultTransferPercent(transfer.Received, transfer.Total);
        // A known-size paused transfer keeps its last arc. An unknown-size paused
        // transfer has no arc to draw; don't spin as if it were still receiving.
        var visible = transfer is not null && (percent.HasValue || !transfer.Paused);
        var brush = DownloadProgressAccent();
        DownloadsProgressRing.Foreground = brush;
        SidebarDownloadProgressBar.Foreground = brush;
        DownloadsProgressRing.IsIndeterminate = !percent.HasValue;
        DownloadsProgressRing.Value = percent ?? 0;
        DownloadsProgressRing.IsActive = visible;
        DownloadsProgressRing.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        var status = transfer is null ? "Downloading" : DownloadTransferStatus(transfer, percent);
        var amount = percent is { } p ? $", {(p / 100d).ToString("P0", CultureInfo.CurrentCulture)}" : "";
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(DownloadsButton,
            transfer is not null ? $"Downloads, {status}: {transfer.FileName}{amount}" :
                _downloadCompletionUnseen ? "Downloads, download completed" : "Downloads");
        var completed = transfer is null && _downloadCompletionUnseen;
        DownloadsStatusGlyph.Glyph = completed ? "\uE73E" : "\uE896";
        if (completed) DownloadsStatusGlyph.Foreground = DownloadCompletionAccent();
        else DownloadsStatusGlyph.ClearValue(Microsoft.UI.Xaml.Controls.IconElement.ForegroundProperty);
    }

    private Microsoft.UI.Xaml.Media.Brush DownloadCompletionAccent() =>
        _isHighContrast ? DownloadPopupBrush("SystemControlForegroundBaseHighBrush") :
            RootGrid.ActualTheme == ElementTheme.Dark ? DownloadCompletedDark : DownloadCompletedLight;

    private static readonly Microsoft.UI.Xaml.Media.SolidColorBrush DownloadCompletedLight =
        new(Windows.UI.Color.FromArgb(255, 22, 103, 58));
    private static readonly Microsoft.UI.Xaml.Media.SolidColorBrush DownloadCompletedDark =
        new(Windows.UI.Color.FromArgb(255, 148, 233, 173));

    private Microsoft.UI.Xaml.Media.Brush DownloadProgressAccent() =>
        _isHighContrast
            ? DownloadPopupBrush("SystemControlHighlightAccentBrush")
            : RootGrid.ActualTheme == ElementTheme.Dark ? DownloadProgressDark : DownloadProgressLight;

    private static readonly Microsoft.UI.Xaml.Media.SolidColorBrush DownloadProgressLight =
        new(Windows.UI.Color.FromArgb(255, 0, 111, 226));
    private static readonly Microsoft.UI.Xaml.Media.SolidColorBrush DownloadProgressDark =
        new(Windows.UI.Color.FromArgb(255, 77, 159, 255));

    internal bool ToolbarDownloadRingAtForTest(int percent) =>
        DownloadsProgressRing.IsActive && !DownloadsProgressRing.IsIndeterminate &&
        DownloadsProgressRing.Visibility == Visibility.Visible && DownloadsProgressRing.Value == percent;

    internal bool ToolbarDownloadRingClearedForTest =>
        !DownloadsProgressRing.IsActive && DownloadsProgressRing.Visibility == Visibility.Collapsed;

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

    internal bool DownloadsCompletionCheckForTest =>
        DownloadsStatusGlyph.Glyph == "\uE73E" && ToolbarDownloadRingClearedForTest &&
        Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(DownloadsButton) == "Downloads, download completed";
}