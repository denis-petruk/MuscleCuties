using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using MuscleCuties.Core.Domain.Workout.Planning;
using MuscleCuties.Core.Domain.Workout.Planning.V2;
using MuscleCuties.Infrastructure.PostgreSql.Account.Deletion;
using MuscleCuties.Infrastructure.PostgreSql.Models.App;
using MuscleCuties.Infrastructure.PostgreSql.Persistence;
using MuscleCuties.Infrastructure.PostgreSql.Workout.ActiveSession;
using MuscleCuties.Infrastructure.PostgreSql.Workout.Planning;
using MuscleCuties.Infrastructure.PostgreSql.Workout.Session;
using MuscleCuties.UseCases.Features.Workout.ActiveSession;
using MuscleCuties.UseCases.Features.Workout.Planning;
using MuscleCuties.UseCases.Features.Workout.Planning.Contracts;
using MuscleCuties.UseCases.Features.Workout.Session.Contracts;
using Npgsql;
using Xunit;

namespace MuscleCuties.Registration.Integration.Tests;

/// <summary>A confirmed in-plan swap of a rolling day is a legitimate change of that slot, and the plan must survive it.</summary>
public sealed class RollingPlanSwapRecheckTests : IClassFixture<ReviewedFullBodyFloorFixture>
{
    private static readonly DateOnly Monday = new(2026, 6, 1);
    private static readonly DateOnly Thursday = new(2026, 6, 4);

    private static async Task<(PostgresDbContext Db, Guid UserId, RollingPlanResolutionResponse Created, Guid ThursdayDayId)>
        CreateAsync()
    {
        var connection = Environment.GetEnvironmentVariable("MC_REGISTRATION_WRITE_TEST_POSTGRES");
        Assert.False(string.IsNullOrWhiteSpace(connection));
        var parsed = new NpgsqlConnectionStringBuilder(connection);
        Assert.Equal("127.0.0.1", parsed.Host);
        Assert.StartsWith("mc_test_", parsed.Database, StringComparison.Ordinal);
        var db = new PostgresDbContext(new DbContextOptionsBuilder<PostgresDbContext>().UseNpgsql(connection).Options);
        var userId = await RollingPlanPersistenceTests.SeedAccountAsync(db);
        var created = await ResolveAsync(db, MondayClock(), userId, RollingPlanPersistenceTests.Request("open", Monday));
        Assert.Equal("Ready", created.Outcome);
        return (db, userId, created, created.Occurrences!.Single(item => item.LocalDate == Thursday).OccurrenceId!.Value);
    }

    private static async Task Dispose(PostgresDbContext db, Guid userId)
    {
        db.ChangeTracker.Clear();
        await new PostgresAccountPurgeStore(db, TimeProvider.System).PurgeAccountDataAsync(userId);
        await db.DisposeAsync();
    }

    private static FixedClock MondayClock() => new(new DateTimeOffset(2026, 6, 1, 10, 0, 0, TimeSpan.Zero));

    private static Task<RollingPlanResolutionResponse> ResolveAsync(PostgresDbContext db, TimeProvider clock,
        Guid userId, ResolveWorkoutPlanRequest request) =>
        new ResolveRollingPlanUseCase(new PostgresRollingPlanStore(db, clock)).ExecuteAsync(userId, request);

    /// <summary>Swaps the first row of the Thursday day to the first candidate the store offers, and returns both ids.</summary>
    private static async Task<(WorkoutDayExerciseRecord Row, int CandidateDefinitionId, int CandidatePublicId)> SwapFirstRowAsync(
        PostgresDbContext db, Guid userId, Guid thursdayDayId)
    {
        var store = new PostgresWorkoutPlanAndSessionStore(db, MondayClock());
        var rows = await db.WorkoutDayExercises.AsNoTracking()
            .Where(item => item.UserId == userId && item.WorkoutDayId == thursdayDayId)
            .OrderBy(item => item.PlanningSlotId).ToArrayAsync();
        var row = rows.First();
        var stableId = PostgresWorkoutPlanAndSessionStore.ToStableWorkoutIntId(row.Id);
        var candidates = await store.GetSwapCandidatesAsync(userId, stableId, CancellationToken.None);
        foreach (var candidateRow in rows)
        {
            if (candidates.Count > 0) break;
            row = candidateRow;
            stableId = PostgresWorkoutPlanAndSessionStore.ToStableWorkoutIntId(row.Id);
            candidates = await store.GetSwapCandidatesAsync(userId, stableId, CancellationToken.None);
        }
        Assert.NotEmpty(candidates);
        var candidate = candidates[0].ExerciseId;
        await store.SwapAsync(userId, new SwapWorkoutExerciseRequest(stableId, candidate, false), CancellationToken.None);
        var identity = await ExerciseIdentityLoader.LoadAsync(db, CancellationToken.None);
        var publicId = identity.PublicIdForDefinition(candidate) ?? throw new InvalidOperationException("No public mirror.");
        return (row, candidate, publicId);
    }

