-- Shared mod lists behind share codes (src/lists.js). Apply with:
--   npx wrangler d1 execute modderlords-suggestions --remote --file lists-schema.sql
-- Nothing here says who shared a list: no IP, no hash of one. A list is kept until 90 days after it was last read.
CREATE TABLE IF NOT EXISTS shared_lists (
  code TEXT PRIMARY KEY,           -- six Crockford base32 characters, upper case, without the "ML-" shown to users
  body TEXT NOT NULL,              -- the list as the worker re-wrote it: only the fields it knows, checked
  created TEXT NOT NULL,           -- YYYY-MM-DD
  last_read TEXT NOT NULL          -- YYYY-MM-DD; set at creation, moved forward at most once a day
);
CREATE INDEX IF NOT EXISTS shared_lists_last_read ON shared_lists(last_read);
