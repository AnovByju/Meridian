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
        if (IsSidebarVisible) RefreshOpticalSidebar();

        foreach (var (panel, binding) in _tintPopupBindings.ToArray())
            if (panel.IsLoaded && !((ReferenceEquals(panel, DownloadsPopupSurface) || ReferenceEquals(panel, HistoryPopupSurface)) && panel.Background is ImageBrush))
                ApplyPopupRustGlass(panel, binding.Theme, binding.HighContrast, binding.Bevel, binding.Stronger);

        if (_downloadsPopupOpen) QueueDownloadsPageFrost();
        if (_historyPopupOpen) QueueHistoryPageFrost();
        RefreshTabOverviewGlassTint();
        RefreshChromePopupAcrylic();
        PrepareNativeAddressPaint();
        if (_opticalPopup is { Child: Border addressPanel })
        {
            ApplyAddressMenuMaterial(addressPanel);
            if (_opticalPopup.IsOpen) QueueWebsiteSearchFrost(addressPanel);
        }
    }

    internal async Task<bool> VerifyGlassTintSurfaceResponseForTestAsync()
    {
        var old = _glassTintStrength;
        var wasOpen = IsSidebarVisible;
        var savedTint = SidebarGlass.ReadPageTint(SidebarPanel);
        var scratch = new Border();
        try
        {
            SetSidebarOpenWithMotion(true, animate: false);
            await Task.Delay(80);
            var theme = RootGrid.ActualTheme == ElementTheme.Light ? ElementTheme.Light : ElementTheme.Dark;
            ApplyGlassTintPreference(0);
            ApplyPopupRustGlass(scratch, theme, bevel: false);
            if (!OpticalGlassAllowed())
                return scratch.Background is SolidColorBrush &&
                    SidebarGlass.IsStableOpeningFill(SidebarPanel.Background) &&
                    !SidebarGlass.IsSingleTranslucentPane(SidebarPanel.Background);

            SidebarGlass.SetPageTint(SidebarPanel, Color.FromArgb(255, 32, 120, 170));
            if (scratch.Background is not PopupGaussianBrush { TintStrength: 0 } menuClear ||
                SidebarPanel.Background is not LinearGradientBrush paneClear ||
                !SidebarGlass.IsSingleTranslucentPane(paneClear) ||
                RootGrid.FindName("SidebarDockBacking") is not null ||
                SidebarSurfaceRoot.FindName("SidebarOpticalHost") is not null)
                return false;

            ApplyGlassTintPreference(100);
            SidebarGlass.SetPageTint(SidebarPanel, Color.FromArgb(255, 34, 125, 176));
            ApplyPopupRustGlass(scratch, theme, bevel: false);
            return scratch.Background is PopupGaussianBrush { TintStrength: 100 } menuTinted &&
                menuClear.BackdropContribution > menuTinted.BackdropContribution + .25f &&
                SidebarPanel.Background is LinearGradientBrush paneTinted &&
                SidebarGlass.IsSingleTranslucentPane(paneTinted) &&
                paneTinted.GradientStops[0].Color.A - paneClear.GradientStops[0].Color.A >= 40;
        }
        finally
        {
            SidebarGlass.SetPageTint(SidebarPanel, savedTint);
            ApplyGlassTintPreference(old);
            if (!wasOpen) SetSidebarOpenWithMotion(false, animate: false);
        }
    }

    private readonly ConditionalWeakTable<MenuFlyoutPresenter, ContextFrostSlot> _contextFrost = new();

    private sealed class ContextFrostSlot
    {
        public ContextFrostSlot() { }
        public (BrowserTab Tab, Uri Uri, ElementTheme Theme, int Tint)? Document;
        public long Revision;
    }

    private void ApplyContextGlassTint(MenuFlyoutPresenter presenter, ElementTheme theme)
    {
        // Only change the Rust Glass context style, not default/native menus.
        if (!_tintedContextMenus.TryGetValue(presenter, out _) && presenter.Background is not PopupGaussianBrush &&
            !presenter.Items.Any(ContextMenuAppearance.IsStyledRow)) return;
        if (!OpticalGlassAllowed() || _isHighContrast)
        {
            // Recover the native theme's solid fallback; never tint a high-contrast menu.
            if (_contextFrost.TryGetValue(presenter, out var prior)) { ++prior.Revision; prior.Document = null; }
            if (_tintedContextMenus.Remove(presenter)) presenter.ClearValue(Control.BackgroundProperty);
            return;
        }
        var dark = theme == ElementTheme.Dark;
        var neutral = dark ? Color.FromArgb(255, 44, 45, 47) : Color.FromArgb(255, 244, 244, 245);
        if (presenter.Background is not ImageBrush &&
            (presenter.Background is not PopupGaussianBrush current || current.TintStrength != _glassTintStrength || current.FallbackColor != neutral))
            presenter.Background = new PopupGaussianBrush { TintStrength = _glassTintStrength, FallbackColor = neutral };
        if (!_tintedContextMenus.TryGetValue(presenter, out _))
        {
            presenter.Padding = new Thickness(3);
            presenter.CornerRadius = new CornerRadius(12);
            foreach (var item in presenter.Items.OfType<MenuFlyoutItemBase>())
                ContextMenuAppearance.ApplyRow(item);
            _tintedContextMenus.Add(presenter, new object());
        }
        QueueContextMenuPageFrost(presenter, theme, neutral);
    }

    private async void QueueContextMenuPageFrost(MenuFlyoutPresenter presenter, ElementTheme theme, Color fallback)
    {
        if (ActiveTab is not { } tab || tab.Engine.State is not { IsLoading: false, Uri: { } uri } ||
            !presenter.IsLoaded || presenter.ActualWidth < 8 || presenter.ActualHeight < 8) return;
        var slot = _contextFrost.GetOrCreateValue(presenter);
        var spec = (tab, uri, theme, _glassTintStrength);
        if (slot.Document == spec) return;
        if (slot.Document is { } old && (old.Tab != tab || old.Uri != uri || old.Theme != theme))
            presenter.Background = new PopupGaussianBrush { TintStrength = _glassTintStrength, FallbackColor = fallback };
        slot.Document = spec;
        var revision = ++slot.Revision;
        await SetOpticalGlassAsync(presenter, () => slot.Revision == revision && presenter.IsLoaded &&
            presenter.XamlRoot == RootGrid.XamlRoot && OpticalGlassAllowed());
    }
}
