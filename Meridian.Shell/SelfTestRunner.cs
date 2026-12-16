using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using Meridian.Core.Engine;

namespace Meridian.Shell;

internal static class SelfTestRunner
{
    public static async Task<int> RunAsync(MainWindow window)
    {
        var results = new List<(string Name, bool Pass, string Detail)>();
        var lines = new List<string>();

        void Record(string name, bool pass, string detail = "")
        {
            results.Add((name, pass, detail));
            var line = $"{(pass ? "PASS" : "FAIL")}: {name}{(string.IsNullOrEmpty(detail) ? "" : $" ({detail})")}";
            lines.Add(line);
            Console.WriteLine(line);
        }

        static double Luminance(Microsoft.UI.Xaml.Media.Brush brush)
        {
            var color = brush switch
            {
                Microsoft.UI.Xaml.Media.SolidColorBrush solid => solid.Color,
                Microsoft.UI.Xaml.Media.AcrylicBrush acrylic => acrylic.FallbackColor,
                _ => throw new InvalidOperationException($"Unexpected tab brush: {brush.GetType().Name}")
            };
            static double Linear(byte channel)
            {
                var value = channel / 255.0;
                return value <= 0.04045 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);
            }
            return 0.2126 * Linear(color.R) + 0.7152 * Linear(color.G) + 0.0722 * Linear(color.B);
        }

        static double Contrast(double first, double second) =>
            (Math.Max(first, second) + 0.05) / (Math.Min(first, second) + 0.05);

        using var server = new LoopbackServer();
        server.Start();

