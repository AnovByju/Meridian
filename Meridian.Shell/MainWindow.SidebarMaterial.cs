using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.UI;

namespace Meridian.Shell;

public sealed partial class MainWindow
{
    private Border? _sidebarScene;
    private (bool Dark, int Strength, Color? Tint)? _sidebarSceneRecipe;
    private Color? _sidebarSceneTint;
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
        if (_isHighContrast || !SidebarGlass.UseGaussian)
        {
            if (_sidebarScene is { } scene) scene.Visibility = Visibility.Collapsed;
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
        ApplySidebarScene(host, dark);
        if (_sidebarInsetLensDark != dark)
        {
            _sidebarInsetLensDark = dark;
            _sidebarInsetLens.BorderBrush = SidebarGlass.CreateLensRim(dark, inset: true);
        }
        _sidebarInsetLens.Visibility = Visibility.Visible;
    }

    private void SetSidebarSceneColor(Color? tint)
    {
        if (_sidebarSceneTint == tint) return;
        _sidebarSceneTint = tint;
        // Color sampling also runs inside tab-strip reparenting. Update the
        // existing paint only; do not insert visuals or change dock layout there.
        if (_sidebarScene is { Visibility: Visibility.Visible } && SidebarPanel.IsLoaded)
            UpdateSidebarSceneBrush(SidebarPanel.ActualTheme == ElementTheme.Dark);
    }

    private void ApplySidebarScene(Grid host, bool dark)
    {
        if (_sidebarScene is null)
        {
            _sidebarScene = new Border
            {
                CornerRadius = new CornerRadius(18),
                IsHitTestVisible = false
            };
            host.Children.Insert(0, _sidebarScene);
        }
        _sidebarScene.Visibility = Visibility.Visible;
        UpdateSidebarSceneBrush(dark);
    }

    private void UpdateSidebarSceneBrush(bool dark)
    {
        if (_sidebarScene is not { } scene) return;
        var recipe = (dark, _glassTintStrength, _sidebarSceneTint);
        if (_sidebarSceneRecipe == recipe) return;
        _sidebarSceneRecipe = recipe;
        scene.Background = CreateSidebarSceneBrush(dark, _glassTintStrength, _sidebarSceneTint);
    }

    // A docked WebView is beside this surface, not behind it. Its composition
    // pixels cannot be sampled from the app layer even in the floating layout.
    // Paint broad color bands in the sidebar itself using our existing chrome
    // color only. Smooth, bounded color gives the lens a dependable source
    // without capturing any page or wallpaper pixels or exposing sharp content.
    internal static LinearGradientBrush CreateSidebarSceneBrush(bool dark, int tintStrength, Color? pageTint)
    {
        double strength = Math.Clamp(tintStrength, 0, 100) / 100d;
        byte coverage = (byte)Math.Round(226 + strength * 25);
        var brush = new LinearGradientBrush { StartPoint = new Point(.02, .03), EndPoint = new Point(.92, .97) };
        void Add(double offset, byte r, byte g, byte b, double pageWeight)
        {
            double amount = pageTint is null ? 0 : pageWeight * (1 - .66 * strength);
            var source = pageTint.GetValueOrDefault();
            byte Channel(byte value, byte site)
            {
                var limitedSite = dark ? Math.Clamp((int)site, 37, 103) : Math.Clamp((int)site, 195, 255);
                return (byte)Math.Round(value + (limitedSite - value) * amount);
            }
            brush.GradientStops.Add(new GradientStop
            {
                Offset = offset,
                Color = Color.FromArgb(coverage, Channel(r, source.R), Channel(g, source.G), Channel(b, source.B))
            });
        }

        if (dark)
        {
            Add(0, 76, 78, 83, .56);
            Add(.39, 57, 59, 64, .34);
            Add(.74, 47, 49, 54, .24);
            Add(1, 60, 62, 66, .40);
        }
        else
        {
            Add(0, 253, 253, 254, .43);
            Add(.39, 237, 238, 240, .39);
            Add(.74, 222, 226, 230, .23);
            Add(1, 241, 243, 246, .40);
        }

        return brush;
    }

    private void OnSidebarOpticalThemeChanged(FrameworkElement sender, object args) => RefreshSidebarLens();
}
