# Meridian

Meridian is a Windows browser built with WinUI 3, .NET 8, and WebView2.

## Everyday use

- **Downloads:** Click **Downloads** in the toolbar to see recent downloads grouped by date or use search to find an entry. In-progress downloads show a blue progress bar and toolbar ring, received bytes, and pause, resume, and cancel controls. A checkmark signals a completed download until you open Downloads. Downloads and Findings use the bundled Meridian file icons. **Clear** hides completed entries without deleting files or canceling active downloads. **Undo** stays available until used and restores those entries. To open **Findings**, click **Downloads** in the sidebar, hold the toolbar Downloads button, or choose **Open Findings** from its right-click menu. The display name does not change existing file locations. The Finder-style Desk opens as a compact panel with Grid and List views, file-type filters, and folder shortcuts. Close it with the red button, Escape, or by clicking outside it. Right-click the empty Desk area or use its actions menu to create a folder, or press **Ctrl+Shift+N** while the Desk has focus. While Findings is open, the address bar searches your local files.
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

In **Findings**, right-click a file or folder for contextual actions such as Get Info, preview, copy, a ZIP archive, rename, local backup, and Windows shortcuts. Move and rename validate the target and keep the catalog in step; reviewing a batch prefix rename or moving a file out requires confirmation. Sharing uses the Windows picker, and editor shortcuts appear only for supported installed apps. Ordinary browser context menus keep browser actions.
