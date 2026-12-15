using Meridian.Shell.Engine;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Meridian.Shell;

public sealed partial class MainWindow
{
    private bool _pictureInPictureRequestInProgress;

    private async void OnPictureInPictureClick(object sender, RoutedEventArgs e)
    {
        if (_pictureInPictureRequestInProgress) return;
        _pictureInPictureRequestInProgress = true;
        try
        {
            var tab = (sender as FrameworkElement)?.Tag as BrowserTab ?? ActiveTab;
            var result = tab?.Engine is WebView2TabEngine web
                ? await web.TogglePictureInPictureAsync()
                : PictureInPictureResult.Unavailable;
            if (result is PictureInPictureResult.Entered or PictureInPictureResult.Exited ||
                RootGrid.XamlRoot is null)
                return;

            var detail = result switch
            {
                PictureInPictureResult.NoVideo => "Play a video in this tab first. Some embedded players only offer Picture-in-Picture in their own controls.",
                PictureInPictureResult.Blocked => "The video or website does not allow Picture-in-Picture.",
                PictureInPictureResult.Unavailable => "Picture-in-Picture is not available for this tab or in this WebView runtime.",
                PictureInPictureResult.ActivationRequired => "Try playing the video, then choose Picture-in-Picture again. You can also use the player’s own controls if available.",
                _ => "Meridian couldn’t open Picture-in-Picture for this video."
            };
            var dialog = new ContentDialog
            {
                Title = "Picture-in-Picture",
                Content = detail,
                CloseButtonText = "OK",
                XamlRoot = RootGrid.XamlRoot
            };
            await dialog.ShowAsync();
        }
        catch (Exception ex)
        {
            Diagnostics.Log("INFO", $"Picture-in-Picture dialog unavailable: {ex.GetType().Name}");
        }
        finally { _pictureInPictureRequestInProgress = false; }
    }

    internal async Task<bool> VerifyPictureInPictureWithLocalVideoAsync()
    {
        if (!IsTestRun) return false;
        const string fixture = """
            <!doctype html><title>Meridian local PiP fixture</title>
            <canvas width="320" height="180"></canvas><video autoplay muted playsinline></video>
            <script>
              const canvas=document.querySelector('canvas'), ctx=canvas.getContext('2d');
              setInterval(() => { ctx.fillStyle='rgb('+Date.now()%200+',80,160)'; ctx.fillRect(0,0,320,180); }, 33);
              document.querySelector('video').srcObject=canvas.captureStream(30);
            </script>
            """;
        var restore = ActiveTab;
        var tab = await OpenTabAsync(new Uri("data:text/html," + Uri.EscapeDataString(fixture)), activate: true);
        try
        {
            if (tab.Engine is not WebView2TabEngine web) return false;
            for (var i = 0; i < 24; i++)
            {
                if (await web.ExecuteScriptAsync("(document.querySelector('video')?.readyState ?? 0) >= 2") == "true")
                    break;
                if (i == 23) return false;
                await Task.Delay(100);
            }

            if (await web.TogglePictureInPictureAsync() != PictureInPictureResult.Entered ||
                !await web.HasActivePictureInPictureAsync())
                return false;
            if (restore is not null && Tabs.Contains(restore))
            {
                SelectTab(restore);
                await Task.Delay(120);
                if (!await web.HasActivePictureInPictureAsync() || await web.TrySuspendAsync())
                    return false;
            }
            return await web.TogglePictureInPictureAsync() == PictureInPictureResult.Exited &&
                !await web.HasActivePictureInPictureAsync();
        }
        finally
        {
            if (Tabs.Contains(tab)) await CloseTabAsync(tab);
            if (restore is not null && Tabs.Contains(restore)) SelectTab(restore);
        }
    }
}
