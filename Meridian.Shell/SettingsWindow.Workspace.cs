using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Text;
using Windows.UI;
using Windows.UI.ViewManagement;

namespace Meridian.Shell;

public sealed partial class SettingsWindow
{
    private StackPanel? _settingsSectionRows;
    private readonly List<Border> _settingsDetailCards = new();
    private TextBlock? _settingsPaneLead;

    private void AddSettingsPaneHeading(string title)
    {
        _settingsDetailCards.Clear();
        var heading = new TextBlock { Text = title, FontSize = 28, FontWeight = FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap, IsHitTestVisible = false };
        AutomationProperties.SetHeadingLevel(heading, Microsoft.UI.Xaml.Automation.Peers.AutomationHeadingLevel.Level2);
        PaneContentHost.Children.Add(heading);
        var description = _activePane switch
        {
            "General" => "Choose how Meridian opens, where downloads go, and how to restore your session.",
            "Appearance" => "Personalize the theme, browser controls, and how Meridian moves.",
            "Tabs" => "Set how links open, how tabs are arranged, and what trackpad gestures do.",
            "Search" => "Choose your address bar’s search engine and suggestions.",
            "Privacy" => "Manage site data, tracking protection, and local form recovery.",
            "Websites" => "Review site-specific zoom, pop-ups, camera, microphone, location, and notifications.",
            "Extensions" => "Manage browser add-ons and check the browser engine’s extension support.",
            "Profiles" => "Keep history, cookies, favorites, extensions, and tabs separate between profiles.",
            "Advanced" => "Find developer tools, reset preferences, and open local browser storage.",
            _ => "Version, browser engine, and open-source credits."
        };
        _settingsPaneLead = new TextBlock { Text = description, FontSize = 13, TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 8) };
        PaneContentHost.Children.Add(_settingsPaneLead);
        ApplySettingsDetailMaterials();
    }

    private void AddSettingsSection(string title)
    {
        var heading = new TextBlock { Text = title, FontSize = 13, FontWeight = FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(2, 5, 0, 0) };
        AutomationProperties.SetHeadingLevel(heading, Microsoft.UI.Xaml.Automation.Peers.AutomationHeadingLevel.Level3);
        PaneContentHost.Children.Add(heading);
        _settingsSectionRows = new StackPanel { Spacing = 7 };
        var card = new Border { Child = _settingsSectionRows, CornerRadius = new CornerRadius(14),
            Padding = new Thickness(13, 10, 13, 10), BorderThickness = new Thickness(1) };
        _settingsDetailCards.Add(card);
        PaneContentHost.Children.Add(card);
        ApplySettingsDetailMaterials();
    }

    private void AddSettingsControl(UIElement element)
    {
        if (element is TextBlock text) text.TextWrapping = TextWrapping.Wrap;
        (_settingsSectionRows ?? PaneContentHost).Children.Add(element);
    }

    private IEnumerable<UIElement> SettingsPaneItems()
    {
        foreach (var child in PaneContentHost.Children)
        {
            yield return child;
            if (child is Border { Child: StackPanel rows })
                foreach (var row in rows.Children) yield return row;
        }
    }

    private static StackPanel CreateSettingsActionRow(double wideWidth)
    {
        var row = new StackPanel { Orientation = Orientation.Vertical, Spacing = 8 };
        row.Tag = (Action<double>)(width => row.Orientation = width >= wideWidth
            ? Orientation.Horizontal : Orientation.Vertical);
        return row;
    }

    private void ApplySettingsDetailMaterials()
    {
        var dark = SettingsRoot.ActualTheme == ElementTheme.Dark;
        var hc = _settingsAccessibility.HighContrast;
        var field = hc ? _settingsUi.GetColorValue(UIColorType.Background)
            : dark ? Color.FromArgb(255, 41, 43, 48) : Color.FromArgb(255, 253, 253, 254);
        var rim = hc ? _settingsUi.GetColorValue(UIColorType.Foreground)
            : dark ? Color.FromArgb(255, 60, 64, 73) : Color.FromArgb(255, 220, 224, 231);
        var ink = hc ? _settingsUi.GetColorValue(UIColorType.Foreground)
            : dark ? Color.FromArgb(255, 184, 191, 206) : Color.FromArgb(255, 74, 84, 103);
        foreach (var card in _settingsDetailCards)
        {
            card.Background = new SolidColorBrush(field);
            card.BorderBrush = new SolidColorBrush(rim);
        }
        if (_settingsPaneLead is { } lead) lead.Foreground = new SolidColorBrush(ink);
    }
}
