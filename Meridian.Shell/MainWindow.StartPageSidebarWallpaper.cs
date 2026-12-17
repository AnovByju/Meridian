using System.Text.Json;
using Microsoft.UI.Xaml;

namespace Meridian.Shell;

public sealed partial class MainWindow
{
    private (BrowserTab Tab, Uri Uri, double Inset)? _startPageSidebarRequest;
    private BrowserTab? _startPageWideWallpaperTab;
    private long _startPageSidebarRevision;

    private bool StartPageWallpaperUsesFullViewport => _sidebarDocked &&
        ReferenceEquals(ActiveTab, _startPageWideWallpaperTab) && ActiveTab is not null;

    private void ApplySidebarPageViewport(Visibility tabsVisibility)
    {
        bool wide = StartPageWallpaperUsesFullViewport;
        var inset = wide ? 0 : _sidebarDocked ? SidebarDockInset :
            _appliedVerticalTabs && tabsVisibility == Visibility.Visible ? SidebarPanel.Width + 24 : 0;
        WebViewHost.Margin = new Thickness(inset, 0, 0, 0);
        if (IsSidebarVisible) RefreshOpticalSidebar();
        RefreshSidebarGutter(_chromePageTint);
    }

    private void UpdateStartPageSidebarWallpaper()
    {
        var tab = ActiveTab;
        if (tab is null || tab.Engine.State is not { IsLoading: false, Uri: { } uri } || !IsOwnStartPageDocument(uri))
        {
            _startPageSidebarRevision++;
            _startPageSidebarRequest = null;
            _startPageWideWallpaperTab = null;
            ApplySidebarPageViewport(TabStripContainer.Visibility);
            return;
        }

        double scale = RootGrid.XamlRoot?.RasterizationScale ?? 1;
        double inset = _sidebarDocked && !_isHighContrast ? Math.Round(SidebarDockInset * scale, 2) : 0;
        var request = (tab, uri, inset);
        if (_startPageSidebarRequest == request)
        {
            ApplySidebarPageViewport(TabStripContainer.Visibility);
            return;
        }
        _startPageSidebarRequest = request;
        if (inset == 0 || !ReferenceEquals(_startPageWideWallpaperTab, tab)) _startPageWideWallpaperTab = null;
        ApplySidebarPageViewport(TabStripContainer.Visibility);
        _ = SetStartPageSidebarInsetAsync(tab, uri, inset, ++_startPageSidebarRevision);
    }

    private async Task SetStartPageSidebarInsetAsync(BrowserTab tab, Uri uri, double inset, long revision)
    {
        try
        {
            // Run only in the exact locally generated document. A tab can navigate
            // after the native check; the in-document URL guard handles that race.
            string script = """
                (() => {
                  if (location.href !== __URI__ || !document.querySelector('#bgLayer') ||
                      !document.querySelector('.content')) return false;
                  const root = document.documentElement;
                  let style = document.getElementById('meridian-sidebar-content-frame');
                  if (!style) {
                    style = document.createElement('style');
                    style.id = 'meridian-sidebar-content-frame';
                    style.textContent = '.content{margin-left:calc(12% + var(--meridian-sidebar-inset,0px) * 0.88)}' +
                      '@media(max-width:720px){.content{margin-left:calc(24px + var(--meridian-sidebar-inset,0px))}}';
                    document.head.appendChild(style);
                    window.addEventListener('resize', () => {
                      const px = Number(style.dataset.physicalInset || 0);
                      root.style.setProperty('--meridian-sidebar-inset', Math.ceil(px / window.devicePixelRatio) + 'px');
                    });
                  }
                  style.dataset.physicalInset = __INSET__;
                  root.style.setProperty('--meridian-sidebar-inset',
                    Math.ceil(Number(style.dataset.physicalInset) / window.devicePixelRatio) + 'px');
                  return true;
                })()
                """
                .Replace("__URI__", JsonSerializer.Serialize(uri.AbsoluteUri), StringComparison.Ordinal)
                .Replace("__INSET__", JsonSerializer.Serialize(inset), StringComparison.Ordinal);
            var applied = await tab.Engine.ExecuteScriptAsync(script);
            if (revision != _startPageSidebarRevision || !ReferenceEquals(ActiveTab, tab) || tab.Engine.State.Uri != uri)
                return;
            if (applied == "true" && inset > 0 && _sidebarDocked && !_isHighContrast)
                _startPageWideWallpaperTab = tab;
            else
                _startPageWideWallpaperTab = null;
            ApplySidebarPageViewport(TabStripContainer.Visibility);
        }
        catch
        {
            // Keep a readable, correctly inset Start Page even if its engine cannot run the style update.
            if (revision != _startPageSidebarRevision) return;
            _startPageWideWallpaperTab = null;
            ApplySidebarPageViewport(TabStripContainer.Visibility);
        }
    }

    internal async Task<bool> VerifyStartPageWallpaperUnderSidebarAsync()
    {
        if (ActiveTab is not { } tab || tab.Engine.State.Uri is not { } uri ||
            !IsOwnStartPageDocument(uri) || _isHighContrast || !UseSafariWindowButtons || RootGrid.ActualWidth < 1000)
            return true; // This layout cannot use the dock in its current configuration.

        var wasOpen = IsSidebarVisible;
        try
        {
            SetSidebarOpenWithMotion(true, animate: false);
            for (var retry = 0; retry < 20 && !StartPageWallpaperUsesFullViewport; retry++)
                await Task.Delay(35);
            var offset = await tab.Engine.ExecuteScriptAsync("""
                (() => parseFloat(document.documentElement.style.getPropertyValue('--meridian-sidebar-inset')) > 0)()
                """);
            return offset == "true" && StartPageWallpaperUsesFullViewport && WebViewHost.Margin.Left == 0 &&
                RootGrid.FindName("SidebarDockBacking") is null &&
                (SidebarGlass.UseTransparency ? SidebarGlass.IsSingleTranslucentPane(SidebarPanel.Background) :
                    SidebarGlass.IsStableOpeningFill(SidebarPanel.Background));
        }
        finally { if (!wasOpen) SetSidebarOpenWithMotion(false, animate: false); }
    }
}
