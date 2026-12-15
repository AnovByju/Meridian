# Glass & Window Buttons Results

## Goal 1: Reusable Glass Material
- Wrote `spec\glass-findings.md` from `spec\ui-spec.md` and `realPkg\System\...\*.nib` (`NSVisualEffectView`, `WindowBackdropVisualEffectView`, `NSGlassEffectView`, `cornerRadius` tokens).
- Implemented `Meridian.Shell\GlassSurface.cs` and applied it to `ToolbarGlassSurface` in `MainWindow.xaml` / `MainWindow.xaml.cs`.
- Layers `AcrylicBrush` (blur, tint, luminosity/saturation) over `MicaBackdrop`, with 1px edge highlight, `ThemeShadow`, Light/Dark theme tracking, and High Contrast fallback.
- Could not match: exact macOS `NSGlassEffectView` numeric `cornerRadius`/`blurRadius` constants (compiled binary `NIBArchive`s).

## Goal 2: Window Buttons
- Kept native Windows 11 caption buttons (no regression).
- Why: Replacing native caption buttons with custom XAML traffic lights cannot simultaneously preserve the Windows 11 Snap Layouts flyout (`HTMAXBUTTON` / `NonClientRegionKind.Maximize` intercepts hover/click from XAML `PointerEntered` and keyboard/UIA).

## Verification
- `dotnet build Meridian.Shell -c Debug --no-restore`: **PASS** (0 warnings, 0 errors).
- `dotnet run --project Meridian.Core.Selftest --no-restore`: **PASS** (12/12 `ALL OK`).
- `tools/test-minimize.ps1`: **FAIL** (`STARTUP_FAILED HasExited=True ExitCode=0x80070490` in this environment).
- Screenshots (`spec\shots\`): not captured due to `0x80070490` startup failure.
