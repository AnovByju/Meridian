using Meridian.Core.Engine;
using Meridian.Shell.Engine;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Windowing;
using System.Text.Json;

namespace Meridian.Shell;

// Visual review only: this window has no connection to Vault storage or the active profile.
internal sealed class VaultDeskPreviewWindow : Window
{
    private readonly Grid _host = new();
    private readonly TextBox _address = new() { PlaceholderText = "Search Vault", MinWidth = 260, MaxWidth = 620, CornerRadius = new CornerRadius(18) };
    private Task _lastSearch = Task.CompletedTask;
    private bool _sidebarOpen = true;
    private readonly Button _sidebarToggle = new() { Width = 38, Height = 34, CornerRadius = new CornerRadius(17), Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent), BorderThickness = new Thickness(0), Content = new FontIcon { Glyph = "\uE700", FontSize = 15 } };
    private readonly Button _fullScreenToggle = new()
    {
        Content = "Full screen", MinHeight = 34, Padding = new Thickness(12, 5, 12, 5),
        CornerRadius = new CornerRadius(17), BorderThickness = new Thickness(0),
        Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent)
    };
    private IBrowserTabEngine? _engine;
    private bool _closed;

    internal VaultDeskPreviewWindow()
    {
        Title = "Meridian — Vault Desk Preview (sample data)";
        var shell = new Grid();
        shell.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        shell.RowDefinitions.Add(new RowDefinition());
        var toolbar = new Grid { Padding = new Thickness(16, 10, 16, 9), ColumnSpacing = 12 };
        toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_address, "Search Vault");
        var hint = new TextBlock { Text = "Address bar searches files while Vault is open", FontSize = 12, Opacity = .72, VerticalAlignment = VerticalAlignment.Center };
        _address.TextChanged += (_, _) => _lastSearch = UpdateQueryAsync();
        _address.KeyDown += (_, e) =>
        {
            if (e.Key == Windows.System.VirtualKey.Escape)
            {
                _address.Text = "";
                e.Handled = true;
            }
        };
        var sidebarPill = new Border { CornerRadius = new CornerRadius(17), Child = _sidebarToggle };
        GlassSurface.ApplyLiquidGlass(sidebarPill, useSoftRim: true);
        _sidebarToggle.Click += async (_, _) => await SetSidebarOpenAsync(!_sidebarOpen);
        _ = SetSidebarOpenAsync(true);
        Grid.SetColumn(_address, 1);
        Grid.SetColumn(hint, 2);
        toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var fullScreenPill = new Border { CornerRadius = new CornerRadius(17), Child = _fullScreenToggle };
        GlassSurface.ApplyLiquidGlass(fullScreenPill, useSoftRim: true);
        _fullScreenToggle.Click += (_, _) => SetFullScreen(AppWindow.Presenter.Kind != AppWindowPresenterKind.FullScreen);
        Grid.SetColumn(fullScreenPill, 3);
        toolbar.Children.Add(fullScreenPill);
        toolbar.Children.Add(sidebarPill);
        toolbar.Children.Add(_address);
        toolbar.Children.Add(hint);
        Grid.SetRow(_host, 1);
        shell.Children.Add(toolbar);
        shell.Children.Add(_host);
        Content = shell;
        Closed += async (_, _) =>
        {
            _closed = true;
            if (_engine is not null)
                await _engine.DisposeAsync();
        };
    }

    internal void SetFullScreen(bool fullScreen)
    {
        AppWindow.SetPresenter(fullScreen ? AppWindowPresenterKind.FullScreen : AppWindowPresenterKind.Overlapped);
        var text = fullScreen ? "Exit full screen" : "Full screen";
        _fullScreenToggle.Content = text;
        ToolTipService.SetToolTip(_fullScreenToggle, text);
    }


    internal async Task OpenAsync()
    {
        var asset = new Uri(Path.Combine(AppContext.BaseDirectory, "Assets", "Vault", "vault_desk.html"));
        var scratch = Path.Combine(Path.GetTempPath(), "Meridian-VaultDeskPreview", "WebView2");
        var engine = await new WebView2EngineFactory().CreateAsync(
            new TabEngineOptions("vault-desk-preview", ProfileKind.Persistent, scratch, UseStartPageBackgrounds: false));
        if (_closed)
        {
            await engine.DisposeAsync();
            return;
        }

        _engine = engine;
        engine.NavigationStarting += (_, e) => e.Cancel = e.Uri != asset;
        engine.NewWindowRequested += (_, e) => e.Handled = true;
        engine.DownloadRequested += (_, e) => { e.Cancel = true; e.SuppressDefaultUi = true; };
        engine.PermissionRequested += (_, e) => e.Decision = PermissionDecision.Deny;
        _host.Children.Add((UIElement)engine.Surface);
        var ready = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        engine.LoadCompleted += (_, e) =>
        {
            if (e.Uri == asset) ready.TrySetResult(e.Success);
        };
        await engine.NavigateAsync(asset);
        if (!await ready.Task.WaitAsync(TimeSpan.FromSeconds(20)))
            throw new InvalidOperationException("The Vault Desk reference did not load.");
    }

    private Task SetSidebarOpenAsync(bool open)
    {
        _sidebarOpen = open;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_sidebarToggle,
            open ? "Hide Vault sidebar" : "Show Vault sidebar");
        ToolTipService.SetToolTip(_sidebarToggle, open ? "Hide sidebar" : "Show sidebar");
        return !_closed && _engine is not null
            ? _engine.ExecuteScriptAsync(open ? "setVaultSidebarOpen(true)" : "setVaultSidebarOpen(false)")
            : Task.CompletedTask;
    }

    private async Task UpdateQueryAsync()
    {
        if (!_closed && _engine is not null)
            await _engine.ExecuteScriptAsync("setVaultQuery(" + JsonSerializer.Serialize(_address.Text) + ")");
    }

    private async Task WaitForQueryAsync(string expected)
    {
        for (var i = 0; i < 50; i++)
        {
            await _lastSearch;
            if (await _engine!.ExecuteScriptAsync("query === " + JsonSerializer.Serialize(expected)) == "true")
                return;
            await Task.Delay(40);
        }
        throw new InvalidOperationException("The preview did not apply the address search.");
    }

    internal async Task<int> TestAsync(string logPath)
    {
        try
        {
            SetFullScreen(true);
            var fullScreen = AppWindow.Presenter.Kind == AppWindowPresenterKind.FullScreen &&
                (string)_fullScreenToggle.Content == "Exit full screen";
            SetFullScreen(false);
            var restored = AppWindow.Presenter.Kind == AppWindowPresenterKind.Overlapped &&
                (string)_fullScreenToggle.Content == "Full screen";
            await OpenAsync();
            await SetSidebarOpenAsync(false);
            var closed = await _engine!.ExecuteScriptAsync("document.querySelector('.vault-rail').inert && document.querySelector('.vault-rail').getAttribute('aria-hidden') === 'true'");
            await SetSidebarOpenAsync(true);
            var reopened = await _engine!.ExecuteScriptAsync("!document.querySelector('.vault-rail').inert && document.querySelector('.vault-rail').getAttribute('aria-hidden') === 'false'");
            await Task.Delay(220);
            _address.Text = "pexels";
            await WaitForQueryAsync("pexels");
            var search = await _engine!.ExecuteScriptAsync("document.querySelectorAll('#pgrid .card').length === 1 && !document.querySelector('#q')");
            _address.Text = "";
            await WaitForQueryAsync("");
            var result = await _engine!.ExecuteScriptAsync("""
                (() => {
                  const check = {};
                  check.title = document.title === 'Vault Desk Preview';
                  check.originalCards = document.querySelectorAll('#pgrid .card:not(.newcard)').length === 5;
                  const folder = document.querySelector("#pgrid .card:not(.newcard)");
                  const nameRect = folder.querySelector(".name").getBoundingClientRect();
                  const countRect = folder.querySelector(".meta").getBoundingClientRect();
                  const coverRect = folder.querySelector(".cover").getBoundingClientRect();
                  check.folderMetadataRow = nameRect.right <= countRect.left && nameRect.bottom <= coverRect.bottom && nameRect.top > coverRect.top + coverRect.height/2 &&
                     Math.abs((nameRect.top + nameRect.height/2) - (countRect.top + countRect.height/2)) < 2;
                  const cardRect = folder.getBoundingClientRect();
                  check.fullCardCover = Math.abs(coverRect.left - cardRect.left) < 2 &&
                     Math.abs(coverRect.right - cardRect.right) < 2 &&
                     Math.abs(coverRect.top - cardRect.top) < 2 &&
                     Math.abs(coverRect.bottom - cardRect.bottom) < 2;
                  check.glass = getComputedStyle(document.querySelector('.desk')).backdropFilter.includes('blur');
                  check.noThemeSwitch = !document.querySelector("#theme");
                  check.sidebarOnly = document.querySelectorAll(".vault-rail button").length === 6 &&
                      !document.querySelector(".chips") && !document.querySelector("#psub");
                  check.folderHint = document.querySelector("#folder-hint").textContent.includes("New folder");

                  document.querySelector('.nav[data-f=font]').click();
                  check.filter = document.querySelectorAll('#pgrid .card').length === 4;
                  check.filterMotion = reduceDeskMotion.matches ? !deskMotion :
                    deskMotion.effect.target === pgrid && deskMotion.effect.getTiming().duration === 140;
                  setVaultQuery("");
                  check.noMotionOnTyping = !deskMotion;
                  document.querySelector('.nav[data-f=all]').click();
                  document.querySelector('#pgrid .card').click();
                  check.tiles = document.querySelectorAll('#tgrid .tile:not(.newtile)').length === 6;
                  check.openMotion = reduceDeskMotion.matches ? !deskMotion :
                    deskMotion.effect.getKeyframes()[0].transform === 'translateX(11px)';
                  check.videoPoster = !!document.querySelector('[data-type=video] svg path');
                  check.waveform = document.querySelectorAll('[data-type=audio] svg line').length === 35;
                  check.illustration = !!document.querySelector('[data-type=image] svg circle');
                  check.fontSpecimen = !!document.querySelector('[data-type=font] .font small');
                  check.palette = document.querySelectorAll('[data-type=color] .sw i').length === 4;
                  check.documentsAndCode = /<path/.test(sampleArt('notes.pdf','document')) &&
                     sampleArt('source.js','code').includes('monospace');
                  document.querySelector('.newtile').click();
                  const input = document.querySelector('.nameinput');
                  input.value = 'Review subfolder';
                  input.dispatchEvent(new KeyboardEvent('keydown', {key:'Enter'}));
                  document.querySelector('#tgrid .tile').click();
                  check.nested = document.querySelector('#ptitle').textContent === 'Travel Reel / Review subfolder';
                  document.querySelector('#back').click();
                  check.back = document.querySelector('#ptitle').textContent === 'Travel Reel';
                  check.backMotion = reduceDeskMotion.matches ? !deskMotion :
                    deskMotion.effect.getKeyframes()[0].transform === 'translateX(-11px)' &&
                    tgrid.getAnimations().length === 1;
                  const box = tgrid.querySelector(".tile").getBoundingClientRect();
                  document.dispatchEvent(new PointerEvent("pointermove", {pointerType:"mouse",clientX:box.left+35,clientY:box.top+24}));
                  drawSpot();
                  check.spotlightShared = document.querySelectorAll("#desk-spotlight").length === 1 &&
                      spot.classList.contains("on") && getComputedStyle(spot).pointerEvents === "none";
                  document.documentElement.dispatchEvent(new PointerEvent("pointerleave"));
                  check.spotlightClears = !spot.classList.contains("on");
                  check.smallSpotlight = getComputedStyle(spot).getPropertyValue("--spot-radius").trim() === "60px" && getComputedStyle(spot).backgroundImage.includes("radial-gradient");
                  check.toolbarGlass = getComputedStyle(tgrid.querySelector(".tile")).backgroundImage.includes("linear-gradient");
                  return check;
                })()
                """);
            using var parsed = JsonDocument.Parse(result);
            var pass = fullScreen && restored && closed == "true" && reopened == "true" && search == "true" && parsed.RootElement.EnumerateObject().All(p => p.Value.GetBoolean());
            await Task.Delay(500);
            var shot = await _engine.CapturePreviewAsync();
            if (shot.Length == 0) throw new InvalidOperationException("No WebView2 screenshot.");
            File.WriteAllBytes(Path.ChangeExtension(logPath, ".png"), shot);
            File.WriteAllText(logPath, (pass ? "PASS " : "FAIL ") + "fullScreen=" + fullScreen + " windowRestored=" + restored + " sidebarClosed=" + closed + " sidebarReopened=" + reopened + " addressSearch=" + search + " " + result);
            return pass ? 0 : 1;
        }
        catch (Exception e)
        {
            File.WriteAllText(logPath, "FAIL " + e);
            return 1;
        }
    }
}
