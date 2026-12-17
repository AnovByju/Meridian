using System.Runtime.CompilerServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.UI;

namespace Meridian.Shell;

internal static class ContextMenuAppearance
{
    private static readonly ConditionalWeakTable<MenuFlyoutItemBase, object> StyledRows = new();

    internal const double SuggestionRowHeight = 28;
    internal const double HighlightRadius = 12;

    internal static double CompactRowHeight()
    {
        try { return Math.Ceiling(SuggestionRowHeight * Math.Max(1,
            new Windows.UI.ViewManagement.UISettings().TextScaleFactor)); }
        catch { return SuggestionRowHeight; }
    }

    private static bool UseCompactRows()
    {
        try { return !new Windows.UI.ViewManagement.AccessibilitySettings().HighContrast; }
        catch { return false; }
    }

    internal static void ApplyButtonRow(Button row)
    {
        row.Style = (Style)Application.Current.Resources["MeridianTabContextButtonStyle"];
        if (UseCompactRows())
        {
            row.MinHeight = 0;
            row.Height = row.MaxHeight = CompactRowHeight();
            row.Padding = new Thickness(8, 0, 8, 0);
            row.FontSize = 12;
            row.CornerRadius = new CornerRadius(HighlightRadius);
        }

        AttachBlueButtonHover(row);
    }

    private static readonly ConditionalWeakTable<Button, object> BlueHoverButtons = new();

    internal static void ApplySidebarButtonHover(Button row)
    {
        if (BlueHoverButtons.TryGetValue(row, out _)) return;
        row.Style = (Style)Application.Current.Resources["MeridianTabContextButtonStyle"];
        AttachBlueButtonHover(row);
    }

    private static void AttachBlueButtonHover(Button row)
    {
        if (BlueHoverButtons.TryGetValue(row, out _)) return;
        BlueHoverButtons.Add(row, new object());
        // Paint the face's TemplateBinding explicitly. Popup resource lookup
        // can otherwise resolve the general chrome button's brush.
        var blue = CreateHighlight();
        var white = new SolidColorBrush(Microsoft.UI.Colors.White);
        var clear = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        bool hover = false, keyboard = false;
        void Paint()
        {
            if (!row.IsEnabled || (!hover && !keyboard))
            {
                row.Background = clear;
                row.ClearValue(Control.ForegroundProperty);
                return;
            }
            if (UseCompactRows())
            {
                row.Background = blue;
                row.Foreground = white;
            }
            else
            {
                var system = new Windows.UI.ViewManagement.UISettings();
                row.Background = new SolidColorBrush(system.UIElementColor(Windows.UI.ViewManagement.UIElementType.Highlight));
                row.Foreground = new SolidColorBrush(system.UIElementColor(Windows.UI.ViewManagement.UIElementType.HighlightText));
            }
        }

        void SetHover(bool value)
        {
            if (hover == value) return;
            hover = value;
            Paint();
        }

        row.PointerEntered += (_, _) => SetHover(true);
        row.AddHandler(UIElement.PointerMovedEvent, new Microsoft.UI.Xaml.Input.PointerEventHandler((_, _) => SetHover(true)), true);
        row.PointerExited += (_, _) => SetHover(false);
        row.PointerCanceled += (_, _) => SetHover(false);
        row.Unloaded += (_, _) => { hover = keyboard = false; Paint(); };
        row.GotFocus += (_, _) => { keyboard = row.FocusState == FocusState.Keyboard; Paint(); };
        row.LostFocus += (_, _) => { keyboard = false; Paint(); };
        row.IsEnabledChanged += (_, _) => Paint();
    }

    internal static LinearGradientBrush CreateHighlight(bool pressed = false)
    {
        var brush = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 0) };
        brush.GradientStops.Add(new GradientStop { Offset = 0,
            Color = pressed ? Color.FromArgb(255, 7, 92, 186) : Color.FromArgb(255, 9, 108, 213) });
        brush.GradientStops.Add(new GradientStop { Offset = 1,
            Color = pressed ? Color.FromArgb(255, 0, 73, 171) : Color.FromArgb(255, 0, 86, 196) });
        return brush;
    }

    internal static bool IsStyledRow(object item) =>
        item is MenuFlyoutItemBase row && StyledRows.TryGetValue(row, out _);

    internal static FontIcon? CreateCommandIcon(string command)
    {
        var glyph = command.ToLowerInvariant() switch
        {
            "back" => "\uE72B",
            "forward" => "\uE72A",
            "reload" => "\uE72C",
            "undo" => "\uE7A7",
            "redo" => "\uE7A6",
            "cut" => "\uE8C6",
            "copy" or "copylinklocation" or "copyimage" or "copyimagelink" => "\uE8C8",
            "paste" or "pasteandmatchstyle" => "\uE77F",
            "selectall" => "\uE8B3",
            "openlinkinnewtab" or "openimageinnewtab" => "\uE8F4",
            "openlinkinnewwindow" or "openlinkinprivatewindow" => "\uE78B",
            "savelinkas" or "saveimageas" or "saveas" => "\uE74E",
            "print" => "\uE749",
            "favorite" => "\uE734",
            "readinglist" => "\uE82D",
            "pin" => "\uE718",
            "close" => "\uE8BB",
            "searchwebfor" or "searchweb" => "\uE721",
            "inspect" or "inspectelement" or "viewsource" => "\uE943",
            _ => null
        };
        return glyph is null ? null : new FontIcon { Glyph = glyph, FontSize = 12 };
    }

    internal static void ApplyRow(MenuFlyoutItemBase row)
    {
        if (row is MenuFlyoutSeparator || StyledRows.TryGetValue(row, out _)) return;
        StyledRows.Add(row, new object());
        var resources = row.Resources;
        foreach (var theme in new[] { "Default", "Light" })
        {
            var colors = new ResourceDictionary();
            foreach (var prefix in new[] { "MenuFlyoutItem", "ToggleMenuFlyoutItem", "MenuFlyoutSubItem" })
            {
                colors[prefix + "BackgroundPointerOver"] = CreateHighlight();
                colors[prefix + "BackgroundPressed"] = CreateHighlight(pressed: true);
                colors[prefix + "ForegroundPointerOver"] = new SolidColorBrush(Microsoft.UI.Colors.White);
                colors[prefix + "ForegroundPressed"] = new SolidColorBrush(Microsoft.UI.Colors.White);
                colors[prefix + "KeyboardAcceleratorTextForegroundPointerOver"] = new SolidColorBrush(Microsoft.UI.Colors.White);
                colors[prefix + "KeyboardAcceleratorTextForegroundPressed"] = new SolidColorBrush(Microsoft.UI.Colors.White);
            }
            if (resources.ThemeDictionaries.TryGetValue(theme, out var existing) && existing is ResourceDictionary current)
                current.MergedDictionaries.Add(colors);
            else resources.ThemeDictionaries[theme] = colors;
        }
        if (UseCompactRows())
        {
            row.MinHeight = 0;
            row.Height = row.MaxHeight = CompactRowHeight();
            row.Padding = new Thickness(8, 0, 8, 0);
            row.FontSize = 12;
            row.CornerRadius = new CornerRadius(HighlightRadius);
        }
        if (row is MenuFlyoutSubItem submenu)
            foreach (var child in submenu.Items)
                ApplyRow(child);
    }
}
