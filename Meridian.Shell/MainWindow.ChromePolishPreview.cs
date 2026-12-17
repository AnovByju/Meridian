using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;

namespace Meridian.Shell;

public sealed partial class MainWindow
{
    internal async Task CheckChromeHoverRippleAsync()
    {
        var report = new List<string>();
        var root = RequestedDataRoot ?? Store.RootDir;
        var pointer = Environment.GetCommandLineArgs().Contains("--live-pointer");
        try
        {
            for (var n = 0; n < 80 && (ActiveTab?.Engine.State.Uri is null || ActiveTab.Engine.State.IsLoading); n++)
                await Task.Delay(40);
            FocusAddressBarForTest();
            AddressBar.Text = "meridian";
            PublishAddressResults(AddressBar, Enumerable.Range(0, 4).Select(index =>
                new AddressSuggestion(AddressKind.WebSearch, $"meridian {index + 1}", "", "", "", $"meridian {index + 1}")
                { MatchQuery = "meridian", SectionHeading = index == 0 ? "Google Suggestions" : null }).ToArray(), openWhenResults: true);
            for (var i = 0; i < 50 && SearchSuggestionList?.ContainerFromIndex(1) is not ListViewItem; i++)
            {
                ObserveOpticalPopup();
                await Task.Delay(32);
            }
            var list = SearchSuggestionList ?? throw new InvalidOperationException("Search popup was not realized.");
            var row0 = (ListViewItem)list.ContainerFromIndex(0);
            var row1 = (ListViewItem)list.ContainerFromIndex(1);
            var row = SearchRowDescendants(row1).OfType<Grid>().First(item => item.Name == "AddressSuggestionRow");
            var pill = row.Children.OfType<Border>().First(item => item.Name == "AddressSuggestionSelection");
            var heading = SearchRowDescendants(row0).OfType<Border>().First(item => item.Name == "AddressSuggestionHeading");
            if (!pointer) SelectSearchRow(1, scroll: false, fromPointer: true);
            await WaitForPointer("search-row", row, () => _searchSelection == 1 &&
                pill.Visibility == Visibility.Visible && IsBlue(pill.Background));
            if (!pointer) ClearAddressHeadingHover();
            await WaitForPointer("search-heading", heading, () => _searchSelection == -1 &&
                pill.Visibility == Visibility.Collapsed);
            DismissSearchSuggestions(restoreText: false);
            ExitAddressEditingForTest();
            SetSidebarOpenWithMotion(true, animate: false);
            RootGrid.UpdateLayout();
            var bookmark = SearchRowDescendants(FavoritesBar).OfType<Button>().FirstOrDefault();
            if (bookmark is null)
            {
                Store.AddBookmark("Fixture", "https://example.invalid/sidebar-check");
                RootGrid.UpdateLayout();
                bookmark = SearchRowDescendants(FavoritesBar).OfType<Button>().First();
            }
            await Sidebar("sidebar-start", SidebarStartPageButton);
            await Sidebar("sidebar-history", SidebarHistoryButton);
            await Sidebar("sidebar-downloads", SidebarDownloadsButton);
            await Sidebar("sidebar-bookmark", bookmark);
            await Sidebar("sidebar-settings", SettingsButton);
            SetSidebarOpenWithMotion(false, animate: false);

            var count = Tabs.Count;
            if (pointer) WriteTarget("new-tab-ripple", NewTabButton);
            else _ = OpenProfileNewTabWithMotionAsync(NewTabButton);
            var sawRipple = false;
            for (var i = 0; i < 400 && (!sawRipple || Tabs.Count <= count); i++)
            {
                if (Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementChildVisual(TabHandoffLayer) is
                    Microsoft.UI.Composition.ShapeVisual { Shapes.Count: 3 } visual)
                    sawRipple |= visual.Shapes.All(shape => shape is Microsoft.UI.Composition.CompositionSpriteShape
                        { FillBrush: null, StrokeBrush: not null });
                await Task.Delay(20);
            }
            await Task.Delay(650);
            Record("new-tab-ripple", Tabs.Count == count + 1 && !TabHandoffLayer.IsHitTestVisible &&
                (sawRipple || !AllowsBrowserMotion()) &&
                Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementChildVisual(TabHandoffLayer) is null);
        }
        catch (Exception ex) { report.Add($"FAIL {ex.GetType().Name}: {ex.Message}"); }
        finally { File.WriteAllLines(Path.Combine(root, "chrome-hover-ripple.txt"), report); }

        async Task Sidebar(string id, Button row)
        {
            if (!pointer) row.Focus(FocusState.Keyboard);
            await WaitForPointer(id, row, () =>
                SearchRowDescendants(row).OfType<ContentPresenter>().Any(face =>
                    face.Name == "ContextButtonFace" && IsBlue(face.Background)));
        }
        static bool IsBlue(Brush? brush) => brush is LinearGradientBrush colors &&
            colors.GradientStops.Select(stop => stop.Color)
                .SequenceEqual(ContextMenuAppearance.CreateHighlight().GradientStops.Select(stop => stop.Color));
        void Record(string id, bool pass) => report.Add($"{(pass ? "PASS" : "FAIL")} {id}");
        async Task WaitForPointer(string id, FrameworkElement target, Func<bool> pass)
        {
            if (pointer) WriteTarget(id, target);
            for (var n = 0; n < (pointer ? 260 : 18) && !pass(); n++) await Task.Delay(30);
            Record(id, pass());
        }
        void WriteTarget(string id, FrameworkElement target)
        {
            var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
            var rootOrigin = new TabPointerScreenPoint();
            if (!TabPointerClientToScreen(hwnd, ref rootOrigin)) throw new InvalidOperationException("Preview window not available.");
            // The Search popup is in a separate visual subtree, but it shares XamlRoot coordinates.
            var pose = target.TransformToVisual(null).TransformPoint(new Point(target.ActualWidth / 2, target.ActualHeight / 2));
            var scale = RootGrid.XamlRoot.RasterizationScale;
            WriteTabPointerPosition(id + ".txt", hwnd, rootOrigin.X + pose.X * scale, rootOrigin.Y + pose.Y * scale);
        }
    }

