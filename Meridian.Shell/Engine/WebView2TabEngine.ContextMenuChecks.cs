using System.Text.Json;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;

namespace Meridian.Shell.Engine;

public sealed partial class WebView2TabEngine
{
    internal async Task<(bool Pass, string Detail)> VerifyContextImageSaveAsync(LocalDataStore store, Func<string> downloadsRoot)
    {
        var previousPaths = store.Downloads.Select(item => item.FilePath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var stage = "fixture";
        try
        {
            var pngUrl = JsonSerializer.Deserialize<string>(await ExecuteScriptAsync("""
                (() => {
                    const canvas = document.createElement('canvas');
                    canvas.width = 29;
                    canvas.height = 17;
                    const ctx = canvas.getContext('2d');
                    ctx.fillStyle = '#36297b';
                    ctx.fillRect(0, 0, 29, 17);
                    ctx.fillStyle = '#e3a447';
                    ctx.fillRect(1, 4, 14, 8);
                    const image = document.createElement('img');
                    image.id = 'meridian-save-image-context-fixture';
                    image.src = canvas.toDataURL('image/png');
                    image.style.cssText = 'position:fixed;z-index:2147483647;left:16px;top:16px;width:160px;height:90px;pointer-events:auto';
                    document.body.append(image);
                    return image.src;
                })()
                """) ?? "null");
            if (pngUrl is null || !pngUrl.StartsWith("data:image/png;base64,", StringComparison.Ordinal))
                return (false, "The local PNG fixture did not load.");
            var bytes = Convert.FromBase64String(pngUrl[(pngUrl.IndexOf(',') + 1)..]);
            for (var n = 0; n < 20; n++)
            {
                if (await ExecuteScriptAsync("document.getElementById('meridian-save-image-context-fixture').naturalWidth > 0") == "true")
                    break;
                await Task.Delay(35);
            }

            stage = "WebView right click";
            async Task RightClickAsync()
            {
                await CallDevToolsProtocolAsync("Input.dispatchMouseEvent",
                    """{"type":"mousePressed","x":50,"y":45,"button":"right","buttons":2,"clickCount":1}""");
                await CallDevToolsProtocolAsync("Input.dispatchMouseEvent",
                    """{"type":"mouseReleased","x":50,"y":45,"button":"right","buttons":0,"clickCount":1}""");
            }
            var click = RightClickAsync();
            MenuFlyoutItem? save = null;
            for (var n = 0; n < 75 && save is null; n++)
            {
                if (click.IsFaulted) await click;
                if (_pageContextMenu is { IsOpen: true } popup)
                    save = popup.Items.OfType<MenuFlyoutItem>().FirstOrDefault(item => item.Tag is "saveImageAs");
                if (save is null) await Task.Delay(40);
            }
            if (save is null) return (false, "WebView's Save Image As row did not appear; command was not verified.");
            stage = "Save Image As menu item";
            for (var n = 0; n < 40 && (!save.IsLoaded || save.ActualWidth < 1); n++)
                await Task.Delay(25);
            if (!save.IsLoaded || save.ActualWidth < 1)
                return (false, "The Save Image As row did not finish loading.");
            if (new MenuFlyoutItemAutomationPeer(save).GetPattern(PatternInterface.Invoke) is not IInvokeProvider invoke)
                return (false, "The visible Save Image As row did not expose Invoke.");
            invoke.Invoke();
            await click.WaitAsync(TimeSpan.FromSeconds(3));

            stage = "download written";
            for (var n = 0; n < 125; n++)
            {
                foreach (var row in store.Downloads.ToArray().Where(item => item.Status == "Saved to Vault" &&
                    !previousPaths.Contains(item.FilePath) && Path.GetDirectoryName(item.FilePath) == downloadsRoot() &&
                    File.Exists(item.FilePath)))
                {
                    if (new FileInfo(row.FilePath).Length != bytes.Length) continue;
                    if ((await File.ReadAllBytesAsync(row.FilePath)).SequenceEqual(bytes))
                        return (true, "Invoked Save Image As from a WebView right-click; the saved PNG matches the original bytes.");
                }
                await Task.Delay(45);
            }
            return (false, "The Save Image As row was invoked but the original PNG never arrived in the test downloads folder.");
        }
        catch (Exception ex)
        {
            return (false, $"{stage}: {ex.GetType().Name}");
        }
        finally
        {
            try { _dismissPageContextMenu?.Invoke(); } catch { }
            try { await ExecuteScriptAsync("document.getElementById('meridian-save-image-context-fixture')?.remove()"); } catch { }
        }
    }

    internal async Task<(bool Pass, string Detail)> VerifyContextSelectAllAsync(Func<MenuFlyoutItem, Task>? inspect = null)
    {
        const string id = "meridian-select-all-context-fixture";
        try
        {
            await ExecuteScriptAsync("""
                (() => {
                    const input = document.createElement('input');
                    input.id = 'meridian-select-all-context-fixture';
                    input.value = 'Meridian select all fixture';
                    input.style.cssText = 'position:fixed;z-index:2147483647;left:16px;top:16px;width:260px;height:70px;pointer-events:auto';
                    document.body.append(input);
                    input.focus();
                    input.setSelectionRange(4, 4);
                })()
                """);
            async Task RightClickAsync()
            {
                await CallDevToolsProtocolAsync("Input.dispatchMouseEvent",
                    """{"type":"mousePressed","x":50,"y":45,"button":"right","buttons":2,"clickCount":1}""");
                await CallDevToolsProtocolAsync("Input.dispatchMouseEvent",
                    """{"type":"mouseReleased","x":50,"y":45,"button":"right","buttons":0,"clickCount":1}""");
            }
            var click = RightClickAsync();

            MenuFlyoutItem? selectAll = null;
            for (var attempt = 0; attempt < 60 && selectAll is null; attempt++)
            {
                if (click.IsFaulted) await click;
                if (_pageContextMenu is { IsOpen: true } menu)
                    selectAll = menu.Items.OfType<MenuFlyoutItem>().FirstOrDefault(item => item.Tag is "selectAll");
                if (selectAll is null) await Task.Delay(40);
            }
            if (selectAll is null) return (false, "The editable webpage's Select All row did not appear.");
            if (inspect is not null) await inspect(selectAll);
            if (new MenuFlyoutItemAutomationPeer(selectAll).GetPattern(PatternInterface.Invoke) is not IInvokeProvider invoke)
                return (false, "The visible Select All row did not expose Invoke.");
            invoke.Invoke();
            await click.WaitAsync(TimeSpan.FromSeconds(3));

            for (var attempt = 0; attempt < 40; attempt++)
            {
                if (await ExecuteScriptAsync($"(() => {{ const input = document.getElementById('{id}'); return input?.selectionStart === 0 && input.selectionEnd === input.value.length; }})()") == "true")
                    return (true, "Invoking the actual page-menu Select All row selected the full input text.");
                await Task.Delay(45);
            }
            return (false, "The visible Select All command was invoked but did not select the input text.");
        }
        catch (Exception ex) { return (false, ex.GetType().Name); }
        finally
        {
            try { _dismissPageContextMenu?.Invoke(); } catch { }
            try { await ExecuteScriptAsync($"document.getElementById('{id}')?.remove()"); } catch { }
        }
    }

}
