using Meridian.Core.Engine;
using Meridian.Shell.Engine;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using System.Text.Json;

namespace Meridian.Shell;

// Visual review only: this window has no connection to Vault storage or the active profile.
internal sealed class VaultDeskPreviewWindow : Window
{
    private readonly Grid _host = new();
    private IBrowserTabEngine? _engine;
    private bool _closed;

    internal VaultDeskPreviewWindow()
    {
        Title = "Meridian — Vault Desk Preview (sample data)";
        Content = _host;
        Closed += async (_, _) =>
        {
            _closed = true;
            if (_engine is not null)
                await _engine.DisposeAsync();
        };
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

    internal async Task<int> TestAsync(string logPath)
    {
        try
        {
            await OpenAsync();
            var result = await _engine!.ExecuteScriptAsync("""
                (() => {
                  const check = {};
                  check.title = document.title === 'Vault Desk Preview';
                  check.originalCards = document.querySelectorAll('#pgrid .card:not(.newcard)').length === 5;
                  check.glass = getComputedStyle(document.querySelector('.desk')).backdropFilter.includes('blur');
                  document.querySelector('#theme').click();
                  check.theme = ['light', 'dark'].includes(document.documentElement.dataset.theme);
                  const search = document.querySelector('#q');
                  search.value = 'pexels'; search.dispatchEvent(new Event('input'));
                  check.search = document.querySelectorAll('#pgrid .card').length === 1;
                  search.value = ''; search.dispatchEvent(new Event('input'));
                  document.querySelector('.chip[data-f=font]').click();
                  check.filter = document.querySelectorAll('#pgrid .card').length === 4;
                  document.querySelector('.chip[data-f=font]').click();
                  document.querySelector('#pgrid .card').click();
                  check.tiles = document.querySelectorAll('#tgrid .tile:not(.newtile)').length === 6;
                  document.querySelector('.newtile').click();
                  const input = document.querySelector('.nameinput');
                  input.value = 'Review subfolder';
                  input.dispatchEvent(new KeyboardEvent('keydown', {key:'Enter'}));
                  document.querySelector('#tgrid .tile').click();
                  check.nested = document.querySelector('#ptitle').textContent === 'Travel Reel / Review subfolder';
                  document.querySelector('#back').click();
                  check.back = document.querySelector('#ptitle').textContent === 'Travel Reel';
                  return check;
                })()
                """);
            using var parsed = JsonDocument.Parse(result);
            var pass = parsed.RootElement.EnumerateObject().All(p => p.Value.GetBoolean());
            await Task.Delay(500);
            var shot = await _engine.CapturePreviewAsync();
            if (shot.Length == 0) throw new InvalidOperationException("No WebView2 screenshot.");
            File.WriteAllBytes(Path.ChangeExtension(logPath, ".png"), shot);
            File.WriteAllText(logPath, (pass ? "PASS " : "FAIL ") + result);
            return pass ? 0 : 1;
        }
        catch (Exception e)
        {
            File.WriteAllText(logPath, "FAIL " + e);
            return 1;
        }
    }
}
