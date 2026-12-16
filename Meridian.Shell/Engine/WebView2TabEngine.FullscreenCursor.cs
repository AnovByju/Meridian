using Microsoft.Web.WebView2.Core;

namespace Meridian.Shell.Engine;

public sealed partial class WebView2TabEngine
{
    private static async Task InstallFullscreenVideoCursorAsync(CoreWebView2 core)
    {
        try
        {
            await core.AddScriptToExecuteOnDocumentCreatedAsync(FullscreenVideoCursorScript);
        }
        catch (Exception ex)
        {
            Diagnostics.Log("WARN", $"Full-screen video cursor unavailable ({ex.GetType().Name})");
        }
    }

    private const string FullscreenVideoCursorScript = """
        (() => {
          const marker = 'data-meridian-fs-cursor-idle';
          const rule = '[' + marker + '],[' + marker + '] *{cursor:none!important}';
          const idleMs = 2000;
          let timer = 0, hidden = null, stylesReady = false;

          function ensureStyles(){
            if (stylesReady) return true;
            try {
              const sheet = new CSSStyleSheet();
              sheet.replaceSync(rule);
              document.adoptedStyleSheets = [...document.adoptedStyleSheets, sheet];
              stylesReady = true;
            } catch {
              // Fail open rather than changing the browser's native cursor.
            }
            return stylesReady;
          }

          function playingTarget(){
            const target = document.fullscreenElement;
            if (!target || document.hidden || !document.hasFocus()) return null;
            const playing = v => !v.paused && !v.ended && v.readyState >= 2 && v.videoWidth > 0;
            if (target instanceof HTMLVideoElement) return playing(target) ? target : null;
            for (const video of target.querySelectorAll('video'))
              if (playing(video) && video.clientWidth > 0 && video.clientHeight > 0) return target;
            return null;
          }

          function restore(){
            if (timer) clearTimeout(timer);
            timer = 0;
            if (hidden) hidden.removeAttribute(marker);
            hidden = null;
          }

          function activity(){
            restore();
            if (!playingTarget()) return;
            timer = setTimeout(() => {
              timer = 0;
              const target = playingTarget();
              if (!target || !ensureStyles()) return;
              target.setAttribute(marker, '');
              hidden = target;
            }, idleMs);
          }

          document.addEventListener('fullscreenchange', activity, true);
          for (const type of ['playing','pause','ended','emptied','waiting'])
            document.addEventListener(type, activity, true);
          for (const type of ['pointermove','pointerdown','click','wheel','keydown'])
            document.addEventListener(type, activity, {capture:true, passive:true});
          document.addEventListener('visibilitychange', activity);
          window.addEventListener('focus', activity);
          window.addEventListener('blur', restore);
          window.addEventListener('pagehide', restore);
        })();
        """;
}
