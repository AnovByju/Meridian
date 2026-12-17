using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Meridian.Core.Data;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Windows.System;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;
using Windows.ApplicationModel.DataTransfer;

namespace Meridian.Shell;

public sealed partial class MainWindow
{
    private const string LegacyDownloadsCutoffSetting = "downloads_popup_after";
    private const string DownloadsClearStateSetting = "downloads_popup_clear_state";
    private const string DownloadsDismissedSetting = "downloads_popup_dismissed";
    private sealed record DownloadPopupRow(DownloadItem Item, DateTimeOffset Time, string Key, string Detail);

    private IReadOnlyList<DownloadPopupRow> _downloadPopupHistory = [];
    private readonly HashSet<string> _downloadPopupDismissed = new(StringComparer.Ordinal);
    private bool _downloadsPopupOpen, _downloadsPopupInitialized;
    private long _downloadPopupCutoff;
    private long? _downloadPopupUndoCutoff;
    private int _downloadPopupLoad;
    private Brush? _downloadsPageAccent;
    private bool DownloadsPopupHasRecentFiles => _downloadPopupUndoCutoff.HasValue ||
        _downloadPopupHistory.Any(IsDownloadPopupRowVisible);

    private void InitializeDownloadsPopup()
    {
        if (_downloadsPopupInitialized) return;
        _downloadsPopupInitialized = true;
        InitializeUtilityPopupBackdrops();
        DownloadsStatusGlyph.ActualThemeChanged += (_, _) =>
        {
            if (DownloadsStatusGlyph.Glyph == "\uE73E") DownloadsStatusGlyph.Foreground = DownloadCompletionAccent();
        };
        DownloadsFlyout.Opened += (_, _) =>
        {
            UpdateDownloadsJoinedRim();
            QueueDownloadsPageFrost();
        };
        DownloadsPopoverFrame.SizeChanged += (_, _) => UpdateDownloadsJoinedRim();
        DownloadsPopupSurface.SizeChanged += (_, _) => QueueDownloadsPageFrost();
        HistoryFlyout.Opened += (_, _) => QueueHistoryPageFrost();
        HistoryPopupSurface.SizeChanged += (_, _) => QueueHistoryPageFrost();
        Closed += (_, _) => StopDownloadsBackdrop();
        LoadDownloadsClearState();
        foreach (var key in Store.GetSetting(DownloadsDismissedSetting).Split(',', StringSplitOptions.RemoveEmptyEntries).Take(300))
            _downloadPopupDismissed.Add(key);
        _ = RefreshDownloadsPopupHistoryAsync();
    }

    private void OnDownloadsToolbarClick(object sender, RoutedEventArgs args)
    {
        if (_downloadsPopupOpen) { DownloadsFlyout.Hide(); return; }
        ShowDownloadsPopover(fromToolbar: true);
    }

    private void ShowDownloadsPopover(bool fromToolbar)
    {
        HideToolbarTooltip();
        DownloadsArrowFill.Visibility = DownloadsJoinedRim.Visibility = fromToolbar ? Visibility.Visible : Visibility.Collapsed;
        // The toolbar card has one joined outline; the sidebar card keeps its ordinary border.
        DownloadsPopupSurface.BorderThickness = new Thickness(fromToolbar ? 0 : 1);
        DownloadsPopupSurface.Padding = fromToolbar ? new Thickness(12, 7, 12, 9) : new Thickness(11, 6, 11, 8);
        if (fromToolbar) DownloadsFlyout.ShowAt(RightActionsPill);
        else DownloadsFlyout.ShowAt(SidebarDownloadsButton, new Microsoft.UI.Xaml.Controls.Primitives.FlyoutShowOptions
        {
            Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.RightEdgeAlignedTop
        });
    }

    private void UpdateDownloadsJoinedRim()
    {
        var width = DownloadsPopoverFrame.ActualWidth;
        var height = DownloadsPopoverFrame.ActualHeight;
        if (!_downloadsPopupOpen || DownloadsArrowFill.Visibility != Visibility.Visible || width < 65 || height < 42) return;
        var center = DownloadsButton.TransformToVisual(DownloadsPopoverFrame)
            .TransformPoint(new Windows.Foundation.Point(DownloadsButton.ActualWidth / 2, 0)).X;
        center = Math.Clamp(double.IsFinite(center) && center > 0 && center <= width ? center : width - 44, 27, width - 27);
        DownloadsArrowFill.Margin = new Thickness(0, 0, width - center - 10, -1);

        const double left = .5, top = 8.5, radius = 15.5;
        var right = width - .5;
        var bottom = height - .5;
        var figure = new PathFigure { StartPoint = new Windows.Foundation.Point(left + radius, top), IsClosed = true, IsFilled = false };
        void Line(double x, double y) => figure.Segments.Add(new LineSegment { Point = new Windows.Foundation.Point(x, y) });
        void Curve(double cx, double cy, double x, double y) => figure.Segments.Add(new QuadraticBezierSegment
        {
            Point1 = new Windows.Foundation.Point(cx, cy), Point2 = new Windows.Foundation.Point(x, y)
        });
        Line(center - 10, top);
        Line(center - 2, 2);
        Curve(center, 0, center + 2, 2);
        Line(center + 10, top);
        Line(right - radius, top);
        Curve(right, top, right, top + radius);
        Line(right, bottom - radius);
        Curve(right, bottom, right - radius, bottom);
        Line(left + radius, bottom);
        Curve(left, bottom, left, bottom - radius);
        Line(left, top + radius);
        Curve(left, top, left + radius, top);
        var outline = new PathGeometry();
        outline.Figures.Add(figure);
        DownloadsJoinedRim.Data = outline;
    }