    [PostgresFact]
    public async Task Swap_then_leave_then_resolve_keeps_the_plan()
    {
        var (db, userId, created, thursdayDayId) = await CreateAsync();
        try
        {
            var (row, _, candidatePublicId) = await SwapFirstRowAsync(db, userId, thursdayDayId);

            var resolved = await ResolveAsync(db, MondayClock(), userId,
                RollingPlanPersistenceTests.Request("after-swap", Monday, created.PlanVersion));

            Assert.Equal("Ready", resolved.Outcome);
            Assert.Equal(created.PlanId, resolved.PlanId);
            var kept = await db.WorkoutDayExercises.AsNoTracking().SingleAsync(item => item.Id == row.Id);
            Assert.Equal(candidatePublicId, kept.ExerciseId);
        }
        finally { await Dispose(db, userId); }
    }

    [Theory]
    [InlineData(38, 60, 5, 2, null, true)] // a swap to an exercise with a slower tempo and a longer setup
    [InlineData(38, 60, 5, 3, null, false)] // the same swap with another number of sets
    [InlineData(39, 60, 4, 2, null, false)] // no swap, only the setup changed
    [InlineData(39, 45, 5, 2, null, false)] // no swap, only the tempo changed
    [InlineData(39, 45, 4, 2, 40, true)] // no swap: she logged a weight, so the suggested load is known now
    public void A_stored_day_accepts_a_swap_and_a_new_load_but_no_other_change(int exercise, int setup, int tempo, int sets,
        int? loadKg, bool matches)
    {
        static JsonElement Day(int exercise, int setup, int tempo, int sets, decimal? load)
        {
            ReadyMovement Move(string slot, int id, int seconds, int pace, int working, decimal? kg) => new(slot,
                new ReadyDose(id, "dose", default, working, 6, 10, pace, null, 120, 1, 40, 3,
                    kg is null ? SessionLoadStatusV2.CalibrationRequired : SessionLoadStatusV2.PrescribedLoad, kg),
                seconds / 60m, 1, seconds + working * 40 * pace);
            ReadyMovement[] moves = [Move("upper-push", exercise, setup, tempo, sets, load), Move("trunk", 54, 30, 4, 2, null)];
            return JsonSerializer.SerializeToElement(new ReadyPrescription("MC-FB-3D-B", default, 300, 0, 0, moves,
                300 + moves.Sum(move => move.TotalSeconds)), JsonSerializerOptions.Web);
        }

        Assert.Equal(matches, RollingEligiblePrescriptionReader.DoseMatches(Day(39, 45, 4, 2, null),
            Day(exercise, setup, tempo, sets, loadKg)));
    }

    [PostgresFact]
    public async Task A_workout_moved_to_an_unusual_day_still_offers_swaps_and_keeps_the_plan()
    {
        var (db, userId, created, thursdayDayId) = await CreateAsync();
        try
        {
            var moved = await ResolveAsync(db, MondayClock(), userId, RollingPlanPersistenceTests.Request("move", Monday,
                created.PlanVersion, moveId: thursdayDayId, moveDate: Thursday.AddDays(-1)));
            Assert.Contains(RollingPlanReason.OneOffMove, moved.ReasonCodes);

            var (row, _, candidatePublicId) = await SwapFirstRowAsync(db, userId, thursdayDayId);

            var resolved = await ResolveAsync(db, MondayClock(), userId,
                RollingPlanPersistenceTests.Request("after-moved-swap", Monday, moved.PlanVersion));
            Assert.Equal("Ready", resolved.Outcome);
            Assert.Equal(candidatePublicId,
                (await db.WorkoutDayExercises.AsNoTracking().SingleAsync(item => item.Id == row.Id)).ExerciseId);
        }
        finally { await Dispose(db, userId); }
    }

