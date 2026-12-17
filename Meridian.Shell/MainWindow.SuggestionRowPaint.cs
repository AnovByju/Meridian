using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.System;
using Windows.UI;
using Windows.UI.ViewManagement;

namespace Meridian.Shell;

public sealed partial class MainWindow
{
    private void OnAddressSuggestionRowLoaded(object sender, RoutedEventArgs args)
    {
        if (sender is not Grid body) return;
        for (DependencyObject? parent = body; parent is not null; parent = VisualTreeHelper.GetParent(parent))
        {
            if (parent is ListViewItem row && body.DataContext is AddressSuggestion suggestion)
            {
                var index = _liveAddressResults.IndexOf(suggestion);
                ApplyCompactSearchRow(row, suggestion, index >= 0 && index == _searchSelection);
                body.AddHandler(UIElement.PointerMovedEvent,
                    new Microsoft.UI.Xaml.Input.PointerEventHandler(OnSearchSuggestionPointerEntered), true);
                body.Unloaded -= OnAddressSuggestionRowUnloaded;
                body.Unloaded += OnAddressSuggestionRowUnloaded;
                return;
            }
        }
    }

    private void OnAddressSuggestionRowUnloaded(object sender, RoutedEventArgs args)
    {
        if (sender is UIElement body)
            body.RemoveHandler(UIElement.PointerMovedEvent,
                new Microsoft.UI.Xaml.Input.PointerEventHandler(OnSearchSuggestionPointerEntered));
    }

