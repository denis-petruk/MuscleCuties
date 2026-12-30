using MuscleCuties.Core.Models.Enums.Workout;
using Microsoft.EntityFrameworkCore;
using MuscleCuties.Core.Domain.Workout.Planning;
using MuscleCuties.Core.Domain.Workout;
using MuscleCuties.Infrastructure.PostgreSql.Account.Deletion;
using MuscleCuties.Infrastructure.PostgreSql.CheckInAndInjury;
using MuscleCuties.Infrastructure.PostgreSql.Models.App;
using MuscleCuties.Infrastructure.PostgreSql.Persistence;
using MuscleCuties.Infrastructure.PostgreSql.Workout.ActiveSession;
using MuscleCuties.Infrastructure.PostgreSql.Workout.Planning;
using MuscleCuties.Infrastructure.PostgreSql.Workout.Session;
using MuscleCuties.UseCases.Features.Workout.Overview.Contracts;
using MuscleCuties.UseCases.Features.CheckInAndInjury;
using MuscleCuties.UseCases.Features.Workout.ActiveSession;
using MuscleCuties.UseCases.Features.Workout.Planning;
using MuscleCuties.UseCases.Features.Workout.Planning.Contracts;
using Npgsql;
using Xunit;

namespace MuscleCuties.Registration.Integration.Tests;

public sealed class RollingPlanPersistenceTests : IClassFixture<ReviewedFullBodyFloorFixture>
{
    private const string ConnectionVariable = "MC_REGISTRATION_WRITE_TEST_POSTGRES";

    private static string Connection()
    {
        var connection = Environment.GetEnvironmentVariable(ConnectionVariable);
        Assert.False(string.IsNullOrWhiteSpace(connection));
        var parsed = new NpgsqlConnectionStringBuilder(connection);
        Assert.Equal("127.0.0.1", parsed.Host);
        Assert.StartsWith("mc_test_", parsed.Database, StringComparison.Ordinal);
        return connection;
    }

    private static PostgresDbContext CreateContext(string connection) =>
        new(new DbContextOptionsBuilder<PostgresDbContext>().UseNpgsql(connection).Options);

