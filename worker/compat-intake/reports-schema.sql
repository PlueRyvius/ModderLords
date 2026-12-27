-- Automatic crash and desync reports (src/reports.js). Apply with:
--   npx wrangler d1 execute modderlords-suggestions --remote --file reports-schema.sql
-- Nothing here says who sent a report: no IP, no hash of one, no names or paths. received is a day, not a time.
CREATE TABLE IF NOT EXISTS reports (
  id INTEGER PRIMARY KEY,
  received TEXT NOT NULL,          -- YYYY-MM-DD
  kind TEXT NOT NULL,              -- crash, desync, failed-start, game-crash or join-refused (clean is counted apart)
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

-- Clean sessions (kind "clean"), counted rather than stored one by one: a row per day, mod set and versions. Versions
-- are '' when unknown, since NULLs would never match in the primary key. Added in 1.14; the statements are safe to run
-- again on a database that has the tables above.
CREATE TABLE IF NOT EXISTS clean_sessions (
  day TEXT NOT NULL,               -- YYYY-MM-DD
  mod_set TEXT NOT NULL,           -- the same hash as reports.mod_set
  modderlords TEXT NOT NULL,
  coop TEXT NOT NULL,
  game TEXT NOT NULL,
  sessions INTEGER NOT NULL,
  seconds INTEGER NOT NULL,        -- all of them together
  peak_players INTEGER,            -- the most players any of them had at once, when the server said
  PRIMARY KEY (day, mod_set, modderlords, coop, game)
);

-- Each mod set's mods, written once, the first time a clean session runs it: what the per-mod crash rates count.
CREATE TABLE IF NOT EXISTS mod_sets (
  mod_set TEXT PRIMARY KEY,
  mod_count INTEGER NOT NULL
);
CREATE TABLE IF NOT EXISTS mod_set_mods (
  mod_set TEXT NOT NULL REFERENCES mod_sets(mod_set),
  position INTEGER NOT NULL,       -- load order, from 0
  mod_id TEXT NOT NULL,
  version TEXT,
  PRIMARY KEY (mod_set, position)
);
CREATE INDEX IF NOT EXISTS mod_set_mods_mod ON mod_set_mods(mod_id, version);

-- Logs sent on request (the ZIPs live in the R2 bucket bound as BUNDLES, key bundles/<id>.zip). A crash or failed-start
-- report gets a random id here when it is stored; bytes stays NULL until the host says Yes and the ZIP arrives. A ZIP
-- sent from Report a problem on its own has no report_id. Ids that never get logs are deleted after a few days.
CREATE TABLE IF NOT EXISTS report_bundles (
  id TEXT PRIMARY KEY,             -- e.g. 7k2m-q9xd-0hfa-3wvz
  report_id INTEGER REFERENCES reports(id),
  received TEXT NOT NULL,          -- YYYY-MM-DD the id was given
  bytes INTEGER,                   -- size of the stored ZIP, NULL until it is sent
  uploaded TEXT                    -- when it was sent: YYYY-MM-DDTHH:MM:SSZ on its own, only YYYY-MM-DD for a report's logs
);
CREATE INDEX IF NOT EXISTS report_bundles_uploaded ON report_bundles(uploaded);

-- What the intake read out of each ZIP as it arrived (src/bundle-summary.js): mode, versions, mod count and how the
-- last launch ended, as JSON, so the dashboard can say what a send is about without downloading it. Deleted with its
-- bundle. Safe to run again.
CREATE TABLE IF NOT EXISTS bundle_summaries (
  id TEXT PRIMARY KEY REFERENCES report_bundles(id),
  summary TEXT NOT NULL
);

-- Which mods differed when a server refused a player (kind join-refused): the mod id, the server's version and the
-- player's (NULL when that side does not run the mod, or Coop did not say). Safe to run again.
CREATE TABLE IF NOT EXISTS report_mismatches (
  report_id INTEGER NOT NULL REFERENCES reports(id),
  position INTEGER NOT NULL,
  mod_id TEXT NOT NULL,
  server_version TEXT,
  client_version TEXT,
  PRIMARY KEY (report_id, position)
);
CREATE INDEX IF NOT EXISTS report_mismatches_mod ON report_mismatches(mod_id);

-- Live Servers (src/live.js, docs/LIVE-SERVERS.md), the test servers ModderLords runs itself. Their mods change to try
-- patches out, so their reports are marked here and left out of every count about hosts' servers, and their clean
-- sessions are counted here instead of in clean_sessions. Safe to run again.
CREATE TABLE IF NOT EXISTS live_reports (
  report_id INTEGER PRIMARY KEY REFERENCES reports(id),
  server TEXT NOT NULL,            -- e.g. lab-rat-1
  revision INTEGER NOT NULL        -- goes up with each update of the server's mods
);
CREATE INDEX IF NOT EXISTS live_reports_server ON live_reports(server, revision);
CREATE TABLE IF NOT EXISTS live_sessions (
  day TEXT NOT NULL,               -- YYYY-MM-DD
  server TEXT NOT NULL,
  revision INTEGER NOT NULL,
  sessions INTEGER NOT NULL,       -- clean ones
  seconds INTEGER NOT NULL,        -- all of them together
  peak_players INTEGER,
  PRIMARY KEY (day, server, revision)
);
CREATE TABLE IF NOT EXISTS live_status (
  server TEXT PRIMARY KEY,
  revision INTEGER NOT NULL,
  state TEXT NOT NULL,             -- up, starting, restarting, stopped or down
  players INTEGER,                 -- how many are playing, when the server says; never who
  updated TEXT NOT NULL            -- YYYY-MM-DDTHH:MM:SSZ
);
