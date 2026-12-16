using Microsoft.Web.WebView2.Core;

namespace Meridian.Shell.Engine;

public sealed partial class WebView2TabEngine
{
    private sealed class MeridianCursorWebView : Microsoft.UI.Xaml.Controls.WebView2
    {
        internal Microsoft.UI.Input.InputCursor? CurrentCursor
        {
            get => ProtectedCursor;
            set => ProtectedCursor = value;
        }
    }

    internal Microsoft.UI.Input.InputCursor? FullscreenSurfaceCursor
    {
        get => _webView.CurrentCursor;
        set => _webView.CurrentCursor = value;
    }

    internal bool FullscreenVideoCursorIdle { get; private set; }

    private async Task InstallFullscreenVideoCursorAsync(CoreWebView2 core)
    {
        try
        {
            var token = "meridian-fs-cursor-" + Guid.NewGuid().ToString("N");
            core.NavigationStarting += (_, _) => FullscreenVideoCursorIdle = false;
            core.ContainsFullScreenElementChanged += (_, _) =>
            {
                if (!core.ContainsFullScreenElement) FullscreenVideoCursorIdle = false;
            };
            core.WebMessageReceived += (_, args) =>
            {
                try
                {
                    var message = args.TryGetWebMessageAsString();
                    if (message == token + ":idle")
                        FullscreenVideoCursorIdle = core.ContainsFullScreenElement;
                    else if (message == token + ":active")
                        FullscreenVideoCursorIdle = false;
                }
                catch (ArgumentException) { /* The page may send non-string messages. */ }
            };
            await core.AddScriptToExecuteOnDocumentCreatedAsync(
                FullscreenVideoCursorScript.Replace("__MERIDIAN_CURSOR_TOKEN__", token, StringComparison.Ordinal));
        }
        catch (Exception ex)
        {
            Diagnostics.Log("WARN", $"Full-screen video cursor unavailable ({ex.GetType().Name})");
        }
    }

    private const string FullscreenVideoCursorScript = """
        (() => {
          const marker = 'data-meridian-fs-cursor-idle';
          const scope = ':fullscreen[' + marker + ']:is(*,#meridian-idle-cursor#meridian-idle-cursor#meridian-idle-cursor)';
          const rule = scope + ',' + scope + ' *{cursor:none!important}';
          const idleMs = 2000, intervalMs = 200;
          let timer = 0, hidden = null, playing = null, stylesReady = false;
          let lastActivity = 0, point = null;
          const send = window.chrome?.webview?.postMessage.bind(window.chrome.webview);
          const notify = idle => {
            if (window === window.top)
              send?.('__MERIDIAN_CURSOR_TOKEN__' + (idle ? ':idle' : ':active'));
          };

          function ensureStyles(){
            if (stylesReady) return true;
            try {
              const sheet = new CSSStyleSheet();
              sheet.replaceSync(rule);
              document.adoptedStyleSheets = [...document.adoptedStyleSheets, sheet];
              stylesReady = true;
            } catch {
              // Leave the site's cursor alone if this engine cannot style it.
            }
            return stylesReady;
          }

          function playingVideo(target){
            const active = v => !v.paused && !v.ended && v.readyState >= 2 && v.videoWidth > 0;
            if (target instanceof HTMLVideoElement) return active(target) ? target : null;
            for (const video of target.querySelectorAll('video'))
              if (active(video) && video.clientWidth > 0 && video.clientHeight > 0) return video;
            return null;
          }

          function reveal(){
            if (hidden) {
              hidden.removeAttribute(marker);
              notify(false);
            }
            hidden = null;
          }

          function reconcile(){
            const target = document.fullscreenElement;
            if (!target || document.hidden){
              reveal();
              playing = null;
              if (timer) clearInterval(timer);
              timer = 0;
              return;
            }
            // A presenter switch can fire blur after fullscreenchange, and some
            // players do not emit another playing event. Recheck the actual state.
            if (!timer) timer = setInterval(reconcile, intervalMs);
            const video = playingVideo(target), now = performance.now();
            if (playing !== video){
              playing = video;
              lastActivity = now;
            }
            if (!video || now - lastActivity < idleMs){
              reveal();
              return;
            }
            if (hidden !== target){
              reveal();
              if (!ensureStyles()) return;
              target.setAttribute(marker, '');
              hidden = target;
              notify(true);
            }
          }

          function revealForActivity(){
            lastActivity = performance.now();
            reveal();
            reconcile();
          }

          function userInput(event){
            if (!event.isTrusted || !document.fullscreenElement) return;
            if (event.type === 'pointermove'){
              const next = [event.screenX, event.screenY];
              if (point && point[0] === next[0] && point[1] === next[1]) return;
              point = next;
            }
            revealForActivity();
          }

          document.addEventListener('fullscreenchange', () => { point = null; revealForActivity(); }, true);
          for (const type of ['play','playing','loadeddata','seeked','pause','ended','emptied','waiting'])
            document.addEventListener(type, reconcile, true);
          for (const type of ['pointermove','pointerdown','click','wheel','keydown'])
            document.addEventListener(type, userInput, {capture:true, passive:true});
          document.addEventListener('visibilitychange', reconcile);
          window.addEventListener('focus', revealForActivity);
          window.addEventListener('blur', revealForActivity);
          window.addEventListener('pagehide', () => {
            reveal();
            playing = null;
            if (timer) clearInterval(timer);
            timer = 0;
          });
        })();
        """;
}
