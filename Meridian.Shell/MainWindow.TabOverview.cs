using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.UI;

namespace Meridian.Shell;

public sealed partial class MainWindow
{
    private void OnTabOverviewToolbarClick(object sender, RoutedEventArgs e)
    {
        UpdateTabOverviewPalette((ToolbarGlassSurface.Background as AcrylicBrush)?.TintColor);
        OnTabOverviewClick(sender, e);
    }

    internal void UpdateTabOverviewPalette(Color? pageColor)
    {
        var theme = !_isHighContrast && pageColor is { } color ? PickChromeTheme(color) : ElementTheme.Default;
        TabOverviewOverlay.RequestedTheme = theme;

        if (_isHighContrast || pageColor is not { } tint)
        {
            TabOverviewTint.Background = null;
            return;
        }

        var readable = KeepChromeReadable(tint, theme);
        var wash = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(1, 1)
        };
        wash.GradientStops.Add(new GradientStop { Color = Color.FromArgb(178, readable.R, readable.G, readable.B), Offset = 0 });
        wash.GradientStops.Add(new GradientStop { Color = Color.FromArgb(108, readable.R, readable.G, readable.B), Offset = 0.56 });
        wash.GradientStops.Add(new GradientStop { Color = Color.FromArgb(54, readable.R, readable.G, readable.B), Offset = 1 });
        TabOverviewTint.Background = wash;
    }

    private void OnChromePinchCompleted(object sender, ManipulationCompletedRoutedEventArgs e)
    {
        // Require a real XAML touch scale. Never infer a pinch from Ctrl+wheel.
        if (e.PointerDeviceType.ToString() != "Touch" || e.Cumulative.Scale is <= 0 or >= 0.82f ||
            TabOverviewOverlay.Visibility == Visibility.Visible || Tabs.Count == 0)
            return;

        e.Handled = true;
        OnTabOverviewToolbarClick(sender, e);
    }

    private void OnOverviewPinchCompleted(object sender, ManipulationCompletedRoutedEventArgs e)
    {
        if (e.PointerDeviceType.ToString() != "Touch" || e.Cumulative.Scale <= 1.22f ||
            TabOverviewOverlay.Visibility != Visibility.Visible)
            return;

        e.Handled = true;
        OnTabOverviewCloseClick(sender, e);
    }
}
