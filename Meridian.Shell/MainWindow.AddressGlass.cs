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
    private long _addressPopupPlacementRevision;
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

    private static Color AddressTone(bool dark) => dark
        ? Color.FromArgb(255, 32, 34, 40)
        : Color.FromArgb(255, 247, 247, 249);

    private void ApplyAddressMenuMaterial(Border panel)
    {
        var dark = AddressMenuTheme == ElementTheme.Dark;
        panel.RequestedTheme = AddressMenuTheme;
        panel.CornerRadius = new CornerRadius(16);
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
        var tone = AddressTone(dark);
        panel.Background = new AcrylicBrush
        {
            TintColor = tone,
            TintOpacity = dark ? 0.48 : 0.46,
            TintLuminosityOpacity = dark ? 0.67 : 0.76,
            FallbackColor = tone
        };
        var rim = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0.9, 1) };
        rim.GradientStops.Add(new GradientStop
        {
            Offset = 0, Color = Color.FromArgb(dark ? (byte)172 : (byte)238, 255, 255, 255)
        });
        rim.GradientStops.Add(new GradientStop
        {
            Offset = 0.48, Color = Color.FromArgb(dark ? (byte)88 : (byte)167, 218, 223, 231)
        });
        rim.GradientStops.Add(new GradientStop
        {
            Offset = 1, Color = Color.FromArgb(dark ? (byte)110 : (byte)224, 243, 246, 250)
        });
        panel.BorderBrush = rim;
    }

    internal static double AddressMenuWidth(double addressWidth, double windowWidth) =>
        Math.Min(Math.Max(1, windowWidth - 16), Math.Clamp(addressWidth + 34, 236, 565));

    private (double X, double Y, double Width, double Height) GetAddressMenuBounds()
    {
        var bar = AddressFieldBorder.TransformToVisual(RootGrid).TransformPoint(new Point());
        var width = AddressMenuWidth(AddressFieldBorder.ActualWidth, RootGrid.ActualWidth);
        var x = Math.Clamp(bar.X + (AddressFieldBorder.ActualWidth - width) / 2,
            8, Math.Max(8, RootGrid.ActualWidth - width - 8));
        var y = bar.Y + AddressFieldBorder.ActualHeight + 6;
        return (x, y, width, Math.Max(42, Math.Min(398, RootGrid.ActualHeight - y - 8)));
    }

    private void AttachAddressMenuLayout(Border panel)
    {
        panel.SizeChanged += (_, _) => QueueAddressMenuPosition();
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

    private async void QueueAddressMenuPosition()
    {
        if (_opticalPopup is not { IsOpen: true, Child: Border panel } current ||
            RootGrid.ActualWidth < 100 || AddressFieldBorder.ActualWidth < 20) return;
        var revision = ++_addressPopupPlacementRevision;
        try
        {
            var wanted = GetAddressMenuBounds();
            panel.MinWidth = 0;
            panel.MaxWidth = wanted.Width;
            panel.Width = wanted.Width;
            panel.MaxHeight = wanted.Height;
            if (AddressMenuIsAligned) return;
            _addressPopupOffset.X = _addressPopupOffset.Y = 0;
            panel.RenderTransform = _addressPopupOffset;
            await Task.Delay(45);
            if (_opticalPopup != current || !current.IsOpen || revision != _addressPopupPlacementRevision) return;
            var at = panel.TransformToVisual(RootGrid).TransformPoint(new Point());
            if (!double.IsFinite(at.X + at.Y)) return;
            _addressPopupOffset.X = wanted.X - at.X;
            _addressPopupOffset.Y = wanted.Y - at.Y;
        }
        catch (ArgumentException) { /* Native popup is being detached. */ }
        catch (InvalidOperationException) { /* Wait for the next layout. */ }
    }

    internal async Task<(bool Light, bool Dark, bool Position)> VerifyAddressGlassForTestAsync()
    {
        var original = RootGrid.RequestedTheme;
        try
        {
            var light = await Check(ElementTheme.Light);
            var dark = await Check(ElementTheme.Dark);
            return (light.Material, dark.Material, light.Position && dark.Position);
        }
        finally { RootGrid.RequestedTheme = original; }

        async Task<(bool Material, bool Position)> Check(ElementTheme theme)
        {
            RootGrid.RequestedTheme = theme;
            AddressBar.ItemsSource = GetAddressSuggestions("=2+2");
            try
            {
                AddressBar.IsSuggestionListOpen = true;
                for (var i = 0; i < 30; i++)
                {
                    ObserveOpticalPopup();
                    if (_opticalPopup is { IsOpen: true, Child: Border panel } &&
                        panel.RequestedTheme == theme && panel.CornerRadius.Equals(new CornerRadius(16)) &&
                        panel.BorderBrush is LinearGradientBrush && AddressMenuIsAligned)
                        return (true, true);
                    await Task.Delay(75);
                }
                var border = _opticalPopup?.Child as Border;
                Diagnostics.Log("INFO", $"Address glass check: requested={theme}; actual={border?.RequestedTheme}; width={border?.ActualWidth:F0}; aligned={AddressMenuIsAligned}");
                return (border is not null && border.RequestedTheme == theme && border.CornerRadius.Equals(new CornerRadius(16)), AddressMenuIsAligned);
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
