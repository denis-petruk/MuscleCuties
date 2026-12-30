-- The shared food catalog. Values are per 100 g: macros, fiber, sugar and salt in grams, the other nutrients in
-- the units of catalog.food_items, which stays the meal planner's own list. Not part of the EF model.
-- Open Food Facts rows keep their own table because of the ODbL licence.
CREATE EXTENSION IF NOT EXISTS pg_trgm;

-- No foreign key from the food tables: an unknown slug must not fail an import.
CREATE TABLE IF NOT EXISTS catalog.food_categories (
    slug text PRIMARY KEY,
    name_en text NOT NULL,
    name_ru text NOT NULL,
    icon text NOT NULL                   -- drawing name without theme and extension, such as category_burger
);

CREATE TABLE IF NOT EXISTS catalog.generic_foods (
    code text PRIMARY KEY,               -- 'fdc:<USDA id>'
    name text NOT NULL,
    name_ru text NULL,
    category text NOT NULL DEFAULT 'grocery',  -- a catalog.food_categories slug
    kcal real NOT NULL,
    protein real NOT NULL,
    carbs real NOT NULL,
    fat real NOT NULL,
    fiber real NULL,
    sugar real NULL,
    salt real NULL,
    iron real NULL,
    vitamin_b12 real NULL,
    vitamin_c real NULL,
    vitamin_d real NULL,
    vitamin_a real NULL,
    vitamin_b6 real NULL,
    folate real NULL,
    calcium real NULL,
    magnesium real NULL,
    zinc real NULL,
    potassium real NULL,
    popularity integer NOT NULL DEFAULT 0,
    -- Bit 0 = fiber, then the nutrient columns in order: set when a value is estimated, not from the source.
    estimated_nutrients integer NOT NULL DEFAULT 0,
    search_text text GENERATED ALWAYS AS (translate(
        lower(coalesce(name, '') || ' ' || coalesce(name_ru, '')),
        'ёéèêëàâäáîïíôöóûüùúçñ', 'еeeeeaaaaiiiooouuuucn')) STORED
);

CREATE TABLE IF NOT EXISTS catalog.off_products (
    code text PRIMARY KEY,               -- 'off:<13 digits>'
    gtin bigint NULL,
    name text NOT NULL,
    name_ru text NULL,
    brand text NULL,
    category text NOT NULL DEFAULT 'grocery',  -- a catalog.food_categories slug
    kcal real NOT NULL,
    protein real NOT NULL,
    carbs real NOT NULL,
    fat real NOT NULL,
    fiber real NULL,
    sugar real NULL,
    salt real NULL,
    iron real NULL,
    vitamin_b12 real NULL,
    vitamin_c real NULL,
    vitamin_d real NULL,
    vitamin_a real NULL,
    vitamin_b6 real NULL,
    folate real NULL,
    calcium real NULL,
    magnesium real NULL,
    zinc real NULL,
    potassium real NULL,
    serving real NULL,
    serving_unit text NULL,
    popularity integer NOT NULL DEFAULT 0,
    similar_code text NULL REFERENCES catalog.generic_foods (code) ON DELETE SET NULL,
    estimated_nutrients integer NOT NULL DEFAULT 0,
    search_text text GENERATED ALWAYS AS (translate(
        lower(coalesce(name, '') || ' ' || coalesce(name_ru, '') || ' ' || coalesce(brand, '')),
        'ёéèêëàâäáîïíôöóûüùúçñ', 'еeeeeaaaaiiiooouuuucn')) STORED
);

-- The same shape for USDA Branded ('fdc:') and manufacturers' own sites ('mfr:').
CREATE TABLE IF NOT EXISTS catalog.brand_products (
    LIKE catalog.off_products INCLUDING DEFAULTS INCLUDING GENERATED INCLUDING INDEXES,
    FOREIGN KEY (similar_code) REFERENCES catalog.generic_foods (code) ON DELETE SET NULL
);

CREATE INDEX IF NOT EXISTS generic_foods_search ON catalog.generic_foods USING gin (search_text gin_trgm_ops);
CREATE INDEX IF NOT EXISTS off_products_search ON catalog.off_products USING gin (search_text gin_trgm_ops);
CREATE INDEX IF NOT EXISTS brand_products_search ON catalog.brand_products USING gin (search_text gin_trgm_ops);
CREATE INDEX IF NOT EXISTS off_products_popularity ON catalog.off_products (popularity DESC);
CREATE INDEX IF NOT EXISTS brand_products_popularity ON catalog.brand_products (popularity DESC);
CREATE INDEX IF NOT EXISTS off_products_gtin ON catalog.off_products (gtin) WHERE gtin IS NOT NULL;
CREATE INDEX IF NOT EXISTS brand_products_gtin ON catalog.brand_products (gtin) WHERE gtin IS NOT NULL;

CREATE OR REPLACE VIEW catalog.searchable_foods AS
    SELECT code, 'generic'::text AS source, NULL::bigint AS gtin, name, name_ru, NULL::text AS brand, category, kcal, protein, carbs, fat,
        NULL::real AS serving, NULL::text AS serving_unit, popularity, NULL::text AS similar_code, search_text
    FROM catalog.generic_foods
    UNION ALL SELECT code, 'off'::text AS source, gtin, name, name_ru, brand, category, kcal, protein, carbs, fat,
        serving, serving_unit, popularity, similar_code, search_text
    FROM catalog.off_products
    UNION ALL SELECT code, 'brand'::text AS source, gtin, name, name_ru, brand, category, kcal, protein, carbs, fat,
        serving, serving_unit, popularity, similar_code, search_text
    FROM catalog.brand_products;

-- One row per import file: what was loaded, and how far an interrupted load got.
CREATE TABLE IF NOT EXISTS ops.food_imports (
    file text PRIMARY KEY,
    sha256 text NOT NULL,
    row_count integer NOT NULL,
    completed_at timestamp with time zone NULL
);

GRANT SELECT ON catalog.food_categories, catalog.generic_foods, catalog.off_products, catalog.brand_products, catalog.searchable_foods
    TO musclecuties_app;
