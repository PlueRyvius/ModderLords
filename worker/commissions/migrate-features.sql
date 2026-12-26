-- For a board made before the feature list. Run once:
--   npx wrangler d1 execute modderlords-commissions --remote --file=migrate-features.sql
ALTER TABLE mods ADD COLUMN features TEXT;
