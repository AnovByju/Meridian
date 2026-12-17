using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace Meridian.Shell;

public sealed partial class MainWindow
{
    private ToolbarLayout _toolbarLayout = ToolbarLayout.Default;
    private bool _toolbarEditorOpen;
    private Window? _toolbarEditorWindow;

    private void InitializeToolbarCustomization()
    {
        _toolbarLayout = ToolbarLayout.FromSettings(Store.GetSetting(ToolbarLayout.SettingsKey));
        ApplyToolbarCustomization();
        TitleBarGrid.SizeChanged += (_, _) => UpdateToolbarCustomizationVisibility();
        LeftToolbarItems.SizeChanged += (_, _) => UpdateTitleBarInsets();

        Closed += (_, _) => _toolbarEditorWindow?.Close();
    }

    // The editor remains accessible from Settings and the keyboard. Keep
    // native title-bar behavior and the tab/navigation buttons' own menus.
    internal bool ToolbarRightClickOmitsCustomizationForTest =>
        new FrameworkElement[] { LeftToolbarItems, RightActionsPill, DragRegionLeft, DragRegionRight }
            .All(target => target.ContextFlyout is null) &&
        new[] { BackButton, ForwardButton, NewTabButton }.All(button =>
            button.ContextFlyout is MenuFlyout menu && menu.Items
                .OfType<MenuFlyoutItem>().All(item => !item.Text.StartsWith("Customize Toolbar", StringComparison.Ordinal)));

    internal async Task CheckToolbarAndStartPagePreviewAsync()
    {
        var result = "FAIL: Start Page was not ready.";
        try
        {
            BrowserTab? page = null;
            for (var step = 0; step < 75; step++)
            {
                if (ActiveTab is { } active && IsOwnStartPageDocument(active.Engine.State.Uri) && !active.Engine.State.IsLoading)
                {
                    page = active;
                    break;
                }
                await Task.Delay(65);
            }
            if (page is null) return;
            var glass = await page.Engine.ExecuteScriptAsync("""
                (() => !document.body.classList.contains('has-wallpaper') &&
                    getComputedStyle(document.getElementById('bgLayer')).backgroundImage.includes('radial-gradient') &&
                    /blur/.test(getComputedStyle(document.querySelector('.privacy')).backdropFilter))()
                """) == "true";
            var cleanMenu = ToolbarRightClickOmitsCustomizationForTest;
            ShowToolbarCustomization();
            for (var step = 0; step < 48 && _toolbarEditorWindow is null; step++) await Task.Delay(25);
            var opened = _toolbarEditorWindow?.AppWindow.IsVisible == true && _toolbarEditorOpen;
            _toolbarEditorWindow?.Close();
            result = $"{(glass && cleanMenu && opened ? "PASS" : "FAIL")}: startGlass={glass}; menuOmitsCustomize={cleanMenu}; editor={opened}";
        }
        catch (Exception ex) { result = $"FAIL: {ex.GetType().Name}: {ex.Message}"; }
        finally { File.WriteAllText(Path.Combine(RequestedDataRoot ?? Store.RootDir, "toolbar-start-preview.txt"), result); }
    }

