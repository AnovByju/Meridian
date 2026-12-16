using System.Runtime.CompilerServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace Meridian.Shell;

public sealed partial class MainWindow
{
    private int _glassTintStrength = 50;
    private readonly ConditionalWeakTable<Border, TintPopupBinding> _tintPopupBindings = new();
    private readonly ConditionalWeakTable<MenuFlyoutPresenter, object> _tintedContextMenus = new();

    private sealed class TintPopupBinding
    {
        public TintPopupBinding() { }
        internal ElementTheme Theme;
        internal bool HighContrast, Bevel, Stronger;
    }

    internal void ApplyGlassTintPreference(int value)
    {
        value = Math.Clamp(value, 0, 100);
        if (value == _glassTintStrength) return;
        _glassTintStrength = value;
        SidebarGlass.SetTintStrength(SidebarPanel, value);
        RefreshSidebarLens();

        foreach (var (panel, binding) in _tintPopupBindings.ToArray())
            if (panel.IsLoaded)
                ApplyPopupRustGlass(panel, binding.Theme, binding.HighContrast, binding.Bevel, binding.Stronger);

        RefreshUtilityPopupAcrylicTint(value);
        RefreshTabOverviewGlassTint();
        if (RootGrid.XamlRoot is not { } root) return;
        try
        {
            foreach (var popup in VisualTreeHelper.GetOpenPopupsForXamlRoot(root))
                if (popup.IsOpen && popup.Child is { } child) SetMenuPresenterAppearance(child, AddressMenuTheme, 0);
        }
        catch (InvalidOperationException) { /* A flyout can close during material adjustment. */ }
        catch (System.Runtime.InteropServices.COMException) { /* A native popup target can disconnect. */ }
    }

    internal async Task<bool> VerifyGlassTintSurfaceResponseForTestAsync()
    {
        var old = _glassTintStrength;
        var wasOpen = IsSidebarVisible;
        var savedSceneTint = _sidebarSceneTint;
        var scratch = new Border();
        try
        {
            SetSidebarOpenWithMotion(true, animate: false);
            await Task.Delay(80);
            var theme = RootGrid.ActualTheme == ElementTheme.Light ? ElementTheme.Light : ElementTheme.Dark;
            ApplyGlassTintPreference(0);
            ApplyPopupRustGlass(scratch, theme, bevel: false);
            if (!OpticalGlassAllowed())
                return scratch.Background is SolidColorBrush && SidebarDockBacking.Opacity == 1;

            if (SidebarPanel.Background is not PopupGaussianBrush { TintStrength: 0 } sidebarClear ||
                scratch.Background is not PopupGaussianBrush { TintStrength: 0 } menuClear)
                return false;
            UpdateSidebarBackingTint(Color.FromArgb(255, 32, 120, 170));
            var backingClear = SidebarDockBacking.Opacity;
            if (_sidebarScene is not { Visibility: Visibility.Visible, IsHitTestVisible: false,
                Background: LinearGradientBrush sceneClear } ||
                sceneClear.GradientStops.Count != 4 ||
                sceneClear.GradientStops.Select(s => s.Color.R).Distinct().Count() < 3 ||
                sceneClear.GradientStops.Any(s => s.Color.R < 35))
                return false;

            ApplyGlassTintPreference(100);
            UpdateSidebarBackingTint(Color.FromArgb(255, 34, 125, 176));
            ApplyPopupRustGlass(scratch, theme, bevel: false);
            return SidebarPanel.Background is PopupGaussianBrush { TintStrength: 100 } sidebarTinted &&
                scratch.Background is PopupGaussianBrush { TintStrength: 100 } menuTinted &&
                sidebarClear.BackdropContribution > sidebarTinted.BackdropContribution + .25f &&
                menuClear.BackdropContribution > menuTinted.BackdropContribution + .25f &&
                SidebarDockBacking.Opacity > backingClear + .35 &&
                _sidebarScene?.Background is LinearGradientBrush sceneTinted &&
                sceneTinted.GradientStops[0].Color.A > sceneClear.GradientStops[0].Color.A;
        }
        finally
        {
            UpdateSidebarBackingTint(savedSceneTint);
            ApplyGlassTintPreference(old);
            if (!wasOpen) SetSidebarOpenWithMotion(false, animate: false);
        }
    }

    private void ApplyContextGlassTint(MenuFlyoutPresenter presenter, ElementTheme theme)
    {
        // Only change the Rust Glass context style, not default/native menus.
        if (!_tintedContextMenus.TryGetValue(presenter, out _) && presenter.Background is not PopupGaussianBrush) return;
        if (!OpticalGlassAllowed() || _isHighContrast)
        {
            // Recover the native theme's solid fallback; never tint a high-contrast menu.
            if (_tintedContextMenus.Remove(presenter)) presenter.ClearValue(Control.BackgroundProperty);
            return;
        }
        var dark = theme == ElementTheme.Dark;
        var neutral = dark ? Color.FromArgb(255, 44, 45, 47) : Color.FromArgb(255, 244, 244, 245);
        if (presenter.Background is PopupGaussianBrush current && current.TintStrength == _glassTintStrength && current.FallbackColor == neutral)
            return;
        presenter.Background = new PopupGaussianBrush { TintStrength = _glassTintStrength, FallbackColor = neutral };
        _tintedContextMenus.GetValue(presenter, _ => new object());
    }
}
