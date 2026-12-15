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
        panel.CornerRadius = new CornerRadius(19);
        panel.Padding = new Thickness(8, 8, 8, 8);
        panel.BorderThickness = new Thickness(1);
        var highContrast = false;
        try { highContrast = new AccessibilitySettings().HighContrast; } catch { }
        if (highContrast)
        {
            var ui = new UISettings();
            panel.Background = new SolidColorBrush(ui.GetColorValue(UIColorType.Background));
            panel.BorderBrush = new SolidColorBrush(ui.GetColorValue(UIColorType.Foreground));
            return;
        }
        var tone = GlassSurface.PanelTone(dark);
        panel.Background = GlassSurface.CreatePanelFill(dark, tone, tone);
        panel.BorderBrush = GlassSurface.CreatePanelRim(dark);
    }

    internal static double AddressMenuWidth(double addressWidth, double windowWidth) =>
        Math.Min(Math.Max(1, windowWidth - 16), Math.Clamp(addressWidth + 62, 236, 625));

    private (double X, double Y, double Width, double Height) GetAddressMenuBounds()
    {
        var bar = AddressFieldBorder.TransformToVisual(RootGrid).TransformPoint(new Point());
        var width = AddressMenuWidth(AddressFieldBorder.ActualWidth, RootGrid.ActualWidth);
        var x = Math.Clamp(bar.X + (AddressFieldBorder.ActualWidth - width) / 2,
            8, Math.Max(8, RootGrid.ActualWidth - width - 8));
        var y = bar.Y + AddressFieldBorder.ActualHeight + 4;
        return (x, y, width, Math.Max(42, Math.Min(398, RootGrid.ActualHeight - y - 8)));
    }

    private void AttachAddressMenuLayout(Border panel)
    {
        panel.RenderTransform = _addressPopupOffset;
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
            if (_opticalPopup is { IsOpen: true, Child: Border open }) ApplyAddressMenuMaterial(open);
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
                var at = panel.TransformToVisual(RootGrid).TransformPoint(new Point());
                return Math.Abs(at.X - wanted.X) <= 3 && Math.Abs(at.Y - wanted.Y) <= 3 &&
                    Math.Abs(panel.ActualWidth - wanted.Width) <= 3;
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
            if (AddressMenuIsAligned) RevealAddressResults(panel);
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
                        panel.BorderBrush is LinearGradientBrush && AddressMenuIsAligned)
                    {
                        var origin = panel.TransformToVisual(RootGrid).TransformPoint(new Point());
                        for (var sample = 0; sample < 4; sample++)
                        {
                            // Simulate variable-height results on a single opening.
                            PublishAddressResults(AddressBar, Enumerable.Range(0, sample % 2 == 0 ? 6 : 2)
                                .Select(n => new AddressSuggestion(AddressKind.Calculator, $"= {n}", "Copy result",
                                    "Calculator", "\uE8EF", $"{n}")).ToList());
                            await Task.Delay(55);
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
