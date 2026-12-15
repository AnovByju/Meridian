using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;

namespace Meridian.Shell;

public sealed partial class MainWindow
{
    private ToolbarLayout _toolbarLayout = ToolbarLayout.Default;
    private bool _toolbarEditorOpen;
    private readonly List<Border> _toolbarDividers = [];

    private void InitializeToolbarCustomization()
    {
        _toolbarLayout = ToolbarLayout.FromSettings(Store.GetSetting(ToolbarLayout.SettingsKey));
        ApplyToolbarCustomization();
        TitleBarGrid.SizeChanged += (_, _) => UpdateToolbarCustomizationVisibility();
        LeftToolbarItems.SizeChanged += (_, _) => UpdateTitleBarInsets();

        // The address editor keeps its own editing menu. Both button groups
        // and the native drag areas provide the toolbar customization entry.
        foreach (var target in new FrameworkElement[] { LeftToolbarItems, RightActionsPill })
            target.ContextFlyout = CreateToolbarContextMenu();

        RegisterToolbarCaptionMenu();
    }

    private MenuFlyout CreateToolbarContextMenu()
    {
        var menu = new MenuFlyout();
        var item = new MenuFlyoutItem { Text = "Customize Toolbar…" };
        item.Click += OnCustomizeToolbarClick;
        menu.Items.Add(item);
        return menu;
    }

    private const uint ToolbarCaptionRightButtonUp = 0x00A5;
    private const nuint ToolbarCaptionHit = 2;
    private const nuint ToolbarCaptionSubclassId = 0x4D54424D;
    private ToolbarCaptionProc? _toolbarCaptionProc;

    private void RegisterToolbarCaptionMenu()
    {
        try
        {
            var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
            if (hwnd == 0) return;
            _toolbarCaptionProc = OnToolbarCaptionMessage;
            if (!InstallToolbarCaptionProc(hwnd, _toolbarCaptionProc, ToolbarCaptionSubclassId, 0))
            {
                _toolbarCaptionProc = null;
                return;
            }
            Closed += (_, _) =>
            {
                if (_toolbarCaptionProc is { } callback)
                    UninstallToolbarCaptionProc(hwnd, callback, ToolbarCaptionSubclassId);
            };
        }
        catch (Exception ex) { Diagnostics.Log("INFO", $"Toolbar caption menu unavailable: {ex.GetType().Name}"); }
    }