    internal void ShowToolbarCustomization()
    {
        if (_toolbarEditorWindow is { } existing)
        {
            existing.Activate();
            return;
        }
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
            // A separate utility window cannot be painted behind the page or
            // contend with a retiring native menu for the XAML root's dialog slot.
            var editor = new Window { Title = "Customize Toolbar" };
            var scroll = new ScrollViewer { Content = panel, Padding = new Thickness(20, 16, 20, 8),
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollMode = ScrollMode.Disabled };
            var cancel = new Button { Content = "Cancel" };
            var save = new Button { Content = "Save" };
            if (Application.Current.Resources.TryGetValue("AccentButtonStyle", out var accent) && accent is Style style)
                save.Style = style;
            var commands = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8,
                HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(20, 8, 20, 16) };
            commands.Children.Add(cancel);
            commands.Children.Add(save);
            var content = new Grid { RequestedTheme = RootGrid.RequestedTheme,
                Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(_isHighContrast
                    ? new Windows.UI.ViewManagement.UISettings().GetColorValue(Windows.UI.ViewManagement.UIColorType.Background)
                    : RootGrid.ActualTheme == ElementTheme.Dark
                        ? Windows.UI.Color.FromArgb(255, 34, 35, 39) : Windows.UI.Color.FromArgb(255, 247, 248, 250)) };
            content.RowDefinitions.Add(new RowDefinition());
            content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            content.Children.Add(scroll);
            Grid.SetRow(commands, 1);
            content.Children.Add(commands);
            var esc = new Microsoft.UI.Xaml.Input.KeyboardAccelerator { Key = Windows.System.VirtualKey.Escape };
            esc.Invoked += (_, args) => { args.Handled = true; editor.Close(); };
            content.KeyboardAccelerators.Add(esc);
            editor.Content = content;
            cancel.Click += (_, _) => editor.Close();
            save.Click += (_, _) =>
            {
                var hidden = toggles.Where(pair => pair.Value.IsChecked != true).Select(pair => pair.Key).ToArray();
                var mode = (download.SelectedItem as ComboBoxItem)?.Tag as string ?? "auto";
                SaveToolbarCustomization(new ToolbarLayout(draftOrder.ToArray(), hidden, mode));
                editor.Close();
            };
            editor.Closed += (_, _) => { _toolbarEditorWindow = null; _toolbarEditorOpen = false; };
            var owner = AppWindow;
            var scale = RootGrid.XamlRoot.RasterizationScale;
            var area = Microsoft.UI.Windowing.DisplayArea.GetFromWindowId(owner.Id, Microsoft.UI.Windowing.DisplayAreaFallback.Nearest).WorkArea;
            var width = Math.Min((int)(485 * scale), area.Width);
            var height = Math.Min((int)(565 * scale), area.Height);
            editor.AppWindow.MoveAndResize(new Windows.Graphics.RectInt32(
                Math.Clamp(owner.Position.X + (owner.Size.Width - width) / 2, area.X, area.X + area.Width - width),
                Math.Clamp(owner.Position.Y + (owner.Size.Height - height) / 2, area.Y, area.Y + area.Height - height),
                width, height));
            _toolbarEditorWindow = editor;
            editor.Activate();
        }
        catch (Exception ex)
        {
            _toolbarEditorWindow?.Close();
            _toolbarEditorWindow = null;
            _toolbarEditorOpen = false;
            Diagnostics.Log("WARN", $"Toolbar customization unavailable: {ex.GetType().Name}");
        }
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
        var sidebarVisible = !_sidebarTargetOpen && !SidebarExitIsAnimating && _toolbarLayout.Allows("sidebar", false) && (width <= 0 || width >= fixedWidth + sidebarWidth);
        var capacity = width <= 0 ? ToolbarLayout.OptionalActions.Length
            : Math.Clamp((int)((width - fixedWidth - (sidebarVisible ? sidebarWidth : 0)) / 36), 0, ToolbarLayout.OptionalActions.Length);
        SidebarPill.Visibility = sidebarVisible ? Visibility.Visible : Visibility.Collapsed;
        var shown = 0;
        var hasDownloads = _downloadsPopupOpen || Store.Downloads.Count > 0 || DownloadsPopupHasRecentFiles || Volatile.Read(ref _activeVaultTransfers) > 0;
        foreach (var id in _toolbarLayout.Order)
            OptionalToolbarButton(id).Visibility = !(IsTabOverviewOpen && id == "downloads") && _toolbarLayout.Allows(id, hasDownloads) && shown++ < capacity
                ? Visibility.Visible : Visibility.Collapsed;
    }

    internal bool VerifyToolbarHasNoDividersForTest()
    {
        var original = _toolbarLayout;
        try
        {
            _toolbarLayout = new ToolbarLayout(["downloads", "pip", "overview", "share"], ["pip"], "always");
            ApplyToolbarCustomization();
            var grouped = RightToolbarHasNoDividersForTest && ToolbarRightClickOmitsCustomizationForTest &&
                RightToolbarItems.Children.Count(child => child.Visibility == Visibility.Visible) >= 2;
            _toolbarLayout = new ToolbarLayout(["pip", "share", "overview", "downloads"], ["share", "pip", "overview"], "hidden");
            ApplyToolbarCustomization();
            return grouped && RightToolbarHasNoDividersForTest && NewTabButton.Visibility == Visibility.Visible;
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
