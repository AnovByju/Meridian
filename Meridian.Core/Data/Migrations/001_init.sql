-- Meridian schema v1. SQLite 3.35+ with FTS5.
-- Conventions:
--  * Times are INTEGER epoch milliseconds.
--  * SYNCED tables (see Sync/SyncPolicy.cs): id TEXT PK (ULID/UUID), hlc TEXT (last-writer HLC), deleted INTEGER (tombstone).
--    Row-level last-writer-wins: apply remote with  ON CONFLICT(id) DO UPDATE ... WHERE excluded.hlc > <table>.hlc
--    No FOREIGN KEYs on synced tables: remote ops can arrive out of order (a tab before its group).
--  * LOCAL-ONLY tables never leave the machine (history, downloads, MCP grants/audit).
--  * Private browsing never opens this database. Enforced by type: private profiles get no store.

CREATE TABLE devices (
  node_id TEXT PRIMARY KEY, name TEXT NOT NULL, last_seen_hlc TEXT
);

-- Append-only log of local mutations to synced tables; exported as immutable per-device segment files.
CREATE TABLE oplog (
  hlc TEXT PRIMARY KEY, node TEXT NOT NULL, tbl TEXT NOT NULL, row_id TEXT NOT NULL,
  op TEXT NOT NULL CHECK (op IN ('put','del')), payload TEXT,
  exported INTEGER NOT NULL DEFAULT 0
);
CREATE INDEX idx_oplog_unexported ON oplog(exported, hlc);

-- ===== Synced =====
CREATE TABLE profiles (
  id TEXT PRIMARY KEY, name TEXT NOT NULL, color TEXT, icon TEXT,
  created_at INTEGER NOT NULL, hlc TEXT NOT NULL, deleted INTEGER NOT NULL DEFAULT 0
);

-- profile_id '_global' = app-wide settings.
CREATE TABLE settings (
  profile_id TEXT NOT NULL, key TEXT NOT NULL, value TEXT, hlc TEXT NOT NULL,
  PRIMARY KEY (profile_id, key)
);

CREATE TABLE tab_groups (
  id TEXT PRIMARY KEY, profile_id TEXT NOT NULL, name TEXT NOT NULL, color TEXT,
  sort INTEGER NOT NULL DEFAULT 0, hlc TEXT NOT NULL, deleted INTEGER NOT NULL DEFAULT 0
);
CREATE INDEX idx_tab_groups_profile ON tab_groups(profile_id, deleted, sort);

-- Open tabs: session restore and "tabs on other devices".
CREATE TABLE tabs (
  id TEXT PRIMARY KEY, profile_id TEXT NOT NULL, node TEXT NOT NULL, group_id TEXT,
  url TEXT, title TEXT, pinned INTEGER NOT NULL DEFAULT 0, sort INTEGER NOT NULL DEFAULT 0,
  engine TEXT NOT NULL DEFAULT 'webview2', last_active INTEGER,
  hlc TEXT NOT NULL, deleted INTEGER NOT NULL DEFAULT 0
);
CREATE INDEX idx_tabs_profile ON tabs(profile_id, deleted, group_id, sort);

CREATE TABLE bookmarks (
  id TEXT PRIMARY KEY, profile_id TEXT NOT NULL, parent_id TEXT,
  kind TEXT NOT NULL CHECK (kind IN ('folder','bookmark')),
  title TEXT NOT NULL, url TEXT, sort INTEGER NOT NULL DEFAULT 0,
  hlc TEXT NOT NULL, deleted INTEGER NOT NULL DEFAULT 0
);
CREATE INDEX idx_bookmarks_parent ON bookmarks(profile_id, parent_id, deleted, sort);

CREATE TABLE reading_list (
  id TEXT PRIMARY KEY, profile_id TEXT NOT NULL, url TEXT NOT NULL, title TEXT,
  added_at INTEGER NOT NULL, read_at INTEGER, archive_path TEXT,
  hlc TEXT NOT NULL, deleted INTEGER NOT NULL DEFAULT 0
);
CREATE INDEX idx_reading_list ON reading_list(profile_id, deleted, added_at);

