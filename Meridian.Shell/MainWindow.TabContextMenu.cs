using System.Runtime.CompilerServices;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.System;

namespace Meridian.Shell;

public sealed partial class MainWindow
{
    private sealed class TabContextPopup(Flyout flyout, Border panel, StackPanel rows)
    {
        public Flyout Flyout { get; } = flyout;
        public Border Panel { get; } = panel;
        public StackPanel Rows { get; } = rows;
        public bool Opening { get; set; }
        public bool OpenQueued { get; set; }
    }

    private readonly ConditionalWeakTable<FrameworkElement, TabContextPopup> _tabContextMenus = new();
    private readonly ConditionalWeakTable<ListViewItem, object> _tabContextKeyboardHosts = new();
    private TabContextPopup? _activeTabContextMenu;

    private void OnTabContextTargetLoaded(object sender, RoutedEventArgs args)
    {
        if (sender is not FrameworkElement target) return;
        if (target is Border { Name: "TabSpotTarget", Child: FrameworkElement face })
        {
            MotionTokens.AttachChromeSurfaceFeedback(target, face, Store);
            AttachTabHoverPreview(target);
        }
        if (!_tabContextMenus.TryGetValue(target, out _))
        {
            var rows = new StackPanel();
            var scroll = new ScrollViewer
            {
                Content = rows, MaxHeight = 430, HorizontalScrollMode = ScrollMode.Disabled,
                VerticalScrollMode = ScrollMode.Enabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto
            };
            var panel = new Border
            {
                Child = scroll, Padding = new Thickness(4), CornerRadius = new CornerRadius(12),
                BorderThickness = new Thickness(1), MinWidth = 176
            };
            AutomationProperties.SetName(panel, "Tab actions");
            MotionTokens.AttachWindowButtonFeedback(panel, Store);
            var flyout = new Flyout
            {
                Content = panel, FlyoutPresenterStyle = DownloadsFlyout.FlyoutPresenterStyle,
                AreOpenCloseAnimationsEnabled = false, ShouldConstrainToRootBounds = true
            };
            var popup = new TabContextPopup(flyout, panel, rows);
            _tabContextMenus.Add(target, popup);
            // No ContextFlyout property: there must be one opening path, not
            // both explicit opening and WinUI's implicit right-click menu.
            target.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler(OnTabContextPointerReleased), true);
            target.AddHandler(UIElement.RightTappedEvent, new RightTappedEventHandler(OnTabContextRightTapped), true);
            target.ContextRequested += OnTabContextRequested;
            target.Unloaded += (_, _) => { if (flyout.IsOpen) flyout.Hide(); };
            panel.PreviewKeyDown += (_, e) => OnTabContextMenuKey(popup, e);
            flyout.Opened += (_, _) =>
            {
                popup.Opening = false;
                _ = SetOpticalGlassAsync(panel, () => flyout.IsOpen && ReferenceEquals(_activeTabContextMenu, popup));
                _ = panel.DispatcherQueue.TryEnqueue(() =>
                {
                    if (flyout.IsOpen)
                        rows.Children.OfType<Button>().FirstOrDefault(item => item.IsEnabled)?.Focus(FocusState.Programmatic);
                });
            };
            flyout.Closed += (_, _) =>
            {
                popup.Opening = false;
                if (ReferenceEquals(_activeTabContextMenu, popup)) _activeTabContextMenu = null;
            };
        }

