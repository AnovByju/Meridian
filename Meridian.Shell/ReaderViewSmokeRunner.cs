using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Meridian.Shell;

internal static class ReaderViewSmokeRunner
{
    internal static async Task<int> RunAsync(MainWindow window)
    {
        using var server = new TcpListener(IPAddress.Loopback, 0);
        using var cancel = new CancellationTokenSource();
        var messages = new List<string>();
        var code = 0;
        server.Start();
        var listen = ServeAsync(server, cancel.Token);
        var origin = $"http://127.0.0.1:{((IPEndPoint)server.LocalEndpoint).Port}/";
        try
        {
            await WaitForAsync(() => window.ActiveTab is not null);
            var tab = await window.OpenTabAsync(new Uri(origin + "article"));
            await WaitForAsync(() => tab.Engine.State.Title == "Reader smoke" && !tab.Engine.State.IsLoading);
            await tab.Engine.ExecuteScriptAsync("window.scrollTo(0, 450)");
            var oldScroll = await tab.Engine.ExecuteScriptAsync("String(scrollY)");
            Check(oldScroll != "\"0\"", "Page fixture scrolls before toggling");
            Check(await window.ToggleReaderViewAsync(showUnavailable: false) && window.ReaderVisibleForTest,
                "Reader opens as a native overlay");
            Check(window.ReaderTextForTest.Contains("Observable article paragraph", StringComparison.Ordinal) &&
                window.ReaderTextForTest.Contains("<img src=x onerror=window.readerFixtureInjected=true>", StringComparison.Ordinal) &&
                !window.ReaderTextForTest.Contains("RESTRICTED_HIDDEN_SENTINEL", StringComparison.Ordinal),
                "Visible article text only; markup remains literal");
            Check(await window.ToggleReaderViewAsync(showUnavailable: false) &&
                !window.ReaderVisibleForTest && ReferenceEquals(window.ActiveTab, tab) &&
                await tab.Engine.ExecuteScriptAsync("String(scrollY)") == oldScroll &&
                await tab.Engine.ExecuteScriptAsync("typeof window.readerFixtureInjected") == "\"undefined\"",
                "Toggle restores the same page and exact scroll");
            await tab.Engine.NavigateAsync(new Uri(origin + "locked"));
            await WaitForAsync(() => tab.Engine.State.Title == "Locked smoke" && !tab.Engine.State.IsLoading);
            Check(!await window.ToggleReaderViewAsync(showUnavailable: false) && !window.ReaderVisibleForTest,
                "Reader refuses an open restricted-page dialog");
            await tab.Engine.NavigateAsync(new Uri(origin + "article"));
            await WaitForAsync(() => tab.Engine.State.Title == "Reader smoke" && !tab.Engine.State.IsLoading);
            Check(await window.ToggleReaderViewAsync(showUnavailable: false), "Reader can reopen");
            await window.OpenTabAsync(window.StartPageUri);
            await WaitForAsync(() => !window.ReaderVisibleForTest);
            Check(!await window.ToggleReaderViewAsync(showUnavailable: false),
                "Tab switch dismisses Reader; Start Page is unsupported");
        }
        catch (Exception ex)
        {
            messages.Add($"FAIL: {ex.GetType().Name}: {ex.Message}");
            code = 1;
        }
        finally
        {
            cancel.Cancel();
            server.Stop();
            await File.WriteAllLinesAsync(Path.Combine(window.Store.RootDir, "reader-smoke.txt"), messages);
            await listen;
        }
        return code;

        void Check(bool passed, string name)
        {
            messages.Add($"{(passed ? "PASS" : "FAIL")}: {name}");
            if (!passed) throw new InvalidOperationException(name);
        }
    }

    private static async Task WaitForAsync(Func<bool> condition)
    {
        for (var i = 0; i < 140; i++)
        {
            if (condition()) return;
            await Task.Delay(100);
        }
        throw new TimeoutException("The local fixture did not finish loading.");
    }

    private static async Task ServeAsync(TcpListener server, CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                using var client = await server.AcceptTcpClientAsync(ct);
                try
                {
                    await using var stream = client.GetStream();
                    using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
                    var request = await reader.ReadLineAsync(ct) ?? "";
                    for (int i = 0; i < 80 && !string.IsNullOrEmpty(await reader.ReadLineAsync(ct)); i++) { }
                    var locked = request.StartsWith("GET /locked ", StringComparison.Ordinal);
                    var paragraphs = string.Concat(Enumerable.Range(1, 24)
                        .Select(i => $"<p>Observable article paragraph {i}. This local article provides enough material to scroll and check native Reader preservation.</p>"));
                    var cover = locked ? "<div role='dialog' aria-modal='true' style='position:fixed;inset:0;background:white'>Subscribe to continue</div>" : "";
                    var body = Encoding.UTF8.GetBytes($"<!doctype html><meta charset=utf-8><title>{(locked ? "Locked smoke" : "Reader smoke")}</title>" +
                        "<main style='max-width:480px'><h1>Fixture</h1><p>&lt;img src=x onerror=window.readerFixtureInjected=true&gt;" +
                        "<span style='display:none'>RESTRICTED_HIDDEN_SENTINEL</span></p>" + paragraphs + "</main>" + cover);
                    var headers = Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n");
                    await stream.WriteAsync(headers, ct);
                    await stream.WriteAsync(body, ct);
                }
                catch (IOException) { /* WebView can cancel speculative favicon/resource loads. */ }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (SocketException) when (ct.IsCancellationRequested) { }
    }
}
