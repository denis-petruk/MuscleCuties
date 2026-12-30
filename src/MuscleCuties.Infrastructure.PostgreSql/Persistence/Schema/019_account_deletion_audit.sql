-- 018: persistent audit trail for account deletions.
--
-- Account deletion outcomes were previously kept only in process memory, which lost
-- tombstones on container restart and broke replay verification across instances.
-- No EF entity maps to this table, so the model fingerprint is unchanged.

CREATE TABLE IF NOT EXISTS ops.account_deletion_audits (
    tombstone_id uuid PRIMARY KEY,
    user_id uuid NOT NULL,
    purged_at_utc timestamp with time zone NOT NULL,
    reason text NOT NULL,
    purged_record_count integer NOT NULL,
    cleaned_media_keys jsonb NOT NULL DEFAULT '[]'::jsonb
);

CREATE INDEX IF NOT EXISTS ix_account_deletion_audits_purged_at_utc
    ON ops.account_deletion_audits (purged_at_utc DESC);

GRANT SELECT, INSERT ON TABLE ops.account_deletion_audits TO musclecuties_app;

COMMENT ON TABLE ops.account_deletion_audits IS
    'Non-personal tombstone audit entries recorded for completed account deletions.';
