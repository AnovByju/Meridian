using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.UI;
using Windows.System;

namespace Meridian.Shell;

public sealed partial class MainWindow
{
    public sealed class HistoryPopupGroup(string header, IEnumerable<HistoryEntry> entries) : List<HistoryEntry>(entries)
    {
        public string Header { get; } = header;
    }

    private readonly CollectionViewSource _historyPopupGroups = new() { IsSourceGrouped = true };
    private Brush? _historySearchIdle;
    private Brush? _historySearchFocus;
    private bool _historyPopupOpen;
    private long _historyFrostRevision;

    private void OnHistoryPopupOpening(object sender, object args)
    {
        _historyPopupOpen = true;
        SetHistoryClearConfirmation(false);
        if (RootGrid.ActualWidth > 0)
            HistoryPopupContent.Width = Math.Clamp(RootGrid.ActualWidth - 42, 188, 320);
        if (RootGrid.ActualHeight > 0) HistoryList.MaxHeight = Math.Clamp(RootGrid.ActualHeight - 124, 120, 396);
        ApplyHistoryPopupMaterial();
        SetHistorySearchVisible(false, focus: false);
        RefreshHistoryPopup();
    }

    private void OnHistoryPopupClosed(object sender, object args)
    {
        _historyPopupOpen = false;
        ++_historyFrostRevision;
        if (HistoryPopupSurface.Background is ImageBrush) HistoryPopupSurface.ClearValue(Border.BackgroundProperty);
        SetHistoryClearConfirmation(false);
    }

    private async void QueueHistoryPageFrost()
    {
        var revision = ++_historyFrostRevision;
        await RefreshUtilityPageFrostAsync(HistoryPopupSurface,
            () => _historyPopupOpen && _historyFrostRevision == revision);
    }

    private void SetHistorySearchVisible(bool show, bool focus = true)
    {
        HistorySearchRow.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (!show) HistorySearchBox.Text = "";
        if (focus) (show ? (Control)HistorySearchBox : HistorySearchToggle).Focus(FocusState.Programmatic);
    }

    private void OnHistorySearchToggleClick(object sender, RoutedEventArgs e) =>
        SetHistorySearchVisible(HistorySearchRow.Visibility != Visibility.Visible);

