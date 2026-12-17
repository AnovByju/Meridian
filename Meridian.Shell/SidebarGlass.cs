using System.Numerics;
using System.Runtime.CompilerServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.UI;
using Windows.UI.ViewManagement;

namespace Meridian.Shell;

/// <summary>Single paint surface for the rounded sidebar pane.</summary>
internal static class SidebarGlass
{
    private static readonly ConditionalWeakTable<XamlRoot, Material> Windows = new();
    private static readonly ConditionalWeakTable<Border, Material> Panels = new();
    private static readonly Lazy<AccessibilitySettings> Accessibility = new(() => new AccessibilitySettings());
    private static readonly Lazy<UISettings> SystemColors = new(() => new UISettings());

    internal static void Attach(Border panel, bool withShadow)
    {
        var material = Panels.GetValue(panel, p => new Material(p, withShadow));
        panel.Loaded += (_, _) => material.Load();
        panel.Unloaded += (_, _) => material.Unload();
        panel.ActualThemeChanged += (_, _) => material.Refresh();
        material.Refresh();
        if (panel.IsLoaded) material.Load();
    }

    internal static void SetTintStrength(Border panel, int tint)
    {
        if (!Panels.TryGetValue(panel, out var material) || material.TintStrength == tint) return;
        material.TintStrength = tint;
        material.Refresh();
    }


    internal static void Refresh(Border panel, bool discardOpticalFrame = false)
    {
        if (Panels.TryGetValue(panel, out var material)) material.Refresh(discardOpticalFrame);
    }

    internal static void SetPageTint(Border panel, Color? tint)
    {
        if (Panels.TryGetValue(panel, out var material))
            SetMaterialPageTint(material, tint);
    }

    internal static Color? ReadPageTint(Border panel) =>
        Panels.TryGetValue(panel, out var material) ? material.PageTint : null;

    private static void SetMaterialPageTint(Material material, Color? tint)
    {
        if (material.PageTint == tint) return;
        material.PageTint = tint;
        material.Refresh();
    }

    // Use the color already sampled for this window’s chrome. Never capture another page
    // preview for the sidebar or share a page color between different profile windows.
    internal static void UpdatePageTint(Border toolbar, Color? tint)
    {
        if (toolbar.XamlRoot is { } root && Windows.TryGetValue(root, out var material))
            SetMaterialPageTint(material, tint);
    }

    private sealed class Material(Border panel, bool withShadow)
    {
        internal Color? PageTint { get; set; }
        internal int TintStrength { get; set; } = 50;
        private XamlRoot? _root;
        private bool _observingColors;
        private (bool Dark, int Strength, Color? Tint)? _paneRecipe;

        internal void Load()
        {
            if (panel.XamlRoot is { } root && !ReferenceEquals(_root, root))
            {
                if (_root is not null) Windows.Remove(_root);
                _root = root;
                Windows.Remove(root);
                Windows.Add(root, this);
            }
            if (!_observingColors)
            {
                try
                {
                    SystemColors.Value.ColorValuesChanged += OnColorsChanged;
                    _observingColors = true;
                }
                catch { /* Some unpackaged configurations do not expose this notification. */ }
            }
            Refresh();
        }

        internal void Unload()
        {
            if (_root is not null && Windows.TryGetValue(_root, out var registered) && ReferenceEquals(registered, this))
                Windows.Remove(_root);
            _root = null;
            if (!_observingColors) return;
            try { SystemColors.Value.ColorValuesChanged -= OnColorsChanged; }
            catch { }
            _observingColors = false;
        }

        private void OnColorsChanged(UISettings sender, object args) => panel.DispatcherQueue.TryEnqueue(() =>
        {
            if (panel.IsLoaded) Refresh();
        });

        internal void Refresh(bool discardOpticalFrame = false)
        {
            var dark = panel.ActualTheme == ElementTheme.Dark;
            var highContrast = false;
            try { highContrast = Accessibility.Value.HighContrast; }
            catch { }

            var (tint, fallback) = CreateColors(dark, PageTint);
            try
            {
                panel.BorderThickness = new Thickness(1);
                if (highContrast)
                {
                    panel.Background = new SolidColorBrush(SystemColors.Value.GetColorValue(UIColorType.Background));
                    panel.BorderBrush = new SolidColorBrush(SystemColors.Value.GetColorValue(UIColorType.Foreground));
                    panel.Shadow = null;
                    panel.Translation = Vector3.Zero;
                    return;
                }

                if (UseTransparency)
                {
                    var recipe = (dark, TintStrength, PageTint);
                    if (discardOpticalFrame || _paneRecipe != recipe || !IsSingleTranslucentPane(panel.Background))
                    {
                        _paneRecipe = recipe;
                        panel.Background = CreateSinglePaneFill(dark, TintStrength, PageTint);
                        panel.BorderBrush = CreateLensRim(dark, inset: false);
                    }
                }
                else
                {
                    ApplyStableFill(panel, dark, tint);
                    panel.BorderBrush = GlassSurface.CreatePanelRim(dark);
                }
                if (withShadow)
                {
                    panel.Shadow ??= new ThemeShadow();
                    panel.Translation = new Vector3(0, 0, 8);
                }
            }
            catch (Exception ex)
            {
                panel.Background = new SolidColorBrush(fallback);
                panel.BorderBrush = new SolidColorBrush(dark
                    ? Color.FromArgb(100, 255, 255, 255) : Color.FromArgb(65, 0, 0, 0));
                panel.Shadow = null;
                panel.Translation = Vector3.Zero;
                Diagnostics.Log("WARN", $"Sidebar material fell back to a solid surface: {ex.GetType().Name}");
            }
        }
    }

