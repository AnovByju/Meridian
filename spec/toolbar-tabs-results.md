# Toolbar, Tabs & Start Page Customize Results

- **Build**: `dotnet build Meridian.Shell.csproj -c Debug -p:Platform=x64 --no-restore` — **0 warnings, 0 errors**.
- **Selftest (`--selftest`)**: **PASS** (exit code 0), including new checks: `PinPersistence`, `ReopenClosedTab`, `CtrlTabOrder`, `CloseNeighborSelection`, `CustomizePersistence`.
- **Screenshots (`--screenshots`)**: **PASS** (exit code 0), saved to `spec/shots/`.
- **`tools/test-minimize.ps1`**: `STARTUP_FAILED ExitCode=0x80070490` (WinUI unpackaged launch in headless sandbox).
- **Toolbar**: Removed Share from address field (Copy URL and Reload/Stop remain); added `ShareButton` in toolbar right group using Windows `DataTransferManagerInterop` share sheet; matched Safari default order (`Sidebar`, `Back`, `Forward`, `Privacy`, `UnifiedField`, `Share`, `NewTab`, `TabOverview`, ...) and `design-tokens.md` radii (`6px` buttons, `8px` address/tabs).
- **Tabs**: Equal-width shrinking tabs, hover close button, icon-only pinned tabs on left, drag-reorder keeping pinned left, middle-click & `Ctrl+W` close with neighbor selection, `Ctrl+Shift+T` reopen, `Ctrl+Tab`/`Ctrl+Shift+Tab` cycle, audio/mute indicator, links open next to source tab (`Ctrl+T` at end), and context menu (`Duplicate`, `Pin`, `Mute`, `Close Other Tabs`, `Move to New Window`).
- **Start Page Customize**: Bottom-right `Customize` button + flyout persisting `Favorites`, `Frequently Visited`, `Privacy Report`, `Reading List`, and `Background Image` (`None`, `Slate`, `Mist`, `Dusk`, `Forest`) in `settings.json`. Omitted `Siri Suggestions`, `Shared with You`, and `iCloud Tabs` (require Apple Siri/Spotlight, Messages/SocialLayer, and CloudKit). Privacy Report shows real state only.