-- Per-site settings (zoom, reader auto-on, blocker on/off, permissions). origin like 'https://example.com'.
CREATE TABLE site_settings (
  profile_id TEXT NOT NULL, origin TEXT NOT NULL, key TEXT NOT NULL, value TEXT, hlc TEXT NOT NULL,
  PRIMARY KEY (profile_id, origin, key)
);

-- Distraction Control: persisted element-hide rules per origin.
CREATE TABLE distraction_rules (
  id TEXT PRIMARY KEY, profile_id TEXT NOT NULL, origin TEXT NOT NULL,
  selector TEXT NOT NULL, label TEXT, hlc TEXT NOT NULL, deleted INTEGER NOT NULL DEFAULT 0
);
CREATE INDEX idx_distraction_origin ON distraction_rules(profile_id, origin, deleted);

-- ===== Local only =====
CREATE TABLE history_pages (
  id INTEGER PRIMARY KEY, profile_id TEXT NOT NULL, url TEXT NOT NULL, origin TEXT NOT NULL,
  title TEXT, visit_count INTEGER NOT NULL DEFAULT 0, first_visit INTEGER NOT NULL, last_visit INTEGER NOT NULL,
  indexed_at INTEGER,
  UNIQUE (profile_id, url)
);
CREATE INDEX idx_history_last ON history_pages(profile_id, last_visit DESC);
CREATE INDEX idx_history_origin ON history_pages(profile_id, origin);

CREATE TABLE history_visits (
  id INTEGER PRIMARY KEY, page_id INTEGER NOT NULL REFERENCES history_pages(id) ON DELETE CASCADE,
  visited_at INTEGER NOT NULL, transition TEXT, duration_ms INTEGER
);
CREATE INDEX idx_visits_time ON history_visits(visited_at DESC);

-- Full-text index of pages you've visited. rowid = history_pages.id. Body is reader text (app truncates).
-- Written only when the profile setting 'index_page_text' = '1', and never for private profiles.
CREATE VIRTUAL TABLE history_fts USING fts5(title, url, body, tokenize = 'porter unicode61');
CREATE TRIGGER history_pages_ad AFTER DELETE ON history_pages BEGIN
  DELETE FROM history_fts WHERE rowid = old.id;
END;

CREATE TABLE downloads (
  id TEXT PRIMARY KEY, profile_id TEXT NOT NULL, url TEXT NOT NULL, path TEXT, mime TEXT,
  bytes_total INTEGER, bytes_done INTEGER NOT NULL DEFAULT 0,
  state TEXT NOT NULL DEFAULT 'running' CHECK (state IN ('running','paused','done','failed','canceled')),
  started_at INTEGER NOT NULL
);

-- Privacy Report: counts only, no URLs. Query last 30 days; prune older.
CREATE TABLE tracker_stats (
  profile_id TEXT NOT NULL, day INTEGER NOT NULL,        -- days since epoch
  tracker_domain TEXT NOT NULL, site_origin TEXT NOT NULL, blocked_count INTEGER NOT NULL DEFAULT 0,
  PRIMARY KEY (profile_id, day, tracker_domain, site_origin)
);

-- MCP: what each agent client may do. NEVER synced. mode 'ask' = prompt every time.
CREATE TABLE mcp_grants (
  client_id TEXT NOT NULL, profile_id TEXT NOT NULL, capability TEXT NOT NULL,
  mode TEXT NOT NULL DEFAULT 'ask' CHECK (mode IN ('ask','allow','deny')),
  expires_at INTEGER, PRIMARY KEY (client_id, profile_id, capability)
);

-- Every MCP tool call, for the user to review. NEVER synced.
CREATE TABLE mcp_audit (
  id INTEGER PRIMARY KEY, ts INTEGER NOT NULL, client_id TEXT NOT NULL, profile_id TEXT,
  tool TEXT NOT NULL, args_json TEXT, outcome TEXT NOT NULL CHECK (outcome IN ('ok','denied','error','consent_declined'))
);
CREATE INDEX idx_mcp_audit_ts ON mcp_audit(ts DESC);
