using Microsoft.UI;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;
using Windows.UI.ViewManagement;

namespace Meridian.Shell;

/// <summary>
/// Reusable acrylic and liquid-glass surfaces for toolbar and sidebar chrome.
/// </summary>
internal static class GlassSurface
{
    private static readonly AccessibilitySettings Accessibility = new();
    private static Color? _adaptiveTint;

    public static void SetAdaptiveTint(Border surface, Color? tint, bool withShadow = true)
    {
        _adaptiveTint = tint;
        Update(surface, withShadow, isSidebar: false);
        SidebarGlass.UpdatePageTint(surface, tint);
    }

    public static void ApplyLiquidGlass(Border surface, bool useSoftRim = false)
    {
        try
        {
            UpdateLiquidGlass(surface, useSoftRim);
            surface.ActualThemeChanged += (_, _) => UpdateLiquidGlass(surface, useSoftRim);
            try
            {
                Accessibility.HighContrastChanged += (_, _) =>
                    surface.DispatcherQueue.TryEnqueue(() => UpdateLiquidGlass(surface, useSoftRim));
            }
            catch
            {
                // HighContrastChanged is not supported in unpackaged WinUI 3 desktop apps.
            }
        }
        catch (Exception ex)
        {
            Diagnostics.Log("WARN", $"Liquid glass fallback to transparent surface: {ex.Message}");
            surface.Background = new SolidColorBrush(Colors.Transparent);
            surface.Shadow = null;
        }
    }

    public static void Apply(Border surface, bool withShadow = true, bool isSidebar = false)
    {
        if (isSidebar)
        {
            SidebarGlass.Attach(surface, withShadow);
            return;
        }

        try
        {
            Update(surface, withShadow, isSidebar);
            surface.ActualThemeChanged += (_, _) => Update(surface, withShadow, isSidebar);
            try
            {
                Accessibility.HighContrastChanged += (_, _) =>
                    surface.DispatcherQueue.TryEnqueue(() => Update(surface, withShadow, isSidebar));
            }
            catch
            {
                // HighContrastChanged is not supported in unpackaged WinUI 3 desktop apps.
            }
        }
        catch (Exception ex)
        {
            Diagnostics.Log("WARN", $"GlassSurface.Apply fallback to plain Mica: {ex.Message}");
            surface.Background = null;
            surface.Shadow = null;
        }
    }

    private static void Update(Border surface, bool withShadow, bool isSidebar)
    {
        bool highContrast = false;
        try { highContrast = Accessibility.HighContrast; } catch { }

        if (highContrast)
        {
            surface.Background = (Brush)Application.Current.Resources["ApplicationPageBackgroundThemeBrush"];
            surface.BorderBrush = (Brush)Application.Current.Resources["SystemControlForegroundBaseHighBrush"];
            surface.BorderThickness = isSidebar ? new Thickness(1) : new Thickness(0, 1, 0, 0);
            surface.Shadow = null;
            return;
        }

        var isDark = surface.ActualTheme == ElementTheme.Dark;
        var adaptiveTint = isSidebar ? null : _adaptiveTint;
        var hasAdaptiveTint = adaptiveTint.HasValue;
        var baseTint = adaptiveTint ??
            (isDark ? Color.FromArgb(255, 30, 34, 42) : Color.FromArgb(255, 242, 246, 250));

        var brush = new AcrylicBrush
        {
            TintColor = baseTint,
            TintOpacity = isSidebar
                ? isDark ? 0.52 : 0.62
                : hasAdaptiveTint ? 0.28 : isDark ? 0.22 : 0.28,
            TintLuminosityOpacity = isSidebar
                ? isDark ? 0.7 : 0.78
                : hasAdaptiveTint ? 0.48 : isDark ? 0.35 : 0.5,
            FallbackColor = hasAdaptiveTint
                ? baseTint
                : isDark ? Color.FromArgb(255, 32, 32, 34) : Color.FromArgb(255, 243, 243, 245)
        };

        surface.Background = brush;
        surface.BorderBrush = CreateGlassRim(isDark);
        surface.BorderThickness = isSidebar ? new Thickness(1) : new Thickness(0, 1, 0, 0);

        if (withShadow && surface.Shadow is null)
        {
            surface.Shadow = new ThemeShadow();
            surface.Translation = new System.Numerics.Vector3(0, 0, 4);
        }
    }

