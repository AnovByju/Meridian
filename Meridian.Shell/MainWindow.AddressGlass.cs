using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.UI;
using Windows.UI.ViewManagement;

namespace Meridian.Shell;

public sealed partial class MainWindow
{
    private readonly TranslateTransform _addressPopupOffset = new();
    private bool _addressPopupPlacementQueued;
    private bool _addressLayoutObserved;

    // A web page can tint the top-bar controls but not the suggestion menu.
    // Its light/dark choice follows Appearance (or Windows when set to System).
    private ElementTheme AddressMenuTheme => RootGrid.RequestedTheme switch
    {
        ElementTheme.Light => ElementTheme.Light,
        ElementTheme.Dark => ElementTheme.Dark,
        _ => RootGrid.ActualTheme == ElementTheme.Dark ? ElementTheme.Dark : ElementTheme.Light
    };

    private long _chromeMenuThemeTick = long.MinValue / 2;

    private void InitializeChromeMenuAppearance()
    {
        PrepareNativeAddressPaint();
        RootGrid.ActualThemeChanged += (_, _) => PrepareNativeAddressPaint();
        AddressBar.Loaded += (_, _) => ObserveOpticalPopup();
        AddressBar.GotFocus += (_, _) => PrepareNativeAddressPaint();
        RootGrid.LayoutUpdated += (_, _) =>
        {
            var now = Environment.TickCount64;
            if (now - _chromeMenuThemeTick < 60 || RootGrid.XamlRoot is not { } root) return;
            _chromeMenuThemeTick = now;
            try
            {
                foreach (var popup in VisualTreeHelper.GetOpenPopupsForXamlRoot(root))
                    if (popup.IsOpen && popup.Child is { } child) SetMenuPresenterAppearance(child, AddressMenuTheme, 0);
            }
            catch (Exception) { /* A native popup may be closing during the layout pass. */ }
        };
    }

    private static void SetMenuPresenterAppearance(DependencyObject node, ElementTheme theme, int depth)
    {
        if (depth > 4) return;
        if (node is MenuFlyoutPresenter presenter)
        {
            if (presenter.RequestedTheme != theme) presenter.RequestedTheme = theme;
            return;
        }
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
            SetMenuPresenterAppearance(VisualTreeHelper.GetChild(node, i), theme, depth + 1);
    }

    private void ApplyAddressMenuMaterial(Border panel)
    {
        var dark = AddressMenuTheme == ElementTheme.Dark;
        panel.RequestedTheme = AddressMenuTheme;
        panel.CornerRadius = AddressFieldBorder.CornerRadius;
        panel.Padding = new Thickness(8, 8, 8, 8);
        panel.BorderThickness = new Thickness(1);
        var highContrast = _isHighContrast;
        try { highContrast |= new AccessibilitySettings().HighContrast; } catch { }
        var neutral = dark ? Color.FromArgb(255, 44, 45, 47) : Color.FromArgb(255, 244, 244, 245);
        if (highContrast || !OpticalGlassAllowed())
        {
            SetAddressLensDepth(panel, enabled: false, dark);
            var ui = highContrast ? new UISettings() : null;
            panel.Background = new SolidColorBrush(ui?.GetColorValue(UIColorType.Background) ?? neutral);
            panel.BorderBrush = new SolidColorBrush(ui?.GetColorValue(UIColorType.Foreground) ??
                (dark ? Color.FromArgb(255, 105, 106, 109) : Color.FromArgb(255, 157, 158, 160)));
            return;
        }

        // Preserve first-paint fallback until the same live Gaussian connects,
        // and avoid replacing its compositor input when a reused popup opens.
        if (panel.Background is not PopupGaussianBrush glass || !glass.FallbackColor.Equals(neutral))
            panel.Background = new PopupGaussianBrush { FallbackColor = neutral };
        var rim = new LinearGradientBrush { StartPoint = new Point(.08, 0), EndPoint = new Point(.91, 1) };
        rim.GradientStops.Add(new GradientStop { Offset = 0, Color = Color.FromArgb(dark ? (byte)176 : (byte)247, 255, 255, 255) });
        rim.GradientStops.Add(new GradientStop { Offset = .28, Color = Color.FromArgb(dark ? (byte)91 : (byte)155, 228, 231, 235) });
        rim.GradientStops.Add(new GradientStop { Offset = .68, Color = Color.FromArgb(dark ? (byte)120 : (byte)112, 77, 78, 82) });
        rim.GradientStops.Add(new GradientStop { Offset = 1, Color = Color.FromArgb(dark ? (byte)133 : (byte)173, 232, 233, 235) });
        panel.BorderBrush = rim;
        SetAddressLensDepth(panel, enabled: true, dark);
    }

