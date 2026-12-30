-- Additive rolling-plan persistence: idempotent resolve commands, append-only snapshots and occurrence overrides.
-- Forward-only; existing rows and plans are untouched.

CREATE TABLE IF NOT EXISTS app.workout_plan_resolve_commands (
    id uuid NOT NULL,
    user_id uuid NOT NULL,
    idempotency_key character varying(128) NOT NULL,
    request_hash character varying(64) NOT NULL,
    response_json jsonb NOT NULL,
    created_at_utc timestamp with time zone NOT NULL,
    concurrency_version integer NOT NULL,
    CONSTRAINT "PK_workout_plan_resolve_commands" PRIMARY KEY (id),
    CONSTRAINT uq_workout_plan_resolve_commands_owner_key UNIQUE (user_id, idempotency_key),
    CONSTRAINT uq_workout_plan_resolve_commands_user_id_id UNIQUE (user_id, id),
    CONSTRAINT "FK_workout_plan_resolve_commands_users_user_id" FOREIGN KEY (user_id)
        REFERENCES app.users (id) ON DELETE CASCADE
);

CREATE INDEX IF NOT EXISTS ix_workout_plan_resolve_commands_user_id
    ON app.workout_plan_resolve_commands (user_id);
CREATE INDEX IF NOT EXISTS ix_workout_plan_resolve_commands_owner_created
    ON app.workout_plan_resolve_commands (user_id, created_at_utc);

CREATE TABLE IF NOT EXISTS app.workout_plan_snapshots (
    id uuid NOT NULL,
    user_id uuid NOT NULL,
    plan_id uuid NOT NULL,
    revision_id uuid NOT NULL,
    version integer NOT NULL,
    fingerprint character varying(64) NOT NULL,
    decision_json jsonb NOT NULL,
    created_at_utc timestamp with time zone NOT NULL,
    CONSTRAINT "PK_workout_plan_snapshots" PRIMARY KEY (id),
    CONSTRAINT uq_workout_plan_snapshots_user_id_id UNIQUE (user_id, id),
    CONSTRAINT "FK_workout_plan_snapshots_users_user_id" FOREIGN KEY (user_id)
        REFERENCES app.users (id) ON DELETE CASCADE
);

CREATE INDEX IF NOT EXISTS ix_workout_plan_snapshots_user_id
    ON app.workout_plan_snapshots (user_id);
CREATE INDEX IF NOT EXISTS ix_workout_plan_snapshots_owner_plan_created
    ON app.workout_plan_snapshots (user_id, plan_id, created_at_utc DESC);
CREATE INDEX IF NOT EXISTS ix_workout_plan_snapshots_owner_fingerprint
    ON app.workout_plan_snapshots (user_id, fingerprint);

CREATE TABLE IF NOT EXISTS app.workout_plan_occurrence_overrides (
    id uuid NOT NULL,
    user_id uuid NOT NULL,
    occurrence_id uuid NOT NULL,
    kind character varying(32) NOT NULL,
    target_date date NULL,
    adjustment_id uuid NOT NULL,
    target_adjustment_id uuid NULL,
    created_at_utc timestamp with time zone NOT NULL,
    CONSTRAINT "PK_workout_plan_occurrence_overrides" PRIMARY KEY (id),
    CONSTRAINT uq_workout_plan_occurrence_overrides_user_id_id UNIQUE (user_id, id),
    CONSTRAINT ck_workout_plan_occurrence_overrides_kind CHECK (kind IN ('OneOffMove', 'ExplicitRest', 'Undo')),
    CONSTRAINT "FK_workout_plan_occurrence_overrides_users_user_id" FOREIGN KEY (user_id)
        REFERENCES app.users (id) ON DELETE CASCADE
);

CREATE INDEX IF NOT EXISTS ix_workout_plan_occurrence_overrides_user_id
    ON app.workout_plan_occurrence_overrides (user_id);
CREATE INDEX IF NOT EXISTS ix_workout_plan_occurrence_overrides_owner_occurrence_created
    ON app.workout_plan_occurrence_overrides (user_id, occurrence_id, created_at_utc DESC);
CREATE INDEX IF NOT EXISTS ix_workout_plan_occurrence_overrides_owner_adjustment
    ON app.workout_plan_occurrence_overrides (user_id, adjustment_id);
