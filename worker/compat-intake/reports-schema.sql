-- Automatic crash and desync reports (src/reports.js). Apply with:
--   npx wrangler d1 execute modderlords-suggestions --remote --file reports-schema.sql
-- Nothing here says who sent a report: no IP, no hash of one, no names or paths. received is a day, not a time.
CREATE TABLE IF NOT EXISTS reports (
  id INTEGER PRIMARY KEY,
  received TEXT NOT NULL,          -- YYYY-MM-DD
  kind TEXT NOT NULL,              -- crash, desync or failed-start
  reason TEXT,                     -- e.g. "exit 0xE0434352"
  sig_type TEXT,                   -- exception type
  sig_frames TEXT,                 -- JSON list of up to 5 method names
  sig_hash TEXT,                   -- groups reports with the same type and frames
  exit_code INTEGER NOT NULL,
  session_seconds INTEGER NOT NULL,
  modderlords TEXT,
  coop TEXT,
  game TEXT,
  mod_set TEXT NOT NULL,           -- hash of the mod ids and versions in load order: the same set, the same value
  mod_count INTEGER NOT NULL
);
CREATE INDEX IF NOT EXISTS reports_received ON reports(received);

CREATE TABLE IF NOT EXISTS report_mods (
  report_id INTEGER NOT NULL REFERENCES reports(id),
  position INTEGER NOT NULL,       -- load order, from 0
  mod_id TEXT NOT NULL,
  version TEXT,
  PRIMARY KEY (report_id, position)
);
CREATE INDEX IF NOT EXISTS report_mods_mod ON report_mods(mod_id, version);
