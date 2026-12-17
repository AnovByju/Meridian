using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace Meridian.Shell;

public sealed partial class MainWindow
{
    private (BrowserTab Tab, Uri Uri, ElementTheme Theme, int Strength, Color? Tone, double Inset, double Width, double Height)? _sidebarFrostRequest;
    private long _sidebarFrostRevision;

    private async void RefreshOpticalSidebar()
    {
        SidebarGlass.Refresh(SidebarPanel);
        if (!IsSidebarVisible || !OpticalGlassAllowed() || SidebarPanel.ActualWidth < 20 ||
            SidebarPanel.ActualHeight < 20 || ActiveTab is not { } tab ||
            tab.Engine.State is not { IsLoading: false, Uri: { } uri })
        {
            if (_sidebarFrostRequest is not null || SidebarPanel.Background is ImageBrush)
            {
                _sidebarFrostRequest = null;
                ++_sidebarFrostRevision;
                if (SidebarPanel.Background is ImageBrush)
                    SidebarPanel.Background = null;
                SidebarGlass.Refresh(SidebarPanel);
            }
            return;
        }

        var theme = SidebarPanel.ActualTheme;
        var dark = theme == ElementTheme.Dark;
        var tone = GetUtilityBackdropTint(dark);
        var request = (tab, uri, theme, _glassTintStrength, tone, WebViewHost.Margin.Left,
            Math.Round(SidebarPanel.ActualWidth), Math.Round(SidebarPanel.ActualHeight));
        if (_sidebarFrostRequest == request) return;
        var old = _sidebarFrostRequest;
        _sidebarFrostRequest = request;
        var revision = ++_sidebarFrostRevision;
        if (SidebarPanel.Background is ImageBrush &&
            (old is null || !ReferenceEquals(old.Value.Tab, tab) || old.Value.Uri != uri || old.Value.Theme != theme))
        {
            SidebarPanel.Background = null;
            SidebarGlass.Refresh(SidebarPanel);
        }
        bool Current() => _sidebarFrostRevision == revision && IsSidebarVisible && OpticalGlassAllowed();
        await Task.Delay(75);
        if (!Current()) return;
        await SetOpticalGlassAsync(SidebarPanel, Current,
            downloadsTone: UtilityDesktopAcrylicBackdrop.DownloadsGlassTone(dark, tone), sidebarGlass: true);
        if (Current() && SidebarPanel.Background is not ImageBrush) _sidebarFrostRequest = null;
    }

    internal async Task OpenCheckedSidebarPreviewAsync()
    {
        var result = "FAIL: No Start Page was ready.";
        try
        {
            for (var i = 0; i < 75 && (ActiveTab?.Engine.State.Uri is null || ActiveTab.Engine.State.IsLoading); i++)
                await Task.Delay(65);
            SetSidebarOpenWithMotion(true, animate: false);
            for (var i = 0; i < 26 && SidebarPanel.Background is not ImageBrush; i++)
                await Task.Delay(85);
            var frost = SidebarPanel.Background is ImageBrush;
            var noBacking = RootGrid.FindName("SidebarDockBacking") is null &&
                SidebarSurfaceRoot.FindName("SidebarOpticalHost") is null;
            var extensionsOutside = !SidebarFooterActions.Children.Contains(ExtensionsButton) && RightToolbarItems.Children.Contains(ExtensionsButton);
            result = $"{(frost && noBacking && extensionsOutside ? "PASS" : "FAIL")}: frost={frost}; oneSurface={noBacking}; extensionsOutside={extensionsOutside}";
        }
        catch (Exception ex) { result = $"FAIL: {ex.GetType().Name}"; }
        finally { File.WriteAllText(Path.Combine(RequestedDataRoot ?? Store.RootDir, "sidebar-preview.txt"), result); }
    }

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
