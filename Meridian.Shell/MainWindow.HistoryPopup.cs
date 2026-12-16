using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.UI;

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

    private void OnHistoryPopupOpening(object sender, object args)
    {
        SetHistoryClearConfirmation(false);
        if (RootGrid.ActualWidth > 0)
            HistoryPopupContent.Width = Math.Clamp(RootGrid.ActualWidth - 42, 188, 352);
        ApplyHistoryPopupMaterial();
        HistorySearchBox.Text = "";
        RefreshHistoryPopup();
    }

    private void OnHistoryPopupClosed(object sender, object args) => SetHistoryClearConfirmation(false);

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

    private void OnConfirmClearHistoryClick(object sender, RoutedEventArgs e)
    {
        if (HistoryClearConfirmation.Visibility != Visibility.Visible) return;
        Store.ClearHistory();
        SetHistoryClearConfirmation(false);
        RefreshHistoryPopup();
        HistorySearchBox.Focus(FocusState.Programmatic);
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
        HistoryPopupSurface.RequestedTheme = theme;
        static Brush Resource(string key) => (Brush)Application.Current.Resources[key];
        if (_isHighContrast)
        {
            var surface = Resource("ApplicationPageBackgroundThemeBrush");
            var ink = Resource("SystemControlForegroundBaseHighBrush");
            HistoryPopupSurface.Background = HistorySearchChrome.Background = HistoryClearButton.Background = surface;
            HistoryPopupSurface.BorderBrush = HistoryClearButton.BorderBrush = HistoryClearButton.Foreground = ink;
            _historySearchIdle = ink;
            _historySearchFocus = Resource("SystemControlHighlightAccentBrush");
        }
        else
        {
            var page = (ToolbarGlassSurface.Background as AcrylicBrush)?.TintColor;
            var neutral = dark ? Color.FromArgb(255,35,38,42) : Color.FromArgb(255,245,247,249);
            var ink = dark ? Color.FromArgb(255,243,246,252) : Color.FromArgb(255,28,34,43);
            var tint = Mix(neutral, page ?? neutral, .29);
            HistoryPopupSurface.Background = OpticalGlassAllowed()
                ? new AcrylicBrush { TintColor = tint, TintOpacity = .24, TintLuminosityOpacity = .66, FallbackColor = tint }
                : new SolidColorBrush(tint);
            var glow = Mix(ink, page ?? ink, dark ? .34 : .24);
            var quiet = Mix(ink, page ?? ink, .48);
            glow.A = dark ? (byte)132 : (byte)195;
            quiet.A = dark ? (byte)53 : (byte)94;
            HistoryPopupSurface.BorderBrush = Gradient(glow, quiet);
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
