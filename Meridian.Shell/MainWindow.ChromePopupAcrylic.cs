using System.Runtime.CompilerServices;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;

namespace Meridian.Shell;

public sealed partial class MainWindow
{
    private static readonly ConditionalWeakTable<XamlRoot, MainWindow> AcrylicMenuOwners = new();
    private readonly ConditionalWeakTable<MenuFlyout, UtilityDesktopAcrylicBackdrop> _contextAcrylic = new();
    private readonly ConditionalWeakTable<Popup, UtilityDesktopAcrylicBackdrop> _addressAcrylic = new();

    private void RegisterAcrylicMenuOwner()
    {
        if (RootGrid.XamlRoot is not { } root) return;
        AcrylicMenuOwners.Remove(root);
        AcrylicMenuOwners.Add(root, this);
    }

    internal static void PrepareContextMenuAcrylic(MenuFlyout menu, FrameworkElement target)
    {
        if (target.XamlRoot is { } root && AcrylicMenuOwners.TryGetValue(root, out var owner))
            owner.InitializeContextMenuAcrylic(menu);
    }

    private void OnStyledContextTargetLoaded(object sender, RoutedEventArgs args)
    {
        if (sender is FrameworkElement { ContextFlyout: MenuFlyout menu })
            InitializeContextMenuAcrylic(menu);
    }

    private void InitializeContextMenuAcrylic(MenuFlyout menu)
    {
        if (_contextAcrylic.TryGetValue(menu, out _) || !DesktopAcrylicController.IsSupported()) return;
        try
        {
            var material = new UtilityDesktopAcrylicBackdrop(() =>
            {
                _ = DispatcherQueue.TryEnqueue(() =>
                {
                    if (menu.IsOpen) RefreshChromePopupAcrylic();
                });
            });
            menu.SystemBackdrop = material;
            menu.ShouldConstrainToRootBounds = false;
            _contextAcrylic.Add(menu, material);
            ConfigureChromePopupAcrylic(material, AddressMenuTheme);
        }
        catch (Exception ex)
        {
            Diagnostics.Log("INFO", $"Context menu kept app material ({ex.GetType().Name}).");
        }
    }

    private void PrepareAddressPopupAcrylic(Popup popup)
    {
        if ((popup.IsOpen && popup.IsConstrainedToRootBounds) || _addressAcrylic.TryGetValue(popup, out _) || !DesktopAcrylicController.IsSupported()) return;
        try
        {
            var material = new UtilityDesktopAcrylicBackdrop(() =>
            {
                _ = DispatcherQueue.TryEnqueue(() =>
                {
                    if (ReferenceEquals(_opticalPopup, popup) && popup.IsOpen && popup.Child is Border panel)
                        ApplyAddressDesktopAcrylic(panel);
                });
            });
            // Keep the AutoSuggestBox popup's stock constraint/placement mode.
            // If it cannot host the controller, it retains the readable fallback.
            popup.SystemBackdrop = material;
            _addressAcrylic.Add(popup, material);
            ConfigureChromePopupAcrylic(material, AddressMenuTheme);
        }
        catch (Exception ex)
        {
            Diagnostics.Log("INFO", $"Address menu kept app material ({ex.GetType().Name}).");
        }
    }

    private bool ConfigureChromePopupAcrylic(UtilityDesktopAcrylicBackdrop material, ElementTheme theme)
    {
        var allowed = !_isHighContrast && OpticalGlassAllowed();
        material.Configure(theme, _glassTintStrength, allowed && IsUtilityPopupOwnerActive(0), _isHighContrast);
        return allowed;
    }

    private void ApplyAddressDesktopAcrylic(Border panel)
    {
        if (_opticalPopup is not { } popup || !ReferenceEquals(popup.Child, panel) ||
            !_addressAcrylic.TryGetValue(popup, out var material)) return;
        var theme = AddressMenuTheme;
        if (!ConfigureChromePopupAcrylic(material, theme))
        {
            ApplyPopupRustGlass(panel, theme, _isHighContrast, bevel: true);
            return;
        }
        var tone = ChromePopupAcrylicOverlay(theme, material);
        if (panel.Background is not SolidColorBrush current || current.Color != tone)
            panel.Background = new SolidColorBrush(tone);
    }

    private Windows.UI.Color ChromePopupAcrylicOverlay(ElementTheme theme, UtilityDesktopAcrylicBackdrop material)
    {
        var tone = UtilityDesktopAcrylicBackdrop.UtilityPopupNeutral(theme == ElementTheme.Dark);
        if (material.IsActive) tone.A = (byte)(35 + _glassTintStrength * 30 / 100);
        return tone;
    }

    private bool ApplyContextDesktopAcrylic(MenuFlyoutPresenter presenter, ElementTheme theme, Popup? popup)
    {
        // Root popup carries FlyoutBase.SystemBackdrop. The item check is for
        // WinUI builds that expose it on the flyout but not its projected Popup.
        var material = popup?.SystemBackdrop as UtilityDesktopAcrylicBackdrop;
        if (material is null)
        {
            foreach (var (menu, candidate) in _contextAcrylic)
            {
                if (!menu.IsOpen || menu.Items.Count == 0 || !presenter.Items.Contains(menu.Items[0])) continue;
                material = candidate;
                break;
            }
        }
        if (material is null) return false;
        if (!ConfigureChromePopupAcrylic(material, theme))
        {
            presenter.ClearValue(Control.BackgroundProperty);
            return true;
        }
        var tone = ChromePopupAcrylicOverlay(theme, material);
        if (presenter.Background is not SolidColorBrush current || current.Color != tone)
            presenter.Background = new SolidColorBrush(tone);
        return true;
    }

    private void RefreshChromePopupAcrylic()
    {
        if (_opticalPopup is { IsOpen: true, Child: Border panel }) ApplyAddressDesktopAcrylic(panel);
        if (RootGrid.XamlRoot is not { } root) return;
        try
        {
            foreach (var popup in VisualTreeHelper.GetOpenPopupsForXamlRoot(root))
                if (popup.IsOpen && popup.Child is { } child) SetMenuPresenterAppearance(child, AddressMenuTheme, 0, popup);
        }
        catch (InvalidOperationException) { /* Popup closed during enumeration. */ }
        catch (System.Runtime.InteropServices.COMException) { /* Native popup disconnected. */ }
    }
}
