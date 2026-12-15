using Meridian.Core.Data;
using Meridian.Core.Engine;
using Meridian.Core.Sync;

int fails = 0;
void Check(bool ok, string name) { Console.WriteLine($"{(ok ? "PASS" : "FAIL")}  {name}"); if (!ok) fails++; }

// HLC
long t = 1_000;
var a = new HlcClock("nodeA", () => t);
var h1 = a.Now(); var h2 = a.Now();
Check(h2 > h1, "HLC strictly increases within same millisecond");
t = 500;
Check(a.Now() > h2, "HLC never goes backward if wall clock does");
var b = new HlcClock("nodeB", () => 1_000);
var remote = new Hlc(5_000, 7, "nodeB");
Check(a.Receive(remote) > remote, "Receive sorts after remote");
Check(Hlc.Parse(h1.ToString()) == h1, "HLC string round-trip");
Check(string.CompareOrdinal(new Hlc(9, 0xA, "x").ToString(), new Hlc(9, 0x9, "x").ToString()) > 0, "HLC string order matches value order");
try { a.Receive(new Hlc(10_000_000_000, 0, "z")); Check(false, "drift guard"); } catch (InvalidOperationException) { Check(true, "drift guard rejects far-future clock"); }
try { new HlcClock(""); Check(false, "empty node"); } catch (ArgumentException) { Check(true, "empty node id rejected"); }

// Sync policy
Check(!SyncPolicy.IsSynced("mcp_grants") && !SyncPolicy.IsSynced("history_pages") && SyncPolicy.IsSynced("bookmarks"), "SyncPolicy keeps history & MCP grants local");

// Migrations
var ms = Migrator.LoadEmbedded();
Check(ms.Count >= 1 && ms[0].Version == 1 && ms[0].Sql.Contains("CREATE TABLE bookmarks"), "Embedded migration 001 loads");

// Reader result parsing (script itself is tested in tools/)
var r = ReaderExtraction.ParseResult("\"{\\\"title\\\":\\\"T\\\",\\\"text\\\":\\\"hello world\\\",\\\"wordCount\\\":2,\\\"url\\\":\\\"https://x\\\",\\\"excerpt\\\":\\\"hello\\\"}\"");
Check(r is { Title: "T", WordCount: 2 }, "Reader JSON (double-encoded, as WebView2 returns) parses");
Check(ReaderExtraction.ParseResult("null") is null, "Reader null parses to null");

// Registry
var reg = new EngineRegistry();
try { reg.Get(); Check(false, "registry empty"); } catch (KeyNotFoundException) { Check(true, "empty registry throws"); }

// Extensions manifest & unpacker
var extManifest = Meridian.Core.Extensions.ExtensionManifestParser.ParseJson(
    "{\"manifest_version\":3,\"name\":\"Test\",\"version\":\"1.0\",\"host_permissions\":[\"<all_urls>\"],\"action\":{\"default_popup\":\"popup.html\"}}");
Check(extManifest.HasBroadHostAccess && extManifest.DefaultPopup == "popup.html", "Extension manifest parses broad host access and popup");

var safeManifest = Meridian.Core.Extensions.ExtensionManifestParser.ParseJson(
    "{\"manifest_version\":3,\"name\":\"Safe\",\"version\":\"1.0\",\"permissions\":[\"storage\"]}");
Check(!safeManifest.HasBroadHostAccess && safeManifest.Permissions.Count == 1, "Extension manifest parses non-broad permissions");

Console.WriteLine(fails == 0 ? "ALL OK" : $"{fails} FAILED");
return fails;
