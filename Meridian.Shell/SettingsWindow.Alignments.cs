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

    internal (int Count, string Detail) MeasureSettingsCategoryViewport()
    {
        var scroll = SettingsCategoriesScroll;
        static FrameworkElement? FindPresenter(DependencyObject node)
        {
            if (node is FrameworkElement element && element.GetType().Name == "ScrollContentPresenter")
                return element;
            for (var i = 0; i < Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(node); i++)
                if (FindPresenter(Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(node, i)) is { } match)
                    return match;
            return null;
        }
        var viewport = FindPresenter(scroll) ?? scroll;
        var width = Math.Min(viewport.ActualWidth, scroll.ViewportWidth);
        var height = Math.Min(viewport.ActualHeight, scroll.ViewportHeight);
        var visible = 0;
        var bounds = new List<string>();
        foreach (var (button, _, _, _) in _settingsCategories)
        {
            if (button.Visibility != Visibility.Visible || button.ActualWidth <= 0 || button.ActualHeight <= 0)
                continue;
            var rectangle = button.TransformToVisual(viewport).TransformBounds(
                new Windows.Foundation.Rect(0, 0, button.ActualWidth, button.ActualHeight));
            var inside = rectangle.X >= -1 && rectangle.Y >= -1 &&
                rectangle.Right <= width + 1 && rectangle.Bottom <= height + 1;
            if (inside) visible++;
            bounds.Add($"{button.Tag}={rectangle.X:F0},{rectangle.Y:F0}–{rectangle.Right:F0},{rectangle.Bottom:F0}{(inside ? "*" : "")}");
        }
        return (visible, $"root={SettingsRoot.ActualWidth:F0}×{SettingsRoot.ActualHeight:F0}; viewport={width:F0}×{height:F0}; panel={PaneTabsPanel.ActualWidth:F0}×{PaneTabsPanel.ActualHeight:F0}; offset={scroll.HorizontalOffset:F0},{scroll.VerticalOffset:F0}; {string.Join(" ", bounds)}");
    }

    internal (bool SharedInset, bool CategoriesReachable, bool? ProfilesStacked) ReadSettingsAlignment()
    {
        double Left(FrameworkElement element) =>
            element.TransformToVisual(SettingsRoot).TransformPoint(new Windows.Foundation.Point(0, 0)).X;
        double Top(FrameworkElement element) =>
            element.TransformToVisual(SettingsRoot).TransformPoint(new Windows.Foundation.Point(0, 0)).Y;
        var categories = SettingsCategoriesScroll;
        var wide = _settingsRailVisible == true;
        var header = Left(SettingsHeader);
        var rail = Left(SettingsCategoriesSurface);
        var pane = Left(SettingsContentScroll);
        var sharedInset = SettingsHeader.ActualWidth > 0 && categories.ActualWidth > 0 &&
            Math.Abs(header - rail) < 1 &&
            (wide ? Math.Abs(pane - rail - SettingsCategoriesSurface.ActualWidth - 12) < 1
                  : Math.Abs(header - pane) < 1);
        var headerBottom = Top(SettingsHeader) + SettingsHeader.ActualHeight;
        var railTop = Top(SettingsCategoriesSurface);
        var paneTop = Top(SettingsContentScroll);
        var expectedRailTop = headerBottom + SettingsHeader.Margin.Bottom;
        // Scroll extent alone can be correct even when a misplaced rail is rendered far below the header.
        var flowsFromHeader = Math.Abs(railTop - expectedRailTop) < 2 &&
            (wide ? Math.Abs(paneTop - railTop) < 1
                  : Math.Abs(paneTop - railTop - SettingsCategoriesSurface.ActualHeight -
                             SettingsContentScroll.Margin.Top) < 2);
        var reachable = flowsFromHeader && categories.ViewportWidth > 0 && categories.ViewportHeight > 0 &&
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
