-- No default or backfill: pre-existing schedules do not prove how the weekday field was answered.
-- Drain old writers before switching on marker-aware writers or readers. To roll back readers,
-- retain the column and marker-aware writers; do not resume a writer that can leave stale provenance.
ALTER TABLE app.user_profiles
    ADD COLUMN IF NOT EXISTS workout_weekdays_answered boolean;
