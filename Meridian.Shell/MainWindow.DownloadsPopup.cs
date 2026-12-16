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
    private long _downloadPopupCutoff, _downloadHistoryCutoff;
    private bool _showDownloadHistory;
    private readonly HashSet<string> _downloadHistoryDismissed = new(StringComparer.Ordinal);
    private const string DownloadHistoryCutoffSetting = "downloads_history_after";
    private const string DownloadHistoryDismissedSetting = "downloads_history_dismissed";
    private int _downloadPopupLoad;
    private Brush? _downloadsPageAccent;
    private bool DownloadsPopupHasRecentFiles => _downloadPopupHistory.Any(row =>
        IsDownloadPopupRowVisible(row, history: false) || IsDownloadPopupRowVisible(row, history: true));

    private void InitializeDownloadsPopup()
    {
        if (_downloadsPopupInitialized) return;
        _downloadsPopupInitialized = true;
        DownloadsPopupSurface.SizeChanged += (_, _) => QueueDownloadsBackdrop();
        Closed += (_, _) => StopDownloadsBackdrop();
        long.TryParse(Store.GetSetting(DownloadsCutoffSetting), NumberStyles.None, CultureInfo.InvariantCulture,
            out _downloadPopupCutoff);
        foreach (var key in Store.GetSetting(DownloadsDismissedSetting).Split(',', StringSplitOptions.RemoveEmptyEntries).Take(300))
            _downloadPopupDismissed.Add(key);
        long.TryParse(Store.GetSetting(DownloadHistoryCutoffSetting), NumberStyles.None, CultureInfo.InvariantCulture,
            out _downloadHistoryCutoff);
        foreach (var key in Store.GetSetting(DownloadHistoryDismissedSetting).Split(',', StringSplitOptions.RemoveEmptyEntries).Take(300))
            _downloadHistoryDismissed.Add(key);
        _ = RefreshDownloadsPopupHistoryAsync();
    }

    private void OnVaultDownloadsOpening(object sender, object args)
    {
        _downloadsPopupOpen = true;
        _showDownloadHistory = false;
        if (RootGrid.ActualWidth > 0) DownloadsPopupContent.Width = Math.Clamp(RootGrid.ActualWidth - 42, 188, 352);
        UpdateDownloadsPopupPalette();
        ObserveDownloadsBackdropSettings();
        QueueDownloadsBackdrop();
        CenterDownloadsSearchText();
        DispatcherQueue.TryEnqueue(CenterDownloadsSearchText);
        DownloadsSearchBox.Text = "";
        RenderDownloadsPopup();
        _ = RefreshDownloadsPopupHistoryAsync();
    }

    private Brush? _downloadsSearchIdleRim;
    private Brush? _downloadsSearchFocusRim;

    private void OnDownloadsSearchFocusChanged(object sender, RoutedEventArgs args)
    {
        if (DownloadsSearchChrome is null) return;
        var focused = DownloadsSearchBox?.FocusState != FocusState.Unfocused;
        DownloadsSearchChrome.BorderBrush = focused ? _downloadsSearchFocusRim : _downloadsSearchIdleRim;
    }
    private void UpdateDownloadsPopupPalette()
    {
        // Use the resolved chrome material, not another page capture. Sample again on each open,
        // after selecting a new page or changing the browser's theme.
        var theme = RootGrid.ActualTheme;
        bool dark = theme == ElementTheme.Dark;
        DownloadsPopupSurface.RequestedTheme = theme;
        if (_isHighContrast || IsDownloadsBackdropHighContrast())
        {
            DownloadsPopupSurface.Background = DownloadPopupBrush("ApplicationPageBackgroundThemeBrush");
            DownloadsPopupSurface.BorderBrush = DownloadPopupBrush("SystemControlForegroundBaseHighBrush");
            _downloadsPageAccent = null;
            ClearDownloadsButton.Foreground = DownloadPopupBrush("SystemControlForegroundBaseHighBrush");
            DownloadsSearchChrome.Background = DownloadPopupBrush("ApplicationPageBackgroundThemeBrush");
            _downloadsSearchIdleRim = DownloadPopupBrush("SystemControlForegroundBaseHighBrush");
            _downloadsSearchFocusRim = DownloadPopupBrush("SystemControlHighlightAccentBrush");
            ClearDownloadsButton.Background = DownloadPopupBrush("ApplicationPageBackgroundThemeBrush");
            ClearDownloadsButton.BorderBrush = _downloadsSearchIdleRim;
            OnDownloadsSearchFocusChanged(DownloadsSearchBox, null!);
            return;
        }

        var page = (ToolbarGlassSurface.Background as AcrylicBrush)?.TintColor;
        var neutral = dark ? Color.FromArgb(255, 35, 38, 42) : Color.FromArgb(255, 245, 247, 249);
        var tint = Mix(neutral, page ?? neutral, .29);
        var ink = dark ? Color.FromArgb(255, 243, 246, 252) : Color.FromArgb(255, 28, 34, 43);
        // These bounded mixes preserve contrast while showing the site's hue in the accents.
        var accent = Mix(ink, page ?? ink, dark ? .24 : .27);
        _downloadsPageAccent = new SolidColorBrush(accent);
        ClearDownloadsButton.Foreground = _downloadsPageAccent;
        _downloadsBackdropTone = tint;
        DownloadsPopupSurface.Background = OpticalGlassAllowed()
            ? new AcrylicBrush { TintColor = tint, TintOpacity = .32, TintLuminosityOpacity = .74, FallbackColor = tint }
            : new SolidColorBrush(tint);
        var rimColor = Mix(ink, page ?? ink, .48);
        rimColor.A = dark ? (byte)91 : (byte)79;
        // A soft diagonal rim gives the acrylic a brighter upper edge without laying color over the text.
        var glow = Mix(ink, page ?? ink, dark ? .34 : .24);
        glow.A = dark ? (byte)132 : (byte)195;
        var quiet = rimColor;
        quiet.A = dark ? (byte)53 : (byte)94;
        DownloadsPopupSurface.BorderBrush = Gradient(glow, quiet);

        var well = Mix(dark ? Color.FromArgb(255, 55, 58, 63) : Color.FromArgb(255, 224, 230, 236),
            page ?? neutral, dark ? .24 : .19);
        var lowerWell = Mix(well, tint, .37);
        DownloadsSearchChrome.Background = Gradient(well, lowerWell);
        _downloadsSearchIdleRim = new SolidColorBrush(Mix(well, ink, dark ? .22 : .26));
        var focusBlue = dark ? Color.FromArgb(255, 105, 173, 255) : Color.FromArgb(255, 10, 105, 194);
        _downloadsSearchFocusRim = new SolidColorBrush(focusBlue);
        ClearDownloadsButton.Background = Gradient(Mix(well, ink, dark ? .10 : .06), lowerWell);
        ClearDownloadsButton.BorderBrush = _downloadsSearchIdleRim;
        OnDownloadsSearchFocusChanged(DownloadsSearchBox, null!);

        static LinearGradientBrush Gradient(Color top, Color bottom)
        {
            var brush = new LinearGradientBrush { StartPoint = new(0, 0), EndPoint = new(1, 1) };
            brush.GradientStops.Add(new GradientStop { Offset = 0, Color = top });
            brush.GradientStops.Add(new GradientStop { Offset = 1, Color = bottom });
            return brush;
        }

        static Color Mix(Color basis, Color page, double fraction)
        {
            byte Blend(byte a, byte b) => (byte)Math.Round(a + (b - a) * fraction);
            return Color.FromArgb(255, Blend(basis.R, page.R), Blend(basis.G, page.G), Blend(basis.B, page.B));
        }
    }
    private long _downloadsBackdropRevision;
    private Color _downloadsBackdropTone;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _downloadsBackdropWatch;
    private bool _downloadsBackdropEffectsAllowed, _downloadsBackdropHighContrast;

    private static bool IsDownloadsBackdropHighContrast()
    {
        try { return new Windows.UI.ViewManagement.AccessibilitySettings().HighContrast; }
        catch { return false; }
    }

    private void ObserveDownloadsBackdropSettings()
    {
        _downloadsBackdropEffectsAllowed = OpticalGlassAllowed();
        _downloadsBackdropHighContrast = _isHighContrast || IsDownloadsBackdropHighContrast();
        if (_downloadsBackdropWatch is null)
        {
            _downloadsBackdropWatch = DispatcherQueue.CreateTimer();
            _downloadsBackdropWatch.Interval = TimeSpan.FromMilliseconds(350);
            _downloadsBackdropWatch.Tick += (_, _) =>
            {
                if (!_downloadsPopupOpen) return;
                var highContrast = _isHighContrast || IsDownloadsBackdropHighContrast();
                var effects = OpticalGlassAllowed();
                if (highContrast == _downloadsBackdropHighContrast && effects == _downloadsBackdropEffectsAllowed)
                    return;
                _downloadsBackdropEffectsAllowed = effects;
                _downloadsBackdropHighContrast = highContrast;
                ++_downloadsBackdropRevision;
                UpdateDownloadsPopupPalette();
                QueueDownloadsBackdrop();
            };
        }
        _downloadsBackdropWatch.Start();
    }

    private void QueueDownloadsBackdrop()
    {
        var version = ++_downloadsBackdropRevision;
        if (!_downloadsPopupOpen || _isHighContrast || !OpticalGlassAllowed()) return;
        _ = SetOpticalGlassAsync(DownloadsPopupSurface,
            () => _downloadsPopupOpen && _downloadsBackdropRevision == version,
            downloadsTone: _downloadsBackdropTone);
    }

    private void StopDownloadsBackdrop()
    {
        ++_downloadsBackdropRevision;
        _downloadsBackdropWatch?.Stop();
        // Never retain the page-derived pixels while the popup is closed.
        if (DownloadsPopupSurface.Background is ImageBrush)
            DownloadsPopupSurface.Background = new SolidColorBrush(_downloadsBackdropTone);
    }
    private void OnDownloadsPopupClosed(object sender, object args)
    {
        _downloadsPopupOpen = false;
        StopDownloadsBackdrop();
        UpdateToolbarCustomizationVisibility();
    }
    private void CenterDownloadsSearchText()
    {
        if (!_downloadsPopupOpen) return;
        DownloadsSearchBox.ApplyTemplate();
        foreach (var part in DownloadsSearchTextParts(DownloadsSearchBox))
            part.VerticalAlignment = VerticalAlignment.Center;
    }

    private static IEnumerable<FrameworkElement> DownloadsSearchTextParts(DependencyObject parent)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is FrameworkElement { Name: "ContentElement" or "PlaceholderTextContentPresenter" } element)
                yield return element;
            else
                foreach (var nested in DownloadsSearchTextParts(child)) yield return nested;
        }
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

    private void OnDownloadsRecentMode(object sender, RoutedEventArgs e) => SetDownloadsPopupHistory(false);
    private void OnDownloadsHistoryMode(object sender, RoutedEventArgs e) => SetDownloadsPopupHistory(true);

    private void SetDownloadsPopupHistory(bool history)
    {
        if (_showDownloadHistory == history) return;
        _showDownloadHistory = history;
        DownloadsList.ChangeView(null, 0, null, disableAnimation: true);
        RenderDownloadsPopup();
    }

    private void UpdateDownloadsViewControls()
    {
        var selected = _downloadsPageAccent is SolidColorBrush ink && !_isHighContrast
            ? new SolidColorBrush(Color.FromArgb(42, ink.Color.R, ink.Color.G, ink.Color.B))
            : DownloadPopupBrush("ControlFillColorSecondaryBrush");
        var transparent = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        DownloadsRecentModeButton.Background = _showDownloadHistory ? transparent : selected;
        DownloadsHistoryModeButton.Background = _showDownloadHistory ? selected : transparent;
        AutomationProperties.SetItemStatus(DownloadsRecentModeButton, _showDownloadHistory ? "" : "Selected");
        AutomationProperties.SetItemStatus(DownloadsHistoryModeButton, _showDownloadHistory ? "Selected" : "");
        AutomationProperties.SetName(ClearDownloadsButton, _showDownloadHistory ? "Clear download history list" : "Clear recent downloads list");
        ToolTipService.SetToolTip(ClearDownloadsButton, _showDownloadHistory
            ? "Clear this history list without deleting files" : "Clear this recent list without deleting files");
    }

    private bool IsDownloadPopupRowVisible(DownloadPopupRow row, bool history) =>
        row.Time.UtcTicks > (history ? _downloadHistoryCutoff : _downloadPopupCutoff) &&
        !(history ? _downloadHistoryDismissed : _downloadPopupDismissed).Contains(row.Key);

    private List<DownloadPopupRow> DownloadPopupRows(string? search, bool? historyView = null)
    {
        var history = _downloadPopupHistory;
        var archive = historyView ?? _showDownloadHistory;
        var known = history.Select(row => row.Key).ToHashSet(StringComparer.Ordinal);
        var session = Store.Downloads.Select(d => new DownloadPopupRow(d, d.AddedUtc,
            DownloadPopupKey(d.FilePath.Length > 0 ? d.FilePath : d.FileName), DownloadPopupDetail(d.FilePath, d.Status)))
            .Where(row => !known.Contains(row.Key));
        var needle = search?.Trim() ?? "";
        return session.Concat(history).Where(row => IsDownloadPopupRowVisible(row, archive) &&
                row.Item.FileName.Contains(needle, StringComparison.CurrentCultureIgnoreCase))
            .OrderByDescending(row => row.Time).DistinctBy(row => row.Key).Take(archive ? 100 : 20).ToList();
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
        UpdateDownloadsViewControls();
        var all = DownloadPopupRows(null);
        var rows = query.Length == 0 ? all : all.Where(row =>
            row.Item.FileName.Contains(query, StringComparison.CurrentCultureIgnoreCase)).ToList();
        DownloadsPopupRows.Children.Clear();
        ClearDownloadsButton.IsEnabled = all.Count > 0;
        var active = !_showDownloadHistory && Volatile.Read(ref _activeVaultTransfers) > 0;
        DownloadsEmptyText.Text = active ? "Downloading to Vault…" : query.Length > 0 ? "No matching downloads." : _showDownloadHistory ? "No download history." : "No recent downloads.";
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
                    Text = heading, FontSize = 11, Margin = new Thickness(4, 5, 0, 2),
                    Foreground = DownloadPopupBrush("TextFillColorSecondaryBrush")
                };
                AutomationProperties.SetHeadingLevel(label, Microsoft.UI.Xaml.Automation.Peers.AutomationHeadingLevel.Level2);
                DownloadsPopupRows.Children.Add(label);
                lastHeading = heading;
            }
            DownloadsPopupRows.Children.Add(BuildDownloadPopupRow(row));
        }
    }

    private static MeridianFileIcon BuildDownloadPopupBadge(string fileName) => new()
    {
        FileName = fileName, Width = 29, Height = 34, VerticalAlignment = VerticalAlignment.Center
    };

    private UIElement BuildDownloadPopupRow(DownloadPopupRow row)
    {
        var d = row.Item;
        var grid = new Grid { ColumnSpacing = 4, Padding = new Thickness(0, 1, 0, 1) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var rowContents = new Grid { ColumnSpacing = 8 };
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
        ToolTipService.SetToolTip(open, new TextBlock { Text = d.FileName, MaxWidth = 260, TextWrapping = TextWrapping.Wrap });
        ToolTipService.SetPlacement(open, Microsoft.UI.Xaml.Controls.Primitives.PlacementMode.Bottom);
        open.Click += OnOpenDownloadClick;
        grid.Children.Add(open);

        Button ActionButton(string glyph, string label, int column)
        {
            var button = new Button
            {
                Content = new FontIcon { Glyph = glyph, FontSize = 11 }, Width = 27, Height = 27, Padding = new Thickness(0),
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
            var dismissed = _showDownloadHistory ? _downloadHistoryDismissed : _downloadPopupDismissed;
            dismissed.Add(row.Key);
            Store.SetSetting(_showDownloadHistory ? DownloadHistoryDismissedSetting : DownloadsDismissedSetting,
                string.Join(",", dismissed.TakeLast(300)));
            RenderDownloadsPopup();
        };
        return grid;
    }

    private void ClearDownloadsPopup()
    {
        var cutoff = DateTimeOffset.UtcNow.UtcTicks;
        if (_showDownloadHistory)
        {
            _downloadHistoryCutoff = cutoff;
            _downloadHistoryDismissed.Clear();
            Store.SetSetting(DownloadHistoryCutoffSetting, cutoff.ToString(CultureInfo.InvariantCulture));
            Store.SetSetting(DownloadHistoryDismissedSetting, "");
        }
        else
        {
            _downloadPopupCutoff = cutoff;
            _downloadPopupDismissed.Clear();
            Store.SetSetting(DownloadsCutoffSetting, cutoff.ToString(CultureInfo.InvariantCulture));
            Store.SetSetting(DownloadsDismissedSetting, "");
        }
        UpdateDownloadsIndicator();
    }
    internal async Task<(bool Opened, bool Search, bool SidebarVault, bool Dates, bool KeepsFiles, bool Theme, bool Scroll, bool Icons, bool GlassHeader, bool CompactHeader, bool ScopedClear)> VerifyDownloadsPopupForTestAsync()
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
        bool open = false, search = false, vault = false, keepsFiles = false, themes = true, scroll = false, icons = true, glassHeader = true, compactHeader = true;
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
                glassHeader &= _isHighContrast
                    ? DownloadsSearchChrome.Background is SolidColorBrush && ClearDownloadsButton.Background is SolidColorBrush
                    : (OpticalGlassAllowed() ? DownloadsPopupSurface.Background is AcrylicBrush { TintOpacity: <= .34 } or ImageBrush : DownloadsPopupSurface.Background is SolidColorBrush) &&
                      DownloadsSearchChrome.Background is LinearGradientBrush { GradientStops.Count: 2 } &&
                      DownloadsSearchChrome.CornerRadius.TopLeft >= 9 &&
                      ClearDownloadsButton.Background is LinearGradientBrush { GradientStops.Count: 2 } &&
                      ClearDownloadsButton.CornerRadius.TopLeft >= 9 &&
                      _downloadsSearchFocusRim is SolidColorBrush;
                open |= openedThisTheme;
                if (!openedThisTheme) { icons = false; compactHeader = false; continue; }
                CenterDownloadsSearchText();
                DownloadsPopupSurface.UpdateLayout();
                var parts = DownloadsSearchTextParts(DownloadsSearchBox).ToList();
                double CenterY(FrameworkElement element) =>
                    element.TransformToVisual(DownloadsHeader).TransformPoint(new Windows.Foundation.Point(0, element.ActualHeight / 2)).Y;
                compactHeader &= DownloadsHeader.ActualHeight is >= 30 and <= 33 &&
                    DownloadsSearchBox.ActualHeight is >= 28 and <= 31 &&
                    ClearDownloadsButton.ActualHeight is >= 26 and <= 30 &&
                    parts.Count >= 2 && parts.All(part => part.VerticalAlignment == VerticalAlignment.Center) &&
                    DownloadsSearchBox.VerticalContentAlignment == VerticalAlignment.Center &&
                    Math.Abs(CenterY(DownloadsSearchIcon) - CenterY(DownloadsSearchBox)) < 1.5 &&
                    Math.Abs(CenterY(ClearDownloadsButton) - CenterY(DownloadsSearchBox)) < 1.5;
                static bool HasDecodedIcon(DependencyObject target)
                {
                    if (target is MeridianFileIcon { IsDecodedForTest: true }) return true;
                    for (var j = 0; j < VisualTreeHelper.GetChildrenCount(target); j++)
                        if (HasDecodedIcon(VisualTreeHelper.GetChild(target, j))) return true;
                    return false;
                }
                for (int retry = 0; retry < 20 && !HasDecodedIcon(DownloadsPopupRows); retry++) await Task.Delay(40);
                icons &= HasDecodedIcon(DownloadsPopupRows);
                DownloadsSearchBox.Text = "meridian-test.txt";
                await Task.Delay(30);
                search |= DownloadPopupRows(DownloadsSearchBox.Text).Count == 1 && DownloadsPopupRows.Children.Count == 2;
                if (theme == ElementTheme.Dark)
                {
                    for (var i = 0; i < 16; i++)
                        DownloadsPopupRows.Children.Add(new TextBlock { Text = $"Scroll fixture {i}", Height = 30 });
                    DownloadsPopupSurface.UpdateLayout();
                    await Task.Delay(80);
                    var hasOverflow = DownloadsList.ScrollableHeight >= 72 &&
                        DownloadsList.VerticalScrollMode == ScrollMode.Enabled && !DownloadsList.IsVerticalScrollChainingEnabled;
                    var headerY = DownloadsSearchBox.TransformToVisual(DownloadsPopupSurface).TransformPoint(new Windows.Foundation.Point()).Y;
                    DownloadsList.ChangeView(null, 72, null, disableAnimation: true);
                    for (int retry = 0; retry < 15 && DownloadsList.VerticalOffset <= 60; retry++) await Task.Delay(40);
                    scroll = hasOverflow && DownloadsList.VerticalOffset > 60 &&
                        Math.Abs(headerY - DownloadsSearchBox.TransformToVisual(DownloadsPopupSurface).TransformPoint(new Windows.Foundation.Point()).Y) < 1 &&
                        DownloadsPopupContent.FindName("VaultProjectCaption") is null &&
                        ReferenceEquals(SidebarDownloadsButton.ContextFlyout, VaultProjectMenu);
                    DownloadsList.ChangeView(null, 0, null, disableAnimation: true);
                }
                DownloadsFlyout.Hide();
                await Task.Delay(100);
            }

            for (int retry = 0; retry < 20 && _downloadsPopupOpen; retry++) await Task.Delay(35);
            if (!IsSidebarVisible) SetSidebarOpenWithMotion(true, animate: false);
            if (DownloadsPopupContent.FindName("DownloadsOpenVaultButton") is null && Invoke(SidebarDownloadsButton))
            {
                for (int retry = 0; retry < 20 && !IsVaultListOpen; retry++) await Task.Delay(40);
                vault = IsVaultListOpen && !_downloadsPopupOpen && ReferenceEquals(source, ActiveTab);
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
        var recentCutoff = _downloadPopupCutoff;
        var historyCutoff = _downloadHistoryCutoff;
        var oldRecentDismissed = _downloadPopupDismissed.ToArray();
        var oldHistoryDismissed = _downloadHistoryDismissed.ToArray();
        var scopedClear = false;
        try
        {
            SetDownloadsPopupHistory(false);
            ClearDownloadsPopup();
            var recentCleared = DownloadPopupRows(null, historyView: false).Count == 0 &&
                DownloadPopupRows(null, historyView: true).Count > 0;
            _downloadPopupCutoff = recentCutoff;
            _downloadPopupDismissed.UnionWith(oldRecentDismissed);
            SetDownloadsPopupHistory(true);
            ClearDownloadsPopup();
            scopedClear = recentCleared && DownloadPopupRows(null, historyView: true).Count == 0 &&
                DownloadPopupRows(null, historyView: false).Count > 0 &&
                fixture is not null && File.Exists(fixture.Item.FilePath);
        }
        finally
        {
            _downloadPopupCutoff = recentCutoff;
            _downloadHistoryCutoff = historyCutoff;
            _downloadPopupDismissed.UnionWith(oldRecentDismissed);
            _downloadHistoryDismissed.UnionWith(oldHistoryDismissed);
            Store.SetSetting(DownloadsCutoffSetting, recentCutoff.ToString(CultureInfo.InvariantCulture));
            Store.SetSetting(DownloadHistoryCutoffSetting, historyCutoff.ToString(CultureInfo.InvariantCulture));
            Store.SetSetting(DownloadsDismissedSetting, string.Join(",", oldRecentDismissed));
            Store.SetSetting(DownloadHistoryDismissedSetting, string.Join(",", oldHistoryDismissed));
            SetDownloadsPopupHistory(false);
        }
        return (open, search, vault, dates, keepsFiles, themes, scroll, icons, glassHeader, compactHeader, scopedClear);
    }

    private sealed record DownloadPopupActiveView(Grid Root, TextBlock Detail, ProgressBar Progress, Button Pause, FontIcon PauseGlyph, Button Cancel);
    private readonly Dictionary<long, DownloadPopupActiveView> _downloadPopupActiveViews = [];

    private void RefreshPopupActiveDownloads()
    {
        if (!_downloadsPopupOpen) return;
        var query = DownloadsSearchBox.Text.Trim();
        KeyValuePair<long, VaultTransferProgress>[] active;
        lock (_vaultTransferProgressGate)
            active = _showDownloadHistory ? [] : _vaultTransferProgress.Where(x => x.Value.FileName.Contains(query, StringComparison.CurrentCultureIgnoreCase)).ToArray();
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
            if (_downloadsPageAccent is { } accent) view.Progress.Foreground = accent;
            else view.Progress.ClearValue(Control.ForegroundProperty);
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
        progress.Foreground = DownloadProgressAccent();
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
