using System.Numerics;
using System.Runtime.CompilerServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.UI;
using Windows.UI.ViewManagement;

namespace Meridian.Shell;

/// <summary>Permanent painted base under the optional optical layer in the floating sidebar.</summary>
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

    // Use the color already sampled for this window’s chrome. Never capture another page
    // preview for the sidebar or share a page color between different profile windows.
    internal static void UpdatePageTint(Border toolbar, Color? tint)
    {
        if (toolbar.XamlRoot is not { } root || !Windows.TryGetValue(root, out var material) ||
            material.PageTint == tint) return;
        material.PageTint = tint;
        material.Refresh();
    }

    private sealed class Material(Border panel, bool withShadow)
    {
        internal Color? PageTint { get; set; }
        internal int TintStrength { get; set; } = 50;
        private XamlRoot? _root;
        private bool _observingColors;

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

        internal void Refresh()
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

                if (UseGaussian)
                {
                    var neutral = dark ? Color.FromArgb(255, 44, 45, 47) : Color.FromArgb(255, 244, 244, 245);
                    // Match the address lens, while retaining a restrained same-window page tint.
                    var tone = PageTint is { } page ? Mix(neutral, page, dark ? .17 : .12) : neutral;
                    if (panel.Background is not PopupGaussianBrush existing || existing.FallbackColor != tone || !existing.UseStrongerBackdrop || existing.TintStrength != TintStrength)
                        panel.Background = new PopupGaussianBrush { FallbackColor = tone, UseStrongerBackdrop = true, TintStrength = TintStrength };
                    panel.BorderBrush = CreateLensRim(dark, inset: false);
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

    internal static bool UseGaussian
    {
        get
        {
            try { return !Accessibility.Value.HighContrast && SystemColors.Value.AdvancedEffectsEnabled; }
            catch { return false; }
        }
    }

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
        brush is LinearGradientBrush gradient && gradient.GradientStops.Count >= 3 &&
            gradient.GradientStops.All(stop => stop.Color.A == 255) ||
        brush is SolidColorBrush { Color.A: 255 } or PopupGaussianBrush { FallbackColor.A: 255 };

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
