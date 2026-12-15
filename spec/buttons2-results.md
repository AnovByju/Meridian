# Toolbar Functions (Buttons 2) Results

- **Build**: `dotnet build Meridian.Shell.csproj -c Debug -p:Platform=x64 --no-restore` — **0 warnings, 0 errors**.
- **Selftest (`--selftest`)**: **PASS** (exit code 0), including `TabOverviewPreview`, `FavoritesAddRemove`, `HistoryClearByRange`, `DownloadsEmptyState`.
- **Screenshots (`--screenshots`)**: **PASS** (exit code 0), saved to `spec/shots/`.
- **Tab Overview**: Full-window `TabOverviewOverlay` `GridView` with live `CapturePreviewAsync` thumbnails, `TabOverviewSearchBox` filtering, per-tile mute & close buttons, click-to-switch, and `Escape`/`Enter` keyboard navigation.
- **Favorites**: Start Page grid with letter-tile fallback, `FavoritesBar` toggle, `Bookmarks` add/remove, and `Customize` persistence.
- **History**: Searchable `HistoryFlyout` + `ClearHistory(TimeSpan?)` by time range in `LocalDataStore`; no invented data.
- **Downloads**: `DownloadsButton` auto-hides when empty, shows `DownloadsProgressRing` while downloading, and provides `Open`, `Reveal`, `Cancel`, and `Clear`.
- **Extensions**: Puzzle button (`ExtensionsButton`) with `ExtensionsFlyout` listing extensions, enable/disable toggles, `Manage...`, and inline `ExtensionPopupWebView`.