    private void PrepareNativeAddressPaint()
    {
        // AutoSuggestBox is sealed and can instantiate its flyout just before
        // Opened. Update the template's brush in place before it can draw.
        // Both normal dictionaries follow Appearance even when the address
        // editor itself temporarily follows the active site's color scheme.
        var wanted = CreateAddressFirstPaint(AddressMenuTheme == ElementTheme.Dark, OpticalGlassAllowed());
        foreach (var key in new[] { "Default", "Light" })
        {
            if (!AddressBar.Resources.ThemeDictionaries.TryGetValue(key, out var item) ||
                item is not ResourceDictionary dictionary ||
                !dictionary.TryGetValue("AutoSuggestBoxSuggestionsListBackground", out var value) ||
                value is not LinearGradientBrush native) continue;
            for (var i = 0; i < Math.Min(native.GradientStops.Count, wanted.GradientStops.Count); i++)
                native.GradientStops[i].Color = wanted.GradientStops[i].Color;
        }
    }

    internal static bool VerifyAddressFrostAlphaForTest() => new[] { false, true }.All(dark =>
    {
        var translucent = CreateAddressFirstPaint(dark, translucency: true).GradientStops;
        var fallback = CreateAddressFirstPaint(dark, translucency: false).GradientStops;
        return translucent.Count == 3 && translucent.All(stop => stop.Color.A is >= 242 and < 255 && Math.Abs(stop.Color.R - stop.Color.B) <= 3) &&
            translucent[1].Color.A < translucent[0].Color.A &&
            fallback.All(stop => stop.Color.A == 255);
    });

    private static LinearGradientBrush CreateAddressFirstPaint(bool dark, bool translucency)
    {
        byte Alpha(byte value) => translucency ? value : (byte)255;
        var brush = new LinearGradientBrush { StartPoint = new Point(0.0, 0.0), EndPoint = new Point(.69, 1) };
        // Keep enough tint for stable text contrast even over bright or dark
        // pages, with a lighter edge and a softer translucent center.
        brush.GradientStops.Add(new GradientStop { Offset = 0, Color = dark
            ? Color.FromArgb(Alpha(248), 62, 63, 65) : Color.FromArgb(Alpha(248), 253, 254, 254) });
        brush.GradientStops.Add(new GradientStop { Offset = .43, Color = dark
            ? Color.FromArgb(Alpha(242), 46, 47, 49) : Color.FromArgb(Alpha(242), 246, 246, 247) });
        brush.GradientStops.Add(new GradientStop { Offset = 1, Color = dark
            ? Color.FromArgb(Alpha(246), 38, 39, 41) : Color.FromArgb(Alpha(246), 232, 233, 234) });
        return brush;
    }

    internal static double AddressMenuWidth(double addressWidth, double windowWidth, double? center = null)
    {
        const double inset = 8, expansion = 32;
        var axis = Math.Clamp(center ?? windowWidth / 2, inset, Math.Max(inset, windowWidth - inset));
        var available = 2 * Math.Min(axis - inset, windowWidth - inset - axis);
        return Math.Clamp(addressWidth + expansion, 1, Math.Max(1, available));
    }

    private (double X, double Y, double Width, double Height) GetAddressMenuBounds()
    {
        var field = AddressFieldBorder.TransformToVisual(RootGrid)
            .TransformBounds(new Rect(0, 0, AddressFieldBorder.ActualWidth, AddressFieldBorder.ActualHeight));
        var center = Math.Clamp(field.X + field.Width / 2, 8, Math.Max(8, RootGrid.ActualWidth - 8));
        var width = AddressMenuWidth(field.Width, RootGrid.ActualWidth, center);
        var y = field.Bottom + 4;
        return (center - width / 2, y, width, Math.Max(42, Math.Min(398, RootGrid.ActualHeight - y - 8)));
    }

