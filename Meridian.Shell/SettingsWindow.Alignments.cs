using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Meridian.Shell;

public sealed partial class SettingsWindow
{
    private void OnSettingsContentSizeChanged(object sender, SizeChangedEventArgs e) =>
        AlignSettingsContent(_activePane);

    private void AlignSettingsContent(string pane)
    {
        if (PaneContentHost is not { } content || SettingsContentScroll is not { } scroll) return;
        var width = Math.Min(672, Math.Max(0, scroll.ActualWidth - 36));
        // Profiles can reflow; legacy form groups remain scrollable rather than clipped.
        content.MinWidth = width;
        content.Width = width > 0 ? width : double.NaN;
        foreach (var element in SettingsPaneItems().OfType<FrameworkElement>())
            if (element.Tag is Action<double> adapt) adapt(Math.Max(0, width - 28));
    }

    internal (bool SharedInset, bool CategoriesReachable, bool? ProfilesStacked) ReadSettingsAlignment()
    {
        double Left(FrameworkElement element) =>
            element.TransformToVisual(SettingsRoot).TransformPoint(new Windows.Foundation.Point(0, 0)).X;
        var categories = SettingsCategoriesScroll;
        var wide = _settingsRailVisible == true;
        var header = Left(SettingsHeader);
        var rail = Left(SettingsCategoriesSurface);
        var pane = Left(SettingsContentScroll);
        var sharedInset = SettingsHeader.ActualWidth > 0 && categories.ActualWidth > 0 &&
            Math.Abs(header - rail) < 1 &&
            (wide ? Math.Abs(pane - rail - SettingsCategoriesSurface.ActualWidth - 12) < 1
                  : Math.Abs(header - pane) < 1);
        var reachable = categories.ViewportWidth > 0 && categories.ViewportHeight > 0 &&
            (wide ? categories.ViewportHeight + categories.ScrollableHeight + 2 >= PaneTabsPanel.ActualHeight
                  : categories.ViewportWidth + categories.ScrollableWidth + 2 >= PaneTabsPanel.ActualWidth);
        var profileLayout = PaneContentHost.Children.OfType<Grid>()
            .FirstOrDefault(grid => grid.Name == "SettingsProfileLayout");
        bool? stacked = profileLayout is { Children.Count: 2 } && profileLayout.ActualWidth > 0
            ? Grid.GetRow((FrameworkElement)profileLayout.Children[1]) == 1 && Grid.GetColumn((FrameworkElement)profileLayout.Children[1]) == 0
            : null;
        return (sharedInset, reachable, stacked);
    }
}
