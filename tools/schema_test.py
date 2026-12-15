"""Applies every migration to an in-memory SQLite DB and checks sync/FTS behavior.
Run:  python tools/schema_test.py"""
import glob, os, sqlite3, sys

root = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
db = sqlite3.connect(":memory:")
db.execute("PRAGMA foreign_keys=ON")
for f in sorted(glob.glob(os.path.join(root, "Meridian.Core", "Data", "Migrations", "*.sql"))):
    db.executescript(open(f, encoding="utf-8").read())

fails = 0
def check(ok, name):
    global fails
    print(("PASS  " if ok else "FAIL  ") + name)
    fails += 0 if ok else 1

UPSERT = ("INSERT INTO bookmarks(id,profile_id,parent_id,kind,title,url,hlc) VALUES(?,?,?,?,?,?,?) "
          "ON CONFLICT(id) DO UPDATE SET title=excluded.title,url=excluded.url,hlc=excluded.hlc,deleted=0 "
          "WHERE excluded.hlc > bookmarks.hlc")
H = lambda ms, c=0, n="A": f"{ms:015d}-{c:04X}-{n}"

db.execute(UPSERT, ("b1","p","","bookmark","Old","https://a",H(100)))
db.execute(UPSERT, ("b1","p","","bookmark","New","https://a",H(200)))
db.execute(UPSERT, ("b1","p","","bookmark","Stale","https://a",H(150,0,"B")))
check(db.execute("SELECT title FROM bookmarks WHERE id='b1'").fetchone()[0] == "New", "LWW: newer HLC wins, stale write ignored")
db.execute(UPSERT, ("b1","p","","bookmark","Tie","https://a",H(200,1,"A")))
check(db.execute("SELECT title FROM bookmarks WHERE id='b1'").fetchone()[0] == "Tie", "LWW: counter breaks same-ms tie")

db.execute("UPDATE bookmarks SET deleted=1, hlc=? WHERE id='b1'", (H(300),))
check(db.execute("SELECT COUNT(*) FROM bookmarks WHERE deleted=0").fetchone()[0] == 0, "Tombstone hides row")

db.execute("INSERT INTO history_pages(id,profile_id,url,origin,title,first_visit,last_visit,visit_count) VALUES(1,'p','https://ex.com/bread','https://ex.com','Sourdough basics',1,1,1)")
db.execute("INSERT INTO history_fts(rowid,title,url,body) VALUES(1,'Sourdough basics','https://ex.com/bread','Feeding your starter every twelve hours keeps yeast active')")
hit = db.execute("SELECT rowid FROM history_fts WHERE history_fts MATCH 'feed*' ").fetchall()
check(hit == [(1,)], "FTS5 prefix + porter stemming finds 'Feeding' via feed*")
db.execute("INSERT INTO history_visits(page_id,visited_at) VALUES(1,5)")
db.execute("DELETE FROM history_pages WHERE id=1")
check(db.execute("SELECT COUNT(*) FROM history_fts").fetchone()[0] == 0, "Deleting a page removes its FTS row (trigger)")
check(db.execute("SELECT COUNT(*) FROM history_visits").fetchone()[0] == 0, "Deleting a page cascades its visits")

try:
    db.execute("INSERT INTO mcp_grants(client_id,profile_id,capability,mode) VALUES('c','p','tabs.write','maybe')")
    check(False, "mcp_grants mode CHECK")
except sqlite3.IntegrityError:
    check(True, "mcp_grants rejects invalid mode")

tables = {r[0] for r in db.execute("SELECT name FROM sqlite_master WHERE type='table'")}
need = {"profiles","settings","tab_groups","tabs","bookmarks","reading_list","site_settings","distraction_rules",
        "history_pages","history_visits","downloads","tracker_stats","mcp_grants","mcp_audit","oplog","devices"}
check(need <= tables, "All expected tables exist")
print("ALL OK" if fails == 0 else f"{fails} FAILED")
sys.exit(fails)
