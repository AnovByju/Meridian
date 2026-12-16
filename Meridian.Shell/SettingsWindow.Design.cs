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
    private readonly List<(Button Button, FontIcon Icon, TextBlock Label)> _settingsCategories = new();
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
            var icon = new FontIcon { Glyph = glyph, FontSize = 15, Width = 20, IsHitTestVisible = false };
            var text = new TextBlock { Text = name, FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis };
            AutomationProperties.SetAccessibilityView(icon, AccessibilityView.Raw);
            AutomationProperties.SetAccessibilityView(text, AccessibilityView.Raw);
            var visual = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7 };
            visual.Children.Add(icon);
            visual.Children.Add(text);
            button.Content = visual;
            button.MinHeight = 34;
            button.CornerRadius = new CornerRadius(9);
            button.Padding = new Thickness(8, 5, 8, 5);
            button.BorderThickness = new Thickness(0);
            button.HorizontalContentAlignment = HorizontalAlignment.Left;
            _settingsCategories.Add((button, icon, text));
        }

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

    private void OnSettingsRootSizeChanged(object sender, SizeChangedEventArgs e)
    {
        ResetSettingsPaneMotion();
        if (_settingsCategories.Count != 0) UpdateSettingsLayout(e.NewSize.Width);
    }

    private void UpdateSettingsLayout(double actualWidth)
    {
        var wide = actualWidth >= 650;
        if (_settingsRailVisible == wide) return;
        _settingsRailVisible = wide;
        SettingsRailColumn.Width = new GridLength(wide ? 172 : 0);
        Grid.SetColumnSpan(SettingsCategoriesSurface, wide ? 1 : 2);
        Grid.SetRowSpan(SettingsCategoriesSurface, wide ? 2 : 1);
        SettingsCategoriesSurface.Margin = wide ? new Thickness(16, 0, 0, 12) : new Thickness(16, 0, 16, 0);
        Grid.SetColumn(SettingsContentScroll, wide ? 1 : 0);
        Grid.SetColumnSpan(SettingsContentScroll, wide ? 1 : 2);
        Grid.SetRow(SettingsContentScroll, wide ? 1 : 2);
        Grid.SetRowSpan(SettingsContentScroll, wide ? 2 : 1);
        SettingsContentScroll.Margin = wide ? new Thickness(10, 0, 16, 12) : new Thickness(16, 8, 16, 12);
        PaneTabsPanel.Orientation = wide ? Orientation.Vertical : Orientation.Horizontal;
        SettingsCategoriesScroll.HorizontalScrollMode = wide ? ScrollMode.Disabled : ScrollMode.Enabled;
        SettingsCategoriesScroll.HorizontalScrollBarVisibility = wide ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto;
        SettingsCategoriesScroll.VerticalScrollMode = wide ? ScrollMode.Enabled : ScrollMode.Disabled;
        SettingsCategoriesScroll.VerticalScrollBarVisibility = wide ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled;
        foreach (var entry in _settingsCategories)
            entry.Button.HorizontalAlignment = wide ? HorizontalAlignment.Stretch : HorizontalAlignment.Left;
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
        var tone = dark ? Color.FromArgb(255, 39, 45, 58) : Color.FromArgb(255, 236, 241, 249);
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
    }

    private void UpdateSettingsNavigation()
    {
        if (_settingsCategories.Count == 0) return;
        var dark = SettingsRoot.ActualTheme == ElementTheme.Dark;
        var highContrast = _settingsAccessibility.HighContrast;
        var accent = dark ? Color.FromArgb(255, 228, 241, 255) : Color.FromArgb(255, 23, 71, 132);
        var selected = dark ? Color.FromArgb(255, 41, 73, 112) : Color.FromArgb(255, 220, 234, 254);
        var text = dark ? Color.FromArgb(255, 228, 232, 241) : Color.FromArgb(255, 30, 44, 63);
        if (highContrast)
        {
            var foreground = _settingsUi.GetColorValue(UIColorType.Foreground);
            accent = _settingsUi.GetColorValue(UIColorType.Background);
            selected = foreground;
            text = foreground;
        }
        var matches = 0;
        foreach (var (button, icon, label) in _settingsCategories)
        {
            var pane = (string)button.Tag;
            var active = string.Equals(pane, _activePane, StringComparison.Ordinal);
            var visible = _searchQuery.Length == 0 || PaneMatchesSearch(pane, _searchQuery);
            if (visible) matches++;
            button.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
            button.Background = active && CanUseSettingsGlass
                ? SettingsGloss(dark ? Color.FromArgb(255, 50, 84, 126) : Color.FromArgb(255, 237, 246, 255), selected)
                : new SolidColorBrush(active ? selected : Colors.Transparent);
            button.BorderThickness = active && CanUseSettingsGlass ? new Thickness(1) : new Thickness(0);
            button.BorderBrush = active && CanUseSettingsGlass ? GlassSurface.CreatePanelRim(dark) : null;
            var ink = new SolidColorBrush(active ? accent : text);
            icon.Foreground = label.Foreground = ink;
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
