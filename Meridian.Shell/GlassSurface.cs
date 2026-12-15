using System.Runtime.CompilerServices;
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
    private sealed class PageTint { internal Color? Value; }
    private static readonly ConditionalWeakTable<Border, PageTint> AdaptiveTints = new();
    private static readonly ConditionalWeakTable<Border, ChromeLighting> ChromeLights = new();

    // Ambient color and the gentle reflection are separate layers. The reflected wash
    // follows the existing backdrop's visibility, leaving Start Page wallpaper exposed.
    internal static void ApplyChromeLighting(Grid root, Border backdrop, Border address, Border tabTrack,
        ElementTheme requestedTheme, Color? pageTint)
    {
        var light = ChromeLights.GetValue(backdrop, key => new ChromeLighting(root, key, address, tabTrack));
        light.SetPalette(requestedTheme, pageTint);
    }

    private sealed class ChromeLighting
    {
        private readonly Grid _root;
        private readonly Border _address;
        private readonly Border _track;
        private readonly Border _wash;
        private readonly SolidColorBrush _transparent = new(Colors.Transparent);
        private readonly UISettings _system = new();
        private ElementTheme _theme;
        private Color? _pageTint;
        private (bool Dark, bool HighContrast, bool Transparency, Color? Color)? _painted;

        internal ChromeLighting(Grid root, Border backdrop, Border address, Border tabTrack)
        {
            _root = root;
            _address = address;
            _track = tabTrack;
            _wash = new Border { IsHitTestVisible = false, Visibility = backdrop.Visibility };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetAccessibilityView(_wash,
                Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw);
            Grid.SetRow(_wash, Grid.GetRow(backdrop));
            Grid.SetRowSpan(_wash, Grid.GetRowSpan(backdrop));
            var index = root.Children.IndexOf(backdrop);
            root.Children.Insert(index < 0 ? 0 : index + 1, _wash);
            backdrop.RegisterPropertyChangedCallback(UIElement.VisibilityProperty,
                (_, _) => _wash.Visibility = backdrop.Visibility);
            root.ActualThemeChanged += (_, _) => Paint();

            // Unpackaged Windows configurations may not provide these notifications.
            // Unregister while this window is unloaded so a closed window is collectible.
            root.Loaded += (_, _) =>
            {
                try { _system.ColorValuesChanged += OnColorValuesChanged; } catch { }
                try { _system.AdvancedEffectsEnabledChanged += OnAdvancedEffectsChanged; } catch { }
                try { Accessibility.HighContrastChanged += OnHighContrastChanged; } catch { }
                Paint();
            };
            root.Unloaded += (_, _) =>
            {
                try { _system.ColorValuesChanged -= OnColorValuesChanged; } catch { }
                try { _system.AdvancedEffectsEnabledChanged -= OnAdvancedEffectsChanged; } catch { }
                try { Accessibility.HighContrastChanged -= OnHighContrastChanged; } catch { }
            };
        }

        internal void SetPalette(ElementTheme theme, Color? pageTint)
        {
            _theme = theme;
            _pageTint = pageTint;
            Paint();
        }

        private void OnColorValuesChanged(UISettings _, object args) => RequestPaint();
        private void OnAdvancedEffectsChanged(UISettings _, object args) => RequestPaint();
        private void OnHighContrastChanged(AccessibilitySettings _, object args) => RequestPaint();
        private void RequestPaint() => _root.DispatcherQueue.TryEnqueue(Paint);

        private void Paint()
        {
            var dark = (_theme == ElementTheme.Default ? _root.ActualTheme : _theme) == ElementTheme.Dark;
            var highContrast = false;
            var transparency = true;
            try { highContrast = Accessibility.HighContrast; } catch { }
            try { transparency = _system.AdvancedEffectsEnabled; } catch { }
            var state = (dark, highContrast, transparency, _pageTint);
            if (_painted == state) return;
            _painted = state;
            if (highContrast || !transparency)
            {
                _wash.Background = null;
                _address.Background = _transparent;
                var contrast = dark ? Colors.White : Colors.Black;
                if (highContrast)
                    try { contrast = _system.GetColorValue(UIColorType.Foreground); } catch { }
                _track.Background = new SolidColorBrush(Color.FromArgb(23, contrast.R, contrast.G, contrast.B));
                _track.BorderBrush = highContrast ? new SolidColorBrush(contrast) : _transparent;
                _track.BorderThickness = highContrast ? new Thickness(1) : new Thickness(0);
                _track.Opacity = 1;
                return;
            }

            var ambient = _pageTint ?? (dark ? Color.FromArgb(255, 65, 83, 111) : Color.FromArgb(255, 204, 225, 249));
            var specular = Mix(Colors.White, ambient, 0.20);
            var reflected = dark ? Mix(Colors.White, ambient, 0.46) : Mix(Colors.Black, ambient, 0.37);
            var recess = Mix(Colors.Black, ambient, 0.32);

            // A grazing highlight, a clear central field, and a dim return edge.
            // Keep the pass weak enough never to override the page palette or tab labels.
            _wash.Background = Vertical(
                (0.00, WithAlpha(specular, dark ? 23 : 46)),
                (0.15, WithAlpha(specular, dark ? 11 : 23)),
                (0.62, WithAlpha(recess, 0)),
                (0.97, WithAlpha(recess, dark ? 10 : 14)),
                (1.00, WithAlpha(specular, dark ? 13 : 24)));
            _address.Background = Vertical(
                (0.00, WithAlpha(specular, dark ? 19 : 45)),
                (0.45, WithAlpha(specular, dark ? 7 : 17)),
                (1.00, WithAlpha(recess, dark ? 17 : 12)));
            _track.Opacity = 1;
            _track.Background = Vertical(
                (0.00, WithAlpha(specular, dark ? 36 : 57)),
                (0.23, WithAlpha(reflected, dark ? 26 : 17)),
                (0.65, WithAlpha(reflected, dark ? 17 : 13)),
                (1.00, WithAlpha(recess, dark ? 42 : 26)));
            _track.BorderBrush = Vertical(
                (0.00, WithAlpha(specular, dark ? 70 : 118)),
                (0.40, WithAlpha(reflected, dark ? 35 : 22)),
                (1.00, WithAlpha(recess, dark ? 35 : 37)));
            _track.BorderThickness = new Thickness(0.75);
        }
    }

    private static LinearGradientBrush Vertical(params (double Offset, Color Color)[] stops)
    {
        var brush = new LinearGradientBrush
        {
            StartPoint = new Windows.Foundation.Point(0, 0),
            EndPoint = new Windows.Foundation.Point(0, 1)
        };
        foreach (var stop in stops) brush.GradientStops.Add(new GradientStop { Offset = stop.Offset, Color = stop.Color });
        return brush;
    }

    internal static byte[] RefractAmbientBand(byte[] row, int height)
    {
        var width = row.Length / 4;
        var pixels = new byte[row.Length * height];
        if (width == 0 || height < 1) return pixels;
        var span = Math.Max(1, width - 1);
        for (var y = 0; y < height; y++)
        {
            var v = (y + 0.5) / height;
            // A steeper top edge and softer return edge. Keep the page hue coherent:
            // the displacement and color separation are smaller than a source sample.
            var grazing = Math.Pow(1 - Math.Min(v, 1 - v) * 2, 3) * (v < 0.5 ? 1 : 0.52);
            for (var x = 0; x < width; x++)
            {
                var awayFromCenter = x * 2.0 / span - 1;
                var target = (y * width + x) * 4;
                for (var c = 0; c < 3; c++)
                {
                    var position = Math.Clamp(x - awayFromCenter * grazing * (0.73 + c * 0.10), 0, width - 1);
                    var first = (int)position;
                    var second = Math.Min(width - 1, first + 1);
                    var mix = position - first;
                    pixels[target + c] = (byte)Math.Round(row[first * 4 + c] * (1 - mix) + row[second * 4 + c] * mix);
                }
                pixels[target + 3] = 255;
            }
        }
        return pixels;
    }

    private static Color WithAlpha(Color color, int alpha) => Color.FromArgb((byte)alpha, color.R, color.G, color.B);

    private static Color Mix(Color start, Color end, double amount)
    {
        byte Blend(byte first, byte last) => (byte)Math.Round(first + (last - first) * amount);
        return Color.FromArgb(255, Blend(start.R, end.R), Blend(start.G, end.G), Blend(start.B, end.B));
    }

    public static void SetAdaptiveTint(Border surface, Color? tint, bool withShadow = true)
    {
        AdaptiveTints.GetValue(surface, _ => new PageTint()).Value = tint;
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
        var adaptiveTint = !isSidebar && AdaptiveTints.TryGetValue(surface, out var windowTint) ? windowTint.Value : null;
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
