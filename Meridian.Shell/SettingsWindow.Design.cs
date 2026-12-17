using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.System;
using Windows.UI;
using Windows.UI.ViewManagement;

namespace Meridian.Shell;

public sealed partial class SettingsWindow
{
    private readonly List<(Button Button, FontIcon Icon, Border Tile, TextBlock Label)> _settingsCategories = new();
    private readonly UISettings _settingsUi = new();
    private readonly AccessibilitySettings _settingsAccessibility = new();
    private bool CanUseSettingsGlass => !_settingsAccessibility.HighContrast && _settingsUi.AdvancedEffectsEnabled;

    private void InitializeSettingsDesign()
    {
        foreach (var button in PaneTabsPanel.Children.OfType<Button>())
        {
            if (button.Tag is not string name) continue;
            var glyph = name switch
            {
                "General" => "\uE713", "Appearance" => "\uE790", "Tabs" => "\uE8A7",
                "Search" => "\uE721", "Privacy" => "\uEA18", "Websites" => "\uE774",
                "Extensions" => "\uEA86", "Profiles" => "\uE77B", "Advanced" => "\uE9D9",
                _ => "\uE946"
            };
            AutomationProperties.SetName(button, name);
            var icon = new FontIcon { Glyph = glyph, FontSize = 21, IsHitTestVisible = false };
            var tile = new Border { Width = 26, Height = 25, Child = icon, IsHitTestVisible = false };
            var text = new TextBlock { Text = name, FontSize = 11, HorizontalAlignment = HorizontalAlignment.Center };
            AutomationProperties.SetAccessibilityView(tile, AccessibilityView.Raw);
            AutomationProperties.SetAccessibilityView(icon, AccessibilityView.Raw);
            AutomationProperties.SetAccessibilityView(text, AccessibilityView.Raw);
            var visual = new StackPanel { Orientation = Orientation.Vertical, Spacing = 2, HorizontalAlignment = HorizontalAlignment.Center };
            visual.Children.Add(tile);
            visual.Children.Add(text);
            button.Content = visual;
            button.Width = 70;
            button.MinWidth = 0;
            button.MinHeight = 0;
            button.Height = 51;
            button.CornerRadius = new CornerRadius(9);
            button.Padding = new Thickness(3, 2, 3, 2);
            button.BorderThickness = new Thickness(0);
            button.HorizontalContentAlignment = HorizontalAlignment.Center;
            button.VerticalContentAlignment = VerticalAlignment.Center;
            _settingsCategories.Add((button, icon, tile, text));
        }

        if (Microsoft.UI.Composition.SystemBackdrops.DesktopAcrylicController.IsSupported())
            SystemBackdrop = new DesktopAcrylicBackdrop();
        SettingsRoot.ActualThemeChanged += (_, _) =>
        {
            ResetSettingsPaneMotion();
            ApplySettingsMaterials();
        };
        Activated += (_, _) => ApplySettingsMaterials();
        _settingsUi.ColorValuesChanged += OnSettingsColorsChanged;
        try { _settingsUi.AnimationsEnabledChanged += OnSettingsAnimationPreferenceChanged; } catch { }
        Closed += (_, _) =>
        {
            ResetSettingsPaneMotion();
            _settingsUi.ColorValuesChanged -= OnSettingsColorsChanged;
            try { _settingsUi.AnimationsEnabledChanged -= OnSettingsAnimationPreferenceChanged; } catch { }
        };
        var find = new KeyboardAccelerator { Key = VirtualKey.F, Modifiers = VirtualKeyModifiers.Control };
        find.Invoked += (_, e) =>
        {
            ShowSettingsFind();
            e.Handled = true;
        };
        SettingsRoot.KeyboardAccelerators.Add(find);
        UpdateSettingsLayout(SettingsRoot.ActualWidth);
        ApplySettingsMaterials();
    }

    private void OnSettingsRootSizeChanged(object sender, SizeChangedEventArgs e)
    {
        ResetSettingsPaneMotion();
        if (_settingsCategories.Count != 0) UpdateSettingsLayout(e.NewSize.Width);
    }

    private void UpdateSettingsLayout(double actualWidth)
    {
        var largeText = Math.Max(1d, _settingsUi.TextScaleFactor);
        foreach (var entry in _settingsCategories)
        {
            entry.Button.Width = 70 * largeText;
            entry.Button.Height = 51 + (largeText - 1) * 17;
        }
    }

