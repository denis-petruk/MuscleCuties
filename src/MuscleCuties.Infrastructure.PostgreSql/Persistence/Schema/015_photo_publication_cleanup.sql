-- 015: record the published photo object on its upload intent and queue both objects
-- when the photo is deleted.
--
-- The publication receipt store writes published_s3_key, published_version_id and
-- published_sha256_checksum after the upload is promoted to its immutable key. A model
-- database created before those columns were mapped could not complete a photo commit
-- (SQL 42703), so the model now maps them and this script brings an existing database
-- to the same shape.
--
-- The cleanup queue allowed one row per photo and reason. A committed photo owns two
-- objects - the upload key and the published key the vault serves - so the unique key
-- now includes the object key and both rows use the same reason.

ALTER TABLE app.photo_upload_intents
    ADD COLUMN IF NOT EXISTS published_s3_key text,
    ADD COLUMN IF NOT EXISTS published_version_id text,
    ADD COLUMN IF NOT EXISTS published_sha256_checksum text;

COMMENT ON COLUMN app.photo_upload_intents.published_s3_key IS
    'The immutable published object key recorded with the receipt; null before publication.';
COMMENT ON COLUMN app.photo_upload_intents.published_version_id IS
    'The S3 version of the published object, which presigned downloads pin.';
COMMENT ON COLUMN app.photo_upload_intents.published_sha256_checksum IS
    'The SHA-256 of the published bytes, so a later read can prove the served object.';

DROP INDEX IF EXISTS app.uq_photo_object_cleanups_owner_photo_reason;

CREATE UNIQUE INDEX IF NOT EXISTS uq_photo_object_cleanups_owner_photo_key
    ON app.photo_object_cleanups (user_id, photo_id, s3_key);