    private nint OnToolbarCaptionMessage(nint hwnd, uint message, nuint code, nint coordinates, nuint id, nuint data)
    {
        if (message == ToolbarCaptionRightButtonUp && code == ToolbarCaptionHit)
        {
            try
            {
                var raw = coordinates.ToInt64();
                var client = new ToolbarScreenPoint { X = unchecked((short)raw), Y = unchecked((short)(raw >> 16)) };
                if (TitleBarGrid.Visibility == Visibility.Visible &&
                    RootGrid.XamlRoot is { RasterizationScale: > 0 } root && ToolbarScreenToClient(hwnd, ref client))
                {
                    var point = new Windows.Foundation.Point(client.X / root.RasterizationScale, client.Y / root.RasterizationScale);
                    bool Contains(FrameworkElement target)
                    {
                        var rect = target.TransformToVisual(RootGrid).TransformBounds(
                            new Windows.Foundation.Rect(0, 0, target.ActualWidth, target.ActualHeight));
                        return rect.Width > 0 && rect.Height > 0 && point.X >= rect.Left && point.X < rect.Right &&
                            point.Y >= rect.Top && point.Y < rect.Bottom;
                    }

                    if ((Contains(DragRegionLeft) || Contains(DragRegionRight)) && !Contains(AddressFieldBorder) &&
                        RootGrid.DispatcherQueue.TryEnqueue(() =>
                        {
                            try { CreateToolbarContextMenu().ShowAt(RootGrid, new FlyoutShowOptions { Position = point }); }
                            catch (Exception ex) { Diagnostics.Log("INFO", $"Toolbar menu unavailable: {ex.GetType().Name}"); }
                        }))
                        return 0;
                }
            }
            catch (Exception ex) { Diagnostics.Log("INFO", $"Toolbar caption hit test unavailable: {ex.GetType().Name}"); }
        }
        return ContinueToolbarCaptionProc(hwnd, message, code, coordinates);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ToolbarScreenPoint { public int X, Y; }
    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate nint ToolbarCaptionProc(nint hwnd, uint message, nuint code, nint coordinates, nuint id, nuint data);
    [DllImport("comctl32.dll", EntryPoint = "SetWindowSubclass")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool InstallToolbarCaptionProc(nint hwnd, ToolbarCaptionProc callback, nuint id, nuint data);
    [DllImport("comctl32.dll", EntryPoint = "RemoveWindowSubclass")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UninstallToolbarCaptionProc(nint hwnd, ToolbarCaptionProc callback, nuint id);
    [DllImport("comctl32.dll", EntryPoint = "DefSubclassProc")]
    private static extern nint ContinueToolbarCaptionProc(nint hwnd, uint message, nuint code, nint coordinates);
    [DllImport("user32.dll", EntryPoint = "ScreenToClient")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ToolbarScreenToClient(nint hwnd, ref ToolbarScreenPoint point);

    internal bool ToolbarRightClickOffersCustomizationForTest =>
        _toolbarCaptionProc is not null &&
        LeftToolbarItems.ContextFlyout is MenuFlyout { Items.Count: 1 } leading &&
        RightActionsPill.ContextFlyout is MenuFlyout { Items.Count: 1 } trailing &&
        leading.Items[0] is MenuFlyoutItem { Text: "Customize Toolbar…" } &&
        trailing.Items[0] is MenuFlyoutItem { Text: "Customize Toolbar…" };

    private void OnCustomizeToolbarClick(object sender, RoutedEventArgs e)
    {
        DownloadsFlyout.Hide();
        ShowToolbarCustomization();
    }

    internal async void ShowToolbarCustomization()
    {
        if (_toolbarEditorOpen || RootGrid.XamlRoot is null) return;
        _toolbarEditorOpen = true;
        try
        {
            var draftOrder = _toolbarLayout.Order.ToList();
            var draftHidden = _toolbarLayout.Hidden.ToHashSet(StringComparer.Ordinal);
            var order = new ListView { Header = "Order of optional actions", SelectionMode = ListViewSelectionMode.Single, MaxHeight = 156 };
            AutomationProperties.SetName(order, "Order of optional toolbar actions");
            var up = new Button { Content = "Move up" };
            var down = new Button { Content = "Move down" };
            var reset = new Button { Content = "Reset defaults" };
            var download = new ComboBox { Header = "Downloads", HorizontalAlignment = HorizontalAlignment.Stretch };
            download.Items.Add(new ComboBoxItem { Content = "When needed", Tag = "auto" });
            download.Items.Add(new ComboBoxItem { Content = "Always show", Tag = "always" });
            download.Items.Add(new ComboBoxItem { Content = "Hidden", Tag = "hidden" });

            var toggles = new Dictionary<string, CheckBox>();
            var togglePanel = new StackPanel { Spacing = 2 };
            foreach (var id in ToolbarLayout.Toggleable)
            {
                var box = new CheckBox { Content = ToolbarActionName(id) };
                toggles[id] = box;
                togglePanel.Children.Add(box);
            }

            void RefreshOrder(int index)
            {
                order.ItemsSource = draftOrder.Select(ToolbarActionName).ToArray();
                order.SelectedIndex = Math.Clamp(index, 0, draftOrder.Count - 1);
            }
            void SyncDraft(ToolbarLayout source)
            {
                draftOrder = source.Order.ToList();
                draftHidden = source.Hidden.ToHashSet(StringComparer.Ordinal);
                foreach (var (id, box) in toggles) box.IsChecked = !draftHidden.Contains(id);
                download.SelectedIndex = source.DownloadsMode switch { "always" => 1, "hidden" => 2, _ => 0 };
                RefreshOrder(0);
            }
            void Move(int delta)
            {
                var first = order.SelectedIndex;
                var second = first + delta;
                if (first < 0 || second < 0 || second >= draftOrder.Count) return;
                (draftOrder[first], draftOrder[second]) = (draftOrder[second], draftOrder[first]);
                RefreshOrder(second);
            }
            order.SelectionChanged += (_, _) =>
            {
                up.IsEnabled = order.SelectedIndex > 0;
                down.IsEnabled = order.SelectedIndex >= 0 && order.SelectedIndex < draftOrder.Count - 1;
            };
            up.Click += (_, _) => Move(-1);
            down.Click += (_, _) => Move(1);
            reset.Click += (_, _) => SyncDraft(ToolbarLayout.Default);
            SyncDraft(_toolbarLayout);

            var reorder = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            reorder.Children.Add(up);
            reorder.Children.Add(down);
            var panel = new StackPanel { Spacing = 10 };
            panel.Children.Add(new TextBlock
            {
                Text = "Choose which buttons appear in this profile. Back, Forward, the address bar, and New Tab stay available.",
                TextWrapping = TextWrapping.Wrap
            });
            panel.Children.Add(togglePanel);
            panel.Children.Add(download);
            panel.Children.Add(order);
            panel.Children.Add(reorder);
            panel.Children.Add(reset);
            var dialog = new ContentDialog
            {
                Title = "Customize Toolbar", XamlRoot = RootGrid.XamlRoot, PrimaryButtonText = "Save",
                CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Primary,
                Content = new ScrollViewer
                {
                    Content = panel, MaxHeight = 520, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                    HorizontalScrollMode = ScrollMode.Disabled
                }
            };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
            var hidden = toggles.Where(pair => pair.Value.IsChecked != true).Select(pair => pair.Key).ToArray();
            var downloadsMode = (download.SelectedItem as ComboBoxItem)?.Tag as string ?? "auto";
            SaveToolbarCustomization(new ToolbarLayout(draftOrder.ToArray(), hidden, downloadsMode));
        }
        catch (Exception ex) { Diagnostics.Log("WARN", $"Toolbar customization unavailable: {ex.GetType().Name}"); }
        finally { _toolbarEditorOpen = false; }
    }

    private static string ToolbarActionName(string id) => id switch
    {
        "sidebar" => "Sidebar",
        "downloads" => "Downloads",
        "share" => "Share",
        "overview" => "Tab Overview",
        "pip" => "Picture-in-Picture",
        _ => id
    };

    private Button OptionalToolbarButton(string id) => id switch
    {
        "downloads" => DownloadsButton,
        "share" => ShareButton,
        "overview" => TabOverviewButton,
        "pip" => PictureInPictureButton,
        _ => throw new ArgumentOutOfRangeException(nameof(id))
    };

    private void SaveToolbarCustomization(ToolbarLayout layout)
    {
        _toolbarLayout = layout.Normalized();
        if (!Store.SafeMode) Store.SetSetting(ToolbarLayout.SettingsKey, _toolbarLayout.ToSettings());
        ApplyToolbarCustomization();
    }

    private void ApplyToolbarCustomization()
    {
        foreach (var divider in _toolbarDividers) RightToolbarItems.Children.Remove(divider);
        var desired = new List<FrameworkElement>();
        foreach (var id in _toolbarLayout.Order)
            desired.Add(id == "overview" ? ToolbarTabGroup : OptionalToolbarButton(id));
        for (var index = 0; index < desired.Count; index++)
        {
            var control = desired[index];
            var current = RightToolbarItems.Children.IndexOf(control);
            if (current == index) continue;
            if (current >= 0) RightToolbarItems.Children.RemoveAt(current);
            RightToolbarItems.Children.Insert(index, control);
        }
        for (var index = 1; index < desired.Count; index++)
        {
            while (_toolbarDividers.Count < index)
            {
                var divider = new Border
                {
                    Width = 1, Height = 18, VerticalAlignment = VerticalAlignment.Center,
                    Opacity = .25, IsHitTestVisible = false, Visibility = Visibility.Collapsed
                };
                divider.SetBinding(Border.BackgroundProperty, new Microsoft.UI.Xaml.Data.Binding
                {
                    Source = NewTabOverviewDivider, Path = new PropertyPath(nameof(Border.Background))
                });
                _toolbarDividers.Add(divider);
            }
            RightToolbarItems.Children.Insert(index * 2 - 1, _toolbarDividers[index - 1]);
        }
        UpdateToolbarCustomizationVisibility();
    }

    private void UpdateToolbarCustomizationVisibility()
    {
        // The address field moves to its own row on small windows. On exceptionally
        // narrow windows trim optional buttons from the end, without changing settings.
        var width = TitleBarGrid.ActualWidth;
        var rasterization = TitleBarGrid.XamlRoot?.RasterizationScale ?? 1;
        var caption = UseSafariWindowButtons ? 80
            : Math.Max(0, AppWindow.TitleBar.LeftInset + AppWindow.TitleBar.RightInset) / Math.Max(1, rasterization);
        var fixedWidth = caption + Math.Max(86, NavPill.ActualWidth) + NewTabButton.Width + 42;
        const double sidebarWidth = 49;
        var sidebarVisible = _toolbarLayout.Allows("sidebar", false) && (width <= 0 || width >= fixedWidth + sidebarWidth);
        var capacity = width <= 0 ? ToolbarLayout.OptionalActions.Length
            : Math.Clamp((int)((width - fixedWidth - (sidebarVisible ? sidebarWidth : 0)) / 39), 0, ToolbarLayout.OptionalActions.Length);
        SidebarPill.Visibility = sidebarVisible ? Visibility.Visible : Visibility.Collapsed;
        var shown = 0;
        var hasDownloads = Store.Downloads.Count > 0;
        foreach (var id in _toolbarLayout.Order)
            OptionalToolbarButton(id).Visibility = _toolbarLayout.Allows(id, hasDownloads) && shown++ < capacity
                ? Visibility.Visible : Visibility.Collapsed;
        var leftActionVisible = false;
        Border? pendingDivider = null;
        foreach (var child in RightToolbarItems.Children)
        {
            if (child is Border border)
            {
                pendingDivider = border;
                continue;
            }
            var visible = child.Visibility == Visibility.Visible;
            if (pendingDivider is not null)
                pendingDivider.Visibility = visible && leftActionVisible ? Visibility.Visible : Visibility.Collapsed;
            pendingDivider = null;
            leftActionVisible |= visible;
        }
        NewTabOverviewDivider.Visibility = TabOverviewButton.Visibility;
        NewTabButton.CornerRadius = TabOverviewButton.Visibility == Visibility.Visible
            ? new CornerRadius(15, 0, 0, 15) : new CornerRadius(17);
    }

    internal bool VerifyToolbarDividersForTest()
    {
        var original = _toolbarLayout;
        try
        {
            _toolbarLayout = new ToolbarLayout(["downloads", "pip", "overview", "share"], ["pip"], "always");
            ApplyToolbarCustomization();
            var originalCount = RightToolbarItems.Children.Count(child => child is not Border && child.Visibility == Visibility.Visible);
            var visible = _toolbarDividers.Where(divider => divider.Visibility == Visibility.Visible).ToArray();
            var grouped = NewTabOverviewDivider.Visibility == TabOverviewButton.Visibility &&
                originalCount >= 2 && visible.Length == originalCount - 1 &&
                visible.All(divider => !divider.IsHitTestVisible && divider.Width == 1 && divider.Background is not null) &&
                DownloadsCustomizeToolbarButton.IsEnabled;
            _toolbarLayout = new ToolbarLayout(["pip", "share", "overview", "downloads"], ["share", "pip", "overview"], "hidden");
            ApplyToolbarCustomization();
            return grouped && _toolbarDividers.All(divider => divider.Visibility == Visibility.Collapsed) &&
                NewTabOverviewDivider.Visibility == Visibility.Collapsed;
        }
        finally
        {
            _toolbarLayout = original;
            ApplyToolbarCustomization();
        }
    }

    internal (bool Model, bool Applied, bool Reset, bool Persisted) VerifyToolbarCustomizationForTest()
    {
        var original = _toolbarLayout;
        var source = new ToolbarLayout(["pip", "bad", "pip", "share"], ["share", "back", "sidebar"], "always");
        var normalized = ToolbarLayout.FromSettings(source.ToSettings());
        var model = normalized.Order.SequenceEqual(new[] { "pip", "share", "downloads", "overview" }) &&
            normalized.Hidden.SequenceEqual(new[] { "share", "sidebar" }) && normalized.Allows("downloads", false) &&
            !ToolbarLayout.Default.Allows("downloads", false) && ToolbarLayout.Default.Allows("downloads", true) &&
            ToolbarLayout.FromSettings("{invalid").Order.SequenceEqual(ToolbarLayout.Default.Order);
        try
        {
            SaveToolbarCustomization(normalized);
            var applied = ReferenceEquals(RightToolbarItems.Children[0], PictureInPictureButton) &&
                PictureInPictureButton.Visibility == Visibility.Visible && SidebarPill.Visibility == Visibility.Collapsed &&
                ShareButton.Visibility == Visibility.Collapsed && NewTabButton.Visibility == Visibility.Visible &&
                BackButton.Visibility == Visibility.Visible;
            var reloaded = new LocalDataStore(Store.RootDir);
            var persisted = ToolbarLayout.FromSettings(reloaded.GetSetting(ToolbarLayout.SettingsKey));
            var saved = persisted.Order.SequenceEqual(normalized.Order) && persisted.Hidden.SequenceEqual(normalized.Hidden) &&
                persisted.DownloadsMode == normalized.DownloadsMode;
            SaveToolbarCustomization(ToolbarLayout.Default);
            var reset = PictureInPictureButton.Visibility == Visibility.Collapsed &&
                SidebarPill.Visibility == Visibility.Visible &&
                ReferenceEquals(RightToolbarItems.Children[0], DownloadsButton);
            return (model, applied, reset, saved);
        }
        finally { SaveToolbarCustomization(original); }
    }
}