    internal async Task CheckStartPageEggsPreviewAsync()
    {
        var report = new List<string>();
        try
        {
            for (var i = 0; i < 80 && (Tabs.Count == 0 || RootGrid.ActualWidth == 0); i++) await Task.Delay(50);
            var initial = Tabs.Single();
            Record("One horizontal tab leaves no tab strip", TabStripContainer.Visibility == Visibility.Collapsed);
            var second = await OpenTabAsync(StartPageUri, activate: false);
            Record("Opening a second tab restores the strip", TabStripContainer.Visibility == Visibility.Visible);
            Record("Settings toggles vertical tabs with no sidebar shortcut", await VerifyVerticalTabsSettingsForTestAsync());
            var third = await OpenTabAsync(StartPageUri, activate: false);
            var fourth = await OpenTabAsync(StartPageUri, activate: false);
            var dividerGeometry = false;
            for (var n = 0; n < 20 && !dividerGeometry; n++)
            {
                RootGrid.UpdateLayout();
                var renderedDividers = SearchRowDescendants(TabStrip).OfType<Border>()
                    .Where(line => line.Name == "TabDividerMark" && line.Visibility == Visibility.Visible).ToArray();
                dividerGeometry = renderedDividers.Length == 2 &&
                    renderedDividers.All(line => Math.Abs(line.ActualHeight - 30) < 0.5) &&
                    TabDividersMatchSelectionForTest && Math.Abs(TabStripContainer.Height - 38) < 0.5;
                if (!dividerGeometry) await Task.Delay(25);
            }
            Record("Taller dividers stay between inactive tabs without changing strip height", dividerGeometry);
            await CloseTabAsync(fourth);
            await CloseTabAsync(third);
            await CloseTabAsync(second);
            Record("Closing the second tab hides the strip without switching pages",
                Tabs.Count == 1 && TabStripContainer.Visibility == Visibility.Collapsed && ReferenceEquals(ActiveTab, initial));
            if (RootGrid.ActualWidth >= 560)
            {
                SetVerticalTabs(true);
                Record("One vertical tab remains visible in the sidebar",
                    _appliedVerticalTabs && TabStripContainer.Visibility == Visibility.Visible);
                SetVerticalTabs(false);
            }

            const string youtube = "https://www.youtube.com/watch?v=icon-fixture";
            const string google = "https://www.google.com/";
            var sample = File.ReadAllBytes(AppIcon.LogoPath);
            File.WriteAllBytes(Store.GetFaviconCachePath(google), sample);
            File.WriteAllBytes(Store.GetFaviconCachePath(youtube), sample);
            var known = Store.GetCachedFaviconDataUri(youtube);
            Record("YouTube aliases ignore a stale cached icon while Google keeps its own",
                known?.StartsWith("data:image/svg+xml;base64,") == true &&
                Store.GetCachedFaviconDataUri("https://youtu.be/fixture") == known &&
                Store.GetCachedFaviconDataUri(google) == "data:image/png;base64," + Convert.ToBase64String(sample) &&
                Store.GetCachedFaviconDataUri("https://youtube.com.example.invalid/") is null);
            const string vector = "https://vector-icon.invalid/";
            const string broken = "https://broken-icon.invalid/";
            var vectorIcon = Convert.FromBase64String(known!.Split(',')[1]);
            File.WriteAllBytes(Store.GetFaviconCachePath(vector), vectorIcon);
            File.WriteAllBytes(Store.GetFaviconCachePath(broken), new byte[] { 137, 80, 78, 71, 13, 10, 26, 10, 0 });
            Store.AddBookmark("Vector fixture", vector);
            Store.AddBookmark("Broken fixture", broken);
            Store.RecordVisit("Vector fixture", vector);
            Store.RecordVisit("Broken fixture", broken);
            Store.SetSetting(SavedReadingListKey, System.Text.Json.JsonSerializer.Serialize(new[]
            {
                new ReadingListItem("Reading remove fixture", broken), new ReadingListItem("Reading keep fixture", vector)
            }));
            StartPageManager.SetSectionEnabled(Store, "reading_list", true);
            Store.AddBookmark("YouTube fixture", youtube);
            Store.RecordVisit("YouTube fixture", youtube);
            var home = await OpenTabAsync(StartPageUri, activate: true);
            var checks = """
                (() => {
                  const url = "https://www.youtube.com/watch?v=icon-fixture";
                  const image = id => [...document.querySelectorAll('section[data-section='+id+'] a')]
                    .find(link => link.href === url)?.querySelector("img");
                  return ["favorites","frequently_visited"].every(id => {
                    const icon = image(id);
                    return icon?.src.startsWith("data:image/svg+xml") && icon.naturalWidth > 0;
                  });
                })()
                """;
            var icons = false;
            for (var n = 0; n < 90 && !icons; n++)
            {
                if (IsOwnStartPageDocument(home.Engine.State.Uri) && !home.Engine.State.IsLoading)
                    icons = await home.Engine.ExecuteScriptAsync(checks) == "true";
                if (!icons) await Task.Delay(35);
            }
            Record("A real Start Page renders YouTube’s red icon in Favorites and Suggestions", icons);
            var faviconPaint = false;
            for (var n = 0; n < 50 && !faviconPaint; n++)
            {
                faviconPaint = await home.Engine.ExecuteScriptAsync("""
                    ["favorites","frequently_visited"].every(id => {
                        const section = document.querySelector('section[data-section='+id+']');
                        const real = section?.querySelector('a[href="https://vector-icon.invalid/"] img');
                        const bad = section?.querySelector('a[href="https://broken-icon.invalid/"] img');
                        const letter = bad?.parentElement.querySelector(".suggestion-initial,.favorite-initial");
                        return real?.hasAttribute("data-icon-ready") && real.src.startsWith("data:image/svg+xml") &&
                            bad?.complete && bad.naturalWidth === 0 && getComputedStyle(bad).display === "none" &&
                            letter && getComputedStyle(letter).display !== "none";
                    })
                    """) == "true";
                if (!faviconPaint) await Task.Delay(35);
            }
            Record("SVGs render and decode failures show initials in Suggestions and Favorites", faviconPaint);

            var removed = await home.Engine.ExecuteScriptAsync("""
                (() => {
                    const button = document.querySelector('button[data-remove-reading="https://broken-icon.invalid/"]');
                    if (!button || button.closest("a")) return false;
                    window.__readingRemovalProbe = 1;
                    button.click();
                    return true;
                })()
                """) == "true";
            var refreshed = false;
            for (var n = 0; n < 50 && removed && !refreshed; n++)
            {
                refreshed = await home.Engine.ExecuteScriptAsync("""
                    window.__readingRemovalProbe === 1 &&
                        !document.querySelector('button[data-remove-reading="https://broken-icon.invalid/"]') &&
                        !!document.querySelector('button[data-remove-reading="https://vector-icon.invalid/"]')
                    """) == "true";
                if (!refreshed) await Task.Delay(35);
            }
            var saved = new LocalDataStore(Store.RootDir).GetSetting(SavedReadingListKey, "");
            Record("Reading List remove button updates in place and keeps other entries",
                refreshed && !saved.Contains(broken) && saved.Contains(vector) &&
                Store.Bookmarks.Any(entry => entry.Url == broken));

            const string live = "https://youtu.be/live-fixture";
            SaveFavorite(new Uri(live), "Live YouTube fixture");
            var livePaint = false;
            for (var n = 0; n < 60 && !livePaint; n++)
            {
                livePaint = await home.Engine.ExecuteScriptAsync("""
                    document.querySelector('a[href="https://youtu.be/live-fixture"] img')?.src.startsWith('data:image/svg+xml') === true
                    """) == "true";
                if (!livePaint) await Task.Delay(35);
            }
            Record("Newly saved YouTube Favorite gets the right icon without reloading", livePaint);
            var konami = await home.Engine.ExecuteScriptAsync("""
                (() => {
                  const status = document.getElementById("meridian-konami-egg");
                  if (!status || status.textContent) return false;
                  for (const key of ["ArrowUp","ArrowUp","ArrowDown","ArrowDown","ArrowLeft","ArrowRight","ArrowLeft","ArrowRight","b","a"])
                    document.dispatchEvent(new KeyboardEvent("keydown", {key, bubbles:true}));
                  return status.textContent === "Achievement unlocked: +30 tab stamina.";
                })()
                """);
            Record("Konami Code works on the Start Page", konami == "true");
            var tribute = await home.Engine.ExecuteScriptAsync("""
                (() => {
                    const egg = document.querySelector("#startPageEgg");
                    const trigger = egg?.querySelector("summary");
                    if (!trigger || egg.open || getComputedStyle(egg).visibility !== "hidden" ||
                        !egg.closest("#editPopover #startPageExtras")) return false;
                    document.querySelector("#editBtn").click();
                    document.querySelector("#startPageExtras > summary").click();
                    trigger.click();
                    return egg.open && getComputedStyle(trigger).visibility === "visible" && egg.textContent.includes("Respect paid");
                })()
                """);
            Record("Press F is hidden until Start Page Edit > Extras opens", tribute == "true");
            var snow = await home.Engine.ExecuteScriptAsync("""
                (() => {
                    const note = document.querySelector("#meridian-konami-egg");
                    if (document.querySelector("#snowGlobe,.meridian-snow")) return false;
                    document.querySelector("#editBtn").click();
                    const hasSnow = () => note.textContent.includes("Merry Christmas");
                    const send = (target, type, x, buttons) => target.dispatchEvent(new PointerEvent(type,
                        {bubbles:true, pointerId:1, pointerType:"mouse", isPrimary:true, button:0, buttons, clientX:x, clientY:30}));
                    const jiggle = (target, path) => {
                        send(target,"pointerdown",60,1);
                        for (const x of path) send(document.body,"pointermove",x,1);
                        send(document.body,"pointerup",60,0);
                    };
                    jiggle(document.body,[92,124,156]);
                    jiggle(document.querySelector("#editBtn"),[96,60,96,60]);
                    if (hasSnow()) return false;
                    jiggle(document.body,[96,60,96,60]);
                    if (!hasSnow()) return false;
                    const reduced = matchMedia("(prefers-reduced-motion: reduce), (forced-colors: active)").matches;
                    const layers = document.querySelectorAll(".meridian-snow");
                    return layers.length === (reduced ? 0 : 1) && (reduced || layers[0].children.length === 20);
                })()
                """);
            Record("Only a deliberate wallpaper shake triggers snow; no menu button remains", snow == "true");
            var keyboardEggs = await home.Engine.ExecuteScriptAsync("""
                (() => {
                    const note = document.querySelector("#meridian-konami-egg");
                    const type = (word, target) => {
                        for (const key of word) target.dispatchEvent(new KeyboardEvent("keydown",{key,bubbles:true}));
                    };
                    type("meow", document.body);
                    if (!note.textContent.includes("QA cat")) return false;
                    const input = document.createElement("input");
                    document.body.append(input);
                    type("snow", input);
                    input.remove();
                    if (!note.textContent.includes("QA cat")) return false;
                    type("snow", document.body);
                    return note.textContent.includes("Merry Christmas") &&
                        document.querySelectorAll(".meridian-snow").length <= 1;
                })()
                """);
            Record("MEOW and SNOW work from the Start Page, not from inputs", keyboardEggs == "true");

            var urlBefore = home.Engine.State.Uri;
            await SubmitSmartAddressAsync("meridian://42", null);
            Record("Address-bar 42 egg shows without navigation or adding search history",
                MeridianEggNotice.IsOpen && MeridianEggNotice.Title == "The answer is 42" &&
                home.Engine.State.Uri == urlBefore && !Store.RecentSearches.Match("meridian://42").Any());
            MeridianEggNotice.IsOpen = false;
            foreach (var (address, title) in new[]
            {
                ("meridian://warp", "Warp speed"),
                ("meridian://potato", "Potato mode"),
                ("meridian://north-pole", "North Pole dispatch")
            })
            {
                await SubmitSmartAddressAsync(address, null);
                Record(address + " reveals its message without navigating or recording the address",
                    MeridianEggNotice.IsOpen && MeridianEggNotice.Title == title &&
                    home.Engine.State.Uri == urlBefore && !Store.RecentSearches.Match(address).Any());
                MeridianEggNotice.IsOpen = false;
            }

            SetTabOverviewOpen(true, select: null, surfaceMotion: false);
            var before = TabOverviewGrid.Items.Count;
            var selected = TabOverviewGrid.SelectedItem;
            TabOverviewSearchBox.Text = ":fine";
            for (var i = 0; i < 30 && OverviewMemeNotice.Visibility != Visibility.Visible; i++) await Task.Delay(30);
            Record("The All Tabs meme shows without changing the cards or selection",
                OverviewMemeNotice.Visibility == Visibility.Visible && TabOverviewGrid.Items.Count == before &&
                ReferenceEquals(selected, TabOverviewGrid.SelectedItem));
            TabOverviewSearchBox.Text = ":scooby";
            for (var i = 0; i < 30 && !OverviewMemeText.Text.StartsWith("Mystery solved:"); i++) await Task.Delay(30);
            Record("Scooby-Doo egg leaves All Tabs cards in place", OverviewMemeText.Text.StartsWith("Mystery solved:") &&
                OverviewMemeNotice.Visibility == Visibility.Visible && TabOverviewGrid.Items.Count == before);
            TabOverviewSearchBox.Text = "";
            SetTabOverviewOpen(false, select: null, surfaceMotion: false);

            if (FindAddressEditor(AddressBar) is { } pasteEditor)
            {
                OnAddressBarGotFocus(AddressBar, new RoutedEventArgs());
                AddressBar.Text = "one old three";
                pasteEditor.Select(4, 3);
                var pasted = await PasteIntoAddressAsync(pasteEditor, () => Task.FromResult(" two\r\n & more "));
                Record("Address paste replaces a selection, updates suggestions, and does not navigate",
                    pasted && AddressBar.Text == "one two & more three" && pasteEditor.SelectionStart == 14 &&
                    _typedSearchText == AddressBar.Text && home.Engine.State.Uri == urlBefore);
                var delayed = new TaskCompletionSource<string>();
                var pending = PasteIntoAddressAsync(pasteEditor, () => delayed.Task);
                AddressBar.Text = "newer edit";
                delayed.SetResult("should not overwrite");
                Record("Delayed address paste does not overwrite later typing", !await pending && AddressBar.Text == "newer edit");
                var (pasteWorked, placement) = await VerifyAddressPasteMenuForTestAsync(pasteEditor);
                Record("Right-click Paste menu button keeps the selection and does not navigate", pasteWorked);
                Record("Paste menu follows both click positions: " + placement.Detail, placement.Pass);
                ExitAddressEditingForTest();
            }
            else Record("Address paste editor exists", false);

            var settings = OpenSettingsWindow();
            try
            {
                Record("About compass joke appears on the fifth tap", settings.VerifyAboutCompassEggForTest());
                Record("Settings bonus chest opens with one click", await settings.VerifyAboutBonusForTestAsync());
                var (flux, dressRemoved, teaRemoved) = await settings.VerifySettingsEggButtonsForTestAsync();
                Record("Brew tea is no longer in Advanced Extras", teaRemoved);
                Record("Advanced Extras Charge flux capacitor button reveals its egg", flux);
                Record("Check the dress has been removed from Appearance", dressRemoved);
                Record("Settings search is back to regular results only", await settings.VerifyNormalSettingsSearchForTestAsync());
            }
            finally { settings.Close(); }
        }
        catch (Exception ex) { report.Add($"FAIL {ex.GetType().Name}: {ex.Message}"); }
        finally { File.WriteAllLines(Path.Combine(RequestedDataRoot ?? Store.RootDir, "startpage-eggs-preview.txt"), report); }
        void Record(string text, bool pass) => report.Add($"{(pass ? "PASS" : "FAIL")} {text}");
    }