        // The tab list item, rather than its nested Border/Grid, normally owns
        // the keyboard focus. Bind once even when ListView recycles containers.
        for (DependencyObject? p = target; p is not null; p = VisualTreeHelper.GetParent(p))
        {
            if (p is not ListViewItem item) continue;
            if (!_tabContextKeyboardHosts.TryGetValue(item, out _))
            {
                _tabContextKeyboardHosts.Add(item, new object());
                item.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler(OnTabContextKeyboardRequested), true);
            }
            break;
        }
    }

    private void OnTabContextPointerReleased(object sender, PointerRoutedEventArgs args)
    {
        if (sender is not FrameworkElement hitRoot ||
            args.GetCurrentPoint(hitRoot).Properties.PointerUpdateKind != PointerUpdateKind.RightButtonReleased)
            return;
        var target = RouteTabContextTarget(hitRoot, args.OriginalSource as DependencyObject);
        if (QueueTabContextMenu(target, args.GetCurrentPoint(target).Position)) args.Handled = true;
    }

    private void OnTabContextRightTapped(object sender, RightTappedRoutedEventArgs args)
    {
        if (sender is not FrameworkElement hitRoot) return;
        var target = RouteTabContextTarget(hitRoot, args.OriginalSource as DependencyObject);
        if (QueueTabContextMenu(target, args.GetPosition(target))) args.Handled = true;
    }

    private void OnTabContextRequested(UIElement sender, ContextRequestedEventArgs args)
    {
        if (sender is not FrameworkElement hitRoot) return;
        var target = RouteTabContextTarget(hitRoot, args.OriginalSource as DependencyObject);
        if (!args.TryGetPosition(target, out var position))
            position = new Point(target.ActualWidth / 2, target.ActualHeight / 2);
        if (QueueTabContextMenu(target, position)) args.Handled = true;
    }

    private FrameworkElement RouteTabContextTarget(FrameworkElement hitRoot, DependencyObject? source)
    {
        if (!ReferenceEquals(hitRoot, TabStripContainer)) return hitRoot;
        // Parent-level routing covers hits on close/audio controls and the
        // ListView chrome. Blank strip space deliberately targets the active tab.
        for (var node = source; node is not null && !ReferenceEquals(node, hitRoot);
            node = VisualTreeHelper.GetParent(node))
        {
            if (node is FrameworkElement hit && _tabContextMenus.TryGetValue(hit, out _) &&
                ResolveTabContextTarget(hit) is not null) return hit;
            if (node is ListViewItem item &&
                SearchRowDescendants(item).OfType<FrameworkElement>().FirstOrDefault(candidate =>
                    _tabContextMenus.TryGetValue(candidate, out _) && ResolveTabContextTarget(candidate) is not null) is { } target)
                return target;
        }
        return hitRoot;
    }

    private bool QueueTabContextMenu(FrameworkElement target, Point position)
    {
        if (ResolveTabContextTarget(target) is not { } expected || !_tabContextMenus.TryGetValue(target, out var popup))
            return false;
        if (popup.OpenQueued || popup.Opening || popup.Flyout.IsOpen) return true;
        popup.OpenQueued = true;
        // Right releases, RightTapped and ContextRequested may represent one
        // touchpad gesture. Coalesce those and preserve the target at hit time.
        _ = DispatcherQueue.TryEnqueue(() =>
        {
            popup.OpenQueued = false;
            if (target.IsLoaded && ReferenceEquals(expected, ResolveTabContextTarget(target)))
                ShowTabContextMenu(target, popup, position);
        });
        return true;
    }

    private void OnTabContextKeyboardRequested(object sender, KeyRoutedEventArgs args)
    {
        if (sender is not ListViewItem item ||
            (args.Key != VirtualKey.Application && !(args.Key == VirtualKey.F10 &&
                Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift)
                    .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down))))
            return;
        var target = SearchRowDescendants(item).OfType<FrameworkElement>()
            .FirstOrDefault(element => _tabContextMenus.TryGetValue(element, out _));
        if (target is null || !_tabContextMenus.TryGetValue(target, out var popup)) return;
        args.Handled = true;
        ShowTabContextMenu(target, popup, new Point(target.ActualWidth / 2, target.ActualHeight / 2));
    }

    private void ShowTabContextMenu(FrameworkElement target, TabContextPopup popup, Point position)
    {
        if (popup.Opening || popup.Flyout.IsOpen || ResolveTabContextTarget(target) is not { } tab) return;
        DismissTabHoverPreview();
        if (_activeTabContextMenu is { } open && !ReferenceEquals(open, popup) && open.Flyout.IsOpen)
            open.Flyout.Hide();
        PopulateTabContextMenu(tab, popup);
        ApplyPopupRustGlass(popup.Panel, AddressMenuTheme, _isHighContrast, bevel: false, strongerBackdrop: true);
        popup.Opening = true;
        _activeTabContextMenu = popup;
        try
        {
            popup.Flyout.ShowAt(target, new FlyoutShowOptions
            {
                Position = position,
                Placement = FlyoutPlacementMode.BottomEdgeAlignedLeft,
                ShowMode = FlyoutShowMode.Standard
            });
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            popup.Opening = false;
            if (ReferenceEquals(_activeTabContextMenu, popup)) _activeTabContextMenu = null;
        }
    }

    private static void OnTabContextMenuKey(TabContextPopup popup, KeyRoutedEventArgs args)
    {
        if (args.Key == VirtualKey.Escape)
        {
            args.Handled = true;
            popup.Flyout.Hide();
            return;
        }
        if (args.Key is not (VirtualKey.Down or VirtualKey.Up or VirtualKey.Home or VirtualKey.End)) return;
        var rows = popup.Rows.Children.OfType<Button>().Where(row => row.IsEnabled).ToArray();
        if (rows.Length == 0) return;
        var focused = FocusManager.GetFocusedElement(popup.Panel.XamlRoot);
        var current = Array.FindIndex(rows, row => ReferenceEquals(focused, row));
        var next = args.Key switch
        {
            VirtualKey.Home => 0,
            VirtualKey.End => rows.Length - 1,
            VirtualKey.Down => (current + 1) % rows.Length,
            _ => current <= 0 ? rows.Length - 1 : current - 1
        };
        args.Handled = true;
        rows[next].Focus(FocusState.Keyboard);
    }

    private BrowserTab? ResolveTabContextTarget(FrameworkElement target) =>
        (ReferenceEquals(target, TabStripContainer) ? ActiveTab : target.DataContext as BrowserTab ?? target.Tag as BrowserTab)
            is { } tab && Tabs.Contains(tab) ? tab : null;

    private void PopulateTabContextMenu(BrowserTab tab, TabContextPopup popup)
    {
        var invoked = false;
        popup.Rows.Children.Clear();
        var canSave = GetSavableTabUri(tab) is not null;
        Add("Add to Favorites", OnAddTabToFavoritesClick, canSave, "favorite");
        Add("Add to Reading List", OnAddTabToReadingListClick, canSave, "readinglist");
        Divider();
        Add("Duplicate", OnTabDuplicateClick, icon: "copy");
        Add(tab.PinMenuText, OnTabPinClick, icon: "pin");
        Add(tab.MuteMenuText, OnTabMuteClick);
        Add("Picture-in-Picture", OnPictureInPictureClick);
        Divider();
        Add(tab.TabGroupMenuText, OnEditTabGroupClick);
        Add("Rename Tab Group...", OnRenameTabGroupClick, tab.HasTabGroup);
        Add("Toggle Vertical Tabs", OnToggleVerticalTabsClick);
        Divider();
        Add("Close Other Tabs", OnTabCloseOthersClick, icon: "close");
        Add("Move to New Window", OnTabMoveToNewWindowClick, icon: "openlinkinnewwindow");

        void Add(string title, RoutedEventHandler handler, bool enabled = true, string? icon = null)
        {
            var item = new Button
            {
                Tag = tab, IsEnabled = enabled,
                HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left,
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                BorderThickness = new Thickness(0)
            };
            AutomationProperties.SetName(item, title);
            var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7, IsHitTestVisible = false };
            var glyph = icon is null ? null : ContextMenuAppearance.CreateCommandIcon(icon);
            content.Children.Add((FrameworkElement?)glyph ?? new Border { Width = 12 });
            content.Children.Add(new TextBlock { Text = title, VerticalAlignment = VerticalAlignment.Center });
            item.Content = content;
            ContextMenuAppearance.ApplyButtonRow(item);

            item.Click += (_, _) =>
            {
                if (invoked || !item.IsEnabled || !Tabs.Contains(tab)) return;
                invoked = true;
                popup.Flyout.Hide();
                _ = DispatcherQueue.TryEnqueue(() =>
                {
                    if (Tabs.Contains(tab)) handler(item, new RoutedEventArgs());
                });
            };
            popup.Rows.Children.Add(item);
        }

        void Divider() => popup.Rows.Children.Add(new Border
        {
            Height = 1, Margin = new Thickness(7, 2, 7, 2), IsHitTestVisible = false,
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(72, 128, 128, 128))
        });
    }
}
