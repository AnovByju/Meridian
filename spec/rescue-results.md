# Startup Rescue & Ctrl+D Fix Results

- **Root Cause (`%LOCALAPPDATA%\Meridian\logs\shell-20261212.log`)**:
  `System.UriFormatException: Invalid URI: The Uri string is too long.` in `MainWindow.get_StartPageUri()` (`MainWindow.xaml.cs:42`) when `data:text/html,...` exceeded `.NET` `System.Uri`'s 65KB limit after bookmarks/history/favicons grew.
- **Fix**: `StartPageUri` now writes `startpage.html` to `Store.RootDir` and returns a `file:///` URI (`IsStartPageUri` helper).
- **Fault-Tolerant Data Loading**: `LocalDataStore.LoadJsonOrQuarantine` renames corrupt files to `<name>.bad-<timestamp>`, loads defaults, and surfaces `StartupWarningBar` (`InfoBar`).
- **Ctrl+D Edge Cases**: `ToggleBookmarkForUri` rejects `StartPageUri` and non-`http`/`https` URLs, normalizes empty/null/long (>200) titles, toggles off duplicates, and updates `BookmarkIcon` (`\uE735`/`\uE734`).
- **Global Safety Net & Safe Mode**: `App.UnhandledException` logs full detail and shows a recovery dialog (`Restart` / `Restart in Safe Mode`); `--safe-mode` runs in-memory defaults without touching user data.
- **Share Button Removed**: Removed `ShareButton` from `MainWindow.xaml` and `OnShareClick` from `MainWindow.xaml.cs`.
- **Single-Instance Focus**: `OnAppInstanceActivated` calls `ShowWindow(..., 9)` + `SetForegroundWindow` + `Activate()`.
- **Verification**: `Meridian.Shell.exe --selftest` **PASS** (exit 0, including `CorruptStoreQuarantine`, `CtrlDEdgeCases`, `SafeModeStore`); `tools\test-minimize.ps1` **PASS 5/5** (`Alive=True Responding=True`).
