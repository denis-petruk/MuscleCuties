-- 013: audit trail for database maintenance invoked from inside the VPC.
--
-- The database no longer accepts a connection from outside the VPC, so migrate, seed and
-- dbcheck run through the explicitly invoked `musclecuties-db-maintenance` function. Each
-- invocation records one row here, so a schema change is attributable without reading
-- CloudWatch logs.
--
-- No EF entity maps to this table, so the model fingerprint is unchanged; dbcheck compares
-- the tables the model declares and does not treat this one as drift.

CREATE TABLE IF NOT EXISTS ops.maintenance_runs (
    run_id uuid PRIMARY KEY,
    command text NOT NULL,
    requested_by text NOT NULL,
    started_at_utc timestamp with time zone NOT NULL,
    finished_at_utc timestamp with time zone NOT NULL DEFAULT now(),
    exit_code integer NOT NULL,
    output text NOT NULL
);

CREATE INDEX IF NOT EXISTS ix_maintenance_runs_started_at_utc
    ON ops.maintenance_runs (started_at_utc DESC);

COMMENT ON TABLE ops.maintenance_runs IS
    'Each explicit invocation of the in-VPC database maintenance function: command, caller, outcome.';
