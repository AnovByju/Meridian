using System.Numerics;
using System.Runtime.CompilerServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.UI;
using Windows.UI.ViewManagement;

namespace Meridian.Shell;

/// <summary>Stable, sunlight-tinted base for the floating sidebar before optical sampling.</summary>
internal static class SidebarGlass
{
    private static readonly ConditionalWeakTable<XamlRoot, Material> Windows = new();
    private static readonly Lazy<AccessibilitySettings> Accessibility = new(() => new AccessibilitySettings());
    private static readonly Lazy<UISettings> SystemColors = new(() => new UISettings());

    internal static void Attach(Border panel, bool withShadow)
    {
        var material = new Material(panel, withShadow);
        panel.Loaded += (_, _) => material.Load();
        panel.Unloaded += (_, _) => material.Unload();
        panel.ActualThemeChanged += (_, _) => material.Refresh();
        material.Refresh();
        if (panel.IsLoaded) material.Load();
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
        private XamlRoot? _root;
        private bool _observingColors;
        private bool? _lastDark;
        private bool _lastHighContrast;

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
            // A same-theme optical image can remain in this window until the existing
            // navigation invalidation clears it. Visibility alone must not replace it.
            var keepImage = _lastDark == dark && !_lastHighContrast && !highContrast &&
                panel.Background is ImageBrush;
            _lastDark = dark;
            _lastHighContrast = highContrast;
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

                if (!keepImage) panel.Background = CreateOpeningFill(dark, tint);
                panel.BorderBrush = GlassSurface.CreatePanelRim(dark);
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

    // Paint independently of compositor backdrop acquisition. The opaque stops use
    // the same tone as DrawOpticalRim, so near-black pages can't darken an opening frame.
    private static LinearGradientBrush CreateOpeningFill(bool dark, Color tint)
    {
        var gradient = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0.86, 1) };
        var white = Color.FromArgb(255, 255, 255, 255);
        var shade = dark ? Color.FromArgb(255, 12, 18, 30) : Color.FromArgb(255, 221, 231, 246);
        gradient.GradientStops.Add(new GradientStop { Offset = 0, Color = Mix(tint, white, dark ? 0.045 : 0.22) });
        gradient.GradientStops.Add(new GradientStop { Offset = 0.53, Color = tint });
        gradient.GradientStops.Add(new GradientStop { Offset = 1, Color = Mix(tint, shade, 0.17) });
        return gradient;
    }

    internal static bool IsStableOpeningFill(Brush? brush) =>
        brush is ImageBrush ||
        brush is LinearGradientBrush gradient && gradient.GradientStops.Count >= 3 &&
            gradient.GradientStops.All(stop => stop.Color.A == 255) ||
        brush is SolidColorBrush { Color.A: 255 };
    // Limit the page-color contribution. A saturated or very bright site must not dictate
    // foreground contrast, and the solid fallback must remain readable without transparency.
    internal static (Color Tint, Color Fallback) CreateColors(bool dark, Color? page)
    {
        var tint = GlassSurface.PanelTone(dark);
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
