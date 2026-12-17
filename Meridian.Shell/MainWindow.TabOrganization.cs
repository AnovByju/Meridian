using System.Numerics;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace Meridian.Shell;

public sealed partial class MainWindow
{
    private const double VerticalTabRailWidth = 258;
    private const string VerticalTabSetting = "vertical_tabs";
    private bool _tabOrganizationInitialized;
    private bool _sidebarDocked;
    private double SidebarDockInset => _sidebarDocked ? SidebarPanel.Width + 11 : 0;
    private bool _appliedVerticalTabs;
    private int _horizontalTabChildIndex;
    private bool _tabOrganizationDialogOpen;

    internal void SetVerticalTabs(bool enabled)
    {
        if (Store.GetBoolSetting(VerticalTabSetting, false) != enabled)
            Store.SetSetting(VerticalTabSetting, enabled ? "1" : "0");
        if (enabled && !IsSidebarVisible && RootGrid.ActualWidth >= 560)
            ToggleSidebar();
        ApplyTabOrganization();
    }

    private void OnTabOrganizationLoaded(object sender, RoutedEventArgs e)
    {
        if (!_tabOrganizationInitialized)
        {
            _tabOrganizationInitialized = true;
            _horizontalTabChildIndex = RootGrid.Children.IndexOf(TabStripContainer);
            SidebarTabQuickList.ItemsSource = Tabs;
            RootGrid.SizeChanged += (_, _) => ApplyTabOrganization();
            SidebarPanel.SizeChanged += (_, _) => UpdateSidebarTabHeight();
            SidebarPanel.RegisterPropertyChangedCallback(UIElement.VisibilityProperty, (_, _) => ApplyTabOrganization());
        }
        ApplyTabOrganization();
    }

    internal void RestoreOrganizationAfterWindowSession()
    {
        ApplyTabOrganization();
        UpdateTabWidths();
    }

    private void OnToggleVerticalTabsClick(object sender, RoutedEventArgs e) =>
        SetVerticalTabs(!Store.GetBoolSetting(VerticalTabSetting, false));

    internal async Task<bool> VerifyVerticalTabsSettingsForTestAsync()
    {
        if (!IsTestRun || RootGrid.ActualWidth < 560 || Tabs.Count < 2) return false;
        var original = Store.GetBoolSetting(VerticalTabSetting, false);
        var wasVisible = IsSidebarVisible;
        var selected = ActiveTab;
        var settings = OpenSettingsWindow();
        try
        {
            SetVerticalTabs(false);
            if (!IsSidebarVisible) ToggleSidebar();
            settings.SelectPane("Tabs");
            if (settings.FindVerticalTabsCheckBoxForTest() is not { IsChecked: false } check) return false;
            var peer = new Microsoft.UI.Xaml.Automation.Peers.CheckBoxAutomationPeer(check);
            if (peer.GetPattern(Microsoft.UI.Xaml.Automation.Peers.PatternInterface.Toggle) is not
                Microsoft.UI.Xaml.Automation.Provider.IToggleProvider toggle) return false;
            toggle.Toggle();
            for (var i = 0; i < 20 && !_appliedVerticalTabs; i++) await Task.Delay(25);
            var shown = _appliedVerticalTabs && check.IsChecked == true &&
                ReferenceEquals(SidebarTabsHost.Child, TabStripContainer) && ReferenceEquals(ActiveTab, selected) &&
                SidebarPanel.FindName("SidebarVerticalTabsButton") is null;
            toggle.Toggle();
            for (var i = 0; i < 20 && _appliedVerticalTabs; i++) await Task.Delay(25);
            return shown && !_appliedVerticalTabs && check.IsChecked == false &&
                IsSidebarVisible && ReferenceEquals(ActiveTab, selected);
        }
        finally
        {
            settings.Close();
            SetVerticalTabs(original);
            if (wasVisible != IsSidebarVisible) ToggleSidebar();
        }
    }

