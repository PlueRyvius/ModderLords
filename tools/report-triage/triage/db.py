"""The bot's own copy of the reports, in SQLite, so history outlives anything Cloudflare prunes.

The report tables mirror worker/compat-intake/reports-schema.sql; the bot's own state (sync position, issues, alerts)
sits beside them. Nothing here says who sent a report, because nothing in the feed does.
"""

import sqlite3

SCHEMA = """
CREATE TABLE IF NOT EXISTS reports (
  id INTEGER PRIMARY KEY,
  received TEXT NOT NULL,
  kind TEXT NOT NULL,
  reason TEXT,
  sig_type TEXT,
  sig_frames TEXT,
  sig_hash TEXT,
  exit_code INTEGER,
  session_seconds INTEGER,
  modderlords TEXT,
  coop TEXT,
  game TEXT,
  mod_set TEXT NOT NULL,
  mod_count INTEGER NOT NULL,
  synced TEXT NOT NULL              -- the UTC day the bot copied it, so a run knows what is new
);
CREATE INDEX IF NOT EXISTS reports_sig ON reports(sig_hash);
CREATE INDEX IF NOT EXISTS reports_synced ON reports(synced);

CREATE TABLE IF NOT EXISTS report_mods (
  report_id INTEGER NOT NULL REFERENCES reports(id),
  position INTEGER NOT NULL,
  mod_id TEXT NOT NULL,
  version TEXT,
  PRIMARY KEY (report_id, position)
);
CREATE INDEX IF NOT EXISTS report_mods_mod ON report_mods(mod_id, version);

CREATE TABLE IF NOT EXISTS report_mismatches (
  report_id INTEGER NOT NULL REFERENCES reports(id),
  position INTEGER NOT NULL,
  mod_id TEXT NOT NULL,
  server_version TEXT,
  client_version TEXT,
  PRIMARY KEY (report_id, position)
);

CREATE TABLE IF NOT EXISTS clean_sessions (
  day TEXT NOT NULL,
  mod_set TEXT NOT NULL,
  modderlords TEXT NOT NULL,
  coop TEXT NOT NULL,
  game TEXT NOT NULL,
  sessions INTEGER NOT NULL,
  seconds INTEGER NOT NULL,
  peak_players INTEGER,
  PRIMARY KEY (day, mod_set, modderlords, coop, game)
);

CREATE TABLE IF NOT EXISTS mod_set_mods (
  mod_set TEXT NOT NULL,
  position INTEGER NOT NULL,
  mod_id TEXT NOT NULL,
  version TEXT,
  PRIMARY KEY (mod_set, position)
);
CREATE INDEX IF NOT EXISTS mod_set_mods_mod ON mod_set_mods(mod_id, version);

-- Logs stored in Cloudflare: ids and sizes only. The bot never downloads them.
CREATE TABLE IF NOT EXISTS report_bundles (
  id TEXT PRIMARY KEY,
  report_id INTEGER,
  received TEXT,
  bytes INTEGER,
  uploaded TEXT
);

CREATE TABLE IF NOT EXISTS state (key TEXT PRIMARY KEY, value TEXT NOT NULL);

-- One GitHub issue per signature.
CREATE TABLE IF NOT EXISTS issues (
  sig_hash TEXT PRIMARY KEY,
  number INTEGER NOT NULL,
  reports INTEGER NOT NULL,         -- how many reports the issue last said
  updated TEXT NOT NULL
);

-- Messages already sent, so each regression is announced once.
CREATE TABLE IF NOT EXISTS alerts (key TEXT PRIMARY KEY, sent TEXT NOT NULL, text TEXT NOT NULL);
"""


def connect(path):
    db = sqlite3.connect(path)
    db.row_factory = sqlite3.Row
    db.execute("PRAGMA foreign_keys = ON")
    db.executescript(SCHEMA)
    return db


def get_state(db, key, default=None):
    row = db.execute("SELECT value FROM state WHERE key = ?", (key,)).fetchone()
    return row["value"] if row else default


def set_state(db, key, value):
    db.execute("INSERT INTO state (key, value) VALUES (?, ?) ON CONFLICT(key) DO UPDATE SET value = excluded.value", (key, str(value)))