    private async Task<(bool Paste, (bool Pass, string Detail) Placement)> VerifyAddressPasteMenuForTestAsync(TextBox editor)
    {
        OnAddressBarGotFocus(AddressBar, new RoutedEventArgs());
        editor.Focus(FocusState.Programmatic);
        AddressBar.Text = "head old tail";
        editor.Select(5, 3);
        var tab = ActiveTab;
        var uri = tab?.Engine.State.Uri;
        var menu = CreateAddressEditorMenu(editor, () => () => Task.FromResult("menu paste"));
        var saved = _addressEditorMenu;
        _addressEditorMenu = menu;
        var first = editor.TransformToVisual(RootGrid).TransformPoint(new Point(24, 12));
        var second = new Point(first.X + 100, first.Y);
        var paste = menu.Items.OfType<MenuFlyoutItem>().Single(item => item.Text == "Paste");
        try
        {
            var a = await Place(first);
            menu.Hide();
            for (var i = 0; i < 30 && (menu.IsOpen || _addressEditorMenuOpen); i++) await Task.Delay(25);
            OnAddressBarGotFocus(AddressBar, new RoutedEventArgs());
            AddressBar.Text = "head old tail";
            editor.Select(5, 3);
            var b = await Place(second);
            var placement = (a is { } p && b is { } q &&
                Math.Abs(p.X - first.X) < 20 && Math.Abs(q.X - second.X) < 20 &&
                Math.Abs(q.X - p.X - 100) < 16 && Math.Abs(q.Y - second.Y) < 34,
                $"expected {first.X:F0},{first.Y:F0} / {second.X:F0},{second.Y:F0}; actual {a} / {b}");
            if (!_addressEditorMenuOpen || !paste.IsEnabled) return (false, placement);
            var peer = new Microsoft.UI.Xaml.Automation.Peers.MenuFlyoutItemAutomationPeer(paste);
            if (peer.GetPattern(Microsoft.UI.Xaml.Automation.Peers.PatternInterface.Invoke) is not
                Microsoft.UI.Xaml.Automation.Provider.IInvokeProvider invoke) return (false, placement);
            invoke.Invoke();
            for (var i = 0; i < 30 && AddressBar.Text != "head menu paste tail"; i++) await Task.Delay(25);
            return (AddressBar.Text == "head menu paste tail" && editor.SelectionStart == 15 &&
                ReferenceEquals(tab, ActiveTab) && ActiveTab?.Engine.State.Uri == uri, placement);
        }
        finally
        {
            menu.Hide();
            _addressEditorMenu = saved;
        }

        async Task<Point?> Place(Point at)
        {
            if (!ShowAddressEditorContextMenu(editor, at)) return null;
            for (var i = 0; i < 30; i++)
            {
                await Task.Delay(25);
                for (DependencyObject? parent = paste; parent is not null; parent = VisualTreeHelper.GetParent(parent))
                    if (parent is MenuFlyoutPresenter { ActualWidth: > 0 } presenter && menu.IsOpen)
                        return presenter.TransformToVisual(RootGrid).TransformPoint(new Point(0, 0));
            }
            return null;
        }
    }