    private void ApplyTabOrganization()
    {
        if (!_tabOrganizationInitialized) return;
        ApplySidebarFrame();

        // The existing sidebar owns vertical tabs. Closing it exposes the horizontal fallback.
        var vertical = Store.GetBoolSetting(VerticalTabSetting, false) &&
            SidebarLayoutOpen && RootGrid.ActualWidth >= 560;
        if (_appliedVerticalTabs == vertical) return;
        _appliedVerticalTabs = vertical;

        var panelResource = vertical ? "VerticalTabItemsPanel" : "HorizontalTabItemsPanel";
        TabStrip.ItemsPanel = (ItemsPanelTemplate)TabStrip.Resources[panelResource];
        if (vertical)
        {
            RootGrid.Children.Remove(TabStripContainer);
            SidebarTabsHost.Child = TabStripContainer;
        }
        else
        {
            SidebarTabsHost.Child = null;
            RootGrid.Children.Insert(_horizontalTabChildIndex, TabStripContainer);
        }
        TabStripContainer.Height = vertical ? double.NaN : 38;
        TabStripContainer.Margin = vertical ? new Thickness(0) : new Thickness(12 + SidebarDockInset, 2, 12, 4);
        TabStripContainer.Padding = vertical ? new Thickness(1, 2, 1, 2) : new Thickness(3, 2, 3, 2);
        TabStrip.Height = vertical ? double.NaN : 34;
        RefreshTabPalette();
        UpdateSidebarTabHeight();
        ScrollViewer.SetHorizontalScrollMode(TabStrip, vertical ? ScrollMode.Disabled : ScrollMode.Auto);
        ScrollViewer.SetHorizontalScrollBarVisibility(TabStrip,
            vertical ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Hidden);
        ScrollViewer.SetVerticalScrollMode(TabStrip, vertical ? ScrollMode.Auto : ScrollMode.Disabled);
        ScrollViewer.SetVerticalScrollBarVisibility(TabStrip,
            vertical ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled);
        UpdateTabStripVisibility();
        UpdateTabWidths();
    }

    private void ApplySidebarFrame()
    {
        var dock = SidebarLayoutOpen && RootGrid.ActualWidth >= 1000 && UseSafariWindowButtons && !_isFullScreen;
        if (dock == _sidebarDocked) return;
        _sidebarDocked = dock;
        Grid.SetRow(SidebarPanel, dock ? 0 : 1);
        Grid.SetRowSpan(SidebarPanel, dock ? 5 : 4);
        SidebarPanel.Margin = dock ? new Thickness(9, 7, 0, 9) : new Thickness(12, 7, 0, 12);
        SidebarBody.Padding = dock ? new Thickness(10, 43, 10, 17) : new Thickness(10, 9, 10, 17);
        TrafficLightsOverlay.Margin = new Thickness(dock ? SidebarPanel.Margin.Left + 12 : 12, 0, 0, 0);
        foreach (var button in new[] { SidebarNewTabButton, SidebarCloseButton })
        {
            if (dock)
            {
                SidebarHeaderRow.Children.Remove(button);
                SidebarDockHeader.Children.Add(button);
            }
            else
            {
                SidebarDockHeader.Children.Remove(button);
                SidebarHeaderRow.Children.Add(button);
            }
        }
        UpdateDockHeaderInteractivity();
        Canvas.SetZIndex(TitleBarGrid, dock ? 3 : 0); // Keep the lights and drag strip over the sidebar's glass.
        if (!_appliedVerticalTabs) TabStripContainer.Margin = new Thickness(12 + SidebarDockInset, 2, 12, 4);
        FindBar.Margin = new Thickness(SidebarDockInset, 0, 0, 0);
        TabOverviewInputShield.Margin = new Thickness(SidebarDockInset, 0, 0, 0);
        TabOverviewOverlay.Margin = new Thickness(SidebarDockInset + 8, 3, 8, 0);
        UpdateVerticalTabViewport(TabStripContainer.Visibility);
        UpdateTitleBarInsets();
    }

    private void UpdateDockHeaderInteractivity()
    {
        var visible = _sidebarDocked && _sidebarTargetOpen;
        SidebarDockHeader.IsHitTestVisible = visible;
        SidebarDockHeader.Visibility = _sidebarDocked ? Visibility.Visible : Visibility.Collapsed;
        SidebarDockHeader.Opacity = visible || (_sidebarDocked && _sidebarExitKeepsLayout) ? 1 : 0;
    }

