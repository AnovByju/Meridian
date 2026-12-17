using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;

namespace Meridian.Shell;

public sealed partial class MainWindow
{
    internal async Task CheckChromeFixesPreviewAsync()
    {
        var results = new List<string>();
        var trace = Path.Combine(RequestedDataRoot ?? Store.RootDir, "chrome-fixes-progress.txt");
        void Mark(string value) => File.AppendAllText(trace, value + Environment.NewLine);
        void Record(string name, bool status)
        {
            var result = $"{(status ? "PASS" : "FAIL")} {name}";
            results.Add(result);
            Mark(result);
        }
        try
        {
            await CheckToolbarAndStartPagePreviewAsync();
            var report = Path.Combine(RequestedDataRoot ?? Store.RootDir, "toolbar-start-preview.txt");
            results.Add("Toolbar: " + File.ReadAllText(report));
            Record("no toolbar or sidebar extension shortcut",
                !IsExtensionsButtonVisible && !RightToolbarItems.Children.Contains(ExtensionsButton) &&
                !SidebarFooterActions.Children.Contains(ExtensionsButton));
            Record("right/left tab offsets and separate history offsets", VerifyPageSlideTimingForTest());
            Record("popup Gaussian stays readable even on a black source frame", PopupGaussianBrush.VerifyFirstPaintTintForTest());
            Record("Downloads and History start with a painted background", VerifyUtilityPopupFirstPaint());
            var sidebar = await VerifyContinuousSidebarMaterialAsync();
            Record("sidebar uses one stable material", sidebar);

            var opener = ActiveTab;
            if (opener?.Engine is Engine.WebView2TabEngine engine)
            {
                Mark("var image =");
                var image = await engine.VerifyContextImageSaveAsync(Store, () => DownloadsRootForTest).WaitAsync(TimeSpan.FromSeconds(14));
                Record("right-click Save Image As writes the PNG", image.Pass);
                if (!image.Pass) results.Add(image.Detail);
                Mark("var selectAll =");
                var selectAll = await engine.VerifyContextSelectAllAsync().WaitAsync(TimeSpan.FromSeconds(12));
                Record("right-click Select All runs the browser command", selectAll.Pass);
                if (!selectAll.Pass) results.Add(selectAll.Detail);

                var previousCount = Tabs.Count;
                var ran = engine.CallDevToolsProtocolAsync("Runtime.evaluate", System.Text.Json.JsonSerializer.Serialize(new
                {
                    userGesture = true,
                    returnByValue = true,
                    expression = """
                    (() => {
                      const child = window.open('about:blank', '_blank');
                      if (!child) return false;
                      window.meridianPopupSmoke = child;
                      return true;
                    })()
                    """
                }));
                var answer = await ran.WaitAsync(TimeSpan.FromSeconds(7));
                var started = answer.Contains("\"value\":true", StringComparison.Ordinal);
                for (var i = 0; i < 80 && (Tabs.Count <= previousCount || ReferenceEquals(ActiveTab, opener)); i++)
                    await Task.Delay(35);
                var popup = ActiveTab;
                var wired = false;
                if (popup is not null && popup != opener)
                {
                    for (var i = 0; i < 35 && !wired; i++)
                    {
                        wired = await popup.Engine.ExecuteScriptAsync("Boolean(window.opener && !window.opener.closed)") == "true";
                        if (!wired) await Task.Delay(60);
                    }
                    await popup.Engine.ExecuteScriptAsync("window.close()");
                    for (var i = 0; i < 35 && Tabs.Contains(popup); i++) await Task.Delay(35);
                    Record("script closes only its own popup tab", !Tabs.Contains(popup) && Tabs.Contains(opener));
                }
                Record("renderer popup preserves window.opener", started && wired);
                Mark("SelectTab(opener);");
                SelectTab(opener);
                // Closing the foreground popup refreshes the revealed Start Page.
                // Wait for that document, not a fixture in the outgoing renderer.
                await Task.Delay(350);
                for (var i = 0; i < 70 && (opener.Engine.State.IsLoading ||
                    await opener.Engine.ExecuteScriptAsync("document.readyState === 'complete'") != "true"); i++)
                    await Task.Delay(50);
                var count = Tabs.Count;
                using var fixture = new SelfTestRunner.LoopbackServer();
                fixture.Start();
                var address = fixture.Url("/pageB");
                var quotedAddress = System.Text.Json.JsonSerializer.Serialize(address.AbsoluteUri);
                var linkCenter = await opener.Engine.ExecuteScriptAsync($$"""
                    (() => {
                        const link = document.createElement('a');
                        link.id = 'meridian-test-middle';
                        link.href = {{quotedAddress}};
                        link.textContent = 'Middle click fixture';
                        link.style.cssText = 'position:fixed;left:16px;top:16px;z-index:2147483647;background:white;color:black;font:16px sans-serif';
                        document.body.append(link);
                        const r = link.getBoundingClientRect();
                        window.meridianTestPointerEvents = [];
                        for (const name of ['mousedown','mouseup','auxclick'])
                            addEventListener(name, event => window.meridianTestPointerEvents.push(
                                [name,event.button,event.isTrusted,event.target.id]), true);
                        return { x: r.left + r.width / 2, y: r.top + r.height / 2,
                                 hit: document.elementFromPoint(r.left + r.width / 2, r.top + r.height / 2)?.id };
                    })()
                    """);
                using var center = System.Text.Json.JsonDocument.Parse(linkCenter ?? "null");
                var x = center.RootElement.GetProperty("x").GetDouble();
                var y = center.RootElement.GetProperty("y").GetDouble();
                results.Add("Middle-click hit target: " + center.RootElement.GetProperty("hit").GetString());
                async Task MouseAsync(string type, int buttons) => await engine.CallDevToolsProtocolAsync("Input.dispatchMouseEvent",
                    System.Text.Json.JsonSerializer.Serialize(new { type, x, y, button = "middle", buttons, clickCount = 1, pointerType = "mouse" }));
                Mark("await MouseAsync(\"mousePressed\", 4);");
                await MouseAsync("mousePressed", 4).WaitAsync(TimeSpan.FromSeconds(5));
                Mark("await MouseAsync(\"mouseReleased\", 0);");
                try { await MouseAsync("mouseReleased", 0).WaitAsync(TimeSpan.FromSeconds(4)); }
                catch (TimeoutException) { Mark("CDP release still pending"); }
                try { results.Add("Browser events: " + await opener.Engine.ExecuteScriptAsync("window.meridianTestPointerEvents").WaitAsync(TimeSpan.FromSeconds(4))); }
                catch (TimeoutException) { Mark("CDP event diagnostic still pending"); }
                for (var i = 0; i < 60 && Tabs.Count <= count; i++) await Task.Delay(45);
                Mark("var backgroundTab =");
                var backgroundTab = Tabs.Skip(Tabs.IndexOf(opener) + 1).FirstOrDefault();
                if (backgroundTab is not null)
                    for (var i = 0; i < 45 && backgroundTab.Engine.State.Uri != address; i++) await Task.Delay(45);
                Record($"real Chromium middle click keeps the opener selected (tabs {count}->{Tabs.Count}, retained={ReferenceEquals(opener, ActiveTab)})",
                    Tabs.Count == count + 1 && ReferenceEquals(opener, ActiveTab) && backgroundTab?.Engine.State.Uri == address);
                if (backgroundTab is not null && Tabs.Count > count)
                {
                    Mark("await CloseTabAsync(backgroundTab);");
                    await CloseTabAsync(backgroundTab).WaitAsync(TimeSpan.FromSeconds(5));
                    Record("closing a background tab preserves selection", ReferenceEquals(opener, ActiveTab));
                }
                await opener.Engine.ExecuteScriptAsync("document.getElementById('meridian-test-middle')?.remove()").WaitAsync(TimeSpan.FromSeconds(5));

            }
            else Record("renderer popup test did not find WebView2", false);

            // History popup is the same first-paint surface path as Downloads.
            Mark("var history =");
            var history = await VerifySidebarHistoryStyleForTestAsync();
            Record("history glass and layout in light and dark", history.Passed);
            if (!history.Passed) results.Add(history.Detail);
        }
        catch (Exception ex) { results.Add($"FAIL {ex.GetType().Name}: {ex.Message}"); }
        finally { File.WriteAllLines(Path.Combine(RequestedDataRoot ?? Store.RootDir, "chrome-fixes-preview.txt"), results); }
    }
}