    internal async Task CheckBrightToolbarPreviewAsync()
    {
        var report = new List<string>();
        try
        {
            RootGrid.RequestedTheme = ElementTheme.Dark;
            for (var i = 0; i < 100 && (ActiveTab?.Engine.State.Uri is null || ActiveTab.Engine.State.IsLoading); i++)
                await Task.Delay(35);
            if (_isHighContrast)
            {
                Record("High contrast takes priority over custom toolbar ink", !_brightToolbarInkApplied);
                return;
            }

            var pixels = new byte[80 * 4];
            for (var i = 0; i < 80; i++)
                for (var c = 0; c < 3; c++) pixels[i * 4 + c] = i < 20 ? (byte)255 : (byte)61;
            Record("An isolated bright patch and moderate tint leave normal ink alone",
                !ShouldDarkenBrightToolbar(ToolbarStripBrightness(pixels, 20, 4), false) &&
                !ShouldDarkenBrightToolbar(.45, true) && ShouldDarkenBrightToolbar(.67, false));
            var second = await OpenTabAsync(new Uri("data:text/html,%3Ch1%3EBackground%20tab%3C/h1%3E"), activate: false);
            Store.SetSetting("startpage_bg_enabled", "1");
            Store.SetSetting("startpage_bg", "tahoe-dunes");
            var field = AddressFieldBorder.Background;
            var titleTheme = TitleBarGrid.RequestedTheme;
            RefreshBrightToolbarInk(null);
            await WaitForInk(true);
            Record("Bright Start Page uses near-black toolbar icons and address text without recoloring glass",
                _brightToolbarInkApplied && NewTabButton.Foreground is SolidColorBrush buttonInk &&
                AddressReadout.Foreground is SolidColorBrush addressInk &&
                buttonInk.Color == BrightBackgroundInk && addressInk.Color == BrightBackgroundInk &&
                ReferenceEquals(AddressFieldBorder.Background, field) && TitleBarGrid.RequestedTheme == titleTheme);
            Record("Bright Home uses near-black titles on both selected and background tabs",
                ReferenceEquals(ActiveTab, second) == false &&
                Tabs.All(tab => tab.TabStripTextBrush is SolidColorBrush titleInk && titleInk.Color == BrightBackgroundInk) &&
                ActiveTab?.TabStripSelectedBrush is SolidColorBrush selected && ChromeLuminance(selected.Color) >= .55);

            Store.SetSetting("startpage_bg", "forest-canopy");
            RefreshBrightToolbarInk(null);
            await WaitForInk(false);
            Record("Dark Start Page restores the normal foreground",
                !_brightToolbarInkApplied && NewTabButton.Foreground is SolidColorBrush darkInk &&
                darkInk.Color != BrightBackgroundInk &&
                Tabs.All(tab => tab.TabStripTextBrush is SolidColorBrush titleInk && titleInk.Color != BrightBackgroundInk));

            var tab = await OpenTabAsync(new Uri("data:text/html,%3Ch1%3ETint%20fixture%3C/h1%3E"), activate: true);
            for (var i = 0; i < 80 && (tab.Engine.State.Uri is null || tab.Engine.State.IsLoading); i++) await Task.Delay(35);
            await Task.Delay(250);
            ApplyChromePalette(Windows.UI.Color.FromArgb(255, 245, 247, 249));
            var bright = _brightToolbarInkApplied;
            ApplyChromePalette(Windows.UI.Color.FromArgb(255, 35, 39, 48));
            Record("Page tint also switches only on bright backgrounds and restores afterward", bright && !_brightToolbarInkApplied);
        }
        catch (Exception ex) { report.Add($"FAIL {ex.GetType().Name}: {ex.Message}"); }
        finally { File.WriteAllLines(Path.Combine(RequestedDataRoot ?? Store.RootDir, "bright-toolbar-preview.txt"), report); }
        void Record(string text, bool pass) => report.Add($"{(pass ? "PASS" : "FAIL")} {text}");
        async Task WaitForInk(bool active)
        {
            for (var i = 0; i < 85 && _brightToolbarInkApplied != active; i++) await Task.Delay(25);
        }
    }

