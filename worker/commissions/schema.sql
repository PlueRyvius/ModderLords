-- Tables for the commissions board (src/data.js). Apply with:
--   npx wrangler d1 execute modderlords-commissions --remote --file=schema.sql

-- One row per mod on the board. Money is in whole US cents. Only the maintainer writes here (the admin page).
CREATE TABLE IF NOT EXISTS mods (
  id INTEGER PRIMARY KEY,
  name TEXT NOT NULL,
  link TEXT,                       -- the mod's Workshop or Nexus page
  size TEXT NOT NULL DEFAULT 'medium' CHECK (size IN ('small', 'medium', 'large', 'huge')),
  goal_cents INTEGER NOT NULL DEFAULT 0 CHECK (goal_cents >= 0),  -- 0 = no goal set; the board shows the amount raised only
  raised_cents INTEGER NOT NULL DEFAULT 0 CHECK (raised_cents >= 0),
  backers INTEGER NOT NULL DEFAULT 0 CHECK (backers >= 0),
  status TEXT NOT NULL DEFAULT 'funding' CHECK (status IN ('funding', 'in_progress', 'released', 'hidden')),
  author_status TEXT NOT NULL DEFAULT 'not_told' CHECK (author_status IN ('not_told', 'told', 'agreed', 'objected')),
                                   -- admin only; 'objected' forces status 'hidden'
  note TEXT,                       -- a short public line, e.g. "Author said yes"
  release_link TEXT,               -- where the free patch is, once released
  why TEXT,                        -- public "why it's this size" text, as checked JSON (data.js cleanWhy); pasted from the Foundry
  features TEXT,                   -- public feature list with each one's state, as checked JSON (data.js cleanFeatures); published by the Foundry
  updated TEXT NOT NULL
);

-- Requests from the public form. Never shown publicly; the maintainer reads them on the admin page and either puts the
-- mod on the board or deletes the request.
CREATE TABLE IF NOT EXISTS requests (
  id INTEGER PRIMARY KEY,
  received TEXT NOT NULL,
  mod_name TEXT NOT NULL,
  link TEXT,
  details TEXT,
  contact TEXT                     -- optional, e.g. a Discord name; the form says it is optional
);

-- Rate limit for the public form: one row per accepted request, keyed by a salted hash of the IP, never the IP.
CREATE TABLE IF NOT EXISTS request_limits (
  ip_hash TEXT NOT NULL,
  at INTEGER NOT NULL
);
CREATE INDEX IF NOT EXISTS request_limits_ip ON request_limits (ip_hash, at);