    private void OnSidebarQuickRowEntered(object sender, PointerRoutedEventArgs e)
    {
        if (e.Pointer.PointerDeviceType.ToString() == "Mouse" && sender is FrameworkElement row)
            SetSidebarQuickRowGlow(row, hovered: true);
    }

    private void OnSidebarQuickRowExited(object sender, PointerRoutedEventArgs e)
    {
        if (sender is FrameworkElement row) SetSidebarQuickRowGlow(row, hovered: false);
    }

    private void OnSidebarQuickRowUnloaded(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement row) SetSidebarQuickRowGlow(row, hovered: false, animate: false);
    }

    private void SetSidebarQuickRowGlow(FrameworkElement row, bool hovered, bool animate = true)
    {
        if (row.FindName("SidebarQuickRowGlow") is not FrameworkElement glow) return;
        try
        {
            // Only the light behind the row moves. Text, favicon and hit target stay still.
            var visual = ElementCompositionPreview.GetElementVisual(glow);
            var opacity = hovered && row.DataContext is not BrowserTab { IsSelected: true } ? 1f : 0f;
            if (row.FindName("SidebarQuickRowTitle") is TextBlock title)
            {
                if (opacity > 0 && !_isHighContrast) title.Foreground = new SolidColorBrush(Microsoft.UI.Colors.White);
                else if (opacity > 0) title.Foreground = new SolidColorBrush(new Windows.UI.ViewManagement.UISettings()
                    .UIElementColor(Windows.UI.ViewManagement.UIElementType.HighlightText));
                else title.ClearValue(TextBlock.ForegroundProperty);
            }
            if (!animate || !MotionTokens.ShouldAnimate(Store))
            {
                visual.StopAnimation("Opacity");
                visual.StopAnimation("Scale");
                visual.Opacity = opacity;
                visual.Scale = Vector3.One;
                return;
            }

            visual.CenterPoint = new Vector3((float)glow.ActualWidth / 2, (float)glow.ActualHeight / 2, 0);
            var compositor = visual.Compositor;
            var ease = MotionTokens.ChromeEase(compositor);
            var fade = compositor.CreateScalarKeyFrameAnimation();
            fade.Duration = MotionTokens.Fast;
            fade.StopBehavior = AnimationStopBehavior.SetToFinalValue;
            fade.InsertExpressionKeyFrame(0, "this.StartingValue");
            fade.InsertKeyFrame(1, opacity, ease);
            var grow = compositor.CreateVector3KeyFrameAnimation();
            grow.Duration = MotionTokens.Fast;
            grow.StopBehavior = AnimationStopBehavior.SetToFinalValue;
            grow.InsertKeyFrame(0, hovered ? new Vector3(.975f, .91f, 1) : Vector3.One);
            grow.InsertKeyFrame(1, hovered ? Vector3.One : new Vector3(.985f, .95f, 1), ease);
            visual.StartAnimation("Scale", grow);
            visual.StartAnimation("Opacity", fade);
        }
        catch { /* This is visual-only; native hover remains available. */ }
    }

    private void OnSidebarQuickTabClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is not BrowserTab tab || !Tabs.Contains(tab)) return;
        var previous = ActiveTab;
        var changed = !ReferenceEquals(previous, tab);
        SelectTab(tab);
        if (changed && previous is not null) PresentTabPageSwipe(previous, tab);
        if (changed && MotionTokens.ShouldAnimate(Store) &&
            SidebarTabQuickList.ContainerFromItem(tab) is DependencyObject container &&
            FindSidebarRowSelection(container) is { } wash)
            MotionTokens.RevealChromeOpacity(wash, 0.55f, MotionTokens.Fast);
    }

    private static FrameworkElement? FindSidebarRowSelection(DependencyObject parent)
    {
        if (parent is FrameworkElement { Name: "SidebarQuickRowSelection" } found) return found;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
            if (FindSidebarRowSelection(VisualTreeHelper.GetChild(parent, i)) is { } nested)
                return nested;
        return null;
    }

    private void UpdateSidebarTabHeight()
    {
        // Bound the list so the existing Library and Bookmarks retain their own scroll space.
        SidebarTabsHost.MaxHeight = Math.Max(38, SidebarPanel.ActualHeight * 0.42);
        SidebarTabQuickList.MaxHeight = SidebarTabsHost.MaxHeight;
    }

    private void UpdateVerticalTabViewport(Visibility tabsVisibility)
    {
        var inSidebar = _appliedVerticalTabs && tabsVisibility == Visibility.Visible;
        SidebarTabsSection.Visibility = inSidebar ? Visibility.Visible : Visibility.Collapsed;
        SidebarTabQuickList.Visibility = inSidebar ? Visibility.Collapsed : Visibility.Visible;
        UpdateStartPageSidebarWallpaper();
    }

    internal async Task<bool> VerifyReferenceSidebarForTestAsync()
    {
        var wasVisible = IsSidebarVisible;
        try
        {
            if (!wasVisible) SetSidebarOpenWithMotion(true, animate: false);
            await Task.Delay(100);
            var expectsDock = RootGrid.ActualWidth >= 1000 && UseSafariWindowButtons;
            return SidebarPanel.FindName("SidebarTabsCaption") is null &&
                ReferenceEquals(SidebarTabQuickList.ItemsSource, Tabs) &&
                SidebarNewTabButton.IsEnabled && SidebarDownloadsButton.IsEnabled &&
                (!expectsDock || Grid.GetRow(SidebarPanel) == 0 &&
                    (StartPageWallpaperUsesFullViewport
                        ? WebViewHost.Margin.Left == 0
                        : WebViewHost.Margin.Left >= SidebarPanel.Width) &&
                    SidebarDockHeader.Children.Contains(SidebarNewTabButton) && SidebarDockHeader.Children.Contains(SidebarCloseButton) &&
                    SidebarDockHeader.Visibility == Visibility.Visible && TrafficLightsOverlay.Margin.Left > 12 &&
                    SidebarDockInset - SidebarPanel.Width - SidebarPanel.Margin.Left <= 2);
        }
        finally { if (!wasVisible) SetSidebarOpenWithMotion(false, animate: false); }
    }

    private async void OnEditTabGroupClick(object sender, RoutedEventArgs e)
    {
        if (_tabOrganizationDialogOpen || sender is not FrameworkElement { Tag: BrowserTab tab } ||
            !Tabs.Contains(tab) || RootGrid.XamlRoot is null)
            return;

        _tabOrganizationDialogOpen = true;
        try
        {
            var available = Tabs.Select(t => t.TabGroupName)
                .Where(name => name.Length != 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Order(StringComparer.OrdinalIgnoreCase);
            var groups = new ComboBox
            {
                Header = "Group",
                HorizontalAlignment = HorizontalAlignment.Stretch
            };
            groups.Items.Add(new ComboBoxItem { Content = "No group", Tag = "" });
            groups.SelectedIndex = 0;
            foreach (var group in available)
            {
                var item = new ComboBoxItem { Content = group, Tag = group };
                groups.Items.Add(item);
                if (string.Equals(group, tab.TabGroupName, StringComparison.OrdinalIgnoreCase))
                    groups.SelectedItem = item;
            }

            var nameBox = new TextBox
            {
                Header = "Or create a group",
                PlaceholderText = "Group name",
                MaxLength = 48
            };
            var fields = new StackPanel { Spacing = 12 };
            fields.Children.Add(groups);
            fields.Children.Add(nameBox);
            var dialog = new ContentDialog
            {
                Title = "Tab Group",
                Content = fields,
                PrimaryButtonText = "Save",
                CloseButtonText = "Cancel",
                DefaultButton = ContentDialogButton.Primary,
                XamlRoot = RootGrid.XamlRoot
            };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary || !Tabs.Contains(tab))
                return;

            var entered = BrowserTab.NormalizeTabGroupName(nameBox.Text);
            var target = entered.Length != 0 ? entered : (groups.SelectedItem as ComboBoxItem)?.Tag as string ?? "";
            AssignTabGroup(tab, target);
        }
        catch (Exception ex)
        {
            Diagnostics.Log("INFO", $"Tab group dialog unavailable: {ex.GetType().Name}");
        }
        finally { _tabOrganizationDialogOpen = false; }
    }

    private async void OnRenameTabGroupClick(object sender, RoutedEventArgs e)
    {
        if (_tabOrganizationDialogOpen || sender is not FrameworkElement { Tag: BrowserTab anchor } ||
            anchor.TabGroupName.Length == 0 || !Tabs.Contains(anchor) || RootGrid.XamlRoot is null)
            return;

        var existing = anchor.TabGroupName;
        _tabOrganizationDialogOpen = true;
        try
        {
            var input = new TextBox { Text = existing, MaxLength = 48, PlaceholderText = "Group name" };
            var dialog = new ContentDialog
            {
                Title = "Rename Tab Group",
                Content = input,
                PrimaryButtonText = "Rename",
                CloseButtonText = "Cancel",
                DefaultButton = ContentDialogButton.Primary,
                XamlRoot = RootGrid.XamlRoot
            };
            dialog.PrimaryButtonClick += (_, args) => args.Cancel = BrowserTab.NormalizeTabGroupName(input.Text).Length == 0;
            if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
            var requested = BrowserTab.NormalizeTabGroupName(input.Text);
            var matching = Tabs.FirstOrDefault(t => !string.Equals(t.TabGroupName, existing, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(t.TabGroupName, requested, StringComparison.OrdinalIgnoreCase));
            foreach (var tab in Tabs.Where(t => string.Equals(t.TabGroupName, existing, StringComparison.OrdinalIgnoreCase)))
                tab.TabGroupName = matching?.TabGroupName ?? requested;
            SaveCurrentSession();
        }
        catch (Exception ex)
        {
            Diagnostics.Log("INFO", $"Rename tab group dialog unavailable: {ex.GetType().Name}");
        }
        finally { _tabOrganizationDialogOpen = false; }
    }

    private void AssignTabGroup(BrowserTab tab, string name)
    {
        name = BrowserTab.NormalizeTabGroupName(name);
        if (!Tabs.Contains(tab) || string.Equals(tab.TabGroupName, name, StringComparison.Ordinal)) return;
        var matching = name.Length == 0 ? null : Tabs.LastOrDefault(t =>
            !ReferenceEquals(tab, t) && t.IsPinned == tab.IsPinned &&
            string.Equals(t.TabGroupName, name, StringComparison.OrdinalIgnoreCase));
        tab.TabGroupName = matching?.TabGroupName ?? name;

        if (matching is not null)
        {
            var from = Tabs.IndexOf(tab);
            var after = Tabs.IndexOf(matching) + (from > Tabs.IndexOf(matching) ? 1 : 0);
            ReorderTab(from, after);
        }
        SaveCurrentSession();
    }

    internal bool VerifyTabOrganizationForTest()
    {
        if (!IsTestRun || Tabs.Count < 2) return false;
        var selection = ActiveTab;
        var order = Tabs.ToArray();
        var names = order.Select(tab => tab.TabGroupName).ToArray();
        var original = Store.GetBoolSetting(VerticalTabSetting, false);
        var wasSidebarVisible = IsSidebarVisible;
        try
        {
            AssignTabGroup(order[0], "Work");
            AssignTabGroup(order[1], "work");
            var grouped = order[0].TabGroupName == "Work" && order[1].TabGroupName == "Work";
            SetVerticalTabs(true);
            var wide = RootGrid.ActualWidth >= 560;
            var vertical = !wide || (_appliedVerticalTabs && IsSidebarVisible &&
                ReferenceEquals(SidebarTabsHost.Child, TabStripContainer) &&
                SidebarTabsSection.Visibility == Visibility.Visible && WebViewHost.Margin.Left >= SidebarPanel.Width &&
                Tabs.All(tab => tab.TabTitleAlignment == HorizontalAlignment.Stretch &&
                    tab.TabTitleInset.Left == 12 && tab.TabCloseColumn == 3));
            if (IsSidebarVisible) ToggleSidebar();
            var fallback = !_appliedVerticalTabs && RootGrid.Children.Contains(TabStripContainer) &&
                SidebarTabsHost.Child is null && SidebarTabsSection.Visibility == Visibility.Collapsed &&
                WebViewHost.Margin.Left == 0 && Store.GetBoolSetting(VerticalTabSetting, false);
            if (wide) ToggleSidebar();
            var reopened = !wide || ReferenceEquals(SidebarTabsHost.Child, TabStripContainer);
            SetVerticalTabs(false);
            return grouped && vertical && fallback && reopened && !_appliedVerticalTabs &&
                Grid.GetRow(TabStripContainer) == 1 && ReferenceEquals(selection, ActiveTab);
        }
        finally
        {
            for (var i = 0; i < order.Length; i++) order[i].TabGroupName = names[i];
            for (var i = 0; i < order.Length; i++)
            {
                var current = Tabs.IndexOf(order[i]);
                if (current >= 0 && current != i) ReorderTab(current, i);
            }
            SetVerticalTabs(original);
            if (wasSidebarVisible != IsSidebarVisible) ToggleSidebar();
            if (selection is not null && Tabs.Contains(selection)) SelectTab(selection);
        }
    }
}