    internal static async Task<Guid> SeedAccountAsync(PostgresDbContext db, string weekdaysJson =
        "[\"Monday\",\"Thursday\",\"Saturday\"]")
    {
        var userId = Guid.NewGuid();
        var now = DateTime.UtcNow;
        await SyntheticTenantSession.SetAsync(db, userId);
        db.Users.Add(new UserRecord
        {
            Id = userId,
            Email = $"rolling-{userId:N}@example.invalid",
            Username = $"roll_{userId.ToString("N")[..10]}",
            CredentialType = "Password",
            PasswordHash = "synthetic-hash",
            CreatedAt = now,
            UpdatedAt = now
        });
        db.UserProfiles.Add(new UserProfileRecord
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            Name = "Synthetic rolling",
            Goal = "MaintainHealth",
            // A valid adult home setup for the positive fixture. Dedicated cases remove the one legal pull.
            DateOfBirth = new DateOnly(1990, 1, 1),
            EquipmentLevel = "HomeDumbbellsBands",
            WorkoutWeekdaysAnswered = true,
            TrainingExperienceLevel = "Beginner",
            WorkoutDaysPerWeek = 3,
            AvailableWorkoutWeekdaysJson = weekdaysJson,
            PreferredWorkoutActivityTypes = "GeneralStrength",
            ActivitySessionDurationsJson = "{\"GeneralStrength\":30}",
            UpdatedAt = now
        });
        db.WorkoutAccountPlanningStates.Add(new WorkoutAccountPlanningStateRecord
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            TimeZoneId = "UTC",
            TimeZoneVersion = 1,
            AnswerVersion = 1,
            AnswersJson = """{"version":1,"activityEligibilityEvidence":[],"equipmentCapabilities":{"hasDumbbells":true,"hasBands":false,"hasConfirmedBandAnchor":false,"hasSliders":false}}"""
        });
        await db.SaveChangesAsync();
        return userId;
    }

    internal static ResolveWorkoutPlanRequest Request(string key, DateOnly localDate, int? version = null,
        bool replace = false, bool confirmed = false, Guid? moveId = null, DateOnly? moveDate = null,
        Guid? restId = null, Guid? undoId = null, int? sessionsPerWeek = null, string? evidence = null) => new(
        localDate, "UTC", key, "rolling-catalog-1",
        evidence, version, confirmed,
        moveId, moveDate, restId, undoId,
        sessionsPerWeek is null ? null : new RollingFuturePreferenceDto([DayOfWeek.Monday, DayOfWeek.Thursday,
            DayOfWeek.Saturday], sessionsPerWeek),
        RollingPlanContract.SupportedVersion, replace);

    private static async Task<RollingPlanResolutionResponse> ResolveAsync(PostgresDbContext db, TimeProvider clock,
        Guid userId, ResolveWorkoutPlanRequest request) =>
        await new ResolveRollingPlanUseCase(new PostgresRollingPlanStore(db, clock))
            .ExecuteAsync(userId, request);

    private static async Task CleanupAsync(PostgresDbContext db, params Guid[] userIds)
    {
        db.ChangeTracker.Clear();
        foreach (var userId in userIds)
            await new PostgresAccountPurgeStore(db, TimeProvider.System).PurgeAccountDataAsync(userId);
    }

    [PostgresTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task No_eligible_replacement_never_removes_the_accepted_future_or_creates_a_shell(bool emptySource)
    {
        var cs = Connection();
        var day = new DateOnly(2026, 6, 1);
        var clock = new FixedClock(new DateTimeOffset(2026, 6, 1, 10, 0, 0, TimeSpan.Zero));
        await using var db = CreateContext(cs);
        var user = await SeedAccountAsync(db);
        async Task<string> Stored()
        {
            await using var scope = CreateContext(cs);
            await SyntheticTenantSession.SetAsync(scope, user);
            return System.Text.Json.JsonSerializer.Serialize(new
            {
                Plans = await scope.WorkoutPlans.AsNoTracking().Where(x => x.UserId == user).OrderBy(x => x.Id).ToArrayAsync(),
                Days = await scope.WorkoutDays.AsNoTracking().Where(x => x.UserId == user).OrderBy(x => x.Id).ToArrayAsync(),
                Exercises = await scope.WorkoutDayExercises.AsNoTracking().Where(x => x.UserId == user).OrderBy(x => x.Id).ToArrayAsync(),
                Snapshots = await scope.WorkoutPlanSnapshots.AsNoTracking().Where(x => x.UserId == user).OrderBy(x => x.Id).ToArrayAsync(),
                Overrides = await scope.WorkoutPlanOccurrenceOverrides.AsNoTracking().Where(x => x.UserId == user).OrderBy(x => x.Id).ToArrayAsync(),
                Commands = await scope.WorkoutPlanResolveCommands.AsNoTracking().Where(x => x.UserId == user).OrderBy(x => x.Id).ToArrayAsync(),
                Sessions = await scope.WorkoutSessionLogs.AsNoTracking().CountAsync(x => x.UserId == user)
            });
        }
        try
        {
            var profile = await db.UserProfiles.SingleAsync(p => p.UserId == user);
            profile.EquipmentLevel = "Bodyweight";
            await db.SaveChangesAsync();
            // Owner rule: her own bodyweight is enough for a plan. Every strength day has exercises, and none needs equipment.
            var bodyweight = await ResolveAsync(db, clock, user, Request("no-gear", day));
            Assert.Equal("Ready", bodyweight.Outcome); Assert.NotNull(bodyweight.PlanId);
            async Task<string[]> CodesAsync(Guid? plan)
            {
                var days = await db.WorkoutDays.AsNoTracking().Where(x => x.UserId == user && x.WorkoutPlanId == plan &&
                    x.WorkoutType == "Strength").Select(x => x.Id).ToArrayAsync();
                var rows = await db.WorkoutDayExercises.AsNoTracking().Where(x => days.Contains(x.WorkoutDayId)).ToArrayAsync();
                Assert.NotEmpty(days); Assert.All(days, id => Assert.Contains(rows, row => row.WorkoutDayId == id));
                var ids = rows.Select(row => row.ExerciseId).ToArray();
                return await db.Exercises.AsNoTracking().Where(x => ids.Contains(x.Id)).Select(x => x.Code).ToArrayAsync();
            }
            var definitions = await db.WorkoutExerciseDefinitions.AsNoTracking().ToArrayAsync();
            var bodyweightCodes = await CodesAsync(bodyweight.PlanId);
            Assert.All(bodyweightCodes, code => Assert.Equal(EquipmentSet.None,
                definitions.Single(row => "ENGINE_" + row.SourceExerciseId == code).Required));
            profile = await db.UserProfiles.SingleAsync(p => p.UserId == user);
            profile.EquipmentLevel = "HomeDumbbellsBands";
            await db.SaveChangesAsync();
            var created = await ResolveAsync(db, clock, user, Request("with-gear", day,
                bodyweight.PlanVersion, replace:true, confirmed:true));
            Assert.True(created.Outcome is "Ready" or "Adapted", string.Join(',', created.ReasonCodes)); Assert.NotNull(created.PlanId);
            var codes = await CodesAsync(created.PlanId);
            Assert.Contains("ENGINE_145", codes); Assert.DoesNotContain("ENGINE_101", codes); Assert.DoesNotContain("ENGINE_102", codes);
            Assert.Equal(0, await db.WorkoutSessionLogs.CountAsync(x => x.UserId == user));
            if (emptySource)
                db.WorkoutDayExercises.RemoveRange(await db.WorkoutDayExercises.Where(x => x.UserId == user).ToArrayAsync());
            profile = await db.UserProfiles.SingleAsync(p => p.UserId == user);
            // Only a profile with every exercise excluded leaves nothing to plan with. The accepted plan then stays as it is.
            profile.ExcludedStrengthExerciseIdsJson = System.Text.Json.JsonSerializer.Serialize(definitions.Select(row => row.Id));
            await db.SaveChangesAsync();
            var accepted = await Stored();
            var replacement = await ResolveAsync(db, clock, user, Request("replace-no-gear", day,
                created.PlanVersion, replace:true, confirmed:true));
            Assert.Equal("Unsolved", replacement.Outcome); Assert.Equal(created.PlanId, replacement.PlanId);
            Assert.Equal("ReviewConstraints", replacement.NextAction);
            Assert.Equal(accepted, await Stored());
        }
        finally { await CleanupAsync(db, user); }
    }

    [PostgresFact]
    public async Task Injuries_do_not_hold_the_rolling_plan_they_only_mark_the_affected_exercises()
    {
        var connection = Connection();
        var today = new DateOnly(2026, 6, 1);
        var clock = new FixedClock(new DateTimeOffset(2026, 6, 1, 10, 0, 0, TimeSpan.Zero));
        await using var db = CreateContext(connection);
        var userId = await SeedAccountAsync(db);
        try
        {
            Assert.Equal("Ready", (await ResolveAsync(db, clock, userId, Request("hold-open", today))).Outcome);
            var injuries = new PostgresCheckInAndInjuryStore(db, clock);
            var first = new SaveInjuryObservationRequest(userId, Guid.NewGuid(), (int)InjuryFlag.Knee,
                "Acute", today, 0, today, InjuryWorseningTrigger.None, false);
            var second = first with { Id = Guid.NewGuid(), SiteFlag = (int)InjuryFlag.Shoulder };
            await injuries.SaveInjuryAsync(first, CancellationToken.None);
            await injuries.SaveInjuryAsync(second, CancellationToken.None);

            db.ChangeTracker.Clear();
            var response = await ResolveAsync(db, clock, userId, Request("injured", today));
            // Injuries no longer hold the plan as a safety stop. If no exercise fits both areas, the visible
            // constraint offer is shown instead of a safety hold.
            Assert.False(response.RequiresSafetyReview);
            Assert.NotEqual("ReviewSafety", response.NextAction);
            Assert.DoesNotContain(RollingPlanReason.SafetyReviewRequired, response.ReasonCodes);
            Assert.False(await db.WorkoutDays.AsNoTracking().AnyAsync(row => row.UserId == userId && row.IsRemovedBySafety));
        }
        finally { await CleanupAsync(db, userId); }
    }

    [PostgresTheory]
    [InlineData("GeneralStrength")]
    [InlineData("HighVolumeStrength")]
    public async Task A_beginner_gets_a_plan_when_the_floor_asks_two_sets_of_every_required_movement(string activity)
        => Assert.All(await PlanWithTwoSetFloorAsync(activity, 45), value => Assert.True(value >= 2, $"{value} set"));

    [PostgresTheory]
    [InlineData("GeneralStrength", 30, 1)]
    [InlineData("HighVolumeStrength", 20, 2)] // Short rests let two sets of every movement fit.
    public async Task A_short_session_drops_to_one_set_only_where_two_do_not_fit(string activity, int minutes, int lowest)
        => Assert.Equal(lowest, (await PlanWithTwoSetFloorAsync(activity, minutes)).Min());

    private static async Task<int[]> PlanWithTwoSetFloorAsync(string activity, int minutes)
    {
        var monday = new DateOnly(2026, 6, 1);
        var clock = new FixedClock(new DateTimeOffset(2026, 6, 1, 10, 0, 0, TimeSpan.Zero));
        await using var db = CreateContext(Connection());
        var userId = await SeedAccountAsync(db);
        try
        {
            await db.Database.ExecuteSqlRawAsync("""
                UPDATE catalog.workout_template_volume_floors SET minimum_working_sets = 8,
                    slot_floors = replace(slot_floors::text, ': 1', ': 2')::jsonb
                """);
            await db.UserProfiles.Where(row => row.UserId == userId).ExecuteUpdateAsync(set => set
                .SetProperty(row => row.PreferredWorkoutActivityTypes, activity)
                .SetProperty(row => row.ActivitySessionDurationsJson, $"{{\"{activity}\":{minutes}}}"));
            db.ChangeTracker.Clear();
            var plan = await ResolveAsync(db, clock, userId, Request("two-sets", monday));
            Assert.True(plan.Occurrences is { Count: > 0 },
                $"{plan.Outcome}: {string.Join(", ", plan.ReasonCodes)}");
            await SyntheticTenantSession.SetAsync(db, userId);
            var sets = await db.WorkoutDayExercises.AsNoTracking().Where(row => row.UserId == userId &&
                    row.PlanningSlotId != TemplateVolumeFloorRule.TrunkSlotId && // The two optional slots may hold one set.
                    row.PlanningSlotId != TemplateVolumeFloorRule.GoalSpecificAccessorySlotId)
                .Select(row => row.Sets).ToArrayAsync();
            Assert.NotEmpty(sets);
            Assert.All(await db.WorkoutDays.AsNoTracking().Where(row => row.UserId == userId)
                .Select(row => row.PlannedMainDurationMinutes).ToArrayAsync(), planned => Assert.InRange(planned ?? 0, 1, minutes));
            return sets;
        }
        finally
        {
            await db.Database.ExecuteSqlRawAsync("""
                UPDATE catalog.workout_template_volume_floors SET minimum_working_sets = 4,
                    slot_floors = replace(slot_floors::text, ': 2', ': 1')::jsonb
                """);
            await CleanupAsync(db, userId);
        }
    }

    [PostgresFact]
    public async Task A_symptom_pain_and_a_neighbouring_session_never_hold_the_workout()
    {
        var connection = Connection();
        var monday = new DateOnly(2026, 6, 1);
        var clock = new FixedClock(new DateTimeOffset(2026, 6, 1, 10, 0, 0, TimeSpan.Zero));
        await using var db = CreateContext(connection);
        var userId = await SeedAccountAsync(db, "[\"Monday\",\"Wednesday\",\"Friday\"]");
        try
        {
            var created = await ResolveAsync(db, clock, userId, Request("open", monday));
            Assert.False(created.SymptomNotice);
            var today = created.Occurrences!.Single(item => item.LocalDate == monday);
            var wednesday = created.Occurrences!.Single(item => item.LocalDate == monday.AddDays(2));

            // Tuesday sits next to Monday's session for the same muscles.
            Assert.Contains(wednesday.MoveDates!, date =>
                date.Date == monday.AddDays(1) && date.BlockedReason == RollingMoveBlock.Recovery);
            db.ChangeTracker.Clear();
            var moved = await ResolveAsync(db, clock, userId,
                Request("move", monday, moveId: wednesday.OccurrenceId, moveDate: monday.AddDays(1)));
            Assert.Contains(RollingPlanReason.OneOffMove, moved.ReasonCodes);

            await SyntheticTenantSession.SetAsync(db, userId);
            var cycle = new CycleLogRecord { Id = Guid.NewGuid(), UserId = userId, StartDate = monday };
            db.CycleLogs.Add(cycle);
            db.SymptomLogs.Add(new SymptomLogRecord { Id = Guid.NewGuid(), UserId = userId, CycleLogId = cycle.Id,
                Date = monday, SymptomType = "Headache", Severity = 2 });
            var checkIn = new DailyReadinessLogRecord { Id = Guid.NewGuid(), UserId = userId, Date = monday, Pain = 1 };
            db.DailyReadinessLogs.Add(checkIn);
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();
            var pain = await ResolveAsync(db, clock, userId, Request("pain", monday));
            Assert.False(pain.RequiresSafetyReview);
            Assert.True(pain.SymptomNotice);

            await SyntheticTenantSession.SetAsync(db, userId);
            await db.DailyReadinessLogs.Where(row => row.Id == checkIn.Id).ExecuteDeleteAsync();
            db.ChangeTracker.Clear();
            var symptom = await ResolveAsync(db, clock, userId, Request("symptom", monday));
            Assert.False(symptom.RequiresSafetyReview);
            Assert.True(symptom.SymptomNotice);
            Assert.Equal([monday, monday.AddDays(1), monday.AddDays(4)],
                symptom.Occurrences!.Select(item => item.LocalDate).Order());

            db.ChangeTracker.Clear();
            var started = await new PostgresWorkoutActiveSessionStore(db, new PostgresIdempotencyExecutor(), clock)
                .StartSessionAsync(userId, new StartWorkoutSessionCommand("start-symptom", Guid.NewGuid(), "Symptom",
                    clock.GetUtcNow().UtcDateTime,
                    PlannedWorkoutDayId: PostgresWorkoutPlanAndSessionStore.ToStableWorkoutIntId(today.OccurrenceId!.Value)),
                    CancellationToken.None);
            Assert.Equal(today.OccurrenceId, started.OccurrenceId);
        }
        finally { await CleanupAsync(db, userId); }
    }

    [PostgresFact]
    public async Task Concurrent_open_creates_one_plan_zero_sessions_and_replay_keeps_ids()
    {
        var connection = Connection();
        var clock = new FixedClock(new DateTimeOffset(2026, 6, 1, 10, 0, 0, TimeSpan.Zero));
        var today = new DateOnly(2026, 6, 1);
        await using var setup = CreateContext(connection);
        var userId = await SeedAccountAsync(setup);
        try
        {
            await using var firstDb = CreateContext(connection);
            await using var secondDb = CreateContext(connection);
            var firstTask = ResolveAsync(firstDb, clock, userId, Request("open-a", today));
            var secondTask = ResolveAsync(secondDb, clock, userId, Request("open-b", today));
            var responses = await Task.WhenAll(firstTask, secondTask);
            Assert.Equal("Ready", responses[0].Outcome);
            Assert.Equal("Ready", responses[1].Outcome);
            Assert.NotNull(responses[0].PlanId);
            Assert.Equal(responses[0].PlanId, responses[1].PlanId);
            Assert.Equal(responses[0].RevisionId, responses[1].RevisionId);
            Assert.Equal(responses[0].Occurrences!.Select(item => item.OccurrenceId),
                responses[1].Occurrences!.Select(item => item.OccurrenceId));
            Assert.All(responses, response => Assert.False(response.SessionStarted));

            await using var verify = CreateContext(connection);
            Assert.Equal(1, await verify.WorkoutPlans.CountAsync(row => row.UserId == userId && row.IsActive));
            Assert.Equal(0, await verify.WorkoutSessionLogs.CountAsync(row => row.UserId == userId));
            Assert.Equal(3, await verify.WorkoutDays.CountAsync(row => row.UserId == userId));

            var replay = await ResolveAsync(verify, clock, userId, Request("open-a", today));
            Assert.Equal(responses[0].PlanId, replay.PlanId);
            Assert.Equal(responses[0].RevisionId, replay.RevisionId);
            Assert.Equal(responses[0].Occurrences!.Select(item => item.OccurrenceId),
                replay.Occurrences!.Select(item => item.OccurrenceId));
            Assert.Equal(1, await verify.WorkoutPlanResolveCommands.CountAsync(row => row.UserId == userId));
        }
        finally { await CleanupAsync(setup, userId); }
    }

    [PostgresFact]
    public async Task Missed_priority_carries_without_doubling_and_preserves_completed_history()
    {
        var connection = Connection();
        var today = new DateOnly(2026, 6, 1);
        var mondayClock = new FixedClock(new DateTimeOffset(2026, 6, 1, 10, 0, 0, TimeSpan.Zero));
        await using var db = CreateContext(connection);
        var userId = await SeedAccountAsync(db);
        try
        {
            var created = await ResolveAsync(db, mondayClock, userId, Request("open", today));
            var monday = created.Occurrences!.Single(item => item.LocalDate == today);
            var thursday = created.Occurrences!.Single(item => item.LocalDate == new DateOnly(2026, 6, 4));
            var exerciseId = await db.Exercises.AsNoTracking().Select(row => row.Id).FirstAsync();
            foreach (var occurrence in new[] { monday, thursday })
                db.WorkoutDayExercises.Add(new WorkoutDayExerciseRecord
                {
                    Id = Guid.NewGuid(),
                    UserId = userId,
                    WorkoutDayId = occurrence.OccurrenceId!.Value,
                    ExerciseId = exerciseId,
                    Sets = 2,
                    Reps = 10
                });
            db.WorkoutLogs.Add(new WorkoutLogRecord
            {
                Id = Guid.NewGuid(),
                UserId = userId,
                WorkoutDayId = monday.OccurrenceId!.Value,
                Date = today,
                CompletionPercent = 100,
                CreatedAt = DateTime.UtcNow
            });
            await db.SaveChangesAsync();

            var saturdayClock = new FixedClock(new DateTimeOffset(2026, 6, 6, 10, 0, 0, TimeSpan.Zero));
            var adapted = await ResolveAsync(db, saturdayClock, userId,
                Request("saturday", new DateOnly(2026, 6, 6)));
            Assert.Equal("Adapted", adapted.Outcome);
            Assert.Contains(RollingPlanReason.MissedPriorityCarried, adapted.ReasonCodes);
            var thursdayPlan = adapted.Occurrences!.Single(item => item.OccurrenceId == thursday.OccurrenceId);
            Assert.Equal(new DateOnly(2026, 6, 8), thursdayPlan.LocalDate);
            Assert.Equal(2, thursdayPlan.SetCount);
            Assert.Equal(RollingOccurrenceAction.CarryPriority.ToString(), thursdayPlan.Action);
            var mondayPlan = adapted.Occurrences!.Single(item => item.OccurrenceId == monday.OccurrenceId);
            Assert.Equal(today, mondayPlan.LocalDate);
            Assert.True(mondayPlan.IsStarted);
            var thursdayRow = await db.WorkoutDays.AsNoTracking()
                .SingleAsync(row => row.Id == thursday.OccurrenceId!.Value);
            Assert.Equal(new DateOnly(2026, 6, 8), thursdayRow.Date);
            var mondayRow = await db.WorkoutDays.AsNoTracking()
                .SingleAsync(row => row.Id == monday.OccurrenceId!.Value);
            Assert.Equal(today, mondayRow.Date);
            Assert.Equal(1, await db.WorkoutLogs.CountAsync(row => row.UserId == userId &&
                row.WorkoutDayId == monday.OccurrenceId!.Value));
            Assert.Equal(0, await db.WorkoutSessionLogs.CountAsync(row => row.UserId == userId));
        }
        finally { await CleanupAsync(db, userId); }
    }

    [PostgresFact]
    public async Task Rest_move_undo_and_future_preference_are_separate_idempotent_overrides()
    {
        var connection = Connection();
        var clock = new FixedClock(new DateTimeOffset(2026, 6, 1, 10, 0, 0, TimeSpan.Zero));
        var today = new DateOnly(2026, 6, 1);
        await using var db = CreateContext(connection);
        var userId = await SeedAccountAsync(db);
        try
        {
            var created = await ResolveAsync(db, clock, userId, Request("open", today));
            var restOccurrence = created.Occurrences!.Single(item => item.LocalDate == new DateOnly(2026, 6, 4));
            var restOccurrenceId = restOccurrence.OccurrenceId!.Value;
            var moveOccurrence = created.Occurrences!.Single(item => item.LocalDate == new DateOnly(2026, 6, 6));
            var moveOccurrenceId = moveOccurrence.OccurrenceId!.Value;

            var rest = await ResolveAsync(db, clock, userId,
                Request("rest", today, restId: restOccurrenceId));
            Assert.Contains(RollingPlanReason.ExplicitRest, rest.ReasonCodes);
            Assert.Equal("ExplicitRest", (await db.WorkoutPlanOccurrenceOverrides.AsNoTracking()
                .SingleAsync(row => row.UserId == userId && row.OccurrenceId == restOccurrenceId)).Kind);
            Assert.Equal("Rest", (await db.WorkoutDays.AsNoTracking()
                .SingleAsync(row => row.Id == restOccurrenceId)).WorkoutType);

            var moved = await ResolveAsync(db, clock, userId,
                Request("move", today, moveId: moveOccurrenceId, moveDate: new DateOnly(2026, 6, 8)));
            Assert.Contains(RollingPlanReason.OneOffMove, moved.ReasonCodes);
            Assert.Equal(new DateOnly(2026, 6, 8), (await db.WorkoutDays.AsNoTracking()
                .SingleAsync(row => row.Id == moveOccurrenceId)).Date);
            var adjustment = await db.WorkoutPlanOccurrenceOverrides.AsNoTracking()
                .Where(row => row.UserId == userId && row.OccurrenceId == moveOccurrenceId && row.Kind == "OneOffMove")
                .SingleAsync();
            Assert.Equal(adjustment.AdjustmentId,
                moved.Occurrences!.Single(row => row.OccurrenceId == moveOccurrenceId).AdjustmentId);
            var source = new PostgresRollingPlanSource(db, clock);
            var beforeUndo = await source.LoadAsync(userId, default);
            Assert.Equal(adjustment.AdjustmentId,
                beforeUndo!.Occurrences.Single(row => row.OccurrenceId == moveOccurrenceId).AdjustmentId);

            var undo = await ResolveAsync(db, clock, userId,
                Request("undo", today, undoId: adjustment.AdjustmentId));
            Assert.Contains(RollingPlanReason.UndoApplied, undo.ReasonCodes);
            Assert.Equal(new DateOnly(2026, 6, 6), (await db.WorkoutDays.AsNoTracking()
                .SingleAsync(row => row.Id == moveOccurrenceId)).Date);
            Assert.Equal(1, await db.WorkoutPlanOccurrenceOverrides.CountAsync(row => row.UserId == userId &&
                row.Kind == "Undo"));
            var beforePreference = await db.WorkoutPlanOccurrenceOverrides.CountAsync(row =>
                row.UserId == userId);

            var preference = await ResolveAsync(db, clock, userId,
                Request("prefer", today, sessionsPerWeek: 4));
            Assert.Contains(RollingPlanReason.FuturePreferenceRecorded, preference.ReasonCodes);
            Assert.Equal(beforePreference, await db.WorkoutPlanOccurrenceOverrides.CountAsync(row =>
                row.UserId == userId));
            var latest = await db.WorkoutPlanSnapshots.AsNoTracking()
                .Where(row => row.UserId == userId).OrderByDescending(row => row.CreatedAtUtc)
                .ThenByDescending(row => row.Id).FirstAsync();
            Assert.Contains("futurePreference", latest.DecisionJson);
            var persistedProfile = await db.UserProfiles.AsNoTracking()
                .SingleAsync(row => row.UserId == userId);
            Assert.Equal(4, persistedProfile.WorkoutDaysPerWeek);
            var sourceAfterPreference = await new PostgresRollingPlanSource(db, clock).LoadAsync(userId, default);
            Assert.Equal(4, sourceAfterPreference!.Strategy.DaysPerWeek);
            var nextWeek = await ResolveAsync(db, clock, userId,
                Request("prefer-next", new DateOnly(2026, 6, 8)));
            Assert.Equal(4, nextWeek.Strategy!.DaysPerWeek);
            var withReturnedFingerprint = await ResolveAsync(db, clock, userId,
                Request("prefer-fingerprint", today, evidence: preference.EvidenceFingerprint));
            Assert.DoesNotContain(RollingPlanReason.StaleEvidenceVersion, withReturnedFingerprint.ReasonCodes);
            Assert.Contains(withReturnedFingerprint.Outcome, new[] { "Ready", "Adapted" });
            Assert.Equal(1, await db.WorkoutPlanOccurrenceOverrides.CountAsync(row => row.UserId == userId &&
                row.Kind == "Undo"));
            var replayCount = await db.WorkoutPlanSnapshots.CountAsync(row => row.UserId == userId);
            var replay = await ResolveAsync(db, clock, userId,
                Request("prefer", today, sessionsPerWeek: 4));
            Assert.Equal(preference.PlanId, replay.PlanId);
            Assert.Equal(replayCount, await db.WorkoutPlanSnapshots.CountAsync(row => row.UserId == userId));
        }
        finally { await CleanupAsync(db, userId); }
    }

    [PostgresFact]
    public async Task Changed_training_days_and_a_rest_day_move_persist_once_and_survive_later_resolves()
    {
        var connection = Connection();
        var clock = new FixedClock(new DateTimeOffset(2026, 6, 1, 10, 0, 0, TimeSpan.Zero));
        var monday = new DateOnly(2026, 6, 1);
        DateOnly[] Dates(RollingPlanResolutionResponse response) =>
            response.Occurrences!.Select(item => item.LocalDate).Order().ToArray();
        await using var db = CreateContext(connection);
        var userId = await SeedAccountAsync(db, "[\"Monday\",\"Wednesday\",\"Friday\"]");
        async Task<RollingPlanResolutionResponse> SaveDays(string key, params DayOfWeek[] days)
        {
            db.ChangeTracker.Clear();
            var profile = await db.UserProfiles.SingleAsync(row => row.UserId == userId);
            profile.AvailableWorkoutWeekdaysJson = System.Text.Json.JsonSerializer.Serialize(
                days.Select(day => day.ToString()));
            await db.SaveChangesAsync();
            return await ResolveAsync(db, clock, userId, Request(key, monday) with
            { FuturePreference = new RollingFuturePreferenceDto(days, 3) });
        }
        try
        {
            var created = await ResolveAsync(db, clock, userId, Request("open", monday));
            var ids = created.Occurrences!.Select(item => item.OccurrenceId).ToArray();

            var saved = await SaveDays("save", DayOfWeek.Tuesday, DayOfWeek.Thursday, DayOfWeek.Saturday);
            Assert.Equal("Adapted", saved.Outcome);
            Assert.Equal(ids, saved.Occurrences!.Select(item => item.OccurrenceId));
            Assert.Equal([monday.AddDays(1), monday.AddDays(3), monday.AddDays(5)], Dates(saved));
            Assert.Equal(Dates(saved), Dates(await SaveDays("save-again",
                DayOfWeek.Tuesday, DayOfWeek.Thursday, DayOfWeek.Saturday)));
            db.ChangeTracker.Clear();
            var week = await new PostgresWorkoutPlanAndSessionStore(db, clock)
                .LoadOverviewAsync(userId, new WorkoutOverviewRequest(monday));
            Assert.Subset(week.Schedule.Select(item => item.Date).ToHashSet(), Dates(saved).ToHashSet());
            // Every session says what it holds, so sessions with one name can be told apart.
            Assert.All(week.Workouts.Where(item => !item.IsRestDay && item.ExerciseCount > 0), item =>
            {
                var preview = Assert.Single(week.ExercisePreviews, row => row.WorkoutDayId == item.WorkoutDayId);
                Assert.Equal(item.ExerciseCount, preview.Names.Count);
                Assert.Equal(item.ExerciseCount, preview.ExerciseIds!.Count);
            });
            Assert.NotEmpty(week.ExercisePreviews);

            var tuesday = saved.Occurrences!.Single(item => item.LocalDate == monday.AddDays(1));
            Assert.Contains(tuesday.MoveDates!, date => date.Date == monday && date.BlockedReason is null);
            var request = Request("move", monday, moveId: tuesday.OccurrenceId, moveDate: monday);
            var moved = await ResolveAsync(db, clock, userId, request);
            Assert.Contains(RollingPlanReason.OneOffMove, moved.ReasonCodes);
            await ResolveAsync(db, clock, userId, request);
            var later = await ResolveAsync(db, clock, userId, Request("later", monday));
            Assert.Contains(later.Outcome, new[] { "Ready", "Adapted" });
            Assert.Equal([monday, monday.AddDays(3), monday.AddDays(5)], Dates(later));
            Assert.Equal(1, await db.WorkoutPlanOccurrenceOverrides.CountAsync(row => row.UserId == userId));

            var replaced = await SaveDays("save-other", DayOfWeek.Wednesday, DayOfWeek.Friday, DayOfWeek.Sunday);
            var after = await ResolveAsync(db, clock, userId, Request("after", monday));
            Assert.Equal(Dates(replaced), Dates(after));
            Assert.DoesNotContain(monday, Dates(after));
            Assert.Equal(ids.Order(), after.Occurrences!.Select(item => item.OccurrenceId).Order());
            Assert.Equal(0, await db.WorkoutSessionLogs.CountAsync(row => row.UserId == userId));
        }
        finally { await CleanupAsync(db, userId); }
    }

    [PostgresFact]
    public async Task Old_plan_and_interrupted_session_keep_ids_and_explicit_replacement_changes_future_once()
    {
        var connection = Connection();
        var clock = new FixedClock(new DateTimeOffset(2026, 6, 1, 10, 0, 0, TimeSpan.Zero));
        var today = new DateOnly(2026, 6, 1);
        await using var db = CreateContext(connection);
        var userId = await SeedAccountAsync(db);
        try
        {
            var created = await ResolveAsync(db, clock, userId, Request("open", today));
            var first = created.Occurrences!.Single(item => item.LocalDate == today);
            var future = created.Occurrences!.Single(item => item.LocalDate == new DateOnly(2026, 6, 4));
            var timerId = Guid.NewGuid();
            var sessionId = Guid.NewGuid();
            db.WorkoutSessionLogs.Add(new WorkoutSessionLogRecord
            {
                Id = sessionId,
                UserId = userId,
                PlannedWorkoutDayId = first.OccurrenceId!.Value,
                PlannedLocalDate = today,
                WorkoutName = "Rolling plan",
                StartedAt = DateTime.UtcNow.AddMinutes(-10),
                TimingIntervalId = timerId,
                TimingIntervalStartedAtUtc = DateTime.UtcNow.AddMinutes(-10),
                CreatedAt = DateTime.UtcNow.AddMinutes(-10),
                UpdatedAt = DateTime.UtcNow.AddMinutes(-10)
            });
            await db.SaveChangesAsync();

            var existing = await ResolveAsync(db, clock, userId, Request("existing", today));
            Assert.Equal(created.PlanId, existing.PlanId);
            Assert.Equal(sessionId, existing.ActiveSession!.SessionId);
            Assert.Equal(timerId, existing.ActiveSession.ActiveTimerIntervalId);
            Assert.Equal(timerId, existing.PendingWriteId);
            Assert.False(existing.SessionStarted);

            var replacement = await ResolveAsync(db, clock, userId,
                Request("replace", today, version: 1, replace: true, confirmed: true));
            Assert.Equal("Adapted", replacement.Outcome);
            Assert.Contains(RollingPlanReason.ReplacementFutureOnly, replacement.ReasonCodes);
            var replacementOccurrences = replacement.Occurrences!;
            Assert.Equal(first.OccurrenceId, replacementOccurrences.Single(item => item.LocalDate == today).OccurrenceId);
            var replacedFuture = replacementOccurrences.Single(item => item.LocalDate == new DateOnly(2026, 6, 4));
            Assert.NotEqual(future.OccurrenceId, replacedFuture.OccurrenceId);
            Assert.Equal(future.OccurrenceId, replacedFuture.SourceOccurrenceId);
            Assert.True((await db.WorkoutDays.AsNoTracking().SingleAsync(row => row.Id == future.OccurrenceId!.Value))
                .IsRemovedByUserAdjustment);
            Assert.False((await db.WorkoutDays.AsNoTracking().SingleAsync(row => row.Id == first.OccurrenceId!.Value))
                .IsRemovedByUserAdjustment);
            Assert.Equal(2, replacement.PlanVersion);
            Assert.Equal(2, await db.WorkoutPlanSnapshots.AsNoTracking()
                .Where(row => row.UserId == userId).Select(row => row.Version).MaxAsync());
            var snapshotCount = await db.WorkoutPlanSnapshots.CountAsync(row => row.UserId == userId);
            var replay = await ResolveAsync(db, clock, userId,
                Request("replace", today, version: 1, replace: true, confirmed: true));
            Assert.Equal(replacement.PlanId, replay.PlanId);
            Assert.Equal(snapshotCount, await db.WorkoutPlanSnapshots.CountAsync(row => row.UserId == userId));
            Assert.Equal(sessionId, (await db.WorkoutSessionLogs.AsNoTracking()
                .SingleAsync(row => row.Id == sessionId)).Id);
        }
        finally { await CleanupAsync(db, userId); }
    }

    [PostgresFact]
    public async Task Late_pain_with_a_named_site_keeps_the_plan_and_other_account_is_isolated()
    {
        var connection = Connection();
        var clock = new FixedClock(new DateTimeOffset(2026, 6, 1, 10, 0, 0, TimeSpan.Zero));
        var today = new DateOnly(2026, 6, 1);
        await using var db = CreateContext(connection);
        var owner = await SeedAccountAsync(db);
        var other = await SeedAccountAsync(db);
        try
        {
            var created = await ResolveAsync(db, clock, owner, Request("open", today));
            var snapshotCount = await db.WorkoutPlanSnapshots.CountAsync(row => row.UserId == owner);
            db.WorkoutInjuryLogs.Add(new WorkoutInjuryLogRecord
            {
                Id = Guid.NewGuid(),
                UserId = owner,
                SiteFlag = 1,
                Status = "Acute",
                Since = today,
                Pain = 6,
                Date = today,
                CreatedAt = DateTime.UtcNow
            });
            await db.SaveChangesAsync();
            var latePain = await ResolveAsync(db, clock, owner, Request("pain", today, version: 1));
            Assert.Equal("Ready", latePain.Outcome);
            Assert.False(latePain.RequiresSafetyReview);
            Assert.Equal(snapshotCount, await db.WorkoutPlanSnapshots.CountAsync(row => row.UserId == owner));

            var previewAfterPain = await PreviewAsync(db, clock, owner,
                PreviewRequest("preview-pain", today, created.Occurrences![0].OccurrenceId!.Value,
                    RollingAdjustmentKind.Shorter, targetMinutes: 20));
            Assert.Equal("Ready", previewAfterPain.Outcome);
            Assert.False(previewAfterPain.RequiresSafetyReview);
            Assert.Equal(snapshotCount, await db.WorkoutPlanSnapshots.CountAsync(row => row.UserId == owner));
            Assert.Equal(0, await db.WorkoutPlanOccurrenceOverrides.CountAsync(row => row.UserId == owner));
            Assert.Equal(0, await db.WorkoutSessionLogs.CountAsync(row => row.UserId == owner));

            var otherResponse = await ResolveAsync(db, clock, other, Request("other-open", today));
            Assert.NotEqual(created.PlanId, otherResponse.PlanId);
            Assert.Equal(1, await db.WorkoutPlans.CountAsync(row => row.UserId == other && row.IsActive));
            var otherSource = await new PostgresRollingPlanSource(db, clock).LoadAsync(other, default);
            Assert.NotEqual(owner, other);
            Assert.NotEqual(created.PlanId, otherSource!.ActivePlan?.PlanId);
        }
        finally { await CleanupAsync(db, owner, other); }
    }

    [PostgresFact]
    public async Task Adjustment_previews_do_not_write_and_stale_version_returns_conflict()
    {
        var connection = Connection();
        var clock = new FixedClock(new DateTimeOffset(2026, 6, 1, 10, 0, 0, TimeSpan.Zero));
        var today = new DateOnly(2026, 6, 1);
        await using var db = CreateContext(connection);
        var userId = await SeedAccountAsync(db);
        try
        {
            var created = await ResolveAsync(db, clock, userId, Request("open", today));
            var occurrenceId = created.Occurrences!.First(item => item.LocalDate == new DateOnly(2026, 6, 4))
                .OccurrenceId!.Value;
            var snapshotCount = await db.WorkoutPlanSnapshots.CountAsync(row => row.UserId == userId);
            var overrideCount = await db.WorkoutPlanOccurrenceOverrides.CountAsync(row => row.UserId == userId);
            var day = await db.WorkoutDays.AsNoTracking().SingleAsync(row => row.Id == occurrenceId);

            var shorter = await PreviewAsync(db, clock, userId,
                PreviewRequest("preview-shorter", today, occurrenceId, RollingAdjustmentKind.Shorter,
                    targetMinutes: 20));
            Assert.Equal("Ready", shorter.Outcome);
            Assert.Equal(30, shorter.AdjustmentPreview!.BeforeDurationMinutes);
            Assert.Equal(20, shorter.AdjustmentPreview.AfterDurationMinutes);
            Assert.Equal(RollingPlanReason.ShorterSession, shorter.AdjustmentPreview.ReasonCode);
            Assert.True(shorter.AdjustmentPreview.IsReadOnly);
            Assert.False(shorter.SessionStarted);

            var easier = await PreviewAsync(db, clock, userId,
                PreviewRequest("preview-easier", today, occurrenceId, RollingAdjustmentKind.EasierVariation));
            Assert.Equal("Ready", easier.Outcome);
            Assert.Equal(2, Assert.Single(easier.AdjustmentPreview!.ExerciseChanges).BeforeSets);
            Assert.Equal(1, Assert.Single(easier.AdjustmentPreview.ExerciseChanges).AfterSets);

            var swap = await PreviewAsync(db, clock, userId,
                PreviewRequest("preview-swap", today, occurrenceId, RollingAdjustmentKind.SafeSwap,
                    swapExercise: "bodyweight-squat"));
            Assert.Equal("bodyweight-squat",
                Assert.Single(swap.AdjustmentPreview!.ExerciseChanges).AfterExerciseId);

            var replay = await PreviewAsync(db, clock, userId,
                PreviewRequest("preview-shorter", today, occurrenceId, RollingAdjustmentKind.Shorter,
                    targetMinutes: 20));
            Assert.Equal(shorter.AdjustmentPreview, replay.AdjustmentPreview);

            var stale = await PreviewAsync(db, clock, userId,
                PreviewRequest("preview-stale", today, occurrenceId, RollingAdjustmentKind.Shorter,
                    targetMinutes: 20, expectedVersion: 2));
            Assert.Equal("Unsolved", stale.Outcome);
            Assert.Equal(RollingPlanDiagnosticCode.StalePlanVersion, stale.DiagnosticCode);
            Assert.Null(stale.AdjustmentPreview);

            Assert.Equal(snapshotCount, await db.WorkoutPlanSnapshots.CountAsync(row => row.UserId == userId));
            Assert.Equal(overrideCount, await db.WorkoutPlanOccurrenceOverrides.CountAsync(row => row.UserId == userId));
            Assert.Equal(0, await db.WorkoutSessionLogs.CountAsync(row => row.UserId == userId));
            var after = await db.WorkoutDays.AsNoTracking().SingleAsync(row => row.Id == occurrenceId);
            Assert.Equal(day.Date, after.Date);
            Assert.Equal(day.WorkoutType, after.WorkoutType);
        }
        finally { await CleanupAsync(db, userId); }
    }

    private static ResolveWorkoutPlanRequest PreviewRequest(string key, DateOnly localDate, Guid occurrenceId,
        string kind, string? swapExercise = null, int? targetMinutes = null, int? expectedVersion = null) => new(
        localDate, "UTC", key, "rolling-catalog-1", null, null, false,
        null, null, null, null, null, RollingPlanContract.SupportedVersion, false, true,
        new RollingAdjustmentPreviewRequest(occurrenceId, kind, swapExercise, targetMinutes, expectedVersion));

    private static async Task<RollingPlanResolutionResponse> PreviewAsync(PostgresDbContext db, TimeProvider clock,
        Guid userId, ResolveWorkoutPlanRequest request) =>
        await new ResolveRollingPlanUseCase(new PostgresRollingPlanStore(db, clock))
            .ExecuteAsync(userId, request, occurrenceAdjustmentRoute: false, adjustmentPreviewRoute: true);
}
