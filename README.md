# Meridian

Meridian is a Windows browser built with WinUI 3, .NET 8, and WebView2.

## Everyday use

- **Downloads:** Click **Downloads** in the toolbar or sidebar to see recent downloads grouped by date or search by name. Transfers show progress and pause, resume, and cancel controls. A checkmark signals a completed transfer until you open Downloads. **Clear** hides finished entries without deleting saved files; **Undo** restores them. New files go into the normal Windows Downloads folder. Files downloaded by older Meridian versions stay where they were saved. Drag a completed row into a compatible app to copy the file without moving the original.
- **History and extensions:** History and Manage Extensions use compact pop-ups styled like Downloads. History can be searched, and extension controls remain in Manage Extensions.
- **Right-click menus:** Meridian uses light frosted glass in light mode and dark smoke in dark mode, with system colors in high-contrast mode.
- **All Tabs:** Click a tab preview or press Enter on a selected preview to switch to that tab with the same smooth fade as the toolbar and pinch gesture. Ctrl-click toggles individual tabs, Shift-click selects a range, and right-click offers **Close Selected Tabs**.
- **Full-screen video:** In supported full-screen video players, Meridian hides the pointer after a brief idle period. Move the pointer, pause playback, or exit full screen to bring it back. This does not change Windows cursor settings.
- **Page zoom:** When a page is zoomed, click **Reset to 100%** in the address bar to return to its default size.

## Build

Requires the .NET 8 SDK, Windows App SDK 1.6, and WebView2 Evergreen Runtime.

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

In the address bar, right-click a recent search and choose **Remove suggestion** to remove that one search from the local suggestion list.
