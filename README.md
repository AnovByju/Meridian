# Meridian

**The feel of Safari, built for Windows.**

Meridian brings the things that make Safari feel at home on a Mac to a Windows browser: traffic-light window controls, a compact toolbar, frosted menus, and a page that stays center stage. The toolbar can pick up color from the site you are on, so the window feels like part of the page.

## What makes it feel like Safari

- **A toolbar that stays out of the way.** Rounded controls and a single field for search and addresses give the page more room.
- **Glass where it counts.** Frosted right-click menus and compact pop-ups for Downloads, History, and Extensions keep you in the current tab, with distinct light and dark finishes.
- **Tabs you can recognize at a glance.** Keep them in the sidebar or see the pages themselves in a grid of previews. On supported Windows Precision Touchpads, pinch for the overview or swipe with two fingers to go back or forward.
- **A Start Page that feels like yours.** Put your wallpaper behind your Favorites, Suggestions, and Recently Closed Tabs, and choose how the labels sit over the image.

## Familiar feel, native Windows features

Downloads land in your Windows Downloads folder. A finished file can be dragged straight into a compatible editor or upload field without moving the original. Private windows default to DuckDuckGo, and optional Save Point can recover supported form drafts without saving password or payment fields.

Meridian is an independent project. Its interface is built in **WinUI 3 and .NET 8**, and pages run on **Microsoft Edge WebView2**, not Apple's WebKit.

## Download Meridian

Get the [Windows x64 EXE from GitHub Releases](https://github.com/AnovByju/Meridian/releases/latest). Run it to extract the browser, then open `Meridian.Shell.exe` in the extracted `Meridian` folder. Keep its files together.

The download is an unsigned, self-extracting package. It requires the [.NET 8 x64 runtime](https://dotnet.microsoft.com/download/dotnet/8.0), the [Windows App Runtime 1.6 x64](https://learn.microsoft.com/windows/apps/windows-app-sdk/downloads-archive), and [WebView2 Evergreen Runtime](https://developer.microsoft.com/microsoft-edge/webview2/).

## About

Made by [Anov Byju](https://github.com/AnovByju). You can also open that profile from **Settings → About** in Meridian.


## Build on Windows

Requires the .NET 8 SDK, Windows App SDK 1.6, and WebView2 Evergreen Runtime. The desktop app targets Windows x64.

```powershell
dotnet build Meridian.sln
```

## Tests

```powershell
dotnet run --project Meridian.Core.Selftest
python tools/schema_test.py
node tools/reader_test.js
```

The reader test requires `jsdom` (`npm i jsdom`).

See [Architecture](docs/ARCHITECTURE.md), [Keyboard shortcuts](docs/KEYBOARD.md), and [Extensions](docs/EXTENSIONS.md) for more detail.
