using System.Runtime.CompilerServices;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Hosting;
using Windows.Foundation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Meridian.Shell;

public sealed partial class MainWindow
{
    private static readonly TimeSpan UtilityPopupReveal = MotionTokens.Extended(96);
    private readonly ConditionalWeakTable<Flyout, FrameworkElement> _utilityMotionSurfaces = new();
    private static readonly TimeSpan UtilityPopupExit = MotionTokens.Extended(118);
    private readonly ConditionalWeakTable<Flyout, UtilityCloseSlot> _utilityClosing = new();
    private readonly ConditionalWeakTable<FrameworkElement, UtilitySqueezeSlot> _utilitySqueezes = new();

    private sealed record UtilitySqueezeSlot(Visual Visual, InsetClip Clip, bool RevealsFromTop);
    private sealed class UtilityCloseSlot
    {
        public bool Closing;
        public bool WasHitTestVisible;
    }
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
            ResetUtilityClose(flyout, surface);
            StopUtilityReveal(surface);
            // WinUI's native opening transition can blend against an unpainted
            // popup target. Start fully painted; animate the controls instead.
            flyout.AreOpenCloseAnimationsEnabled = false;
        };
        flyout.Opened += (_, _) =>
        {
            if (!AllowsBrowserMotion()) return;
            if (ReferenceEquals(flyout, DownloadsFlyout))
            {
                if (!StartDownloadsSqueeze(surface, open: true))
                    _ = DispatcherQueue.TryEnqueue(() =>
                    {
                        if (flyout.IsOpen && AllowsBrowserMotion() && !_utilityClosing.TryGetValue(flyout, out _))
                            StartDownloadsSqueeze(surface, open: true);
                    });
            }
            else if (surface is Border { Child: FrameworkElement controls })
                MotionTokens.RevealChromeOpacity(controls, .90f, UtilityPopupReveal);
        };
        flyout.Closed += (_, _) =>
        {
            ResetUtilityClose(flyout, surface);
            StopUtilityReveal(surface);
        };
        MotionTokens.AttachWindowButtonFeedback(surface, Store);
    }

    // Only a deliberate toggle runs this presentation exit. Command dispatch,
    // light dismiss, re-anchoring and Escape still use WinUI's instant Hide.
    private void DismissUtilityPopupWithMotion(Flyout flyout)
    {
        if (!AllowsBrowserMotion() || !_utilityMotionSurfaces.TryGetValue(flyout, out var surface) ||
            !flyout.IsOpen || !surface.IsLoaded)
        {
            flyout.Hide();
            return;
        }
        if (_utilityClosing.TryGetValue(flyout, out _)) return;

        var slot = new UtilityCloseSlot { Closing = true, WasHitTestVisible = surface.IsHitTestVisible };
        _utilityClosing.Add(flyout, slot);
        surface.IsHitTestVisible = false;
        if (ReferenceEquals(flyout, DownloadsFlyout))
            StartDownloadsSqueeze(surface, open: false);
        MotionTokens.RevealChromeOpacity(surface, 1f, UtilityPopupExit, exit: true);
        _ = FinishUtilityCloseAsync(flyout, slot);
    }

    private async Task FinishUtilityCloseAsync(Flyout flyout, UtilityCloseSlot slot)
    {
        await Task.Delay(UtilityPopupExit);
        if (!slot.Closing) return;
        try { if (flyout.IsOpen) flyout.Hide(); }
        catch (Exception) { /* The window may have closed while the presentation finished. */ }
    }

    private void ResetUtilityClose(Flyout flyout, FrameworkElement surface)
    {
        if (!_utilityClosing.TryGetValue(flyout, out var slot)) return;
        slot.Closing = false;
        _utilityClosing.Remove(flyout);
        surface.IsHitTestVisible = slot.WasHitTestVisible;
    }

    private bool StartDownloadsSqueeze(FrameworkElement surface, bool open)
    {
        try
        {
            if (!surface.IsLoaded || surface.ActualWidth < 80) return false;
            var width = surface.ActualWidth;
            var withArrow = DownloadsArrowFill.Visibility == Visibility.Visible;
            double origin = withArrow ? width - 44 : width * .15;
            try
            {
                var anchor = withArrow ? DownloadsButton : SidebarDownloadsButton;
                var x = anchor.TransformToVisual(surface).TransformPoint(new Point(anchor.ActualWidth / 2, 0)).X;
                if (double.IsFinite(x) && x >= 0 && x <= width) origin = x;
            }
            catch { /* The popup can be on a different composition root. */ }
            return StartAnchoredPopupSqueeze(surface, width, origin, open ? UtilityPopupReveal : UtilityPopupExit, open);
        }
        catch { return false; }
    }

    private bool StartAnchoredPopupSqueeze(FrameworkElement surface, double width, double origin,
        TimeSpan duration, bool open, double revealHeight = 0)
    {
        try
        {
            if (!double.IsFinite(width) || width < 80) return false;
            StopUtilitySqueeze(surface);
            var visual = ElementCompositionPreview.GetElementVisual(surface);
            if (visual.Clip is not null) return false;
            var comp = visual.Compositor;
            var clip = comp.CreateInsetClip();
            origin = Math.Clamp(origin, 24, width - 24);
            var easeOut = MotionTokens.ChromeEase(comp);
            var easeIn = MotionTokens.ChromeExitEase(comp);

            ScalarKeyFrameAnimation MakeInset(float distance)
            {
                var animation = comp.CreateScalarKeyFrameAnimation();
                animation.Duration = duration;
                animation.StopBehavior = AnimationStopBehavior.SetToFinalValue;
                animation.InsertKeyFrame(0, open ? distance : 0);
                animation.InsertKeyFrame(.72f, open ? .35f : 1.5f, open ? easeOut : easeIn);
                animation.InsertKeyFrame(1, open ? 0 : distance, open ? easeOut : easeIn);
                return animation;
            }

            // Keep XAML hit-test geometry fixed. Preview cards uncover their
            // already-painted contents downward; Downloads still unfolds sideways.
            if (double.IsFinite(revealHeight) && revealHeight >= 40)
            {
                var bottom = (float)(revealHeight - 14);
                clip.BottomInset = open ? bottom : 0;
                visual.Clip = clip;
                _utilitySqueezes.Add(surface, new UtilitySqueezeSlot(visual, clip, RevealsFromTop: true));
                clip.StartAnimation("BottomInset", MakeInset(bottom));
                return true;
            }

            var left = (float)Math.Min(72, origin * .19);
            var right = (float)Math.Min(72, (width - origin) * .19);
            clip.LeftInset = open ? left : 0;
            clip.RightInset = open ? right : 0;
            visual.Clip = clip;
            _utilitySqueezes.Add(surface, new UtilitySqueezeSlot(visual, clip, RevealsFromTop: false));
            clip.StartAnimation("LeftInset", MakeInset(left));
            clip.StartAnimation("RightInset", MakeInset(right));
            return true;
        }
        catch
        {
            StopUtilitySqueeze(surface);
            return false;
        }
    }

    private void StopUtilitySqueeze(FrameworkElement surface)
    {
        if (!_utilitySqueezes.TryGetValue(surface, out var slot)) return;
        _utilitySqueezes.Remove(surface);
        try
        {
            if (slot.RevealsFromTop) slot.Clip.StopAnimation("BottomInset");
            else
            {
                slot.Clip.StopAnimation("LeftInset");
                slot.Clip.StopAnimation("RightInset");
            }
            if (ReferenceEquals(slot.Visual.Clip, slot.Clip)) slot.Visual.Clip = null;
        }
        catch { /* A native popup may already be detached. */ }
    }

    private void StopUtilityReveal(FrameworkElement surface)
    {
        StopUtilitySqueeze(surface);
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
        foreach (var (flyout, surface) in _utilityMotionSurfaces)
        {
            var pendingClose = _utilityClosing.TryGetValue(flyout, out _);
            ResetUtilityClose(flyout, surface);
            StopUtilityReveal(surface);
            if (pendingClose)
                try { flyout.Hide(); } catch { }
        }
        foreach (var (_, slot) in _contextMotionSurfaces)
            ResetContextPopupMotion(slot);
    }
}
