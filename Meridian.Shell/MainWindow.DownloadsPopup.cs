using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Meridian.Core.Data;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace Meridian.Shell;

public sealed partial class MainWindow
{
    private const string DownloadsCutoffSetting = "downloads_popup_after";
    private const string DownloadsDismissedSetting = "downloads_popup_dismissed";
    private sealed record DownloadPopupRow(DownloadItem Item, DateTimeOffset Time, string Key, string Detail);

    private IReadOnlyList<DownloadPopupRow> _downloadPopupHistory = [];
    private readonly HashSet<string> _downloadPopupDismissed = new(StringComparer.Ordinal);
    private bool _downloadsPopupOpen, _downloadsPopupInitialized;
    private long _downloadPopupCutoff;
    private int _downloadPopupLoad;
    private bool DownloadsPopupHasRecentFiles => _downloadPopupHistory.Any(IsDownloadPopupRowVisible);

    private void InitializeDownloadsPopup()
    {
        if (_downloadsPopupInitialized) return;
        _downloadsPopupInitialized = true;
        long.TryParse(Store.GetSetting(DownloadsCutoffSetting), NumberStyles.None, CultureInfo.InvariantCulture,
            out _downloadPopupCutoff);
        foreach (var key in Store.GetSetting(DownloadsDismissedSetting).Split(',', StringSplitOptions.RemoveEmptyEntries).Take(300))
            _downloadPopupDismissed.Add(key);
        _ = RefreshDownloadsPopupHistoryAsync();
    }

    private void OnVaultDownloadsOpening(object sender, object args)
    {
        _downloadsPopupOpen = true;
        if (RootGrid.ActualWidth > 0) DownloadsPopupContent.Width = Math.Clamp(RootGrid.ActualWidth - 42, 188, 344);
        RefreshVaultProjectLabel();
        DownloadsSearchBox.Text = "";
        RenderDownloadsPopup();
        _ = RefreshDownloadsPopupHistoryAsync();
    }

    private void OnDownloadsPopupClosed(object sender, object args)
    {
        _downloadsPopupOpen = false;
        UpdateToolbarCustomizationVisibility();
    }
    private void OnDownloadsPopupSearchChanged(object sender, TextChangedEventArgs e)
    {
        if (_downloadsPopupOpen) RenderDownloadsPopup();
    }

    private async Task RefreshDownloadsPopupHistoryAsync()
    {
        var request = ++_downloadPopupLoad;
        try
        {
            var rows = await Task.Run(() => VaultCatalog.ReadRecent(100)
                .Where(x => File.Exists(x.FullPath)).Select(x => new DownloadPopupRow(
                    new DownloadItem(Path.GetFileName(x.FullPath), x.FullPath, "") { Status = "Saved to Vault" },
                    x.DownloadedUtc, DownloadPopupKey(x.FullPath), DownloadPopupDetail(x.FullPath, "Saved to Vault"))).ToArray());
            if (request != _downloadPopupLoad) return;
            _downloadPopupHistory = rows;
            UpdateToolbarCustomizationVisibility();
            if (_downloadsPopupOpen) RenderDownloadsPopup();
        }
        catch (Exception ex)
        {
            Diagnostics.Log("Vault", $"Could not read recent downloads ({ex.GetType().Name})");
        }
    }

