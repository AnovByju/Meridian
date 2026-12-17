using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Text;

namespace Meridian.Shell;

public sealed partial class SettingsWindow
{
    private string? _profileSelection;
    private bool _showProfileExtensions;
    private bool _showArchivedProfiles;
    private int _profilePaneVersion;
    private readonly TextBlock _profileError = new() { TextWrapping = TextWrapping.Wrap };

    private static readonly (string Key, string Label)[] ProfileSymbols =
        [("person", "Person"), ("research", "Search"), ("work", "Briefcase"),
         ("star", "Star"), ("book", "Book"), ("globe", "Globe")];
    private static readonly (string Key, string Label)[] ProfileColors =
        [("blue", "Blue"), ("purple", "Purple"), ("green", "Green"),
         ("orange", "Orange"), ("pink", "Pink"), ("gray", "Gray")];

    private void BuildProfilesPane()
    {
        AddHeading("Profiles");
        var version = ++_profilePaneVersion;
        List<BrowserProfile> all;
        try { all = MainWindow.Profiles.Read(); }
        catch (Exception ex)
        {
            PaneContentHost.Children.Add(new TextBlock { Text = $"Could not read the profile list. {ex.Message}", TextWrapping = TextWrapping.Wrap });
            return;
        }
        var visible = all.Where(p => _showArchivedProfiles || !p.Archived).ToList();
        var profile = visible.FirstOrDefault(p => p.Id == (_profileSelection ?? _main.ProfileId)) ?? visible[0];
        _profileSelection = profile.Id;


        var layout = new Grid { Name = "SettingsProfileLayout", ColumnSpacing = 12, RowSpacing = 12, HorizontalAlignment = HorizontalAlignment.Stretch };
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(164) });
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        PaneContentHost.Children.Add(layout);

        var sidebar = new Grid { MinHeight = 320 };
        sidebar.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        sidebar.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        sidebar.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var profileListCard = ProfileCard(sidebar);
        layout.Children.Add(profileListCard);

        var list = new ListView { MaxHeight = 265, Padding = new Thickness(4), SelectedIndex = -1 };
        AutomationProperties.SetName(list, "Browser profiles");
        foreach (var entry in visible)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            row.Children.Add(new FontIcon { Glyph = MainWindow.ProfileGlyph(entry.Symbol), FontSize = 15,
                Foreground = new SolidColorBrush(MainWindow.ProfileColor(entry.Color)) });
            row.Children.Add(new TextBlock { Text = entry.Name + (entry.IsDefault ? " (Default)" : entry.Archived ? " (Archived)" : ""),
                MaxWidth = 116, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center });
            list.Items.Add(new ListViewItem { Content = row, Tag = entry.Id });
        }
        list.SelectedIndex = visible.FindIndex(p => p.Id == profile.Id);
        list.SelectionChanged += (_, _) =>
        {
            if (list.SelectedItem is ListViewItem { Tag: string id } && id != _profileSelection)
            { _profileSelection = id; RenderPane("Profiles"); }
        };
        sidebar.Children.Add(list);

        var tools = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5, Margin = new Thickness(5, 4, 5, 2) };
        Grid.SetRow(tools, 1);
        sidebar.Children.Add(tools);
        var add = ProfileAction("+", "Add profile", () =>
        {
            try { _profileSelection = MainWindow.Profiles.Create().Id; RenderPane("Profiles"); }
            catch (Exception ex) { ShowProfileError(ex); }
        });
        tools.Children.Add(add);
        var remove = new Button { Content = profile.Archived ? "Restore" : "−", IsEnabled = !profile.IsDefault };
        AutomationProperties.SetName(remove, profile.Archived ? "Restore profile" : "Archive profile");
        remove.Click += async (_, _) =>
        {
            try
            {
                if (!profile.Archived)
                {
                    if (MainWindow.FindProfileWindow(profile.Id) is not null)
                        throw new InvalidOperationException("Close this profile’s browser window before archiving it.");
                    var confirmation = new ContentDialog
                    {
                        XamlRoot = SettingsRoot.XamlRoot, Title = $"Archive {profile.Name}?",
                        Content = "The profile will be hidden, but its history, cookies, favorites, and settings will stay on this PC.",
                        PrimaryButtonText = "Archive", CloseButtonText = "Keep profile", DefaultButton = ContentDialogButton.Close
                    };
                    if (await confirmation.ShowAsync() != ContentDialogResult.Primary) return;
                }
                MainWindow.Profiles.Update(profile with { Archived = !profile.Archived });
                RenderPane("Profiles");
            }
            catch (Exception ex) { ShowProfileError(ex); }
        };
        tools.Children.Add(remove);
        if (all.Any(p => p.Archived))
        {
            var show = new CheckBox { Content = "Show archived", IsChecked = _showArchivedProfiles, Margin = new Thickness(6, 0, 0, 4) };
            show.Click += (_, _) => { _showArchivedProfiles = show.IsChecked == true; RenderPane("Profiles"); };
            Grid.SetRow(show, 2);
            sidebar.Children.Add(show);
        }

        var details = new StackPanel { Padding = new Thickness(12), Spacing = 10 };
        var card = ProfileCard(details);
        Grid.SetColumn(card, 1);
        layout.Children.Add(card);
        void ArrangeProfileCards(double width)
        {
            // The symbol row needs a real 225 DIP; stack the cards if it would be clipped.
            var stacked = width > 0 && width < 515;
            var listWidth = stacked ? new GridLength(1, GridUnitType.Star) : new GridLength(164);
            if (layout.ColumnDefinitions[0].Width != listWidth)
                layout.ColumnDefinitions[0].Width = listWidth;
            var detailWidth = stacked ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
            if (layout.ColumnDefinitions[1].Width != detailWidth)
                layout.ColumnDefinitions[1].Width = detailWidth;
            Grid.SetColumn(card, stacked ? 0 : 1);
            Grid.SetRow(card, stacked ? 1 : 0);
            sidebar.MinHeight = stacked ? 142 : 320;
            list.MaxHeight = stacked ? 150 : 265;
        }
        layout.SizeChanged += (_, args) => ArrangeProfileCards(args.NewSize.Width);
        ArrangeProfileCards(PaneContentHost.Width);
        if (profile.Archived)
        {
            details.Children.Add(new TextBlock { Text = "This profile is archived. Restore it from the profile list to use it again.", TextWrapping = TextWrapping.Wrap });
            return;
        }

        var switcher = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, HorizontalAlignment = HorizontalAlignment.Left };
        var general = ProfileAction("General", "Profile general settings", () => { _showProfileExtensions = false; RenderPane("Profiles"); });
        var extensions = ProfileAction("Extensions", "Profile extensions", () => { _showProfileExtensions = true; RenderPane("Profiles"); });
        general.FontWeight = _showProfileExtensions ? FontWeights.Normal : FontWeights.SemiBold;
        extensions.FontWeight = _showProfileExtensions ? FontWeights.SemiBold : FontWeights.Normal;
        switcher.Children.Add(general);
        switcher.Children.Add(extensions);
        details.Children.Add(switcher);
        if (_showProfileExtensions) _ = RenderProfileExtensionsAsync(details, profile, version);
        else BuildProfileGeneral(details, profile);
    }

    private void BuildProfileGeneral(StackPanel details, BrowserProfile profile)
    {
        var store = MainWindow.GetProfileSettings(profile.Id);
        var fields = new Grid { RowSpacing = 8, ColumnSpacing = 8 };
        fields.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(144) });
        fields.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        details.Children.Add(fields);
        fields.SizeChanged += (_, args) =>
        {
            var stacked = args.NewSize.Width < 375;
            var fieldCount = fields.Children.Count / 2;
            while (fields.RowDefinitions.Count < fields.Children.Count)
                fields.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            for (var i = 0; i < fieldCount; i++)
            {
                Grid.SetColumn((FrameworkElement)fields.Children[2 * i + 1], stacked ? 0 : 1);
                Grid.SetRow((FrameworkElement)fields.Children[2 * i], stacked ? i * 2 : i);
                Grid.SetRow((FrameworkElement)fields.Children[2 * i + 1], stacked ? i * 2 + 1 : i);
            }
            fields.ColumnDefinitions[0].Width = stacked
                ? new GridLength(1, GridUnitType.Star) : new GridLength(144);
            fields.ColumnDefinitions[1].Width = stacked
                ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
        };
        var name = new TextBox { Text = profile.Name, MaxLength = 40, HorizontalAlignment = HorizontalAlignment.Stretch };
        AddProfileRow(fields, "Name:", name);
        var save = ProfileAction("Save name", "Save profile name", () =>
            SaveProfileIdentity(profile with { Name = name.Text }));
        save.HorizontalAlignment = HorizontalAlignment.Left;
        AddProfileRow(fields, "", save);
        name.KeyDown += (_, args) =>
        {
            if (args.Key != Windows.System.VirtualKey.Enter) return;
            args.Handled = true;
            SaveProfileIdentity(profile with { Name = name.Text });
        };

        foreach (var (label, choices, selected) in new[]
        {
            ("Symbol:", ProfileSymbols, profile.Symbol), ("Color:", ProfileColors, profile.Color)
        })
        {
            var panel = new Grid { ColumnSpacing = 3, RowSpacing = 3 };
            panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            foreach (var choice in choices)
            {
                var key = choice.Key;
                var color = label == "Color:";
                var button = new ToggleButton { IsChecked = selected == key, Width = 35, Height = 34, Padding = new Thickness(0) };
                AutomationProperties.SetName(button, choice.Label);
                ToolTipService.SetToolTip(button, choice.Label);
                button.Content = new FontIcon
                {
                    Glyph = color ? "\uE91F" : MainWindow.ProfileGlyph(key), FontSize = 14,
                    Foreground = color ? new SolidColorBrush(MainWindow.ProfileColor(key)) : null
                };
                button.Click += (_, _) => SaveProfileIdentity(color ? profile with { Color = key } : profile with { Symbol = key });
                panel.Children.Add(button);
            }
            void ArrangeProfileChoices(double width)
            {
                var columns = Math.Clamp((int)((width + panel.ColumnSpacing) / 38), 1, choices.Length);
                if (panel.ColumnDefinitions.Count != columns)
                {
                    panel.ColumnDefinitions.Clear();
                    for (var i = 0; i < columns; i++)
                        panel.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(35) });
                }
                for (var i = 0; i < panel.Children.Count; i++)
                {
                    var row = i / columns;
                    while (panel.RowDefinitions.Count <= row)
                        panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                    var choice = (FrameworkElement)panel.Children[i];
                    Grid.SetColumn(choice, i % columns);
                    Grid.SetRow(choice, row);
                }
            }
            panel.SizeChanged += (_, args) => ArrangeProfileChoices(args.NewSize.Width);
            ArrangeProfileChoices(228);
            AddProfileRow(fields, label, panel);
        }

        var showFavorites = StartPageManager.GetSections(store).Any(s => s.Id == "favorites" && s.Enabled);
        AddProfileCombo(fields, "Favorites:", showFavorites ? "bookmarks" : "hidden",
            [("bookmarks", "Profile bookmarks"), ("hidden", "Hide on Start Page")], value =>
            {
                StartPageManager.SetSectionEnabled(store, "favorites", value == "bookmarks");
                if (MainWindow.FindProfileWindow(profile.Id) is { } window)
                    _ = window.RefreshProfileStartPageAsync();
            });
        var destinations = new[] { ("start_page", "Start Page"), ("homepage", "Homepage"), ("empty", "Empty Page") };
        AddProfileCombo(fields, "New windows open with:", store.GetSetting("profile_window_behavior", profile.IsDefault ? "last_session" : "start_page"),
            [.. destinations, ("last_session", "Last session")], value => store.SetSetting("profile_window_behavior", value));
        AddProfileCombo(fields, "New tabs open with:", store.GetSetting("new_tab_behavior", "start_page"),
            destinations, value => store.SetSetting("new_tab_behavior", value));
        details.Children.Add(ProfileAction("Open Profile", $"Open {profile.Name} profile", () => MainWindow.OpenProfile(profile)));
    }

    private async Task RenderProfileExtensionsAsync(StackPanel details, BrowserProfile profile, int version)
    {
        var hint = new TextBlock { Text = "Loading extensions…", TextWrapping = TextWrapping.Wrap };
        details.Children.Add(hint);
        var window = MainWindow.FindProfileWindow(profile.Id);
        if (window?.ActiveTab is null)
        {
            hint.Text = "Open this profile to manage the extensions installed in it.";
            details.Children.Add(ProfileAction("Open Profile", $"Open {profile.Name} profile", () => MainWindow.OpenProfile(profile)));
            details.Children.Add(ProfileAction("Refresh Extensions", "Refresh profile extensions", () => RenderPane("Profiles")));
            return;
        }
        try
        {
            var entries = await window.ExtensionService.ListAsync();
            if (version != _profilePaneVersion || _activePane != "Profiles") return;
            hint.Text = entries.Count == 0 ? "No extensions are installed in this profile." : "Choose which installed extensions are enabled in this profile.";
            foreach (var entry in entries)
            {
                var control = new CheckBox { Content = entry.Name, IsChecked = entry.IsEnabled };
                control.Click += async (_, _) =>
                {
                    control.IsEnabled = false;
                    try
                    {
                        await window.ExtensionService.SetEnabledAsync(entry.Id, control.IsChecked == true);
                        await window.UpdateExtensionsButtonVisibilityAsync();
                    }
                    catch (Exception ex) { ShowProfileError(ex); RenderPane("Profiles"); }
                    finally { control.IsEnabled = true; }
                };
                details.Children.Add(control);
            }
        }
        catch (Exception ex) { hint.Text = $"Could not read this profile’s extensions: {ex.Message}"; }
    }

    private void SaveProfileIdentity(BrowserProfile profile)
    {
        try
        {
            MainWindow.Profiles.Update(profile);
            MainWindow.FindProfileWindow(profile.Id)?.UpdateProfileAppearance(profile with { Name = profile.Name.Trim() });
            RenderPane("Profiles");
        }
        catch (Exception ex) { ShowProfileError(ex); }
    }

    private void ShowProfileError(Exception ex)
    {
        _profileError.Text = ex.Message;
        if (!PaneContentHost.Children.Contains(_profileError)) PaneContentHost.Children.Add(_profileError);
    }

    private static Border ProfileCard(UIElement child) => new()
    {
        Child = child, CornerRadius = new CornerRadius(13), BorderThickness = new Thickness(1),
        BorderBrush = (Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"],
        Background = (Brush)Application.Current.Resources["CardBackgroundFillColorDefaultBrush"]
    };

    private static Button ProfileAction(string label, string accessibleName, Action action)
    {
        var control = new Button { Content = label };
        AutomationProperties.SetName(control, accessibleName);
        control.Click += (_, _) => action();
        return control;
    }

    private static void AddProfileRow(Grid grid, string label, FrameworkElement control)
    {
        var row = grid.RowDefinitions.Count;
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var caption = new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetRow(caption, row);
        grid.Children.Add(caption);
        Grid.SetRow(control, row);
        Grid.SetColumn(control, 1);
        if (string.IsNullOrEmpty(label)) caption.Visibility = Visibility.Collapsed;
        else
        {
            AutomationProperties.SetName(control, label.TrimEnd(':'));
            AutomationProperties.SetLabeledBy(control, caption);
        }
        grid.Children.Add(control);
    }

    private static void AddProfileCombo(Grid grid, string label, string selected, (string Key, string Label)[] options, Action<string> action)
    {
        var combo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        foreach (var option in options) combo.Items.Add(new ComboBoxItem { Content = option.Label, Tag = option.Key });
        combo.SelectedIndex = Math.Max(0, Array.FindIndex(options, option => option.Key == selected));
        combo.SelectionChanged += (_, _) =>
        {
            if (combo.SelectedItem is ComboBoxItem { Tag: string key }) action(key);
        };
        AddProfileRow(grid, label, combo);
    }
}