    internal static bool UseTransparency
    {
        get
        {
            try { return !Accessibility.Value.HighContrast && SystemColors.Value.AdvancedEffectsEnabled; }
            catch { return false; }
        }
    }


    // One translucent XAML fill, rather than glazing an opaque blur with another
    // gradient. The Start Page's own wallpaper can show through where its viewport
    // extends under the dock. No page imagery is copied.
    internal static LinearGradientBrush CreateSinglePaneFill(bool dark, int strength, Color? pageTint)
    {
        var level = Math.Clamp(strength, 0, 100) / 100d;
        var darkestReadable = dark ? 188 : 176;
        var alpha = (byte)Math.Round(darkestReadable + level * (232 - darkestReadable));
        var fill = new LinearGradientBrush { StartPoint = new Point(.04, .03), EndPoint = new Point(.94, .97) };
        void Stop(double offset, byte r, byte g, byte b, double pageWeight)
        {
            byte Tone(byte n, byte site)
            {
                var siteTone = dark ? Math.Clamp((int)site, 24, 67) : Math.Clamp((int)site, 211, 255);
                return (byte)Math.Round(n + (siteTone - n) * pageWeight * (1 - .55 * level));
            }
            var site = pageTint ?? Color.FromArgb(255, r, g, b);
            fill.GradientStops.Add(new GradientStop
            {
                Offset = offset, Color = Color.FromArgb(alpha, Tone(r, site.R), Tone(g, site.G), Tone(b, site.B))
            });
        }

        if (dark)
        {
            Stop(0, 48, 51, 59, .28);
            Stop(.43, 36, 40, 48, .22);
            Stop(1, 31, 34, 42, .24);
        }
        else
        {
            Stop(0, 253, 253, 254, .35);
            Stop(.49, 239, 241, 246, .24);
            Stop(1, 226, 231, 237, .31);
        }
        return fill;
    }

    internal static bool IsSingleTranslucentPane(Brush? brush) =>
        brush is ImageBrush || brush is LinearGradientBrush { GradientStops.Count: 3 } stops &&
        stops.GradientStops.All(s => s.Color.A is >= 176 and <= 232);

    internal static LinearGradientBrush CreateLensRim(bool dark, bool inset)
    {
        var brush = new LinearGradientBrush { StartPoint = new Point(.10, 0), EndPoint = new Point(.89, 1) };
        void Stop(double offset, byte alphaDark, byte alphaLight, byte r, byte g, byte b) =>
            brush.GradientStops.Add(new GradientStop { Offset = offset, Color = Color.FromArgb(dark ? alphaDark : alphaLight, r, g, b) });
        if (inset)
        {
            Stop(0, 103, 166, 255, 255, 255);
            Stop(.29, 25, 59, 252, 252, 253);
            Stop(.65, 35, 43, 48, 51, 55);
            Stop(1, 62, 120, 255, 255, 255);
        }
        else
        {
            Stop(0, 166, 235, 255, 255, 255);
            Stop(.28, 84, 144, 228, 231, 235);
            Stop(.68, 108, 104, 77, 78, 82);
            Stop(1, 125, 158, 232, 233, 235);
        }
        return brush;
    }

    // Never show the sharp live page behind the sidebar controls.
    private static void ApplyStableFill(Border panel, bool dark, Color tint)
    {
        var white = Color.FromArgb(255, 255, 255, 255);
        var shade = dark ? Color.FromArgb(255, 36, 38, 43) : Color.FromArgb(255, 225, 229, 235);
        var top = Mix(tint, white, dark ? 0.045 : 0.22);
        var bottom = Mix(tint, shade, 0.17);
        if (panel.Background is LinearGradientBrush old && old.GradientStops.Count == 3)
        {
            // Keep this brush attached across tab/theme changes and optical uploads.
            old.GradientStops[0].Color = top;
            old.GradientStops[1].Color = tint;
            old.GradientStops[2].Color = bottom;
            return;
        }
        var gradient = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0.86, 1) };
        gradient.GradientStops.Add(new GradientStop { Offset = 0, Color = top });
        gradient.GradientStops.Add(new GradientStop { Offset = 0.53, Color = tint });
        gradient.GradientStops.Add(new GradientStop { Offset = 1, Color = bottom });
        panel.Background = gradient;
    }

    internal static bool IsStableOpeningFill(Brush? brush) =>
        IsSingleTranslucentPane(brush) ||
        brush is LinearGradientBrush gradient && gradient.GradientStops.Count >= 3 &&
            gradient.GradientStops.All(stop => stop.Color.A == 255) || brush is SolidColorBrush { Color.A: 255 };

    // Limit the page-color contribution. A saturated or very bright site must not dictate
    // foreground contrast, and the solid fallback must remain readable without transparency.
    internal static (Color Tint, Color Fallback) CreateColors(bool dark, Color? page)
    {
        var tint = dark ? Color.FromArgb(255, 55, 57, 61) : Color.FromArgb(255, 241, 242, 244);
        var fallback = tint;
        return page is { } color
            ? (Mix(tint, color, dark ? 0.11 : 0.08), Mix(fallback, color, dark ? 0.08 : 0.05))
            : (tint, fallback);
    }

    private static Color Mix(Color start, Color end, double amount)
    {
        byte At(byte a, byte b) => (byte)Math.Round(a + (b - a) * amount);
        return Color.FromArgb(255, At(start.R, end.R), At(start.G, end.G), At(start.B, end.B));
    }

}
