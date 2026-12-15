# Design Tokens

Meridian's visual and motion tokens are derived from the Safari UI & settings specifications in `../spec/ui-spec.md` and `../spec/settings-spec.md`:

- **Window Chrome**: 12 px traffic-light circles, 8 px spacing, left-aligned (`MainWindow.TrafficLights.cs`).
- **Glass & Pills**: `CornerRadius="15"` toolbar pills, `CornerRadius="16"` tab strip capsule, `AcrylicBrush` with adaptive tint (`GlassSurface.cs`).
- **Typography**: `Inter` (`Meridian.Shell/Assets/Fonts/Inter_18pt-Regular.ttf`) with `Segoe UI Variable, Segoe UI` fallback (`App.xaml`).
- **Motion**: `Fast = 120ms`, `Normal = 200ms`, `Slow = 320ms` (`MotionTokens.cs`).