    [PostgresFact]
    public async Task A_logged_exercise_does_not_make_every_later_plan_preview_stale()
    {
        var (db, userId, _, thursdayDayId) = await CreateAsync();
        try
        {
            // An exercise with one id in the public catalog and another in the planner is what made the two sides differ.
            var identity = await ExerciseIdentityLoader.LoadAsync(db, CancellationToken.None);
            var row = (await db.WorkoutDayExercises.AsNoTracking()
                    .Where(item => item.UserId == userId && item.WorkoutDayId == thursdayDayId).ToArrayAsync())
                .First(item => WorkoutDayExerciseIdSpace.DefinitionIdOf(identity, item.PlanningTemplateId, item.PlanningSlotId,
                    item.ExerciseId) != item.ExerciseId);
            var logId = Guid.NewGuid();
            db.WorkoutLogs.Add(new WorkoutLogRecord { Id = logId, UserId = userId, WorkoutDayId = row.WorkoutDayId,
                Date = Monday, CompletionPercent = 100, CreatedAt = DateTime.UtcNow });
            db.WorkoutExerciseLogs.Add(new WorkoutExerciseLogRecord { Id = Guid.NewGuid(), UserId = userId, WorkoutLogId = logId,
                WorkoutDayExerciseId = row.Id, ExerciseId = row.ExerciseId, CompletedSets = 2, CompletedReps = 12, WeightKg = 40 });
            await db.SaveChangesAsync();

            var source = await new PostgresStrengthPlanPreviewSourceV020(db).LoadAsync(userId, CancellationToken.None);

            Assert.Equal(await PlanningInputFingerprint.LoadHistoryAsync(db, userId, CancellationToken.None),
                source!.HistoryFingerprint);
        }
        finally { await Dispose(db, userId); }
    }

    [PostgresFact]
    public async Task Swap_then_start_runs_the_swapped_exercise()
    {
        var (db, userId, created, thursdayDayId) = await CreateAsync();
        try
        {
            var (row, _, candidatePublicId) = await SwapFirstRowAsync(db, userId, thursdayDayId);
            var thursdayClock = new FixedClock(new DateTimeOffset(2026, 6, 4, 10, 0, 0, TimeSpan.Zero));
            await ResolveAsync(db, thursdayClock, userId,
                RollingPlanPersistenceTests.Request("thursday", Thursday, created.PlanVersion));

            var sessionId = Guid.NewGuid();
            var activeStore = new PostgresWorkoutActiveSessionStore(db, new PostgresIdempotencyExecutor(), thursdayClock);
            await activeStore.StartSessionAsync(userId, new StartWorkoutSessionCommand("swap-start", sessionId,
                "Rolling strength", thursdayClock.GetUtcNow().UtcDateTime,
                PlannedWorkoutDayId: PostgresWorkoutPlanAndSessionStore.ToStableWorkoutIntId(thursdayDayId)),
                CancellationToken.None);

            var frozen = PlannedPrescriptionSnapshot.Deserialize((await db.WorkoutSessionLogs.AsNoTracking()
                .SingleAsync(item => item.Id == sessionId)).PlannedPrescriptionSnapshotJson)!;
            Assert.Equal(candidatePublicId, frozen.Exercises.Single(item => item.Id == row.Id).ExerciseId);
        }
        finally { await Dispose(db, userId); }
    }

