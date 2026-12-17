using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;

namespace Meridian.Shell;

public sealed partial class MainWindow
{
    internal async Task CheckContextImageOnlyAsync()
    {
        var root = RequestedDataRoot ?? Store.RootDir;
        try
        {
            for (var n = 0; n < 90 && (ActiveTab?.Engine.State.Uri is null || ActiveTab.Engine.State.IsLoading); n++)
                await Task.Delay(60);
            if (ActiveTab?.Engine is not Engine.WebView2TabEngine engine)
                throw new InvalidOperationException("No WebView.");
            using var fixture = new SelfTestRunner.LoopbackServer();
            fixture.Start();
            var imagePage = fixture.Url("/chrome-color");
            await engine.NavigateAsync(imagePage);
            for (var n = 0; n < 90 && (engine.State.Uri != imagePage || engine.State.IsLoading); n++)
                await Task.Delay(60);
            var result = await engine.VerifyContextImageSaveAsync(Store, () => DownloadsRootForTest);
            File.WriteAllText(Path.Combine(root, "context-image.txt"), $"{(result.Pass ? "PASS" : "FAIL")} {result.Detail}");
        }
        catch (Exception ex) { File.WriteAllText(Path.Combine(root, "context-image.txt"), $"FAIL {ex.GetType().Name}"); }
    }

