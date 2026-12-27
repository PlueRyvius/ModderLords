-- For a board made before the "huge" size. The size rule is part of the mods table, so this rebuilds the table and
-- copies every row across. Run once, before deploying the version that offers "huge":
--   npx wrangler d1 execute modderlords-commissions --remote --file=migrate-huge.sql
CREATE TABLE mods_new (
  id INTEGER PRIMARY KEY,
  name TEXT NOT NULL,
  link TEXT,
  size TEXT NOT NULL DEFAULT 'medium' CHECK (size IN ('small', 'medium', 'large', 'huge')),
  goal_cents INTEGER NOT NULL DEFAULT 0 CHECK (goal_cents >= 0),
  raised_cents INTEGER NOT NULL DEFAULT 0 CHECK (raised_cents >= 0),
  backers INTEGER NOT NULL DEFAULT 0 CHECK (backers >= 0),
  status TEXT NOT NULL DEFAULT 'funding' CHECK (status IN ('funding', 'in_progress', 'released', 'hidden')),
  author_status TEXT NOT NULL DEFAULT 'not_told' CHECK (author_status IN ('not_told', 'told', 'agreed', 'objected')),
  note TEXT,
  release_link TEXT,
  why TEXT,
  features TEXT,
  updated TEXT NOT NULL
);
INSERT INTO mods_new (id, name, link, size, goal_cents, raised_cents, backers, status, author_status, note, release_link, why, features, updated)
  SELECT id, name, link, size, goal_cents, raised_cents, backers, status, author_status, note, release_link, why, features, updated FROM mods;
DROP TABLE mods;
ALTER TABLE mods_new RENAME TO mods;
