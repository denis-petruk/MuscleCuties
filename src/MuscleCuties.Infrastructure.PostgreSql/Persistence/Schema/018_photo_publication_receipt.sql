-- The photo vault publishes a second, sanitized object and must remember the exact version it
-- wrote: a later download reads that version (not whatever is newest), and a delete targets it.
-- The receipt is all-or-nothing, so a half-written row can never look like a publication.

ALTER TABLE app.photo_upload_intents
    ADD COLUMN IF NOT EXISTS published_s3_key character varying(512),
    ADD COLUMN IF NOT EXISTS published_version_id character varying(1024),
    ADD COLUMN IF NOT EXISTS published_sha256_checksum character varying(64);

ALTER TABLE app.photo_upload_intents
    DROP CONSTRAINT IF EXISTS ck_photo_upload_intents_publication_complete;

ALTER TABLE app.photo_upload_intents
    ADD CONSTRAINT ck_photo_upload_intents_publication_complete CHECK (
        (published_s3_key IS NULL AND published_version_id IS NULL AND published_sha256_checksum IS NULL)
        OR (published_s3_key IS NOT NULL AND published_version_id IS NOT NULL AND published_sha256_checksum IS NOT NULL));
