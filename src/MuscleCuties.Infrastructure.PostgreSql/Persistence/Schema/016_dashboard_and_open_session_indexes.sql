-- Concurrent builds so a deploy never takes a write-blocking lock on these tables. The runner executes this
-- script outside a transaction, one statement at a time, because CREATE INDEX CONCURRENTLY cannot run inside a
-- transaction block and a multi-statement command runs as one. A cancelled build leaves an INVALID index that
-- IF NOT EXISTS would then skip forever, so each index is dropped first; on a completed run every drop is a
-- no-op.

DROP INDEX CONCURRENTLY IF EXISTS app.ix_food_item_entries_owner_live_local_date;
CREATE INDEX CONCURRENTLY IF NOT EXISTS ix_food_item_entries_owner_live_local_date
    ON app.food_item_entries (user_id, local_date)
    WHERE NOT is_deleted;

DROP INDEX CONCURRENTLY IF EXISTS app.ix_logged_meals_owner_date;
CREATE INDEX CONCURRENTLY IF NOT EXISTS ix_logged_meals_owner_date
    ON app.logged_meals (user_id, date);

DROP INDEX CONCURRENTLY IF EXISTS app.ix_workout_session_logs_owner_open_started_at_desc;
CREATE INDEX CONCURRENTLY IF NOT EXISTS ix_workout_session_logs_owner_open_started_at_desc
    ON app.workout_session_logs (user_id, started_at DESC)
    WHERE NOT is_deleted AND completed_at IS NULL;
