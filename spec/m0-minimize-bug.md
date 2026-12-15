# M0 Minimize/Restore Bug

- **Exception before fix**: Process crashed on Cycle 1 restore (`Alive=False`, `Responding=False`); diagnostics logged `LeftInset=0 RightInset=-14` right before exit, causing `new GridLength(-14)` to throw `ArgumentException`.
- **Root cause**: `AppWindow.TitleBar.RightInset` reported `-14` during minimize/restore transitions, and `UpdateTitleBarInsets()` passed the negative value directly to `new GridLength(...)`.
- **Files changed**:
  - `tools/test-minimize.ps1` (new 5-cycle Win32 minimize/restore harness, plain and `-StartMaximized`)
  - `Meridian.Shell/Diagnostics.cs` (new logger to `%LOCALAPPDATA%\Meridian\logs\shell-YYYYMMDD.log`)
  - `Meridian.Shell/App.xaml.cs` (hooked `AppDomain`, `TaskScheduler`, and `Application` unhandled exceptions)
  - `Meridian.Shell/Engine/WebView2TabEngine.cs` (hooked `_core.ProcessFailed`)
  - `Meridian.Shell/MainWindow.xaml.cs` (skip `UpdateTitleBarInsets()` while minimized and clamp `LeftInset`/`RightInset` with `Math.Max(0, ...)`, plus layout/DPI logging)
- **Test results before fix**:
  - Plain (`StartMaximized=False`): Failed on Cycle 1 (`Alive=False Responding=False`).
  - Maximized (`StartMaximized=True`): Failed on Cycle 1 (`Alive=False Responding=False`).
- **Test results after fix**:
  - Plain (`StartMaximized=False`): Passed all 5 cycles (`Alive=True Responding=True`).
  - Maximized (`StartMaximized=True`): Passed all 5 cycles (`Alive=True Responding=True`).
- **Unresolved**: None.
