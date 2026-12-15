# M2 Results

- **PASS (all 24 checks, `--selftest` exit code 0)**:
  - M2: `TabStripHiddenWithOneTab`, `StartPageListsFavorites`, `LetterTileFallback`, `ThemeSwitch` (`dark=rgb(28, 28, 30)`, `light=rgb(245, 245, 247)`), `TabStripShownWithTwoTabs`.
  - M1a/M1b: `StartPageOnLaunch`, `SearchVsUrlDetection`, `NavigatePageA`, `Navigate`, `Back`, `Forward`, `OpenTab`, `ReorderTabs`, `PopupOpensNewTab`, `SuspendBackgroundTab`, `ResumeOnActivation`, `FindInPage` (count=3), `Downloads`, `History`, `Bookmarks`, `SessionRestore`, `GpuDecode1080p`, `CloseLastTabOpensStartPage`.
  - Regression: `tools/test-minimize.ps1` passed 5/5 cycles (`Alive=True Responding=True`).
- **Screenshots (`--screenshots`, `spec/shots/`)**: `start-light.png` (9819B), `start-dark.png` (8760B), `loaded-site.png` (9819B), `three-tabs.png` (12955B), `address-focused.png` (13202B) — all exist and non-empty.
- **Privacy Report**: Real WebView2 `CoreWebView2TrackingPreventionLevel.Balanced` enabled; displays honest `"Tracking prevention is on"` state without invented tracker counts.
- **Files changed**:
  - `Meridian.Shell/Engine/WebView2TabEngine.cs` (Balanced tracking prevention, `TrySuspendAsync` COMException retry)
  - `Meridian.Shell/LocalDataStore.cs` (seeded default favorites on first run)
  - `Meridian.Shell/MainWindow.xaml` & `MainWindow.xaml.cs` (Mica backdrop, unified Safari-style titlebar, domain-when-unfocused address bar, dynamic tab strip, light/dark Start Page with Favorites + Privacy Report)
  - `Meridian.Shell/App.xaml.cs`, `SelfTestRunner.cs`, `ScreenshotRunner.cs` (M2 selftest checks + `--screenshots` mode)
- **Unresolved**: None.