    private void OnSettingsFindClick(object sender, RoutedEventArgs e) => ShowSettingsFind();

    private void ShowSettingsFind()
    {
        SettingsHeader.Visibility = Visibility.Visible;
        SettingsSearchBox.Focus(FocusState.Keyboard);
        SettingsSearchBox.SelectAll();
    }

    private void HideSettingsFind()
    {
        SettingsSearchBox.Text = "";
        SettingsHeader.Visibility = Visibility.Collapsed;
        SettingsFindButton.Focus(FocusState.Programmatic);
    }

    private void OnSettingsAnimationPreferenceChanged(UISettings sender, UISettingsAnimationsEnabledChangedEventArgs args) =>
        SettingsRoot.DispatcherQueue.TryEnqueue(() =>
        {
            if (!SettingsAllowsPaneMotion()) ResetSettingsPaneMotion();
        });

    private void OnSettingsColorsChanged(UISettings sender, object args) =>
        SettingsRoot.DispatcherQueue.TryEnqueue(() =>
        {
            ResetSettingsPaneMotion();
            ApplySettingsMaterials();
        });

    // Native acrylic plus two light passes, limited to navigation. This is a
    // stylized lens treatment; it never captures or samples the Windows surface.
    private static LinearGradientBrush SettingsGloss(Color from, Color to)
    {
        var gradient = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0.86, 1) };
        gradient.GradientStops.Add(new GradientStop { Offset = 0, Color = from });
        gradient.GradientStops.Add(new GradientStop { Offset = .62, Color = to });
        gradient.GradientStops.Add(new GradientStop { Offset = 1, Color = to });
        return gradient;
    }

    private const string SettingsColorTint = "settings_color_tint";

    private Color SettingsAccent(bool dark) => _main.Store.GetSetting(SettingsColorTint, "slate") switch
    {
        "blue" => dark ? Color.FromArgb(255, 115, 187, 255) : Color.FromArgb(255, 0, 91, 199),
        "teal" => dark ? Color.FromArgb(255, 108, 214, 202) : Color.FromArgb(255, 12, 104, 96),
        "violet" => dark ? Color.FromArgb(255, 190, 168, 254) : Color.FromArgb(255, 95, 61, 162),
        "rose" => dark ? Color.FromArgb(255, 245, 163, 196) : Color.FromArgb(255, 157, 47, 93),
        _ => dark ? Color.FromArgb(255, 112, 183, 252) : Color.FromArgb(255, 0, 93, 202)
    };

    private static Color MixSettings(Color from, Color to, double amount, byte alpha = 255) =>
        Color.FromArgb(alpha, (byte)Math.Round(from.R + (to.R - from.R) * amount),
            (byte)Math.Round(from.G + (to.G - from.G) * amount), (byte)Math.Round(from.B + (to.B - from.B) * amount));

    private void ApplySettingsMaterials()
    {
        if (_settingsCategories.Count == 0 || _settingsCaptionClosing) return;
        var dark = SettingsRoot.ActualTheme == ElementTheme.Dark;
        var highContrast = _settingsAccessibility.HighContrast;
        var tone = dark ? Color.FromArgb(255, 31, 33, 38) : Color.FromArgb(255, 248, 248, 250);
        var level = ReadGlassTint() / 100d;
        if (highContrast)
        {
            SettingsRoot.Background = new SolidColorBrush(_settingsUi.GetColorValue(UIColorType.Background));
            SettingsCategoriesSurface.BorderBrush = new SolidColorBrush(_settingsUi.GetColorValue(UIColorType.Foreground));
        }
        else
        {
            var tint = SettingsAccent(dark);
            var strength = _main.Store.GetSetting(SettingsColorTint, "slate") == "slate" ? .04 : .16;
            var alpha = (byte)(CanUseSettingsGlass && SystemBackdrop is not null ? Math.Round(205 + 38 * level) : 255);
            var top = MixSettings(tone, tint, .025 + strength * level, alpha);
            var bottomTone = dark ? Color.FromArgb(255, 18, 20, 25) : Color.FromArgb(255, 235, 238, 244);
            var bottom = MixSettings(bottomTone, tint, strength * level, alpha);
            SettingsRoot.Background = CanUseSettingsGlass ? SettingsGloss(top, bottom) : new SolidColorBrush(tone);
            SettingsCategoriesSurface.BorderBrush = new SolidColorBrush(dark
                ? Color.FromArgb(59, 255, 255, 255) : Color.FromArgb(46, 31, 38, 51));
        }
        SettingsCategoriesSurface.Background = null;
        UpdateSettingsNavigation();
        ApplySettingsDetailMaterials();
        foreach (var row in SettingsPaneItems().OfType<StackPanel>())
            foreach (var host in row.Children.OfType<Grid>())
                if (host.Name == "SettingsGlassSliderHost" && host.Tag is Action paint) paint();
    }

    private void UpdateSettingsNavigation()
    {
        if (_settingsCategories.Count == 0) return;
        var dark = SettingsRoot.ActualTheme == ElementTheme.Dark;
        var highContrast = _settingsAccessibility.HighContrast;
        var accent = SettingsAccent(dark);
        var text = dark ? Color.FromArgb(255, 229, 231, 236) : Color.FromArgb(255, 29, 35, 44);
        var selected = dark ? Color.FromArgb(255, 44, 50, 59) : Color.FromArgb(255, 227, 235, 248);
        if (highContrast)
        {
            var foreground = _settingsUi.GetColorValue(UIColorType.Foreground);
            accent = _settingsUi.GetColorValue(UIColorType.Background);
            selected = foreground;
            text = foreground;
        }
        int matches = 0;
        foreach (var (button, icon, tile, label) in _settingsCategories)
        {
            var pane = (string)button.Tag;
            var active = string.Equals(pane, _activePane, StringComparison.Ordinal);
            var visible = _searchQuery.Length == 0 || PaneMatchesSearch(pane, _searchQuery);
            if (visible) matches++;
            button.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
            button.Background = new SolidColorBrush(active ? selected : Colors.Transparent);
            button.BorderThickness = active ? new Thickness(1) : new Thickness(0);
            button.BorderBrush = active && !highContrast ? GlassSurface.CreatePanelRim(dark) : null;
            tile.Background = null;
            label.Foreground = new SolidColorBrush(active ? accent : text);
            icon.Foreground = label.Foreground;
            label.FontWeight = active ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal;
            AutomationProperties.SetItemStatus(button, active ? "Selected" : "");
        }
        SettingsSearchSummary.Text = matches == 0 ? "No matching categories." : $"{matches} matching {(matches == 1 ? "category" : "categories")}";
        SettingsSearchSummary.Visibility = _searchQuery.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private Grid CreateSettingsField(string name, Control input)
    {
        var row = new Grid { ColumnSpacing = 12, RowSpacing = 4, MinHeight = 36,
            HorizontalAlignment = HorizontalAlignment.Left };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(194) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        row.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var label = new TextBlock { Text = name, TextWrapping = TextWrapping.Wrap,
            FontSize = 13, VerticalAlignment = VerticalAlignment.Center, TextAlignment = TextAlignment.Left,
            Visibility = string.IsNullOrEmpty(name) ? Visibility.Collapsed : Visibility.Visible };
        AutomationProperties.SetLabeledBy(input, label);
        input.Width = double.NaN;
        input.MinWidth = 0;
        input.HorizontalAlignment = HorizontalAlignment.Stretch;
        input.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(label);
        row.Children.Add(input);

        void Arrange(double width)
        {
            row.Width = Math.Max(0, width);
            var stacked = width < 420;
            row.ColumnDefinitions[0].Width = stacked ? new GridLength(1, GridUnitType.Star) : new GridLength(194);
            row.ColumnDefinitions[1].Width = stacked ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
            Grid.SetRow(input, stacked ? 1 : 0);
            Grid.SetColumn(input, stacked ? 0 : 1);
        }

        row.Tag = (Action<double>)Arrange;
        Arrange(PaneContentHost.MinWidth);
        return row;
    }

    internal async Task CheckSettingsPreviewAsync()
    {
        const string report = "settings-preview.txt";
        var result = "FAIL: Settings preview did not finish.";
        try
        {
            await Task.Delay(250);
            SettingsRoot.UpdateLayout();
            var categories = _settingsCategories.Count;
            var (visible, _) = MeasureSettingsCategoryViewport();
            var opened = 0;
            var largestButton = 0d;
            var currentPageWidth = 0d;
            foreach (var (button, _, _, _) in _settingsCategories)
            {
                if (button.Tag is not string pane) continue;
                SelectPane(pane);
                if (PaneContentHost.Children.Count > 1 && Title.StartsWith(pane, StringComparison.Ordinal)) opened++;
                SettingsRoot.UpdateLayout();
                foreach (var action in SettingsPaneButtons().Where(b => b is not HyperlinkButton))
                {
                    largestButton = Math.Max(largestButton, action.ActualHeight);
                    if (Equals(action.Content, "Set to Current Page")) currentPageWidth = action.ActualWidth;
                }
            }

            var tint = VerifySettingsGlassTintForTest();
            SettingsRoot.UpdateLayout();
            var sliderHost = SettingsPaneItems().OfType<StackPanel>().SelectMany(row => row.Children.OfType<Grid>())
                .FirstOrDefault(grid => grid.Name == "SettingsGlassSliderHost");
            var sliderArt = sliderHost?.Children.OfType<Grid>().SingleOrDefault();
            var sliderFrost = sliderArt is not null && (!CanUseSettingsGlass || sliderArt.Children.OfType<Border>()
                .Any(element => element.Name == "SettingsGlassSliderThumb" && element.Background is LinearGradientBrush));
            ShowSettingsFind();
            SettingsSearchBox.Text = "search engine";
            for (var i = 0; i < 12 && _settingsCategories.Count(e => e.Button.Visibility == Visibility.Visible) != 1; i++)
                await Task.Delay(30);
            var found = _settingsCategories.SingleOrDefault(e => e.Button.Visibility == Visibility.Visible).Button?.Tag as string;
            HideSettingsFind();
            var size = AppWindow.Size;
            AppWindow.Resize(new Windows.Graphics.SizeInt32(510, size.Height));
            await Task.Delay(180);
            SettingsRoot.UpdateLayout();
            var narrow = ReadSettingsAlignment().CategoriesReachable && SettingsCategoriesScroll.ScrollableWidth > 0;
            AppWindow.Resize(size);
            SelectPane("General");
            await Task.Delay(120);
            var pass = categories == 10 && visible >= 8 && opened == 10 && tint && found == "Search" && narrow && sliderFrost && largestButton is > 0 and <= 38 && currentPageWidth is > 0 and < 200;
            result = $"{(pass ? "PASS" : "FAIL")}: toolbar={visible}/{categories}; panes={opened}; tint={tint}; search={found}; narrow={narrow}; maxButton={largestButton:F0}; actionWidth={currentPageWidth:F0}; glassSlider={sliderFrost}";
        }
        catch (Exception ex) { result = $"FAIL: {ex.GetType().Name}: {ex.Message}"; }
        finally { File.WriteAllText(Path.Combine(_main.Store.RootDir, report), result); }
    }

    internal async Task<bool> VerifyNormalSettingsSearchForTestAsync()
    {
        ShowSettingsFind();
        SettingsRoot.UpdateLayout();
        await Task.Delay(150);
        try
        {
            SettingsSearchBox.Text = ":tea";
            for (var i = 0; i < 30 && SettingsSearchSummary.Text != "No matching categories."; i++)
                await Task.Delay(25);
            var noEgg = SettingsSearchSummary.Text == "No matching categories.";
            SettingsSearchBox.Text = "vertical tabs";
            for (var i = 0; i < 30 && !SettingsSearchSummary.Text.StartsWith("1 matching", StringComparison.Ordinal); i++)
                await Task.Delay(25);
            return noEgg && _settingsCategories.Where(entry => entry.Button.Visibility == Visibility.Visible)
                .Select(entry => entry.Button.Tag as string).SequenceEqual(new[] { "Tabs" });
        }
        finally { HideSettingsFind(); }
    }

    private void OnSettingsSearchKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Escape)
        {
            HideSettingsFind();
            e.Handled = true;
        }
        else if (e.Key == VirtualKey.Enter && _searchQuery.Length > 0 &&
                 _settingsCategories.FirstOrDefault(entry => entry.Button.Visibility == Visibility.Visible).Button is { Tag: string pane })
        {
            HideSettingsFind();
            SelectSettingsPaneFromUser(pane);
            e.Handled = true;
        }
    }
}
