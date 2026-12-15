# Meridian

Meridian is a Windows browser built with WinUI 3, .NET 8, and WebView2.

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

## Milestones

- M0 through M1b: done.
- M2 Steps 0 through 2: done.
- `StartPageBackgroundFunction` remains failing: the checkbox toggles in JavaScript, but
  the host setting is not persisted.

KNOWN ISSUE: the app currently does not start after M2 Step 2; under investigation.
