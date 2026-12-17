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
        var viewport = scroll.ActualWidth;
        var inset = SettingsPaneSurface.Padding.Left + SettingsPaneSurface.Padding.Right;
        var width = Math.Min(content.MaxWidth, Math.Max(0, viewport - inset));
        // Profiles can reflow; legacy form groups remain scrollable rather than clipped.
        content.MinWidth = width;
        content.Width = width > 0 ? width : double.NaN;
        foreach (var element in SettingsPaneItems().OfType<FrameworkElement>())
            if (element.Tag is Action<double> adapt) adapt(width);
    }

    internal (int Fields, bool Aligned, string Detail) MeasureSettingsFormAlignment()
    {
        var count = 0;
        var aligned = true;
        var detail = new List<string>();
        double? commonInputWidth = null;
        double? commonInputStart = null;
        foreach (var row in SettingsPaneItems().OfType<Grid>())
        {
            if (row.Tag is not Action<double> || row.Children.Count != 2 ||
                row.Children[0] is not TextBlock label || row.Children[1] is not Control control)
                continue;
            var labelBounds = label.TransformToVisual(PaneContentHost).TransformBounds(
                new Windows.Foundation.Rect(0, 0, label.ActualWidth, label.ActualHeight));
            var inputBounds = control.TransformToVisual(PaneContentHost).TransformBounds(
                new Windows.Foundation.Rect(0, 0, control.ActualWidth, control.ActualHeight));
            var stacked = Grid.GetRow(control) == 1;
            // Compact action buttons share the field edge, not the text-box width.
            var isAction = control is Button;
            if (!isAction) commonInputWidth ??= inputBounds.Width;
            commonInputStart ??= inputBounds.X;
            aligned &= (string.IsNullOrEmpty(label.Text) || Math.Abs(labelBounds.X) <= 1) && inputBounds.Width > 0 &&
                inputBounds.Right <= PaneContentHost.ActualWidth + 1 &&
                (isAction || Math.Abs(inputBounds.Width - commonInputWidth!.Value) <= 1) &&
                Math.Abs(inputBounds.X - commonInputStart.Value) <= 1 &&
                (string.IsNullOrEmpty(label.Text) || (stacked ? Math.Abs(inputBounds.X - labelBounds.X) <= 1 && inputBounds.Y >= labelBounds.Bottom
                         : inputBounds.X >= labelBounds.Right &&
                           Math.Abs((inputBounds.Y + inputBounds.Height / 2) -
                                    (labelBounds.Y + labelBounds.Height / 2)) <= 1));
            detail.Add($"{count + 1}:{labelBounds.X:F0}>{inputBounds.X:F0}/{inputBounds.Width:F0}{(stacked ? "s" : "")}");
            count++;
        }
        return (count, aligned && count > 0, string.Join(",", detail));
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
        var rail = Left(SettingsCategoriesSurface);
        var pane = Left(SettingsContentScroll);
        var sharedInset = categories.ActualWidth > 0 && Math.Abs(rail - pane) < 3;
        var flowsFromHeader = Top(SettingsContentScroll) >= Top(SettingsCategoriesSurface) + SettingsCategoriesSurface.ActualHeight - 1;
        var reachable = flowsFromHeader && categories.ViewportWidth > 0 && categories.ViewportHeight > 0 &&
            categories.ViewportWidth + categories.ScrollableWidth + 2 >= PaneTabsPanel.ActualWidth;
        var profileLayout = PaneContentHost.Children.OfType<Grid>()
            .FirstOrDefault(grid => grid.Name == "SettingsProfileLayout");
        bool? stacked = profileLayout is { Children.Count: 2 } && profileLayout.ActualWidth > 0
            ? Grid.GetRow((FrameworkElement)profileLayout.Children[1]) == 1 && Grid.GetColumn((FrameworkElement)profileLayout.Children[1]) == 0
            : null;
        return (sharedInset, reachable, stacked);
    }
}
