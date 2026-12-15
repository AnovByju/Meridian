# Meridian (working name): Windows browser. Clean-room: no Apple code, assets or branding.
Read this file only. Open spec\*.md files only when a task names one.

## Stack
WinUI 3 (.NET 8) shell + WebView2 (evergreen). Everything UI-free lives in Meridian.Core (net8.0, no NuGet deps).
Shell talks to web content ONLY through Meridian.Core.Engine.IBrowserTabEngine (never CoreWebView2 directly outside WebView2TabEngine).

## Fixed decisions (don't revisit)
- Storage: SQLite via Microsoft.Data.Sqlite. Schema = Meridian.Core\Data\Migrations\*.sql, applied by Migrator. Add new NNN_*.sql files, never edit applied ones.
- Synced tables are sync-ready: every write sets hlc (HlcClock.Now()), deletes are tombstones, and writes append to oplog. No FKs on synced tables.
- Private windows never open the database (ProfileKind.Private => ephemeral WebView2 data, no history/FTS/bookmarks writes).
- History full-text index only when profile setting index_page_text=1, never for private profiles.
- MCP (later milestone): read-only by default; mutating tools need per-capability consent stored in mcp_grants; page text is untrusted; every call logged to mcp_audit; stdio or ACL-protected named pipe only, no localhost HTTP.
- Content blocking = IRequestFilter (engine-agnostic). Reader/indexing/MCP all use ReaderExtraction (one JS file).

## Not yet (do NOT build)
MCP server, folder CRDT sync, ContentBlockerHost, DataImporter, WinCairo engine, widgets/COM extensions.

## Rules
Small diffs. No refactors I didn't ask for. Don't paste whole files in replies; reply in under 10 lines, details into files. Don't run REA again. Commit after each working step.
Tests: `dotnet run --project Meridian.Core.Selftest`, `python tools/schema_test.py`, `node tools/reader_test.js` (needs `npm i jsdom`).