    private void PrepareAddressMenuGeometry(Border panel)
    {
        if (RootGrid.ActualWidth < 100 || AddressFieldBorder.ActualWidth < 20) return;
        var wanted = GetAddressMenuBounds();
        if (panel.MinWidth != 0) panel.MinWidth = 0;
        if (panel.MaxWidth != wanted.Width) panel.MaxWidth = wanted.Width;
        if (panel.Width != wanted.Width) panel.Width = wanted.Width;
        if (panel.MaxHeight != wanted.Height) panel.MaxHeight = wanted.Height;
    }

    private void AttachAddressMenuLayout(Border panel)
    {
        ApplyAddressMenuMaterial(panel);
        PrepareAddressMenuGeometry(panel);
        panel.RenderTransform = _addressPopupOffset;
        // Keep the first *visible* frame at the aligned attachment point.
        // Opacity does not change the Popup's native layout or input.
        panel.Opacity = 0;
        panel.SizeChanged += (_, _) => QueueAddressMenuPosition();
        panel.LayoutUpdated += (_, _) =>
        {
            if (_opticalPopup is { IsOpen: true } && ReferenceEquals(_opticalPopup.Child, panel) &&
                !AddressMenuIsAligned) QueueAddressMenuPosition();
        };
        if (_addressLayoutObserved) return;
        _addressLayoutObserved = true;
        RootGrid.SizeChanged += (_, _) => QueueAddressMenuPosition();
        AddressFieldBorder.SizeChanged += (_, _) => QueueAddressMenuPosition();
        RootGrid.ActualThemeChanged += (_, _) =>
        {
            if (_opticalPopup?.Child is Border menu) ApplyAddressMenuMaterial(menu);
        };
    }

    private bool AddressMenuIsAligned
    {
        get
        {
            if (_opticalPopup is not { IsOpen: true, Child: Border panel } ||
                RootGrid.ActualWidth < 100 || AddressFieldBorder.ActualWidth < 20) return false;
            try
            {
                var wanted = GetAddressMenuBounds();
                var actual = panel.TransformToVisual(RootGrid)
                    .TransformBounds(new Rect(0, 0, panel.ActualWidth, panel.ActualHeight));
                return Math.Abs(actual.Left - wanted.X) <= 2 && Math.Abs(actual.Top - wanted.Y) <= 2 &&
                    Math.Abs(actual.Right - (wanted.X + wanted.Width)) <= 2;
            }
            catch { return false; }
        }
    }

