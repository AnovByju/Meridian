# Logo Integration Results

- Added `ApplicationIcon` and copied `Meridian.ico` plus `logo-1024.png` to output.
- Set product name to Meridian, description to Meridian browser, and version 1.0.0.
- Applied `Meridian.ico` to runtime windows and set explicit AUMID `Meridian.Browser`.
- Added the mark to the title bar and About pane.
- Added a small tasteful mark to Start Page in light and dark themes.
- Added `logo-1024.png` as the favicon for Meridian's own Start Page tab.
- Documented the logo as an original project mark in `THIRD-PARTY.md`.
- `Meridian.Shell.exe --selftest`: PASS (exit 0).
- `test-minimize.ps1 -Cycles 5`: 5/5 alive/responding.
- Screenshots verified: title bar, Start Page, About pane, and Meridian-page tab.
