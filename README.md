# Meridian

**The feel of Safari, built for Windows.**

Meridian brings Safari’s compact toolbar, traffic-light controls, frosted menus, and visual Tab Overview to Windows. The browser chrome can pick up the color of the page beneath it, so the toolbar feels like part of the site rather than a separate strip.

[**Get the Windows installer**](https://github.com/AnovByju/Meridian/releases/latest)

## Install on Windows

1. On the release page, open **Assets** and download `Meridian-Setup-1.0.1-x64-refresh.msi`.
2. Double-click the MSI, then open **Meridian** from the Windows Start menu. There is no ZIP to unpack and no folder of loose files to keep track of.
3. To remove Meridian, use **Settings → Apps → Installed apps → Meridian → Uninstall**. The installer does not include or remove your downloads or browser profile.

**Requirements:** Windows 10 version 2004 or later, or Windows 11, on x64. If these Microsoft components are missing, install the [.NET 8 x64 Runtime](https://dotnet.microsoft.com/download/dotnet/8.0), [Windows App Runtime 1.6 x64](https://learn.microsoft.com/windows/apps/windows-app-sdk/downloads-archive), and [WebView2 Evergreen Runtime](https://developer.microsoft.com/microsoft-edge/webview2/). The MSI is unsigned; Windows may show an unknown-publisher warning. Only download it from a release you trust.

## What makes it feel like Safari

- **One compact toolbar.** Search and addresses share one field, with rounded controls and a toolbar you can customize.
- **Glass that stays out of the way.** Downloads, History, Extensions, and right-click menus appear over the current page. Adjust the glass tint in Settings.
- **A visual way to switch tabs.** Use vertical tabs in the sidebar or open Tab Overview for a grid of previews. Supported Windows Precision Touchpads can pinch for the overview and swipe through page history.
- **A Start Page you can make your own.** Choose a wallpaper, organize Favorites, and decide how Suggestions and Recently Closed Tabs appear.

## Built for Windows

Meridian uses WinUI 3 and Microsoft Edge WebView2. It is an independent project inspired by Safari, not an Apple browser or a port of WebKit. Completed downloads stay in the Windows Downloads folder and can be dragged into compatible apps without moving the original.

Made by [Anov Byju](https://github.com/AnovByju). The same link is in **Settings → About**.

## Build and test

With the .NET 8 SDK on Windows:

```powershell
dotnet build Meridian.sln -p:Platform=x64
dotnet run --project Meridian.Core.Selftest
```

Use the [installer build script](installer/Build-MeridianInstaller.ps1) with PowerShell 7, WiX 5.0.2, and a clean WinUI application output. It selects runtime files and application assets only; it does not package the source tree, design references, test fixtures, or user data. See [Architecture](docs/ARCHITECTURE.md), [Keyboard shortcuts](docs/KEYBOARD.md), and [Third-party notices](THIRD-PARTY.md).
