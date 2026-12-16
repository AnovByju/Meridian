# Meridian

**A Safari-inspired browser built for Windows.**

Meridian recreates the parts of Safari you see and touch every day: a compact toolbar, a sidebar that keeps tabs within reach, a visual tab overview, and small pop-ups that let you stay on the page. The interface is built with **WinUI 3 and .NET 8**, and websites are rendered by **Microsoft Edge WebView2**. Meridian is an independent browser; it does not run Safari or use Apple's WebKit engine.

## How Meridian brings the Safari feel to Windows

| What inspired Meridian | How it works in Meridian |
| --- | --- |
| **A compact, page-first toolbar** | Rounded window controls, a combined address and search field, and compact tab styling leave more room for the page. The toolbar can pick up color from the current site. |
| **Frosted menus and pop-ups** | Right-click menus use neutral frosted glass in light and dark modes, with system colors in high-contrast mode. Downloads, History, and Manage Extensions open as compact pop-ups. |
| **A sidebar and visual tab overview** | Switch between tabs in the sidebar or open **All Tabs** to see a grid of previews. Click a preview or press Enter to switch to it. Ctrl-click and Shift-click let you select multiple tabs and close them together. |
| **Trackpad navigation** | Supported Windows Precision Touchpads can use pinch gestures for the tab overview and a two-finger horizontal swipe for Back and Forward. After a swipe is recognized, the live page eases into place. |
| **A personal Start Page** | Set a wallpaper and keep Favorites, Suggestions, and Recently Closed Tabs in view. Use **Edit** to set text shadow and background independently. Dismiss individual suggestions or recently closed entries from the Start Page without clearing browsing history. |

## Built for everyday Windows browsing

- **Smart address bar:** Search or enter a URL in the same field. Right-click a recent search and choose **Remove suggestion** to remove that entry. When a page is zoomed, **Reset to 100%** restores its default size.
- **Downloads:** Search recent files grouped by date and pause, resume, or cancel active transfers. A checkmark signals a completed transfer until you open Downloads. Drag a finished file into a compatible Windows app to copy it without moving the original. **Clear** hides finished entries, **Undo** restores the list, and neither deletes files. New files go to the normal Windows Downloads folder; older files stay where they were saved.
- **History and extensions:** Search browsing history in its own pop-up and manage installed extensions from **Manage Extensions**.
- **Private browsing:** Open a separate private window that uses DuckDuckGo by default.
- **Save Point:** Opt in under Privacy to recover supported form drafts. Password and payment fields are excluded, and Save Point is disabled in private windows.
- **Full-screen video:** In supported players, the pointer hides after a brief idle period and comes back when you move it, pause, or leave full screen.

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
