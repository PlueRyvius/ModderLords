-- Mod suggestions and votes (src/suggestions.js). Apply with:
--   npx wrangler d1 execute modderlords-suggestions --remote --file schema.sql
CREATE TABLE IF NOT EXISTS suggestions (
  id INTEGER PRIMARY KEY,
  key TEXT NOT NULL UNIQUE,      -- nexus:<id> or steam:<id>, whatever form the link took
  name TEXT NOT NULL,
  url TEXT NOT NULL,
  site TEXT NOT NULL,            -- nexus or steam
  created TEXT NOT NULL,
  hidden INTEGER NOT NULL DEFAULT 0
);

CREATE TABLE IF NOT EXISTS votes (
  suggestion_id INTEGER NOT NULL REFERENCES suggestions(id),
  voter TEXT NOT NULL,           -- salted hash of the voter's IP; the IP itself is never stored
  created TEXT NOT NULL,
  PRIMARY KEY (suggestion_id, voter)
);