    private void SetDownloadsSearchVisible(bool show, bool focus = true)
    {
        DownloadsSearchRow.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (!show)
        {
            DownloadsSearchBox.Text = "";
            if (focus) DownloadsSearchToggle.Focus(FocusState.Programmatic);
        }
        else
        {
            CenterDownloadsSearchText();
            if (focus) DownloadsSearchBox.Focus(FocusState.Programmatic);
        }
    }

    private void OnDownloadsSearchToggleClick(object sender, RoutedEventArgs args) =>
        SetDownloadsSearchVisible(DownloadsSearchRow.Visibility != Visibility.Visible);

    private void OnDownloadsPopupPreviewKeyDown(object sender, Microsoft.UI.Xaml.Input.KeyRoutedEventArgs args)
    {
        if (args.Key == VirtualKey.F &&
            (Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control) & Windows.UI.Core.CoreVirtualKeyStates.Down) != 0)
        {
            SetDownloadsSearchVisible(true);
            args.Handled = true;
        }
        else if (args.Key == VirtualKey.Escape && DownloadsSearchRow.Visibility == Visibility.Visible)
        {
            SetDownloadsSearchVisible(false);
            args.Handled = true;
        }
    }

    private void OnVaultDownloadsOpening(object sender, object args)
    {
        _downloadsPopupOpen = true;
        if (_downloadCompletionUnseen)
        {
            _downloadCompletionUnseen = false;
            UpdateActiveVaultTransferPresentation();
        }
        if (RootGrid.ActualWidth > 0) DownloadsPopupContent.Width = Math.Clamp(RootGrid.ActualWidth - 42, 188, 320);
        if (RootGrid.ActualHeight > 0) DownloadsList.MaxHeight = Math.Clamp(RootGrid.ActualHeight - 124, 120, 396);
        SetDownloadsSearchVisible(false, focus: false);
        UpdateDownloadsPopupPalette();
        ObserveDownloadsBackdropSettings();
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
    private Color? GetUtilityBackdropTint(bool dark)
    {
        if (ActiveTab?.Engine.State.Uri is { } uri && IsStartPageUri(uri))
            return Store.GetBoolSetting("startpage_bg_enabled", false)
                ? BuiltInStartPageColor(Store.GetSetting("startpage_bg", "tahoe-dunes"), dark)
                : null;
        return _chromePageTint;
    }

    private void UpdateDownloadsPopupPalette()
    {
        // Use the resolved chrome material, not another page capture. Sample again on each open,
        // after selecting a new page or changing the browser's theme.
        var theme = RootGrid.ActualTheme;
        bool dark = theme == ElementTheme.Dark;
        var highContrast = _isHighContrast || IsDownloadsBackdropHighContrast();
        if (highContrast || !OpticalGlassAllowed() || !HasDownloadsPageFrost)
        {
            ApplyPopupRustGlass(DownloadsPopupSurface, theme, highContrast, bevel: false, strongerBackdrop: true);
            ApplyUtilityPopupAcrylic(DownloadsFlyout, DownloadsPopupSurface, theme, highContrast);
        }
        if (highContrast)
        {
            _downloadsPageAccent = null;
            ClearDownloadsButton.Foreground = DownloadPopupBrush("SystemControlForegroundBaseHighBrush");
            DownloadsSearchChrome.Background = DownloadPopupBrush("ApplicationPageBackgroundThemeBrush");
            DownloadsSearchBox.Foreground = DownloadPopupBrush("SystemControlForegroundBaseHighBrush");
            DownloadsSearchIcon.Foreground = DownloadsSearchBox.Foreground;
            _downloadsSearchIdleRim = DownloadPopupBrush("SystemControlForegroundBaseHighBrush");
            _downloadsSearchFocusRim = DownloadPopupBrush("SystemControlHighlightAccentBrush");
            ClearDownloadsButton.Background = DownloadPopupBrush("ApplicationPageBackgroundThemeBrush");
            ClearDownloadsButton.BorderBrush = _downloadsSearchIdleRim;
            OnDownloadsSearchFocusChanged(DownloadsSearchBox, null!);
            return;
        }

        var page = GetUtilityBackdropTint(dark);
        var neutral = dark ? Color.FromArgb(255, 35, 38, 42) : Color.FromArgb(255, 245, 247, 249);
        var tint = Mix(neutral, page ?? neutral, .29);
        var ink = dark ? Color.FromArgb(255, 243, 246, 252) : Color.FromArgb(255, 28, 34, 43);
        // These bounded mixes preserve contrast while showing the site's hue in the accents.
        var accent = Mix(ink, page ?? ink, dark ? .24 : .27);
        _downloadsPageAccent = new SolidColorBrush(accent);
        ClearDownloadsButton.Foreground = _downloadsPageAccent;
        var well = Mix(dark ? Color.FromArgb(255, 55, 58, 63) : Color.FromArgb(255, 224, 230, 236),
            page ?? neutral, dark ? .24 : .19);
        var lowerWell = Mix(well, tint, .37);
        DownloadsSearchChrome.Background = Gradient(well, lowerWell);
        DownloadsSearchBox.Foreground = new SolidColorBrush(ink);
        DownloadsSearchIcon.Foreground = DownloadsSearchBox.Foreground;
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
                UpdateDownloadsPopupPalette();
                QueueDownloadsPageFrost();
            };
        }
        _downloadsBackdropWatch.Start();
    }

    private long _downloadsFrostRevision;
    private bool HasDownloadsPageFrost => DownloadsPopupSurface.Background is ImageBrush;
    private async void QueueDownloadsPageFrost()
    {
        var revision = ++_downloadsFrostRevision;
        await RefreshUtilityPageFrostAsync(DownloadsPopupSurface,
            () => _downloadsPopupOpen && revision == _downloadsFrostRevision);
    }

    private async Task RefreshUtilityPageFrostAsync(Border surface, Func<bool> isCurrent)
    {
        if (!isCurrent() || !OpticalGlassAllowed()) return;
        // Let the native flyout settle before sampling the active tab beneath it.
        await Task.Delay(75);
        if (!isCurrent() || !OpticalGlassAllowed()) return;
        var dark = surface.ActualTheme == ElementTheme.Dark;
        var tone = UtilityDesktopAcrylicBackdrop.DownloadsGlassTone(dark, GetUtilityBackdropTint(dark));
        await SetOpticalGlassAsync(surface, () => isCurrent() && OpticalGlassAllowed(), downloadsTone: tone);
    }

    private void StopDownloadsBackdrop()
    {
        ++_downloadsFrostRevision;
        _downloadsBackdropWatch?.Stop();
        if (HasDownloadsPageFrost) DownloadsPopupSurface.ClearValue(Border.BackgroundProperty);
    }
    private void OnDownloadsPopupClosed(object sender, object args)
    {
        _downloadsPopupOpen = false;
        if (_downloadDragSource is { } source) EndCompletedDownloadDrag(source);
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
        if (IsFinishedDownloadsStatus(status) && path.Length > 0)
        {
            try { return FormatReceivedBytes(new FileInfo(path).Length); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { }
        }
        return status.Contains("Vault", StringComparison.OrdinalIgnoreCase) ? "Could not save download" : status;
    }

    private void LoadDownloadsClearState()
    {
        var state = Store.GetSetting(DownloadsClearStateSetting).Split('|', 2);
        if (!long.TryParse(state[0], NumberStyles.None, CultureInfo.InvariantCulture, out _downloadPopupCutoff))
            long.TryParse(Store.GetSetting(LegacyDownloadsCutoffSetting), NumberStyles.None, CultureInfo.InvariantCulture,
                out _downloadPopupCutoff);
        _downloadPopupUndoCutoff = state.Length == 2 &&
            long.TryParse(state[1], NumberStyles.None, CultureInfo.InvariantCulture, out var undo) ? undo : null;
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
    private static Brush DownloadPopupBrush(string resource) =>
        (Brush)Application.Current.Resources[resource];

    private UIElement? _downloadDragSource;
    private bool _downloadsRenderAfterDrag;

    private void RenderDownloadsPopup()
    {
        if (_downloadDragSource is not null)
        {
            // Do not detach the native drag source while history/progress updates arrive.
            _downloadsRenderAfterDrag = true;
            RefreshPopupActiveDownloads();
            return;
        }
        var query = DownloadsSearchBox.Text.Trim();
        var all = DownloadPopupRows(null);
        var rows = query.Length == 0 ? all : all.Where(row =>
            row.Item.FileName.Contains(query, StringComparison.CurrentCultureIgnoreCase)).ToList();
        DownloadsPopupRows.Children.Clear();
        var undo = _downloadPopupUndoCutoff.HasValue;
        ClearDownloadsButton.Content = undo ? "Undo" : "Clear";
        ClearDownloadsButton.IsEnabled = undo || all.Count > 0;
        AutomationProperties.SetName(ClearDownloadsButton, undo ? "Undo clear downloads" : "Clear downloads list");
        ToolTipService.SetToolTip(ClearDownloadsButton, undo
            ? "Restore the cleared entries" : "Clear this list without deleting files");
        var active = Volatile.Read(ref _activeVaultTransfers) > 0;
        DownloadsEmptyText.Text = active ? "Downloading." : query.Length > 0 ? "No matching downloads." : "No recent downloads.";
        RefreshPopupActiveDownloads();
        DownloadsEmptyText.Visibility = rows.Count == 0 && DownloadsActiveHeading.Visibility == Visibility.Collapsed
            ? Visibility.Visible : Visibility.Collapsed;
        for (var i = 0; i < rows.Count; i++)
            DownloadsPopupRows.Children.Add(BuildDownloadPopupRow(rows[i], showDivider: i < rows.Count - 1));
    }

    private static MeridianFileIcon BuildDownloadPopupBadge(string fileName) => new()
    {
        FileName = fileName, Width = 31, Height = 35, VerticalAlignment = VerticalAlignment.Center
    };

    private UIElement BuildDownloadPopupRow(DownloadPopupRow row, bool showDivider = false)
    {
        var d = row.Item;
        var grid = new Grid { ColumnSpacing = 3, Padding = new Thickness(5, 0, 4, 0) };
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var face = new Grid
        {
            ColumnSpacing = 11, Padding = new Thickness(5, 4, 6, 4),
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent)
        };
        face.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        face.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var badge = BuildDownloadPopupBadge(d.FileName);
        badge.IsHitTestVisible = false;
        face.Children.Add(badge);
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 1, IsHitTestVisible = false };
        text.Children.Add(new TextBlock
        {
            Text = d.FileName, FontSize = 14, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = DownloadPopupBrush("TextFillColorPrimaryBrush"), TextTrimming = TextTrimming.CharacterEllipsis
        });
        var fileExists = File.Exists(d.FilePath);
        var completed = fileExists && IsFinishedDownloadsStatus(d.Status);
        var detail = new TextBlock
        {
            Text = !fileExists && IsFinishedDownloadsStatus(d.Status) ? "File unavailable" : row.Detail,
            FontSize = 12, Foreground = DownloadPopupBrush("TextFillColorSecondaryBrush"),
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        text.Children.Add(detail);
        Grid.SetColumn(text, 1);
        face.Children.Add(text);

        // The entire file face, including the filename, status and empty space, is the
        // passive native drag source. The two action buttons are separate hit targets.
        var fileFace = new DownloadFileFace
        {
            Content = face, Tag = d, MinHeight = 49, IsTabStop = fileExists, CanDrag = completed,
            HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), CornerRadius = new CornerRadius(8),
            UseSystemFocusVisuals = true
        };
        if (fileExists)
        {
            fileFace.Open = () =>
            {
                if (!ReferenceEquals(_downloadDragSource, fileFace))
                    OnOpenDownloadClick(fileFace, new RoutedEventArgs());
            };
            fileFace.Tapped += (_, args) => { fileFace.Open?.Invoke(); args.Handled = true; };
            fileFace.KeyDown += OnDownloadFileFaceKeyDown;
            fileFace.PointerPressed += (_, _) => fileFace.Focus(FocusState.Pointer);
            fileFace.PointerEntered += (_, _) => fileFace.Background = DownloadPopupBrush("SubtleFillColorSecondaryBrush");
            fileFace.PointerExited += (_, _) => fileFace.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        }
        if (completed)
        {
            fileFace.DragStarting += OnCompletedDownloadDragStarting;
            fileFace.DropCompleted += (_, _) => EndCompletedDownloadDrag(fileFace);
            fileFace.Unloaded += (_, _) => EndCompletedDownloadDrag(fileFace);
            AutomationProperties.SetHelpText(fileFace, "Drag the file to copy it, or press Ctrl+C.");
        }
        AutomationProperties.SetName(fileFace, completed ? $"Open {d.FileName}, completed" :
            fileExists ? $"Open {d.FileName}" : $"{d.FileName}, {detail.Text}");
        ToolTipService.SetToolTip(fileFace, new TextBlock { Text = d.FileName, MaxWidth = 330, TextWrapping = TextWrapping.Wrap });
        ToolTipService.SetPlacement(fileFace, Microsoft.UI.Xaml.Controls.Primitives.PlacementMode.Bottom);
        grid.Children.Add(fileFace);

        Button ActionButton(string glyph, string label, int column)
        {
            var button = new Button
            {
                Content = new FontIcon { Glyph = glyph, FontSize = 11 }, Width = 25, Height = 25, Padding = new Thickness(0),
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
        reveal.IsEnabled = fileExists;
        reveal.Click += OnShowDownloadFolderClick;
        var remove = new MenuFlyoutItem { Text = "Remove from list", Icon = new SymbolIcon(Symbol.Remove) };
        remove.Click += (_, _) =>
        {
            _downloadPopupDismissed.Add(row.Key);
            Store.SetSetting(DownloadsDismissedSetting, string.Join(",", _downloadPopupDismissed.TakeLast(300)));
            RenderDownloadsPopup();
        };
        var menu = new MenuFlyout { MenuFlyoutPresenterStyle = (Style)Application.Current.Resources["MeridianContextMenuPresenterStyle"] };
        if (fileExists)
        {
            var show = new MenuFlyoutItem { Text = "Show in folder", Icon = new SymbolIcon(Symbol.Find), Tag = d };
            show.Click += OnShowDownloadFolderClick;
            menu.Items.Add(show);
        }
        menu.Items.Add(remove);
        InitializeContextMenuAcrylic(menu);
        fileFace.ContextFlyout = menu;
        if (showDivider)
        {
            var divider = new Border
            {
                Height = 1, Margin = new Thickness(47, 0, 2, 0),
                Background = DownloadPopupBrush("CardStrokeColorDefaultBrush"), IsHitTestVisible = false
            };
            Grid.SetRow(divider, 1);
            Grid.SetColumnSpan(divider, 2);
            grid.Children.Add(divider);
        }
        return grid;
    }

    private sealed class DownloadFileFace : UserControl
    {
        internal Action? Open { get; set; }

        protected override AutomationPeer OnCreateAutomationPeer() => new FileFacePeer(this);

        private sealed class FileFacePeer(DownloadFileFace face) : FrameworkElementAutomationPeer(face), IInvokeProvider
        {
            protected override AutomationControlType GetAutomationControlTypeCore() =>
                face.Open is null ? AutomationControlType.Text : AutomationControlType.Button;
            protected override object GetPatternCore(PatternInterface patternInterface) =>
                patternInterface == PatternInterface.Invoke && face.Open is not null ? this : base.GetPatternCore(patternInterface);
            public void Invoke() => face.DispatcherQueue.TryEnqueue(() => { if (face.IsLoaded) face.Open?.Invoke(); });
        }
    }

    private async void OnDownloadFileFaceKeyDown(object sender, Microsoft.UI.Xaml.Input.KeyRoutedEventArgs e)
    {
        if (sender is not DownloadFileFace { IsLoaded: true, Tag: DownloadItem item } face) return;
        if (e.Key is VirtualKey.Enter or VirtualKey.Space)
        {
            e.Handled = true;
            if (!e.KeyStatus.WasKeyDown) face.Open?.Invoke();
            return;
        }
        if (!face.CanDrag || e.Key != VirtualKey.C ||
            (Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control) &
             Windows.UI.Core.CoreVirtualKeyStates.Down) == 0)
            return;

        e.Handled = true;
        if (e.KeyStatus.WasKeyDown) return;
        try
        {
            var data = new DataPackage();
            if (await DownloadsFileDrag.SetCopyFileAsync(data, item.FilePath)) Clipboard.SetContent(data);
        }
        catch (Exception ex)
        {
            Diagnostics.Log("Downloads", $"Could not copy the download ({ex.GetType().Name})");
        }
    }

    // Instrumented only by the disposable native-pointer probe; the event is
    // reached after a real DragStarting deferral, not through a synthesized payload shortcut.
    internal event Action<DataPackageView>? DownloadDragPreparedForTest;

    private async void OnCompletedDownloadDragStarting(UIElement sender, DragStartingEventArgs args)
    {
        var deferral = args.GetDeferral();
        var started = false;
        var ownsDrag = false;
        try
        {
            if (_downloadDragSource is not null || sender is not DownloadFileFace { IsLoaded: true, Tag: DownloadItem item } handle ||
                !IsFinishedDownloadsStatus(item.Status))
            {
                args.Cancel = true;
                return;
            }
            _downloadDragSource = sender;
            ownsDrag = true;
            // Native flyouts can light-dismiss during DragStarting. An unchanged
            // tag and verified copy payload remain valid even if the source unloads.
            if (!await DownloadsFileDrag.SetCopyFileAsync(args.Data, item.FilePath) ||
                !ReferenceEquals(handle.Tag, item) || !IsFinishedDownloadsStatus(item.Status))
            {
                args.Cancel = true;
                return;
            }
            args.AllowedOperations = DataPackageOperation.Copy;
            DownloadDragPreparedForTest?.Invoke(args.Data.GetView());
            started = true;
        }
        catch (Exception ex)
        {
            args.Cancel = true;
            Diagnostics.Log("Downloads", $"Could not start file drag ({ex.GetType().Name})");
        }
        finally
        {
            deferral.Complete();
            if (ownsDrag && !started) EndCompletedDownloadDrag(sender);
        }
    }

    private void EndCompletedDownloadDrag(UIElement sender)
    {
        if (!ReferenceEquals(_downloadDragSource, sender)) return;
        _downloadDragSource = null;
        if (!_downloadsRenderAfterDrag) return;
        _downloadsRenderAfterDrag = false;
        // Do not clear the sender from the tree during its own DropCompleted/Unloaded event.
        DispatcherQueue.TryEnqueue(() => { if (_downloadsPopupOpen) RenderDownloadsPopup(); });
    }

    internal async Task<bool> VerifyDownloadDragForTestAsync(string path)
    {
        (DownloadFileFace Face, Button Reveal) RowControls(string status, string file)
        {
            var entry = new DownloadItem(Path.GetFileName(file), file, "") { Status = status };
            var row = new DownloadPopupRow(entry, DateTimeOffset.UtcNow, DownloadPopupKey(file), "");
            var children = ((Grid)BuildDownloadPopupRow(row)).Children;
            return ((DownloadFileFace)children[0], (Button)children[1]);
        }

        var completed = RowControls("Saved to Vault", path);
        if (completed.Face is not { CanDrag: true, IsTabStop: true, HorizontalAlignment: HorizontalAlignment.Stretch } ||
            Grid.GetColumn(completed.Face) != 0 || Grid.GetColumn(completed.Reveal) != 1 ||
            completed.Face.Content is not Grid { IsHitTestVisible: true, Background: not null } hitFace ||
            hitFace.Children.Count != 2 || hitFace.Children.Any(child => child.IsHitTestVisible) || completed.Face.Open is null ||
            completed.Reveal.CanDrag || completed.Face.ContextFlyout is not MenuFlyout rowMenu ||
            !rowMenu.Items.OfType<MenuFlyoutItem>().Any(item => item.Text == "Remove from list") ||
            !RowControls("Saved; download history unavailable", path).Face.CanDrag ||
            RowControls("Downloading", path).Face.CanDrag ||
            RowControls("Could not save to Downloads", path).Face.CanDrag ||
            RowControls("Saved to Vault", path + ".missing").Face.CanDrag)
            return false;

        var data = new DataPackage();
        if (!await DownloadsFileDrag.SetCopyFileAsync(data, path)) return false;
        var view = data.GetView();
        if (view.RequestedOperation != DataPackageOperation.Copy || !view.Contains(StandardDataFormats.StorageItems) ||
            view.Contains(StandardDataFormats.Text) || view.Contains(StandardDataFormats.WebLink)) return false;
        var files = await view.GetStorageItemsAsync();
        return files.Count == 1 && string.Equals(files[0].Path, path, StringComparison.OrdinalIgnoreCase) && File.Exists(path);
    }

    private void ToggleClearDownloadsPopup()
    {
        if (_downloadPopupUndoCutoff is long undo)
        {
            _downloadPopupCutoff = undo;
            _downloadPopupUndoCutoff = null;
        }
        else
        {
            if (DownloadPopupRows(null).Count == 0) return;
            _downloadPopupUndoCutoff = _downloadPopupCutoff;
            _downloadPopupCutoff = DateTimeOffset.UtcNow.UtcTicks;
        }
        Store.SetSetting(DownloadsClearStateSetting, _downloadPopupCutoff.ToString(CultureInfo.InvariantCulture) + "|" +
            _downloadPopupUndoCutoff?.ToString(CultureInfo.InvariantCulture));
        UpdateDownloadsIndicator();
        RenderDownloadsPopup();
    }
    private static double ContrastRatio(Color foreground, Color background)
    {
        static double Linear(byte component)
        {
            var v = component / 255d;
            return v <= .04045 ? v / 12.92 : Math.Pow((v + .055) / 1.055, 2.4);
        }
        static double Luminance(Color color) =>
            .2126 * Linear(color.R) + .7152 * Linear(color.G) + .0722 * Linear(color.B);
        var foregroundLuminance = Luminance(foreground);
        var backgroundLuminance = Luminance(background);
        return (Math.Max(foregroundLuminance, backgroundLuminance) + .05) /
            (Math.Min(foregroundLuminance, backgroundLuminance) + .05);
    }

    internal async Task<(bool Opened, bool Search, bool SidebarDownloads, bool Dates, bool KeepsFiles, bool Theme, bool Scroll, bool Icons, bool GlassHeader, bool CompactHeader, bool PersistentUndo, bool RowsReadableAndDraggable, bool PageFrost)> VerifyDownloadsPopupForTestAsync()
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
        bool open = false, search = false, sidebarDownloads = false, keepsFiles = false, themes = true, scroll = false, icons = true, glassHeader = true, compactHeader = true, rowsReadableAndDraggable = true;
        var pageFrost = true;
        var sidebarWasOpen = IsSidebarVisible;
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
                var openedThisTheme = _downloadsPopupOpen && DownloadsPopupRows.Children.Count > 0;
                themes &= openedThisTheme;
                var dark = theme == ElementTheme.Dark;
                var wallpaperTone = UtilityDesktopAcrylicBackdrop.DownloadsGlassTone(dark, BuiltInStartPageColor("nordic-slate", dark));
                var neutralTone = UtilityDesktopAcrylicBackdrop.DownloadsGlassTone(dark, null);
                glassHeader &= wallpaperTone.B > wallpaperTone.R && wallpaperTone != neutralTone &&
                    (dark ? ChromeLuminance(wallpaperTone) < .12 : ChromeLuminance(wallpaperTone) > .53);
                glassHeader &= _isHighContrast
                    ? DownloadsSearchChrome.Background is SolidColorBrush && ClearDownloadsButton.Background is SolidColorBrush
                    : (OpticalGlassAllowed() ? DownloadsPopupSurface.Background is PopupGaussianBrush or ImageBrush || DownloadsFlyout.SystemBackdrop is UtilityDesktopAcrylicBackdrop && DownloadsPopupSurface.Background is SolidColorBrush : DownloadsPopupSurface.Background is SolidColorBrush) &&
                      DownloadsSearchChrome.Background is LinearGradientBrush { GradientStops.Count: 2 } &&
                      DownloadsSearchChrome.CornerRadius.TopLeft >= 9 &&
                      ClearDownloadsButton.Background is LinearGradientBrush { GradientStops.Count: 2 } &&
                      ClearDownloadsButton.CornerRadius.TopLeft >= 8 &&
                      _downloadsSearchFocusRim is SolidColorBrush;
                open |= openedThisTheme;
                if (!openedThisTheme) { icons = false; compactHeader = false; continue; }
                // Opening fires before the native Flyout has arranged its template.
                // Finish its asynchronous catalog render before measuring test-only rows.
                await RefreshDownloadsPopupHistoryAsync();
                if (OpticalGlassAllowed())
                {
                    for (int attempt = 0; attempt < 25 && !HasDownloadsPageFrost; attempt++)
                        await Task.Delay(65);
                    pageFrost &= HasDownloadsPageFrost;
                }
                var listInset = DownloadsPopupSurface.ActualWidth - DownloadsList.TransformToVisual(DownloadsPopupSurface)
                    .TransformPoint(new Windows.Foundation.Point(DownloadsList.ActualWidth, 0)).X;
                var defaultLayout = DownloadsSearchRow.Visibility == Visibility.Collapsed && listInset is >= 4 and <= 6;
                SetDownloadsSearchVisible(true, focus: false);
                var aligned = false;
                for (int retry = 0; retry < 15 && !aligned; retry++)
                {
                    CenterDownloadsSearchText();
                    DownloadsPopupSurface.UpdateLayout();
                    var parts = DownloadsSearchTextParts(DownloadsSearchBox).ToList();
                    double CenterY(FrameworkElement element) =>
                        element.TransformToVisual(DownloadsHeader).TransformPoint(new Windows.Foundation.Point(0, element.ActualHeight / 2)).Y;
                    aligned = defaultLayout && DownloadsHeader.ActualHeight is >= 33 and <= 35 &&
                        DownloadsSearchBox.ActualHeight is >= 28 and <= 31 &&
                        ClearDownloadsButton.ActualHeight is >= 26 and <= 30 &&
                        parts.Count >= 2 && parts.All(part => part.VerticalAlignment == VerticalAlignment.Center) &&
                        DownloadsSearchBox.VerticalContentAlignment == VerticalAlignment.Center &&
                        Math.Abs(CenterY(DownloadsSearchIcon) - CenterY(DownloadsSearchBox)) < 1.5 &&
                        Math.Abs(CenterY(ClearDownloadsButton) - CenterY(DownloadsHeaderTitle)) < 1.5 &&
                        Math.Abs(DownloadsHeaderTitle.TransformToVisual(DownloadsHeader).TransformPoint(new Windows.Foundation.Point(DownloadsHeaderTitle.ActualWidth / 2, 0)).X - DownloadsHeader.ActualWidth / 2) < 2;
                    if (!aligned) await Task.Delay(40);
                }
                compactHeader &= aligned;
                static bool HasDecodedIcon(DependencyObject target)
                {
                    if (target is MeridianFileIcon { IsDecodedForTest: true }) return true;
                    for (var j = 0; j < VisualTreeHelper.GetChildrenCount(target); j++)
                        if (HasDecodedIcon(VisualTreeHelper.GetChild(target, j))) return true;
                    return false;
                }
                for (int retry = 0; retry < 45 && !HasDecodedIcon(DownloadsPopupRows); retry++) await Task.Delay(40);
                icons &= HasDecodedIcon(DownloadsPopupRows);
                DownloadsSearchBox.Text = "meridian-test.txt";
                await Task.Delay(30);
                search |= DownloadPopupRows(DownloadsSearchBox.Text).Count == 1 && DownloadsPopupRows.Children.Count == 1;
                DownloadsPopupSurface.UpdateLayout();
                var matchRow = DownloadsPopupRows.Children.OfType<Grid>().SingleOrDefault();
                var matchFace = matchRow?.Children.OfType<DownloadFileFace>().SingleOrDefault();
                rowsReadableAndDraggable &= matchRow is not null &&
                    matchFace is { CanDrag: true, ActualWidth: >= 225 } &&
                    matchFace.ActualWidth >= matchRow.ActualWidth - 64 &&
                    matchRow.Children.OfType<Button>().Count() == 1 && matchRow.Children.OfType<Button>().All(button => !button.CanDrag) &&
                    matchFace.ContextFlyout is MenuFlyout fileMenu && fileMenu.Items.OfType<MenuFlyoutItem>().Any(item => item.Text == "Remove from list") &&
                    DownloadsSearchBox.Foreground is SolidColorBrush searchInk &&
                    DownloadsSearchChrome.Background is LinearGradientBrush searchWell &&
                    searchWell.GradientStops.All(stop => ContrastRatio(searchInk.Color, stop.Color) >= 4.5);
                if (theme == ElementTheme.Dark)
                {
                    for (var i = 0; i < 16; i++)
                        DownloadsPopupRows.Children.Add(new TextBlock { Text = $"Scroll fixture {i}", Height = 30 });
                    for (int retry = 0; retry < 15 && DownloadsList.ScrollableHeight < 72; retry++)
                    {
                        DownloadsPopupSurface.UpdateLayout();
                        await Task.Delay(40);
                    }
                    var hasOverflow = DownloadsList.ScrollableHeight >= 72 &&
                        DownloadsList.VerticalScrollMode == ScrollMode.Enabled && !DownloadsList.IsVerticalScrollChainingEnabled;
                    var headerY = DownloadsSearchBox.TransformToVisual(DownloadsPopupSurface).TransformPoint(new Windows.Foundation.Point()).Y;
                    for (int retry = 0; retry < 20 && DownloadsList.VerticalOffset <= 60; retry++)
                    {
                        DownloadsList.ChangeView(null, 72, null, disableAnimation: true);
                        await Task.Delay(40);
                    }
                    scroll = hasOverflow && DownloadsList.VerticalOffset > 60 &&
                        Math.Abs(headerY - DownloadsSearchBox.TransformToVisual(DownloadsPopupSurface).TransformPoint(new Windows.Foundation.Point()).Y) < 1 &&
                        DownloadsPopupContent.FindName("VaultProjectCaption") is null &&
                        SidebarDownloadsButton.ContextFlyout is null;
                    DownloadsList.ChangeView(null, 0, null, disableAnimation: true);
                }
                DownloadsFlyout.Hide();
                for (int retry = 0; retry < 20 && _downloadsPopupOpen; retry++) await Task.Delay(35);
                await Task.Delay(100);
            }

            for (int retry = 0; retry < 20 && _downloadsPopupOpen; retry++) await Task.Delay(35);
            if (!IsSidebarVisible) SetSidebarOpenWithMotion(true, animate: false);
            if (DownloadsPopupContent.FindName("DownloadsOpenVaultButton") is null && Invoke(SidebarDownloadsButton))
            {
                for (int retry = 0; retry < 20 && !_downloadsPopupOpen; retry++) await Task.Delay(40);
                for (int retry = 0; retry < 28 && OpticalGlassAllowed() && !HasDownloadsPageFrost; retry++)
                    await Task.Delay(65);
                sidebarDownloads = _downloadsPopupOpen && ReferenceEquals(source, ActiveTab) &&
                    (!OpticalGlassAllowed() || HasDownloadsPageFrost);
            }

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
            if (!sidebarWasOpen && IsSidebarVisible) SetSidebarOpenWithMotion(false, animate: false);
            RootGrid.RequestedTheme = originalTheme;
        }

        var visibleRows = DownloadPopupRows(null);
        var dates = visibleRows.Zip(visibleRows.Skip(1), (a, b) => a.Time >= b.Time).All(inOrder => inOrder);
        var savedState = Store.GetSetting(DownloadsClearStateSetting);
        var persistentUndo = false;
        try
        {
            if (fixture is not null && Invoke(DownloadsButton))
            {
                for (int retry = 0; retry < 20 && !_downloadsPopupOpen; retry++) await Task.Delay(35);
                var cleared = _downloadsPopupOpen && Invoke(ClearDownloadsButton);
                for (int retry = 0; retry < 20 && !Equals(ClearDownloadsButton.Content, "Undo"); retry++) await Task.Delay(35);
                cleared &= Equals(ClearDownloadsButton.Content, "Undo") && DownloadPopupRows(null).Count == 0 &&
                    ClearDownloadsButton.IsEnabled && File.Exists(fixture.Item.FilePath);
                DownloadsFlyout.Hide();
                for (int retry = 0; retry < 20 && _downloadsPopupOpen; retry++) await Task.Delay(35);
                // Reload the persisted settings just as a new window does.
                _downloadPopupUndoCutoff = null;
                LoadDownloadsClearState();
                if (cleared && Invoke(DownloadsButton))
                {
                    for (int retry = 0; retry < 20 && !_downloadsPopupOpen; retry++) await Task.Delay(35);
                    var undone = _downloadsPopupOpen && Equals(ClearDownloadsButton.Content, "Undo") &&
                        Invoke(ClearDownloadsButton);
                    for (int retry = 0; retry < 20 && !Equals(ClearDownloadsButton.Content, "Clear"); retry++) await Task.Delay(35);
                    persistentUndo = undone && Equals(ClearDownloadsButton.Content, "Clear") &&
                        DownloadPopupRows(null).Any(row => row.Key == fixture.Key) &&
                        DownloadsPopupContent.FindName("DownloadsRecentModeButton") is null &&
                        DownloadsPopupContent.FindName("DownloadsHistoryModeButton") is null;
                }
            }
        }
        finally
        {
            DownloadsFlyout.Hide();
            Store.SetSetting(DownloadsClearStateSetting, savedState);
            LoadDownloadsClearState();
        }
        return (open, search, sidebarDownloads, dates, keepsFiles, themes, scroll, icons, glassHeader, compactHeader, persistentUndo, rowsReadableAndDraggable, pageFrost);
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
            if (_downloadsPageAccent is { } accent) view.Progress.Foreground = accent;
            else view.Progress.ClearValue(Control.ForegroundProperty);
            var received = FormatReceivedBytes(transfer.Received);
            var status = DownloadTransferStatus(transfer, percent);
            view.Detail.Text = transfer.Total is { } total
                ? $"{status} · {received} of {FormatReceivedBytes(total)}"
                : $"{status} · {received}";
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
        ShowDownloadsPopover(fromToolbar: true);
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