    private static void UpdateLiquidGlass(Border surface, bool useSoftRim)
    {
        bool highContrast = false;
        try { highContrast = Accessibility.HighContrast; } catch { }

        if (highContrast)
        {
            surface.Background = (Brush)Application.Current.Resources["ApplicationPageBackgroundThemeBrush"];
            surface.BorderBrush = (Brush)Application.Current.Resources["SystemControlForegroundBaseHighBrush"];
            surface.BorderThickness = new Thickness(1);
            return;
        }

        var isDark = surface.ActualTheme == ElementTheme.Dark;
        var fill = new LinearGradientBrush
        {
            StartPoint = new Windows.Foundation.Point(0, 0),
            EndPoint = new Windows.Foundation.Point(1, 1)
        };
        fill.GradientStops.Add(new GradientStop
        {
            Color = Color.FromArgb(useSoftRim ? (byte)20 : isDark ? (byte)42 : (byte)64, 255, 255, 255),
            Offset = 0
        });
        fill.GradientStops.Add(new GradientStop
        {
            Color = useSoftRim ? Color.FromArgb(9, 255, 255, 255) : Color.FromArgb(isDark ? (byte)18 : (byte)32, 180, 222, 255),
            Offset = 0.48
        });
        fill.GradientStops.Add(new GradientStop
        {
            Color = useSoftRim ? Color.FromArgb(35, 0, 0, 0) : Color.FromArgb(isDark ? (byte)28 : (byte)42, 136, 176, 255),
            Offset = 1
        });

        surface.Background = fill;
        surface.BorderBrush = useSoftRim
            ? new SolidColorBrush(isDark ? Color.FromArgb(45, 255, 255, 255) : Color.FromArgb(45, 0, 0, 0))
            : CreateGlassRim(isDark);
        surface.BorderThickness = new Thickness(1);
    }

    internal static Color PanelTone(bool dark) => dark
        ? Color.FromArgb(255, 29, 34, 43) : Color.FromArgb(255, 242, 245, 250);

    internal static AcrylicBrush CreatePanelFill(bool dark, Color tint, Color fallback) => new()
    {
        TintColor = tint,
        TintOpacity = 0.70,
        TintLuminosityOpacity = dark ? 0.64 : 0.74,
        FallbackColor = fallback
    };

    internal static LinearGradientBrush CreatePanelRim(bool dark)
    {
        var rim = new LinearGradientBrush
        {
            StartPoint = new Windows.Foundation.Point(0, 0),
            EndPoint = new Windows.Foundation.Point(1, 1)
        };
        rim.GradientStops.Add(new GradientStop { Offset = 0, Color = Color.FromArgb(dark ? (byte)111 : (byte)208, 255, 255, 255) });
        rim.GradientStops.Add(new GradientStop { Offset = 0.48, Color = Color.FromArgb(dark ? (byte)54 : (byte)115, 174, 197, 222) });
        rim.GradientStops.Add(new GradientStop { Offset = 1, Color = Color.FromArgb(dark ? (byte)71 : (byte)51, 67, 91, 122) });
        return rim;
    }

    private static LinearGradientBrush CreateGlassRim(bool isDark)
    {
        var rim = new LinearGradientBrush
        {
            StartPoint = new Windows.Foundation.Point(0, 0),
            EndPoint = new Windows.Foundation.Point(1, 1)
        };
        rim.GradientStops.Add(new GradientStop
        {
            Color = Color.FromArgb(isDark ? (byte)150 : (byte)190, 255, 255, 255),
            Offset = 0
        });
        rim.GradientStops.Add(new GradientStop
        {
            Color = Color.FromArgb(isDark ? (byte)88 : (byte)118, 128, 218, 255),
            Offset = 0.34
        });
        rim.GradientStops.Add(new GradientStop
        {
            Color = Color.FromArgb(isDark ? (byte)70 : (byte)92, 161, 143, 255),
            Offset = 0.7
        });
        rim.GradientStops.Add(new GradientStop
        {
            Color = Color.FromArgb(isDark ? (byte)135 : (byte)175, 255, 255, 255),
            Offset = 1
        });
        return rim;
    }
}
