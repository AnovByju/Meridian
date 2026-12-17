using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Microsoft.UI.Composition;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace Meridian.Shell;

// The popup is a separate native window. Its OS backdrop can sample the
// app window behind it, including an external WebView2 compositor surface,
// without Meridian asking for a bitmap or copying any desktop pixels.
internal sealed class UtilityDesktopAcrylicBackdrop(Action changed) : SystemBackdrop
{
    private DesktopAcrylicController? _controller;
    private SystemBackdropConfiguration? _configuration;
    private bool _targetAdded;
    private bool _dark;
    private bool _ownerInputActive;
    private bool _highContrast;
    private bool _downloadsGlass;
    private Color? _pageTint;
    private int _strength = 50;

    internal bool IsActive => _targetAdded && _controller?.State == SystemBackdropState.Active;

    internal void Configure(ElementTheme theme, int strength, bool ownerInputActive, bool highContrast, bool downloadsGlass = false, Color? pageTint = null)
    {
        bool dark = theme == ElementTheme.Dark;
        int bounded = Math.Clamp(strength, 0, 100);
        if (dark == _dark && bounded == _strength && ownerInputActive == _ownerInputActive && highContrast == _highContrast && downloadsGlass == _downloadsGlass && pageTint == _pageTint) return;
        _dark = dark;
        _strength = bounded;
        _ownerInputActive = ownerInputActive;
        _highContrast = highContrast;
        _downloadsGlass = downloadsGlass;
        _pageTint = pageTint;
        ApplyAppearance();
    }

    protected override void OnTargetConnected(ICompositionSupportsSystemBackdrop target, XamlRoot root)
    {
        base.OnTargetConnected(target, root);
        try
        {
            if (!DesktopAcrylicController.IsSupported()) return;
            // Native Flyouts intentionally do not activate their own HWND.
            // Use the owning app window rather than the popup target focus.
            _configuration = new SystemBackdropConfiguration();
            _controller = new DesktopAcrylicController();
            _controller.StateChanged += (_, _) => changed();
            ApplyAppearance();
            _controller.SetSystemBackdropConfiguration(_configuration);
            _targetAdded = _controller.AddSystemBackdropTarget(target);
        }
        catch (Exception ex)
        {
            Disconnect();
            Diagnostics.Log("INFO", $"Utility acrylic unavailable, using solid material ({ex.GetType().Name}).");
        }
        finally { changed(); }
    }

    protected override void OnTargetDisconnected(ICompositionSupportsSystemBackdrop target)
    {
        Disconnect();
        base.OnTargetDisconnected(target);
        changed();
    }

    private void Disconnect()
    {
        _targetAdded = false;
        _configuration = null;
        var controller = _controller;
        _controller = null;
        controller?.Dispose();
    }

    private void ApplyAppearance()
    {
        if (_controller is not { } controller) return;
        if (_configuration is { } configuration)
        {
            configuration.Theme = _dark ? SystemBackdropTheme.Dark : SystemBackdropTheme.Light;
            configuration.IsHighContrast = _highContrast;
            configuration.IsInputActive = _ownerInputActive;
        }
        var amount = _strength / 100f;
        controller.TintColor = _dark ? Color.FromArgb(255, 32, 33, 36) : Color.FromArgb(255, 247, 248, 249);
        if (_downloadsGlass)
            controller.TintColor = DownloadsGlassTone(_dark, _pageTint);
        controller.FallbackColor = UtilityPopupNeutral(_dark);
        controller.TintOpacity = _downloadsGlass ? .12f + .29f * amount : .17f + .36f * amount;
        controller.LuminosityOpacity = _downloadsGlass
            ? (_dark ? .53f : .63f) + .17f * amount
            : (_dark ? .58f : .66f) + .18f * amount;
    }

    // Windows fixes the Desktop Acrylic blur radius. A restrained neutral overlay
    // leaves the backdrop visible without dropping the readable tint.
    internal static byte ForegroundTintAlpha(int strength) => (byte)(29 + Math.Clamp(strength, 0, 100) * 32 / 100);

    internal static Color DownloadsGlassTone(bool dark, Color? pageTint)
    {
        var neutral = dark ? Color.FromArgb(255, 32, 34, 38) : UtilityPopupNeutral(false);
        if (pageTint is not { } tint) return neutral;
        // Keep the wallpaper hue, but limit how much it can move the text's background.
        byte Blend(byte basis, byte channel) =>
            (byte)Math.Round(basis + (channel - basis) * (dark ? .42 : .26));
        return Color.FromArgb(255, Blend(neutral.R, tint.R), Blend(neutral.G, tint.G), Blend(neutral.B, tint.B));
    }

    internal static Color UtilityPopupNeutral(bool dark) => dark
        ? Color.FromArgb(255, 51, 52, 55) : Color.FromArgb(255, 244, 244, 245);
}

