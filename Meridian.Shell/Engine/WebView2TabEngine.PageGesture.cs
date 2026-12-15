using Microsoft.Web.WebView2.Core;

namespace Meridian.Shell.Engine;

internal enum HistorySwipeRoute { Native, Meridian, Disabled }

public sealed partial class WebView2TabEngine
{
    private readonly string _pageGestureToken = Guid.NewGuid().ToString("N");
    private bool _pageGestureInstalled;

    internal event EventHandler<bool>? PagePinchGesture;
    internal event EventHandler? PagePrimaryClicked;

    private HistorySwipeRoute _historySwipeRoute;
    internal HistorySwipeRoute InitialHistorySwipeRoute { get; set; }
    private bool _customHistorySwipeApplied;
    private bool _pendingCustomHistorySwipe;
    private ulong _pendingHistoryNavigationId;
    internal long CustomHistoryDocument { get; private set; }
    internal bool CustomHistorySwipeReady => _historySwipeRoute == HistorySwipeRoute.Meridian && _customHistorySwipeApplied;

    // The Microsoft WebView setting takes effect on the next page navigation.
    // Only opt into the custom path once the current document has applied the
    // change. This prevents two history steps if native overscroll also fires.
    internal void SetHistorySwipeRoute(HistorySwipeRoute route)
    {
        if (_core is null || route == _historySwipeRoute) return;
        try
        {
            _core.Settings.IsSwipeNavigationEnabled = route == HistorySwipeRoute.Native;
            _historySwipeRoute = route;
            _customHistorySwipeApplied = false;
        }
        catch (Exception ex)
        {
            _historySwipeRoute = HistorySwipeRoute.Native;
            _customHistorySwipeApplied = false;
            Diagnostics.Log("INFO", $"Native history swipe setting unavailable: {ex.GetType().Name}");
        }
    }

    private void InstallHistorySwipeRoute(CoreWebView2 core)
    {
        SetHistorySwipeRoute(InitialHistorySwipeRoute);
        core.NavigationStarting += (_, e) =>
        {
            _pendingHistoryNavigationId = e.NavigationId;
            _pendingCustomHistorySwipe = _historySwipeRoute == HistorySwipeRoute.Meridian;
            _customHistorySwipeApplied = false;
            ++CustomHistoryDocument;
        };
        core.NavigationCompleted += (_, e) =>
        {
            if (e.NavigationId == _pendingHistoryNavigationId)
                _customHistorySwipeApplied = e.IsSuccess && _pendingCustomHistorySwipe;
        };
        core.HistoryChanged += (_, _) => ++CustomHistoryDocument;
    }

    private async Task InstallPageGestureRouteAsync(CoreWebView2 core)
    {
        InstallHistorySwipeRoute(core);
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
              window.addEventListener("click", e => {
                if (e.isTrusted && e.button === 0 && e.detail > 0)
                  send(token + ":click");
              }, { capture: true, passive: true });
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
