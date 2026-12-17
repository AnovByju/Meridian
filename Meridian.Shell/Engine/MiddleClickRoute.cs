using Microsoft.Web.WebView2.Core;

namespace Meridian.Shell.Engine;

internal static class MiddleClickRoute
{
    // Chromium exposes trusted auxiliary clicks to the document but does not
    // include the button in its NewWindowRequested callback. Route the actual
    // middle click once, without interfering with normal popup requests.
    internal static async Task AttachAsync(CoreWebView2 core, Action<Uri> openBackground)
    {
        var token = "meridian-aux-" + Guid.NewGuid().ToString("N") + ":";
        core.WebMessageReceived += (_, args) =>
        {
            string? message;
            try { message = args.TryGetWebMessageAsString(); }
            catch (Exception) { return; }
            if (message is null || !message.StartsWith(token, StringComparison.Ordinal)) return;
            if (Uri.TryCreate(message[token.Length..], UriKind.Absolute, out var link) &&
                link.Scheme is "http" or "https")
                openBackground(link);
        };
        try
        {
            await core.AddScriptToExecuteOnDocumentCreatedAsync($$"""
                (() => {
                  const send = window.chrome.webview.postMessage.bind(window.chrome.webview);
                  window.addEventListener('auxclick', event => {
                    if (!event.isTrusted || event.button !== 1 || event.defaultPrevented || !event.cancelable) return;
                    const link = event.composedPath().find(node => node instanceof HTMLAnchorElement && node.hasAttribute('href'));
                    if (!link || link.hasAttribute('download') || !/^https?:$/i.test(link.protocol)) return;
                    event.preventDefault();
                    send('{{token}}' + link.href);
                  });
                })();
                """);
        }
        catch (Exception ex) { Diagnostics.Log("INFO", $"Middle click routing unavailable: {ex.GetType().Name}"); }
    }
}
