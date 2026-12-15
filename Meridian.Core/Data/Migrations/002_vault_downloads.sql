-- Local Vault catalog; never synced or populated by private windows.
CREATE TABLE vault_downloads (
  path TEXT NOT NULL PRIMARY KEY,
  source_page_url TEXT,
  downloaded_utc_ticks INTEGER NOT NULL,
  file_type TEXT NOT NULL CHECK (file_type IN
    ('Unknown','Document','Image','Video','Audio','Archive','Installer','Font','Code','Other')),
  organization TEXT NOT NULL DEFAULT 'Unsorted' CHECK (length(organization) BETWEEN 1 AND 120)
);
CREATE INDEX idx_vault_downloads_recent ON vault_downloads(downloaded_utc_ticks DESC, path);