    internal async Task CheckContextMenuPreviewAsync()
    {
        var report = new List<string>();
        void Record(string name, bool pass, string? detail = null) =>
            report.Add($"{(pass ? "PASS" : "FAIL")} {name}{(detail is null ? "" : ": " + detail)}");
        var original = RootGrid.RequestedTheme;
        try
        {
            for (var i = 0; i < 80 && (ActiveTab?.Engine.State.Uri is null || ActiveTab.Engine.State.IsLoading); i++)
                await Task.Delay(60);
            if (ActiveTab?.Engine is not Engine.WebView2TabEngine engine)
                throw new InvalidOperationException("WebView not ready.");
            var tab = ActiveTab;
            using var fixture = new SelfTestRunner.LoopbackServer();
            fixture.Start();
            var uri = fixture.Url("/chrome-color");
            await engine.NavigateAsync(uri);
            for (var i = 0; i < 100 && (engine.State.Uri != uri || engine.State.IsLoading); i++)
                await Task.Delay(50);
            await RequestPageFrost(tab, uri).WaitAsync(TimeSpan.FromSeconds(7));
            foreach (var theme in new[] { ElementTheme.Light, ElementTheme.Dark })
            {
                RootGrid.RequestedTheme = theme;
                await Task.Delay(140);
                var checkedRow = false;
                var result = await engine.VerifyContextSelectAllAsync(async row =>
                {
                    checkedRow = true;
                    Record($"{theme} menu row matches Search density and keeps the line icon",
                        row.Icon is FontIcon { FontSize: 12 } && (_isHighContrast ||
                        (Math.Abs(row.Height - ContextMenuAppearance.CompactRowHeight()) < .1 &&
                         row.CornerRadius.TopLeft == ContextMenuAppearance.HighlightRadius)));
                    MenuFlyoutPresenter? presenter = null;
                    for (var i = 0; i < 50; i++)
                    {
                        for (DependencyObject? p = row; p is not null; p = VisualTreeHelper.GetParent(p))
                            if (p is MenuFlyoutPresenter found) { presenter = found; break; }
                        if (presenter?.Background is ImageBrush) break;
                        await Task.Delay(25);
                    }
                    var glass = presenter?.Background is ImageBrush { Opacity: > .75 and < .95 } ||
                        presenter?.Background is PopupGaussianBrush { IsGaussianActive: true };
                    Record($"{theme} webpage menu has frosted glass", !OpticalGlassAllowed() || glass,
                        $"{presenter?.Background?.GetType().Name ?? "no brush"}; menu {presenter?.ActualWidth} x {presenter?.ActualHeight}; frame cached {_warmFrost?.IsCompletedSuccessfully == true && _warmFrost.Result is not null}");
                    if (!_isHighContrast)
                        Record($"{theme} rendered context row stays compact",
                            Math.Abs(row.ActualHeight - ContextMenuAppearance.CompactRowHeight()) <= 1,
                            $"{row.ActualHeight:F0} DIP");
                    var applied = VisualStateManager.GoToState(row, "PointerOver", false);
                    var layout = VisualTreeHelper.GetChild(row, 0) as Grid;
                    var expected = ContextMenuAppearance.CreateHighlight().GradientStops[0].Color;
                    Record($"{theme} row paints the Search blue", applied &&
                        layout?.Background is LinearGradientBrush blue && blue.GradientStops[0].Color == expected,
                        layout?.Background?.GetType().Name);
                });
                Record($"{theme} real WebView right-click and Select All", checkedRow && result.Pass, result.Detail);
                await Task.Delay(150);
            }



            Record("UI transitions have an extra 300 ms",
                MotionTokens.Fast.TotalMilliseconds == 420 &&
                MotionTokens.Normal.TotalMilliseconds == 500 &&
                MotionTokens.Slow.TotalMilliseconds == 620 &&
                OverviewOpenDuration.TotalMilliseconds == 550 &&
                VerifyPageSlideTimingForTest());

            var previewFlags = Environment.GetCommandLineArgs();
            var single = previewFlags.Contains("--tab-pointer-single", StringComparer.OrdinalIgnoreCase);
            var vertical = previewFlags.Contains("--tab-pointer-vertical", StringComparer.OrdinalIgnoreCase);
            var active = single || previewFlags.Contains("--tab-pointer-active", StringComparer.OrdinalIgnoreCase);
            var closeButton = previewFlags.Contains("--tab-pointer-close-button", StringComparer.OrdinalIgnoreCase);
            var pointer = single || vertical || active || closeButton || previewFlags.Contains("--tab-pointer-preview", StringComparer.OrdinalIgnoreCase);
            var backgroundAddress = fixture.Url("/pageB");
            if (single)
            {
                foreach (var other in Tabs.Where(candidate => !ReferenceEquals(candidate, tab)).ToArray())
                    await CloseTabAsync(other);
            }
            if (vertical)
            {
                SetSidebarOpenWithMotion(true, animate: false);
                SetVerticalTabs(true);
                await Task.Delay(300);
            }
            var background = single ? null : await OpenTabAsync(backgroundAddress, activate: false);
            var clicked = active ? tab : background!;
            var clickedAddress = active ? uri : backgroundAddress;
            var otherAddress = active ? backgroundAddress : uri;
            for (var n = 0; n < 65 && background is not null && (background.Engine.State.Uri != backgroundAddress || background.Engine.State.IsLoading); n++)
                await Task.Delay(50);
            if (single)
            {
                UpdateTabStripVisibility();
                UpdateTabWidths();
                TabStrip.ScrollIntoView(clicked);
            }
            FrameworkElement? tabButton = null;
            for (var n = 0; n < 30 && tabButton is null; n++)
            {
                RootGrid.UpdateLayout();
                if (TabStrip.ContainerFromItem(clicked) is DependencyObject container)
                    tabButton = SearchRowDescendants(container).OfType<FrameworkElement>()
                        .FirstOrDefault(element => element.Name == "TabSpotTarget" && _tabContextMenus.TryGetValue(element, out _));
                if (tabButton is null) await Task.Delay(35);
            }
            // The strip itself is the fallback when a single list item has not
            // materialized. A pointer test must still take the real routed path.
            if (single && tabButton is null && TabStripContainer.IsLoaded &&
                TabStripContainer.Visibility == Visibility.Visible && ReferenceEquals(ActiveTab, clicked))
                tabButton = TabStripContainer;
            if (tabButton is not null && _tabContextMenus.TryGetValue(tabButton, out var tabMenu))
            {
                try
                {
                    var position = new Point(tabButton.ActualWidth / 2, tabButton.ActualHeight / 2);
                    if (closeButton)
                    {
                        var close = SearchRowDescendants(tabButton).OfType<Button>().FirstOrDefault(button =>
                            button.Content is FontIcon { Glyph: "\uE711" } && button.Visibility == Visibility.Visible);
                        if (close is null || close.ActualWidth <= 0 || close.ActualHeight <= 0)
                            throw new InvalidOperationException("Close-button right-click fixture is not visible; use --tab-pointer-active.");
                        position = close.TransformToVisual(tabButton).TransformPoint(new Point(close.ActualWidth / 2, close.ActualHeight / 2));
                    }
                    var route = single ? "single-tab" : closeButton ? "close-button" : vertical ? "vertical" : active ? "active-tab" : "background-tab";
                    if (pointer)
                    {
                        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
                        var origin = new TabPointerScreenPoint();
                        var positionInRoot = tabButton.TransformToVisual(RootGrid).TransformPoint(position);
                        var scale = RootGrid.XamlRoot.RasterizationScale;
                        if (!TabPointerClientToScreen(hwnd, ref origin)) throw new InvalidOperationException("Test HWND is not visible.");
                        WriteTabPointerPosition("tab-pointer-right.txt", hwnd,
                            origin.X + positionInRoot.X * scale, origin.Y + positionInRoot.Y * scale);
                        for (var i = 0; i < 400 && _activeTabContextMenu?.Flyout.IsOpen != true; i++) await Task.Delay(50);
                        if (_activeTabContextMenu is { Flyout.IsOpen: true } actual) tabMenu = actual;
                    }
                    else ShowTabContextMenu(tabButton, tabMenu, position);
                    await Task.Delay(200);
                    var save = FindTabMenuButton(tabMenu, "Add to Favorites");
                    Record("Tab action rows match Search size and rounded blue hover",
                        save is not null && (_isHighContrast ||
                        (Math.Abs(save.ActualHeight - ContextMenuAppearance.CompactRowHeight()) <= 1 &&
                         save.CornerRadius.TopLeft == ContextMenuAppearance.HighlightRadius &&
                         save.Resources.ThemeDictionaries["Light"] is ResourceDictionary palette &&
                         palette["ButtonBackgroundPointerOver"] is LinearGradientBrush blue &&
                         blue.GradientStops.Select(stop => stop.Color)
                             .SequenceEqual(ContextMenuAppearance.CreateHighlight().GradientStops.Select(stop => stop.Color)))),
                        $"{save?.ActualHeight:F0} DIP");
                    Record($"tab menu opens on {route} without switching",
                        tabMenu.Flyout.IsOpen && ReferenceEquals(ActiveTab, tab) && ReferenceEquals(save?.Tag, clicked) &&
                        FindTabMenuButton(tabMenu, "Add to Reading List")?.IsEnabled == true);
                    if (save is not null && pointer && tabMenu.Flyout.IsOpen)
                    {
                        if (!save.IsLoaded || save.ActualWidth <= 0 || save.ActualHeight <= 0)
                            throw new InvalidOperationException("Test Favorite row is not visible.");
                        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
                        var origin = new TabPointerScreenPoint();
                        if (!TabPointerClientToScreen(hwnd, ref origin)) throw new InvalidOperationException("Test HWND is not visible.");
                        var p = save.TransformToVisual(RootGrid).TransformPoint(new Point(save.ActualWidth / 2, save.ActualHeight / 2));
                        var scale = RootGrid.XamlRoot.RasterizationScale;
                        WriteTabPointerPosition("tab-pointer-favorite.txt", hwnd, origin.X + p.X * scale, origin.Y + p.Y * scale);
                        var sawBlue = false;
                        var observedBrush = "none";
                        var observedRow = "none";
                        var countMoves = 0;
                        save.PointerMoved += (_, _) => countMoves++;
                        for (var i = 0; i < 800 && !Store.Bookmarks.Any(item => item.Url == clickedAddress.AbsoluteUri); i++)
                        {
                            var face = SearchRowDescendants(save).OfType<ContentPresenter>()
                                .FirstOrDefault(presenter => presenter.Name == "ContextButtonFace");
                            observedBrush = face?.Background?.GetType().Name ?? observedBrush;
                            observedRow = save.Background?.GetType().Name ?? observedRow;
                            sawBlue |= face?.Background is LinearGradientBrush hover &&
                                hover.GradientStops.Select(stop => stop.Color)
                                    .SequenceEqual(ContextMenuAppearance.CreateHighlight().GradientStops.Select(stop => stop.Color));
                            await Task.Delay(15);
                        }
                        Record("Actual pointer hover paints the tab menu row blue", sawBlue || _isHighContrast,
                            $"face={observedBrush}, row={observedRow}, moves={countMoves}");
                    }
                    else if (save is not null && !pointer) InvokeTabMenuButton(save);
                    await Task.Delay(200);
                    Record(pointer ? "real pointer Favorites click saves the clicked tab only" : "tab menu Favorite command saves the clicked tab only",
                        Store.Bookmarks.Any(item => item.Url == clickedAddress.AbsoluteUri) &&
                        Store.Bookmarks.All(item => item.Url != otherAddress.AbsoluteUri) && ReferenceEquals(ActiveTab, tab));
                    if (tabMenu.Flyout.IsOpen) tabMenu.Flyout.Hide();
                    await Task.Delay(200);
                    ShowTabContextMenu(tabButton, tabMenu, position);
                    await Task.Delay(200);
                    if (FindTabMenuButton(tabMenu, "Add to Reading List") is { } read) InvokeTabMenuButton(read);
                    await Task.Delay(200);
                    Record("tab menu Reading List command saves the clicked tab only",
                        ReadSavedReadingList().Any(item => item.Url == clickedAddress.AbsoluteUri) &&
                        ReadSavedReadingList().All(item => item.Url != otherAddress.AbsoluteUri) && ReferenceEquals(ActiveTab, tab));
                }
                finally { if (tabMenu.Flyout.IsOpen) tabMenu.Flyout.Hide(); }
            }
            else Record($"tab context target is displayed (count={Tabs.Count}, strip={TabStrip.Visibility}, width={TabStrip.ActualWidth:F0}, " +
                $"items={TabStrip.Items.Count}, active={ReferenceEquals(ActiveTab, clicked)}, container={TabStrip.ContainerFromItem(clicked) is not null}, " +
                $"fallback={_tabContextMenus.TryGetValue(TabStripContainer, out _)})", false);

            SetTabOverviewOpen(true, select: null, surfaceMotion: true);
            try
            {
                await Task.Delay(OverviewOpenDuration + TimeSpan.FromMilliseconds(200));
                RootGrid.UpdateLayout();
                var bottom = TabOverviewOverlay.TransformToVisual(RootGrid)
                    .TransformPoint(new Point(0, TabOverviewOverlay.ActualHeight)).Y;
                Record("All Tabs glass reaches the bottom of the window",
                    TabOverviewOverlay.ActualHeight > 1 && Math.Abs(bottom - RootGrid.ActualHeight) <= 1,
                    $"{bottom:F1} / {RootGrid.ActualHeight:F1} DIP");
            }
            finally { SetTabOverviewOpen(false, select: null, surfaceMotion: true); }

            var savedFixtureAddress = fixture.Url("/pageA");
            var savedFixture = await OpenTabAsync(savedFixtureAddress, activate: true);
            for (var n = 0; n < 90 && (savedFixture.Engine.State.Uri != savedFixtureAddress || savedFixture.Engine.State.IsLoading); n++)
                await Task.Delay(45);
            StartPageManager.SetSectionEnabled(Store, "favorites", false);
            StartPageManager.SetSectionEnabled(Store, "reading_list", false);
            var home = await OpenTabAsync(StartPageUri, activate: true);
            for (var n = 0; n < 90; n++)
            {
                if (IsOwnStartPageDocument(home.Engine.State.Uri) && !home.Engine.State.IsLoading &&
                    await home.Engine.ExecuteScriptAsync("typeof window.meridianRefreshSavedSections === 'function'") == "true") break;
                await Task.Delay(45);
            }
            Record("Saving an inactive tab reveals hidden Favorites and Reading List on the existing Start Page and persists to disk",
                await VerifySavedLinksUpdateOpenStartPageAsync(savedFixture, home).WaitAsync(TimeSpan.FromSeconds(12)));

            if (previewFlags.Contains("--favorite-entry-zoom", StringComparer.OrdinalIgnoreCase))
            {
                // Use a fresh URL distinct from the tab-menu fixtures. Exercise the Share and
                // keyboard handlers against an already-open document, including duplicate clicks.
                var shareUri = fixture.Url("/share-favorite");
                var shareSite = await OpenTabAsync(shareUri, activate: true);
                for (var n = 0; n < 80 && (shareSite.Engine.State.Uri != shareUri || shareSite.Engine.State.IsLoading); n++)
                    await Task.Delay(35);
                OnShareAddBookmarkClick(this, new RoutedEventArgs());
                OnShareAddBookmarkClick(this, new RoutedEventArgs());
                SelectTab(home);
                var address = System.Text.Json.JsonSerializer.Serialize(shareUri.AbsoluteUri);
                var showsFavorite = $"[...document.querySelectorAll('section[data-section=favorites]:not([hidden]) a')].some(link => link.href === {address})";
                var visible = false;
                for (var n = 0; n < 35 && !visible; n++)
                {
                    visible = await home.Engine.ExecuteScriptAsync(showsFavorite) == "true";
                    if (!visible) await Task.Delay(40);
                }
                Record("Share Add Bookmark updates the existing Start Page once, even when clicked twice",
                    visible && new LocalDataStore(Store.RootDir).Bookmarks.Count(item => item.Url == shareUri.AbsoluteUri) == 1 &&
                    await home.Engine.ExecuteScriptAsync("window.__meridianSavedLinksProbe") == "1729");
                SelectTab(shareSite);
                OnAddBookmarkClick(this, new RoutedEventArgs());
                SelectTab(home);
                var removed = false;
                for (var n = 0; n < 35 && !removed; n++)
                {
                    removed = await home.Engine.ExecuteScriptAsync(showsFavorite) == "false";
                    if (!removed) await Task.Delay(40);
                }
                SelectTab(shareSite);
                OnAddBookmarkClick(this, new RoutedEventArgs());
                SelectTab(home);
                var readded = false;
                for (var n = 0; n < 35 && !readded; n++)
                {
                    readded = await home.Engine.ExecuteScriptAsync(showsFavorite) == "true";
                    if (!readded) await Task.Delay(40);
                }
                Record("Ctrl+D removal and re-add appear on the same Start Page", removed && readded &&
                    await home.Engine.ExecuteScriptAsync("window.__meridianSavedLinksProbe") == "1729");
                if (home.Engine is Engine.WebView2TabEngine wv)
                {
                    var edit = "document.getElementById('editBtn')";
                    var media = await home.Engine.ExecuteScriptAsync("!matchMedia('(prefers-reduced-motion:reduce), (forced-colors:active)').matches && !document.body.classList.contains('no-button-motion')");
                    if (media == "true")
                    {
                        const string cssZoom = "getComputedStyle(document.getElementById('editBtn')).transform";
                        var xyJson = await home.Engine.ExecuteScriptAsync($"(() => {{const b={edit}.getBoundingClientRect();return [b.x+b.width/2,b.y+b.height/2];}})()");
                        var xy = System.Text.Json.JsonSerializer.Deserialize<double[]>(xyJson)!;
                        string Mouse(string type, string button = "none", int count = 0) =>
                            System.Text.Json.JsonSerializer.Serialize(new { type, x = xy[0], y = xy[1], button, clickCount = count });
                        await wv.CallDevToolsProtocolAsync("Input.dispatchMouseEvent", Mouse("mouseMoved"));
                        await Task.Delay(600);
                        var hoverZoom = await home.Engine.ExecuteScriptAsync(cssZoom);
                        await wv.CallDevToolsProtocolAsync("Input.dispatchMouseEvent", Mouse("mousePressed", "left", 1));
                        await Task.Delay(155);
                        var pressZoom = await home.Engine.ExecuteScriptAsync(cssZoom);
                        await wv.CallDevToolsProtocolAsync("Input.dispatchMouseEvent", Mouse("mouseReleased", "left", 1));
                        var expanded = await home.Engine.ExecuteScriptAsync($"{edit}.getAttribute('aria-expanded') === 'true'");
                        Record("Start Page Edit zooms 2% on hover, 4% on press, and still opens",
                            hoverZoom.Contains("matrix(1.02,") && pressZoom.Contains("matrix(1.04,") && expanded == "true",
                            $"hover={hoverZoom}, press={pressZoom}, open={expanded}");
                    }
                    else Record("Start Page Edit respects current reduced motion",
                        await home.Engine.ExecuteScriptAsync($"getComputedStyle({edit}).transform === 'none'") == "true");
                    await wv.CallDevToolsProtocolAsync("Emulation.setEmulatedMedia",
                        """{"features":[{"name":"prefers-reduced-motion","value":"reduce"}]}""");
                    Record("Start Page Edit drops zoom in reduced motion",
                        await home.Engine.ExecuteScriptAsync($"getComputedStyle({edit}).transform === 'none'") == "true");
                    await wv.CallDevToolsProtocolAsync("Emulation.setEmulatedMedia", """{"features":[]}""");
                }
                Record("Native hover zoom is half the native press zoom",
                    Math.Abs((MotionTokens.ButtonZoomHover - 1) * 2 - (MotionTokens.ButtonZoomPress - 1)) < .0001f);
            }
            var pending = await OpenTabAsync(activate: false, waitForPopupNavigation: true);
            pending.InitialTabAddress = fixture.Url("/not-yet-loaded");
            var pendingUri = GetSavableTabUri(pending);
            Record("A background tab can be saved before its first address is committed",
                ReferenceEquals(ActiveTab, home) && pending.Engine.State.Uri != pendingUri &&
                pendingUri == pending.InitialTabAddress);
            if (IsSidebarVisible) SetSidebarOpenWithMotion(false, animate: false);
            var exit = await VerifySidebarMotionHitTargetsAsync();
            Record("Sidebar keeps its glass and layout through close and fully settles", exit.Pass, exit.Detail);
        }
        catch (Exception ex) { Record("preview completed", false, ex.GetType().Name + ": " + ex.Message); }
        finally
        {
            RootGrid.RequestedTheme = original;
            File.WriteAllLines(Path.Combine(RequestedDataRoot ?? Store.RootDir, "context-menu-preview.txt"), report);
        }
    }
    private static Button? FindTabMenuButton(TabContextPopup menu, string name) =>
        menu.Rows.Children.OfType<Button>()
            .FirstOrDefault(button => Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(button) == name);

    private static void InvokeTabMenuButton(Button button)
    {
        if (new Microsoft.UI.Xaml.Automation.Peers.ButtonAutomationPeer(button)
            .GetPattern(Microsoft.UI.Xaml.Automation.Peers.PatternInterface.Invoke) is
                Microsoft.UI.Xaml.Automation.Provider.IInvokeProvider invoke)
            invoke.Invoke();
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct TabPointerScreenPoint { public int X, Y; }

    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "ClientToScreen")]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool TabPointerClientToScreen(nint hwnd, ref TabPointerScreenPoint position);

    private void WriteTabPointerPosition(string name, nint hwnd, double x, double y) =>
        File.WriteAllText(Path.Combine(RequestedDataRoot ?? Store.RootDir, name),
            FormattableString.Invariant($"{hwnd.ToInt64()} {(int)Math.Round(x)} {(int)Math.Round(y)}"));
}