    internal async Task CheckSafariTabHoverPreviewAsync()
    {
        var report = new List<string>();
        _checkingTabHoverPreview = true;
        try
        {
            for (var n = 0; n < 100 && (ActiveTab?.Engine.State.Uri is null || ActiveTab.Engine.State.IsLoading); n++)
                await Task.Delay(40);
            var home = ActiveTab ?? throw new InvalidOperationException("Home tab unavailable.");
            var expected = await CaptureOverviewThumbnailAsync(home);
            var other = await OpenTabAsync(new Uri("data:text/html,%3Ch1%3EInactive%20hover%20fixture%3C/h1%3E"), activate: true);
            FrameworkElement? anchor = null;
            for (var n = 0; n < 55 && anchor is null; n++)
            {
                RootGrid.UpdateLayout();
                if (TabStrip.ContainerFromItem(home) is DependencyObject item)
                    anchor = SearchRowDescendants(item).OfType<Border>().FirstOrDefault(node => node.Name == "TabSpotTarget");
                if (anchor is null) await Task.Delay(40);
            }
            if (anchor is null) throw new InvalidOperationException("First tab header unavailable.");
            home.IsHovered = true;
            RootGrid.UpdateLayout();
            var close = SearchRowDescendants(anchor).OfType<Button>().FirstOrDefault();
            Record("Tab Close button is inset from the tab edge", close is { Margin.Left: 8, Visibility: Visibility.Visible } &&
                close.TransformToVisual(anchor).TransformPoint(new Point(0, 0)).X >= 7);

            var pointer = anchor.TransformToVisual(RootGrid)
                .TransformPoint(new Point(anchor.ActualWidth * .73, anchor.ActualHeight / 2));
            QueueTabHoverPreview(anchor, home);
            await Task.Delay(350);
            QueueTabHoverPreview(anchor, home, pointer);
            await Task.Delay(120);
            var early = TabHoverDelay.TotalMilliseconds == 600 && _tabHoverPopup?.IsOpen != true;
            for (var n = 0; n < 35 && _tabHoverPopup?.IsOpen != true; n++) await Task.Delay(45);
            var shown = _tabHoverPopup is { IsOpen: true, IsHitTestVisible: false };
            Record("Hover dwell opens a pointer-transparent popup without selecting the tab",
                early && shown && ReferenceEquals(ActiveTab, other));
            Record("Tab preview unfolds from top to bottom at 115 ms",
                shown && TabHoverRevealDuration.TotalMilliseconds == 115 &&
                (!AllowsBrowserMotion() || (_utilitySqueezes.TryGetValue(_tabHoverCard!, out var reveal) &&
                    reveal.RevealsFromTop && reveal.Clip.LeftInset == 0 && reveal.Clip.TopInset == 0)));
            var anchorPosition = anchor.TransformToVisual(RootGrid).TransformPoint(new Point(0, anchor.ActualHeight));
            var width = _tabHoverCard?.Width ?? 0;
            var expectedX = Math.Clamp(pointer.X - width / 2, 7, Math.Max(7, RootGrid.ActualWidth - width - 7));
            var openX = _tabHoverPopup?.HorizontalOffset ?? -1;
            QueueTabHoverPreview(anchor, home, new Point(pointer.X + 17, pointer.Y));
            Record("The card opens under the current pointer and stays put after opening",
                shown && Math.Abs(openX - expectedX) < 1 && _tabHoverPopup!.HorizontalOffset == openX &&
                openX + width < RootGrid.ActualWidth && _tabHoverPopup.VerticalOffset >= anchorPosition.Y + 3);
            for (var n = 0; n < 35 && _tabHoverImage?.Source is null; n++) await Task.Delay(45);
            Record($"The hovered tab has its real thumbnail and title (first={expected?.PixelWidth}, shown={(_tabHoverImage?.Source as Microsoft.UI.Xaml.Media.Imaging.BitmapImage)?.PixelWidth}, own={ReferenceEquals(_tabHoverImage?.Source, home.PreviewImage)}, title={_tabHoverTitle?.Text == home.Title})",
                _tabHoverImage?.Source is Microsoft.UI.Xaml.Media.Imaging.BitmapImage { PixelWidth: > 8 } actual &&
                ReferenceEquals(actual, home.PreviewImage) && home.OverviewPreviewUri == home.Engine.State.Uri &&
                _tabHoverTitle?.Text == home.Title);
            DismissTabHoverPreview();
            QueueTabHoverPreview(anchor, home);
            await Task.Delay(90);
            DismissTabHoverPreview();
            await Task.Delay(TabHoverDelay + TimeSpan.FromMilliseconds(125));
            Record("Leaving the tab cancels a pending card and clears the reveal",
                _tabHoverPopup?.IsOpen != true && _tabHoverImage?.Source is null &&
                !_utilitySqueezes.TryGetValue(_tabHoverCard!, out _));
            var motion = Store.GetSetting("animations_mode", "system");
            try
            {
                Store.SetSetting("animations_mode", "off");
                QueueTabHoverPreview(anchor, home);
                for (var n = 0; n < 30 && _tabHoverPopup?.IsOpen != true; n++) await Task.Delay(45);
                Record("Reduced Motion shows the thumbnail without a squeeze",
                    _tabHoverPopup?.IsOpen == true && !_utilitySqueezes.TryGetValue(_tabHoverCard!, out _));
            }
            finally
            {
                DismissTabHoverPreview();
                Store.SetSetting("animations_mode", motion);
            }
            ShowDownloadsPopover(fromToolbar: true);
            try
            {
                for (var n = 0; n < 20 && !_utilitySqueezes.TryGetValue(DownloadsPopupSurface, out _); n++)
                    await Task.Delay(25);
                Record("Downloads still opens with its existing unfold",
                    DownloadsFlyout.IsOpen && (!AllowsBrowserMotion() || _utilitySqueezes.TryGetValue(DownloadsPopupSurface, out _)));
            }
            finally { DownloadsFlyout.Hide(); }
            SetSidebarOpenWithMotion(false, animate: false);
            var sidebar = await VerifySidebarMotionHitTargetsAsync();
            Record("Sidebar closes at 145 ms and still reopens cleanly",
                SidebarCloseMotion.TotalMilliseconds == 145 && sidebar.Pass);
        }
        catch (Exception ex) { report.Add($"FAIL {ex.GetType().Name}: {ex.Message}"); }
        finally
        {
            _checkingTabHoverPreview = false;
            DismissTabHoverPreview();
            File.WriteAllLines(Path.Combine(RequestedDataRoot ?? Store.RootDir, "safari-tab-hover-preview.txt"), report);
        }
        void Record(string text, bool pass) => report.Add($"{(pass ? "PASS" : "FAIL")} {text}");
    }

