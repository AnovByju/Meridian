using System.Runtime.CompilerServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Meridian.Shell;

public sealed partial class MainWindow
{
    private static readonly TimeSpan UtilityPopupReveal = TimeSpan.FromMilliseconds(96);
    private readonly ConditionalWeakTable<Flyout, FrameworkElement> _utilityMotionSurfaces = new();
    private sealed class ContextPopupMotionSlot { public MenuFlyoutPresenter? Surface { get; set; } }
    private readonly ConditionalWeakTable<MenuFlyout, ContextPopupMotionSlot> _contextMotionSurfaces = new();

    private void InitializeUtilityPopupMotion()
    {
        RegisterUtilityPopupMotion(DownloadsFlyout, DownloadsPopupSurface);
        RegisterUtilityPopupMotion(HistoryFlyout, HistoryPopupSurface);
        if (ExtensionsFlyout.Content is FrameworkElement extensionSurface)
            RegisterUtilityPopupMotion(ExtensionsFlyout, extensionSurface);
    }

    private void RegisterUtilityPopupMotion(Flyout flyout, FrameworkElement surface)
    {
        if (_utilityMotionSurfaces.TryGetValue(flyout, out _)) return;
        _utilityMotionSurfaces.Add(flyout, surface);
        flyout.Opening += (_, _) =>
        {
            MotionTokens.StopChromeOpacity(surface);
            flyout.AreOpenCloseAnimationsEnabled = AllowsBrowserMotion();
        };
        flyout.Opened += (_, _) =>
        {
            if (AllowsBrowserMotion())
                MotionTokens.RevealChromeOpacity(surface, .92f, UtilityPopupReveal);
        };
        flyout.Closed += (_, _) => MotionTokens.StopChromeOpacity(surface);
    }

    private void RegisterContextPopupMotion(MenuFlyout menu)
    {
        if (_contextMotionSurfaces.TryGetValue(menu, out _)) return;
        var slot = new ContextPopupMotionSlot();
        _contextMotionSurfaces.Add(menu, slot);
        menu.Opening += (_, _) =>
        {
            ResetContextPopupMotion(slot);
            menu.AreOpenCloseAnimationsEnabled = AllowsBrowserMotion();
        };
        menu.Opened += (_, _) =>
        {
            if (!AllowsBrowserMotion()) return;
            // Use the menu's real XAML item parentage, not position or an
            // arbitrary open popup (Chrome can have several XamlRoots).
            foreach (var item in menu.Items)
            {
                for (DependencyObject? parent = VisualTreeHelper.GetParent(item); parent is not null;
                    parent = VisualTreeHelper.GetParent(parent))
                {
                    if (parent is not MenuFlyoutPresenter presenter) continue;
                    if (presenter.XamlRoot is not { } root || item.XamlRoot != root) break;
                    slot.Surface = presenter;
                    MotionTokens.RevealChromeOpacity(presenter, .92f, UtilityPopupReveal);
                    return;
                }
            }
        };
        menu.Closed += (_, _) => ResetContextPopupMotion(slot);
    }

    private static void ResetContextPopupMotion(ContextPopupMotionSlot slot)
    {
        if (slot.Surface is { } presenter) MotionTokens.StopChromeOpacity(presenter);
        slot.Surface = null;
    }

    private void RefreshUtilityPopupMotion(bool animate)
    {
        foreach (var (flyout, surface) in _utilityMotionSurfaces)
        {
            // The native flyout owns dismissal, hit testing and focus return;
            // never retain a popup or clone its contents for an exit frame.
            flyout.AreOpenCloseAnimationsEnabled = animate;
            if (!animate) MotionTokens.StopChromeOpacity(surface);
        }
        foreach (var (menu, slot) in _contextMotionSurfaces)
        {
            menu.AreOpenCloseAnimationsEnabled = animate;
            if (!animate) ResetContextPopupMotion(slot);
        }
    }

    private void StopUtilityPopupMotion()
    {
        foreach (var (_, surface) in _utilityMotionSurfaces)
            MotionTokens.StopChromeOpacity(surface);
        foreach (var (_, slot) in _contextMotionSurfaces)
            ResetContextPopupMotion(slot);
    }
}
