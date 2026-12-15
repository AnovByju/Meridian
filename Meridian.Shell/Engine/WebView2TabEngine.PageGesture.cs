using Microsoft.Web.WebView2.Core;

namespace Meridian.Shell.Engine;

public sealed partial class WebView2TabEngine
{
    private readonly string _pageGestureToken = Guid.NewGuid().ToString("N");
    private bool _pageGestureInstalled;

    internal event EventHandler<bool>? PagePinchGesture;
    internal event EventHandler? PagePrimaryClicked;

    private async Task InstallPageGestureRouteAsync(CoreWebView2 core)
    {
        // WebView2 can translate Precision Touchpad pinch to Ctrl-wheel
        // (browser zoom, not viewport pinch zoom). Track trusted Control
        // keystrokes separately, and intercept only the synthesized wheel form.
        var script = $$"""
            (() => {
              if (window !== window.top || !window.chrome?.webview) return;
              const token = "{{_pageGestureToken}}";
              const bridge = window.chrome.webview;
              const send = bridge.postMessage.bind(bridge);
              let enabled = {{(_pagePinchZoomEnabled ? "false" : "true")}};
              let left = false, right = false, settle = 0, amount = 0;
              bridge.addEventListener("message", e => {
                if (e.data === token + ":on") enabled = true;
                if (e.data === token + ":off") {
                  enabled = false;
                  clearTimeout(settle);
                  amount = 0;
                }
              });
              const updateControl = (e, down) => {
                if (!e.isTrusted) return;
                if (e.code === "ControlLeft") left = down;
                if (e.code === "ControlRight") right = down;
              };
              window.addEventListener("keydown", e => updateControl(e, true), true);
              window.addEventListener("keyup", e => updateControl(e, false), true);
              window.addEventListener("blur", () => { left = false; right = false; }, true);
              // Chromium can fire a trusted click after dragging to select text
              // when press and release hit the same element. Track the whole
              // primary-pointer path so a selection drag never dismisses chrome.
              let primaryPress = null, clickCandidate = null;
              const resetClick = () => { primaryPress = null; clickCandidate = null; };
              const observeTravel = e => {
                if (!primaryPress || e.pointerId !== primaryPress.id) return;
                const dx = e.clientX - primaryPress.x, dy = e.clientY - primaryPress.y;
                if (dx * dx + dy * dy > primaryPress.slop * primaryPress.slop)
                  primaryPress.dragged = true;
              };
              const passiveCapture = { capture: true, passive: true };
              window.addEventListener("pointerdown", e => {
                if (!e.isTrusted || !e.isPrimary) return;
                resetClick();
                if (e.button === 0) primaryPress = {
                  id: e.pointerId, x: e.clientX, y: e.clientY,
                  slop: e.pointerType === "touch" ? 12 : 5, dragged: false
                };
              }, passiveCapture);
              window.addEventListener("pointermove", e => {
                if (e.isTrusted) observeTravel(e);
              }, passiveCapture);
              window.addEventListener("pointerup", e => {
                if (!e.isTrusted || !primaryPress || e.pointerId !== primaryPress.id) return;
                observeTravel(e);
                clickCandidate = !primaryPress.dragged && e.button === 0 ? e.pointerId : null;
                primaryPress = null;
              }, passiveCapture);
              window.addEventListener("pointercancel", e => {
                if (e.isTrusted && e.isPrimary) resetClick();
              }, passiveCapture);
              window.addEventListener("dragstart", e => {
                if (e.isTrusted) resetClick();
              }, passiveCapture);
              window.addEventListener("blur", resetClick, passiveCapture);
              window.addEventListener("click", e => {
                if (!e.isTrusted || e.button !== 0 || e.detail <= 0) return;
                const candidate = clickCandidate;
                clickCandidate = null;
                if (candidate !== null && (typeof e.pointerId !== "number" || e.pointerId === candidate))
                  send(token + ":click");
              }, passiveCapture);
              window.addEventListener("wheel", e => {
                if (!enabled || !e.isTrusted || !e.ctrlKey || left || right) return;
                if (e.cancelable) e.preventDefault();
                e.stopImmediatePropagation();
                amount += e.deltaY;
                clearTimeout(settle);
                settle = setTimeout(() => {
                  const direction = amount;
                  amount = 0;
                  if (enabled && Math.abs(direction) >= 4)
                    send(token + (direction > 0 ? ":in" : ":out"));
                }, 95);
              }, { capture: true, passive: false });
            })();
            """;
        try
        {
            await core.AddScriptToExecuteOnDocumentCreatedAsync(script);
            _pageGestureInstalled = true;
            core.DOMContentLoaded += (_, _) =>
            {
                if (_pageGestureInstalled)
                    core.PostWebMessageAsString(_pageGestureToken + (_pagePinchZoomEnabled ? ":off" : ":on"));
            };
        }
        catch (Exception ex)
        {
            Diagnostics.Log("WARN", $"WebView2 pinch route unavailable: {ex.GetType().Name}");
        }
    }

    private bool TryReceivePagePinch(string message)
    {
        if (message == _pageGestureToken + ":click")
        {
            PagePrimaryClicked?.Invoke(this, EventArgs.Empty);
            return true;
        }
        if (message == _pageGestureToken + ":in" || message == _pageGestureToken + ":out")
        {
            if (!_pagePinchZoomEnabled)
                PagePinchGesture?.Invoke(this, message.EndsWith(":in", StringComparison.Ordinal));
            return true;
        }
        return false;
    }
}