    [PostgresFact]
    public async Task A_changed_dose_after_a_swap_keeps_the_plan_and_the_stored_day()
    {
        var (db, userId, created, thursdayDayId) = await CreateAsync();
        try
        {
            var (row, _, _) = await SwapFirstRowAsync(db, userId, thursdayDayId);
            await db.WorkoutDayExercises.Where(item => item.Id == row.Id)
                .ExecuteUpdateAsync(item => item.SetProperty(x => x.Sets, x => x.Sets + 1));

            var resolved = await ResolveAsync(db, MondayClock(), userId,
                RollingPlanPersistenceTests.Request("changed-dose", Monday, created.PlanVersion));

            // A stored day that no longer matches today's recipe stays startable as stored, so the plan is not refused.
            Assert.Equal("Ready", resolved.Outcome);
            Assert.Equal(created.PlanId, resolved.PlanId);
            Assert.Equal(row.Sets + 1, await db.WorkoutDayExercises.AsNoTracking().Where(item => item.Id == row.Id)
                .Select(item => item.Sets).SingleAsync());
        }
        finally { await Dispose(db, userId); }
    }

    [PostgresFact]
    public async Task An_edited_workout_refuses_a_swap_and_offers_nothing()
    {
        var (db, userId, created, thursdayDayId) = await CreateAsync();
        try
        {
            var store = new PostgresWorkoutPlanAndSessionStore(db, MondayClock());
            var rows = await db.WorkoutDayExercises.AsNoTracking()
                .Where(item => item.UserId == userId && item.WorkoutDayId == thursdayDayId)
                .OrderBy(item => item.PlanningSlotId).ToArrayAsync();
            var row = rows.First();
            var stableId = PostgresWorkoutPlanAndSessionStore.ToStableWorkoutIntId(row.Id);
            var offered = await store.GetSwapCandidatesAsync(userId, stableId, CancellationToken.None);
            foreach (var candidateRow in rows)
            {
                if (offered.Count > 0) break;
                row = candidateRow;
                stableId = PostgresWorkoutPlanAndSessionStore.ToStableWorkoutIntId(row.Id);
                offered = await store.GetSwapCandidatesAsync(userId, stableId, CancellationToken.None);
            }
            Assert.NotEmpty(offered);

            var edit = new OccurrencePrescriptionV1([new OccurrenceSlotV1(0, "edited-slot", 1, 1, 0, 1, 1, 8, 2, 60, null, "Bodyweight", null, false)],
                new OccurrenceTimingV1(0, 0, 0, 0, 0, 0, 0, 0, 0, 0));
            db.Set<OccurrencePrescriptionAdjustmentRecord>().Add(new OccurrencePrescriptionAdjustmentRecord
            {
                UserId = userId, WorkoutDayId = thursdayDayId, PlanId = created.PlanId!.Value, SourceId = Guid.NewGuid(),
                RevisionId = created.RevisionId!.Value, AdjustmentId = Guid.NewGuid(), OccurrenceVersion = 1, SchemaVersion = 1,
                Kind = "Shorter", Status = "Active", BaselineFingerprint = new string((char)97, 64), ProposalFingerprint = new string((char)98, 64),
                BeforePrescription = edit, AfterPrescription = edit, CreatedAtUtc = DateTime.UtcNow,
            });
            await db.SaveChangesAsync();

            Assert.Empty(await store.GetSwapCandidatesAsync(userId, stableId, CancellationToken.None));
            var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => store.SwapAsync(userId,
                new SwapWorkoutExerciseRequest(stableId, offered[0].ExerciseId, false), CancellationToken.None));
            Assert.Equal(WorkoutSwapRefusedException.AfterOccurrenceEditCode, refused.Message);
            Assert.Equal(row.ExerciseId, (await db.WorkoutDayExercises.AsNoTracking().SingleAsync(item => item.Id == row.Id)).ExerciseId);
        }
        finally { await Dispose(db, userId); }
    }

    [PostgresFact]
    public async Task A_substitute_that_breaks_the_day_is_neither_offered_nor_accepted()
    {
        var (db, userId, created, thursdayDayId) = await CreateAsync();
        try
        {
            var store = new PostgresWorkoutPlanAndSessionStore(db, MondayClock());
            var rows = await db.WorkoutDayExercises.AsNoTracking()
                .Where(item => item.UserId == userId && item.WorkoutDayId == thursdayDayId)
                .OrderBy(item => item.PlanningSlotId).ToArrayAsync();
            var row = rows.First();
            var stableId = PostgresWorkoutPlanAndSessionStore.ToStableWorkoutIntId(row.Id);
            var offered = await store.GetSwapCandidatesAsync(userId, stableId, CancellationToken.None);
            foreach (var candidateRow in rows)
            {
                if (offered.Count > 0) break;
                row = candidateRow;
                stableId = PostgresWorkoutPlanAndSessionStore.ToStableWorkoutIntId(row.Id);
                offered = await store.GetSwapCandidatesAsync(userId, stableId, CancellationToken.None);
            }
            Assert.NotEmpty(offered);

            // A dose that the plan no longer prescribes: no substitute gives the day a valid plan.
            await db.WorkoutDayExercises.Where(item => item.Id == row.Id)
                .ExecuteUpdateAsync(item => item.SetProperty(x => x.Sets, x => x.Sets + 1));
            Assert.Empty(await store.GetSwapCandidatesAsync(userId, stableId, CancellationToken.None));
            await Assert.ThrowsAsync<InvalidOperationException>(() => store.SwapAsync(userId,
                new SwapWorkoutExerciseRequest(stableId, offered[0].ExerciseId, false), CancellationToken.None));
            Assert.Equal(row.ExerciseId, (await db.WorkoutDayExercises.AsNoTracking().SingleAsync(item => item.Id == row.Id)).ExerciseId);
        }
        finally { await Dispose(db, userId); }
    }

    [PostgresFact]
    public async Task Plain_replace_without_a_swap_previews_a_comparison()
    {
        var (db, userId, created, _) = await CreateAsync();
        try
        {
            var preview = await ResolveAsync(db, MondayClock(), userId,
                RollingPlanPersistenceTests.Request("control-preview", Monday, created.PlanVersion, replace: true));
            Assert.True(preview.Replacement is not null, preview.Outcome + " " + string.Join(",", preview.ReasonCodes) + " " + preview.NextAction);
        }
        finally { await Dispose(db, userId); }
    }

    [PostgresFact]
    public async Task Explicit_replace_recovers_a_swapped_day_that_no_longer_passes()
    {
        var (db, userId, created, thursdayDayId) = await CreateAsync();
        try
        {
            var (row, _, _) = await SwapFirstRowAsync(db, userId, thursdayDayId);
            await db.WorkoutDayExercises.Where(item => item.Id == row.Id)
                .ExecuteUpdateAsync(item => item.SetProperty(x => x.Sets, x => x.Sets + 1));

            var preview = await ResolveAsync(db, MondayClock(), userId,
                RollingPlanPersistenceTests.Request("broken-replace-preview", Monday, created.PlanVersion, replace: true));
            Assert.True(preview.Replacement is not null, preview.Outcome + " " + string.Join(",", preview.ReasonCodes) + " " + preview.NextAction);

            var applied = await ResolveAsync(db, MondayClock(), userId,
                RollingPlanPersistenceTests.Request("broken-replace-apply", Monday, created.PlanVersion, replace: true, confirmed: true));
            Assert.Equal("Adapted", applied.Outcome);
            Assert.Equal(created.PlanId, applied.PlanId);
        }
        finally { await Dispose(db, userId); }
    }

    [PostgresFact]
    public async Task Explicit_replace_after_a_swap_previews_the_swapped_exercise_and_applies()
    {
        var (db, userId, created, thursdayDayId) = await CreateAsync();
        try
        {
            var (_, _, candidatePublicId) = await SwapFirstRowAsync(db, userId, thursdayDayId);

            var preview = await ResolveAsync(db, MondayClock(), userId,
                RollingPlanPersistenceTests.Request("replace-preview", Monday, created.PlanVersion, replace: true));
            Assert.NotNull(preview.Replacement);
            var swappedName = (await db.Exercises.AsNoTracking().SingleAsync(item => item.Id == candidatePublicId)).Name;
            Assert.Contains(swappedName, preview.Replacement!.Removed);

            var applied = await ResolveAsync(db, MondayClock(), userId,
                RollingPlanPersistenceTests.Request("replace-apply", Monday, created.PlanVersion, replace: true, confirmed: true));
            Assert.Equal("Adapted", applied.Outcome);
            Assert.Equal(created.PlanId, applied.PlanId);
        }
        finally { await Dispose(db, userId); }
    }
}
