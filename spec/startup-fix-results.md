# Startup Fix Results

## First Bad Commit
- `5dedb4f` (glass) introduced the startup crash (`0x80070490`).

## Root Cause (with Evidence)
- `%LOCALAPPDATA%\Meridian\logs\shell-20261212.log` recorded:
  `System.Runtime.InteropServices.COMException (0x80070490)` at `Windows.UI.ViewManagement.AccessibilitySettings.add_HighContrastChanged` inside `GlassSurface.Apply(Border, Boolean)` (`GlassSurface.cs:24`), called from `MainWindow..ctor()` (`MainWindow.xaml.cs:49`).
- Subscribing to `AccessibilitySettings.HighContrastChanged` fails with `E_NOTFOUND` (`0x80070490`) in unpackaged WinUI 3 desktop apps.

## Fix
- [GlassSurface.cs](file:///c:/379/theSafariProject/Meridian/Meridian.Shell/GlassSurface.cs): Guarded `Accessibility.HighContrastChanged` subscription and `Accessibility.HighContrast` read in `try/catch`, and wrapped `GlassSurface.Apply` with a `try/catch` fallback to plain Mica (`Background = null; Shadow = null`) + `Diagnostics.Log`.
- [WebView2TabEngine.cs](file:///c:/379/theSafariProject/Meridian/Meridian.Shell/Engine/WebView2TabEngine.cs): Wrapped `AreBrowserExtensionsEnabled = true` environment creation in `try/catch` with `Diagnostics.Log` fallback to extensions off.

## Verification
- `Meridian.Shell.exe --selftest`: exited `0`, all 24 checks in `selftest.txt` passed.
- `tools\test-minimize.ps1`: passed 5/5 cycles (`Alive=True Responding=True`).
- `Meridian.Shell.exe --screenshots`: exited `0`.
