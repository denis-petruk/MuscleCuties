-- Optional link from a diary food to its shared catalog food, by the catalog's immutable seed code.
-- NULL for typed, custom, combined and every row written before this migration. Additive: no existing
-- column changes, so an older server keeps working on the table and an older app never sends the field.
ALTER TABLE app.food_item_entries ADD COLUMN IF NOT EXISTS catalog_food_seed_code text NULL;