    internal async Task CheckOverviewWallpaperPreviewAsync()
    {
        var report = new List<string>();
        var motion = Store.GetSetting("animations_mode", "system");
        try
        {
            Store.SetSetting("animations_mode", "off");
            for (var n = 0; n < 100 && (ActiveTab?.Engine.State.Uri is null || ActiveTab.Engine.State.IsLoading); n++)
                await Task.Delay(35);
            var home = ActiveTab ?? throw new InvalidOperationException("No Start Page");
            Store.SetSetting("startpage_bg_enabled", "1");
            Store.SetSetting("startpage_bg", "aurora-arc");
            SetTabOverviewOpen(true);
            await WaitWallpaper();
            var builtIn = _overviewWallpaperCache;
            Record("Start Page preset becomes an opaque blurred wallpaper",
                builtIn is { Key.Path: null, Brush.ImageSource: Microsoft.UI.Xaml.Media.Imaging.WriteableBitmap } &&
                builtIn.Value.Key.Css == GetBuiltInWallpaperCss("aurora-arc") && VerifyTabOverviewGlassForTest());
            SetTabOverviewOpen(false);
            var site = await OpenTabAsync(new Uri("data:text/html,%3Cbody%20style%3D%27background%3Ared%27%3EColor%20fixture"), activate: true);
            for (var n = 0; n < 75 && (site.Engine.State.IsLoading || site.Engine.State.Uri?.Scheme != "data"); n++)
                await Task.Delay(35);
            SetTabOverviewOpen(true);
            await WaitWallpaper();
            Record("Another tab uses the exact same Start Page wallpaper",
                ReferenceEquals(site, ActiveTab) && !ReferenceEquals(site, home) && builtIn is not null &&
                ReferenceEquals(TabOverviewWallpaper.Background, builtIn.Value.Brush));

            for (var n = 0; n < 45 && _overviewShadowCards.Count < 2; n++) { RootGrid.UpdateLayout(); await Task.Delay(30); }
            var casts = _overviewShadowCards.Count(card => card.Translation.Z == 8 &&
                card.Shadow is ThemeShadow shadow && shadow.Receivers.Count == 1);
            var sharpCard = SearchRowDescendants(TabOverviewGrid).OfType<Image>()
                .Any(item => item.Name == "OverviewPreviewImage");
            Record($"Cards cast a small shadow without changing the sharp image preview ({casts}/{_overviewShadowCards.Count}, preview={sharpCard})",
                casts >= 2 && casts == _overviewShadowCards.Count && sharpCard);

            var custom = await StartPageManager.AddCustomBackgroundAsync(Store, AppIcon.LogoPath, _profileId);
            if (custom is null) throw new InvalidOperationException("Could not add the disposable custom wallpaper");
            UpdateTabOverviewPalette();
            await WaitWallpaper();
            var customKey = _overviewWallpaperCache?.Key;
            var raw = customKey is not null ? await DecodeOverviewWallpaperAsync(custom.FullPath, customKey.Width, customKey.Height) : null;
            Record("Custom wallpaper keeps center-crop, decodes, and replaces the previous preset",
                raw is not null && customKey is not null && raw.Length == customKey.Width * customKey.Height * 4 &&
                customKey.Path == custom.FullPath && !ReferenceEquals(TabOverviewWallpaper.Background, builtIn?.Brush));
            Store.SetSetting("startpage_bg_enabled", "0");
            UpdateTabOverviewPalette();
            await WaitWallpaper();
            Record("No wallpaper uses the matching Start Page glass field",
                _overviewWallpaperCache?.Key is { Path: null } key && key.Css == StartPageFrostFieldCss(RootGrid.ActualTheme == ElementTheme.Dark));
            var impulse = new byte[25 * 25 * 4];
            impulse[(12 * 25 + 12) * 4] = 255;
            var blur = GaussianOverviewWallpaper(impulse, 25, 25, 2);
            Record("Gaussian blur spreads a point in both axes without spreading tab content",
                blur[(12 * 25 + 12) * 4] is > 0 and < 255 &&
                blur[(12 * 25 + 13) * 4] == blur[(11 * 25 + 12) * 4] &&
                blur[(12 * 25 + 13) * 4] > blur[(12 * 25 + 16) * 4]);
        }
        catch (Exception ex) { report.Add($"FAIL {ex.GetType().Name}: {ex.Message}"); }
        finally
        {
            SetTabOverviewOpen(false);
            Store.SetSetting("animations_mode", motion);
            File.WriteAllLines(Path.Combine(RequestedDataRoot ?? Store.RootDir, "overview-wallpaper-preview.txt"), report);
        }
        async Task WaitWallpaper()
        {
            for (var n = 0; n < 150 && (_overviewWallpaperPending is not null || TabOverviewWallpaper.Background is null); n++)
                await Task.Delay(25);
        }
        void Record(string text, bool pass) => report.Add($"{(pass ? "PASS" : "FAIL")} {text}");
    }

    internal async Task CheckSidebarEdgeTuckPreviewAsync()
    {
        var report = new List<string>();
        try
        {
            for (var n = 0; n < 65 && (SidebarPanel.XamlRoot is null || ActiveTab?.Engine.State.Uri is null); n++)
                await Task.Delay(50);
            var motion = Store.GetSetting("animations_mode", "system");
            if (AllowsBrowserMotion())
            {
                SetSidebarOpenWithMotion(false, animate: false);
                var normal = await VerifySidebarMotionHitTargetsAsync();
                report.Add($"{(normal.Pass ? "PASS" : "FAIL")} standard sidebar: {normal.Detail}");
                SetVerticalTabs(true);
                SetSidebarOpenWithMotion(false, animate: false);
                var vertical = await VerifySidebarMotionHitTargetsAsync();
                report.Add($"{(vertical.Pass ? "PASS" : "FAIL")} vertical tabs: {vertical.Detail}");
                SetVerticalTabs(false);
                SetSidebarOpenWithMotion(false, animate: false);
                AppWindow.Resize(new Windows.Graphics.SizeInt32(850, 650));
                for (var n = 0; n < 25 && RootGrid.ActualWidth >= 1000; n++) await Task.Delay(35);
                var narrow = await VerifySidebarMotionHitTargetsAsync();
                report.Add($"{(narrow.Pass && RootGrid.ActualWidth < 1000 ? "PASS" : "FAIL")} narrow overlay sidebar: {narrow.Detail}");
            }
            else report.Add("SKIP animated cases: Windows motion is disabled");
            SetTabOverviewOpen(true, select: null, surfaceMotion: false);
            try
            {
                Border[] rims = [];
                for (var n = 0; n < 35 && rims.Length < 2; n++)
                {
                    RootGrid.UpdateLayout();
                    rims = SearchRowDescendants(TabOverviewGrid).OfType<Border>()
                        .Where(element => element.Name == "OverviewHoverRim").ToArray();
                    if (rims.Length < 2) await Task.Delay(35);
                }
                var cards = rims.Select(rim => FindCard(rim)).ToArray();
                var highlights = rims.Length >= 2 && rims.All(rim => rim.Visibility == Visibility.Collapsed);
                for (var n = 0; n < rims.Length; n++)
                {
                    if (cards[n] is not { } card) { highlights = false; break; }
                    SetOverviewCardHover(card, true);
                    highlights &= rims[n].Visibility == Visibility.Visible && !rims[n].IsHitTestVisible;
                    SetOverviewCardHover(card, false);
                    highlights &= rims[n].Visibility == Visibility.Collapsed;
                }
                report.Add($"{(highlights ? "PASS" : "FAIL")} All Tabs cards and + tile have hover-only keylines (checked {rims.Length})");
            }
            finally { SetTabOverviewOpen(false, select: null, surfaceMotion: false); }
            try
            {
                Store.SetSetting("animations_mode", "off");
                SetSidebarOpenWithMotion(true);
                SetSidebarOpenWithMotion(false);
                var noMotion = SidebarPanel.Visibility == Visibility.Collapsed && !SidebarExitIsAnimating &&
                    _sidebarSqueezeVisual is null && !SidebarPanel.IsHitTestVisible;
                report.Add($"{(noMotion ? "PASS" : "FAIL")} reduced motion closes immediately");
            }
            finally { Store.SetSetting("animations_mode", motion); }
        }
        catch (Exception ex) { report.Add($"FAIL {ex.GetType().Name}: {ex.Message}"); }
        finally { File.WriteAllLines(Path.Combine(RequestedDataRoot ?? Store.RootDir, "sidebar-edge-tuck.txt"), report); }
    }

