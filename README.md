# Meridian

**The feel of Safari, built for Windows.**

YES THERE ARE BUGS, tell me maybe fix it, depending on modeeeee

Meridian is an independent Windows browser with a compact toolbar, frosted menus, and a visual tab overview. It keeps shortcuts, tabs, and saved pages close at hand without taking space away from the page.

[**Download for Windows (x64)**](https://github.com/AnovByju/Meridian/releases/latest) · [Release notes](https://github.com/AnovByju/Meridian/releases) · [Keyboard shortcuts](docs/KEYBOARD.md)

![Meridian Start Page with a pastel wallpaper, Favorites, and the vertical tab sidebar](docs/screenshots/start-page.png)

## Features

- **Smart address bar:** Search or navigate from one field, with suggestions from your search engine, bookmarks, and history.
- **Flexible tabs:** Use the horizontal tab strip or the vertical sidebar, hover over a tab to preview it, or open Tab Overview to search open tabs by title.
- **Personal Start Page:** Pick a wallpaper and choose which sections to show, including Favorites, Reading List, and Recently Closed Tabs.
- **Frosted glass:** Adjust the UI tint in **Settings → Appearance**. Downloads and other menus float above the current page.
- **Downloads at hand:** See file types and sizes, reveal files in Explorer, or drag completed downloads into compatible apps without moving the originals.

## Touchpad gestures

On a supported Windows Precision Touchpad:

| Gesture | Action |
| --- | --- |
| Pinch in | Open Tab Overview (All Tabs) |
| Pinch out in Tab Overview | Return to the active tab |
| Swipe right with two fingers on a page | Go back |
| Swipe left with two fingers on a page | Go forward |

Turn these gestures on or off in **Settings → Tabs → Trackpad gestures**. Use **Ctrl + scroll** to zoom the page.

## Screenshots

| Address suggestions | Tab Overview |
| --- | --- |
| ![Frosted address suggestions below the toolbar](docs/screenshots/address-suggestions.png) | ![Tab Overview with a Start Page preview and a new-tab tile](docs/screenshots/tab-overview.png) |

| Downloads | Start Page editor | Settings |
| --- | --- | --- |
| <img src="docs/screenshots/downloads.png" alt="Downloads popup with file type icons and reveal buttons" width="235"> | <img src="docs/screenshots/start-page-editor.png" alt="Start Page editor with section toggles and wallpaper choices" width="235"> | <img src="docs/screenshots/settings.png" alt="Meridian Settings window with the About pane selected" width="430"> |

*Personal browsing details and private repository content have been masked in the screenshots.*

## Install on Windows

1. Open the [latest GitHub release](https://github.com/AnovByju/Meridian/releases/latest) and download the x64 MSI under **Assets**.
2. Run the installer and launch **Meridian** from the Start menu.
3. To make it your default browser, open **Settings → General → Make Meridian default…** and select Meridian in Windows Settings.

**Requirements:** Windows 11 or Windows 10 version 2004 or later, on x64. If a runtime is missing, install [.NET 8 Runtime (x64)](https://dotnet.microsoft.com/download/dotnet/8.0), [Windows App Runtime 1.6 (x64)](https://learn.microsoft.com/windows/apps/windows-app-sdk/downloads-archive), or [WebView2 Evergreen Runtime](https://developer.microsoft.com/microsoft-edge/webview2/).

> The MSI is unsigned, so Windows may show an unknown-publisher warning. Only use an installer from a release you trust.

To uninstall, go to **Windows Settings → Apps → Installed apps → Meridian → Uninstall**. Uninstalling does not delete your downloads or browser profile.

## Build from source

On Windows with the .NET 8 SDK, run these commands from the repository root:

```powershell
dotnet build Meridian.sln -p:Platform=x64
dotnet run --project Meridian.Core.Selftest
```

To package a Windows installer, see [Build-MeridianInstaller.ps1](installer/Build-MeridianInstaller.ps1).

Meridian uses **WinUI 3** with the **Microsoft Edge WebView2** engine. It is not affiliated with Apple and does not use WebKit.

[Architecture](docs/ARCHITECTURE.md) · [Settings reference](docs/SETTINGS.md) · [Keyboard shortcuts](docs/KEYBOARD.md) · [Third-party notices](THIRD-PARTY.md)