        try
        {
            await WaitUntilAsync(() => window.Tabs.Count >= 1 && window.ActiveTab?.Engine.State.Uri is not null, 15000);
            var tab1 = window.ActiveTab!;
            Record("StartPageOnLaunch", window.Tabs.Count == 1 && tab1.Engine.State.Title == "Start Page", tab1.Engine.State.Title);
            await WaitUntilAsync(() => !tab1.Engine.State.IsLoading, 5000);
            Record("StartPageLoadingSettles", !tab1.Engine.State.IsLoading);
            await WaitUntilAsync(() => window.StartPageChromeOverlaysPage, 1500);
            Record("StartPageChromeTransparency", window.StartPageChromeOverlaysPage);
            Record("ToolbarTargetsEnlarged", window.ToolbarControlsUseLargerTargets);
            Record("SidebarUsesLiquidGlass", window.SidebarUsesLiquidGlass);
            var sidebarMotion = await window.VerifySidebarMotionHitTargetsAsync();
            Record("SidebarClickTargetsStayAlignedDuringMotion", sidebarMotion.Pass, sidebarMotion.Detail);
            var opticalPage = new byte[80 * 80 * 4];
            for (var y = 0; y < 80; y++)
                for (var x = 9; x < 15; x++)
                    opticalPage[(y * 80 + x) * 4 + 2] = 255;
            byte[] Lens(byte[] backdrop) => MainWindow.DrawOpticalRim(backdrop, 80, 80, 80, 80,
                80, 80, 0, 0, 80, 80, 18, true);
            var optical = Lens(opticalPage);
            var blankLens = Lens(new byte[opticalPage.Length]);
            int RedAt(int x, byte[] buffer) => buffer[(40 * 80 + x) * 4 + 2];
            Record("LiquidGlassRimRefractsPagePixels",
                Enumerable.Range(0, 9).Any(x => RedAt(x, optical) - RedAt(x, blankLens) > 10) &&
                RedAt(40, optical) == RedAt(40, blankLens));
            Record("NavigationPillUsesLiquidGlass", window.NavigationPillUsesLiquidGlass);
            Record("ChromeSurfacesUseLiquidGlass", window.ChromeSurfacesUseLiquidGlass);
            Record("ToolbarButtonsAvoidAcrylicFill", window.ToolbarButtonsAvoidAcrylicFill);
            Record("TabBrushesAvoidAcrylic", window.TabBrushesAvoidAcrylic);
            Record("DownloadsFlyoutHasCompactPanel", window.DownloadsFlyoutHasCompactPanelForTest);
            var precision = new PrecisionPinchRecognizer();
            precision.Update(1, 2, 0, 0, 1200, 0, TouchpadOverviewMode.Open);
            precision.Update(1, 2, 180, 0, 1020, 0, TouchpadOverviewMode.None);
            var pinchIn = precision.ContactCountChanged(1);
            var noRepeat = precision.ContactCountChanged(0);
            precision.Update(1, 2, 100, 0, 900, 0, TouchpadOverviewMode.Close);
            precision.Update(1, 2, -90, 0, 1090, 0, TouchpadOverviewMode.None);
            var pinchOut = precision.ContactCountChanged(0);
            precision.Update(1, 2, 0, 0, 1200, 0, TouchpadOverviewMode.Open);
            precision.Update(1, 2, 960, 0, 1860, 0, TouchpadOverviewMode.None);
            var pan = precision.ContactCountChanged(0);
            Record("PrecisionTouchpadPinchDirectionAndPanRejection",
                pinchIn == TouchpadOverviewMode.Open && pinchOut == TouchpadOverviewMode.Close &&
                noRepeat == TouchpadOverviewMode.None && pan == TouchpadOverviewMode.None);
            if (Environment.GetCommandLineArgs().Contains("--precision-touchpad-overview", StringComparer.OrdinalIgnoreCase))
                Record("PrecisionTouchpadWindowRegistration", window.PrecisionTouchpadOverviewAttachedForTest);
            Record("NavigationButtonsUseChevrons", window.NavigationButtonsUseChevrons);
            Record("ChromeUsesBundledInter", window.ChromeUsesBundledTypefaceForTest);
            Record("RoundedFrameAndTrafficLightGeometry", window.WindowChromeMatchesReferenceForTest);
            Record("WindowUsesNativeRoundingWithoutAnOutline", window.VerifyNativeWindowFrameForTest(custom: window.UseSafariWindowButtons));
            Record("StartPageAddressUsesPlaceholder", window.FocusStartPageAddressForTest());
            window.FocusAddressBarForTest();
            await Task.Delay(50);
            Record("AddressBarBlueFocusHighlight", window.AddressBarHasBlueFocusHighlight);
            window.FocusStartPageAddressForTest();
            var addressCenterOffset = window.AddressFieldCenterOffsetForTest;
            Record("AddressFieldCentered", Math.Abs(addressCenterOffset) <= 1, $"offset={addressCenterOffset:F1} DIP");
            Record("PointerSpotFollowsMouseAndClearsOnLostRouting", await window.VerifyHoverGlowsForTestAsync());
            Record("NewTabAndOverviewShareSmoothToolbarPill", window.RightToolbarHasNoDividersForTest);
            Record("PointerSpotWindowHitTestFindsAddressField", window.VerifyPointerWindowHitForTest());
            Record("NewStartPageImmediatelyFocusesAddressEditor", await window.VerifyNewStartPageFocusForTestAsync());
            window.ExitAddressEditingForTest();
            Record("AddressTextCenteredInNormalWindow", window.AddressTextIsCenteredForTest, window.AddressTextAlignmentForTest);
            var originalWindowSize = window.AppWindow.Size;
            var dpiScale = (window.Content as Microsoft.UI.Xaml.FrameworkElement)?.XamlRoot?.RasterizationScale ?? 1;
            window.AppWindow.Resize(new Windows.Graphics.SizeInt32((int)(455 * dpiScale), originalWindowSize.Height));
            await WaitUntilAsync(() => window.AddressLayoutForTest is (1, > 280), 4000);
            Record("AddressFieldUsableInNarrowWindow", window.AddressLayoutForTest is (1, > 280),
                $"row={window.AddressLayoutForTest.Row}, width={window.AddressLayoutForTest.Width:F0} DIP");
            window.ExitAddressEditingForTest();
            Record("AddressTextCenteredInNarrowWindow", window.AddressTextIsCenteredForTest, window.AddressTextAlignmentForTest);
            window.AppWindow.Resize(originalWindowSize);
            await WaitUntilAsync(() => window.AddressLayoutForTest is (0, > 224), 4000);
            window.Store.RecordVisit("Start Page", window.StartPageUri.AbsoluteUri);
            window.Store.RemoveStartPageEntries();
            var startPageTabs = new List<BrowserTab>();
            for (var i = 0; i < 3; i++)
                startPageTabs.Add(await window.OpenTabAsync(window.StartPageUri, activate: false));
            await WaitUntilAsync(() => startPageTabs.All(t => t.Engine.State.Title == "Start Page"), 5000);
            Record("TabDividersOnlyBetweenInactiveNeighbors", window.TabDividersMatchSelectionForTest);
            foreach (var startTab in startPageTabs)
                await window.CloseTabAsync(startTab);
            var startPageHistoryHidden =
                !window.Store.SearchHistory("").Any(h => h.Title == "Start Page") &&
                !window.Store.SearchHistory("").Any(h => h.Url.IndexOf("startpage.html", StringComparison.OrdinalIgnoreCase) >= 0) &&
                !window.Store.SearchHistory("Start").Any();
            Record("StartPageExcludedFromHistorySuggestions", startPageHistoryHidden);
            var startPageHtml = await File.ReadAllTextAsync(window.StartPageUri.LocalPath);
            Record("StartPageExcludedFromFrequentlyVisited",
                !startPageHtml.Contains(">Start Page</span>", StringComparison.OrdinalIgnoreCase));
            var historyRoot = Path.Combine(Path.GetTempPath(), $"Meridian-selftest-history-{Guid.NewGuid():N}");
            Directory.CreateDirectory(historyRoot);
            var oldStartPageUrl = new Uri(Path.Combine(historyRoot, "startpage.html")).AbsoluteUri;
            File.WriteAllText(
                Path.Combine(historyRoot, "history.json"),
                System.Text.Json.JsonSerializer.Serialize(new[]
                {
                    new HistoryEntry("Start Page", oldStartPageUrl, DateTime.UtcNow)
                }));
            var tombstoneStore = new LocalDataStore(historyRoot);
            Record("StartPageHistoryTombstoned",
                tombstoneStore.History.Count == 1 &&
                tombstoneStore.History[0].Deleted &&
                !tombstoneStore.SearchHistory("").Any());
            Directory.Delete(historyRoot, recursive: true);
            var frequencyRoot = Path.Combine(Path.GetTempPath(), $"Meridian-selftest-frequency-{Guid.NewGuid():N}");
            var frequencyStore = new LocalDataStore(frequencyRoot);
            frequencyStore.RecordVisit("YouTube One", "https://www.youtube.com/watch?v=one");
            frequencyStore.RecordVisit("YouTube Two", "https://www.youtube.com/watch?v=two");
            frequencyStore.RecordVisit("YouTube Three", "https://www.youtube.com/shorts/three");
            frequencyStore.RecordVisit("Example", "https://example.com");
            var suggestions = frequencyStore.GetFrequentlyVisited(6).ToList();
            Record("FrequentlyVisitedGroupsByOrigin", suggestions.Count == 2);
            Record("SuggestionsRankByUsage", suggestions[0].Url.Contains("youtube.com", StringComparison.OrdinalIgnoreCase));
            Directory.Delete(frequencyRoot, recursive: true);
            Record("TabStripHiddenWithOneTab", !window.IsTabStripVisible);
            Record("LogoAssetsBundled",
                File.Exists(AppIcon.IconPath) && File.Exists(AppIcon.LogoPath),
                "Meridian.ico and logo-1024.png");
            Record("LogoMetadata",
                typeof(App).Assembly.GetCustomAttribute<AssemblyProductAttribute>()?.Product == "Meridian" &&
                typeof(App).Assembly.GetCustomAttribute<AssemblyDescriptionAttribute>()?.Description == "Meridian browser" &&
                typeof(App).Assembly.GetCustomAttribute<AssemblyFileVersionAttribute>()?.Version == "1.0.0.0",
                "product, description, and version");
            Record("ExplicitAppUserModelId",
                AppIcon.AppUserModelId == "Meridian.Browser",
                AppIcon.AppUserModelId);
            Record("TitleBarLogo", window.HasTitleBarLogo, "title bar logo");

            window.Store.SetSetting(
                "startpage_sections",
                "favorites:1,privacy_report:1,frequently_visited:1,reading_list:0,recently_closed:1");
            await tab1.Engine.NavigateAsync(window.StartPageUri);
            await WaitUntilAsync(
                () => tab1.Engine.State.Uri == window.StartPageUri,
                3000);
            await Task.Delay(300);

            var startBody = await tab1.Engine.ExecuteScriptAsync("document.body.innerHTML");
            var startIcon = await tab1.Engine.ExecuteScriptAsync(
                "document.querySelector('link[rel=icon]')?.href || ''");
            Record("StartPageLogo",
                startBody.Contains("meridian-mark") && startBody.Contains("logo-1024.png"),
                "Start Page logo");
            var editGlass = await tab1.Engine.ExecuteScriptAsync(
                "(() => { const button = document.getElementById('editBtn'); const panel = document.getElementById('editPopover'); return !!button && !!panel && button.textContent.trim() === 'Edit' && getComputedStyle(button).backdropFilter.includes('blur(') && (getComputedStyle(panel).backdropFilter.includes('blur(') || matchMedia('(forced-colors:active)').matches || matchMedia('(prefers-reduced-transparency:reduce)').matches || !document.querySelector('style')?.textContent.includes('blur(22px) saturate(1.28)')) && parseFloat(getComputedStyle(panel).borderTopLeftRadius) >= 20 && getComputedStyle(document.body).backdropFilter === 'none'; })()");
            Record("StartPageUsesLiquidGlass", editGlass == "true",
                "the labeled Edit button and rounded popover use glass without blurring the page");
            Record("MeridianPageTabIcon",
                startIcon.Contains("logo-1024.png"),
                "Meridian page favicon");
            Record("StartPageListsFavorites", startBody.Contains("Favorites") && startBody.Contains("Wikipedia"), "favorites rendered");
            Record("LetterTileFallback", startBody.Contains("letter-tile") && startBody.Contains("Tracking prevention is on"), "letter-tile + privacy");
            Record(
                "StartPageEditorControls",
                startBody.Contains("Customize start page") &&
                startBody.Contains("Move Favorites up") &&
                startBody.Contains("Use tahoe dunes background"),
                "edit button, arrows, and background controls");
            var editorOpened = await tab1.Engine.ExecuteScriptAsync(
                "document.getElementById('editBtn').click();document.getElementById('editPopover').getAttribute('aria-hidden')");
            Record("StartPageEditButton", editorOpened.Contains("false"), "popover opened");
            var compactEdit = await tab1.Engine.ExecuteScriptAsync("""
                (() => {
                    const panel = document.getElementById('editPopover');
                    const strip = panel?.querySelector('.bg-row');
                    if (!panel || !strip) return false;
                    const glass = getComputedStyle(panel);
                    const track = getComputedStyle(strip, '::-webkit-scrollbar');
                    const stripStyle = getComputedStyle(strip);
                    const narrow = stripStyle.scrollbarWidth === 'thin' ||
                        (parseFloat(track.height) >= 3 && parseFloat(track.height) <= 8);
                    const color = glass.backgroundColor.match(/^rgba\([^,]+,[^,]+,[^,]+,\s*([\d.]+)\)$/);
                    const translucent = glass.backgroundColor === 'transparent' ||
                        (color && Number(color[1]) < .9);
                    const forced = matchMedia('(forced-colors:active)').matches;
                    const canBlur = document.querySelector('style')?.textContent.includes('blur(22px) saturate(1.28)') &&
                        !forced && !matchMedia('(prefers-reduced-transparency:reduce)').matches;
                    const material = canBlur ? translucent && glass.backdropFilter.includes('blur(') :
                        !translucent && glass.backdropFilter === 'none';
                    const reset = () => { strip.scrollLeft = 0; };
                    const key = (key) => strip.dispatchEvent(new KeyboardEvent('keydown', {key, bubbles:true, cancelable:true}));
                    reset();
                    key('ArrowRight');
                    const arrowWorks = strip.scrollLeft > 0;
                    key('End');
                    const endWorks = strip.scrollLeft >= strip.scrollWidth - strip.clientWidth - 1;
                    key('Home');
                    const homeWorks = strip.scrollLeft === 0;
                    strip.dispatchEvent(new WheelEvent('wheel',{deltaY:80, bubbles:true, cancelable:true}));
                    const wheelWorks = strip.scrollLeft > 0;
                    reset();
                    return Boolean(material && (forced ? stripStyle.scrollbarWidth === 'auto' : narrow) &&
                        stripStyle.overflowX === 'auto' && arrowWorks && endWorks && homeWorks && wheelWorks);
                })()
                """);
            Record("StartPageEditUsesTranslucentGlassAndSlimScrollbar", compactEdit == "true");
            var startFont = await tab1.Engine.ExecuteScriptAsync("""
                (() => {
                    const edit = document.getElementById('editBtn');
                    const label = document.querySelector('.favorite-link .label');
                    return Boolean(edit && label && getComputedStyle(edit).fontFamily.includes('Inter 18pt') &&
                        getComputedStyle(label).fontFamily.includes('Inter 18pt') &&
                        parseFloat(getComputedStyle(label).marginTop) <= 4);
                })()
                """);
            Record("StartPageEditSharesMeridianFontAndCompactLabels", startFont == "true");

            var iconFixture = new BrowserTab(tab1.Engine);
            var fallbackAlone = iconFixture.TabFaviconPlaceholderVisibility == Microsoft.UI.Xaml.Visibility.Visible &&
                iconFixture.FaviconVisibility == Microsoft.UI.Xaml.Visibility.Collapsed &&
                iconFixture.LoadingVisibility == Microsoft.UI.Xaml.Visibility.Collapsed;
            iconFixture.SetLoadingForTest(true);
            var loadingAlone = iconFixture.TabFaviconPlaceholderVisibility == Microsoft.UI.Xaml.Visibility.Collapsed &&
                iconFixture.FaviconVisibility == Microsoft.UI.Xaml.Visibility.Collapsed &&
                iconFixture.LoadingVisibility == Microsoft.UI.Xaml.Visibility.Visible;
            iconFixture.SetLoadingForTest(false);
            iconFixture.UpdateFromState(tab1.Engine.State with { FaviconUri = new Uri("ms-appx:///Assets/Logo/logo-1024.png") });
            Record("RegularTabFaviconNeverOverlaysFallbackOrLoadingRing", fallbackAlone && loadingAlone &&
                iconFixture.TabFaviconPlaceholderVisibility == Microsoft.UI.Xaml.Visibility.Collapsed &&
                iconFixture.FaviconVisibility == Microsoft.UI.Xaml.Visibility.Visible &&
                iconFixture.LoadingVisibility == Microsoft.UI.Xaml.Visibility.Collapsed);
            var wallpaperContrast = await tab1.Engine.ExecuteScriptAsync("""
                (() => {
                    const hadWallpaper = document.body.classList.contains('has-wallpaper');
                    const hadLightWallpaper = document.body.classList.contains('has-light-wallpaper');
                    document.body.classList.remove('has-light-wallpaper');
                    document.body.classList.add('has-wallpaper');
                    try {
                        const title = document.querySelector('.content h2');
                        const label = document.querySelector('.content .label');
                        if (!title || !label) return false;
                        const rgb = text => text.match(/[\d.]+/g)?.map(Number) || [];
                        const light = channels => channels.slice(0,3)
                            .map(c => { c /= 255; return c <= .04045 ? c/12.92 : ((c+.055)/1.055)**2.4; })
                            .reduce((value, channel, i) => value + channel * [.2126,.7152,.0722][i], 0);
                        return [title,label].every(node => {
                            const style = getComputedStyle(node);
                            const fg = rgb(style.color), bg = rgb(style.backgroundColor);
                            if (fg.length < 3 || bg.length < 3) return false;
                            const a = bg[3] ?? 1;
                            return [0,255].every(extreme => {
                                const textL = light(fg), surfaceL = light(bg.slice(0,3).map(c => c*a+extreme*(1-a)));
                                return (Math.max(textL,surfaceL)+.05)/(Math.min(textL,surfaceL)+.05) >= 4.5;
                            });
                        });
                    } finally { if (!hadWallpaper) document.body.classList.remove('has-wallpaper');
                        if (hadLightWallpaper) document.body.classList.add('has-light-wallpaper'); }
                })()
                """);
            Record("StartPageWallpaperTextHasLocalContrast", wallpaperContrast == "true");
            var lightLabels = await tab1.Engine.ExecuteScriptAsync("""
                (() => {
                    const before = document.body.className;
                    document.body.classList.add('has-wallpaper', 'has-light-wallpaper');
                    try {
                        return ['.content h2','.content .label'].every(selector => {
                            const node = document.querySelector(selector);
                            if (!node) return false;
                            const style = getComputedStyle(node);
                            const ink = style.color.match(/\d+/g)?.map(Number) ?? [];
                            return ink.length >= 3 && ink.slice(0,3).every(c => c < 60) &&
                                (style.backgroundColor === 'transparent' || style.backgroundColor === 'rgba(0, 0, 0, 0)');
                        });
                    } finally { document.body.className = before; }
                })()
                """);
            Record("StartPageBrightWallpaperUsesDarkUnboxedLabels", lightLabels == "true");

            static double TabContrast(Windows.UI.Color a, Windows.UI.Color b)
            {
                var aL = Luminance(new Microsoft.UI.Xaml.Media.SolidColorBrush(a));
                var bL = Luminance(new Microsoft.UI.Xaml.Media.SolidColorBrush(b));
                return (Math.Max(aL, bL) + .05) / (Math.Min(aL, bL) + .05);
            }
            var white = Windows.UI.Color.FromArgb(255, 255, 255, 255);
            var pale = Windows.UI.Color.FromArgb(255, 234, 250, 244);
            var selected = Windows.UI.Color.FromArgb(255, 174, 199, 212);
            Record("SelectedRegularTabsHaveWhiteBackgroundContrast",
                new[] { white, pale }.All(tone => new[] { Microsoft.UI.Xaml.ElementTheme.Light, Microsoft.UI.Xaml.ElementTheme.Dark }.All(theme =>
                    MainWindow.CreateBrightSelectedTabPalette(selected, tone, theme, highContrast: false, brightHorizontal: true) is { } colors &&
                    TabContrast(colors.Fill, colors.Text) >= 4.5 &&
                    TabContrast(colors.Outline, colors.Fill) >= 3 &&
                    TabContrast(colors.Outline, tone) >= 3)));
            var originalWikipedia = window.Store.Bookmarks.FirstOrDefault(b =>
                b.Url == "https://www.wikipedia.org") ??
                window.Store.AddBookmark("Wikipedia", "https://www.wikipedia.org");
            foreach (var duplicate in window.Store.Bookmarks
                         .Where(b => b.Url == "https://www.google.com")
                         .ToList())
                window.Store.RemoveBookmark(duplicate);
            var originalGoogle = window.Store.AddBookmark("Google", "https://www.google.com");
            await RunStartPageEditAsync(tab1, window.StartPageUri,
                "(() => { const tile = document.querySelector('[data-favorite-url=\"https://www.wikipedia.org\"]'); tile.querySelector('.icon').dispatchEvent(new MouseEvent('contextmenu',{bubbles:true,clientX:20,clientY:20})); document.querySelector('#favoriteContextMenu [data-action=\"edit\"]').click(); const input = tile.querySelector('.favorite-name-input'); input.value='Wikipedia Edited'; input.dispatchEvent(new KeyboardEvent('keydown',{key:'Enter',bubbles:true})); })()");
            await WaitUntilAsync(
                () => window.Store.Bookmarks.Any(b =>
                    b.Url == "https://www.wikipedia.org" && b.Title == "Wikipedia Edited"),
                3000);
            await RunStartPageEditAsync(tab1, window.StartPageUri,
                "(() => { const tile = document.querySelector('[data-favorite-url=\"https://www.google.com\"]'); tile.querySelector('.icon').dispatchEvent(new MouseEvent('contextmenu',{bubbles:true,clientX:20,clientY:20})); document.querySelector('#favoriteContextMenu [data-action=\"remove\"]').click(); })()");
            await WaitUntilAsync(
                () => window.Store.Bookmarks.All(b => b.Url != "https://www.google.com"),
                3000);
            await RunStartPageEditAsync(tab1, window.StartPageUri,
                "(() => { const icon = document.querySelector('[data-favorite-url=\"https://www.wikipedia.org\"] .icon'); icon.dispatchEvent(new MouseEvent('contextmenu',{bubbles:true,clientX:20,clientY:20})); document.querySelector('#favoriteContextMenu [data-action=\"add\"]').click(); const form=document.querySelector('#favoriteDialog form'); form.elements.title.value='Added Favorite'; form.elements.url.value='https://favorite-editor-test.example'; form.dispatchEvent(new Event('submit',{bubbles:true,cancelable:true})); })()");
            await WaitUntilAsync(
                () => window.Store.Bookmarks.Any(b =>
                    b.Url == "https://favorite-editor-test.example/" && b.Title == "Added Favorite"),
                3000);
            Record(
                "StartPageFavoriteEditor",
                window.Store.Bookmarks.Any(b =>
                    b.Url == "https://www.wikipedia.org" && b.Title == "Wikipedia Edited") &&
                window.Store.Bookmarks.All(b => b.Url != "https://www.google.com") &&
                window.Store.Bookmarks.Any(b =>
                    b.Url == "https://favorite-editor-test.example/" && b.Title == "Added Favorite"),
                "context-menu add, rename, and remove favorite");
            window.Store.RenameBookmark(originalWikipedia, "Wikipedia");
            window.Store.AddBookmark(originalGoogle.Title, originalGoogle.Url);
            var added = window.Store.Bookmarks.FirstOrDefault(b =>
                b.Url == "https://favorite-editor-test.example/");
            if (added is not null) window.Store.RemoveBookmark(added);
            await Task.Delay(500);

            await RunStartPageEditAsync(tab1, window.StartPageUri,
                "(() => { const checkbox = document.querySelector('[data-id=\"favorites\"] input'); checkbox.checked = false; checkbox.dispatchEvent(new Event('change', { bubbles: true })); })()");
            await WaitUntilAsync(
                () => !StartPageManager.GetSections(window.Store).First(s => s.Id == "favorites").Enabled,
                3000);
            Record(
                "StartPageToggleFunction",
                !StartPageManager.GetSections(window.Store).First(s => s.Id == "favorites").Enabled,
                "host persisted section toggle");
            await Task.Delay(300);

            var beforeOrder = StartPageManager.GetSections(window.Store);
            var favoritesIndex = beforeOrder.FindIndex(s => s.Id == "favorites");
            var moveDirection = favoritesIndex < beforeOrder.Count - 1 ? 1 : -1;
            await RunStartPageEditAsync(tab1, window.StartPageUri,
                $"document.querySelector('[data-id=\"favorites\"] [data-move=\"{moveDirection}\"]').click()");
            await WaitUntilAsync(
                () =>
                {
                    var order = StartPageManager.GetSections(window.Store);
                    return order.FindIndex(s => s.Id == "favorites") != favoritesIndex;
                },
                3000);
            Record(
                "StartPageReorderFunction",
                StartPageManager.GetSections(window.Store).FindIndex(s => s.Id == "favorites") != favoritesIndex,
                "host persisted section reorder");
            await Task.Delay(1000);

            await RunStartPageEditAsync(tab1, window.StartPageUri,
                "(() => { const toggle = document.getElementById('backgroundToggle'); toggle.checked = true; toggle.dispatchEvent(new Event('change', { bubbles: true })); })()");
            await WaitUntilAsync(() => window.Store.GetBoolSetting("startpage_bg_enabled", false), 3000);
            var backgroundBefore = window.Store.GetBoolSetting("startpage_bg_enabled", false);
            var backgroundScript = await RunStartPageEditAsync(tab1, window.StartPageUri,
                "(() => { const toggle = document.getElementById('backgroundToggle'); toggle.checked = false; toggle.dispatchEvent(new Event('change', { bubbles: true })); return {found:!!toggle,checked:toggle.checked}; })()");
            await WaitUntilAsync(
                () => !window.Store.GetBoolSetting("startpage_bg_enabled", false),
                3000);
            Record(
                "StartPageBackgroundFunction",
                backgroundBefore && !window.Store.GetBoolSetting("startpage_bg_enabled", false),
                $"before={backgroundBefore}, after={window.Store.GetBoolSetting("startpage_bg_enabled", false)}, script={backgroundScript}");
            await Task.Delay(1000);
            await RunStartPageEditAsync(tab1, window.StartPageUri,
                "document.querySelector('[data-bg-id=\"coastal-mist\"]').click()");
            await WaitUntilAsync(
                () =>
                    window.Store.GetSetting("startpage_bg") == "coastal-mist" &&
                    window.Store.GetBoolSetting("startpage_bg_enabled", false),
                3000);
            Record(
                "StartPageBackgroundPresetFunction",
                window.Store.GetSetting("startpage_bg") == "coastal-mist" &&
                window.Store.GetBoolSetting("startpage_bg_enabled", false),
                "host persisted background preset");
            Record("WallpaperToolbarDoesNotBlur", window.StartPageChromeOverlaysPage);
            var centeredWallpaper = await tab1.Engine.ExecuteScriptAsync("""
                (() => getComputedStyle(document.getElementById('bgLayer')).backgroundPosition
                    .split(',').every(layer => layer.trim() === '50% 50%'))()
                """);
            Record("StartPageWallpaperRemainsCenteredAfterPresetChange", centeredWallpaper == "true");
            Record("StartPageWallpaperContinuesUnderDockedSidebar", await window.VerifyStartPageWallpaperUnderSidebarAsync());

            await NavigateAndWaitAsync(tab1, server.Url("/chrome-color"));
            await WaitUntilAsync(
                () => window.ToolbarTintColorForTest == Microsoft.UI.ColorHelper.FromArgb(255, 18, 52, 86),
                3000);
            Record("ToolbarTintUsesRenderedPagePixels",
                window.ToolbarTintColorForTest == Microsoft.UI.ColorHelper.FromArgb(255, 18, 52, 86));
            Record("ToolbarShowsPageBackdrop", window.ToolbarShowsPageBackdrop);
            Record("ToolbarAndTabStripHaveNoDivider", window.ToolbarChromeHasNoTabDivider);
            byte[] ambientRow = Enumerable.Range(0, 32)
                .SelectMany(x => x >= 27
                    ? new byte[] { 255, 204, 128, 255 }
                    : new byte[] { 30, 27, 24, 255 })
                .ToArray();
            var ambientTint = MainWindow.PrepareAmbientChromeBand(ambientRow);
            Record("ToolbarAmbientBandRejectsBrightSiteButtons",
                ambientTint == Microsoft.UI.ColorHelper.FromArgb(255, 24, 27, 30) &&
                Enumerable.Range(0, 32).All(x => ambientRow[x * 4] == 30 &&
                    ambientRow[x * 4 + 1] == 27 && ambientRow[x * 4 + 2] == 24));

            byte[] broadSearchHeader = Enumerable.Range(0, 32)
                .SelectMany(x => x is >= 6 and <= 25
                    ? new byte[] { 54, 48, 42, 255 }
                    : new byte[] { 21, 19, 16, 255 }).ToArray();
            var pageEdgeTint = MainWindow.PrepareAmbientChromeBand(broadSearchHeader);
            Record("ToolbarTintUsesPageBesideWideSearchField",
                pageEdgeTint == Microsoft.UI.ColorHelper.FromArgb(255, 16, 19, 21));

            await NavigateAndWaitAsync(tab1, server.Url("/theme-aware"));
            await window.SetThemeAsync(Microsoft.UI.Xaml.ElementTheme.Dark);
            await Task.Delay(200);
            var darkBg = await tab1.Engine.ExecuteScriptAsync("getComputedStyle(document.body).backgroundColor");
            var darkSelected = Luminance(tab1.SelectedBrush);
            var darkUnselected = Luminance(tab1.UnselectedBrush);
            var darkText = Luminance(tab1.TextBrush);
            await window.SetThemeAsync(Microsoft.UI.Xaml.ElementTheme.Light);
            await Task.Delay(200);
            var lightBg = await tab1.Engine.ExecuteScriptAsync("getComputedStyle(document.body).backgroundColor");
            Record("ThemeSwitch", darkBg.Contains("24, 32, 40") && lightBg.Contains("241, 244, 248"), $"dark={darkBg}, light={lightBg}");
            var lightSelected = Luminance(tab1.SelectedBrush);
            var lightUnselected = Luminance(tab1.UnselectedBrush);
            var lightText = Luminance(tab1.TextBrush);
            var darkFillRatio = Math.Max(darkSelected, darkUnselected) / Math.Min(darkSelected, darkUnselected);
            var lightFillRatio = Math.Max(lightSelected, lightUnselected) / Math.Min(lightSelected, lightUnselected);
            var darkTextContrast = Contrast(darkSelected, darkText);
            var lightTextContrast = Contrast(lightSelected, lightText);
            Record("TabStripThemeContrast",
                darkFillRatio >= 1.15 && lightFillRatio >= 1.15 &&
                darkTextContrast >= 4.5 && lightTextContrast >= 4.5,
                $"fill dark={darkFillRatio:F2}:1 light={lightFillRatio:F2}:1; text dark={darkTextContrast:F2}:1 light={lightTextContrast:F2}:1");

            await window.SetThemeAsync(Microsoft.UI.Xaml.ElementTheme.Dark);
            await NavigateAndWaitAsync(tab1, server.Url("/white-chrome"));
            await WaitUntilAsync(() => window.ChromePaletteForTest.Toolbar == Microsoft.UI.Xaml.ElementTheme.Light &&
                window.ToolbarTintColorForTest == Microsoft.UI.Colors.White, 5000);
            var brightChrome = window.ChromePaletteForTest;
            Record("SidebarBackingMatchesPageTint", window.SidebarBackingColorForTest == Microsoft.UI.Colors.White);
            var activeOutline = Luminance(tab1.SelectedOutlineBrush);
            Record("ActiveTabOutlineOnWhitePage", Contrast(1, activeOutline) >= 3 &&
                Contrast(Luminance(tab1.SelectedBrush), activeOutline) >= 3 &&
                Contrast(Luminance(tab1.UnselectedBrush), activeOutline) >= 3);
            var googleTab = MainWindow.CreatePageTabPalette(Microsoft.UI.ColorHelper.FromArgb(255, 32, 33, 36), Microsoft.UI.Xaml.ElementTheme.Dark);
            Record("SelectedTabUsesPageHue", googleTab.Selected.B - googleTab.Selected.R <= 5 &&
                Contrast(Luminance(new Microsoft.UI.Xaml.Media.SolidColorBrush(googleTab.Selected)),
                    Luminance(new Microsoft.UI.Xaml.Media.SolidColorBrush(googleTab.Unselected))) >= 1.15);
            Record("WhitePageChromeContrastInDarkMode",
                window.CurrentTheme == Microsoft.UI.Xaml.ElementTheme.Dark &&
                brightChrome.Toolbar == Microsoft.UI.Xaml.ElementTheme.Light &&
                brightChrome.Tabs == Microsoft.UI.Xaml.ElementTheme.Light &&
                Contrast(1, Luminance(brightChrome.Navigation)) >= 4.5 &&
                Contrast(1, Luminance(brightChrome.Address)) >= 4.5 &&
                Contrast(1, Luminance(tab1.TextBrush)) >= 4.5);
            await window.SetThemeAsync(Microsoft.UI.Xaml.ElementTheme.Light);
            await NavigateAndWaitAsync(tab1, server.Url("/chrome-color"));
            await WaitUntilAsync(() => window.ChromePaletteForTest.Toolbar == Microsoft.UI.Xaml.ElementTheme.Dark, 5000);
            var darkChrome = window.ChromePaletteForTest;
            Record("DarkPageChromeContrastInLightMode",
                window.CurrentTheme == Microsoft.UI.Xaml.ElementTheme.Light &&
                darkChrome.Toolbar == Microsoft.UI.Xaml.ElementTheme.Dark &&
                darkChrome.Tabs == Microsoft.UI.Xaml.ElementTheme.Dark &&
                Contrast(0.12, Luminance(darkChrome.Navigation)) >= 4.5 &&
                Contrast(0.12, Luminance(darkChrome.Address)) >= 4.5 &&
                Contrast(0.12, Luminance(tab1.TextBrush)) >= 4.5);

            var mem1 = MeasureTotalMemoryMb();

            var urlResolved = AddressBarParser.Resolve("example.com");
            var searchResolved = AddressBarParser.Resolve("meridian browser");
            Record("SearchVsUrlDetection",
                urlResolved.Host == "example.com" && searchResolved.Host == "www.google.com" && searchResolved.Query.Contains("meridian%20browser"),
                $"url={urlResolved.Host}, search={searchResolved.Host}");

            var pageA = server.Url("/pageA");
            var pageB = server.Url("/pageB");

            await NavigateAndWaitAsync(tab1, pageA);
            Record("NavigatePageA", tab1.Engine.State.Title == "Page A", tab1.Engine.State.Title);

            await NavigateAndWaitAsync(tab1, pageB);
            Record("Navigate", tab1.Engine.State.Title == "Page B" && tab1.Engine.State.CanGoBack, tab1.Engine.State.Title);

            Record("BackButtonEnabledAndInvoked", window.InvokeNavigationButtonForTest(forward: false));
            await WaitUntilAsync(() => tab1.Engine.State.Title == "Page A", 5000);
            Record("Back", tab1.Engine.State.Title == "Page A" && tab1.Engine.State.CanGoForward, tab1.Engine.State.Title);

            Record("ForwardButtonEnabledAndInvoked", window.InvokeNavigationButtonForTest(forward: true));
            await WaitUntilAsync(() => tab1.Engine.State.Title == "Page B", 5000);
            Record("Forward", tab1.Engine.State.Title == "Page B", tab1.Engine.State.Title);
            var recovery = await window.VerifyTabRecoveryForTestAsync(tab1, pageA, pageB);
            Record("NewTabMenuReopensRecentlyClosed", recovery.Recent);
            Record("PrivateTabMenuAndShortcutRegistered", window.VerifyPrivateTabEntryForTest());
            Record("ProfileMenuOffersPrivateWindow", window.ProfileMenuOffersPrivateWindowForTest);
            Record("PrivateAddressUsesDuckDuckGoAndLeavesDirectUrlsAlone",
                PrivateBrowsingWindow.ResolvePrivateAddress("Meridian private fixture").Host == "duckduckgo.com" &&
                PrivateBrowsingWindow.ResolvePrivateAddress("https://example.test/a").AbsoluteUri == "https://example.test/a");
            Record("BackHistorySelectsActualEntry", recovery.Back);
            Record("ForwardHistorySelectsActualEntry", recovery.Forward);
            Record("PrecisionTouchpadHistorySwipeRecognition", PrecisionHistorySwipeRecognizer.VerifyFixture());
            Record("AddressFieldMatchesToolbarGlassWithRefreshOnly", window.AddressHasRefreshAndGlassForTest);
            Record("AddressZoomResetAppearsOnlyWhenZoomed", window.VerifyAddressZoomChipForTest());

            var tab2 = await window.OpenTabAsync(pageA, activate: true);
            await WaitUntilAsync(() => tab2.Engine.State.Title == "Page A", 5000);
            Record("OpenTab", window.Tabs.Count == 2 && ReferenceEquals(window.ActiveTab, tab2));
            Record("TabStripShownWithTwoTabs", window.IsTabStripVisible);
            Record("NamedGroupsAndVerticalTabsPreserveSelection", window.VerifyTabOrganizationForTest());
            Record("SidebarButtonShowsAndHidesVerticalTabs", await window.VerifySidebarVerticalButtonForTestAsync());
            Record("SidebarReferenceLayoutKeepsTabsAndDownloads", await window.VerifyReferenceSidebarForTestAsync());
            Record("SidebarOpeningKeepsAddressSuggestionsClosed", await window.VerifySidebarDoesNotOpenAddressSuggestionsAsync());
            Record("SidebarGlassIsContinuousWithoutFooterRule", await window.VerifyContinuousSidebarMaterialAsync());
            Record("SidebarFooterFitsWithOneSettingsLogo", await window.VerifySidebarFooterFitsForTestAsync());
            var smartAddress = await window.VerifySmartAddressBarAsync(tab1);
            Record("SmartAddressLocalCategories", smartAddress.Categories);
            Record("SmartAddressSwitchesWithoutNavigation", smartAddress.SwitchTab);
            Record("SmartAddressCalculatorCopiesWithoutNavigation", smartAddress.Calculate);
            Record("SmartAddressQueriesStayInProfileAndClear", smartAddress.ProfileOnly);
            Record("SmartAddressRemovesOnlyTheChosenRecentSearch", window.VerifyRemoveRecentAddressSuggestionForTest());
            var overview = await window.VerifyTabOverviewMotionAsync();
            Record("TabOverviewRapidReverse", overview.Reverse);
            Record("TabOverviewEscapeAndInput", overview.Escape);
            Record("TabOverviewSelectCard", overview.Select);
            Record("TabOverviewReducedMotion", overview.Reduced);
            Record("TabOverviewCloseZoomReachesLivePageBounds", overview.CloseZoom);
            if (overview.Snapshot is { } snapshot)
                Record("TabOverviewSnapshotFlightBothDirections", snapshot);
            Record("TabOverviewGlassInLightAndDark", window.VerifyTabOverviewGlassForTest());
            Record("OverviewPinchBothWaysKeepsThePageWithoutSnapshotZoom", await window.VerifyOverviewPinchFadeAsync());
            Record("OverviewToolbarButtonUsesSurfaceMotionBothWays", await window.VerifyOverviewToolbarMotionAsync());
            Record("OverviewNewTabTileFollowsCardsInFullContentArea", await window.VerifyOverviewNewTabTileAsync());
            Record("OverviewUsesAddressSearchAndHidesDownloadsOnlyWhileOpen", await window.VerifyOverviewReferenceForTestAsync());
            Record("OverviewBackgroundThumbnailAndPointerMotion", await window.VerifyOverviewPointerDismissAndBackgroundThumbnailAsync());
            Record("OverviewSelectionUsesMeridianBlueGlass", window.VerifyOverviewBlueSelectionForTest());
            Record("TabStripUsesSharedRoundedTrack", window.TabStripUsesSharedTrackForTest);

            window.ReorderTab(0, 1);
            Record("ReorderTabs", ReferenceEquals(window.Tabs[0], tab2) && ReferenceEquals(window.Tabs[1], tab1));

            var countBeforePopup = window.Tabs.Count;
            await tab2.Engine.ExecuteScriptAsync($"window.open('{server.Url("/popup")}')");
            await WaitUntilAsync(() => window.Tabs.Count == countBeforePopup + 1, 5000);
            Record("PopupOpensNewTab", window.Tabs.Count == countBeforePopup + 1);

            await Task.Delay(300);
            var suspended = await tab1.Engine.TrySuspendAsync();
            Record("SuspendBackgroundTab", suspended);

            window.SelectTab(tab1);
            await WaitUntilAsync(() => ReferenceEquals(window.ActiveTab, tab1), 2000);
            var titleAfterResume = await tab1.Engine.ExecuteScriptAsync("document.title");
            Record("ResumeOnActivation", titleAfterResume.Contains("Page B"), titleAfterResume);

            while (window.Tabs.Count < 10)
                await window.OpenTabAsync(pageA, activate: false);
            await Task.Delay(500);
            var mem10 = MeasureTotalMemoryMb();

            for (var i = 0; i < window.Tabs.Count; i++)
            {
                if (!ReferenceEquals(window.Tabs[i], window.ActiveTab))
                {
                    window.Tabs[i].Engine.SetBackgroundMemoryMode(true);
                    await window.Tabs[i].Engine.TrySuspendAsync();
                }
            }
            await Task.Delay(500);
            var mem10Bg = MeasureTotalMemoryMb();
            var memLine = $"MEMORY: 1_tab={mem1:F1}MB, 10_tabs={mem10:F1}MB, 10_tabs_9bg_low={mem10Bg:F1}MB";
            lines.Add(memLine);
            Console.WriteLine(memLine);

            // Part 2 checks
            await NavigateAndWaitAsync(window.ActiveTab!, server.Url("/find"));
            var findCount = await window.FindInPageAsync("meridian");
            await window.ClearFindAsync();
            Record("FindInPage", findCount == 3, $"count={findCount}");

            var receiptStart = DateTimeOffset.UtcNow;
            var sourcePage = server.Url("/find");
            var downloadTab = window.ActiveTab!;
            var dlCountBefore = window.Store.Downloads.Count;
            await downloadTab.Engine.ExecuteScriptAsync($"location.href='{server.Url("/download")}'");
            await WaitUntilAsync(() => window.Store.Downloads.Count > dlCountBefore, 8000);
            var firstDownload = window.Store.Downloads.Count > dlCountBefore ? window.Store.Downloads[0] : null;
            var dlOk = firstDownload is { Status: "Saved to Vault" } && File.Exists(firstDownload.FilePath) &&
                string.Equals(Path.GetDirectoryName(firstDownload.FilePath), window.VaultUnsortedForTest, StringComparison.OrdinalIgnoreCase) &&
                await File.ReadAllTextAsync(firstDownload.FilePath) == "meridian download test";
            Record("Downloads", dlOk, firstDownload?.FileName ?? "none");
            Record("DownloadsButtonShownWhenPresent", window.IsDownloadsButtonVisible);

            var firstRecord = dlOk ? window.ReadVaultForTest().SingleOrDefault(entry =>
                entry.FullPath.Equals(firstDownload!.FilePath, StringComparison.OrdinalIgnoreCase)) : null;
            Record("VaultRecordsSourceForCompletedDownload",
                firstRecord is not null && firstRecord.SourcePageUri == sourcePage &&
                firstRecord.DownloadedUtc >= receiptStart && firstRecord.DownloadedUtc <= DateTimeOffset.UtcNow &&
                firstRecord.Organization == "Unsorted" &&
                string.Equals(firstRecord.FileType.ToString(), "Document", StringComparison.OrdinalIgnoreCase));

            // Reopen the page to perform a distinct navigation, then download a
            // different payload using the same Content-Disposition filename.
            await NavigateAndWaitAsync(downloadTab, server.Url("/find?second=1"));
            var secondSource = server.Url("/find?second=1");
            var secondCountBefore = window.Store.Downloads.Count;
            await downloadTab.Engine.ExecuteScriptAsync($"location.href='{server.Url("/download?second=1")}'");
            await WaitUntilAsync(() => window.Store.Downloads.Count > secondCountBefore, 8000);
            var secondDownload = window.Store.Downloads.Count > secondCountBefore ? window.Store.Downloads[0] : null;
            var differentFiles = dlOk && secondDownload is { Status: "Saved to Vault" } &&
                !secondDownload.FilePath.Equals(firstDownload!.FilePath, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(Path.GetDirectoryName(secondDownload.FilePath), window.VaultUnsortedForTest, StringComparison.OrdinalIgnoreCase) &&
                File.Exists(secondDownload.FilePath) &&
                await File.ReadAllTextAsync(firstDownload.FilePath) == "meridian download test" &&
                await File.ReadAllTextAsync(secondDownload.FilePath) == "meridian second download";
            Record("VaultSameNameDoesNotOverwrite", differentFiles &&
                firstDownload!.FileName == "meridian-test.txt" && secondDownload!.FileName == "meridian-test (1).txt");
            Record("VaultPersistsDistinctSourceRecords", differentFiles && window.ReadVaultForTest().Any(entry =>
                entry.FullPath.Equals(secondDownload!.FilePath, StringComparison.OrdinalIgnoreCase) && entry.SourcePageUri == secondSource));
            Record("VaultNormalizesUnsafeFileNames",
                MainWindow.SafeVaultFileName("NUL.txt") == "_NUL.txt" &&
                MainWindow.SafeVaultFileName(@"..\outside.txt") == "outside.txt" &&
                MainWindow.SafeVaultFileName("filename.txt   ") == "filename.txt");

            var project = window.CreateVaultProjectForTest("Vault fixture project");
            Record("VaultProjectPickerShowsActiveAndUnsorted", window.VerifyVaultProjectPickerForTest(project.Name));
            Record("VaultActiveProjectPersists", window.ReadActiveVaultProjectForTest() == project);
            var vaultRoot = Path.GetDirectoryName(window.VaultUnsortedForTest)!;
            var projectFolder = Path.Combine(vaultRoot, project.FolderName);
            var projectSource = server.Url("/find?project=1");
            await NavigateAndWaitAsync(downloadTab, projectSource);
            var projectCountBefore = window.Store.Downloads.Count;
            bool projectStarted;
            try
            {
                await downloadTab.Engine.ExecuteScriptAsync($"location.href='{server.Url("/download?project=1")}'");
                await WaitUntilAsync(() => window.StartedVaultProjectForTest == project.Name, 6000);
                projectStarted = window.StartedVaultProjectForTest == project.Name &&
                    window.Store.Downloads.Count == projectCountBefore;
                await WaitUntilAsync(() => window.VaultTransferIndicatorsVisibleForTest, 1600);
                Record("VaultShowsIndicatorsDuringDownloadBeforeFiling", window.VaultTransferIndicatorsVisibleForTest);
                await WaitUntilAsync(() => window.VaultTransferProgressVisibleForTest("vault-project.txt", 50), 3500);
                Record("VaultSidebarDisplaysRealHalfDownload", window.VaultTransferProgressVisibleForTest("vault-project.txt", 50));
                Record("DownloadsToolbarRingDisplaysRealHalfDownload", window.ToolbarDownloadRingAtForTest(50));
                Record("DownloadsPopupDisplaysRealHalfDownload", await window.VerifyActiveDownloadsPopupForTestAsync("vault-project.txt", 50));
                window.SetVaultProjectForTest(null);
            }
            finally { server.ReleaseVaultProjectDownload(); }

            await WaitUntilAsync(() => window.Store.Downloads.Count > projectCountBefore, 9000);
            Record("VaultClearsDownloadIndicatorsAfterCompletion", !window.VaultTransferIndicatorsVisibleForTest);
            Record("DownloadsToolbarRingClearsAfterCompletion", window.ToolbarDownloadRingClearedForTest);
            await WaitUntilAsync(() => window.DownloadsCompletionCheckForTest, 1500);
            Record("DownloadsToolbarShowsCheckAfterFiling", window.DownloadsCompletionCheckForTest);
            var projectDownload = window.Store.Downloads.Count > projectCountBefore ? window.Store.Downloads[0] : null;
            var projectRoute = projectDownload is { Status: "Saved to Vault" } &&
                Path.GetDirectoryName(projectDownload.FilePath) == projectFolder &&
                File.Exists(projectDownload.FilePath) && new FileInfo(projectDownload.FilePath).Length == 4096;
            Record("VaultActiveProjectRoutesBrowserDownload", projectRoute);
            Record("VaultDownloadKeepsProjectChosenAtStart", projectStarted && projectRoute &&
                window.ReadActiveVaultProjectForTest() is null && window.ReadVaultForTest().Any(entry =>
                    entry.FullPath.Equals(projectDownload!.FilePath, StringComparison.OrdinalIgnoreCase) &&
                    entry.Organization == project.Name && entry.SourcePageUri == projectSource));
            await NavigateAndWaitAsync(downloadTab, server.Url("/find?after=1"));
            var finalCountBefore = window.Store.Downloads.Count;
            await downloadTab.Engine.ExecuteScriptAsync($"location.href='{server.Url("/download?after=1")}'");
            await WaitUntilAsync(() => window.Store.Downloads.Count > finalCountBefore, 8000);
            var unsortedAfter = window.Store.Downloads.Count > finalCountBefore ? window.Store.Downloads[0] : null;
            Record("VaultClearingProjectReturnsNewDownloadsToUnsorted",
                unsortedAfter is { Status: "Saved to Vault" } &&
                Path.GetDirectoryName(unsortedAfter.FilePath) == window.VaultUnsortedForTest);
            Record("VaultChangingProjectsLeavesOldFilesInPlace",
                dlOk && File.Exists(firstDownload!.FilePath) &&
                await File.ReadAllTextAsync(firstDownload.FilePath) == "meridian download test");


            var vaultList = await window.OpenVaultListForTestAsync();
            Record("VaultNativeListShowsPreviouslyDownloadedFiles", window.VaultListIsOpenForTest &&
                vaultList.VisibleRowsForTest.Any(row => row.Name == "meridian-test.txt") &&
                vaultList.VisibleRowsForTest.Any(row => row.Name == "vault-project.txt"));
            var vaultSearchTime = Stopwatch.StartNew();
            await vaultList.SetSearchForTestAsync("vault-project.txt");
            vaultSearchTime.Stop();
            Record("VaultSearchByFileNameWithinOneSecond",
                vaultSearchTime.ElapsedMilliseconds < 1000 &&
                vaultList.VisibleRowsForTest.Count == 1 && vaultList.VisibleRowsForTest[0].Name == "vault-project.txt",
                $"{vaultSearchTime.ElapsedMilliseconds}ms");
            await vaultList.SetSearchForTestAsync("Vault fixture project");
            Record("VaultSearchesByProject", vaultList.VisibleRowsForTest.Count == 1 &&
                vaultList.VisibleRowsForTest[0].Project == project.Name);
            await vaultList.SetSearchForTestAsync("document");
            Record("VaultSearchesByFileType", vaultList.VisibleRowsForTest.Count >= 4 &&
                vaultList.VisibleRowsForTest.All(row => row.Type == "Document"));
            await vaultList.SetSearchForTestAsync("127.0.0.1");
            Record("VaultSearchesBySourceWebsite", vaultList.VisibleRowsForTest.Count >= 4 &&
                vaultList.VisibleRowsForTest.All(row => row.Website == "127.0.0.1" && row.HasSource));
            await vaultList.SetSearchForTestAsync("no-such-vault-file-fixture");
            Record("VaultSearchShowsNoMatches", vaultList.VisibleRowsForTest.Count == 0 &&
                vaultList.StatusForTest == "No matching files.");
            Record("VaultSearchLeavesFilesAndCurrentTabInPlace",
                window.CloseVaultListForTest() && !window.VaultListIsOpenForTest &&
                ReferenceEquals(downloadTab, window.ActiveTab) && projectRoute && File.Exists(projectDownload!.FilePath));



            Record("VaultToolbarSearchUsesRealFilesAndReturnsToDesk", await window.VerifyVaultToolbarSearchAsync("vault-project.txt"));
            var deskCatalog = new Meridian.Core.Data.VaultDownloadCatalog(Path.Combine(window.Store.RootDir, "vault.sqlite3"));
            var fixtureImage = Path.Combine(projectFolder, "desk-image.png");
            var fixturePalette = Path.Combine(projectFolder, "desk-colors.gpl");
            var fixtureFont = Path.Combine(projectFolder, "desk-font.ttf");
            var fixtureAudio = Path.Combine(projectFolder, "desk-audio.wav");
            var fixtureVideo = Path.Combine(projectFolder, "desk-video.mp4");
            File.Copy(Path.Combine(AppContext.BaseDirectory, "Assets", "Logo", "logo-1024.png"), fixtureImage);
            File.Copy(Path.Combine(AppContext.BaseDirectory, "Assets", "Fonts", "Inter_18pt-Regular.ttf"), fixtureFont);
            File.WriteAllText(fixturePalette, "GIMP Palette\nName: Test colors\nColumns: 3\n#\n236 83 81 Coral\n78 174 169 Jade\n59 81 127 Steel\n");
            WriteSilentDeskWav(fixtureAudio);
            var sourceImage = await Windows.Storage.StorageFile.GetFileFromPathAsync(fixtureImage);
            var videoDirectory = await Windows.Storage.StorageFolder.GetFolderFromPathAsync(projectFolder);
            var videoFile = await videoDirectory.CreateFileAsync("desk-video.mp4", Windows.Storage.CreationCollisionOption.FailIfExists);
            var composition = new Windows.Media.Editing.MediaComposition();
            composition.Clips.Add(await Windows.Media.Editing.MediaClip.CreateFromImageFileAsync(sourceImage, TimeSpan.FromSeconds(3)));
            var videoEncoding = Windows.Media.MediaProperties.MediaEncodingProfile.CreateMp4(
                Windows.Media.MediaProperties.VideoEncodingQuality.Qvga);
            var videoCreated = await composition.RenderToFileAsync(videoFile,
                Windows.Media.Editing.MediaTrimmingPreference.Precise, videoEncoding);
            Record("VaultDeskLocalVideoFixture", videoCreated == Windows.Media.Transcoding.TranscodeFailureReason.None &&
                new FileInfo(fixtureVideo).Length > 64, videoCreated.ToString());
            var imageEntry = deskCatalog.Record(fixtureImage, projectSource, DateTimeOffset.UtcNow, project.Name);
            var paletteEntry = deskCatalog.Record(fixturePalette, null, DateTimeOffset.UtcNow, project.Name);
            var fontEntry = deskCatalog.Record(fixtureFont, null, DateTimeOffset.UtcNow, project.Name);
            var audioEntry = deskCatalog.Record(fixtureAudio, null, DateTimeOffset.UtcNow, project.Name);
            var videoEntry = deskCatalog.Record(fixtureVideo, null, DateTimeOffset.UtcNow, project.Name);
            Record("VaultUsesCompactWindowWithCloseAndOutsideDismiss", await window.VerifyCompactVaultDismissalForTestAsync());
            var vaultDesk = await window.OpenVaultDeskForTestAsync();
            Record("VaultReferenceDeskFiltersAndNewFolderCommands", await vaultDesk.VerifyVaultReferenceDeskForTestAsync());
            Record("VaultDeskUsesFinderLayoutAndIconGrid", await VerifyFinderDeskLayoutAsync(vaultDesk));
            Record("FindingsUsesOneToolbarAndSearch", vaultDesk.VerifyFindingsToolbarForTest());
            Record("VaultFinderGridAndListKeepFolderScope", await vaultDesk.VerifyVaultLayoutModesForTestAsync(project.Name));
            Record("FindingsSortingUsesTheCurrentFolderAndFiles", await vaultDesk.VerifyFindingsSortingForTestAsync(project.Name));
            Record("FindingsContextTargetsFolderAndSupportsSorting", await vaultDesk.VerifyFindingsFolderContextForTestAsync(project.Name));
            Record("FindingsMenusOfferApplicableFileAndFolderActions", FindingsContextCommands.VerifyMenuGroupsForTest());
            var disposableCopy = Path.Combine(window.Store.RootDir, "findings-action-copy-check");
            Directory.CreateDirectory(disposableCopy);
            var copiedFixture = FindingsCopyTools.CopyTo(vaultRoot, fixtureImage, disposableCopy);
            var zippedFixture = FindingsCopyTools.CompressZip(vaultRoot, fixtureImage, disposableCopy);
            using (var archive = System.IO.Compression.ZipFile.OpenRead(zippedFixture))
                Record("FindingsCopyAndZipKeepOriginalFixture", File.Exists(fixtureImage) &&
                    (await File.ReadAllBytesAsync(fixtureImage)).SequenceEqual(await File.ReadAllBytesAsync(copiedFixture)) &&
                    archive.Entries.Any(entry => entry.Name == "desk-image.png"));
            var movingFixture = FindingsCopyTools.Duplicate(vaultRoot, fixtureImage);
            var moveRecord = deskCatalog.Record(movingFixture, null, DateTimeOffset.UtcNow, project.Name);
            var shownDestination = VaultRelocation.PreviewMoveFileOut(deskCatalog, vaultRoot, moveRecord, disposableCopy);
            var movedFixture = VaultRelocation.MoveFileOut(deskCatalog, vaultRoot, moveRecord, disposableCopy,
                confirmedPath: shownDestination);
            Record("FindingsExplicitExternalMoveUpdatesCatalogWithoutChangingOriginal",
                movedFixture == shownDestination && File.Exists(movedFixture) && File.Exists(fixtureImage) &&
                !File.Exists(movingFixture) && deskCatalog.ReadRecent(500).All(row => row.FullPath != movingFixture));
            if (Environment.GetEnvironmentVariable("MERIDIAN_VAULT_DESIGN_SHOT") is { Length: > 0 } vaultDesignShot)
                Record("VaultReferenceCapturesNativeDesk", await vaultDesk.CaptureReferenceDeskForTestAsync(vaultDesignShot));
            Record("VaultNativeSidebarCanCloseAndReopen", vaultDesk.VerifyNativeVaultSidebarForTest());
            Record("VaultDeskProjectsAndUnsortedAreVisualCards", vaultDesk.ProjectsForTest.Any(
                       card => card.Name == project.Name && card.Count >= 6) &&
                vaultDesk.ProjectsForTest.Any(card => card.Name == "Unsorted" && card.IsActive && card.Count >= 3));
            await vaultDesk.OpenProjectForTestAsync(project.Name);
            Record("VaultDeskShowsOnlyFilesInSelectedProject", vaultDesk.FilesForTest.Count >= 6 &&
                vaultDesk.FilesForTest.All(tile => tile.Item.Organization == project.Name));
            Record("VaultFolderSidebarTracksSelectedFolder", vaultDesk.FolderNavigationForTest(project.Name, canDelete: true));
            await vaultDesk.OpenProjectForTestAsync("Unsorted");
            Record("VaultFolderSidebarProtectsUnsorted", vaultDesk.FolderNavigationForTest("Unsorted", canDelete: false));
            await vaultDesk.BackToFoldersForTestAsync();
            Record("VaultFolderSidebarReturnsToAllFolders", vaultDesk.FolderNavigationForTest(null, canDelete: false));
            var inactiveFolder = deskCatalog.CreateProject("Desk folder fixture", "Desk folder fixture", activate: false);
            await vaultDesk.RefreshAsync();
            Record("VaultDeskFolderListRefreshesWithoutChangingDownloadRouting",
                vaultDesk.ProjectsForTest.Any(card => card.ProjectId == inactiveFolder.Id) &&
                deskCatalog.GetActiveProject() is null);
            var imageVisual = await VaultDeskVisuals.LoadAsync(imageEntry, CancellationToken.None);
            var paletteVisual = await VaultDeskVisuals.LoadAsync(paletteEntry, CancellationToken.None);
            var fontVisual = await VaultDeskVisuals.LoadAsync(fontEntry, CancellationToken.None);
            Record("VaultDeskShowsImageThumbnail", imageVisual.Artwork is not null);
            Record("VaultDeskShowsColorSwatches", paletteVisual.Swatches.Count == 3 &&
                paletteVisual.Swatches[0].R == 236 && paletteVisual.Swatches[0].G == 83);
            Record("VaultDeskRendersPrivateFontSample", fontVisual.Artwork is not null, fontVisual.Note ?? "");

            var mediaProbe = new VaultDeskMediaPreview();
            var videoSurface = new Microsoft.UI.Xaml.Controls.MediaPlayerElement { Visibility = Microsoft.UI.Xaml.Visibility.Collapsed };
            var audioSurface = new Microsoft.UI.Xaml.Controls.MediaPlayerElement { Visibility = Microsoft.UI.Xaml.Visibility.Collapsed };
            try
            {
                await mediaProbe.EnterAsync(videoEntry, videoSurface);
                await WaitUntilAsync(() => mediaProbe.IsPlaying, 5500);
                Record("VaultDeskVideoPreviewPlaysMuted", mediaProbe.IsPlaying &&
                    videoSurface.Visibility == Microsoft.UI.Xaml.Visibility.Visible &&
                    videoSurface.MediaPlayer?.IsMuted == true);
                mediaProbe.Leave(videoSurface);
                Record("VaultDeskVideoPreviewStopsOnLeave", !mediaProbe.IsPlaying &&
                    videoSurface.Visibility == Microsoft.UI.Xaml.Visibility.Collapsed);
                await mediaProbe.EnterAsync(audioEntry, audioSurface);
                await WaitUntilAsync(() => mediaProbe.IsPlaying, 5500);
                Record("VaultDeskAudioPreviewPlaysQuietly", mediaProbe.IsPlaying && audioSurface.MediaPlayer is { Volume: > 0 and < 0.3 });
                mediaProbe.Leave(audioSurface);
                Record("VaultDeskAudioPreviewStopsOnLeave", !mediaProbe.IsPlaying);
            }
            finally
            {
                mediaProbe.Stop();
                window.CloseVaultListForTest();
            }
            Record("VaultDeskLeavesSavedPathsAlone", File.Exists(fixtureImage) && File.Exists(projectDownload!.FilePath));



            var dragPackage = new Windows.ApplicationModel.DataTransfer.DataPackage();
            var dragEntry = deskCatalog.ReadDeskProject(project.Name).Single(item => item.FullPath == projectDownload!.FilePath);
            var dragReady = await VaultFileDrag.SetCopyFileAsync(dragPackage, dragEntry);
            var dataView = dragPackage.GetView();
            var storageItems = dragReady ? await dataView.GetStorageItemsAsync() : [];
            Record("VaultDragOffersOriginalFileOnlyAsCopy",
                dragReady && dataView.RequestedOperation == Windows.ApplicationModel.DataTransfer.DataPackageOperation.Copy &&
                dataView.Contains(Windows.ApplicationModel.DataTransfer.StandardDataFormats.StorageItems) &&
                !dataView.Contains(Windows.ApplicationModel.DataTransfer.StandardDataFormats.Text) &&
                !dataView.Contains(Windows.ApplicationModel.DataTransfer.StandardDataFormats.WebLink) &&
                storageItems.Count == 1 && storageItems[0].Path == dragEntry.FullPath);

            var draftPage = server.Url("/save-point");
            await NavigateAndWaitAsync(downloadTab, draftPage);
            await downloadTab.Engine.ExecuteScriptAsync("""
                document.querySelector('#experience').value = 'Meridian draft fixture paragraph';
                document.querySelector('#comments').value = 'Meridian second fixture';
                document.querySelector('#password').value = 'not a real password';
                document.querySelector('#card').value = '0000000000000000';
                document.querySelector('#verification').value = 'test verification secret';
                document.querySelector('#hidden').value = 'hidden test text';
                document.querySelector('#credential-notes').value = 'sensitive test notes';
                document.querySelector('#masked-message').value = 'masked fixture';
                document.querySelector('#frame').contentDocument.querySelector('#description').value = 'framed text';
                """);
            var draftFields = await MainWindow.CaptureSavePointAsync(downloadTab.Engine, draftPage);
            Record("SavePointOffersOnlyEligibleVisibleTopLevelDraftFields", draftFields.Length == 2 &&
                draftFields.Any(f => f.Label == "Experience") && draftFields.Any(f => f.Label == "Comments"));
            var draftStore = new SavePointStore(window.Store.RootDir);
            var selectedDraft = draftFields.Where(f => f.Label == "Experience").ToArray();
            await draftStore.WriteAsync(draftPage, selectedDraft);
            var ciphertext = await File.ReadAllBytesAsync(Directory.GetFiles(
                Path.Combine(window.Store.RootDir, "save-points"), "*.draft").Single());
            var savedDraft = await new SavePointStore(window.Store.RootDir).ReadAsync(draftPage);
            var otherDraftPage = server.Url("/save-point?other=1");
            Record("SavePointEncryptsOnlySelectedFieldsAndScopesToExactPage", savedDraft?.Fields.SequenceEqual(selectedDraft) == true &&
                await draftStore.ReadAsync(otherDraftPage) is null &&
                !System.Text.Encoding.UTF8.GetString(ciphertext).Contains("Meridian draft fixture paragraph"));
            await NavigateAndWaitAsync(downloadTab, otherDraftPage);
            Record("SavePointRejectsRestoringIntoDifferentPage",
                await MainWindow.ApplySavePointAsync(downloadTab.Engine, draftPage, selectedDraft) == 0);
            await NavigateAndWaitAsync(downloadTab, draftPage);
            await downloadTab.Engine.ExecuteScriptAsync("document.querySelector('#comments').value = 'keep current edits';");
            var combinedDraft = (savedDraft?.Fields ?? []).Concat(draftFields.Where(f => f.Label == "Comments")).ToArray();
            var restoredDraftCount = await MainWindow.ApplySavePointAsync(downloadTab.Engine, draftPage, combinedDraft);
            var draftState = await downloadTab.Engine.ExecuteScriptAsync("""
                document.querySelector('#experience').value === 'Meridian draft fixture paragraph' &&
                document.querySelector('#comments').value === 'keep current edits' && window.draftEvents === 0
                """);
            Record("SavePointRestoresAfterReloadWithoutOverwritingOrSubmitting", restoredDraftCount == 1 && draftState == "true");
            draftStore.Forget(draftPage);
            Record("SavePointCanForgetTheLocalDraft", await draftStore.ReadAsync(draftPage) is null);
            Record("AutomaticSavePointDefaultsOff", !window.Store.GetBoolSetting(MainWindow.AutomaticDraftsSetting, false));
            window.SetAutomaticDrafts(true);
            try
            {
                await NavigateAndWaitAsync(downloadTab, otherDraftPage);
                await window.CheckAutomaticDraftForTestAsync();
                await downloadTab.Engine.ExecuteScriptAsync("""
                    const field = document.querySelector('#experience');
                    field.value = 'script-inserted text';
                    field.dispatchEvent(new Event('input', {bubbles:true}));
                    """);
                await window.CheckAutomaticDraftForTestAsync();
                Record("AutomaticSavePointIgnoresProgrammaticInput", await draftStore.ReadAsync(otherDraftPage) is null);

                var focusedDraftField = await downloadTab.Engine.ExecuteScriptAsync("""
                    (() => {
                        const field = document.querySelector('#experience');
                        field.value = '';
                        field.focus();
                        return document.activeElement === field;
                    })()
                    """);
                if (focusedDraftField != "true") throw new InvalidOperationException("Automatic draft fixture could not focus its field.");
                var draftEngine = (Meridian.Shell.Engine.WebView2TabEngine)downloadTab.Engine;
                await draftEngine.CallDevToolsProtocolAsync("Emulation.setFocusEmulationEnabled", """{"enabled":true}""");
                var browserInput = await draftEngine.CallDevToolsProtocolAsync("Input.insertText", """{"text":"Automatically typed fixture"}""");
                var typedState = await downloadTab.Engine.ExecuteScriptAsync("""
                    JSON.stringify({focus:document.activeElement?.id, length:document.querySelector('#experience').value.length,
                        events:window.draftEvents, trusted:window.draftTrusted, visible:document.visibilityState})
                    """);
                SavedCheckpoint? autoDraft = null;
                for (var attempt = 0; attempt < 20 && autoDraft is null; attempt++)
                {
                    await window.CheckAutomaticDraftForTestAsync();
                    autoDraft = await draftStore.ReadAsync(otherDraftPage);
                    if (autoDraft is null) await Task.Delay(100);
                }
                await draftEngine.CallDevToolsProtocolAsync("Emulation.setFocusEmulationEnabled", """{"enabled":false}""");
                Record("AutomaticSavePointSavesTrustedTyping", autoDraft?.Fields is [ { Label: "Experience", Value: "Automatically typed fixture" } ], typedState + " CDP " + browserInput);
                await NavigateAndWaitAsync(downloadTab, draftPage);
                await NavigateAndWaitAsync(downloadTab, otherDraftPage);
                string autoRestored = "false";
                for (var attempt = 0; attempt < 20 && autoRestored != "true"; attempt++)
                {
                    await window.CheckAutomaticDraftForTestAsync();
                    autoRestored = await downloadTab.Engine.ExecuteScriptAsync("""
                        document.querySelector('#experience').value === 'Automatically typed fixture' && window.draftEvents === 0
                        """);
                    if (autoRestored != "true") await Task.Delay(100);
                }
                Record("AutomaticSavePointRestoresWithoutUserCommandsOrSubmit", autoRestored == "true");
            }
            finally { window.SetAutomaticDrafts(false); }
            await window.ToggleVaultToolbarAsync(focus: false);
            var toolbarVaultOpened = window.VaultListIsOpenForTest;
            await window.ToggleVaultToolbarAsync(focus: false);
            Record("VaultCanStillToggleAndKeepPage", toolbarVaultOpened &&
                !window.VaultListIsOpenForTest && ReferenceEquals(downloadTab, window.ActiveTab));
            var downloadPopup = await window.VerifyDownloadsPopupForTestAsync();
            Record("DownloadsToolbarOpensPopupInBothThemes", downloadPopup.Opened && downloadPopup.Theme);
            Record("DownloadsPopupFiltersAndGroups", downloadPopup.Search && downloadPopup.Dates);
            Record("DownloadsPopupScrollsInsideTheList", downloadPopup.Scroll);
            Record("FileIconPackRendersInBothThemes", downloadPopup.Icons);
            Record("DownloadsPopupSearchAndClearUseGlassInBothThemes", downloadPopup.GlassHeader);
            Record("DownloadsPopupSearchAndClearStayCompactAndAligned", downloadPopup.CompactHeader);
            Record("DownloadsClearCanBeUndoneAfterReopening", downloadPopup.PersistentUndo);
            if (downloadTab.Engine is Engine.WebView2TabEngine imageEngine)
            {
                const string imageName = "meridian-inline-image.png";
                var imageCountBefore = window.Store.Downloads.Count;
                await imageEngine.CallDevToolsProtocolAsync("Runtime.evaluate", System.Text.Json.JsonSerializer.Serialize(new
                {
                    userGesture = true,
                    expression = """
                        (() => {
                            const canvas = document.createElement('canvas');
                            canvas.width = 8;
                            canvas.height = 8;
                            const ctx = canvas.getContext('2d');
                            ctx.fillStyle = '#2868aa';
                            ctx.fillRect(0, 0, 8, 8);
                            const a = document.createElement('a');
                            a.href = canvas.toDataURL('image/png');
                            a.download = 'meridian-inline-image.png';
                            a.click();
                        })()
                        """
                }));
                await WaitUntilAsync(() => window.Store.Downloads.Count > imageCountBefore &&
                    window.Store.Downloads.Any(d => d.FileName == imageName), 7000);
                var imageDownload = window.Store.Downloads.FirstOrDefault(d => d.FileName == imageName);
                bool saved = imageDownload is { Status: "Saved to Vault" } && File.Exists(imageDownload.FilePath);
                Record("InlineImageUsesVaultWithoutNativeDownloadPanel", saved && !imageEngine.NativeDownloadsPanelOpenForTest);
                if (saved)
                {
                    imageEngine.OpenNativeDownloadsPanelForTest();
                    // WebView2 raises its native dialog events asynchronously.
                    await Task.Delay(120);
                    await WaitUntilAsync(() => !imageEngine.NativeDownloadsPanelOpenForTest, 1200);
                }
                Record("ImageSaveClosesStrayNativeDownloadPanel", saved && !imageEngine.NativeDownloadsPanelOpenForTest);
            }
            Record("FileIconPackMapsAliasesAndUnknownExtensions", new (string File, string Icon)[]
            {
                ("Brand-Guidelines.pdf","pdf"), ("Footage-Pack.zip","zip"), ("Interview-Cut.mp4","mp4"),
                ("Meridian-Setup.exe","exe"), ("photo.JPEG","jpg"), ("page.htm","html"), ("README","file"), ("data.xyz","file")
            }.All(item => MeridianFileIcon.ResolveStem(item.File) == item.Icon));
            Record("DownloadsPopupLeavesVaultInSidebar", downloadPopup.SidebarVault);
            Record("DownloadsHoldAndContextOpenFindings", await window.VerifyFindingsDownloadShortcutsForTestAsync());
            Record("DownloadsPopupDismissLeavesFileAndVaultRecord", downloadPopup.KeepsFiles);
            var captionPieces = MainWindow.KeepCaptionOutsideAddress(
                new Windows.Graphics.RectInt32(0, 0, 600, 52), new Windows.Graphics.RectInt32(100, 7, 410, 38)).ToArray();
            Record("AddressControlsAreExcludedFromTitlebarDrag",
                captionPieces.Length == 2 && captionPieces[0].Width == 100 &&
                captionPieces[1].X == 510 && captionPieces[1].Width == 90);
            var paste = MainWindow.InsertAddressPaste("sample old query", 7, 3, " https://example.test/a%20b?q=1&ref=x\r\n ");
            Record("AddressPasteReplacesSelectionAndPreservesUrlCharacters",
                paste.Text == "sample https://example.test/a%20b?q=1&ref=x query" &&
                paste.Caret == paste.Text.Length - " query".Length);
            await downloadTab.Engine.ExecuteScriptAsync("window.previousDocument = true;");
            window.InvokeAddressRefreshForTest();
            await WaitUntilAsync(() => !downloadTab.Engine.State.IsLoading, 5000);
            var refreshVerified = false;
            for (var attempt = 0; attempt < 20 && !refreshVerified; attempt++)
            {
                refreshVerified = await downloadTab.Engine.ExecuteScriptAsync("window.previousDocument !== true && document.readyState === 'complete'") == "true";
                if (!refreshVerified) await Task.Delay(150);
            }
            Record("AddressRefreshReloadsTheCurrentPage", refreshVerified &&
                downloadTab.Engine.State.Uri?.AbsoluteUri == otherDraftPage.AbsoluteUri);
            var vaultUploadPage = server.Url("/vault-upload");
            await NavigateAndWaitAsync(downloadTab, vaultUploadPage);
            await window.OpenVaultDeskForTestAsync();
            var exposed = window.RevealVaultPageForDragForTest() && window.VaultWebPageExposedForDragForTest;
            Record("VaultDragExposesWebPageWithoutUnloadingDesk", exposed &&
                ReferenceEquals(downloadTab, window.ActiveTab));
            var expectedDrop = Path.GetFileName(dragEntry.FullPath) + ":" + new FileInfo(dragEntry.FullPath).Length;
            var siteReceivedFile = false;
            if (exposed && storageItems.Count == 1 && downloadTab.Engine is Engine.WebView2TabEngine dropEngine)
            {
                // Separately exercise the disposable page's real DataTransfer.files
                // via Chromium's test protocol. Windows packaging is checked above.
                foreach (var type in new[] { "dragEnter", "dragOver", "drop" })
                {
                    var json = System.Text.Json.JsonSerializer.Serialize(new
                    {
                        type, x = 60, y = 60,
                        data = new { items = Array.Empty<object>(), files = new[] { storageItems[0].Path }, dragOperationsMask = 1 }
                    });
                    await dropEngine.CallDevToolsProtocolAsync("Input.dispatchDragEvent", json);
                }
                for (var attempt = 0; attempt < 30 && !siteReceivedFile; attempt++)
                {
                    var received = await dropEngine.ExecuteScriptAsync("window.vaultReceived");
                    siteReceivedFile = received == System.Text.Json.JsonSerializer.Serialize(expectedDrop);
                    if (!siteReceivedFile) await Task.Delay(50);
                }
            }
            Record("VaultWebUploadTargetReceivesARealFile", siteReceivedFile);
            Record("VaultCancelRestoresDeskAndSourceFile", window.RestoreVaultAfterCancelForTest() &&
                File.Exists(dragEntry.FullPath) && new FileInfo(dragEntry.FullPath).Length == 4096);
            window.CloseVaultListForTest();



            Record("VaultMotionReversesAndKeepsHitTargetsStable", await window.VerifyVaultMotionForTestAsync());
            bool blocksBusyRecycle;
            using (VaultFolderLease.StartWrite(projectFolder))
                blocksBusyRecycle = VaultFolderLease.TryStartRecycle(projectFolder) is null;
            var blocksNewWriteDuringRecycle = false;
            using (var recycleLease = VaultFolderLease.TryStartRecycle(projectFolder))
            {
                if (recycleLease is not null)
                {
                    try { using var blockedWrite = VaultFolderLease.StartWrite(projectFolder); }
                    catch (IOException) { blocksNewWriteDuringRecycle = true; }
                }
            }
            Record("VaultRecycleCannotRaceAnActiveDownload", blocksBusyRecycle && blocksNewWriteDuringRecycle);

            var capturePackage = new Windows.ApplicationModel.DataTransfer.DataPackage();
            capturePackage.SetStorageItems(new[] { sourceImage }, readOnly: true);
            var captureBefore = new FileInfo(fixtureImage).Length;
            var captured = await window.SaveVaultImageForTestAsync(capturePackage.GetView(), project.Name);
            var imageRecord = deskCatalog.ReadDeskProject(project.Name).FirstOrDefault(row =>
                Path.GetFileName(row.FullPath) == "desk-image (1).png" && row.FileType == Meridian.Core.Data.VaultFileType.Image);
            Record("VaultImageDropCopiesIntoSelectedProject", captured.Succeeded && imageRecord is not null &&
                Path.GetDirectoryName(imageRecord.FullPath) == projectFolder && File.Exists(imageRecord.FullPath) &&
                new FileInfo(fixtureImage).Length == captureBefore, captured.Message ?? "");

            var imagePage = server.Url("/vault-image-page");
            await NavigateAndWaitAsync(downloadTab, imagePage);
            for (var attempt = 0; attempt < 30; attempt++)
            {
                if (await downloadTab.Engine.ExecuteScriptAsync("document.querySelector('img')?.naturalWidth > 0") == "true") break;
                await Task.Delay(60);
            }
            var imageLink = new Windows.ApplicationModel.DataTransfer.DataPackage();
            imageLink.SetWebLink(server.Url("/vault-test-pixel"));
            var renderedCapture = await window.SaveVaultImageForTestAsync(imageLink.GetView(), project.Name);
            Record("VaultImageDropAcceptsAnAlreadyRenderedPageImage", renderedCapture.Succeeded &&
                deskCatalog.ReadDeskProject(project.Name).Any(row =>
                    Path.GetFileName(row.FullPath) == "vault-test-pixel.png" && row.SourcePageUri == imagePage),
                renderedCapture.Message ?? "");
            var linkOnly = new Windows.ApplicationModel.DataTransfer.DataPackage();
            linkOnly.SetWebLink(server.Url("/not-an-image"));
            var linkAttempt = await window.SaveVaultImageForTestAsync(linkOnly.GetView(), project.Name);
            Record("VaultImageDropDoesNotFetchAPlainLink", !linkAttempt.Succeeded);


            var tempStore = new LocalDataStore(Path.Combine(Path.GetTempPath(), "meridian-selftest-store"));
            tempStore.ClearHistory();
            tempStore.RecordVisit("Test Page", "https://example.com/test");
            var histFound = tempStore.SearchHistory("Test").Any();
            tempStore.ClearHistory();
            Record("History", histFound && !tempStore.SearchHistory("Test").Any());

            var bm = tempStore.AddBookmark("Example", "https://example.com");
            tempStore.RenameBookmark(bm, "Example 2");
            var bmRenamed = tempStore.Bookmarks.Any(b => b.Title == "Example 2");
            tempStore.RemoveBookmark(bm);
            Record("Bookmarks", bmRenamed && tempStore.Bookmarks.Count == 0);

            tempStore.SaveSession(["https://example.com/1", "https://example.com/2"], 1);
            var loadedSession = tempStore.LoadSession();
            Record("SessionRestore", loadedSession is { TabUrls.Count: 2, ActiveIndex: 1 });

            await window.ActiveTab!.Engine.ExecuteScriptAsync(
                "window.__gpuInfo=null; navigator.mediaCapabilities.decodingInfo({type:'file',video:{contentType:'video/mp4; codecs=\"avc1.42E01E\"',width:1920,height:1080,bitrate:5000000,framerate:30}}).then(r=>window.__gpuInfo=JSON.stringify({supported:r.supported,smooth:r.smooth,powerEfficient:r.powerEfficient}))");
            string gpuJson = "null";
            for (var i = 0; i < 20; i++)
            {
                gpuJson = await window.ActiveTab!.Engine.ExecuteScriptAsync("window.__gpuInfo");
                if (gpuJson != "null") break;
                await Task.Delay(100);
            }
            Record("GpuDecode1080p", gpuJson.Contains("supported"), gpuJson);

            // Browser extension install, effect, and removal
            var testExtDir = FindTestExtensionDir();
            if (testExtDir is not null)
            {
                var ext = await window.ExtensionService.InstallFromFolderAsync(testExtDir);
                await window.UpdateExtensionsButtonVisibilityAsync();
                Record("ExtensionsButtonShownWhenInstalled", window.IsExtensionsButtonVisible);
                await NavigateAndWaitAsync(window.ActiveTab!, pageA);
                await WaitUntilAsync(() => (window.ActiveTab?.Engine.State.Title ?? "").StartsWith("[EXT] "), 3000);
                var extTitle = window.ActiveTab?.Engine.State.Title ?? "";
                Record("ExtensionMarksTitle", extTitle.StartsWith("[EXT] "), extTitle);

                var listed = await window.ExtensionService.ListAsync();
                Record("ExtensionListedInProfile", listed.Any(x => x.Id == ext.Id), ext.Id);

                await window.ExtensionService.RemoveAsync(ext.Id);
                var afterRemove = await window.ExtensionService.ListAsync();
                Record("ExtensionRemovedCleanly", afterRemove.All(x => x.Id != ext.Id));
                await window.UpdateExtensionsButtonVisibilityAsync();
                Record(
                    "ExtensionsButtonMatchesInstalledState",
                    window.IsExtensionsButtonVisible == (afterRemove.Count > 0),
                    $"installed={afterRemove.Count}");
            }
            else
            {
                Record("ExtensionTestDirFound", false, "tools\\testext not found");
            }

            // Toolbar & Tab behavior checks
            var pinTarget = window.Tabs[1];
            window.TogglePinTab(pinTarget);
            Record("PinPersistence", pinTarget.IsPinned && ReferenceEquals(window.Tabs[0], pinTarget));
            window.TogglePinTab(pinTarget);

            await window.ToggleMuteTabAsync(tab1);
            Record("MuteTab", tab1.IsMuted);
            await window.ToggleMuteTabAsync(tab1);

            var closeUri = server.Url("/b");
            var closeTab = await window.OpenTabAsync(closeUri, activate: true);
            await WaitUntilAsync(() => closeTab.Engine.State.Uri == closeUri, 3000);
            await window.CloseTabAsync(closeTab);
            var reopened = await window.ReopenLastClosedTabAsync();
            if (reopened is not null)
                await WaitUntilAsync(() => reopened.Engine.State.Uri == closeUri, 3000);
            Record("ReopenClosedTab", reopened is not null && reopened.Engine.State.Uri == closeUri);
            if (reopened is not null)
            {
                await WaitUntilAsync(
                    () => !string.IsNullOrWhiteSpace(reopened.Engine.State.Title) &&
                          reopened.Engine.State.Title != "New Tab",
                    3000);
                var reopenedTitle = reopened.Engine.State.Title;
                await window.CloseTabAsync(reopened);
                var closedPageHtml = await File.ReadAllTextAsync(window.StartPageUri.LocalPath);
                Record(
                    "RecentlyClosedStartPageData",
                    closedPageHtml.Contains($"data-reopen-uri='{closeUri.AbsoluteUri}'") &&
                    closedPageHtml.Contains($"<span class='recently-closed-title'>{WebUtility.HtmlEncode(reopenedTitle)}</span>"),
                    $"uri={closedPageHtml.Contains(closeUri.AbsoluteUri)}, title={closedPageHtml.Contains($">{WebUtility.HtmlEncode(reopenedTitle)}</span>")}, reopenedTitle={reopenedTitle}");
            }

            window.SelectTab(window.Tabs[0]);
            var beforeCycle = window.ActiveTab;
            window.CycleTab(1);
            var afterCycle = window.ActiveTab;
            window.CycleTab(-1);
            Record("CtrlTabOrder", !ReferenceEquals(beforeCycle, afterCycle) && ReferenceEquals(window.ActiveTab, beforeCycle));

            var midTab = window.Tabs[1];
            var expectedNeighbor = window.Tabs[2];
            window.SelectTab(midTab);
            await window.CloseTabAsync(midTab);
            Record("CloseNeighborSelection", ReferenceEquals(window.ActiveTab, expectedNeighbor));

            window.Store.SetSetting("startpage_show_favorites", "false");
            window.Store.SetSetting("startpage_bg", "slate");
            var reloadedStore = new LocalDataStore(window.Store.RootDir);
            Record("CustomizePersistence", !reloadedStore.GetBoolSetting("startpage_show_favorites", true) && reloadedStore.GetSetting("startpage_bg") == "slate");
            window.Store.SetSetting("startpage_show_favorites", "true");
            window.Store.SetSetting("startpage_bg", "none");

            // Buttons2 checks (empty + populated states)
            var previewBytes = await window.ActiveTab!.Engine.CapturePreviewAsync();
            Record("TabOverviewPreview", previewBytes.Length > 0, $"bytes={previewBytes.Length}");

            var favBefore = window.Store.Bookmarks.Count;
            window.Store.Bookmarks.Add(new BookmarkEntry("SelftestFav", "https://example.com"));
            Record("FavoritesAddRemove", window.Store.Bookmarks.Count == favBefore + 1);
            window.Store.Bookmarks.RemoveAt(window.Store.Bookmarks.Count - 1);

            window.Store.RecordVisit("SelftestHist", "https://example.com/hist");
            var histPopulated = window.Store.SearchHistory("SelftestHist").Any();
            window.Store.ClearHistory(TimeSpan.FromHours(1));
            var histCleared = !window.Store.SearchHistory("SelftestHist").Any();
            Record("HistoryClearByRange", histPopulated && histCleared);

            window.Store.Downloads.Clear();
            Record("DownloadsEmptyState", window.Store.Downloads.Count == 0);

            // Fixes1 checks
            var parsedLaunch = App.TryParseLaunchUrl(new[] { "--flag", "https://example.com/path" }, out var launchUri);
            Record("SingleInstanceRedirect", parsedLaunch && launchUri?.Host == "example.com");

            window.ShowToolbarTooltip(window.TooltipTestTarget, "Back");
            var tipOpened = window.IsToolbarTooltipOpen;
            window.HideToolbarTooltip();
            Record("TooltipClosesWhenPointerLeaves", tipOpened && !window.IsToolbarTooltipOpen);

            while (window.Tabs.Count < 3)
                await window.OpenTabAsync(pageA, activate: false);
            var w3 = window.Tabs[0].TabWidth;
            while (window.Tabs.Count < 30)
                await window.OpenTabAsync(pageA, activate: false);
            var w30 = window.Tabs[0].TabWidth;
            Record("TabWidthsAt3And30Tabs", w3 >= 90 && w30 >= 60 && w30 < w3, $"w3={w3:F0},w30={w30:F0}");

            var miss = window.Store.GetCachedFaviconDataUri("https://uncached-selftest.invalid") is null;
            var cachePath = window.Store.GetFaviconCachePath("https://cached-selftest.test");
            await File.WriteAllBytesAsync(cachePath, new byte[] { 137, 80, 78, 71 });
            var hit = window.Store.GetCachedFaviconDataUri("https://cached-selftest.test")?.StartsWith("data:image/png;base64,") == true;
            try { File.Delete(cachePath); } catch { }
            Record("FaviconCacheHitMiss", miss && hit);

            // Rescue checks
            var badDir = Path.Combine(Path.GetTempPath(), "meridian_corrupt_" + Guid.NewGuid().ToString("N")[..8]);
            Directory.CreateDirectory(badDir);
            File.WriteAllText(Path.Combine(badDir, "settings.json"), "{corrupt");
            var badStore = new LocalDataStore(badDir);
            var badFiles = Directory.GetFiles(badDir, "*.bad-*");
            Record("CorruptStoreQuarantine", badStore.StartupWarnings.Count >= 1 && badFiles.Length >= 1);
            try { Directory.Delete(badDir, true); } catch { }

            var spBlocked = !window.ToggleBookmarkForUri(window.StartPageUri, "Start Page");
            var nonHttpBlocked = !window.ToggleBookmarkForUri(new Uri("data:text/plain,hi"), "Data");
            var testBmUri = new Uri("https://ctrl-d-test.example/page");
            var addedEmpty = window.ToggleBookmarkForUri(testBmUri, "   ");
            var toggledOff = !window.ToggleBookmarkForUri(testBmUri, "   ");
            Record("CtrlDEdgeCases", spBlocked && nonHttpBlocked && addedEmpty && toggledOff);

            var safeStore = new LocalDataStore(Path.Combine(Path.GetTempPath(), "meridian_safe"), safeMode: true);
            Record("SafeModeStore", safeStore.SafeMode && safeStore.Bookmarks.Count > 0);

            while (window.Tabs.Count > 1)
                await window.CloseTabAsync(window.Tabs[^1]);
            await window.CloseTabAsync(window.Tabs[0]);
            await WaitUntilAsync(() => window.Tabs.Count == 1 && window.Tabs[0].Engine.State.Title == "Start Page", 5000);
            Record("CloseLastTabOpensStartPage", window.Tabs.Count == 1 && window.Tabs[0].Engine.State.Title == "Start Page");

            var order = window.GetTrafficLightOrderForTest();
            Record("TrafficLightOrder", order.SequenceEqual(new[] { "CloseTrafficLight", "MinTrafficLight", "MaxTrafficLight" }), string.Join(",", order));

            window.EnterFullScreen();
            Record("FullscreenResetsNativeFramePreferences", window.VerifyNativeWindowFrameForTest(custom: false));
            await Task.Delay(250);
            var enteredFs = window.IsFullScreen;
            window.ExitFullScreen();
            await Task.Delay(250);
            Record("FullScreenInOut", enteredFs && !window.IsFullScreen);

            bool IsWindowState(Microsoft.UI.Windowing.OverlappedPresenterState state) =>
                window.AppWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter presenter && presenter.State == state;
            window.ToggleMaximizeRestore();
            await WaitUntilAsync(() => IsWindowState(Microsoft.UI.Windowing.OverlappedPresenterState.Maximized), 2500);
            var isMax = IsWindowState(Microsoft.UI.Windowing.OverlappedPresenterState.Maximized);
            if (isMax) window.ToggleMaximizeRestore();
            await WaitUntilAsync(() => IsWindowState(Microsoft.UI.Windowing.OverlappedPresenterState.Restored), 2500);
            Record("AltClickMaximizeRestore", isMax && IsWindowState(Microsoft.UI.Windowing.OverlappedPresenterState.Restored));

            window.SetWindowButtonsStyle("native");
            var isNative = !window.UseSafariWindowButtons;
            var nativeLogoVisible = window.IsTitleBarLogoVisible;
            window.SetWindowButtonsStyle("safari");
            Record("WindowButtonsSettingSwitch",
                isNative && nativeLogoVisible && window.UseSafariWindowButtons && window.IsTitleBarLogoVisible);

            var interPath = Path.Combine(AppContext.BaseDirectory, "Assets", "Fonts", "Inter_18pt-Regular.ttf");
            Record("InterFontBundled", File.Exists(interPath), interPath);

            // Start Page checks: reorder, toggle, custom image add/delete, corrupt image handled
            StartPageManager.ReorderSection(window.Store, "privacy_report", 0);
            var reordered = StartPageManager.GetSections(window.Store);
            Record("StartPageReorder", reordered[0].Id == "privacy_report");
            StartPageManager.ReorderSection(window.Store, "favorites", 0);

            StartPageManager.SetSectionEnabled(window.Store, "reading_list", true);
            var spToggledOn = StartPageManager.GetSections(window.Store).First(s => s.Id == "reading_list").Enabled;
            StartPageManager.SetSectionEnabled(window.Store, "reading_list", false);
            var spToggledOff = !StartPageManager.GetSections(window.Store).First(s => s.Id == "reading_list").Enabled;
            Record("StartPageToggle", spToggledOn && spToggledOff);

            var tmpPng = Path.Combine(Path.GetTempPath(), "meridian_test_bg.png");
            // 1x1 valid PNG
            File.WriteAllBytes(tmpPng, Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg=="));
            var addedBg = await StartPageManager.AddCustomBackgroundAsync(window.Store, tmpPng);
            if (addedBg is not null)
            {
                var wallpaperTab = await window.OpenTabAsync(window.StartPageUri, activate: true);
                await WaitUntilAsync(() => wallpaperTab.Engine.State.Title == "Start Page" && !wallpaperTab.Engine.State.IsLoading, 5000);
                var wallpaper = await wallpaperTab.Engine.ExecuteScriptAsync(
                    "getComputedStyle(document.getElementById('bgLayer')).backgroundImage");
                var thumbnail = await wallpaperTab.Engine.ExecuteScriptAsync(
                    "getComputedStyle(document.querySelector('.bg-thumb.active')).backgroundImage");
                Record("CustomWallpaperUsesFullImageNotThumbnail",
                    wallpaper.Contains(Path.GetFileName(addedBg.FullPath), StringComparison.Ordinal) &&
                    !wallpaper.Contains("_thumb", StringComparison.Ordinal) &&
                    thumbnail.Contains(Path.GetFileName(addedBg.ThumbPath), StringComparison.Ordinal));
                await window.CloseTabAsync(wallpaperTab);
            }
            else
                Record("CustomWallpaperUsesFullImageNotThumbnail", false, "test image failed to import");
            var deletedBg = addedBg is not null && StartPageManager.DeleteCustomBackground(window.Store, addedBg.Id);
            try { File.Delete(tmpPng); } catch { }
            Record("StartPageCustomBgAddDelete", addedBg is not null && deletedBg);

            var corruptPath = Path.Combine(Path.GetTempPath(), "meridian_corrupt_bg.png");
            File.WriteAllText(corruptPath, "NOT_A_PNG_IMAGE");
            var corruptResult = await StartPageManager.AddCustomBackgroundAsync(window.Store, corruptPath);
            try { File.Delete(corruptPath); } catch { }
            Record("StartPageCorruptImageHandled", corruptResult is null);

            // Settings per-pane persist & apply checks
            var sw = window.OpenSettingsWindow("General");
            window.Store.SetSetting("startup_behavior", "last_session");
            var sGen = window.Store.GetSetting("startup_behavior", "start_page") == "last_session";
            sw.SelectPane("Appearance");
            window.Store.SetSetting("window_buttons", "native");
            var sApp = !window.UseSafariWindowButtons;
            window.SetWindowButtonsStyle("safari");
            sw.SelectPane("Tabs");
            window.Store.SetSetting("tab_width_mode", "compact");
            var sTab = window.Store.GetSetting("tab_width_mode", "equal") == "compact";
            sw.SelectPane("Search");
            window.Store.SetSetting("search_engine", "duckduckgo");
            var sSearch = window.Store.GetSetting("search_engine", "google") == "duckduckgo";
            sw.SelectPane("Privacy");
            window.Store.SetSetting("tracking_prevention", "strict");
            var sPriv = window.Store.GetSetting("tracking_prevention", "balanced") == "strict";
            sw.SelectPane("Websites");
            sw.SelectPane("Extensions");
            sw.SelectPane("Advanced");
            window.Store.SetSetting("show_full_url", "1");
            var sAdv = window.Store.GetBoolSetting("show_full_url", false);
            sw.SelectPane("About");
            var aboutLogo = sw.HasAboutLogo;
            var aboutAuthor = sw.HasAuthorCredit;
            sw.Close();
            Record("SettingsAllPanesPersistAndApply", sGen && sApp && sTab && sSearch && sPriv && sAdv);
            Record("AboutPaneLogo", aboutLogo, "About pane logo");
            Record("AboutPaneAuthorCredit", aboutAuthor, "author and GPT credit");

            // Sidebar controls and extensions visibility.
            Record("ExtensionsEnvEnabled", Engine.WebView2EngineFactory.ExtensionsEnvironmentEnabled);
            Record("ProfilePillPresent",
                window.Content is Microsoft.UI.Xaml.FrameworkElement fe &&
                fe.FindName("ProfileButton") is Microsoft.UI.Xaml.Controls.Button);
            Record("ToolbarButtonsHaveAccessibleNames", window.ToolbarButtonsHaveAccessibleNames);
            var sidebarContentsPresent =
                window.Content is Microsoft.UI.Xaml.FrameworkElement root &&
                root.FindName("SidebarStartPageButton") is Microsoft.UI.Xaml.Controls.Button &&
                root.FindName("SidebarHistoryButton") is Microsoft.UI.Xaml.Controls.Button &&
                root.FindName("SidebarDownloadsButton") is Microsoft.UI.Xaml.Controls.Button &&
                root.FindName("ShareButton") is Microsoft.UI.Xaml.Controls.Button &&
                root.FindName("ExtensionsButton") is Microsoft.UI.Xaml.Controls.Button &&
                root.FindName("SettingsButton") is Microsoft.UI.Xaml.Controls.Button;
            var sidebarInitiallyClosed = !window.IsSidebarVisible;
            window.ToggleSidebar();
            var sidebarOpened = window.IsSidebarVisible;
            window.ToggleSidebar();
            Record("SidebarUsesExistingFeatures", sidebarContentsPresent && sidebarInitiallyClosed && sidebarOpened && !window.IsSidebarVisible);


            // Tab strip width math (1, 3, 40 tabs), pinned order, close-neighbor selection
            window.UpdateTabWidths();
            var w1 = window.Tabs[0].TabWidth;
            Record("TabWidthMin90", w1 >= 90, $"w1={w1:F1}");

            var extraTabs = new List<BrowserTab>();
            for (int i = 0; i < 3; i++)
                extraTabs.Add(await window.OpenTabAsync(window.StartPageUri, activate: false));
            window.UpdateTabWidths();
            var tw3 = window.Tabs.Where(t => !t.IsPinned).Min(t => t.TabWidth);
            Record("TabWidth3Tabs", tw3 >= 90, $"w3={tw3:F1}");

            window.TogglePinTab(extraTabs[0]);
            var pinnedAtLeft = window.Tabs[0].IsPinned && window.Tabs[0].TabWidth == 34;
            Record("TabPinnedOrder", pinnedAtLeft);
            window.TogglePinTab(extraTabs[0]);

            var midTab2 = extraTabs[1];
            window.SelectTab(midTab2);
            await window.CloseTabAsync(midTab2);
            Record("TabCloseNeighborSelection", window.ActiveTab is not null && !ReferenceEquals(window.ActiveTab, midTab2));

            foreach (var t in extraTabs.ToList())
                if (window.Tabs.Contains(t)) await window.CloseTabAsync(t);
            if (window.ActiveTab?.Engine is Engine.WebView2TabEngine wv2)
            {
                var fsHtml = "data:text/html," + Uri.EscapeDataString("<html><body style='margin:0'><button id='fs' style='width:200px;height:100px' onclick='document.documentElement.requestFullscreen()'>FS</button></body></html>");
                await wv2.NavigateAsync(new Uri(fsHtml));
                // Wait for the fixture's real click target, rather than assuming
                // a fixed delay is enough after switching away from another WebView.
                var fullscreenButtonReady = false;
                for (var attempt = 0; attempt < 60 && !fullscreenButtonReady; attempt++)
                {
                    try
                    {
                        fullscreenButtonReady = (await wv2.ExecuteScriptAsync(
                            "document.readyState === 'complete' && document.elementFromPoint(50,50)?.id === 'fs'")) == "true";
                    }
                    catch (InvalidOperationException) { /* Navigation can temporarily detach the old document. */ }
                    if (!fullscreenButtonReady) await Task.Delay(50);
                }
                if (!fullscreenButtonReady) throw new InvalidOperationException("Fullscreen test button never became ready");
                await wv2.CallDevToolsProtocolAsync("Input.dispatchMouseEvent", "{\"type\":\"mousePressed\",\"x\":50,\"y\":50,\"button\":\"left\",\"clickCount\":1}");
                await wv2.CallDevToolsProtocolAsync("Input.dispatchMouseEvent", "{\"type\":\"mouseReleased\",\"x\":50,\"y\":50,\"button\":\"left\",\"clickCount\":1}");
                await WaitUntilAsync(() => window.IsFullScreen, 3000);
                var enteredHtml5Fs = window.IsFullScreen;
                window.ExitFullScreen();
                await Task.Delay(250);
                Record("Html5RequestFullscreen", enteredHtml5Fs && !window.IsFullScreen);
            }
            await NavigateAndWaitAsync(window.ActiveTab!, server.Url("/chrome-color"));
            await Task.Delay(350);
            var surfaces = await window.CheckOpticalSurfacesAsync();
            // A native focus/layout pass can complete after the first hidden-window
            // popup attempt. Verify both real backgrounds after that pass as well.
            if (!surfaces.Fallback && !(surfaces.Sidebar && surfaces.Dropdown))
            {
                await Task.Delay(240);
                surfaces = await window.CheckOpticalSurfacesAsync();
            }
            Record("LiquidGlassSurfacesUsePageFrame",
                surfaces.Sidebar && surfaces.Dropdown || surfaces.Fallback,
                $"sidebar={surfaces.Sidebar}, dropdown={surfaces.Dropdown}, system fallback={surfaces.Fallback}");
            bool OpticalTextIsReadable(bool dark, bool menu)
            {
                // Use the worst-case page tone and scan the rim as well as the center.
                var backdrop = Enumerable.Repeat(dark ? (byte)255 : (byte)0, 80 * 80 * 4).ToArray();
                var frame = MainWindow.DrawOpticalRim(backdrop, 80, 80, 80, 80,
                    80, 80, 0, 0, 80, 80, 16, dark, menu);
                var label = dark ? 243 : 29;
                var bound = Enumerable.Range(0, frame.Length).Where(i => i % 4 != 3)
                    .Select(i => (int)frame[i]).Aggregate(dark ? 0 : 255,
                        (result, channel) => dark ? Math.Max(result, channel) : Math.Min(result, channel));
                return Contrast(GrayLum(label), GrayLum(bound)) >= 4.5;
                static double GrayLum(int gray)
                {
                    var s = gray / 255.0;
                    return s <= 0.04045 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
                }
            }
            Record("SidebarAndDropdownGlassKeepTextReadable",
                new[] { false, true }.All(dark => OpticalTextIsReadable(dark, false) && OpticalTextIsReadable(dark, true)));
            var addressGlass = await window.VerifyAddressGlassForTestAsync();
            Record("AddressDropdownFollowsLightAppearance", addressGlass.Light);
            Record("AddressDropdownFollowsDarkAppearance", addressGlass.Dark);
            Record("AddressDropdownGlassStaysBelowAddressField", addressGlass.Position);
            Record("AddressDropdownStaysAnchoredWhileTyping", addressGlass.RowsStable);
            Record("AddressDropdownFrostAndOpaqueFallback", MainWindow.VerifyAddressFrostAlphaForTest());
            Record("AddressDropdownExpandsSymmetricallyWithoutOverflowing", MainWindow.AddressMenuWidth(430, 1200) == 462 &&
                MainWindow.AddressMenuWidth(760, 1200) == 792 && MainWindow.AddressMenuWidth(420, 430) == 414 && MainWindow.AddressMenuWidth(300, 430, 160) == 304);

            Record("ToolbarRightClickOffersCustomization", window.ToolbarRightClickOffersCustomizationForTest);
            Record("RightToolbarHasNoDividersAfterCustomization", window.VerifyToolbarHasNoDividersForTest());
            var toolbar = window.VerifyToolbarCustomizationForTest();
            Record("ToolbarCustomizationNormalizesLayout", toolbar.Model);
            Record("ToolbarCustomizationAppliesWithoutHidingCoreControls", toolbar.Applied);
            Record("ToolbarCustomizationResetRestoresDefaults", toolbar.Reset);
            Record("ToolbarCustomizationPersistsInProfile", toolbar.Persisted);
            Record("PictureInPictureEntersAndExitsWithLocalVideo",
                await window.VerifyPictureInPictureWithLocalVideoAsync());

            var alignmentSettings = window.OpenSettingsWindow("Profiles");
            var settingsWindowSize = alignmentSettings.AppWindow.Size;
            var settingsDpi = (alignmentSettings.Content as Microsoft.UI.Xaml.FrameworkElement)?.XamlRoot?.RasterizationScale ?? 1;
            alignmentSettings.SelectPane("Profiles");
            try
            {
                alignmentSettings.AppWindow.Resize(new Windows.Graphics.SizeInt32((int)(780 * settingsDpi), settingsWindowSize.Height));
                await Task.Delay(260);
                var normalSettings = alignmentSettings.ReadSettingsAlignment();
                Record("SettingsAlignmentSharedInsetAtNormalWidth",
                    normalSettings is (true, true, false), normalSettings.ToString());
                alignmentSettings.AppWindow.Resize(new Windows.Graphics.SizeInt32((int)(450 * settingsDpi), settingsWindowSize.Height));
                await Task.Delay(300);
                var compactSettings = alignmentSettings.ReadSettingsAlignment();
                Record("SettingsProfilesReflowInNarrowWindow",
                    compactSettings is (true, true, true), compactSettings.ToString());
            }
            finally { alignmentSettings.AppWindow.Resize(settingsWindowSize); }
            alignmentSettings.Close();
            Record("WindowSessionStorePreservesWindowsAndProfileIsolation",
                MainWindow.VerifyWorkspaceSessionForTest(Path.Combine(MainWindow.AppDataRoot, "workspace-smoke")));
            Record("WindowSessionReopensTwoWindowsWithSelectedTabsAndGroups",
                await window.VerifyWorkspaceWindowRestoreForTestAsync(pageA, pageB));

        }
        catch (Exception ex)
        {
            Record("UnhandledSelfTestException", false, ex.Message);
        }

        var outPath = Path.Combine(Path.GetDirectoryName(Diagnostics.LogFilePath)!, "selftest.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(outPath)!);
        File.WriteAllLines(outPath, lines);
        return results.All(r => r.Pass) ? 0 : 1;
    }

    private static void WriteSilentDeskWav(string path)
    {
        const int samples = 24_000;
        const int rate = 8_000;
        const int dataBytes = samples * 2;
        using var writer = new BinaryWriter(File.Create(path));
        writer.Write("RIFF"u8);
        writer.Write(36 + dataBytes);
        writer.Write("WAVEfmt "u8);
        writer.Write(16);
        writer.Write((short)1);
        writer.Write((short)1);
        writer.Write(rate);
        writer.Write(rate * 2);
        writer.Write((short)2);
        writer.Write((short)16);
        writer.Write("data"u8);
        writer.Write(dataBytes);
        writer.Write(new byte[dataBytes]);
    }


    private static async Task<bool> VerifyFinderDeskLayoutAsync(VaultDeskView desk)
    {
        if (desk.FindName("FinderToolbar") is not Microsoft.UI.Xaml.FrameworkElement toolbar ||
            desk.FindName("VaultRail") is not Microsoft.UI.Xaml.FrameworkElement rail ||
            desk.FindName("ProjectGrid") is not Microsoft.UI.Xaml.Controls.GridView grid)
            return false;

        grid.ScrollIntoView(grid.Items[0]);
        for (var retry = 0; retry < 15; retry++)
        {
            desk.UpdateLayout();
            var icon = FindVisual(grid, "ProjectIcon");
            var caption = FindVisual(grid, "ProjectCaption");
            if (icon is { ActualWidth: > 0 } && caption is { ActualHeight: > 0 })
            {
                var iconOrigin = icon.TransformToVisual(desk).TransformPoint(new Windows.Foundation.Point());
                var captionOrigin = caption.TransformToVisual(desk).TransformPoint(new Windows.Foundation.Point());
                return rail.ActualWidth is >= 125 and <= 175 &&
                    toolbar.ActualHeight is >= 28 and <= 62 &&
                    icon.ActualWidth is >= 42 and <= 80 && icon.ActualHeight is >= 26 and <= 62 &&
                    captionOrigin.Y >= iconOrigin.Y + icon.ActualHeight - 1 &&
                    iconOrigin.X >= rail.ActualWidth;
            }
            await Task.Delay(40);
        }
        return false;

        static Microsoft.UI.Xaml.FrameworkElement? FindVisual(Microsoft.UI.Xaml.DependencyObject root, string name)
        {
            if (root is Microsoft.UI.Xaml.FrameworkElement e && e.Name == name &&
                e.Visibility == Microsoft.UI.Xaml.Visibility.Visible) return e;
            for (var i = 0; i < Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(root); i++)
            {
                if (FindVisual(Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(root, i), name) is { } match)
                    return match;
            }
            return null;
        }
    }
    private static async Task<string> RunStartPageEditAsync(BrowserTab tab, Uri uri, string script)
    {
        // Applying an edit persists it, then reloads the Start Page.
        // Wait for the new DOM before issuing the next simulated user action.
        var loaded = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnLoad(object? sender, LoadCompletedEventArgs args)
        {
            if (args.Uri == uri && args.Success) loaded.TrySetResult(true);
        }

        tab.Engine.LoadCompleted += OnLoad;
        try
        {
            var result = await tab.Engine.ExecuteScriptAsync(script);
            await loaded.Task.WaitAsync(TimeSpan.FromSeconds(5));
            return result;
        }
        finally
        {
            tab.Engine.LoadCompleted -= OnLoad;
        }
    }

    private static async Task NavigateAndWaitAsync(BrowserTab tab, Uri uri)
    {
        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var lastEvent = "none";

        void OnLoad(object? s, LoadCompletedEventArgs e)
        {
            lastEvent = $"LoadCompleted({e.Uri}, success={e.Success})";
            if (string.Equals(e.Uri.AbsoluteUri, uri.AbsoluteUri, StringComparison.OrdinalIgnoreCase))
                tcs.TrySetResult(e.Success);
        }

        tab.Engine.LoadCompleted += OnLoad;
        try
        {
            await tab.Engine.NavigateAsync(uri);
            var completed = await Task.WhenAny(tcs.Task, Task.Delay(10000));
            if (completed != tcs.Task)
                throw new TimeoutException($"Timed out waiting for LoadCompleted on {uri}; lastEvent={lastEvent}");
            if (!await tcs.Task)
                throw new InvalidOperationException($"Navigation failed for {uri}; lastEvent={lastEvent}");
        }
        finally
        {
            tab.Engine.LoadCompleted -= OnLoad;
        }
    }

    private static async Task WaitUntilAsync(Func<bool> cond, int timeoutMs)
    {
        var sw = Stopwatch.StartNew();
        while (!cond() && sw.ElapsedMilliseconds < timeoutMs)
            await Task.Delay(50);
    }

    private static double MeasureTotalMemoryMb()
    {
        long bytes = Process.GetCurrentProcess().PrivateMemorySize64;
        foreach (var p in Process.GetProcessesByName("msedgewebview2"))
        {
            try { bytes += p.PrivateMemorySize64; } catch { }
        }
        return bytes / (1024.0 * 1024.0);
    }

    private sealed class LoopbackServer : IDisposable
    {
        private readonly HttpListener _listener = new();
        private readonly int _port;
        private readonly CancellationTokenSource _cts = new();
        private readonly TaskCompletionSource _vaultProjectDownload = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public void ReleaseVaultProjectDownload() => _vaultProjectDownload.TrySetResult();

        public LoopbackServer()
        {
            var l = new TcpListener(IPAddress.Loopback, 0);
            l.Start();
            _port = ((IPEndPoint)l.LocalEndpoint).Port;
            l.Stop();
            _listener.Prefixes.Add($"http://127.0.0.1:{_port}/");
        }

        public Uri Url(string path) => new($"http://127.0.0.1:{_port}{path}");

        public void Start()
        {
            _listener.Start();
            _ = Task.Run(async () =>
            {
                while (!_cts.IsCancellationRequested)
                {
                    try
                    {
                        var ctx = await _listener.GetContextAsync();
                        var path = ctx.Request.Url?.AbsolutePath;

                        if (path == "/vault-test-pixel")
                        {
                            var imageBytes = await File.ReadAllBytesAsync(Path.Combine(AppContext.BaseDirectory, "Assets", "Logo", "logo-1024.png"));
                            ctx.Response.ContentType = "image/png";
                            ctx.Response.ContentLength64 = imageBytes.Length;
                            await ctx.Response.OutputStream.WriteAsync(imageBytes);
                            ctx.Response.Close();
                            continue;
                        }

                        if (path == "/download")
                        {
                            if (ctx.Request.QueryString["project"] == "1")
                            {
                                var payload = Enumerable.Repeat((byte)'v', 4096).ToArray();
                                ctx.Response.ContentType = "application/octet-stream";
                                ctx.Response.AddHeader("Content-Disposition", "attachment; filename=\"vault-project.txt\"");
                                ctx.Response.ContentLength64 = payload.Length;
                                await ctx.Response.OutputStream.WriteAsync(payload.AsMemory(0, 2048));
                                await ctx.Response.OutputStream.FlushAsync();
                                await _vaultProjectDownload.Task.WaitAsync(_cts.Token);
                                await ctx.Response.OutputStream.WriteAsync(payload.AsMemory(2048));
                                ctx.Response.Close();
                                continue;
                            }
                            var dlBytes = Encoding.UTF8.GetBytes(ctx.Request.QueryString["second"] == "1"
                                ? "meridian second download" : "meridian download test");
                            ctx.Response.ContentType = "application/octet-stream";
                            ctx.Response.AddHeader("Content-Disposition", "attachment; filename=\"meridian-test.txt\"");
                            ctx.Response.ContentLength64 = dlBytes.Length;
                            await ctx.Response.OutputStream.WriteAsync(dlBytes);
                            ctx.Response.Close();
                            continue;
                        }
                        var html = path switch
                        {
                            "/save-point" => """
                                <!doctype html><title>Draft fixture</title>
                                <form id="application" action="/save-point">
                                  <label for="experience">Experience</label><textarea id="experience"></textarea>
                                  <label for="comments">Comments</label><input id="comments" type="text">
                                  <label for="card">Card number</label><input id="card" type="text">
                                  <label for="verification">Verification</label><textarea id="verification"></textarea>
                                  <textarea id="hidden" hidden>Original value</textarea>
                                  <label for="credential-notes">Account notes</label><textarea id="credential-notes"></textarea>
                                  <label for="masked-message">Message</label><input id="masked-message" style="-webkit-text-security:disc">
                                </form>
                                <form id="authentication"><input id="password" type="password"></form>
                                <iframe id="frame" srcdoc='<label for="description">Description</label><textarea id="description"></textarea>'></iframe>
                                <script>
                                window.draftEvents = 0;
                                for (const event of ['input','change','submit']) document.addEventListener(event, e => {
                                    window.draftEvents++;
                                    if (event === 'input') window.draftTrusted = e.isTrusted;
                                    if (event === 'submit') e.preventDefault();
                                });
                                </script>
                                """,
                            "/vault-upload" => """
                                <!doctype html><meta charset="utf-8"><title>Vault Drop Test</title>
                                <style>html,body{margin:0;min-height:100vh}main{min-height:100vh;background:#152843;color:white;padding:20px;box-sizing:border-box}</style>
                                <main id="target"><h1>Drop a Vault file here</h1><p id="result">Waiting for a file</p></main>
                                <script>
                                  addEventListener('dragover', event => {
                                    event.preventDefault();
                                    event.dataTransfer.dropEffect = 'copy';
                                  });
                                  addEventListener('drop', async event => {
                                    event.preventDefault();
                                    const file = event.dataTransfer.files[0];
                                    if (!file) return;
                                    const bytes = await file.arrayBuffer();
                                    window.vaultReceived = file.name + ':' + bytes.byteLength;
                                    document.querySelector('#result').textContent = window.vaultReceived;
                                  });
                                </script>
                                """,

                            "/vault-image-page" => "<!doctype html><title>Vault image test</title><img src=\"/vault-test-pixel\">",
                            "/pageA" => "<html><head><title>Page A</title></head><body><h1>Page A</h1><p>Alpha beta gamma</p></body></html>",
                            "/pageB" => "<html><head><title>Page B</title></head><body><h1>Page B</h1><p>Delta epsilon</p></body></html>",
                            "/chrome-color" => "<html><head><meta name=\"theme-color\" content=\"#2468AC\"><title>Chrome Color</title></head><body style=\"background:#123456\"></body></html>",
                            "/white-chrome" => "<!doctype html><html><head><title>White Chrome</title></head><body style=\"background:#fff\"></body></html>",
                            "/theme-aware" => "<!doctype html><html><head><title>Theme aware</title><style>:root{color-scheme:light dark}body{background:#f1f4f8}@media(prefers-color-scheme:dark){body{background:#182028}}</style></head><body></body></html>",
                            "/popup" => "<html><head><title>Popup</title></head><body><h1>Popup</h1></body></html>",
                            "/find" => "<html><head><title>Find</title></head><body><p>meridian one meridian two meridian three</p></body></html>",
                            _ => "<html><head><title>Meridian Test</title></head><body>OK</body></html>"
                        };
                        var bytes = Encoding.UTF8.GetBytes(html);
                        ctx.Response.ContentType = "text/html; charset=utf-8";
                        ctx.Response.ContentLength64 = bytes.Length;
                        await ctx.Response.OutputStream.WriteAsync(bytes);
                        ctx.Response.Close();
                    }
                    catch when (_cts.IsCancellationRequested) { break; }
                    catch { }
                }
            });
        }

        public void Dispose()
        {
            _cts.Cancel();
            _listener.Stop();
            _listener.Close();
        }
    }

    private static string? FindTestExtensionDir()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, "tools", "testext");
            if (Directory.Exists(candidate) && File.Exists(Path.Combine(candidate, "manifest.json")))
                return candidate;
            dir = dir.Parent;
        }
        return null;
    }
}
