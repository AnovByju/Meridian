using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Meridian.Shell;

public sealed partial class MainWindow
{
    internal async Task CheckPopupFirstPaintPreviewAsync()
    {
        var report = new List<string>();
        void Record(string name, bool pass) => report.Add($"{(pass ? "PASS" : "FAIL")} {name}");
        var old = RootGrid.RequestedTheme;
        try
        {
            for (var i = 0; i < 90 && (ActiveTab?.Engine.State.Uri is null || ActiveTab.Engine.State.IsLoading); i++)
                await Task.Delay(60);
            await Task.Delay(150);
            Record("no black sample in Gaussian material", PopupGaussianBrush.VerifyFirstPaintTintForTest());
            Record("history swipe motion enters from the intended side", VerifyPageSlideTimingForTest());
            Record("neutral first paint recipe", VerifyUtilityPopupFirstPaint());
            Record("top-bar right-click has no Customize command", ToolbarRightClickOmitsCustomizationForTest);
            ShowToolbarCustomization();
            for (var n = 0; n < 20 && _toolbarEditorWindow is null; n++) await Task.Delay(35);
            Record("Customize Toolbar editor still opens outside the menu", _toolbarEditorWindow?.AppWindow.IsVisible == true);
            _toolbarEditorWindow?.Close();
            Record("glass tint keeps a live translucent layer in both themes",
                new[] { false, true }.All(dark => GlassSurfaceOpacity(dark, 0) < GlassSurfaceOpacity(dark, 50) &&
                    GlassSurfaceOpacity(dark, 50) < GlassSurfaceOpacity(dark, 100) &&
                    GlassSurfaceOpacity(dark, 100) < 1));
            foreach (var theme in new[] { ElementTheme.Light, ElementTheme.Dark })
            {
                RootGrid.RequestedTheme = theme;
                await Task.Delay(110);
                var dark = theme == ElementTheme.Dark;
                foreach (var (name, flyout, panel) in new[]
                {
                    ("Downloads", DownloadsFlyout, DownloadsPopupSurface),
                    ("History", HistoryFlyout, HistoryPopupSurface)
                })
                {
                    bool painted = false;
                    void Opening(object? o, object args) => painted =
                        panel.Background is SolidColorBrush { Color.A: 255 } fill &&
                        fill.Color.R >= (dark ? 35 : 191) && flyout.SystemBackdrop is null;
                    flyout.Opening += Opening;
                    try
                    {
                        flyout.ShowAt(NavPill);
                        Record($"{theme} {name} opens painted before frost", painted && flyout.IsOpen);
                        for (var n = 0; n < 28 && panel.Background is not ImageBrush && OpticalGlassAllowed(); n++)
                            await Task.Delay(55);
                        Record($"{theme} {name} retains its translucent frosted page backdrop", !OpticalGlassAllowed() ||
                            panel.Background is ImageBrush { Opacity: < .95 and > .75 });
                    }
                    finally { flyout.Opening -= Opening; flyout.Hide(); }
                    await Task.Delay(90);
                }
            }
            Record("web menu renders and invokes a command in both themes",
                await VerifySharedPopupGaussianForTestAsync().WaitAsync(TimeSpan.FromSeconds(10)));
            if (ActiveTab is { } page)
            {
                using var fixture = new SelfTestRunner.LoopbackServer();
                fixture.Start();
                var uri = fixture.Url("/chrome-color");
                var headersNeverUseStartPageViewport = true;
                await page.Engine.NavigateAsync(uri);
                for (var n = 0; n < 25 && page.Engine.State.Uri != uri; n++)
                {
                    if (page.PendingChromeNavigation == uri && Grid.GetRow(WebViewHost) != 4)
                        headersNeverUseStartPageViewport = false;
                    await Task.Delay(20);
                }
                Record("website header stays out of the browser toolbar on navigation",
                    headersNeverUseStartPageViewport && Grid.GetRow(WebViewHost) == 4);
                for (var n = 0; n < 80 && (page.Engine.State.IsLoading || page.Engine.State.Uri != uri); n++)
                    await Task.Delay(55);
                var ready = await RequestPageFrost(page, uri).WaitAsync(TimeSpan.FromSeconds(8));
                Record("ordinary webpage frost is ready before the dropdown shows",
                    ready is not null && ReferenceEquals(_warmFrost?.Result, ready) && ready.Pixels.Length > 0);
                AddressBar.ItemsSource = GetAddressSuggestions("=2+2");
                AddressBar.IsSuggestionListOpen = true;
                try
                {
                    bool frosted = false;
                    for (var n = 0; n < 45; n++)
                    {
                        ObserveOpticalPopup();
                        AlignAddressMenu();
                        if (_opticalPopup is { IsOpen: true, Child: Border panel } && HasCurrentSearchBitmap(panel) &&
                            panel.Background is ImageBrush { ImageSource: Microsoft.UI.Xaml.Media.Imaging.WriteableBitmap, Opacity: < .95 and > .75 } &&
                            AddressMenuIsAligned) { frosted = true; break; }
                        await Task.Delay(60);
                    }
                    Record("Search uses the real webpage color frame and stays aligned", frosted);
                }
                finally
                {
                    AddressBar.IsSuggestionListOpen = false;
                    AddressBar.ItemsSource = null;
                }
            }
            else Record("ordinary webpage fixture available", false);

        }
        catch (Exception ex) { report.Add($"FAIL {ex.GetType().Name}: {ex.Message}"); }
        finally
        {
            RootGrid.RequestedTheme = old;
            File.WriteAllLines(Path.Combine(RequestedDataRoot ?? Store.RootDir, "popup-first-paint.txt"), report);
        }
    }

    private bool VerifyUtilityPopupFirstPaint()
    {
        var first = new Border();
        foreach (var theme in new[] { ElementTheme.Dark, ElementTheme.Light })
        {
            ApplyPopupRustGlass(first, theme, bevel: false, pageFrostFirstPaint: true);
            if (first.Background is not SolidColorBrush { Color.A: 255 } fill ||
                fill.Color.R < (theme == ElementTheme.Dark ? 35 : 191)) return false;
        }
        return DownloadsFlyout.SystemBackdrop is null && HistoryFlyout.SystemBackdrop is null;
    }
}
