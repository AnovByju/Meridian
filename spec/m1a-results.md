# M1a Results

- **PASS**: `StartPageOnLaunch` (Start Page), `SearchVsUrlDetection` (`example.com` vs Google search), `Back` (Page A), `OpenTab`, `ReorderTabs`, `PopupOpensNewTab`, `SuspendBackgroundTab`, `CloseLastTabOpensStartPage`.
- **PASS**: `tools/test-minimize.ps1` (5/5 cycles `Alive=True Responding=True`).
- **FAIL**: `Navigate`, `Forward`, `ResumeOnActivation` (saw `YouTube` title on first run; `NavigateAndWaitAsync` timed out on `LoadCompleted` on second run).
- **Memory**: `1_tab=480.4MB`, `10_tabs=1171.5MB`, `delta_per_tab=76.8MB` (process + `msedgewebview2` private bytes).
- **Files changed**:
  - `Meridian.Core/Engine/AddressBarParser.cs` (URL vs search query parser)
  - `Meridian.Core/Engine/IBrowserTabEngine.cs` (added `TrySuspendAsync`)
  - `Meridian.Shell/Engine/WebView2TabEngine.cs` (shared `CoreWebView2Environment`, `FaviconChanged`, `TrySuspendAsync`)
  - `Meridian.Shell/MainWindow.xaml` & `MainWindow.xaml.cs` (dynamic tabs, address bar, nav buttons, shortcuts, 5-min idle suspend, minimize fix)
  - `Meridian.Shell/App.xaml.cs` & `SelfTestRunner.cs` (`--selftest` runner)
- **Unresolved**: `SelfTestRunner.NavigateAndWaitAsync` timed out waiting for `LoadCompleted` on `data:text/html` navigation after 2 attempts.
