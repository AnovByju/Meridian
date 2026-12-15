# M1b Results

- **PASS (all 19 checks, `--selftest` exit code 0)**:
  - M1a: `StartPageOnLaunch`, `SearchVsUrlDetection`, `NavigatePageA`, `Navigate`, `Back`, `Forward`, `OpenTab`, `ReorderTabs`, `PopupOpensNewTab`, `SuspendBackgroundTab`, `ResumeOnActivation`, `CloseLastTabOpensStartPage`.
  - M1b: `FindInPage` (count=3), `Downloads` (`meridian-test.txt`), `History`, `Bookmarks`, `SessionRestore`, `GpuDecode1080p`.
  - Regression: `tools/test-minimize.ps1` passed 5/5 cycles (`Alive=True Responding=True`).
- **Memory**: `1_tab=476.0MB`, `10_tabs=691.7MB`, `10_tabs_9bg_low=690.7MB` (with `MemoryUsageTargetLevel.Low` + `TrySuspendAsync` on 9 background tabs).
- **GPU Decode (1080p H.264)**: `supported=true, smooth=true, powerEfficient=true` (hardware decode active).
- **Files changed**:
  - `Meridian.Core/Engine/IBrowserTabEngine.cs` (`SetBackgroundMemoryMode`)
  - `Meridian.Shell/Engine/WebView2TabEngine.cs` (`MemoryUsageTargetLevel.Low`/`Normal`)
  - `Meridian.Shell/LocalDataStore.cs` (History, Bookmarks, Downloads, Session persistence)
  - `Meridian.Shell/MainWindow.xaml` & `MainWindow.xaml.cs` (Find bar, Downloads popup, History view + `AutoSuggestBox` suggestions, Favorites bar, Session restore)
  - `Meridian.Shell/SelfTestRunner.cs` (loopback HTTP server + M1a/M1b/GPU/memory checks)
- **Unresolved**: 6-minute wall-clock idle wait was not slept in `--selftest`; `SetBackgroundMemoryMode(true)` + `TrySuspendAsync()` was tested directly.
