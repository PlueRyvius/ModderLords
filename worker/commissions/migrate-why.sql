-- For a board made before the "why it's this size" section. Run once:
--   npx wrangler d1 execute modderlords-commissions --remote --file=migrate-why.sql
ALTER TABLE mods ADD COLUMN why TEXT;
