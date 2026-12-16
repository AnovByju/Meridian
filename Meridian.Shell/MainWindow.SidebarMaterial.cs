using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Meridian.Shell;

public sealed partial class MainWindow
{
    private Border? _sidebarInsetLens;
    private bool? _sidebarInsetLensDark;

    private bool HasSidebarOpticalFrame =>
        SidebarPanel.Background is PopupGaussianBrush { IsGaussianActive: true } &&
        _sidebarInsetLens is { Visibility: Visibility.Visible };

    internal async Task<bool> VerifyContinuousSidebarMaterialAsync()
    {
        var wasOpen = IsSidebarVisible;
        try
        {
            SetSidebarOpenWithMotion(true, animate: false);
            await Task.Delay(100);
            RootGrid.UpdateLayout();
            var position = SidebarOpticalHost.TransformToVisual(SidebarSurfaceRoot)
                .TransformPoint(new Windows.Foundation.Point(0, 0));
            return SidebarSurfaceRoot.ActualHeight > 50 && SidebarSurfaceRoot.ActualWidth > 50 &&
                Math.Abs(position.X) < 1 && Math.Abs(position.Y) < 1 &&
                Math.Abs(SidebarOpticalHost.ActualHeight - SidebarSurfaceRoot.ActualHeight) < 1 &&
                Math.Abs(SidebarOpticalHost.ActualWidth - SidebarSurfaceRoot.ActualWidth) < 1 &&
                !SidebarOpticalHost.IsHitTestVisible && SidebarFooterActions.Children.All(child => child is not Border);
        }
        finally { if (!wasOpen) SetSidebarOpenWithMotion(false, animate: false); }
    }

    internal async Task<bool> VerifySidebarFooterFitsForTestAsync()
    {
        var wasOpen = IsSidebarVisible;
        try
        {
            SetSidebarOpenWithMotion(true, animate: false);
            await Task.Delay(100);
            RootGrid.UpdateLayout();
            var footerBottom = SidebarFooterActions.TransformToVisual(SidebarSurfaceRoot)
                .TransformPoint(new Windows.Foundation.Point(0, SidebarFooterActions.ActualHeight)).Y;
            return SettingsButton.Content is StackPanel panel && panel.Children.Count == 2 &&
                ReferenceEquals(panel.Children[0], TitleBarLogo) && TitleBarLogo.ActualWidth >= 15 &&
                panel.Children[1] is TextBlock { Text: "Settings" } &&
                SidebarSurfaceRoot.ActualHeight - footerBottom >= 14 &&
                SidebarFooterActions.Children.All(child => child is not Border) &&
                _sidebarInsetLens is null or { IsHitTestVisible: false };
        }
        finally { if (!wasOpen) SetSidebarOpenWithMotion(false, animate: false); }
    }

    private void RefreshSidebarLens()
    {
        SidebarDockBacking.Opacity = !_isHighContrast && SidebarGlass.UseGaussian
            ? .12 + .48 * (_glassTintStrength / 100d) : 1;
        if (SidebarOpticalHost is not { } host) return;
        if (!SidebarGlass.UseGaussian)
        {
            if (_sidebarInsetLens is { } old) old.Visibility = Visibility.Collapsed;
            return;
        }

        if (_sidebarInsetLens is null)
        {
            const double inset = 1.8;
            _sidebarInsetLens = new Border
            {
                BorderThickness = new Thickness(.8),
                CornerRadius = new CornerRadius(Math.Max(0, SidebarPanel.CornerRadius.TopLeft - inset - 1)),
                Margin = new Thickness(inset),
                IsHitTestVisible = false
            };
            host.Children.Add(_sidebarInsetLens);
        }

        var dark = SidebarPanel.ActualTheme == ElementTheme.Dark;
        if (_sidebarInsetLensDark != dark)
        {
            _sidebarInsetLensDark = dark;
            _sidebarInsetLens.BorderBrush = SidebarGlass.CreateLensRim(dark, inset: true);
        }
        _sidebarInsetLens.Visibility = Visibility.Visible;
    }

    private void OnSidebarOpticalThemeChanged(FrameworkElement sender, object args) => RefreshSidebarLens();
}