    private static string DownloadPopupKey(string path) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(path.ToUpperInvariant())));

    private static string DownloadPopupDetail(string path, string status)
    {
        if (status == "Saved to Vault" && path.Length > 0)
        {
            try { return FormatReceivedBytes(new FileInfo(path).Length); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { }
        }
        return status;
    }

    private bool IsDownloadPopupRowVisible(DownloadPopupRow row) =>
        row.Time.UtcTicks > _downloadPopupCutoff && !_downloadPopupDismissed.Contains(row.Key);

    private List<DownloadPopupRow> DownloadPopupRows(string? search)
    {
        var history = _downloadPopupHistory;
        var known = history.Select(row => row.Key).ToHashSet(StringComparer.Ordinal);
        var session = Store.Downloads.Select(d => new DownloadPopupRow(d, d.AddedUtc,
            DownloadPopupKey(d.FilePath.Length > 0 ? d.FilePath : d.FileName), DownloadPopupDetail(d.FilePath, d.Status)))
            .Where(row => !known.Contains(row.Key));
        var needle = search?.Trim() ?? "";
        return session.Concat(history).Where(row => IsDownloadPopupRowVisible(row) &&
                row.Item.FileName.Contains(needle, StringComparison.CurrentCultureIgnoreCase))
            .OrderByDescending(row => row.Time).DistinctBy(row => row.Key).Take(100).ToList();
    }

    private static string DownloadPopupDateLabel(DateTimeOffset time, DateTime today)
    {
        var date = time.LocalDateTime.Date;
        if (date >= today) return "Today";
        if (date == today.AddDays(-1)) return "Yesterday";
        var monday = today.AddDays(-((int)today.DayOfWeek + 6) % 7);
        return date >= monday ? "Earlier this week" : "Earlier";
    }

    private static Brush DownloadPopupBrush(string resource) =>
        (Brush)Application.Current.Resources[resource];

    private void RenderDownloadsPopup()
    {
        var query = DownloadsSearchBox.Text.Trim();
        var all = DownloadPopupRows(null);
        var rows = query.Length == 0 ? all : all.Where(row =>
            row.Item.FileName.Contains(query, StringComparison.CurrentCultureIgnoreCase)).ToList();
        DownloadsPopupRows.Children.Clear();
        ClearDownloadsButton.IsEnabled = all.Count > 0;
        var active = Volatile.Read(ref _activeVaultTransfers) > 0;
        DownloadsEmptyText.Text = active ? "Downloading to Vault…" : query.Length > 0 ? "No matching downloads." : "No downloads yet.";
        RefreshPopupActiveDownloads();
        DownloadsEmptyText.Visibility = rows.Count == 0 && DownloadsActiveHeading.Visibility == Visibility.Collapsed
            ? Visibility.Visible : Visibility.Collapsed;
        string? lastHeading = null;
        foreach (var row in rows)
        {
            var heading = DownloadPopupDateLabel(row.Time, DateTime.Today);
            if (heading != lastHeading)
            {
                var label = new TextBlock
                {
                    Text = heading, FontSize = 11, Margin = new Thickness(3, 7, 0, 3),
                    Foreground = DownloadPopupBrush("TextFillColorSecondaryBrush")
                };
                AutomationProperties.SetHeadingLevel(label, Microsoft.UI.Xaml.Automation.Peers.AutomationHeadingLevel.Level2);
                DownloadsPopupRows.Children.Add(label);
                lastHeading = heading;
            }
            DownloadsPopupRows.Children.Add(BuildDownloadPopupRow(row));
        }
    }

    private static Border BuildDownloadPopupBadge(string fileName)
    {
        var ext = Path.GetExtension(fileName).TrimStart('.').ToUpperInvariant();
        if (ext.Length == 0 || ext.Length > 5) ext = "FILE";
        var badge = new Border { Width = 30, Height = 34, CornerRadius = new CornerRadius(7), VerticalAlignment = VerticalAlignment.Center };
        var systemColors = new Windows.UI.ViewManagement.AccessibilitySettings().HighContrast;
        var tint = ext switch { "ZIP" or "RAR" or "7Z" => Color.FromArgb(255, 255, 177, 58),
            "PDF" => Color.FromArgb(255, 255, 127, 65), _ => Color.FromArgb(255, 119, 179, 244) };
        badge.Background = systemColors ? DownloadPopupBrush("ControlFillColorSecondaryBrush") : new SolidColorBrush(tint);
        badge.Child = new TextBlock
        {
            Text = ext, FontSize = 8, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = systemColors ? DownloadPopupBrush("TextFillColorPrimaryBrush") : new SolidColorBrush(Color.FromArgb(255, 28, 28, 31)),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
        };
        return badge;
    }

    private UIElement BuildDownloadPopupRow(DownloadPopupRow row)
    {
        var d = row.Item;
        var grid = new Grid { ColumnSpacing = 4, Padding = new Thickness(0, 2, 0, 2) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var rowContents = new Grid { ColumnSpacing = 9 };
        rowContents.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        rowContents.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var badge = BuildDownloadPopupBadge(d.FileName);
        rowContents.Children.Add(badge);
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 1 };
        text.Children.Add(new TextBlock { Text = d.FileName, FontSize = 13, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
        text.Children.Add(new TextBlock { Text = row.Detail, FontSize = 11, Foreground = DownloadPopupBrush("TextFillColorSecondaryBrush"), TextTrimming = TextTrimming.CharacterEllipsis });
        Grid.SetColumn(text, 1);
        rowContents.Children.Add(text);

        var open = new Button
        {
            Content = rowContents, Tag = d, CornerRadius = new CornerRadius(8), Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0), Padding = new Thickness(2, 0, 2, 0), HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch, MinWidth = 0, IsEnabled = File.Exists(d.FilePath)
        };
        AutomationProperties.SetName(open, $"Open {d.FileName}");
        ToolTipService.SetToolTip(open, d.FileName);
        open.Click += OnOpenDownloadClick;
        grid.Children.Add(open);

        Button ActionButton(string glyph, string label, int column)
        {
            var button = new Button
            {
                Content = new FontIcon { Glyph = glyph, FontSize = 11 }, Width = 29, Height = 29, Padding = new Thickness(0),
                MinWidth = 0, MinHeight = 0, CornerRadius = new CornerRadius(15), Tag = d,
                BorderThickness = new Thickness(0), VerticalAlignment = VerticalAlignment.Center
            };
            AutomationProperties.SetName(button, $"{label}: {d.FileName}");
            ToolTipService.SetToolTip(button, label);
            Grid.SetColumn(button, column);
            grid.Children.Add(button);
            return button;
        }

        var reveal = ActionButton("\uE721", "Show in folder", 1);
        reveal.IsEnabled = open.IsEnabled;
        reveal.Click += OnShowDownloadFolderClick;
        var remove = ActionButton("\uE711", "Remove from list", 2);
        remove.Click += (_, _) =>
        {
            _downloadPopupDismissed.Add(row.Key);
            Store.SetSetting(DownloadsDismissedSetting, string.Join(",", _downloadPopupDismissed.TakeLast(300)));
            foreach (var item in Store.Downloads.Where(x => DownloadPopupKey(x.FilePath.Length > 0 ? x.FilePath : x.FileName) == row.Key).ToArray())
                Store.Downloads.Remove(item);
            RenderDownloadsPopup();
        };
        return grid;
    }

    private void ClearDownloadsPopup()
    {
        _downloadPopupCutoff = DateTimeOffset.UtcNow.UtcTicks;
        _downloadPopupDismissed.Clear();
        Store.SetSetting(DownloadsCutoffSetting, _downloadPopupCutoff.ToString(CultureInfo.InvariantCulture));
        Store.SetSetting(DownloadsDismissedSetting, "");
        Store.Downloads.Clear();
        UpdateDownloadsIndicator();
    }
    internal async Task<(bool Opened, bool Search, bool Vault, bool Dates, bool KeepsFiles, bool Theme)> VerifyDownloadsPopupForTestAsync()
    {
        static bool Invoke(Button button)
        {
            var peer = new Microsoft.UI.Xaml.Automation.Peers.ButtonAutomationPeer(button);
            if (peer.GetPattern(Microsoft.UI.Xaml.Automation.Peers.PatternInterface.Invoke)
                is not Microsoft.UI.Xaml.Automation.Provider.IInvokeProvider provider) return false;
            provider.Invoke();
            return true;
        }

        await RefreshDownloadsPopupHistoryAsync();
        var fixture = _downloadPopupHistory.FirstOrDefault(row => row.Item.FileName == "meridian-test.txt");
        var source = ActiveTab;
        bool open = false, search = false, vault = false, keepsFiles = false, themes = true;
        var originalTheme = RootGrid.RequestedTheme;
        try
        {
            foreach (var theme in new[] { ElementTheme.Light, ElementTheme.Dark })
            {
                RootGrid.RequestedTheme = theme;
                await Task.Delay(110);
                // Use the real toolbar attachment, rather than opening Vault directly.
                if (!Invoke(DownloadsButton)) { themes = false; continue; }
                for (int retry = 0; retry < 10 && !_downloadsPopupOpen; retry++) await Task.Delay(40);
                var openedThisTheme = _downloadsPopupOpen && !IsVaultListOpen && DownloadsPopupRows.Children.Count > 0;
                themes &= openedThisTheme;
                open |= openedThisTheme;
                if (!openedThisTheme) continue;
                DownloadsSearchBox.Text = "meridian-test.txt";
                await Task.Delay(30);
                search |= DownloadPopupRows(DownloadsSearchBox.Text).Count == 1 && DownloadsPopupRows.Children.Count == 2;
                DownloadsFlyout.Hide();
                await Task.Delay(100);
            }

            if (Invoke(DownloadsButton))
            {
                for (int retry = 0; retry < 10 && !_downloadsPopupOpen; retry++) await Task.Delay(40);
                if (_downloadsPopupOpen && Invoke(DownloadsOpenVaultButton))
                {
                    for (int retry = 0; retry < 30 && (!IsVaultListOpen || _downloadsPopupOpen); retry++) await Task.Delay(40);
                    vault = IsVaultListOpen && !_downloadsPopupOpen && ReferenceEquals(source, ActiveTab);
                }
            }
            CloseVaultList(false);

            if (fixture is not null)
            {
                // Dismiss only a fixture entry, simulating the pop-up action.
                _downloadPopupDismissed.Add(fixture.Key);
                keepsFiles = File.Exists(fixture.Item.FilePath) && VaultCatalog.ReadRecent().Any(d =>
                    d.FullPath.Equals(fixture.Item.FilePath, StringComparison.OrdinalIgnoreCase)) &&
                    !DownloadPopupRows(null).Any(row => row.Key == fixture.Key);
                _downloadPopupDismissed.Remove(fixture.Key);
            }
        }
        finally
        {
            DownloadsFlyout.Hide();
            CloseVaultList(false);
            RootGrid.RequestedTheme = originalTheme;
        }

        var saturday = new DateTime(2026, 12, 19);
        DateTimeOffset LocalDate(DateTime value) => new(value);
        var dates = DownloadPopupDateLabel(LocalDate(saturday), saturday) == "Today" &&
                    DownloadPopupDateLabel(LocalDate(saturday.AddDays(-1)), saturday) == "Yesterday" &&
                    DownloadPopupDateLabel(LocalDate(saturday.AddDays(-3)), saturday) == "Earlier this week" &&
                    DownloadPopupDateLabel(LocalDate(saturday.AddDays(-10)), saturday) == "Earlier";
        return (open, search, vault, dates, keepsFiles, themes);
    }

    private sealed record DownloadPopupActiveView(Grid Root, TextBlock Detail, ProgressBar Progress, Button Pause, FontIcon PauseGlyph, Button Cancel);
    private readonly Dictionary<long, DownloadPopupActiveView> _downloadPopupActiveViews = [];

    private void RefreshPopupActiveDownloads()
    {
        if (!_downloadsPopupOpen) return;
        var query = DownloadsSearchBox.Text.Trim();
        KeyValuePair<long, VaultTransferProgress>[] active;
        lock (_vaultTransferProgressGate)
            active = _vaultTransferProgress.Where(x => x.Value.FileName.Contains(query, StringComparison.CurrentCultureIgnoreCase)).ToArray();
        var keep = active.Select(x => x.Key).ToHashSet();
        foreach (var removed in _downloadPopupActiveViews.Keys.Where(id => !keep.Contains(id)).ToArray())
        {
            DownloadsActiveRows.Children.Remove(_downloadPopupActiveViews[removed].Root);
            _downloadPopupActiveViews.Remove(removed);
        }
        foreach (var (id, transfer) in active)
        {
            if (!_downloadPopupActiveViews.TryGetValue(id, out var view))
            {
                view = BuildPopupActiveDownload(id, transfer.FileName);
                _downloadPopupActiveViews[id] = view;
                DownloadsActiveRows.Children.Add(view.Root);
            }
            var percent = VaultTransferPercent(transfer.Received, transfer.Total);
            view.Progress.Visibility = percent is null ? Visibility.Collapsed : Visibility.Visible;
            view.Progress.Value = percent ?? 0;
            var received = FormatReceivedBytes(transfer.Received);
            view.Detail.Text = (transfer.Total is { } total ? $"{received} of {FormatReceivedBytes(total)}" : received) +
                (transfer.Paused ? " · Paused" : "");
            view.Pause.IsEnabled = transfer.Controls is not null;
            view.Cancel.IsEnabled = transfer.Controls is not null;
            view.PauseGlyph.Glyph = transfer.Paused ? "\uE768" : "\uE769";
            var label = transfer.Paused ? "Resume download" : "Pause download";
            AutomationProperties.SetName(view.Pause, $"{label}: {transfer.FileName}");
            ToolTipService.SetToolTip(view.Pause, label);
        }
        DownloadsActiveHeading.Visibility = active.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private DownloadPopupActiveView BuildPopupActiveDownload(long id, string fileName)
    {
        var grid = new Grid { ColumnSpacing = 4, Padding = new Thickness(2, 4, 0, 4) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var badge = BuildDownloadPopupBadge(fileName);
        grid.Children.Add(badge);

        var data = new StackPanel { Spacing = 3, Margin = new Thickness(5, 0, 3, 0) };
        var name = new TextBlock { Text = fileName, FontSize = 13, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis };
        ToolTipService.SetToolTip(name, fileName);
        data.Children.Add(name);
        var progress = new ProgressBar { Minimum = 0, Maximum = 100, Height = 4 };
        AutomationProperties.SetName(progress, $"Download progress: {fileName}");
        data.Children.Add(progress);
        var detail = new TextBlock { FontSize = 11, Foreground = DownloadPopupBrush("TextFillColorSecondaryBrush") };
        data.Children.Add(detail);
        Grid.SetColumn(data, 1);
        grid.Children.Add(data);

        Button Control(FontIcon icon, int column, string label)
        {
            var button = new Button
            {
                Content = icon, Width = 29, Height = 29, Padding = new Thickness(0), MinWidth = 0, MinHeight = 0,
                BorderThickness = new Thickness(0), CornerRadius = new CornerRadius(15), VerticalAlignment = VerticalAlignment.Center
            };
            AutomationProperties.SetName(button, $"{label}: {fileName}");
            ToolTipService.SetToolTip(button, label);
            Grid.SetColumn(button, column);
            grid.Children.Add(button);
            return button;
        }
        var glyph = new FontIcon { Glyph = "\uE769", FontSize = 11 };
        var pause = Control(glyph, 2, "Pause download");
        var cancel = Control(new FontIcon { Glyph = "\uE711", FontSize = 11 }, 3, "Cancel download");
        pause.Click += (_, _) => InvokeVaultTransferControl(id, cancel: false);
        cancel.Click += (_, _) => InvokeVaultTransferControl(id, cancel: true);
        return new(grid, detail, progress, pause, glyph, cancel);
    }

    private void InvokeVaultTransferControl(long id, bool cancel)
    {
        VaultTransferProgress? transfer;
        lock (_vaultTransferProgressGate) _vaultTransferProgress.TryGetValue(id, out transfer);
        if (transfer?.Controls is not { } controls) return;
        try
        {
            if (cancel) controls.Cancel();
            else if (transfer.Paused) controls.Resume();
            else controls.Pause();
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidOperationException or ArgumentException)
        {
            Diagnostics.Log("Vault", $"Download action unavailable ({ex.GetType().Name})");
        }
    }

    internal async Task<bool> VerifyActiveDownloadsPopupForTestAsync(string name, int percent)
    {
        DownloadsFlyout.ShowAt(DownloadsButton);
        try
        {
            for (var retry = 0; retry < 10 && !_downloadsPopupOpen; retry++) await Task.Delay(30);
            RefreshPopupActiveDownloads();
            return _downloadsPopupOpen && DownloadsActiveHeading.Visibility == Visibility.Visible &&
                _downloadPopupActiveViews.Values.Any(view => view.Progress.Visibility == Visibility.Visible &&
                    view.Progress.Value == percent && view.Pause.IsEnabled && view.Cancel.IsEnabled &&
                    view.Detail.Text.Contains(" of ", StringComparison.Ordinal) &&
                    AutomationProperties.GetName(view.Progress).EndsWith(name, StringComparison.Ordinal));
        }
        finally { DownloadsFlyout.Hide(); }
    }

}
