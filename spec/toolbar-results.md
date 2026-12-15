# Toolbar Polish Results

- **PASS**: `--selftest` exited 0 (all 24 checks passed).
- **PASS**: `tools/test-minimize.ps1` passed 5/5 cycles (`Alive=True Responding=True`).
- **PASS**: `--screenshots` saved 5 non-empty PNGs to `spec/shots/` (`start-light.png`, `start-dark.png`, `loaded-site.png`, `three-tabs.png`, `address-focused.png`).
- **Ctrl+T hint glitch**: Not reproducible in headless mode; removed manual `(Ctrl+T)` tooltip text from `NewTabButton` while keeping `Ctrl+T` accelerator on `RootGrid`.
- **Address field**: Moved `ReloadStopButton` inside the right edge of `AddressFieldBorder`; added `CopyUrlButton` and `ShareButton` inside the field (visible on hover/focus); removed them from outside the field; added `AddressLoadProgress` fill inside the field.
- **Font**: Added `THIRD-PARTY.md` for Inter (OFL-1.1); `Inter-Regular.ttf` download was blocked by sandbox network restriction, so `Segoe UI Variable` is used as the active fallback.
- **Files changed**: `Meridian.Shell/MainWindow.xaml`, `Meridian.Shell/MainWindow.xaml.cs`, `THIRD-PARTY.md`, `spec/shots/*.png`, `spec/toolbar-results.md`.
