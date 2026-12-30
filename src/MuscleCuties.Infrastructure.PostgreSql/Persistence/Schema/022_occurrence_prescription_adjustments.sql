-- A retained tombstone shares the occurrence key with an active edit; ordinary writers cannot delete it.
CREATE TABLE IF NOT EXISTS app.workout_occurrence_prescription_adjustments (
    user_id uuid NOT NULL,
    workout_day_id uuid NOT NULL,
    plan_id uuid NOT NULL,
    source_id uuid NOT NULL,
    revision_id uuid NOT NULL,
    adjustment_id uuid NOT NULL,
    occurrence_version bigint NOT NULL,
    schema_version integer NOT NULL,
    kind varchar(32) NOT NULL,
    status varchar(12) NOT NULL,
    baseline_fingerprint varchar(64) NOT NULL,
    proposal_fingerprint varchar(64) NOT NULL,
    before_prescription jsonb NOT NULL,
    after_prescription jsonb NOT NULL,
    created_at_utc timestamptz NOT NULL,
    undone_at_utc timestamptz NULL,
    CONSTRAINT pk_occurrence_adjustment PRIMARY KEY (user_id, workout_day_id),
    CONSTRAINT fk_occurrence_adjustment_owner_day FOREIGN KEY (user_id, workout_day_id)
        REFERENCES app.workout_days (user_id, id) ON DELETE CASCADE,
    CONSTRAINT fk_occurrence_adjustment_owner_plan FOREIGN KEY (user_id, plan_id)
        REFERENCES app.workout_plans (user_id, id) ON DELETE CASCADE,
    CONSTRAINT ck_occurrence_adjustment_kind CHECK (kind IN ('Shorter','EasierVariation','SafeSwap')),
    CONSTRAINT ck_occurrence_adjustment_status CHECK ((status = 'Active' AND undone_at_utc IS NULL) OR (status = 'Undone' AND undone_at_utc >= created_at_utc AND undone_at_utc IS NOT NULL)),
    CONSTRAINT ck_occurrence_adjustment_version CHECK (schema_version = 1 AND occurrence_version > 0),
    CONSTRAINT ck_occurrence_adjustment_fingerprints CHECK (baseline_fingerprint ~ '^[0-9a-fA-F]{64}$' AND proposal_fingerprint ~ '^[0-9a-fA-F]{64}$'),
    CONSTRAINT ck_occurrence_adjustment_lineage CHECK (revision_id <> '00000000-0000-0000-0000-000000000000' AND adjustment_id <> '00000000-0000-0000-0000-000000000000' AND source_id <> '00000000-0000-0000-0000-000000000000'),
    CONSTRAINT ck_occurrence_adjustment_before CHECK (jsonb_typeof(before_prescription) = 'object' AND before_prescription ?& ARRAY['slots','timing'] AND jsonb_typeof(before_prescription->'timing') = 'object' AND CASE WHEN jsonb_typeof(before_prescription->'slots') = 'array' THEN jsonb_array_length(before_prescription->'slots') BETWEEN 1 AND 128 ELSE false END AND octet_length(before_prescription::text) <= 262144),
    CONSTRAINT ck_occurrence_adjustment_after CHECK (jsonb_typeof(after_prescription) = 'object' AND after_prescription ?& ARRAY['slots','timing'] AND jsonb_typeof(after_prescription->'timing') = 'object' AND CASE WHEN jsonb_typeof(after_prescription->'slots') = 'array' THEN jsonb_array_length(after_prescription->'slots') BETWEEN 1 AND 128 ELSE false END AND octet_length(after_prescription::text) <= 262144)
);
CREATE UNIQUE INDEX IF NOT EXISTS uq_occurrence_adjustment_owner_id ON app.workout_occurrence_prescription_adjustments (user_id, adjustment_id);
CREATE INDEX IF NOT EXISTS ix_occurrence_adjustment_owner_plan ON app.workout_occurrence_prescription_adjustments (user_id, plan_id);

ALTER TABLE app.workout_occurrence_prescription_adjustments ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.workout_occurrence_prescription_adjustments FORCE ROW LEVEL SECURITY;
DROP POLICY IF EXISTS tenant_isolation ON app.workout_occurrence_prescription_adjustments;
CREATE POLICY tenant_isolation ON app.workout_occurrence_prescription_adjustments TO musclecuties_app
    USING (user_id = NULLIF(current_setting('app.user_id', true), '')::uuid)
    WITH CHECK (user_id = NULLIF(current_setting('app.user_id', true), '')::uuid);
GRANT SELECT, INSERT, UPDATE ON TABLE app.workout_occurrence_prescription_adjustments TO musclecuties_app;
