# Extensions

Meridian supports unpacked WebExtensions via `Meridian.Shell/MainWindow.Extensions.cs` and `Meridian.Core/`.

- **Toolbar UI**: `ExtensionsButton` and `ExtensionsFlyout` in `Meridian.Shell/MainWindow.xaml`.
- **Popup Host**: `ExtensionPopupWebView` renders extension popups inside the flyout.
- **Supported vs. Unsupported APIs (WebView2)**:
  - Supported: `content_scripts`, `declarativeNetRequest`, `storage`, `runtime`, `action` (popup), `scripting`.
  - Unsupported / restricted: `chrome.bookmarks`, `chrome.history`, `chrome.tabs.captureVisibleTab`, `chrome.windows` (warned in permission prompt).
- **Test Extensions**:
  - `tools/testext/` — content script extension.
  - `tools/testext_dnr/` — service worker + `declarativeNetRequest` rule blocking `/blocked.txt`.
