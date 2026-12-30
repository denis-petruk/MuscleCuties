using MuscleCuties.Infrastructure.PostgreSql.Persistence;
using Npgsql;
using Xunit;

namespace MuscleCuties.Registration.Integration.Tests;

/// <summary>
/// P17: a populated 022 fixture keeps its ids, restrictions, completed records, active sets and
/// preferences through the 023 repair. dbcheck stays green and a rerun applies nothing.
/// </summary>
public sealed class Stage03aUpgradedFixtureRetentionTests(LegacyRollingPlan022Fixture fx)
    : IClassFixture<LegacyRollingPlan022Fixture>
{
    [PostgresFact]
    public async Task Upgraded_fixture_keeps_ids_restrictions_completed_records_active_sets_and_preferences()
    {
        const int originalExerciseId = 910001, preferredExerciseId = 910002, exerciseId = 910003;
        var db = await fx.Copy();
        try
        {
            var admin = fx.Admin(db);
            var owner = Guid.NewGuid();
            var profile = Guid.NewGuid();
            var injury = Guid.NewGuid();
            var plan = Guid.NewGuid();
            var day = Guid.NewGuid();
            var dayExercise = Guid.NewGuid();
            var workoutLog = Guid.NewGuid();
            var session = Guid.NewGuid();
            var setLog = Guid.NewGuid();
            var preference = Guid.NewGuid();

            await LegacyRollingPlan022Fixture.Execute(admin, """
                INSERT INTO app.users (id, email, credential_type, created_at, updated_at, is_onboarding_complete)
                VALUES ($1, $1::text || '@example.invalid', 'Password', '2026-06-01T09:00:00Z', '2026-06-01T09:00:00Z', true)
                """, owner);
            await LegacyRollingPlan022Fixture.Execute(admin, """
                INSERT INTO catalog.exercises (id, seed_code, code, name, description, primary_muscle, joint_areas, is_injury_friendly)
                VALUES ($1, 'p17-synthetic', 'P17-SYNTHETIC', 'Synthetic press', 'Synthetic P17 fixture', 'Chest', 'Shoulder', true)
                """, exerciseId);
            await LegacyRollingPlan022Fixture.Execute(admin, """
                INSERT INTO catalog.workout_exercise_definitions
                    (id, seed_code, name, pattern, required_equipment, long_length_loaded, fatigue_cost, skill_demand,
                     setup_seconds, seconds_per_rep, eligible_for_hi_block, unilateral_doubles_time, is_bodyweight,
                     contraindications, preferred_for, supine_or_prone, valsalva_demand)
                VALUES ($1, 'p17-def-a', 'Synthetic press', 'HorizontalPush', 'Machine', 1, 2, 1, 30, 3,
                        false, false, false, '', 'None', 0, 0),
                       ($2, 'p17-def-b', 'Synthetic row', 'HorizontalPull', 'Machine', 1, 2, 1, 30, 3,
                        false, false, false, '', 'None', 0, 0)
                """, originalExerciseId, preferredExerciseId);
            await LegacyRollingPlan022Fixture.Execute(admin, """
                INSERT INTO app.user_profiles
                    (id, user_id, name, date_of_birth, height, weight, goal, weight_goal_pace,
                     training_experience_level, workout_days_per_week, available_workout_weekdays_json, cycle_length,
                     dietary_tags, activity_session_durations_json, requested_activity_sessions_per_week_json,
                     excluded_strength_exercise_ids_json, equipment_level, phase_baselines_json,
                     preferred_workout_activity_types, unit_system, body_weight_unit, food_mass_unit, height_unit,
                     distance_unit, energy_unit, nutrition_goals_json, reproductive_context_json, profile_image_path,
                     concurrency_version, updated_at, glute_focus, workout_weekdays_answered)
                VALUES ($1, $2, 'P17 Retained', '1990-01-01', 170, 65, 'MaintainHealth', 'Steady', 'Beginner',
                        3, '["Monday","Wednesday","Friday"]', 28, 'None', '{"GeneralStrength":45}', '{}',
                        '[910003]', 'HomeDumbbellsBands', '{}', '8', 'Metric', 'kg', 'g', 'cm', 'km', 'kcal',
                        '{}', '{}', '', 4, '2026-06-01T09:00:00Z', false, true)
                """, profile, owner);
            await LegacyRollingPlan022Fixture.Execute(admin, """
                INSERT INTO app.workout_injury_logs
                    (id, user_id, site_flag, status, since, pain, worsening_trigger, date, created_at)
                VALUES ($1, $2, 2, 'Active', '2026-05-01', 4, 'None', '2026-06-01', '2026-06-01T09:00:00Z')
                """, injury, owner);
            await LegacyRollingPlan022Fixture.Execute(admin, """
                INSERT INTO app.workout_plans (id, user_id, name, is_active, created_at)
                VALUES ($1, $2, 'P17 plan', true, '2026-06-01T09:00:00Z')
                """, plan, owner);
            await LegacyRollingPlan022Fixture.Execute(admin, """
                INSERT INTO app.workout_days (id, user_id, workout_plan_id, day_of_week, workout_type, name, week_index, date)
                VALUES ($1, $2, $3, 1, 'Strength', 'P17 day A', 1, '2026-06-01')
                """, day, owner, plan);
            await LegacyRollingPlan022Fixture.Execute(admin, """
                INSERT INTO app.workout_day_exercises
                    (id, user_id, workout_day_id, exercise_id, sets, optional_sets, reps, is_optional, is_removed_by_readiness)
                VALUES ($1, $2, $3, $4, 3, 0, 10, false, false)
                """, dayExercise, owner, day, exerciseId);
            await LegacyRollingPlan022Fixture.Execute(admin, """
                INSERT INTO app.workout_logs (id, user_id, workout_day_id, date, completion_percent, notes, created_at)
                VALUES ($1, $2, $3, '2026-06-01', 100, 'P17 retained', '2026-06-01T09:30:00Z')
                """, workoutLog, owner, day);
            await LegacyRollingPlan022Fixture.Execute(admin, """
                INSERT INTO app.workout_session_logs
                    (id, user_id, planned_workout_day_id, planned_local_date, planned_time_zone_id,
                     planned_time_zone_version, workout_name, started_at, completed_at, confirmed_active_seconds,
                     timing_interval_confirmed_seconds, total_duration_seconds, total_volume_kg, is_deleted,
                     created_at, updated_at)
                VALUES ($1, $2, $3, '2026-06-01', 'UTC', 1, 'P17 day A', '2026-06-01T09:00:00Z',
                        '2026-06-01T09:30:00Z', 600, 600, 600, 100, false, '2026-06-01T09:00:00Z',
                        '2026-06-01T09:30:00Z')
                """, session, owner, day);
            await LegacyRollingPlan022Fixture.Execute(admin, """
                INSERT INTO app.exercise_set_logs
                    (id, user_id, workout_session_log_id, exercise_id, exercise_name, set_number, weight_kg,
                     reps_completed, is_warmup, rest_time_seconds, technique_acceptable, is_observed, is_deleted,
                     created_at, updated_at)
                VALUES ($1, $2, $3, 'P17-SYNTHETIC', 'Synthetic press', 1, 20, 10, false, 60, true, true, false,
                        '2026-06-01T09:05:00Z', '2026-06-01T09:05:00Z')
                """, setLog, owner, session);
            await LegacyRollingPlan022Fixture.Execute(admin, """
                INSERT INTO app.user_exercise_preferences (id, user_id, original_exercise_id, preferred_exercise_id, created_at)
                VALUES ($1, $2, $3, $4, '2026-06-01T09:00:00Z')
                """, preference, owner, originalExerciseId, preferredExerciseId);

            var before = await Retained(admin, owner, exerciseId, originalExerciseId, preferredExerciseId);
            Assert.Contains("profile|", before);
            Assert.Contains("set|", before);

            var install = await fx.Migrate(db);
            Assert.Equal(PostgresSchemaMigrations.Scripts.Count(script => script.Version > 22), install.MigrationsApplied);
            Assert.Equal(PostgresSchemaMigrations.Scripts[^1].Version, install.CurrentVersion);
            var check = await fx.DbCheck(db);
            Assert.True(check.IsCompatible, string.Join("; ", check.Details));
            Assert.Equal(before, await Retained(admin, owner, exerciseId, originalExerciseId, preferredExerciseId));

            Assert.Equal(1L, await Count(admin,
                "SELECT count(*) FROM app.workout_logs WHERE id = $1 AND completion_percent = 100 AND notes = 'P17 retained'", workoutLog));
            Assert.Equal(1L, await Count(admin,
                "SELECT count(*) FROM app.exercise_set_logs WHERE id = $1 AND reps_completed = 10 AND is_observed", setLog));
            Assert.Equal(1L, await Count(admin,
                "SELECT count(*) FROM app.workout_injury_logs WHERE id = $1 AND date = '2026-06-01' AND pain = 4", injury));
            Assert.Equal(1L, await Count(admin,
                "SELECT count(*) FROM app.user_profiles WHERE id = $1 AND excluded_strength_exercise_ids_json = '[910003]'::jsonb AND activity_session_durations_json->>'GeneralStrength' = '45'", profile));
            Assert.Equal(1L, await Count(admin,
                "SELECT count(*) FROM app.user_exercise_preferences WHERE id = $1 AND original_exercise_id = 910001 AND preferred_exercise_id = 910002", preference));

            var rerun = await fx.Migrate(db);
            Assert.Equal(0, rerun.MigrationsApplied);
            Assert.True((await fx.DbCheck(db)).IsCompatible);
            Assert.Equal(before, await Retained(admin, owner, exerciseId, originalExerciseId, preferredExerciseId));
        }
        finally
        {
            NpgsqlConnection.ClearAllPools();
            await fx.Drop(db);
        }
    }

    private static async Task<long> Count(string admin, string sql, params object[] args)
    {
        await using var connection = new NpgsqlConnection(admin);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var value in args) command.Parameters.Add(new NpgsqlParameter { Value = value });
        return Convert.ToInt64(await command.ExecuteScalarAsync() ?? 0L);
    }

    /// <summary>Row-content digests for the retained fixture and the three 021 relations outside the owner rows.</summary>
    private static async Task<string> Retained(string admin, Guid owner, int exerciseId, int originalExerciseId, int preferredExerciseId)
    {
        await using var connection = new NpgsqlConnection(admin);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("""
            SELECT concat_ws(E'\n',
                (SELECT 'profile|' || md5(t::text) FROM app.user_profiles t WHERE t.user_id = $1),
                (SELECT 'injury|' || md5(t::text) FROM app.workout_injury_logs t WHERE t.user_id = $1),
                (SELECT 'plan|' || md5(t::text) FROM app.workout_plans t WHERE t.user_id = $1),
                (SELECT 'day|' || md5(t::text) FROM app.workout_days t WHERE t.user_id = $1),
                (SELECT 'dayExercise|' || md5(t::text) FROM app.workout_day_exercises t WHERE t.user_id = $1),
                (SELECT 'workoutLog|' || md5(t::text) FROM app.workout_logs t WHERE t.user_id = $1),
                (SELECT 'session|' || md5(t::text) FROM app.workout_session_logs t WHERE t.user_id = $1),
                (SELECT 'set|' || md5(t::text) FROM app.exercise_set_logs t WHERE t.user_id = $1),
                (SELECT 'preference|' || md5(t::text) FROM app.user_exercise_preferences t WHERE t.user_id = $1),
                (SELECT 'exercise|' || md5(t::text) FROM catalog.exercises t WHERE t.id = $2),
                (SELECT 'definitions|' || count(*)::text FROM catalog.workout_exercise_definitions t WHERE t.id IN ($3, $4)),
                (SELECT 'overrides|' || count(*)::text || '|' || md5(string_agg(t::text, '|' ORDER BY t.id)) FROM app.workout_plan_occurrence_overrides t),
                (SELECT 'commands|' || count(*)::text || '|' || md5(string_agg(t::text, '|' ORDER BY t.id)) FROM app.workout_plan_resolve_commands t),
                (SELECT 'snapshots|' || count(*)::text || '|' || md5(string_agg(t::text, '|' ORDER BY t.id)) FROM app.workout_plan_snapshots t))
            """, connection);
        foreach (var value in new object[] { owner, exerciseId, originalExerciseId, preferredExerciseId })
            command.Parameters.Add(new NpgsqlParameter { Value = value });
        return (string)(await command.ExecuteScalarAsync())!;
    }
}
