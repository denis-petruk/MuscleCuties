-- Records which canonical catalog (manifest and foods.json bytes) the last seed run applied.
-- dbcheck compares this row with the seed embedded in the running release. Not part of the EF model,
-- so the model fingerprint and the currently deployed API are unaffected.
CREATE TABLE IF NOT EXISTS ops.catalog_seed (
    singleton boolean NOT NULL DEFAULT true PRIMARY KEY,
    manifest_version text NOT NULL,
    manifest_sha256 text NOT NULL,
    foods_sha256 text NOT NULL,
    CONSTRAINT catalog_seed_is_singleton CHECK (singleton)
);

GRANT SELECT ON ops.catalog_seed TO musclecuties_app, musclecuties_auth;
