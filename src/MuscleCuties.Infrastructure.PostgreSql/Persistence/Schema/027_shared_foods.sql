-- 027: foods people chose to show to everyone, reports about them, and barcodes nobody could resolve.
-- Not part of the EF model, so the model fingerprint and the currently deployed API are unaffected.

-- Names nobody: no user id, no creation time, and a random id that is unrelated to the author's own row.
CREATE TABLE IF NOT EXISTS app.shared_foods (
    id uuid NOT NULL DEFAULT gen_random_uuid() PRIMARY KEY,
    gtin bigint NULL,
    name text NOT NULL,
    brand text NULL,
    kcal real NOT NULL,
    protein real NOT NULL,
    carbs real NOT NULL,
    fat real NOT NULL,
    serving real NULL,
    serving_unit text NULL,
    report_count integer NOT NULL DEFAULT 0,
    -- Folded the same way as catalog.off_products.search_text, which one query searches together with this column.
    search_text text GENERATED ALWAYS AS (translate(
        lower(coalesce(name, '') || ' ' || coalesce(brand, '')),
        'ёéèêëàâäáîïíôöóûüùúçñ', 'еeeeeaaaaiiiooouuuucn')) STORED
);
CREATE INDEX IF NOT EXISTS ix_shared_foods_search ON app.shared_foods USING gin (search_text gin_trgm_ops);
CREATE INDEX IF NOT EXISTS ix_shared_foods_gtin ON app.shared_foods (gtin) WHERE gtin IS NOT NULL;

-- The only place that ties a shared food to its author. The cascades keep an account deletion by an older server
-- working, and removing the shared copy removes its link.
CREATE TABLE IF NOT EXISTS app.shared_food_links (
    user_food_item_id uuid NOT NULL PRIMARY KEY REFERENCES app.user_food_items (id) ON DELETE CASCADE,
    user_id uuid NOT NULL REFERENCES app.users (id) ON DELETE CASCADE,
    shared_food_id uuid NOT NULL UNIQUE REFERENCES app.shared_foods (id) ON DELETE CASCADE
);
CREATE INDEX IF NOT EXISTS ix_shared_food_links_user_id ON app.shared_food_links (user_id);

CREATE TABLE IF NOT EXISTS app.shared_food_reports (
    shared_food_id uuid NOT NULL REFERENCES app.shared_foods (id) ON DELETE CASCADE,
    user_id uuid NOT NULL REFERENCES app.users (id) ON DELETE CASCADE,
    PRIMARY KEY (shared_food_id, user_id)
);
CREATE INDEX IF NOT EXISTS ix_shared_food_reports_user_id ON app.shared_food_reports (user_id);

CREATE TABLE IF NOT EXISTS app.barcode_misses (
    barcode bigint NOT NULL PRIMARY KEY,
    miss_count integer NOT NULL,
    last_day date NOT NULL
);

ALTER TABLE app.shared_food_links ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.shared_food_links FORCE ROW LEVEL SECURITY;
DROP POLICY IF EXISTS tenant_isolation ON app.shared_food_links;
CREATE POLICY tenant_isolation ON app.shared_food_links
    USING (user_id = NULLIF(current_setting('app.user_id', true), '')::uuid)
    WITH CHECK (user_id = NULLIF(current_setting('app.user_id', true), '')::uuid);
ALTER TABLE app.shared_food_reports ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.shared_food_reports FORCE ROW LEVEL SECURITY;
DROP POLICY IF EXISTS tenant_isolation ON app.shared_food_reports;
CREATE POLICY tenant_isolation ON app.shared_food_reports
    USING (user_id = NULLIF(current_setting('app.user_id', true), '')::uuid)
    WITH CHECK (user_id = NULLIF(current_setting('app.user_id', true), '')::uuid);

GRANT SELECT, INSERT, DELETE, UPDATE (report_count) ON TABLE app.shared_foods TO musclecuties_app;
GRANT SELECT, INSERT, DELETE ON TABLE app.shared_food_links, app.shared_food_reports TO musclecuties_app;
GRANT SELECT, INSERT, UPDATE ON TABLE app.barcode_misses TO musclecuties_app;

-- The view of 026 with the shared foods added. A food reported by three people is not in it.
CREATE OR REPLACE VIEW catalog.searchable_foods AS
    SELECT code, 'generic'::text AS source, NULL::bigint AS gtin, name, name_ru, NULL::text AS brand, category, kcal, protein, carbs, fat,
        NULL::real AS serving, NULL::text AS serving_unit, popularity, NULL::text AS similar_code, search_text
    FROM catalog.generic_foods
    UNION ALL SELECT code, 'off'::text AS source, gtin, name, name_ru, brand, category, kcal, protein, carbs, fat,
        serving, serving_unit, popularity, similar_code, search_text
    FROM catalog.off_products
    UNION ALL SELECT code, 'brand'::text AS source, gtin, name, name_ru, brand, category, kcal, protein, carbs, fat,
        serving, serving_unit, popularity, similar_code, search_text
    FROM catalog.brand_products
    UNION ALL SELECT 'shared:' || id::text AS code, 'shared'::text AS source, gtin, name, NULL::text AS name_ru, brand,
        'grocery'::text AS category, kcal, protein, carbs, fat,
        serving, serving_unit, 0 AS popularity, NULL::text AS similar_code, search_text
    FROM app.shared_foods
    WHERE report_count < 3;
