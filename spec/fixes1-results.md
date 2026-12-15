# Fixes 1 Results

- **Build**: `dotnet build Meridian.Shell.csproj -c Debug -p:Platform=x64 --no-restore` — **0 warnings, 0 errors**.
- **Selftest (`--selftest`)**: **PASS** (exit code 0), including `SingleInstanceRedirect`, `TooltipClosesWhenPointerLeaves`, `TabWidthsAt3And30Tabs`, `FaviconCacheHitMiss`.
- **Screenshots (`--screenshots`)**: **PASS** (exit code 0), saved to `spec/shots/`.
- **1. Stuck `Ctrl+T` tooltip**: Set `KeyboardAcceleratorPlacementMode="Hidden"` on `RootGrid` and removed native `ToolTipService.ToolTip` from toolbar buttons (which WebView2's HWND child could trap). Replaced with `ToolbarTooltipPopup` closed on `PointerExited`, cursor-bounds polling (`_tooltipTimer`), window deactivation, `PreviewKeyDown`, and tab switch. (Defensive fix; WebView2 pointer-swallowing could not be triggered in headless mode.)
- **2. Customize double text**: Removed the duplicate `<button class='customize'>Customize</button>` from `BuildStartPageHtml()`; only XAML `StartPageCustomizeButton` renders.
- **3. Single instance**: Added `AppInstance.FindOrRegisterForKey("Meridian.Browser.Main")` in `App.xaml.cs` to redirect second launches and open passed URLs in the existing window.
- **4. Tabs**: Removed the `220px` cap in `UpdateTabWidths()` so unpinned tabs stretch equally across the full tab bar and shrink when crowded.
- **5. Address field**: Centered `AddressFieldBorder` (`Width="3*" MinWidth="420" MaxWidth="680"`) with `AddressSecurityIcon` lock glyph when unfocused on HTTPS.
- **6. Favorites**: Added disk favicon caching (`LocalDataStore.CacheFaviconAsync` / `GetCachedFaviconDataUri`) embedded into Start Page tiles with letter-tile fallback.
