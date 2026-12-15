-- Projects and the active selection belong to this regular profile's local Vault only.
CREATE TABLE vault_projects (
  id TEXT NOT NULL PRIMARY KEY,
  name TEXT NOT NULL CHECK (length(name) BETWEEN 1 AND 80),
  name_key TEXT NOT NULL UNIQUE,
  folder_name TEXT NOT NULL CHECK (length(folder_name) BETWEEN 1 AND 80),
  folder_key TEXT NOT NULL UNIQUE
);
CREATE TABLE vault_project_selection (
  singleton INTEGER NOT NULL PRIMARY KEY CHECK (singleton = 1),
  project_id TEXT NOT NULL REFERENCES vault_projects(id)
);