public sealed partial class MainWindow
{
    private sealed record UtilityAcrylicSlot(Border Panel, UtilityDesktopAcrylicBackdrop Material, nint OwnerHwnd);
    private readonly ConditionalWeakTable<Flyout, UtilityAcrylicSlot> _utilityPopupBackdrops = new();
    private int _utilityPopupAcrylicStrength = 50;
    private bool _utilityPopupOwnerActive = true;

    private void InitializeUtilityPopupBackdrops()
    {
        InitializeUtilityPopupBackdrop(DownloadsFlyout, DownloadsPopupSurface);
        InitializeUtilityPopupBackdrop(HistoryFlyout, HistoryPopupSurface);
        Activated += (_, args) => UpdateUtilityPopupOwnerActivation(args.WindowActivationState != WindowActivationState.Deactivated);
    }

    // Register before the first ShowAt. WinUI doesn't let an already-open native
    // flyout change whether it has a separately composed window.
    private void InitializeUtilityPopupBackdrop(Flyout flyout, Border surface, nint ownerHwnd = 0)
    {
        if (_utilityPopupBackdrops.TryGetValue(flyout, out _)) return;
        try
        {
            if (!DesktopAcrylicController.IsSupported()) return;
            UtilityDesktopAcrylicBackdrop material = new(() =>
            {
                _ = DispatcherQueue.TryEnqueue(() =>
                {
                    if (surface.XamlRoot is not null)
                        ApplyUtilityPopupAcrylic(flyout, surface, surface.RequestedTheme, _isHighContrast);
                });
            });
            flyout.ShouldConstrainToRootBounds = false;
            flyout.SystemBackdrop = material;
            _utilityPopupBackdrops.Add(flyout, new(surface, material, ownerHwnd));
        }
        catch (Exception ex)
        {
            Diagnostics.Log("INFO", $"Utility flyout kept app material ({ex.GetType().Name}).");
        }
    }

    // Called after the usual popup paint. Never expose the uninitialized OS
    // backdrop: only the Active state permits a translucent panel overlay.
    private void ApplyUtilityPopupAcrylic(Flyout flyout, Border panel, ElementTheme theme, bool highContrast)
    {
        if (!_utilityPopupBackdrops.TryGetValue(flyout, out var native) || !ReferenceEquals(native.Panel, panel))
            return;
        var effectsAllowed = !highContrast && OpticalGlassAllowed();
        var downloadsGlass = ReferenceEquals(flyout, DownloadsFlyout) || ReferenceEquals(flyout, HistoryFlyout);
        if (downloadsGlass && effectsAllowed && panel.Background is ImageBrush) return;
        var dark = theme == ElementTheme.Dark;
        var pageTint = downloadsGlass && effectsAllowed ? GetUtilityBackdropTint(dark) : null;
        native.Material.Configure(theme, _utilityPopupAcrylicStrength,
            effectsAllowed && IsUtilityPopupOwnerActive(native.OwnerHwnd), highContrast, downloadsGlass, pageTint);
        if (!effectsAllowed)
        {
            ApplyPopupRustGlass(panel, theme, highContrast);
            return;
        }


        var tone = UtilityDesktopAcrylicBackdrop.UtilityPopupNeutral(dark);
        if (native.Material.IsActive)
        {
            if (downloadsGlass)
                tone = UtilityDesktopAcrylicBackdrop.DownloadsGlassTone(dark, pageTint);
            tone.A = downloadsGlass
                ? (byte)(17 + _utilityPopupAcrylicStrength * 31 / 100)
                : UtilityDesktopAcrylicBackdrop.ForegroundTintAlpha(_utilityPopupAcrylicStrength);
        }
        if (panel.Background is not SolidColorBrush previous || previous.Color != tone)
            panel.Background = new SolidColorBrush(tone);
    }

    private bool IsUtilityPopupOwnerActive(nint ownerHwnd)
    {
        if (ownerHwnd == 0) return _utilityPopupOwnerActive;
        // Settings can own an Extensions flyout while the main window is
        // inactive. Native popup HWNDs themselves ordinarily don't activate.
        var window = GetUtilityForegroundWindow();
        for (var i = 0; i < 8 && window != 0; i++, window = GetUtilityOwnerWindow(window, 4))
            if (window == ownerHwnd) return true;
        return false;
    }

    [DllImport("user32.dll", EntryPoint = "GetForegroundWindow")]
    private static extern nint GetUtilityForegroundWindow();

    [DllImport("user32.dll", EntryPoint = "GetWindow")]
    private static extern nint GetUtilityOwnerWindow(nint window, uint command);

    private void UpdateUtilityPopupOwnerActivation(bool active)
    {
        _utilityPopupOwnerActive = active;
        RefreshUtilityPopupAcrylicTint(_utilityPopupAcrylicStrength);
        RefreshChromePopupAcrylic();
    }

    private void RefreshUtilityPopupAcrylicTint(int strength)
    {
        _utilityPopupAcrylicStrength = Math.Clamp(strength, 0, 100);
        foreach (var (flyout, native) in _utilityPopupBackdrops)
            ApplyUtilityPopupAcrylic(flyout, native.Panel, native.Panel.RequestedTheme, _isHighContrast);
    }
}
