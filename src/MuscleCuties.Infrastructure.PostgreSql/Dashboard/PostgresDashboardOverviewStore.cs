using MuscleCuties.Infrastructure.PostgreSql.Workout.Planning;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Npgsql;
using System.Data.Common;
using MuscleCuties.Core.Domain.Cycle;
using MuscleCuties.Core.Domain.Dashboard;
using MuscleCuties.Core.Domain.Health;
using MuscleCuties.Core.Domain.Nutrition;
using MuscleCuties.Core.Domain.Workout;
using MuscleCuties.Infrastructure.PostgreSql.Workout;
using MuscleCuties.Core.Domain.Workout.Planning;
using MuscleCuties.Core.Models.Enums.Cycle;
using MuscleCuties.Core.Models.Enums.Users;
using MuscleCuties.Core.Models.Enums.Workout;
using MuscleCuties.Infrastructure.PostgreSql.Workout.Session;
using MuscleCuties.UseCases.Features.Cycle.History;
using MuscleCuties.UseCases.Features.Dashboard.CheckIn;
using MuscleCuties.UseCases.Features.Dashboard.Overview;
using MuscleCuties.UseCases.Features.Dashboard.Overview.Contracts;
using MuscleCuties.UseCases.Features.Nutrition.Targets;
using CycleObservation = MuscleCuties.Core.Domain.Cycle.CycleObservation;

namespace MuscleCuties.Infrastructure.PostgreSql.Dashboard;

