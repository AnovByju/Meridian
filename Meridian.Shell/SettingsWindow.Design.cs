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
    private bool? _settingsRailVisible;
    private readonly List<(Button Button, FontIcon Icon, Border Tile, TextBlock Label)> _settingsCategories = new();
    private readonly List<TextBlock> _settingsCategoryHeadings = new();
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
            var icon = new FontIcon { Glyph = glyph, FontSize = 13, IsHitTestVisible = false };
            var tile = new Border { Width = 26, Height = 26, CornerRadius = new CornerRadius(7), Child = icon, IsHitTestVisible = false };
            AutomationProperties.SetAccessibilityView(tile, AccessibilityView.Raw);
            var text = new TextBlock { Text = name, FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis };
            AutomationProperties.SetAccessibilityView(icon, AccessibilityView.Raw);
            AutomationProperties.SetAccessibilityView(text, AccessibilityView.Raw);
            var visual = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 9 };
            visual.Children.Add(tile);
            visual.Children.Add(text);
            button.Content = visual;
            button.MinHeight = 37;
            button.CornerRadius = new CornerRadius(11);
            button.Padding = new Thickness(8, 3, 8, 3);
            button.BorderThickness = new Thickness(0);
            button.HorizontalContentAlignment = HorizontalAlignment.Left;
            _settingsCategories.Add((button, icon, tile, text));
        }

        InsertCategoryHeading(0, "Browser");
        InsertCategoryHeading(5, "Privacy and sites");
        InsertCategoryHeading(8, "Add-ons and profiles");
        InsertCategoryHeading(11, "More");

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
            SettingsSearchBox.Focus(FocusState.Keyboard);
            SettingsSearchBox.SelectAll();
            e.Handled = true;
        };
        SettingsRoot.KeyboardAccelerators.Add(find);
        UpdateSettingsLayout(SettingsRoot.ActualWidth);
        ApplySettingsMaterials();
    }

    private void InsertCategoryHeading(int index, string name)
    {
        var heading = new TextBlock { Text = name, FontSize = 11,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Margin = new Thickness(8, 4, 7, 1), Visibility = Visibility.Collapsed };
        AutomationProperties.SetHeadingLevel(heading, AutomationHeadingLevel.Level3);
        _settingsCategoryHeadings.Add(heading);
        PaneTabsPanel.Children.Insert(index, heading);
    }

    private void OnSettingsRootSizeChanged(object sender, SizeChangedEventArgs e)
    {
        ResetSettingsPaneMotion();
        if (_settingsCategories.Count != 0) UpdateSettingsLayout(e.NewSize.Width);
    }

    private void UpdateSettingsLayout(double actualWidth)
    {
        var wide = actualWidth >= 670;
        if (_settingsRailVisible == wide) return;
        _settingsRailVisible = wide;
        SettingsRailColumn.Width = new GridLength(wide ? 180 : 0);
        Grid.SetColumnSpan(SettingsCategoriesSurface, wide ? 1 : 2);
        Grid.SetRow(SettingsCategoriesSurface, wide ? 3 : 2);
        SettingsCategoriesSurface.Margin = wide ? new Thickness(16, 0, 0, 12) : new Thickness(16, 0, 16, 0);
        Grid.SetColumn(SettingsContentScroll, wide ? 1 : 0);
        Grid.SetColumnSpan(SettingsContentScroll, wide ? 1 : 2);
        SettingsContentScroll.Margin = wide ? new Thickness(12, 0, 16, 12) : new Thickness(16, 8, 16, 12);
        PaneTabsPanel.Spacing = wide ? 2 : 4;
        PaneTabsPanel.Orientation = wide ? Orientation.Vertical : Orientation.Horizontal;
        SettingsCategoriesScroll.HorizontalScrollMode = wide ? ScrollMode.Disabled : ScrollMode.Enabled;
        SettingsCategoriesScroll.HorizontalScrollBarVisibility = wide ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto;
        SettingsCategoriesScroll.VerticalScrollMode = wide ? ScrollMode.Enabled : ScrollMode.Disabled;
        SettingsCategoriesScroll.VerticalScrollBarVisibility = wide ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled;
        UpdateSettingsNavigation();
        foreach (var entry in _settingsCategories)
        {
            var rowHeight = (wide ? 34d : 38d) + Math.Max(0d, _settingsUi.TextScaleFactor - 1d) * 15d;
            entry.Button.MinHeight = 0;
            entry.Button.Height = rowHeight;
            entry.Button.VerticalContentAlignment = VerticalAlignment.Center;
            entry.Label.VerticalAlignment = VerticalAlignment.Center;
            entry.Button.HorizontalAlignment = wide ? HorizontalAlignment.Stretch : HorizontalAlignment.Left;
        }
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

    private void ApplySettingsMaterials()
    {
        if (_settingsCategories.Count == 0) return;
        var dark = SettingsRoot.ActualTheme == ElementTheme.Dark;
        var highContrast = _settingsAccessibility.HighContrast;
        var tone = dark ? Color.FromArgb(255, 37, 41, 51) : Color.FromArgb(255, 239, 242, 248);
        SettingsCategoriesSurface.Background = highContrast
            ? new SolidColorBrush(_settingsUi.GetColorValue(UIColorType.Background))
            : CanUseSettingsGlass ? GlassSurface.CreatePanelFill(dark, tone, tone) : new SolidColorBrush(tone);
        SettingsCategoriesSurface.BorderBrush = highContrast
            ? new SolidColorBrush(_settingsUi.GetColorValue(UIColorType.Foreground))
            : GlassSurface.CreatePanelRim(dark);
        SettingsNavigationLens.Visibility = CanUseSettingsGlass ? Visibility.Visible : Visibility.Collapsed;
        if (CanUseSettingsGlass)
        {
            var clear = Color.FromArgb(0, 255, 255, 255);
            SettingsNavigationLens.Background = SettingsGloss(
                Color.FromArgb(dark ? (byte)19 : (byte)48, 255, 255, 255), clear);
            SettingsNavigationLens.BorderBrush = SettingsGloss(
                Color.FromArgb(dark ? (byte)50 : (byte)136, 255, 255, 255), clear);
        }
        UpdateSettingsNavigation();
        ApplySettingsDetailMaterials();
    }

    private void UpdateSettingsNavigation()
    {
        if (_settingsCategories.Count == 0) return;
        var dark = SettingsRoot.ActualTheme == ElementTheme.Dark;
        var highContrast = _settingsAccessibility.HighContrast;
        var accent = dark ? Color.FromArgb(255, 237, 244, 255) : Color.FromArgb(255, 30, 55, 88);
        var selected = dark ? Color.FromArgb(255, 63, 74, 95) : Color.FromArgb(255, 220, 231, 247);
        var text = dark ? Color.FromArgb(255, 228, 232, 241) : Color.FromArgb(255, 30, 44, 63);
        if (highContrast)
        {
            var foreground = _settingsUi.GetColorValue(UIColorType.Foreground);
            accent = _settingsUi.GetColorValue(UIColorType.Background);
            selected = foreground;
            text = foreground;
        }
        foreach (var heading in _settingsCategoryHeadings)
        {
            heading.Visibility = _settingsRailVisible == true && _searchQuery.Length == 0
                ? Visibility.Visible : Visibility.Collapsed;
            heading.Foreground = new SolidColorBrush(highContrast ? text : dark
                ? Color.FromArgb(255, 167, 177, 194) : Color.FromArgb(255, 76, 87, 106));
        }
        var matches = 0;
        foreach (var (button, icon, tile, label) in _settingsCategories)
        {
            var pane = (string)button.Tag;
            var active = string.Equals(pane, _activePane, StringComparison.Ordinal);
            var visible = _searchQuery.Length == 0 || PaneMatchesSearch(pane, _searchQuery);
            if (visible) matches++;
            button.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
            button.Background = active && CanUseSettingsGlass
                ? SettingsGloss(dark ? Color.FromArgb(255, 72, 86, 109) : Color.FromArgb(255, 238, 246, 255), selected)
                : new SolidColorBrush(active ? selected : Colors.Transparent);
            button.BorderThickness = active && CanUseSettingsGlass ? new Thickness(1) : new Thickness(0);
            button.BorderBrush = active && CanUseSettingsGlass ? GlassSurface.CreatePanelRim(dark) : null;
            label.Foreground = new SolidColorBrush(active ? accent : text);
            var (r, g, b) = pane switch
            {
                "General" => (80, 95, 119), "Appearance" => (112, 65, 162), "Tabs" => (60, 89, 169),
                "Search" => (25, 107, 156), "Privacy" => (23, 116, 108), "Websites" => (36, 115, 77),
                "Extensions" => (139, 72, 43), "Profiles" => (143, 58, 105), "Advanced" => (75, 84, 101),
                _ => (45, 107, 155)
            };
            var tileColor = Color.FromArgb(255, (byte)r, (byte)g, (byte)b);
            tile.Background = highContrast ? null : new SolidColorBrush(tileColor);
            icon.Foreground = new SolidColorBrush(highContrast ? (active ? accent : text) : Colors.White);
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
            FontSize = 13, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetLabeledBy(input, label);
        var max = input.Width;
        input.Width = double.NaN;
        if (!double.IsNaN(max)) input.MaxWidth = max;
        input.HorizontalAlignment = HorizontalAlignment.Stretch;
        input.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(label);
        row.Children.Add(input);

        void Arrange(double width)
        {
            row.Width = Math.Clamp(width > 0 ? width : 500, 180, 540);
            var stacked = row.Width < 410;
            row.ColumnDefinitions[0].Width = stacked ? new GridLength(1, GridUnitType.Star) : new GridLength(194);
            row.ColumnDefinitions[1].Width = stacked ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
            Grid.SetRow(input, stacked ? 1 : 0);
            Grid.SetColumn(input, stacked ? 0 : 1);
        }

        row.Tag = (Action<double>)Arrange;
        Arrange(PaneContentHost.MinWidth);
        return row;
    }

    private void OnSettingsSearchKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (_searchQuery.Length == 0) return;
        if (e.Key == VirtualKey.Escape)
        {
            SettingsSearchBox.Text = "";
            e.Handled = true;
        }
        else if (e.Key == VirtualKey.Enter &&
                 _settingsCategories.FirstOrDefault(entry => entry.Button.Visibility == Visibility.Visible).Button is { Tag: string pane })
        {
            SettingsSearchBox.Text = "";
            SelectSettingsPaneFromUser(pane);
            e.Handled = true;
        }
    }
}