    private static FrameworkElement? FindCard(Border rim)
    {
        for (DependencyObject? node = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(rim); node is not null;
            node = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(node))
            if (node is FrameworkElement card && (card.Name == "OverviewNewTabCard" ||
                card.DataContext is BrowserTab && card is Grid { Margin.Top: 0, Margin.Bottom: 12 }))
                return card;
        return null;
    }

    internal async Task CheckChromeButtonZoomAsync()
    {
        var report = new List<string>();
        var root = RequestedDataRoot ?? Store.RootDir;
        var motion = MotionTokens.ShouldAnimate(Store);
        try
        {
            for (var n = 0; n < 100 && (ActiveTab is null || !NewTabButton.IsLoaded || NewTabButton.ActualWidth < 1); n++)
                await Task.Delay(30);
            var original = ActiveTab ?? throw new InvalidOperationException("Initial tab unavailable.");
            var count = Tabs.Count;
            await Probe("toolbar-new", NewTabButton, NewTabButton, () => Tabs.Count == count + 1);
            FrameworkElement? pill = null;
            for (var n = 0; n < 80 && pill is null; n++)
            {
                RootGrid.UpdateLayout();
                if (TabStrip.ContainerFromItem(original) is DependencyObject container)
                    pill = SearchRowDescendants(container).OfType<Border>()
                        .FirstOrDefault(item => item.Name == "TabSpotTarget");
                if (pill is null) await Task.Delay(35);
            }
            if (pill is not Border { Child: FrameworkElement face })
                throw new InvalidOperationException("Original tab button unavailable.");
            await Probe("tab-select", pill, face, () => ReferenceEquals(ActiveTab, original));
            RootGrid.UpdateLayout();
            var close = SearchRowDescendants(pill).OfType<Button>().FirstOrDefault(button =>
                button.Content is FontIcon { Glyph: "" } && button.Visibility == Visibility.Visible);
            if (close is null) throw new InvalidOperationException("Close control unavailable.");
            await Probe("tab-close", close, close, () => Tabs.Count == count && !Tabs.Contains(original));
            if (motion)
            {
                var setting = Store.GetSetting("animations_mode", "system");
                Store.SetSetting("animations_mode", "off");
                try
                {
                    await Probe("toolbar-reduced-motion", NewTabButton, NewTabButton, () => Tabs.Count == count + 1,
                        expectZoom: false);
                }
                finally { Store.SetSetting("animations_mode", setting); }
            }
        }
        catch (Exception ex) { report.Add($"FAIL {ex.Message}"); }
        finally { File.WriteAllLines(Path.Combine(root, "chrome-button-zoom.txt"), report); }

        async Task Probe(string id, FrameworkElement target, FrameworkElement paintedFace, Func<bool> completed,
            bool? expectZoom = null)
        {
            MotionTokens.ObserveChromeZoomForTest(paintedFace);
            var position = target.TransformToVisual(RootGrid).TransformPoint(
                new Point(target.ActualWidth / 2, target.ActualHeight / 2));
            var origin = new TabPointerScreenPoint();
            var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
            if (!TabPointerClientToScreen(hwnd, ref origin)) throw new InvalidOperationException("Preview HWND unavailable.");
            var scale = RootGrid.XamlRoot.RasterizationScale;
            WriteTabPointerPosition(id + ".txt", hwnd, origin.X + position.X * scale, origin.Y + position.Y * scale);
            for (var n = 0; n < 240 && !completed(); n++) await Task.Delay(50);
            await Task.Delay(200);
            var animated = MotionTokens.ObservedFullChromeZoomForTest(paintedFace);
            // The reduced-motion probe reuses New Tab; it must start with a fresh observation.
            var pass = completed() && animated == (expectZoom ?? motion);
            report.Add($"{(pass ? "PASS" : "FAIL")} {id}: action={completed()}, hoverAndPress={animated}");
        }
    }

