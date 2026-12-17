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
            StopUtilityReveal(surface);
            // WinUI's native opening transition can blend against an unpainted
            // popup target. Start fully painted; animate the controls instead.
            flyout.AreOpenCloseAnimationsEnabled = false;
        };
        flyout.Opened += (_, _) =>
        {
            if (AllowsBrowserMotion() && surface is Border { Child: FrameworkElement controls })
                MotionTokens.RevealChromeOpacity(controls, .90f, UtilityPopupReveal);
        };
        flyout.Closed += (_, _) => StopUtilityReveal(surface);
    }

    private static void StopUtilityReveal(FrameworkElement surface)
    {
        MotionTokens.StopChromeOpacity(surface);
        if (surface is Border { Child: FrameworkElement controls })
            MotionTokens.StopChromeOpacity(controls);
    }

    private void RegisterContextPopupMotion(MenuFlyout menu)
    {
        if (_contextMotionSurfaces.TryGetValue(menu, out _)) return;
        var slot = new ContextPopupMotionSlot();
        _contextMotionSurfaces.Add(menu, slot);
        menu.Opening += (_, _) =>
        {
            ResetContextPopupMotion(slot);
            menu.AreOpenCloseAnimationsEnabled = false;
        };
        menu.Opened += (_, _) =>
        {
            if (!AllowsBrowserMotion() || menu.SystemBackdrop is not null) return;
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
        // Opening applies policy while the native flyout is live. The weak
        // tables may still contain WinRT wrappers after their native popup has
        // been disposed, so activation must not read or write those wrappers.
        if (!animate) StopUtilityPopupMotion();
    }

    private void StopUtilityPopupMotion()
    {
        foreach (var (_, surface) in _utilityMotionSurfaces)
            StopUtilityReveal(surface);
        foreach (var (_, slot) in _contextMotionSurfaces)
            ResetContextPopupMotion(slot);
    }
}
