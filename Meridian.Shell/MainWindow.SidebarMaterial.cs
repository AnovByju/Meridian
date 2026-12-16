using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Meridian.Shell;

public sealed partial class MainWindow
{
    private bool HasSidebarOpticalFrame =>
        SidebarGlass.IsSingleTranslucentPane(SidebarPanel.Background) && SidebarPanel.BorderBrush is LinearGradientBrush;

    internal async Task<bool> VerifyContinuousSidebarMaterialAsync()
    {
        var wasOpen = IsSidebarVisible;
        try
        {
            SetSidebarOpenWithMotion(true, animate: false);
            await Task.Delay(100);
            RootGrid.UpdateLayout();
            return SidebarSurfaceRoot.ActualHeight > 50 && SidebarSurfaceRoot.ActualWidth > 50 &&
                SidebarGlass.IsStableOpeningFill(SidebarPanel.Background) &&
                SidebarSurfaceRoot.FindName("SidebarOpticalHost") is null &&
                RootGrid.FindName("SidebarDockBacking") is null &&
                SidebarFooterActions.Children.All(child => child is not Border);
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
                SidebarFooterActions.Children.All(child => child is not Border);
        }
        finally { if (!wasOpen) SetSidebarOpenWithMotion(false, animate: false); }
    }

}
