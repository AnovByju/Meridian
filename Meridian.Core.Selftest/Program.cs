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

// Ordinary extension packaging and the configured input size ceiling.
var packageScratch = Directory.CreateTempSubdirectory("Meridian-ExtensionCheck-");
try
{
    var packagePath = Path.Combine(packageScratch.FullName, "safe.zip");
    using (var archive = System.IO.Compression.ZipFile.Open(packagePath, System.IO.Compression.ZipArchiveMode.Create))
    using (var entry = new StreamWriter(archive.CreateEntry("manifest.json").Open()))
        entry.Write("""{"manifest_version":3,"name":"Safe","version":"1.0"}""");
    var installRoot = Path.Combine(packageScratch.FullName, "installed");
    var unpacked = Meridian.Core.Extensions.ExtensionUnpacker.UnpackPackage(packagePath, installRoot);
    Check(File.Exists(Path.Combine(unpacked, "manifest.json")), "Extension unpacker accepts ordinary ZIP");
    using (var oversized = File.OpenWrite(Path.Combine(packageScratch.FullName, "over-cap.zip")))
        oversized.SetLength(64L * 1024 * 1024 + 1);
    bool capped = false;
    try { Meridian.Core.Extensions.ExtensionUnpacker.UnpackPackage(Path.Combine(packageScratch.FullName, "over-cap.zip"), installRoot); }
    catch (InvalidDataException e) { capped = e.Message.Contains("64 MB", StringComparison.Ordinal); }
    Check(capped && Directory.GetDirectories(installRoot).Length == 1, "Extension unpacker enforces input size without modifying existing extensions");
}
finally { packageScratch.Delete(recursive: true); }

// Smart address bar
Check(AddressBarParser.Resolve("camera review").Host == "www.google.com", "Address search remains Google by default");
Check(AddressBarParser.Resolve("camera review", "bing", null).Query == "?q=camera%20review", "Bing uses escaped typed query");
Check(AddressBarParser.Resolve("lens", "duckduckgo", null).Host == "duckduckgo.com", "DuckDuckGo selection is recognized");
Check(AddressBarParser.Resolve("lens", "https://search.example.com/?q={0}").Host == "search.example.com", "Existing positional search template still works");
var custom = AddressBarParser.Resolve("a b&c#", "custom", "https://search.example.com/find?q={query}");
Check(custom.Host == "search.example.com" && custom.Query == "?q=a%20b%26c%23", "Custom template escapes typed query");
foreach (var unsafeTemplate in new[] { "javascript:{query}", "file:///{query}", "https://{query}.example.com/", "https://user@example.com/?q={query}", "https://example.com/?q={1}" })
    Check(AddressBarParser.Resolve("test", "custom", unsafeTemplate).Host == "www.google.com", $"Unsafe custom template falls back: {unsafeTemplate}");
Check(AddressBarParser.Resolve("youtube.com", "bing", null).Host == "youtube.com", "Direct domains bypass engine selection");
Check(AddressBarParser.Resolve("localhost:8080").AbsoluteUri == "https://localhost:8080/", "Localhost port gets a real HTTPS URI");
Check(AddressBarParser.TrySiteShortcut("yt camera review", out var site) && site.Host == "www.youtube.com" && site.Query == "?search_query=camera%20review", "YouTube shortcut encodes query");
Check(AddressBarParser.Resolve("wiki Alan Turing").Query == "?search=Alan%20Turing", "Wikipedia shortcut searches directly");
Check(AddressBarParser.Resolve("amazon").Host == "www.amazon.in" && !AddressBarParser.TrySiteShortcut("wiki.org", out _), "Amazon shortcut opens directly; domains are not aliases");

Check(AddressBarParser.TryCalculate("=2+2", out var result) && result == 4m, "Explicit local calculation accepts =");
Check(AddressBarParser.TryCalculate("2 + 3 * (7 - 3)", out result) && result == 14m, "Calculator respects parentheses and precedence");
Check(AddressBarParser.TryCalculate("-2^2 + 2^3^2", out result) && result == 508m, "Calculator handles signed values and right-associative power");
Check(AddressBarParser.TryCalculate("3.75 % 2", out result) && result == 1.75m, "Calculator handles decimal remainder");
foreach (var invalid in new[] { "1.2", "1/0", "2^13", "2^(1/2)", "alert(1)", "(2+2", "1..2+1", new string('1', 129), new string('(', 18) + "2+2" + new string(')', 18) })
    Check(!AddressBarParser.TryCalculate(invalid, out _), "Calculator rejects unsafe, non-expression or out-of-range input");

// Verify the runtime native library, not just the resolved NuGet metadata.
var vaultFixture = Directory.CreateTempSubdirectory("Meridian-Vault-Selftest-");
try
{
    var dbPath = Path.Combine(vaultFixture.FullName, "vault.sqlite3");
    var filePath = Path.Combine(vaultFixture.FullName, "sample.txt");
    File.WriteAllText(filePath, "synthetic download");
    var catalog = new VaultDownloadCatalog(dbPath);
    var entry = catalog.Record(filePath, new Uri("https://example.test/"), DateTimeOffset.UtcNow);
    Check(new VaultDownloadCatalog(dbPath).ReadRecent().SequenceEqual(new[] { entry }), "Vault migrations and data round-trip with bundled SQLite");
    using var connection = new Microsoft.Data.Sqlite.SqliteConnection(new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder
    {
        DataSource = dbPath, Mode = Microsoft.Data.Sqlite.SqliteOpenMode.ReadOnly, Pooling = false
    }.ToString());
    connection.Open();
    using var query = connection.CreateCommand();
    query.CommandText = "SELECT sqlite_version()";
    var runtimeVersion = query.ExecuteScalar()?.ToString();
    Check(Version.TryParse(runtimeVersion, out var version) && version >= new Version(3, 53, 4),
        $"Native SQLite is at least 3.53.4 (actual: {runtimeVersion})");
}
catch (Exception ex) { Check(false, $"Vault native dependency check failed: {ex.GetType().Name}: {ex.Message}"); }
finally { vaultFixture.Delete(recursive: true); }

Console.WriteLine(fails == 0 ? "ALL OK" : $"{fails} FAILED");
return fails;