    private void OnHistoryPopupPreviewKeyDown(object sender, Microsoft.UI.Xaml.Input.KeyRoutedEventArgs args)
    {
        if (args.Key == VirtualKey.F &&
            (Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control) & Windows.UI.Core.CoreVirtualKeyStates.Down) != 0)
        {
            SetHistorySearchVisible(true);
            args.Handled = true;
        }
        else if (args.Key == VirtualKey.Escape && HistorySearchRow.Visibility == Visibility.Visible)
        {
            SetHistorySearchVisible(false);
            args.Handled = true;
        }
    }

    internal async Task<(bool Passed, string Detail)> VerifySidebarHistoryStyleForTestAsync()
    {
        var wasOpen = IsSidebarVisible;
        var originalTheme = RootGrid.RequestedTheme;
        try
        {
            if (!wasOpen) SetSidebarOpenWithMotion(true, animate: false);
            foreach (var theme in new[] { ElementTheme.Light, ElementTheme.Dark })
            {
                RootGrid.RequestedTheme = theme;
                await Task.Delay(120);
                OnSidebarHistoryClick(SidebarHistoryButton, null!);
                bool Matches()
                {
                    if (!_historyPopupOpen || HistoryPopupSurface.ActualWidth < 100) return false;
                    var titleCenter = HistoryPopupTitle.TransformToVisual(HistoryPopupHeader).TransformPoint(
                        new Point(HistoryPopupTitle.ActualWidth / 2, 0)).X;
                    return (!OpticalGlassAllowed() || HistoryPopupSurface.Background is ImageBrush) &&
                        Math.Abs(titleCenter - HistoryPopupHeader.ActualWidth / 2) < 2;
                }
                for (var i = 0; i < 28 && !Matches(); i++) await Task.Delay(65);
                if (!Matches() || HistorySearchRow.Visibility != Visibility.Collapsed ||
                    HistoryClearConfirmation.Visibility != Visibility.Collapsed ||
                    HistoryPopupSurface.CornerRadius != DownloadsPopupSurface.CornerRadius)
                    return (false, $"{theme}: layout={Matches()}, open={_historyPopupOpen}, surface={HistoryPopupSurface.ActualWidth}, header={HistoryPopupHeader.ActualWidth}, title={HistoryPopupTitle.ActualWidth}, material={HistoryPopupSurface.Background?.GetType().Name}, search={HistorySearchRow.Visibility}, confirm={HistoryClearConfirmation.Visibility}, corner={HistoryPopupSurface.CornerRadius.TopLeft}/{DownloadsPopupSurface.CornerRadius.TopLeft}");
                OnHistorySearchToggleClick(HistorySearchToggle, null!);
                HistorySearchBox.Text = "zzq9-no-matching-history-57cb";
                for (var i = 0; i < 12 && HistoryEmptyText.Visibility != Visibility.Visible; i++)
                    await Task.Delay(40);
                if (HistorySearchRow.Visibility != Visibility.Visible ||
                    HistoryEmptyText.Visibility != Visibility.Visible) return (false, $"{theme}: search={HistorySearchRow.Visibility}, empty={HistoryEmptyText.Visibility}");
                HistoryFlyout.Hide();
                for (var i = 0; i < 15 && _historyPopupOpen; i++) await Task.Delay(40);
                if (_historyPopupOpen || HistoryPopupSurface.Background is ImageBrush) return (false, $"{theme}: close={_historyPopupOpen}, material={HistoryPopupSurface.Background?.GetType().Name}");
            }
            return (true, "Both themes");
        }
        finally
        {
            HistoryFlyout.Hide();
            if (!wasOpen && IsSidebarVisible) SetSidebarOpenWithMotion(false, animate: false);
            RootGrid.RequestedTheme = originalTheme;
        }
    }

    private void RefreshHistoryPopup()
    {
        var today = DateTime.Today;
        var rows = Store.SearchHistory(HistorySearchBox.Text).ToArray();
        _historyPopupGroups.Source = rows.GroupBy(row => HistoryPopupDateLabel(row.VisitedUtc.ToLocalTime().Date, today))
            .Select(group => new HistoryPopupGroup(group.Key, group)).ToArray();
        HistoryList.ItemsSource = _historyPopupGroups.View;
        HistoryClearButton.IsEnabled = Store.SearchHistory("").Any() && HistoryClearConfirmation.Visibility != Visibility.Visible;
        HistoryEmptyText.Text = string.IsNullOrWhiteSpace(HistorySearchBox.Text) ? "No history yet." : "No matching history.";
        HistoryEmptyText.Visibility = rows.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        HistoryList.Visibility = rows.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private static string HistoryPopupDateLabel(DateTime date, DateTime today)
    {
        if (date >= today) return "Today";
        if (date == today.AddDays(-1)) return "Yesterday";
        var monday = today.AddDays(-((int)today.DayOfWeek + 6) % 7);
        return date >= monday ? "Earlier this week" : "Earlier";
    }

    private void OnHistorySearchChanged(object sender, TextChangedEventArgs e) => RefreshHistoryPopup();

    private void OnClearHistoryClick(object sender, RoutedEventArgs e)
    {
        SetHistoryClearConfirmation(true);
        HistoryCancelClearButton.Focus(FocusState.Programmatic);
    }

    private void OnCancelClearHistoryClick(object sender, RoutedEventArgs e)
    {
        SetHistoryClearConfirmation(false);
        HistoryClearButton.Focus(FocusState.Programmatic);
    }

    private async void OnConfirmClearHistoryClick(object sender, RoutedEventArgs e)
    {
        if (HistoryClearConfirmation.Visibility != Visibility.Visible) return;
        SetHistoryClearConfirmation(false);
        HistoryClearButton.IsEnabled = false;
        try { await ClearPrivacyDataAsync(null, clearSiteData: false); }
        catch (Exception ex)
        {
            Diagnostics.Log("Privacy", $"History clear failed ({ex.GetType().Name}).");
            HistoryEmptyText.Text = "History could not be fully cleared. Try again from Settings.";
            HistoryEmptyText.Visibility = Visibility.Visible;
            HistoryClearButton.IsEnabled = true;
            return;
        }
        RefreshHistoryPopup();
        if (HistorySearchRow.Visibility == Visibility.Visible) HistorySearchBox.Focus(FocusState.Programmatic);
        else HistorySearchToggle.Focus(FocusState.Programmatic);
    }

    private void SetHistoryClearConfirmation(bool visible)
    {
        HistoryClearConfirmation.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        HistoryClearButton.IsEnabled = !visible && Store.SearchHistory("").Any();
    }

    private void OnHistorySearchFocusChanged(object sender, RoutedEventArgs e)
    {
        if (_historySearchIdle is not null)
            HistorySearchChrome.BorderBrush = HistorySearchBox.FocusState == FocusState.Unfocused ? _historySearchIdle : _historySearchFocus;
    }

    private void ApplyHistoryPopupMaterial()
    {
        var theme = RootGrid.ActualTheme;
        bool dark = theme == ElementTheme.Dark;
        var highContrast = _isHighContrast || IsDownloadsBackdropHighContrast();
        if (highContrast || !OpticalGlassAllowed() || HistoryPopupSurface.Background is not ImageBrush)
            ApplyPopupRustGlass(HistoryPopupSurface, theme, highContrast, bevel: false, pageFrostFirstPaint: true);
        static Brush Resource(string key) => (Brush)Application.Current.Resources[key];
        if (highContrast)
        {
            var surface = Resource("ApplicationPageBackgroundThemeBrush");
            var ink = Resource("SystemControlForegroundBaseHighBrush");
            HistorySearchChrome.Background = HistoryClearButton.Background = surface;
            HistoryClearButton.BorderBrush = HistoryClearButton.Foreground = ink;
            _historySearchIdle = ink;
            _historySearchFocus = Resource("SystemControlHighlightAccentBrush");
        }
        else
        {
            var page = GetUtilityBackdropTint(dark);
            var neutral = dark ? Color.FromArgb(255,35,38,42) : Color.FromArgb(255,245,247,249);
            var ink = dark ? Color.FromArgb(255,243,246,252) : Color.FromArgb(255,28,34,43);
            var tint = Mix(neutral, page ?? neutral, .29);
            var well = Mix(dark ? Color.FromArgb(255,55,58,63) : Color.FromArgb(255,224,230,236), page ?? neutral, dark ? .24 : .19);
            var lowerWell = Mix(well, tint, .37);
            HistorySearchChrome.Background = Gradient(well, lowerWell);
            _historySearchIdle = new SolidColorBrush(Mix(well, ink, dark ? .22 : .26));
            _historySearchFocus = new SolidColorBrush(dark ? Color.FromArgb(255,105,173,255) : Color.FromArgb(255,10,105,194));
            HistoryClearButton.Background = Gradient(Mix(well, ink, dark ? .10 : .06), lowerWell);
            HistoryClearButton.BorderBrush = _historySearchIdle;
            HistoryClearButton.Foreground = new SolidColorBrush(Mix(ink, page ?? ink, dark ? .24 : .27));
        }
        OnHistorySearchFocusChanged(HistorySearchBox, null!);

        static LinearGradientBrush Gradient(Color from, Color to)
        {
            var gradient = new LinearGradientBrush { StartPoint = new Point(0,0), EndPoint = new Point(1,1) };
            gradient.GradientStops.Add(new GradientStop { Offset = 0, Color = from });
            gradient.GradientStops.Add(new GradientStop { Offset = 1, Color = to });
            return gradient;
        }

        static Color Mix(Color a, Color b, double amount)
        {
            byte Blend(byte x, byte y) => (byte)Math.Round(x + (y-x)*amount);
            return Color.FromArgb(255, Blend(a.R,b.R), Blend(a.G,b.G), Blend(a.B,b.B));
        }
    }
}