    private static IEnumerable<DependencyObject> SearchRowDescendants(DependencyObject root)
    {
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            yield return child;
            foreach (var nested in SearchRowDescendants(child)) yield return nested;
        }
    }

    private static void ApplySearchRowContent(ListViewItem item, double scale, bool selected)
    {
        var body = SearchRowDescendants(item).OfType<Grid>().FirstOrDefault(e => e.Name == "AddressSuggestionRow");
        if (body is null) return;
        var height = Math.Ceiling(ContextMenuAppearance.SuggestionRowHeight * scale);
        if (body.Height != height) body.Height = height;
        var pill = body.Children.OfType<Border>().FirstOrDefault(e => e.Name == "AddressSuggestionSelection");
        if (pill is null) return;
        var visible = selected ? Visibility.Visible : Visibility.Collapsed;
        if (pill.Visibility == visible && pill.Background is not null) return;
        pill.Visibility = visible;
        var settings = new AccessibilitySettings();
        Brush? ink = null;
        if (selected)
        {
            var system = new UISettings();
            pill.Background = settings.HighContrast
                ? new SolidColorBrush(system.UIElementColor(UIElementType.Highlight))
                : ContextMenuAppearance.CreateHighlight();
            ink = new SolidColorBrush(settings.HighContrast
                ? system.UIElementColor(UIElementType.HighlightText) : Microsoft.UI.Colors.White);
        }
        foreach (var element in SearchRowDescendants(body))
        {
            if (element is TextBlock text)
            {
                if (ink is null) text.ClearValue(TextBlock.ForegroundProperty);
                else text.Foreground = ink;
            }
            if (element is FontIcon icon)
            {
                if (ink is null) icon.ClearValue(IconElement.ForegroundProperty);
                else icon.Foreground = ink;
            }
        }
    }

    internal async Task<(bool Dark, bool Light, bool Heading, string Detail)> VerifySearchRowPaintAsync()
    {
        const string query = "db-";
        string[] phrases = ["db-9 connector", "audio db-level", "db-25 cable", "database db-browser"];
        var original = RootGrid.RequestedTheme;
        var checks = new List<string>();
        List<bool> themes = [];
        bool headingIsNeutral = true;
        try
        {
            foreach (var theme in new[] { ElementTheme.Dark, ElementTheme.Light })
            {
                RootGrid.RequestedTheme = theme;
                await Task.Delay(130);
                FocusAddressBarForTest();
                AddressBar.Text = query;
                PublishAddressResults(AddressBar, phrases.Select((text, index) =>
                    new AddressSuggestion(AddressKind.WebSearch, text, "", "Google suggestion", "\uE721", text)
                    { SectionHeading = index == 0 ? "Google Suggestions" : null, MatchQuery = query }).ToArray(),
                    openWhenResults: true);
                for (var i = 0; i < 30 && (!AddressMenuIsAligned || SearchSuggestionList?.ContainerFromIndex(2) is not ListViewItem); i++)
                {
                    ObserveOpticalPopup();
                    await Task.Delay(45);
                }
                SelectSearchRow(0, scroll: false, fromPointer: true);
                ClearAddressHeadingHover();
                bool clearedPointer = _searchSelection == -1;
                SelectSearchRow(1, scroll: false);
                ClearAddressHeadingHover();
                headingIsNeutral &= clearedPointer && _searchSelection == 1;
                await Task.Delay(80);
                var list = SearchSuggestionList;
                int rendered = 0;
                for (int index = 0; index < phrases.Length; index++)
                {
                    if (list?.ContainerFromIndex(index) is not ListViewItem item) continue;
                    var tree = SearchRowDescendants(item).OfType<FrameworkElement>().ToList();
                    var body = tree.OfType<Grid>().FirstOrDefault(e => e.Name == "AddressSuggestionRow");
                    var presenter = tree.OfType<Microsoft.UI.Xaml.Controls.Primitives.ListViewItemPresenter>()
                        .FirstOrDefault(e => e.Name == "AddressSuggestionPresenter");
                    var heading = tree.OfType<Border>().FirstOrDefault(e => e.Name == "AddressSuggestionHeading");
                    static bool Clear(Brush? brush) => brush is SolidColorBrush color && color.Color.A == 0;
                    if (index == 0)
                        headingIsNeutral &= heading is { Visibility: Visibility.Visible } && Clear(heading.Background) &&
                            presenter is not null && Clear(presenter.PointerOverBackground) && Clear(presenter.SelectedPointerOverBackground) &&
                            Clear(presenter.SelectedBackground) && Clear(presenter.PressedBackground);
                    var title = tree.OfType<TextBlock>().FirstOrDefault(e => e.Name == "AddressSuggestionTitle");
                    var icon = tree.OfType<FontIcon>().FirstOrDefault(e => e.Name == "AddressSuggestionGlyph");
                    var pill = tree.OfType<Border>().FirstOrDefault(e => e.Name == "AddressSuggestionSelection");
                    if (body is null || title is null || icon is null || pill is null) continue;
                    var actual = string.Concat(title.Inlines.OfType<Run>().Select(r => r.Text));
                    var labelRect = title.TransformToVisual(item).TransformBounds(new Rect(0, 0, title.ActualWidth, title.ActualHeight));
                    var iconRect = icon.TransformToVisual(item).TransformBounds(new Rect(0, 0, icon.ActualWidth, icon.ActualHeight));
                    bool Fits(Rect rect) => rect.Width > 1 && rect.Height > 1 && rect.Top >= -.5 && rect.Bottom <= item.ActualHeight + .5;
                    var correctPill = index == 1 ? pill.Visibility == Visibility.Visible &&
                        pill.ActualHeight > 1 && pill.ActualHeight < body.ActualHeight : pill.Visibility == Visibility.Collapsed;
                    if (actual == phrases[index] && title.Inlines.OfType<Run>().Any(r => r.Text == query && r.FontWeight.Weight == 700) &&
                        icon.Visibility == Visibility.Visible && Fits(labelRect) && Fits(iconRect) && correctPill &&
                        Math.Abs(body.Height - body.ActualHeight) < 1)
                        rendered++;
                    else
                        checks.Add($"{theme} row {index}: content={body.ActualHeight:F0}/{body.Height:F0} item={item.ActualHeight:F0} title={labelRect.Top:F0}..{labelRect.Bottom:F0} icon={iconRect.Top:F0}..{iconRect.Bottom:F0} pill={correctPill} text={actual == phrases[index]}");
                }
                checks.Add($"{theme}: {rendered}/{phrases.Length} visible");
                themes.Add(rendered == phrases.Length);
                DismissSearchSuggestions(restoreText: false);
                ExitAddressEditingForTest();
                await Task.Delay(140);
            }
            return (themes[0], themes[1], headingIsNeutral, string.Join("; ", checks));
        }
        finally
        {
            DismissSearchSuggestions(restoreText: false);
            ExitAddressEditingForTest();
            RootGrid.RequestedTheme = original;
        }
    }
}
