# Extensions Implementation Results

## What Was Built
- **Startup Environment**: Enabled `CoreWebView2EnvironmentOptions.AreBrowserExtensionsEnabled = true` in `WebView2EngineFactory.GetSharedEnvironmentAsync`.
- **Core (`Meridian.Core\Extensions\`)**:
  - `ExtensionManifestParser`: Validates `manifest.json` (`name`, `version`, `manifest_version` 2/3), extracts `permissions`, `host_permissions`, `default_popup`, and flags broad host access (`<all_urls>`, `*://*/*`, wildcard hosts).
  - `ExtensionUnpacker`: Unpacks `.zip` and `.crx` (CRX2/CRX3) into `%LOCALAPPDATA%\Meridian\extensions\<id>\` without modifying the installed folder.
  - `IExtensionService` + `WebView2ExtensionService`: Lists, installs, enables/disables, and removes extensions via `CoreWebView2Profile`.
- **UI (`MainWindow.xaml` / `MainWindow.Extensions.cs`)**:
  - Toolbar puzzle-piece button (`ExtensionsButton`) with `ExtensionsFlyout` listing installed extensions and a `Popup` button that hosts `chrome-extension://<id>/<default_popup>` in an inline `WebView2` (`ExtensionPopupWebView`).
  - `Manage...` dialog with enable/disable/remove, unpacked folder & `.zip`/`.crx` pickers, manifest/permission confirmation with broad-host warning, and explicit notice that Chrome Web Store installs are not supported.
- **Test Extension & Selftest**:
  - Added `tools\testext\` (MV3 content script marking `document.title` with `[EXT] ` + `popup.html`).
  - Added `ExtensionManifestParser` checks to `Meridian.Core.Selftest` (14/14 PASS) and extension install/effect/list/remove checks to `SelfTestRunner.cs`.
  - `Meridian.Shell` builds cleanly (0 warnings, 0 errors). `test-minimize.ps1` could not launch `Meridian.Shell.exe` in this environment (`0xC000027B` WinUI startup).
