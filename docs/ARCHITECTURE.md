# Meridian Architecture

Meridian separates UI-free browser logic (`Meridian.Core`) from the WinUI 3 desktop shell (`Meridian.Shell`).

```mermaid
flowchart LR
    Shell["Meridian.Shell (WinUI 3)"] -->|"IBrowserTabEngine"| Engine["WebView2TabEngine"]
    Shell --> Store["LocalDataStore (SQLite/Settings)"]
    Shell --> Motion["MotionTokens (Composition)"]
    Engine --> Core["Meridian.Core (net8.0)"]
    Core --> Migrations["Data/Migrations/*.sql"]
```

## Key Components
- `Meridian.Shell/MainWindow.xaml.cs`: Tab lifecycle, address bar, Start Page HTML generation, and shortcuts.
- `Meridian.Shell/MainWindow.TrafficLights.cs`: Left-aligned traffic lights, full-screen presenter, and `OverlappedPresenter.SetBorderAndTitleBar`.
- `Meridian.Shell/SettingsWindow.xaml.cs`: 9-pane Settings window with live apply.
- `Meridian.Shell/StartPageManager.cs`: Section order/toggles and custom background image scaling/thumbnails.
- `Meridian.Shell/GlassSurface.cs`: Acrylic glass tinting and High Contrast fallback.
- `Meridian.Shell/MotionTokens.cs`: Render-thread Composition animations.