    private void QueueAddressMenuPosition()
    {
        if (_addressPopupPlacementQueued || _opticalPopup is not { IsOpen: true, Child: Border } ||
            RootGrid.ActualWidth < 100 || AddressFieldBorder.ActualWidth < 20) return;
        _addressPopupPlacementQueued = true;
        if (!DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.High, () =>
        {
            _addressPopupPlacementQueued = false;
            AlignAddressMenu();
        })) _addressPopupPlacementQueued = false;
    }

    private void AlignAddressMenu()
    {
        if (_opticalPopup is not { IsOpen: true, Child: Border panel } ||
            RootGrid.ActualWidth < 100 || AddressFieldBorder.ActualWidth < 20) return;
        try
        {
            var wanted = GetAddressMenuBounds();
            if (panel.MinWidth != 0) panel.MinWidth = 0;
            if (panel.MaxWidth != wanted.Width) panel.MaxWidth = wanted.Width;
            if (panel.Width != wanted.Width) panel.Width = wanted.Width;
            if (panel.MaxHeight != wanted.Height) panel.MaxHeight = wanted.Height;
            if (panel.ActualWidth < 1 || panel.ActualHeight < 1) return;
            var at = panel.TransformToVisual(RootGrid).TransformPoint(new Point());
            if (!double.IsFinite(at.X + at.Y)) return;

            // Correct the difference in one compositor frame. Never strip
            // the last working offset while the native Popup is on screen.
            var dx = wanted.X - at.X;
            var dy = wanted.Y - at.Y;
            if (Math.Abs(dx) > .5) _addressPopupOffset.X += dx;
            if (Math.Abs(dy) > .5) _addressPopupOffset.Y += dy;
            if (AddressMenuIsAligned)
            {
                if (panel.Opacity < 1) panel.Opacity = 1;
                RevealAddressResults(panel);
            }
        }
        catch (ArgumentException) { /* Native popup is being detached. */ }
        catch (InvalidOperationException) { /* Wait for the next layout. */ }
    }

    internal async Task<(bool Light, bool Dark, bool Position, bool RowsStable)> VerifyAddressGlassForTestAsync()
    {
        var original = RootGrid.RequestedTheme;
        try
        {
            var light = await Check(ElementTheme.Light);
            var dark = await Check(ElementTheme.Dark);
            return (light.Material, dark.Material, light.Position && dark.Position, light.RowsStable && dark.RowsStable);
        }
        finally { RootGrid.RequestedTheme = original; }

        async Task<(bool Material, bool Position, bool RowsStable)> Check(ElementTheme theme)
        {
            RootGrid.RequestedTheme = theme;
            PublishAddressResults(AddressBar, GetAddressSuggestions("=2+2"));
            try
            {
                AddressBar.IsSuggestionListOpen = true;
                for (var i = 0; i < 30; i++)
                {
                    ObserveOpticalPopup();
                    if (_opticalPopup is { IsOpen: true, Child: Border panel } &&
                        panel.RequestedTheme == theme && panel.CornerRadius.Equals(new CornerRadius(19)) &&
                        (OpticalGlassAllowed() && !_isHighContrast ? panel.BorderBrush is LinearGradientBrush : panel.BorderBrush is SolidColorBrush) && AddressMenuIsAligned)
                    {
                        var origin = panel.TransformToVisual(RootGrid).TransformPoint(new Point());
                        for (var sample = 0; sample < 4; sample++)
                        {
                            // Simulate variable-height results on a single opening.
                            PublishAddressResults(AddressBar, Enumerable.Range(0, sample % 2 == 0 ? 6 : 2)
                                .Select(n => new AddressSuggestion(AddressKind.Calculator, $"= {n}", "Copy result",
                                    "Calculator", "\uE8EF", $"{n}")).ToList());
                            // The native popup is arranged on a separate compositor pass.
                            // Verify the same popup and exact anchor after that pass, not on a fixed frame.
                            await Task.Delay(55);
                            for (var layout = 0; layout < 8 && !AddressMenuIsAligned &&
                                 _opticalPopup is { IsOpen: true, Child: Border frame } &&
                                 ReferenceEquals(frame, panel); layout++)
                            {
                                QueueAddressMenuPosition();
                                await Task.Delay(35);
                            }
                            if (!AddressMenuIsAligned || _opticalPopup?.Child is not Border stillOpen ||
                                !ReferenceEquals(panel, stillOpen) || !ReferenceEquals(AddressBar.ItemsSource, _liveAddressResults))
                            {
                                Diagnostics.Log("INFO", $"Address row fixture: theme={theme}, sample={sample}, native open={_opticalPopup?.IsOpen}, aligned={AddressMenuIsAligned}.");
                                return (true, true, false);
                            }
                            var at = panel.TransformToVisual(RootGrid).TransformPoint(new Point());
                            if (Math.Abs(at.X - origin.X) > 3 || Math.Abs(at.Y - origin.Y) > 3)
                                return (true, true, false);
                        }
                        return (true, true, true);
                    }
                    await Task.Delay(75);
                }
                var border = _opticalPopup?.Child as Border;
                Diagnostics.Log("INFO", $"Address glass check: requested={theme}; actual={border?.RequestedTheme}; width={border?.ActualWidth:F0}; aligned={AddressMenuIsAligned}");
                return (border is not null && border.RequestedTheme == theme && border.CornerRadius.Equals(new CornerRadius(19)), AddressMenuIsAligned, false);
            }
            finally
            {
                AddressBar.IsSuggestionListOpen = false;
                AddressBar.ItemsSource = null;
                await Task.Delay(100);
            }
        }
    }
}
