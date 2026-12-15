# Traffic Light Caption Buttons Results

## Implementation
- **Native hit-testing preserved**: Kept `ExtendsContentIntoTitleBar = true` and `AppWindow.TitleBar` native caption buttons for Snap Layouts, minimize/restore, accessibility, and keyboard behavior.
- **Transparent native buttons**: Set `ButtonForegroundColor`, `ButtonBackgroundColor`, `ButtonHover*`, `ButtonPressed*`, and `ButtonInactive*` to `Colors.Transparent` in [MainWindow.TrafficLights.cs](file:///c:/379/theSafariProject/Meridian/Meridian.Shell/MainWindow.TrafficLights.cs).
- **Non-interactive XAML circles**: Added `TrafficLightsOverlay` (`IsHitTestVisible="False"`) in `Grid.Column="6"` (`RightPaddingColumn`) of [MainWindow.xaml](file:///c:/379/theSafariProject/Meridian/Meridian.Shell/MainWindow.xaml) with 12x12 circles: yellow minimize (`#FEBC2E`), green maximize/restore (`#28C840`), red close (`#FF5F57`), and inactive grey (`#8E8E93`).
- **Hover & state tracking**: Polls cursor position (`GetCursorPos` + `ScreenToClient`) every 50ms while active to show `−`, `+`, `×` glyphs over the `RightInset` strip; tracks `Activated` state, `RasterizationScale` / `RightInset`, and falls back to plain native buttons in High Contrast.

## Verification
- `Meridian.Shell.exe --selftest`: exited `0`.
- `tools\test-minimize.ps1`: passed `5/5` cycles (`Alive=True Responding=True`).
- `Meridian.Shell.exe --screenshots`: exited `0` (saved `start-light.png`, `start-dark.png`, `start-inactive.png`, `loaded-site.png`, `three-tabs.png`, `address-focused.png`).