internal sealed partial class BrowserTab
{
    private string _tabGroupName = "";
    private bool _verticalTabPresentation;
    public string TabGroupName
    {
        get => _tabGroupName;
        set
        {
            value = NormalizeTabGroupName(value);
            if (value == _tabGroupName) return;
            _tabGroupName = value;
            Changed(nameof(TabGroupName));
            Changed(nameof(TabGroupMarkerVisibility));
            Changed(nameof(TabGroupMarkerBrush));
            Changed(nameof(TabGroupMenuText));
            Changed(nameof(HasTabGroup));
        }
    }

    internal bool VerticalTabPresentation
    {
        set
        {
            if (_verticalTabPresentation == value) return;
            _verticalTabPresentation = value;
            Changed(nameof(TitleVisibility));
            Changed(nameof(TabTitleAlignment));
            Changed(nameof(TabTitleInset));
            Changed(nameof(TabCloseColumn));
            Changed(nameof(TabCloseInset));
            Changed(nameof(VerticalHighlightVisibility));
            Changed(nameof(TabStripTextBrush));
        }
    }

    public HorizontalAlignment TabTitleAlignment => _verticalTabPresentation ? HorizontalAlignment.Stretch : HorizontalAlignment.Center;
    public Thickness TabTitleInset => _verticalTabPresentation ? new Thickness(12, 0, 4, 0) : new Thickness(4, 0, 4, 0);
    public int TabCloseColumn => _verticalTabPresentation ? 3 : 0;
    public Thickness TabCloseInset => _verticalTabPresentation ? new Thickness(0, 0, 6, 0) : new Thickness(8, 0, 0, 0);
    public Visibility VerticalHighlightVisibility => _verticalTabPresentation && (IsSelected || IsHovered)
        ? Visibility.Visible : Visibility.Collapsed;

