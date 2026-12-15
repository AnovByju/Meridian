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
        var width = Math.Min(640, Math.Max(0, scroll.ActualWidth));
        // Profiles can reflow; legacy form groups remain scrollable rather than clipped.
        content.MinWidth = width;
        content.Width = pane == "Profiles" && width > 0 ? width : double.NaN;
    }

    internal (bool SharedInset, bool CategoriesReachable, bool? ProfilesStacked) ReadSettingsAlignment()
    {
        double Left(FrameworkElement element) =>
            element.TransformToVisual(SettingsRoot).TransformPoint(new Windows.Foundation.Point(0, 0)).X;
        var categories = SettingsCategoriesScroll;
        var sharedInset = SettingsHeader.ActualWidth > 0 && categories.ActualWidth > 0 &&
            Math.Abs(Left(SettingsHeader) - Left(categories)) < 1 &&
            Math.Abs(Left(SettingsHeader) - Left(SettingsContentScroll)) < 1;
        var reachable = categories.ViewportWidth > 0 &&
            categories.ViewportWidth + categories.ScrollableWidth + 1 >= PaneTabsPanel.ActualWidth;
        var profileLayout = PaneContentHost.Children.OfType<Grid>()
            .FirstOrDefault(grid => grid.Name == "SettingsProfileLayout");
        bool? stacked = profileLayout is { Children.Count: 2 } && profileLayout.ActualWidth > 0
            ? Grid.GetRow((FrameworkElement)profileLayout.Children[1]) == 1 && Grid.GetColumn((FrameworkElement)profileLayout.Children[1]) == 0
            : null;
        return (sharedInset, reachable, stacked);
    }
}
