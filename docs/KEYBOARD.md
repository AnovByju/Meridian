# Keyboard Shortcuts

| Shortcut | Action | Handler |
| --- | --- | --- |
| `Ctrl+,` | Open Settings window | `Meridian.Shell/MainWindow.xaml.cs` (`OnRootGridPreviewKeyDown`) |
| `F11` | Toggle Full Screen | `Meridian.Shell/MainWindow.xaml.cs` (`ToggleFullScreen`) |
| `Esc` | Exit Full Screen | `Meridian.Shell/MainWindow.xaml.cs` (`ExitFullScreen`) |
| `Alt+Click` (Green button) | Maximize / Restore window | `Meridian.Shell/MainWindow.TrafficLights.cs` |
| `Ctrl+L` | Focus Address Bar | `Meridian.Shell/MainWindow.xaml.cs` |
| `Ctrl+T` | New Tab | `Meridian.Shell/MainWindow.xaml.cs` |
| `Ctrl+W` | Close Tab | `Meridian.Shell/MainWindow.xaml.cs` |
| `Ctrl+R` | Reload Page | `Meridian.Shell/MainWindow.xaml.cs` |
| `Ctrl+D` | Add Bookmark | `Meridian.Shell/MainWindow.xaml.cs` |
| `Ctrl+H` | History | `Meridian.Shell/MainWindow.xaml.cs` |
| `Alt+Left` / `Alt+Right` | Back / Forward | `Meridian.Shell/MainWindow.xaml.cs` |
| F8 | Toggle Tab Overview (Ctrl+Shift+Backslash also works on US layouts) | MainWindow.TabOverview.cs |
| Esc (in Tab Overview) | Return to the active tab | MainWindow.TabOverview.cs |

In Tab Overview, middle-click a tab preview to close that tab. Middle-click empty space or the plus tile to open a new tab.