/// <summary>The dashboard's single read: today's figures assembled from the profile, readiness, cycle and nutrition rows.</summary>
public sealed class PostgresDashboardOverviewStore(
    PostgresDbContext dbContext,
    IServerNutritionTargetProjectionStore targetStore,
    TimeProvider timeProvider) : IServerDashboardOverviewStore
{
    private const int DefaultCycleLengthDays = 28;
    /// <summary>Streaks read this many recent days; a longer run is re-read in full (exact, see ResolveNutritionStreakAsync).</summary>
    private const int StreakWindowDays = 400;
    private const int UnknownCycleLength = 0;
    private const int DefaultWorkoutDaysPerWeek = 3;
    private const int TrendWindowDays = 13;
    private const int WeeklyWeightLookbackDays = 84;
    private const int WorkoutProgressLookbackDays = 90;
    private const int InclusiveRangeDayAdjustment = 1;
    private const int DaysInAWeek = 7;
    private const int MondayOffsetAdjustment = 6;
    private const double GridWeekDivisor = 7.0;
    private const float MillilitersPerLiter = 1000f;

    /// <summary>Loads the dashboard overview for the day.</summary>
    public async Task<DashboardOverviewResponse> LoadOverviewAsync(
        Guid userId,
        DateOnly today,
        string? timeZoneId = null,
        CancellationToken cancellationToken = default) =>
        await dbContext.Database.CreateExecutionStrategy().ExecuteAsync<DashboardOverviewResponse>(async () =>
        {
            var targets = await targetStore.LoadAsync(userId, today, cancellationToken).ConfigureAwait(false);

            dbContext.ChangeTracker.Clear();
            await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken)
                .ConfigureAwait(false);
            await PostgresTenantContext.SetForCurrentTransactionAsync(dbContext, userId, cancellationToken)
                .ConfigureAwait(false);

            // Every independent read of this overview travels in one batch round trip (see LoadReadsAsync).
            var reads = await LoadReadsAsync(dbContext, userId, today, cancellationToken).ConfigureAwait(false);
            var user = reads.User;
            var profile = reads.Profile;

            var displayName = ResolveFirstName(profile?.Name ?? user?.Username ?? "Athlete");

            // 1. Cycle & Prediction
            var cycles = reads.Cycles;

            var coreHistory = cycles.Select(c => new CycleObservation(
                c.StartDate.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified),
                c.EndDate?.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified),
                c.CycleLength)).ToArray();

            var latestCycle = cycles.LastOrDefault();
            var activeCycle = latestCycle is not null && (latestCycle.EndDate is null || latestCycle.EndDate > today)
                ? new CycleObservation(
                    latestCycle.StartDate.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified),
                    latestCycle.EndDate?.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified),
                    latestCycle.CycleLength)
                : null;

            var phaseLogs = CycleHistoryUseCase.ToPhaseObservations(reads.PhaseLogs);
            var cycleLength = profile?.CycleLength > 0 ? profile.CycleLength : DefaultCycleLengthDays;
            if (activeCycle is null && coreHistory.Length == 0 && phaseLogs.Count > 0)
            {
                var onboardingAnchor = phaseLogs[^1];
                // The onboarding quiz phase is the first captured observation: it anchors the first
                // cycle so the dashboard counts days from the phase the user selected.
                var impliedStart = CyclePhaseRule.GetImpliedCycleStart(
                    onboardingAnchor.Phase,
                    DateOnly.FromDateTime(onboardingAnchor.LoggedAt),
                    cycleLength);
                activeCycle = new CycleObservation(
                    impliedStart.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified),
                    null,
                    UnknownCycleLength);
                coreHistory = [activeCycle];
            }

            var cycleEstimate = CyclePredictionDomainRule.CreatePrediction(
                activeCycle,
                coreHistory,
                cycleLength,
                today.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified),
                phaseLogs);

            var profilePhase = Enum.TryParse<CyclePhase>(profile?.CurrentCyclePhase, true, out var parsedProfilePhase)
                ? parsedProfilePhase
                : CyclePhase.Unknown;
            var currentPhase = DashboardPhaseSelectionRule.Resolve(cycleEstimate.CurrentPhase, profilePhase);
            var hasProfilePhase = cycleEstimate.CurrentPhase == CyclePhase.Unknown &&
                                  currentPhase != CyclePhase.Unknown;
            var predictionSource = hasProfilePhase ? "profile phase" : cycleEstimate.PredictionSource;
            var hasActiveCycle = activeCycle is not null;
            var currentCycleStartDate = activeCycle?.StartDate is { } activeStart
                ? DateOnly.FromDateTime(activeStart)
                : latestCycle?.StartDate;
            var currentCycleDay = cycleEstimate.CurrentDay;
            var predictedCycleLength = cycleEstimate.PredictedCycleLength;
            var daysUntilPeriod = cycleEstimate.DaysUntilPeriod;
            var cycleCount = cycles.Count;

            // 2. Daily Readiness Check-In & Trends
            var checkIns = reads.Readiness;

            var todayCheckIn = checkIns.FirstOrDefault(l => l.Date == today);
            var needsDailyCheckIn = todayCheckIn is null;

            var trendObservations = checkIns
                .Select(l => new DashboardTrendObservation(l.Date, (double?)l.WeightKg, l.ReadinessScore))
                .ToList();

            var trendPoints = DashboardTrendRule.Build(trendObservations, today)
                .Select(p => new DashboardTrendPointDto(p.Date, p.SmoothedWeightKg, p.ReadinessScore))
                .ToList();

            // 3. Nutrition Consumed & Targets
            var waterIntakeMl = reads.WaterIntakeMl;

            // Consumed food comes from the same sources as the Nutrition tab (food snapshots + logged meals,
            // meal rows scaled by grams per 100 g). The daily log is used only for water, so Today and Nutrition agree.
            var foodEntries = reads.TodayFood;
            float consumedCalories = (float)foodEntries.Sum(e => e.Calories);
            float consumedProtein = (float)foodEntries.Sum(e => e.Protein);
            float consumedCarbs = (float)foodEntries.Sum(e => e.Carbs);
            float consumedFats = (float)foodEntries.Sum(e => e.Fat);

            foreach (var row in reads.TodayCatalogMeals.Concat(reads.TodayUserMeals))
            {
                var factor = (float)row.Grams / 100f;
                consumedCalories += row.Calories * factor;
                consumedProtein += row.Protein * factor;
                consumedCarbs += row.Carbs * factor;
                consumedFats += row.Fats * factor;
            }

            var hydrationConsumed = waterIntakeMl is { } water
                ? $"{water / MillilitersPerLiter:F1} L"
                : "0.0 L";

            // 4. Streaks
            // The requested zone decides which local day a workout instant belongs to (H1).
            var localZone = ResolveTimeZone(timeZoneId);
            var nutritionStreakDays = await ResolveNutritionStreakAsync(userId, today, reads, cancellationToken)
                .ConfigureAwait(false);
            var workoutStreakDays = await ResolveWorkoutStreakAsync(userId, today, localZone, reads, cancellationToken)
                .ConfigureAwait(false);

            // 5. Active Injuries
            var hasActiveInjuries = reads.HasActiveInjuries;

            // 6. Today's Photo
            var hasTodayPhoto = reads.HasTodayPhoto;

            // 7. Workout Summary for Today
            var (workoutTitle, workoutSubtitle, workoutDurationText, workoutExercisesCount,
                 workoutIntensity, sessionProgressText, workoutActivityTag, workoutDayId,
                 activitySections) = await ResolveWorkoutSummaryAsync(userId, today, localZone, cancellationToken)
                .ConfigureAwait(false);

            // 8. Support Summary via Pure Domain Rule
            var calorieProgress = targets.Calories > 0
                ? Math.Clamp(consumedCalories / targets.Calories, 0f, 1f)
                : 0f;

            var cycleMetrics = new DashboardCycleMetrics(
                hasActiveCycle,
                daysUntilPeriod <= 0,
                cycleEstimate.PredictedNextPeriodDate is { } np ? DateOnly.FromDateTime(np) : null,
                cycleEstimate.PredictedOvulationDate is { } no ? DateOnly.FromDateTime(no) : null,
                currentCycleDay,
                predictedCycleLength,
                daysUntilPeriod);

            var supportResult = DashboardSupportRule.Build(
                cycleMetrics,
                currentPhase,
                calorieProgress,
                (float?)profile?.Weight,
                profile?.WorkoutDaysPerWeek ?? DefaultWorkoutDaysPerWeek,
                sessionProgressText,
                health: null,
                recordedReadinessScore: todayCheckIn?.ReadinessScore,
                hasActiveInjury: hasActiveInjuries,
                localSteps: todayCheckIn?.StepsYesterday ?? todayCheckIn?.Steps7dAvg,
                localAverageSleepHours: (double?)todayCheckIn?.SleepHours);

            var (weeklyNutrition, weeklyWeights, workoutProgress) = LoadTrendSummaries(today, reads);

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);

            return new DashboardOverviewResponse(
                displayName,
                currentPhase.ToString(),
                predictionSource,
                hasActiveCycle,
                currentCycleStartDate,
                currentCycleDay,
                predictedCycleLength,
                daysUntilPeriod,
                cycleCount,
                needsDailyCheckIn,
                hasActiveInjuries,
                consumedCalories,
                consumedCarbs,
                consumedFats,
                consumedProtein,
                targets.Calories,
                targets.Carbs,
                targets.Fats,
                targets.Protein,
                workoutStreakDays,
                nutritionStreakDays,
                hasTodayPhoto,
                supportResult.CycleInsightText,
                hydrationConsumed,
                supportResult.HydrationTarget,
                supportResult.SleepGoal,
                supportResult.ReadinessScore,
                supportResult.ReadinessLabel,
                supportResult.RecoveryScore,
                supportResult.RecoveryLabel,
                workoutTitle,
                workoutSubtitle,
                workoutDurationText,
                workoutExercisesCount,
                workoutIntensity,
                sessionProgressText,
                workoutActivityTag,
                workoutDayId,
                activitySections,
                trendPoints,
                weeklyNutrition,
                weeklyWeights,
                workoutProgress,
                todayCheckIn is null ? null : TodayReadinessCheckInMapper.Map(
                    todayCheckIn.PlanningSleepQuality,
                    todayCheckIn.Energy,
                    todayCheckIn.PlanningStress,
                    todayCheckIn.Date,
                    todayCheckIn.PlanningTimeZoneId,
                    todayCheckIn.PlanningRecordedAtUtc is { } recorded
                        ? new DateTimeOffset(DateTime.SpecifyKind(recorded, DateTimeKind.Utc))
                        : null,
                    todayCheckIn.PlanningRevision,
                    timeProvider.GetUtcNow(),
                    timeZoneId,
                    todayCheckIn.PlanningFatigue));
        }).ConfigureAwait(false);

    /// <summary>Trend cards from the rows already read in the overview batch; same aggregation as before.</summary>
    private static (DashboardWeeklyNutritionDto?, IReadOnlyList<DashboardWeeklyWeightDto>,
        DashboardWorkoutProgressDto) LoadTrendSummaries(DateOnly today, DashboardReads reads)
    {
        var weekStart = DashboardTrendSummaryRule.StartOfWeek(today);
        // The daily log row is created with zero totals on the first save, so its stored totals are
        // not a nutrition source. Food entries and logged meals are the sources the Today card and
        // the Nutrition tab sum, so the week's nutrition agrees with them.
        var nutritionObservations = reads.WeekFood
            .Select(row => new DashboardNutritionObservation(row.LocalDate,
                (double)row.Calories, (double)row.Protein, (double)row.Carbs, (double)row.Fat, false))
            .ToList();
        foreach (var row in reads.WeekCatalogMeals.Concat(reads.WeekUserMeals))
        {
            var factor = (double)row.Grams / 100d;
            nutritionObservations.Add(new DashboardNutritionObservation(row.MealDate,
                row.Calories * factor, row.Protein * factor, row.Carbs * factor, row.Fats * factor, false));
        }
        var weeklyTotals = DashboardTrendSummaryRule.BuildWeeklyNutrition(nutritionObservations, today);
        var weeklyNutrition = weeklyTotals is null ? null : new DashboardWeeklyNutritionDto(
            weeklyTotals.WeekStart, weeklyTotals.Calories, weeklyTotals.ProteinGrams,
            weeklyTotals.CarbsGrams, weeklyTotals.FatGrams);

        var weeklyWeights = DashboardTrendSummaryRule.BuildWeeklyWeights(
                reads.Weights.Select(row => new DashboardWeightObservation(row.Date, (double)row.WeightKg!.Value)),
                today)
            .Select(row => new DashboardWeeklyWeightDto(row.WeekStart, row.WeightKg))
            .ToArray();

        var activeSessionIds = reads.WorkoutSets.Select(row => row.WorkoutSessionLogId).ToHashSet();
        var workoutObservations = reads.WorkoutSessions
            .Where(row => activeSessionIds.Contains(row.Id))
            .Select(row => new DashboardWorkoutProgressObservation(false, null,
                (double)row.TotalVolumeKg, row.TotalDurationSeconds, null, null))
            .Concat(reads.WorkoutSets.Select(row => new DashboardWorkoutProgressObservation(false,
                (double)row.WeightKg, null, null, null, null, row.ExerciseName)))
            .ToList();
        workoutObservations.AddRange(reads.ExerciseRows.Select(row => new DashboardWorkoutProgressObservation(
            row.WorkoutType.Equals("Rest", StringComparison.OrdinalIgnoreCase) ||
            row.WorkoutType.Equals("Recovery", StringComparison.OrdinalIgnoreCase),
            row.WeightKg is { } weight ? (double)weight : null,
            null,
            row.CompletedDurationSeconds,
            row.DistanceKm is { } distance ? (double)distance : null,
            row.PaceSecondsPerKm,
            row.ExerciseName)));
        var progress = DashboardTrendSummaryRule.BuildWorkoutProgress(workoutObservations);
        var workoutProgress = new DashboardWorkoutProgressDto(progress.HeaviestLiftKg,
            progress.HighestSessionVolumeKg, progress.LongestSessionMinutes,
            progress.LongestDistanceKm, progress.FastestPaceSecondsPerKm,
            progress.HeaviestLiftExerciseName);

        return (weeklyNutrition, weeklyWeights, workoutProgress);
    }

    /// <summary>
    /// Reads every independent row the overview needs in ONE database round trip: twenty statements sent as one
    /// pipelined batch on the open transaction (same connection, same tenant context), read in order.
    /// Each statement mirrors the query it replaced; the streak windows are described on the resolvers below.
    /// </summary>
    private static async Task<DashboardReads> LoadReadsAsync(
        PostgresDbContext dbContext, Guid userId, DateOnly today, CancellationToken cancellationToken)
    {
        var values = new Dictionary<string, object>(StringComparer.Ordinal)
        {
            ["u"] = userId,
            ["today"] = today,
            ["trendStart"] = today.AddDays(-TrendWindowDays),
            ["removedStart"] = CycleLogRecord.RemovedStartLength,
            ["weekStart"] = DashboardTrendSummaryRule.StartOfWeek(today),
            ["weightStart"] = today.AddDays(-WeeklyWeightLookbackDays),
            ["wStart"] = today.AddDays(InclusiveRangeDayAdjustment - WorkoutProgressLookbackDays),
            ["sessStart"] = today.AddDays(InclusiveRangeDayAdjustment - WorkoutProgressLookbackDays)
                .ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc),
            ["sessEnd"] = today.ToDateTime(TimeOnly.MaxValue, DateTimeKind.Utc),
            ["streakFrom"] = today.AddDays(-StreakWindowDays),
            ["startedFrom"] = today.AddDays(-(StreakWindowDays + 2)).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc),
        };

        var connection = (NpgsqlConnection)dbContext.Database.GetDbConnection();
        var transaction = dbContext.Database.CurrentTransaction is { } current
            ? (NpgsqlTransaction)((IInfrastructure<DbTransaction>)current).Instance
            : null;
        await using var batch = new NpgsqlBatch(connection, transaction);
        void Add(string sql, params string[] names)
        {
            var command = new NpgsqlBatchCommand(sql);
            foreach (var name in names)
                command.Parameters.Add(new NpgsqlParameter(name, values[name]));
            batch.BatchCommands.Add(command);
        }

        const string MealCatalogColumns = """
            m.date AS meal_date, l.grams,
            COALESCE(f.calories, 0.0)::real AS calories, COALESCE(f.protein, 0.0)::real AS protein,
            COALESCE(f.carbs, 0.0)::real AS carbs, COALESCE(f.fats, 0.0)::real AS fats
            """;
        const string MealUserColumns = """
            m.date AS meal_date, l.grams,
            COALESCE(f.calories, 0.0)::real AS calories, COALESCE(f.protein, 0.0)::real AS protein,
            COALESCE(f.carbs, 0.0)::real AS carbs, COALESCE(f.fats, 0.0)::real AS fats
            """;

        Add("""
            SELECT username FROM app.users WHERE id = @u
            """, "u");
        Add("""
            SELECT name, cycle_length, current_cycle_phase, weight, workout_days_per_week
            FROM app.user_profiles WHERE user_id = @u
            """, "u");
        Add("""
            SELECT start_date, end_date, cycle_length FROM app.cycle_logs
            WHERE user_id = @u AND start_date <= @today AND cycle_length <> @removedStart ORDER BY start_date
            """, "u", "today", "removedStart");
        Add("""
            SELECT log.phase, log.local_date FROM app.cycle_phase_logs log
            CROSS JOIN (SELECT max(start_date) AS start_date FROM app.cycle_logs
                WHERE user_id = @u AND start_date <= @today AND cycle_length <> @removedStart) latest
            WHERE log.user_id = @u AND log.local_date <= @today AND
                (log.local_date >= latest.start_date OR (latest.start_date IS NULL AND log.cycle_log_id IS NULL))
            ORDER BY log.local_date, log.id
            """, "u", "today", "removedStart");
        Add("""
            SELECT date, weight_kg, readiness_score, steps_yesterday, steps7d_avg, sleep_hours,
                   planning_sleep_quality, energy, planning_stress, planning_time_zone_id,
                   planning_recorded_at_utc, planning_revision, planning_fatigue
            FROM app.daily_readiness_logs
            WHERE user_id = @u AND date >= @trendStart AND date <= @today ORDER BY date
            """, "u", "trendStart", "today");
        Add("""
            SELECT water_intake_ml FROM app.daily_nutrition_logs
            WHERE user_id = @u AND local_date = @today AND NOT is_deleted
            """, "u", "today");
        Add("""
            SELECT local_date, calories, protein, carbs, fat FROM app.food_item_entries
            WHERE user_id = @u AND NOT is_deleted AND local_date = @today
            """, "u", "today");
        Add($"""
            SELECT {MealCatalogColumns} FROM app.logged_meal_entries AS l
            INNER JOIN app.logged_meals AS m ON m.user_id = l.user_id AND m.id = l.logged_meal_id
            INNER JOIN catalog.food_items AS f ON l.catalog_food_item_id = f.id
            WHERE l.user_id = @u AND m.date = @today
            """, "u", "today");
        Add($"""
            SELECT {MealUserColumns} FROM app.logged_meal_entries AS l
            INNER JOIN app.logged_meals AS m ON m.user_id = l.user_id AND m.id = l.logged_meal_id
            INNER JOIN app.user_food_items AS f ON l.user_id = f.user_id AND l.user_food_item_id = f.id
            WHERE l.user_id = @u AND m.date = @today
            """, "u", "today");
        Add("""
            SELECT local_date, calories, protein, carbs, fat FROM app.food_item_entries
            WHERE user_id = @u AND NOT is_deleted AND local_date >= @weekStart AND local_date <= @today
            """, "u", "weekStart", "today");
        Add($"""
            SELECT {MealCatalogColumns} FROM app.logged_meal_entries AS l
            INNER JOIN app.logged_meals AS m ON m.user_id = l.user_id AND m.id = l.logged_meal_id
            INNER JOIN catalog.food_items AS f ON l.catalog_food_item_id = f.id
            WHERE l.user_id = @u AND m.date >= @weekStart AND m.date <= @today
            """, "u", "weekStart", "today");
        Add($"""
            SELECT {MealUserColumns} FROM app.logged_meal_entries AS l
            INNER JOIN app.logged_meals AS m ON m.user_id = l.user_id AND m.id = l.logged_meal_id
            INNER JOIN app.user_food_items AS f ON l.user_id = f.user_id AND l.user_food_item_id = f.id
            WHERE l.user_id = @u AND m.date >= @weekStart AND m.date <= @today
            """, "u", "weekStart", "today");
        Add("""
            SELECT date, weight_kg FROM app.daily_readiness_logs
            WHERE user_id = @u AND date >= @weightStart AND date <= @today AND weight_kg IS NOT NULL ORDER BY date
            """, "u", "weightStart", "today");
        Add("""
            SELECT id, total_duration_seconds, total_volume_kg FROM app.workout_session_logs
            WHERE user_id = @u AND NOT is_deleted AND completed_at IS NOT NULL
              AND started_at >= @sessStart AND started_at <= @sessEnd
            """, "u", "sessStart", "sessEnd");
        Add("""
            SELECT workout_session_log_id, weight_kg, exercise_name FROM app.exercise_set_logs
            WHERE user_id = @u AND NOT is_deleted AND NOT is_warmup
              AND workout_session_log_id IN (
                  SELECT w.id FROM app.workout_session_logs AS w
                  WHERE w.user_id = @u AND NOT w.is_deleted AND w.completed_at IS NOT NULL
                    AND w.started_at >= @sessStart AND w.started_at <= @sessEnd)
            """, "u", "sessStart", "sessEnd");
        Add("""
            SELECT d.workout_type, e.weight_kg, e.completed_duration_seconds, e.distance_km,
                   e.pace_seconds_per_km, c.name
            FROM app.workout_exercise_logs AS e
            INNER JOIN app.workout_logs AS l ON e.workout_log_id = l.id
            INNER JOIN app.workout_days AS d ON l.workout_day_id = d.id
            LEFT JOIN catalog.exercises AS c ON e.exercise_id = c.id
            WHERE e.user_id = @u AND l.user_id = @u AND d.user_id = @u
              AND l.date >= @wStart AND l.date <= @today
            """, "u", "wStart", "today");
        // Streak windows: the last StreakWindowDays days only; a run that reaches the window edge is re-read in full.
        Add("""
            SELECT local_date FROM app.daily_nutrition_logs
            WHERE user_id = @u AND NOT is_deleted AND local_date <= @today AND total_calories > 0
              AND local_date >= @streakFrom
            UNION
            SELECT local_date FROM app.food_item_entries
            WHERE user_id = @u AND NOT is_deleted AND local_date <= @today AND local_date >= @streakFrom
            """, "u", "today", "streakFrom");
        Add("""
            SELECT started_at FROM app.workout_session_logs
            WHERE user_id = @u AND NOT is_deleted AND completed_at IS NOT NULL AND started_at >= @startedFrom
            """, "u", "startedFrom");
        Add("""
            SELECT EXISTS (SELECT 1 FROM app.workout_injury_logs WHERE user_id = @u AND status <> 'Cleared')
            """, "u");
        Add("""
            SELECT EXISTS (SELECT 1 FROM app.photo_journey_entries WHERE user_id = @u AND date = @today)
            """, "u", "today");

        await using var reader = await batch.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);

        var users = await ReadRowsAsync(reader, r => new DashboardUserRow(OptString(r, 0)), cancellationToken);
        var profiles = await ReadRowsAsync(reader, r => new DashboardProfileRow(r.GetString(0), r.GetInt32(1),
            OptString(r, 2), r.GetDecimal(3), r.GetInt32(4)), cancellationToken);
        var cycles = await ReadRowsAsync(reader, r => new DashboardCycleRow(r.GetFieldValue<DateOnly>(0),
            r.IsDBNull(1) ? null : r.GetFieldValue<DateOnly>(1), r.GetInt32(2)), cancellationToken);
        var phases = await ReadRowsAsync(reader, r => new CycleManualPhaseLog(r.GetString(0),
            r.GetFieldValue<DateOnly>(1)), cancellationToken);
        var readiness = await ReadRowsAsync(reader, r => new DashboardReadinessRow(
            r.GetFieldValue<DateOnly>(0), OptDecimal(r, 1), r.GetInt32(2), OptInt(r, 3), OptInt(r, 4),
            OptDecimal(r, 5), OptInt(r, 6), OptInt(r, 7), OptInt(r, 8), OptString(r, 9),
            r.IsDBNull(10) ? null : r.GetFieldValue<DateTime>(10), r.GetInt64(11), OptInt(r, 12)), cancellationToken);
        var water = await ReadRowsAsync(reader, r => r.GetInt32(0), cancellationToken);
        var todayFood = await ReadRowsAsync(reader, ReadFood, cancellationToken);
        var todayCatalog = await ReadRowsAsync(reader, ReadMeal, cancellationToken);
        var todayUser = await ReadRowsAsync(reader, ReadMeal, cancellationToken);
        var weekFood = await ReadRowsAsync(reader, ReadFood, cancellationToken);
        var weekCatalog = await ReadRowsAsync(reader, ReadMeal, cancellationToken);
        var weekUser = await ReadRowsAsync(reader, ReadMeal, cancellationToken);
        var weights = await ReadRowsAsync(reader, r => new DashboardWeightRow(r.GetFieldValue<DateOnly>(0),
            OptDecimal(r, 1)), cancellationToken);
        var sessions = await ReadRowsAsync(reader, r => new DashboardSessionRow(r.GetGuid(0), r.GetInt32(1),
            r.GetDecimal(2)), cancellationToken);
        var sets = await ReadRowsAsync(reader, r => new DashboardSetRow(r.GetGuid(0), r.GetDecimal(1),
            r.GetString(2)), cancellationToken);
        var exercises = await ReadRowsAsync(reader, r => new DashboardExerciseRow(r.GetString(0),
            OptDecimal(r, 1), OptInt(r, 2), OptDecimal(r, 3), OptInt(r, 4), OptString(r, 5)), cancellationToken);
        var nutritionDates = await ReadRowsAsync(reader, r => r.GetFieldValue<DateOnly>(0), cancellationToken);
        var startedAt = await ReadRowsAsync(reader, r => r.GetFieldValue<DateTime>(0), cancellationToken);
        var injuries = await ReadRowsAsync(reader, r => r.GetBoolean(0), cancellationToken);
        var photos = await ReadRowsAsync(reader, r => r.GetBoolean(0), cancellationToken);

        return new DashboardReads(
            SingleOrNull(users, "username"),
            SingleOrNull(profiles, "user profile"),
            cycles,
            phases,
            readiness,
            SingleOrNull(water, "daily nutrition log"),
            todayFood,
            todayCatalog,
            todayUser,
            injuries.Count > 0 && injuries[0],
            photos.Count > 0 && photos[0],
            weekFood,
            weekCatalog,
            weekUser,
            weights,
            sessions,
            sets,
            exercises,
            new HashSet<DateOnly>(nutritionDates),
            startedAt);

        static DashboardFoodRow ReadFood(DbDataReader r) => new(r.GetFieldValue<DateOnly>(0),
            r.GetDecimal(1), r.GetDecimal(2), r.GetDecimal(3), r.GetDecimal(4));

        static DashboardMealRow ReadMeal(DbDataReader r) => new(r.GetFieldValue<DateOnly>(0), r.GetDecimal(1),
            r.GetFloat(2), r.GetFloat(3), r.GetFloat(4), r.GetFloat(5));
    }

    private static async Task<List<T>> ReadRowsAsync<T>(
        DbDataReader reader, Func<DbDataReader, T> map, CancellationToken cancellationToken)
    {
        var rows = new List<T>();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            rows.Add(map(reader));
        await reader.NextResultAsync(cancellationToken).ConfigureAwait(false);
        return rows;
    }

    private static string? OptString(DbDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal) ? null : reader.GetString(ordinal);

    private static decimal? OptDecimal(DbDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal) ? null : reader.GetDecimal(ordinal);

    private static int? OptInt(DbDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal) ? null : reader.GetInt32(ordinal);

    /// <summary>The single-row reads used SingleOrDefault before; a second row is still an error.</summary>
    private static T? SingleOrNull<T>(IReadOnlyList<T> rows, string what) where T : class
    {
        if (rows.Count > 1)
            throw new InvalidOperationException($"Sequence contains more than one {what}.");
        return rows.Count == 0 ? null : rows[0];
    }

    private static int? SingleOrNull(IReadOnlyList<int> rows, string what)
    {
        if (rows.Count > 1)
            throw new InvalidOperationException($"Sequence contains more than one {what}.");
        return rows.Count == 0 ? null : rows[0];
    }

    /// <summary>
    /// Nutrition streak. The batch holds dates from the last StreakWindowDays only. A run shorter than the window
    /// stops at a missing day inside the window, so the window answers exactly; only a run that reaches the window
    /// edge needs the full history.
    /// </summary>
    private async Task<int> ResolveNutritionStreakAsync(
        Guid userId, DateOnly today, DashboardReads reads, CancellationToken cancellationToken)
    {
        var streak = CountConsecutiveDays(reads.NutritionStreakDates, today);
        return streak < StreakWindowDays
            ? streak
            : await ComputeNutritionStreakAsync(userId, today, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Workout streak over the last StreakWindowDays + 2 UTC days, which covers every local day in the window.</summary>
    private async Task<int> ResolveWorkoutStreakAsync(
        Guid userId, DateOnly today, TimeZoneInfo localZone, DashboardReads reads, CancellationToken cancellationToken)
    {
        // A session belongs to the local day it started in, not the UTC day (H1).
        var dates = reads.WorkoutStartedAtUtc
            .Select(instant => DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(
                DateTime.SpecifyKind(instant, DateTimeKind.Utc), localZone)))
            .Where(date => date <= today)
            .ToHashSet();
        var streak = CountConsecutiveDays(dates, today);
        return streak < StreakWindowDays
            ? streak
            : await ComputeWorkoutStreakAsync(userId, today, localZone, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Everything LoadReadsAsync returns, in the shape the overview code reads it.</summary>
    private sealed record DashboardReads(
        DashboardUserRow? User,
        DashboardProfileRow? Profile,
        IReadOnlyList<DashboardCycleRow> Cycles,
        IReadOnlyList<CycleManualPhaseLog> PhaseLogs,
        IReadOnlyList<DashboardReadinessRow> Readiness,
        int? WaterIntakeMl,
        IReadOnlyList<DashboardFoodRow> TodayFood,
        IReadOnlyList<DashboardMealRow> TodayCatalogMeals,
        IReadOnlyList<DashboardMealRow> TodayUserMeals,
        bool HasActiveInjuries,
        bool HasTodayPhoto,
        IReadOnlyList<DashboardFoodRow> WeekFood,
        IReadOnlyList<DashboardMealRow> WeekCatalogMeals,
        IReadOnlyList<DashboardMealRow> WeekUserMeals,
        IReadOnlyList<DashboardWeightRow> Weights,
        IReadOnlyList<DashboardSessionRow> WorkoutSessions,
        IReadOnlyList<DashboardSetRow> WorkoutSets,
        IReadOnlyList<DashboardExerciseRow> ExerciseRows,
        HashSet<DateOnly> NutritionStreakDates,
        IReadOnlyList<DateTime> WorkoutStartedAtUtc);

    private sealed record DashboardUserRow(string? Username);

    private sealed record DashboardProfileRow(string Name, int CycleLength, string? CurrentCyclePhase,
        decimal Weight, int WorkoutDaysPerWeek);

    private sealed record DashboardCycleRow(DateOnly StartDate, DateOnly? EndDate, int CycleLength);

    private sealed record DashboardReadinessRow(DateOnly Date, decimal? WeightKg, int ReadinessScore,
        int? StepsYesterday, int? Steps7dAvg, decimal? SleepHours, int? PlanningSleepQuality, int? Energy,
        int? PlanningStress, string? PlanningTimeZoneId, DateTime? PlanningRecordedAtUtc, long PlanningRevision,
        int? PlanningFatigue);

    private sealed record DashboardFoodRow(DateOnly LocalDate, decimal Calories, decimal Protein, decimal Carbs,
        decimal Fat);

    /// <summary>One logged-meal ingredient. Calories and macros are per 100 g and already cast to float on the server, as before.</summary>
    private sealed record DashboardMealRow(DateOnly MealDate, decimal Grams, float Calories, float Protein,
        float Carbs, float Fats);

    private sealed record DashboardWeightRow(DateOnly Date, decimal? WeightKg);

    private sealed record DashboardSessionRow(Guid Id, int TotalDurationSeconds, decimal TotalVolumeKg);

    private sealed record DashboardSetRow(Guid WorkoutSessionLogId, decimal WeightKg, string ExerciseName);

    private sealed record DashboardExerciseRow(string WorkoutType, decimal? WeightKg, int? CompletedDurationSeconds,
        decimal? DistanceKm, int? PaceSecondsPerKm, string? ExerciseName);

    /// <summary>Loads the dashboard calendar for a month.</summary>
    public async Task<DashboardCalendarResponse> LoadCalendarAsync(
        Guid userId,
        int year,
        int month,
        DateOnly today,
        CancellationToken cancellationToken = default) =>
        await dbContext.Database.CreateExecutionStrategy().ExecuteAsync<DashboardCalendarResponse>(async () =>
        {
            dbContext.ChangeTracker.Clear();
            await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken)
                .ConfigureAwait(false);
            await PostgresTenantContext.SetForCurrentTransactionAsync(dbContext, userId, cancellationToken)
                .ConfigureAwait(false);

            var startOfMonth = new DateOnly(year, month, 1);
            var daysInMonth = DateTime.DaysInMonth(year, month);
            var offset = ((int)startOfMonth.DayOfWeek + MondayOffsetAdjustment) % DaysInAWeek;
            var cellCount = (int)Math.Ceiling((offset + daysInMonth) / GridWeekDivisor) * DaysInAWeek;
            var startDate = startOfMonth.AddDays(-offset);
            var endDate = startDate.AddDays(cellCount - 1);

            var startDateTime = startDate.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
            var endDateTime = endDate.ToDateTime(TimeOnly.MaxValue, DateTimeKind.Utc);

            var workoutSessions = await dbContext.WorkoutSessionLogs.AsNoTracking()
                .Where(s => s.UserId == userId && !s.IsDeleted && s.CompletedAt != null && s.StartedAt >= startDateTime && s.StartedAt <= endDateTime)
                .Select(s => DateOnly.FromDateTime(s.StartedAt))
                .Distinct()
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);

            var workoutSet = new HashSet<DateOnly>(workoutSessions);

            var loggedMealDates = dbContext.LoggedMeals.AsNoTracking()
                .Where(m => m.UserId == userId && m.Date >= startDate && m.Date <= endDate)
                .Select(m => m.Date);
            var foodDates = dbContext.FoodItemEntries.AsNoTracking()
                .Where(f => f.UserId == userId && !f.IsDeleted && f.LocalDate >= startDate && f.LocalDate <= endDate)
                .Select(f => f.LocalDate);
            var mealDates = await loggedMealDates.Union(foodDates)
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);

            var mealSet = new HashSet<DateOnly>(mealDates);

            var activePlanIds = dbContext.WorkoutPlans.AsNoTracking()
                .Where(p => p.UserId == userId && p.IsActive)
                .OrderByDescending(p => p.CreatedAt)
                .Select(p => p.Id)
                .Take(1);
            var plannedDays = await dbContext.WorkoutDays.AsNoTracking()
                .Where(d => d.UserId == userId && activePlanIds.Contains(d.WorkoutPlanId) && !d.IsRemovedByReadiness)
                .Select(d => d.DayOfWeek)
                .Distinct()
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);
            var plannedDaysSet = new HashSet<int>(plannedDays);

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);

            var days = new List<DashboardCalendarDayDto>(cellCount);
            for (var i = 0; i < cellCount; i++)
            {
                var date = startDate.AddDays(i);
                var isCurrentMonth = date.Month == month && date.Year == year;
                var isToday = date == today;
                var hasWorkout = workoutSet.Contains(date);
                var hasMealLogged = mealSet.Contains(date);
                var hasPlannedWorkout = isCurrentMonth &&
                                        plannedDaysSet.Contains((int)date.DayOfWeek) &&
                                        !hasWorkout &&
                                        date >= today;

                days.Add(new DashboardCalendarDayDto(
                    date,
                    isCurrentMonth,
                    isToday,
                    hasWorkout,
                    hasPlannedWorkout,
                    hasMealLogged));
            }

            return new DashboardCalendarResponse(days);
        }).ConfigureAwait(false);

    /// <summary>Counts the days the user logged nutrition without a break.</summary>
    private async Task<int> ComputeNutritionStreakAsync(
        Guid userId,
        DateOnly today,
        CancellationToken cancellationToken)
    {
        var nutritionDates = dbContext.DailyNutritionLogs.AsNoTracking()
            .Where(l => l.UserId == userId && !l.IsDeleted && l.LocalDate <= today && l.TotalCalories > 0)
            .Select(l => l.LocalDate);
        var foodDates = dbContext.FoodItemEntries.AsNoTracking()
            .Where(e => e.UserId == userId && !e.IsDeleted && e.LocalDate <= today)
            .Select(e => e.LocalDate);
        var dates = await nutritionDates.Union(foodDates)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        return CountConsecutiveDays(new HashSet<DateOnly>(dates), today);
    }

    /// <summary>Counts the days the user trained without a break.</summary>
    private async Task<int> ComputeWorkoutStreakAsync(
        Guid userId,
        DateOnly today,
        TimeZoneInfo localZone,
        CancellationToken cancellationToken)
    {
        var startedAtUtc = await dbContext.WorkoutSessionLogs.AsNoTracking()
            .Where(s => s.UserId == userId && !s.IsDeleted && s.CompletedAt != null)
            .Select(s => s.StartedAt)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        // A session belongs to the local day it started in, not the UTC day (H1).
        var allDates = startedAtUtc
            .Select(instant => DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(
                DateTime.SpecifyKind(instant, DateTimeKind.Utc), localZone)))
            .Where(date => date <= today)
            .ToHashSet();
        return CountConsecutiveDays(allDates, today);
    }

    /// <summary>Counts consecutive active days ending today or yesterday.</summary>
    private static int CountConsecutiveDays(HashSet<DateOnly> dates, DateOnly today)
    {
        if (dates.Count == 0)
            return 0;

        var current = today;
        if (!dates.Contains(current))
        {
            current = today.AddDays(-1);
            if (!dates.Contains(current))
                return 0;
        }

        var streak = 0;
        while (dates.Contains(current))
        {
            streak++;
            current = current.AddDays(-1);
        }

        return streak;
    }

    private async Task<(string Title, string Subtitle, string DurationText, string ExercisesCount,
        string Intensity, string SessionProgressText, string ActivityTag, int WorkoutDayId,
        IReadOnlyList<DashboardWorkoutActivityDto> Sections)> ResolveWorkoutSummaryAsync(
        Guid userId,
        DateOnly today,
        TimeZoneInfo localZone,
        CancellationToken cancellationToken)
    {
        // The day window is local midnight to local midnight in the requested zone, so a session
        // that runs across UTC midnight stays on its own local day (H1).
        var (todayStart, todayEnd) = ResolveLocalDayUtcBounds(today, localZone);

        var activePlannedSession = await dbContext.WorkoutSessionLogs.AsNoTracking()
            .Where(s => s.UserId == userId && !s.IsDeleted && s.CompletedAt == null && s.PlannedWorkoutDayId != null)
            .OrderByDescending(s => s.StartedAt)
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);

        var todaySession = activePlannedSession ?? await dbContext.WorkoutSessionLogs.AsNoTracking()
            .Where(s => s.UserId == userId && !s.IsDeleted && s.StartedAt >= todayStart && s.StartedAt <= todayEnd)
            .OrderByDescending(s => s.StartedAt)
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);

        if (todaySession is not null)
        {
            var isFinished = todaySession.CompletedAt is not null;
            var durationMinutes = isFinished
                ? WorkoutDurationRule.CompletedDisplayMinutes(todaySession.TotalDurationSeconds)
                : Math.Max(1, todaySession.TotalDurationSeconds / 60);
            var setsCount = await dbContext.ExerciseSetLogs.AsNoTracking()
                .Where(s => s.UserId == userId && s.WorkoutSessionLogId == todaySession.Id && !s.IsDeleted)
                .CountAsync(cancellationToken)
                .ConfigureAwait(false);
            var sessionWorkoutDayId = todaySession.PlannedWorkoutDayId is { } plannedDayId
                ? PostgresWorkoutPlanAndSessionStore.ToStableWorkoutIntId(plannedDayId)
                : 0;

            var sessionName = SessionDisplayNames.Resolve(todaySession.WorkoutName, todaySession.PlannedWorkoutDayId,
                await SessionDisplayNames.LoadAsync(dbContext, userId,
                    todaySession.PlannedWorkoutDayId is { } namedDayId ? new[] { namedDayId } : Array.Empty<Guid>(), cancellationToken)
                    .ConfigureAwait(false));

            return (
                sessionName,
                isFinished ? "Completed Today" : "In Progress",
                durationMinutes switch
                {
                    null => "Not recorded",
                    0 => "<1 min",
                    int minutes => $"{minutes} min"
                },
                WorkoutCountText.Of(setsCount, "set") + " completed",
                "Moderate",
                isFinished ? $"Completed ({todaySession.TotalVolumeKg:N0} kg volume)" : "Active Session",
                "Strength",
                sessionWorkoutDayId,
                [new DashboardWorkoutActivityDto("Strength", sessionName, setsCount)]);
        }

        var activePlan = await dbContext.WorkoutPlans.AsNoTracking()
            .Where(p => p.UserId == userId && p.IsActive)
            .OrderByDescending(p => p.CreatedAt)
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);

        if (activePlan is not null)
        {
            var dayOfWeek = (int)today.DayOfWeek;
            var planDays = dbContext.WorkoutDays.AsNoTracking()
                .Where(d => d.UserId == userId && d.WorkoutPlanId == activePlan.Id);
            // Train's window starts this week (index 0). A dated occurrence, even a removed
            // or rest day, takes precedence over an undated template for the same weekday.
            var plannedDay = await planDays
                .Where(d => d.Date == today ||
                            (d.Date == null && d.WeekIndex == 0 && d.DayOfWeek == dayOfWeek &&
                             !planDays.Any(row => row.Date == today)))
                .Where(d => !d.IsRemovedByReadiness && !d.IsRemovedBySafety && !d.IsRemovedByUserAdjustment &&
                            !EF.Functions.ILike(d.WorkoutType, nameof(WorkoutType.Rest)))
                .OrderByDescending(d => EF.Functions.ILike(d.WorkoutType, nameof(WorkoutType.Strength)))
                .ThenBy(d => d.Id)
                .FirstOrDefaultAsync(cancellationToken)
                .ConfigureAwait(false);

            if (plannedDay is not null)
            {
                var plannedRows = await dbContext.WorkoutDayExercises.AsNoTracking()
                    .Where(e => e.UserId == userId && e.WorkoutDayId == plannedDay.Id && !e.IsRemovedByReadiness)
                    .ToListAsync(cancellationToken)
                    .ConfigureAwait(false);
                var injured = await InjuredExercises.LoadAsync(dbContext, userId, timeProvider, cancellationToken).ConfigureAwait(false);
                // The batch form leaves a day already begun or finished as it is.
                var exercisesCount = (await injured.TrainableAsync([plannedDay], plannedRows, cancellationToken)
                    .ConfigureAwait(false)).Count;
                // Every exercise loads an injured area: Today shows the light day that opening it shows.
                var isLightDay = exercisesCount == 0 && plannedRows.Count > 0 &&
                    string.Equals(plannedDay.WorkoutType, nameof(WorkoutType.Strength), StringComparison.OrdinalIgnoreCase);
                if (isLightDay) injured.ToLightDay(plannedDay);

                // Climbing also uses the broad Strength tag. Legacy rows can lack an activity id.
                var isStrength = string.Equals(plannedDay.WorkoutType, nameof(WorkoutType.Strength), StringComparison.OrdinalIgnoreCase)
                    && (plannedDay.ActivityTypeId is not int activityId ||
                        WorkoutPreferencesRule.IsStrengthStyle((WorkoutActivityType)activityId));

                var plannedName = SessionDisplayNames.Resolve(plannedDay.Name, plannedDay.Id,
                    await SessionDisplayNames.LoadAsync(dbContext, userId, [plannedDay.Id], cancellationToken)
                        .ConfigureAwait(false));

                return (
                    plannedName,
                    $"{plannedDay.WorkoutType} Focus",
                    isStrength || isLightDay ? PostgresWorkoutPlanAndSessionStore.BuildDurationText(plannedDay) : "45-60 min",
                    WorkoutCountText.Of(exercisesCount, "exercise"),
                    "Moderate",
                    "Scheduled for today",
                    plannedDay.WorkoutType,
                    PostgresWorkoutPlanAndSessionStore.ToStableWorkoutIntId(plannedDay.Id),
                    [new DashboardWorkoutActivityDto(plannedDay.WorkoutType, plannedName, exercisesCount)]);
            }
        }

        return (
            "Rest & Recovery",
            "Active Recovery",
            "30 min",
            "0 exercises",
            "Low",
            "Rest day",
            "Recovery",
            0,
            [new DashboardWorkoutActivityDto("Recovery", "Rest & Mobility", 0)]);
    }

    /// <summary>The zone the caller asked for, or UTC when none was sent or it is not a known zone.</summary>
    private static TimeZoneInfo ResolveTimeZone(string? timeZoneId)
    {
        if (!string.IsNullOrWhiteSpace(timeZoneId))
        {
            try { return TimeZoneInfo.FindSystemTimeZoneById(timeZoneId); }
            catch (TimeZoneNotFoundException) { }
            catch (InvalidTimeZoneException) { }
        }

        return TimeZoneInfo.Utc;
    }

    /// <summary>The UTC bounds (inclusive) of one local calendar day in the requested zone.</summary>
    private static (DateTime StartUtc, DateTime EndUtc) ResolveLocalDayUtcBounds(DateOnly day, TimeZoneInfo zone) =>
        (StartOfLocalDayUtc(day, zone), StartOfLocalDayUtc(day.AddDays(1), zone).AddTicks(-1));

    /// <summary>The first UTC instant of a local date; a DST gap at midnight moves to the first valid instant.</summary>
    private static DateTime StartOfLocalDayUtc(DateOnly day, TimeZoneInfo zone)
    {
        var local = day.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);
        while (zone.IsInvalidTime(local) && local.Hour < 3)
            local = local.AddMinutes(15);
        if (zone.IsAmbiguousTime(local))
            return DateTime.SpecifyKind(local - zone.GetAmbiguousTimeOffsets(local).Max(), DateTimeKind.Utc);
        return DateTime.SpecifyKind(TimeZoneInfo.ConvertTimeToUtc(local, zone), DateTimeKind.Utc);
    }

    /// <summary>The greeting name, falling back to a neutral word when no name is stored so the header is never blank.</summary>
    private static string ResolveFirstName(string? name)
    {
        var trimmed = name?.Trim();
        return string.IsNullOrWhiteSpace(trimmed)
            ? "Athlete"
            : trimmed.Split(' ', StringSplitOptions.RemoveEmptyEntries)[0];
    }
}