    internal async Task CheckChromePolishPreviewAsync()
    {
        var report = new List<string>();
        void Record(string title, bool pass, string detail = "") =>
            report.Add($"{(pass ? "PASS" : "FAIL")} {title}{(detail.Length == 0 ? "" : ": " + detail)}");
        var root = RequestedDataRoot ?? Store.RootDir;
        try
        {
            for (var n = 0; n < 65 && (ActiveTab?.Engine.State.Uri is null || ActiveTab.Engine.State.IsLoading); n++)
                await Task.Delay(55);
            var initial = ActiveTab;
            FocusAddressBarForTest();
            AddressBar.Text = "meridian";
            PublishAddressResults(AddressBar, Enumerable.Range(0, 12).Select(index =>
                new AddressSuggestion(AddressKind.WebSearch, $"meridian {index + 1}", "", "", "\uE721", $"meridian {index + 1}")
                { MatchQuery = "meridian" }).ToArray(), openWhenResults: true);
            var rightGap = -1d;
            for (var i = 0; i < 35; i++)
            {
                ObserveOpticalPopup();
                await Task.Delay(50);
                if (_opticalPopup is not { IsOpen: true, Child: Border panel } || panel.Child is not ListView list) continue;
                // Force overflow so the native vertical scrollbar is present in the probe.
                if (list.MaxHeight != 100) list.MaxHeight = 100;
                var bar = SearchRowDescendants(list).OfType<ScrollBar>()
                    .FirstOrDefault(item => item.Orientation == Orientation.Vertical && item.ActualWidth > 0 && item.Maximum > 0);
                if (bar is null) continue;
                rightGap = panel.ActualWidth - bar.TransformToVisual(panel)
                    .TransformPoint(new Point(bar.ActualWidth, 0)).X;
                break;
            }
            Record("Search scrollbar is within 4 DIP of the right rim", rightGap is >= -1 and <= 4,
                $"{rightGap:F1} DIP");
            DismissSearchSuggestions(restoreText: false);
            ExitAddressEditingForTest();

            if (IsSidebarVisible) SetSidebarOpenWithMotion(false, animate: false);
            var sidebarMotion = await VerifySidebarMotionHitTargetsAsync();
            Record("Sidebar eases and keeps its close button responsive", sidebarMotion.Pass, sidebarMotion.Detail);

            var before = Tabs.Count;
            var opening = OpenProfileNewTabWithMotionAsync(NewTabButton);
            var handoff = Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementChildVisual(TabHandoffLayer);
            var buttonOrigin = NewTabButton.TransformToVisual(TabHandoffLayer)
                .TransformPoint(new Point(NewTabButton.ActualWidth / 2, NewTabButton.ActualHeight / 2));
            var geometry = (handoff as Microsoft.UI.Composition.ShapeVisual)?.Shapes.FirstOrDefault() as
                Microsoft.UI.Composition.CompositionSpriteShape;
            var sliver = geometry?.Geometry as Microsoft.UI.Composition.CompositionRoundedRectangleGeometry;
            var startsAtButton = sliver is not null && Math.Abs(sliver.Size.X - 16) < 1 &&
                Math.Abs(sliver.Offset.X + sliver.Size.X / 2 - buttonOrigin.X) < 2 &&
                Math.Abs(sliver.Offset.Y + sliver.Size.Y / 2 - buttonOrigin.Y) < 2;
            await opening.WaitAsync(TimeSpan.FromSeconds(8));
            Record("New tab ripple starts at the button without gating activation", Tabs.Count == before + 1 &&
                (!AllowsBrowserMotion() || (startsAtButton && handoff is Microsoft.UI.Composition.ShapeVisual { Shapes.Count: 3 })));
            if (initial is not null) SelectTab(initial);
            for (var i = 0; i < 25 && TabStripTrack.Visibility != Visibility.Visible; i++) await Task.Delay(40);
            Record("Horizontal tab track restores the original quiet surface", TabStripTrack.Visibility == Visibility.Visible &&
                TabStripTrack.Background is SolidColorBrush && Math.Abs(TabStripTrack.Opacity - .09) < .001 &&
                TabStripTrack.BorderThickness == new Thickness(0));
            SetSidebarOpenWithMotion(true, animate: false);
            RootGrid.UpdateLayout();
            await Task.Delay(150);
            if (initial is not null && SidebarTabQuickList.ContainerFromItem(initial) is DependencyObject selectedTile)
            {
                var selection = SearchRowDescendants(selectedTile).OfType<Border>()
                    .FirstOrDefault(item => item.Name == "SidebarQuickRowSelection");
                Record("Sidebar selected row uses the Search blue", selection is
                    { Visibility: Visibility.Visible, Background: LinearGradientBrush selectionBlue } &&
                    selectionBlue.GradientStops.Select(stop => stop.Color)
                        .SequenceEqual(ContextMenuAppearance.CreateHighlight().GradientStops.Select(stop => stop.Color)));
            }
            else Record("Sidebar selected row is realized", false);

            SetVerticalTabs(true);
            await Task.Delay(180);
            Record("Docked vertical tabs also use the sidebar selection", !_appliedVerticalTabs ||
                (initial?.VerticalHighlightVisibility == Visibility.Visible &&
                 Tabs.Any(other => !ReferenceEquals(other, initial) && other.VerticalHighlightVisibility == Visibility.Collapsed)));
            SetVerticalTabs(false);
            ShowDownloadsPopover(fromToolbar: true);
            for (var i = 0; i < 10 && !_utilitySqueezes.TryGetValue(DownloadsPopupSurface, out _); i++)
                await Task.Delay(25);
            var animatedOpen = !AllowsBrowserMotion() || _utilitySqueezes.TryGetValue(DownloadsPopupSurface, out _);
            Record("Downloads opens with a click-anchor squeeze", DownloadsFlyout.IsOpen && animatedOpen);
            var startedOpen = DownloadsFlyout.IsOpen;
            DismissUtilityPopupWithMotion(DownloadsFlyout);
            var locked = !AllowsBrowserMotion() || !DownloadsPopupSurface.IsHitTestVisible;
            var animatedClose = !AllowsBrowserMotion() || _utilitySqueezes.TryGetValue(DownloadsPopupSurface, out _);
            await Task.Delay(UtilityPopupExit + TimeSpan.FromMilliseconds(100));
            Record("Downloads squeezes closed without accepting clicks during exit", startedOpen && locked &&
                animatedClose && !DownloadsFlyout.IsOpen && DownloadsPopupSurface.IsHitTestVisible &&
                !_utilitySqueezes.TryGetValue(DownloadsPopupSurface, out _));

            var clickProbe = new Button { Content = "Button feedback fixture", HorizontalAlignment = HorizontalAlignment.Right };
            Grid.SetRow(clickProbe, 4);
            RootGrid.Children.Add(clickProbe);
            try
            {
                MotionTokens.AttachGlassButtonFeedback(clickProbe, Store);
                var clicks = 0;
                clickProbe.Click += (_, _) => clicks++;
                RootGrid.UpdateLayout();
                var peer = new Microsoft.UI.Xaml.Automation.Peers.ButtonAutomationPeer(clickProbe);
                if (peer.GetPattern(Microsoft.UI.Xaml.Automation.Peers.PatternInterface.Invoke) is
                    Microsoft.UI.Xaml.Automation.Provider.IInvokeProvider invoke) invoke.Invoke();
                for (var n = 0; n < 15 && clicks == 0; n++) await Task.Delay(20);
                Record("Shared button activation triggers one action and one spring", clicks == 1 &&
                    MotionTokens.ReadButtonClickPulsesForTest(clickProbe) == (AllowsBrowserMotion() ? 1 : 0));
            }
            finally { RootGrid.Children.Remove(clickProbe); }
            var settings = OpenSettingsWindow();
            try
            {
                var layouts = await settings.CheckSettingsAlignmentWidthsAsync();
                Record("Settings labels and fields align at both widths", layouts.Passed, layouts.Detail);
            }
            finally { settings.Close(); }
        }
        catch (Exception ex) { Record("Chrome preview completed", false, ex.GetType().Name + ": " + ex.Message); }
        finally { File.WriteAllLines(Path.Combine(root, "chrome-polish-preview.txt"), report); }
    }
}

public sealed partial class SettingsWindow
{
    internal async Task<(bool Passed, string Detail)> CheckSettingsAlignmentWidthsAsync()
    {
        SelectPane("General");
        await Task.Delay(300);
        SettingsRoot.UpdateLayout();
        var normal = MeasureSettingsFormAlignment();
        var size = AppWindow.Size;
        try
        {
            AppWindow.Resize(new Windows.Graphics.SizeInt32(450, size.Height));
            await Task.Delay(300);
            SettingsRoot.UpdateLayout();
            var narrow = MeasureSettingsFormAlignment();
            return (normal.Fields >= 3 && narrow.Fields == normal.Fields && normal.Aligned && narrow.Aligned,
                $"normal [{normal.Detail}], narrow [{narrow.Detail}]");
        }
        finally { AppWindow.Resize(size); }
    }
}