    public bool HasTabGroup => TabGroupName.Length != 0;
    public string TabGroupMenuText => HasTabGroup ? $"Tab Group: {TabGroupName}…" : "Tab Group…";
    public Visibility TabGroupMarkerVisibility => HasTabGroup ? Visibility.Visible : Visibility.Collapsed;
    public Brush TabGroupMarkerBrush
    {
        get
        {
            uint hash = 2166136261;
            foreach (var ch in TabGroupName) hash = unchecked((hash ^ char.ToUpperInvariant(ch)) * 16777619);
            var rgb = (hash % 5) switch
            {
                0 => (0x61, 0xA8, 0xF8), 1 => (0xA4, 0x83, 0xE8), 2 => (0x47, 0xB8, 0x9C),
                3 => (0xE1, 0x90, 0x55), _ => (0xD4, 0x7E, 0xA8)
            };
            return new SolidColorBrush(Color.FromArgb(255, (byte)rgb.Item1, (byte)rgb.Item2, (byte)rgb.Item3));
        }
    }

    internal static string NormalizeTabGroupName(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "";
        // Avoid interpreting labels as paths or commands; keep them short and single-line.
        var trimmed = value.Trim();
        if (trimmed.Length > 48) trimmed = trimmed[..48].TrimEnd();
        return string.Concat(trimmed.Where(ch => !char.IsControl(ch)));
    }
}
