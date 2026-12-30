using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using MuscleCuties.Core.Domain.Workout.Planning;
using MuscleCuties.Core.Domain.Workout.Planning.V2;
using MuscleCuties.Core.Models.Enums.Users;
using MuscleCuties.Core.Models.Enums.Workout;
using MuscleCuties.Infrastructure.PostgreSql.Models.App;
using MuscleCuties.Infrastructure.PostgreSql.Persistence;
using MuscleCuties.Infrastructure.PostgreSql.Workout.ActiveSession;
using MuscleCuties.Infrastructure.PostgreSql.Workout.Planning;
using MuscleCuties.Infrastructure.PostgreSql.Workout.Session;
using MuscleCuties.UseCases.Features.Workout.ActiveSession;
using MuscleCuties.UseCases.Features.Workout.Overview.Contracts;
using MuscleCuties.UseCases.Features.Workout.Planning;
using MuscleCuties.UseCases.Features.Workout.Session.Contracts;
using Npgsql;

namespace MuscleCuties.Registration.Integration.Tests;

/// <summary>Persistence guards for in-session swaps (G-07) and whole-occurrence rescheduling (G-06).</summary>
public sealed class WorkoutSwapAndRescheduleSafetyTests
{
    private const string ConnectionVariable = "MC_REGISTRATION_WRITE_TEST_POSTGRES";
    private const string LocalHost = "127.0.0.1";
    private const string SyntheticDatabasePrefix = "mc_";
    private const int LatPulldownId = 142;
    private const int PullUpId = 141;
    private const int BackSquatId = 121;

    // The swap API speaks reviewed definition ids; the day exercise carries the planning id in its
    // ENGINE_<id> catalog code and the store translates it through the persisted source id.
    [PostgresFact]
    public async Task BodyweightProfileSwapNeverOffersOrAcceptsAPullUp()
    {
        await using var database = Open();
        var userId = await SeedUserAsync(database, nameof(Equipment.Bodyweight));
        try
        {
            var dayExerciseId = await SeedStrengthDayAsync(database, userId, LatPulldownId);
            var pullUpDefinitionId = await DefinitionIdAsync(database, PullUpId);
            var store = new PostgresWorkoutPlanAndSessionStore(database);

            var candidates = await store.GetSwapCandidatesAsync(userId, dayExerciseId, CancellationToken.None);
            Xunit.Assert.DoesNotContain(candidates, candidate => candidate.ExerciseId == pullUpDefinitionId);

            var failure = await Xunit.Assert.ThrowsAsync<InvalidOperationException>(() => store.SwapAsync(userId,
                new SwapWorkoutExerciseRequest(dayExerciseId, pullUpDefinitionId, true), CancellationToken.None));
            Xunit.Assert.Equal(ExerciseSwapEligibilityRule.NoEligibleReviewedSubstituteCode, failure.Message);
            Xunit.Assert.False(await database.UserExercisePreferences.AsNoTracking()
                .AnyAsync(row => row.UserId == userId));
        }
        finally
        {
            await database.Users.Where(user => user.Id == userId).ExecuteDeleteAsync();
        }
    }

    [PostgresFact]
    public async Task MissingEquipmentProfileYieldsNoSwapCandidates()
    {
        await using var database = Open();
        var userId = await SeedUserAsync(database, string.Empty);
        try
        {
            var dayExerciseId = await SeedStrengthDayAsync(database, userId, LatPulldownId);
            var pullUpDefinitionId = await DefinitionIdAsync(database, PullUpId);
            var store = new PostgresWorkoutPlanAndSessionStore(database);

            Xunit.Assert.Empty(await store.GetSwapCandidatesAsync(userId, dayExerciseId, CancellationToken.None));
            var failure = await Xunit.Assert.ThrowsAsync<InvalidOperationException>(() => store.SwapAsync(userId,
                new SwapWorkoutExerciseRequest(dayExerciseId, pullUpDefinitionId, false), CancellationToken.None));
            Xunit.Assert.Equal(ExerciseSwapEligibilityRule.EquipmentProfileMissingCode, failure.Message);
        }
        finally
        {
            await database.Users.Where(user => user.Id == userId).ExecuteDeleteAsync();
        }
    }

    // The synthetic day carries the reviewed metadata of its ENGINE_<id> exercise, so this asserts the
    // two-session rule rather than the fail-closed metadata guard.
    [PostgresFact]
    public async Task RescheduleMovesTheWholeOccurrenceAndRejectsAThirdActivityOnADay()
    {
        await using var database = Open();
        var userId = await SeedUserAsync(database, nameof(Equipment.FullGym));
        try
        {
            var today = DateOnly.FromDateTime(DateTime.UtcNow);
            var planId = Guid.CreateVersion7();
            database.WorkoutPlans.Add(new WorkoutPlanRecord
            {
                Id = planId,
                UserId = userId,
                Name = "Synthetic plan",
                IsActive = true,
                CreatedAt = DateTime.UtcNow
            });
            var strength = Day(userId, planId, today, WorkoutActivityType.GeneralStrength, 1);
            var walking = Day(userId, planId, today.AddDays(1), WorkoutActivityType.Walking, 1);
            var yoga = Day(userId, planId, today.AddDays(2), WorkoutActivityType.Yoga, 1);
            var cycling = Day(userId, planId, today.AddDays(2), WorkoutActivityType.Cycling, 2);
            database.WorkoutDays.AddRange(strength, walking, yoga, cycling);
            var strengthExerciseId = await database.Exercises.AsNoTracking()
                .Where(exercise => exercise.Code == $"ENGINE_{LatPulldownId}")
                .Select(exercise => exercise.Id).SingleAsync();
            // Strength muscles must be readable, or the reschedule fails closed.
            database.WorkoutDayExercises.Add(new WorkoutDayExerciseRecord
            {
                Id = Guid.CreateVersion7(),
                UserId = userId,
                WorkoutDayId = strength.Id,
                ExerciseId = strengthExerciseId,
                Sets = 2,
                Reps = 10
            });
            await database.SaveChangesAsync();
            var store = new PostgresWorkoutPlanAndSessionStore(database);

            await store.RescheduleAsync(userId, new RescheduleWorkoutDayRequest(
                PostgresWorkoutPlanAndSessionStore.ToStableWorkoutIntId(strength.Id), today.AddDays(1)),
                CancellationToken.None);
            var moved = await database.WorkoutDays.AsNoTracking().SingleAsync(day => day.Id == strength.Id);
            Xunit.Assert.Equal(today.AddDays(1), moved.Date);
            Xunit.Assert.Equal((int)WorkoutActivityType.GeneralStrength, moved.ActivityTypeId);
            // jsonb normalizes whitespace on the round trip; the occurrence must stay semantically identical.
            Xunit.Assert.True(JsonNode.DeepEquals(
                    JsonNode.Parse(strength.PlannedActivityPrescriptionJson!),
                    JsonNode.Parse(moved.PlannedActivityPrescriptionJson!)),
                "The moved occurrence keeps its planned prescription.");
            Xunit.Assert.Equal(WorkoutSessionOrderingRule.FirstSessionOrder, moved.DayOrder);
            var walkingAfter = await database.WorkoutDays.AsNoTracking().SingleAsync(day => day.Id == walking.Id);
            Xunit.Assert.Equal((int)WorkoutActivityType.Walking, walkingAfter.ActivityTypeId);
            Xunit.Assert.Equal(WorkoutSessionOrderingRule.FirstSessionOrder + 1, walkingAfter.DayOrder);

            var rejection = await Xunit.Assert.ThrowsAsync<WorkoutRescheduleRejectedException>(() =>
                store.RescheduleAsync(userId, new RescheduleWorkoutDayRequest(
                    PostgresWorkoutPlanAndSessionStore.ToStableWorkoutIntId(walking.Id), today.AddDays(2)),
                    CancellationToken.None));
            Xunit.Assert.Contains(WorkoutScheduleValidationRule.TooManySessions, rejection.Message);
        }
        finally
        {
            await database.Users.Where(user => user.Id == userId).ExecuteDeleteAsync();
        }
    }

    [PostgresFact]
    public async Task GeneratedOpenSessionSwapShowsTheNewExerciseAndLogsItUnderIt()
    {
        await using var database = Open();
        var userId = await SeedUserAsync(database, nameof(Equipment.FullGym));
        try
        {
            var seeded = await SeedOpenSessionAsync(database, userId, generated: true);
            var store = new PostgresWorkoutPlanAndSessionStore(database);
            var target = await FirstSwapTargetAsync(store, userId, seeded.RowAStable, seeded.DefinitionB);
            var targetPublicId = await PublicIdAsync(database, target);

            await store.SwapAsync(userId, new SwapWorkoutExerciseRequest(seeded.RowAStable, target, false), CancellationToken.None);

            var detail = await store.GetDetailAsync(userId, seeded.DayStable, CancellationToken.None);
            var shown = detail.Exercises.Single(exercise => exercise.WorkoutDayExerciseId == seeded.RowAStable);
            Xunit.Assert.Equal(targetPublicId, shown.ExerciseId);

            await store.LogAsync(userId, new LogWorkoutSessionRequest(seeded.DayStable, seeded.Date,
                [new WorkoutExerciseLogDto(seeded.RowAStable, shown.ExerciseId, 2, 10, 40f)], seeded.SessionId), CancellationToken.None);

            var logged = await database.WorkoutExerciseLogs.AsNoTracking()
                .SingleAsync(row => row.UserId == userId && row.WorkoutDayExerciseId == seeded.RowAId);
            Xunit.Assert.Equal(target, logged.ExerciseId);
            var other = await database.WorkoutDayExercises.AsNoTracking().SingleAsync(row => row.Id == seeded.RowBId);
            Xunit.Assert.Equal(seeded.DefinitionB, other.ExerciseId);
            var session = await database.WorkoutSessionLogs.AsNoTracking().SingleAsync(row => row.Id == seeded.SessionId);
            var frozen = PlannedPrescriptionSnapshot.Deserialize(session.PlannedPrescriptionSnapshotJson)!;
            Xunit.Assert.Equal(target, frozen.Exercises.Single(item => item.Id == seeded.RowAId).ExerciseId);
            Xunit.Assert.Equal(target, frozen.GenerationV2!.Exercises.Single(item => item.SlotId == SlotA).ExerciseId);
            var frozenB = frozen.GenerationV2!.Exercises.Single(item => item.SlotId == SlotB);
            Xunit.Assert.Equal(seeded.DefinitionB, frozenB.ExerciseId);
            Xunit.Assert.Equal("Back Squat", frozenB.ExerciseName);
            Xunit.Assert.Equal("PrescribedLoad", frozenB.LoadStatus);
        }
        finally
        {
            await database.Users.Where(user => user.Id == userId).ExecuteDeleteAsync();
        }
    }

    [PostgresFact]
    public async Task LegacyOpenSessionSwapShowsTheNewExerciseAndLogsItUnderIt()
    {
        await using var database = Open();
        var userId = await SeedUserAsync(database, nameof(Equipment.FullGym));
        try
        {
            var seeded = await SeedOpenSessionAsync(database, userId, generated: false);
            var store = new PostgresWorkoutPlanAndSessionStore(database);
            var target = await FirstSwapTargetAsync(store, userId, seeded.RowAStable, seeded.DefinitionB);
            var targetPublicId = await PublicIdAsync(database, target);

            await store.SwapAsync(userId, new SwapWorkoutExerciseRequest(seeded.RowAStable, target, false), CancellationToken.None);

            var detail = await store.GetDetailAsync(userId, seeded.DayStable, CancellationToken.None);
            var shown = detail.Exercises.Single(exercise => exercise.WorkoutDayExerciseId == seeded.RowAStable);
            Xunit.Assert.Equal(targetPublicId, shown.ExerciseId);

            await store.LogAsync(userId, new LogWorkoutSessionRequest(seeded.DayStable, seeded.Date,
                [new WorkoutExerciseLogDto(seeded.RowAStable, shown.ExerciseId, 2, 10, 40f)], seeded.SessionId), CancellationToken.None);

            var logged = await database.WorkoutExerciseLogs.AsNoTracking()
                .SingleAsync(row => row.UserId == userId && row.WorkoutDayExerciseId == seeded.RowAId);
            Xunit.Assert.Equal(targetPublicId, logged.ExerciseId);
            var other = await database.WorkoutDayExercises.AsNoTracking().SingleAsync(row => row.Id == seeded.RowBId);
            Xunit.Assert.Equal(seeded.PublicB, other.ExerciseId);
        }
        finally
        {
            await database.Users.Where(user => user.Id == userId).ExecuteDeleteAsync();
        }
    }

    [PostgresFact]
    public async Task SwapAfterALoggedSetIsRefusedAndOffersNoCandidates()
    {
        await using var database = Open();
        var userId = await SeedUserAsync(database, nameof(Equipment.FullGym));
        try
        {
            var seeded = await SeedOpenSessionAsync(database, userId, generated: true);
            database.ExerciseSetLogs.Add(new ExerciseSetLogRecord
            {
                Id = Guid.NewGuid(),
                UserId = userId,
                WorkoutSessionLogId = seeded.SessionId,
                ExerciseId = seeded.DefinitionA.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ExerciseName = "Lat Pulldown",
                SetNumber = 1,
                WeightKg = 40m,
                RepsCompleted = 10,
                IsObserved = true,
                CreatedAt = DateTime.UtcNow
            });
            await database.SaveChangesAsync();
            var store = new PostgresWorkoutPlanAndSessionStore(database);
            var candidates = await store.GetSwapCandidatesAsync(userId, seeded.RowAStable, CancellationToken.None);
            Xunit.Assert.Empty(candidates);

            var failure = await Xunit.Assert.ThrowsAsync<InvalidOperationException>(() => store.SwapAsync(userId,
                new SwapWorkoutExerciseRequest(seeded.RowAStable, seeded.DefinitionB, false), CancellationToken.None));
            Xunit.Assert.Equal(PostgresWorkoutPlanAndSessionStore.SwapAfterLoggedSetCode, failure.Message);
            Xunit.Assert.Equal(seeded.DefinitionA, (await database.WorkoutDayExercises.AsNoTracking()
                .SingleAsync(row => row.Id == seeded.RowAId)).ExerciseId);
        }
        finally
        {
            await database.Users.Where(user => user.Id == userId).ExecuteDeleteAsync();
        }
    }

    [PostgresFact]
    public async Task ReplayingTheSameSwapInAnOpenSessionChangesNothingTheSecondTime()
    {
        await using var database = Open();
        var userId = await SeedUserAsync(database, nameof(Equipment.FullGym));
        try
        {
            var seeded = await SeedOpenSessionAsync(database, userId, generated: true);
            var store = new PostgresWorkoutPlanAndSessionStore(database);
            var target = await FirstSwapTargetAsync(store, userId, seeded.RowAStable, seeded.DefinitionB);
            var request = new SwapWorkoutExerciseRequest(seeded.RowAStable, target, false);
            await store.SwapAsync(userId, request, CancellationToken.None);
            var sessionAfterFirst = (await database.WorkoutSessionLogs.AsNoTracking()
                .SingleAsync(row => row.Id == seeded.SessionId)).PlannedPrescriptionSnapshotJson;

            await store.SwapAsync(userId, request, CancellationToken.None);

            var session = await database.WorkoutSessionLogs.AsNoTracking().SingleAsync(row => row.Id == seeded.SessionId);
            Xunit.Assert.Equal(sessionAfterFirst, session.PlannedPrescriptionSnapshotJson);
            Xunit.Assert.Equal(target, (await database.WorkoutDayExercises.AsNoTracking()
                .SingleAsync(row => row.Id == seeded.RowAId)).ExerciseId);
        }
        finally
        {
            await database.Users.Where(user => user.Id == userId).ExecuteDeleteAsync();
        }
    }

    private const string SlotA = "v2-lat-0";
    private const string SlotB = "v2-pull-1";

    private sealed record SeededSession(Guid DayId, int DayStable, Guid RowAId, int RowAStable, Guid RowBId,
        int RowBStable, Guid SessionId, DateOnly Date, int DefinitionA, int DefinitionB, int PublicB);

    private static async Task<int> FirstSwapTargetAsync(PostgresWorkoutPlanAndSessionStore store, Guid userId, int rowStable,
        int excludedDefinitionId)
    {
        var candidates = await store.GetSwapCandidatesAsync(userId, rowStable, CancellationToken.None);
        // A candidate already in the session would give two rows of one exercise, which the detail cannot show.
        var target = candidates.FirstOrDefault(candidate => candidate.ExerciseId != excludedDefinitionId);
        Xunit.Assert.NotNull(target);
        return target.ExerciseId;
    }

    private static async Task<int> PublicIdAsync(PostgresDbContext database, int definitionId)
    {
        var identity = await ExerciseIdentityLoader.LoadAsync(database, CancellationToken.None);
        return identity.PublicIdForDefinition(definitionId) ?? throw new InvalidOperationException("No public mirror.");
    }

    /// <summary>An open session of a strength day with two exercises: lat pulldown in slot A and back squat in slot B.</summary>
    private static async Task<SeededSession> SeedOpenSessionAsync(PostgresDbContext database, Guid userId, bool generated)
    {
        var planId = Guid.CreateVersion7();
        var dayId = Guid.CreateVersion7();
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        database.WorkoutPlans.Add(new WorkoutPlanRecord { Id = planId, UserId = userId, Name = "Synthetic plan", IsActive = true, CreatedAt = DateTime.UtcNow });
        database.WorkoutDays.Add(new WorkoutDayRecord
        {
            Id = dayId, UserId = userId, WorkoutPlanId = planId, DayOfWeek = (int)today.DayOfWeek, WeekIndex = 0, Date = today,
            WorkoutType = "Strength", Name = "Synthetic strength", ActivityTypeId = (int)WorkoutActivityType.GeneralStrength
        });
        var definitionA = await DefinitionIdAsync(database, LatPulldownId);
        var definitionB = await DefinitionIdAsync(database, BackSquatId);
        var publicA = await PublicIdAsync(database, definitionA);
        var publicB = await PublicIdAsync(database, definitionB);
        var rowA = new WorkoutDayExerciseRecord
        {
            Id = Guid.CreateVersion7(), UserId = userId, WorkoutDayId = dayId, Sets = 2, Reps = 10,
            ExerciseId = generated ? definitionA : publicA,
            PlanningTemplateId = generated ? "MC-V2" : null, PlanningSlotId = generated ? SlotA : null
        };
        var rowB = new WorkoutDayExerciseRecord
        {
            Id = Guid.CreateVersion7(), UserId = userId, WorkoutDayId = dayId, Sets = 2, Reps = 8,
            ExerciseId = generated ? definitionB : publicB,
            PlanningTemplateId = generated ? "MC-V2" : null, PlanningSlotId = generated ? SlotB : null
        };
        database.WorkoutDayExercises.AddRange(rowA, rowB);
        var exercises = new[] { PlannedExerciseSnapshot.FromRecord(rowA), PlannedExerciseSnapshot.FromRecord(rowB) };
        GenerationSessionV2? generation = generated
            ? new GenerationSessionV2(0, today.DayOfWeek, today, (int)WorkoutActivityType.GeneralStrength, 5, 30m,
                [
                    new GenerationExerciseV2(0, definitionA, "Lat Pulldown", 0, 2, 8, 12, 2, 90, "PrescribedLoad", 40m, null, false, "Synthetic") { SlotId = SlotA },
                    new GenerationExerciseV2(1, definitionB, "Back Squat", 0, 2, 8, 10, 2, 90, "PrescribedLoad", 0m, null, false, "Synthetic") { SlotId = SlotB }
                ])
            : null;
        var snapshot = new PlannedPrescriptionSnapshot(dayId, "Synthetic strength", "Strength",
            (int)WorkoutActivityType.GeneralStrength, null, exercises) { GenerationV2 = generation };
        var sessionId = Guid.CreateVersion7();
        database.WorkoutSessionLogs.Add(new WorkoutSessionLogRecord
        {
            Id = sessionId, UserId = userId, PlannedWorkoutDayId = dayId, PlannedLocalDate = today, WorkoutName = "Synthetic strength",
            StartedAt = DateTime.UtcNow, PlannedPrescriptionSnapshotJson = snapshot.Serialize()
        });
        await database.SaveChangesAsync();
        return new SeededSession(dayId, PostgresWorkoutPlanAndSessionStore.ToStableWorkoutIntId(dayId), rowA.Id,
            PostgresWorkoutPlanAndSessionStore.ToStableWorkoutIntId(rowA.Id), rowB.Id,
            PostgresWorkoutPlanAndSessionStore.ToStableWorkoutIntId(rowB.Id), sessionId, today, definitionA, definitionB, publicB);
    }

    [PostgresFact]
    public async Task SwapBeforeAnySessionShowsTheNewExerciseAndStartFreezesIt()
    {
        await using var database = Open();
        var userId = await SeedUserAsync(database, nameof(Equipment.FullGym));
        try
        {
            var seeded = await SeedAcceptedGeneratedDayAsync(database, userId);
            var store = new PostgresWorkoutPlanAndSessionStore(database);
            var target = await FirstSwapTargetAsync(store, userId, seeded.RowAStable, seeded.DefinitionB);
            var targetPublicId = await PublicIdAsync(database, target);
            var targetDefinitionName = (await database.WorkoutExerciseDefinitions.AsNoTracking()
                .SingleAsync(definition => definition.Id == target)).Name;

            await store.SwapAsync(userId, new SwapWorkoutExerciseRequest(seeded.RowAStable, target, false), CancellationToken.None);

            // No session yet: the detail is rebuilt from the accepted plan and must show the swapped row.
            var before = await store.GetDetailAsync(userId, seeded.DayStable, CancellationToken.None);
            var shown = before.Exercises.Single(exercise => exercise.WorkoutDayExerciseId == seeded.RowAStable);
            Xunit.Assert.Equal(targetPublicId, shown.ExerciseId);
            Xunit.Assert.Equal(await PublicNameAsync(database, targetPublicId), shown.Name);

            var sessionId = Guid.NewGuid();
            var activeStore = new PostgresWorkoutActiveSessionStore(database, new PostgresIdempotencyExecutor(), TimeProvider.System);
            await activeStore.StartSessionAsync(userId, new StartWorkoutSessionCommand("swap-before-start", sessionId,
                "Synthetic strength", DateTime.UtcNow, PlannedWorkoutDayId: seeded.DayStable), CancellationToken.None);

            var frozen = PlannedPrescriptionSnapshot.Deserialize((await database.WorkoutSessionLogs.AsNoTracking()
                .SingleAsync(row => row.Id == sessionId)).PlannedPrescriptionSnapshotJson)!;
            Xunit.Assert.Equal(target, frozen.Exercises.Single(item => item.Id == seeded.RowAId).ExerciseId);
            var generated = frozen.GenerationV2!.Exercises.Single(item => item.SlotId == SlotA);
            Xunit.Assert.Equal(target, generated.ExerciseId);
            Xunit.Assert.Equal(targetDefinitionName, generated.ExerciseName);
            Xunit.Assert.Null(generated.PrescribedLoadKg);

            await store.LogAsync(userId, new LogWorkoutSessionRequest(seeded.DayStable, seeded.Date,
                [new WorkoutExerciseLogDto(seeded.RowAStable, shown.ExerciseId, 2, 10, 40f)], sessionId), CancellationToken.None);
            var logged = await database.WorkoutExerciseLogs.AsNoTracking()
                .SingleAsync(row => row.UserId == userId && row.WorkoutDayExerciseId == seeded.RowAId);
            Xunit.Assert.Equal(target, logged.ExerciseId);
        }
        finally
        {
            await database.Users.Where(user => user.Id == userId).ExecuteDeleteAsync();
        }
    }

    [PostgresFact]
    public async Task FinishedSwappedSessionFeedsHistoryAsTheNewExerciseOnly()
    {
        await using var database = Open();
        var userId = await SeedUserAsync(database, nameof(Equipment.FullGym));
        try
        {
            var seeded = await SeedAcceptedGeneratedDayAsync(database, userId);
            var store = new PostgresWorkoutPlanAndSessionStore(database);
            var target = await FirstSwapTargetAsync(store, userId, seeded.RowAStable, seeded.DefinitionB);
            var targetPublicId = await PublicIdAsync(database, target);
            await store.SwapAsync(userId, new SwapWorkoutExerciseRequest(seeded.RowAStable, target, false), CancellationToken.None);

            var sessionId = Guid.NewGuid();
            var activeStore = new PostgresWorkoutActiveSessionStore(database, new PostgresIdempotencyExecutor(), TimeProvider.System);
            await activeStore.StartSessionAsync(userId, new StartWorkoutSessionCommand("swap-history-start", sessionId,
                "Synthetic strength", DateTime.UtcNow, PlannedWorkoutDayId: seeded.DayStable), CancellationToken.None);
            await store.LogAsync(userId, new LogWorkoutSessionRequest(seeded.DayStable, seeded.Date,
                [new WorkoutExerciseLogDto(seeded.RowAStable, targetPublicId, 2, 10, 40f,
                    ObservedSets: [new(1, 10, 40m), new(2, 10, 40m)])], sessionId), CancellationToken.None);
            // The finish compares the confirmed active time with the total, so the fixture confirms the same 60 seconds.
            await database.WorkoutSessionLogs.Where(row => row.Id == sessionId)
                .ExecuteUpdateAsync(row => row.SetProperty(log => log.ConfirmedActiveSeconds, 60));
            await activeStore.FinishSessionAsync(userId, new FinishWorkoutSessionCommand("swap-history-finish", sessionId,
                DateTime.UtcNow, 60, null, null), CancellationToken.None);

            // The planner's observed history is what the next plan and progression read.
            var observed = await V2ObservedHistory.LoadAsync(database, userId, "UTC", CancellationToken.None);
            Xunit.Assert.Equal(2, observed.Count(set => set.ExerciseId == target));
            Xunit.Assert.DoesNotContain(observed, set => set.ExerciseId == seeded.DefinitionA);
        }
        finally
        {
            await database.Users.Where(user => user.Id == userId).ExecuteDeleteAsync();
        }
    }

    /// <summary>Every definition either resolves to a public exercise with the same planning code and name, or to nothing.</summary>
    [PostgresFact]
    public async Task EveryDefinitionResolvesToItsOwnPublicMirrorOrToNothing()
    {
        await using var database = Open();
        var identity = await ExerciseIdentityLoader.LoadAsync(database, CancellationToken.None);
        var definitions = await database.WorkoutExerciseDefinitions.AsNoTracking().ToListAsync();
        var publics = await database.Exercises.AsNoTracking().ToDictionaryAsync(exercise => exercise.Id);
        Xunit.Assert.NotEmpty(definitions);
        foreach (var definition in definitions)
        {
            var publicId = identity.PublicIdForDefinition(definition.Id);
            if (definition.SourceExerciseId is null)
            {
                Xunit.Assert.Null(publicId);
                continue;
            }
            if (publicId is null) continue; // The client boundary sends 0 (plain figure) for this definition.
            Xunit.Assert.True(publics.TryGetValue(publicId.Value, out var exercise),
                $"Definition {definition.Id} points at missing public id {publicId}.");
            Xunit.Assert.Equal($"ENGINE_{definition.SourceExerciseId}", exercise!.Code);
            Xunit.Assert.True(ExerciseIdentityMap.SameName(definition.Name, exercise.Name),
                $"Definition {definition.Id} '{definition.Name}' is not the public '{exercise.Name}'.");
        }
    }

    private static async Task<string> PublicNameAsync(PostgresDbContext database, int publicId) =>
        (await database.Exercises.AsNoTracking().SingleAsync(exercise => exercise.Id == publicId)).Name;

    /// <summary>An accepted V2 plan with one session of a strength day: lat pulldown in slot A, back squat in slot B.</summary>
    private static async Task<SeededSession> SeedAcceptedGeneratedDayAsync(PostgresDbContext database, Guid userId)
    {
        var now = DateTime.UtcNow;
        var today = DateOnly.FromDateTime(now);
        var planId = Guid.NewGuid();
        var dayId = Guid.NewGuid();
        var definitionA = await DefinitionIdAsync(database, LatPulldownId);
        var definitionB = await DefinitionIdAsync(database, BackSquatId);
        var publicB = await PublicIdAsync(database, definitionB);
        var generationExercises = new[]
        {
            new GenerationExerciseV2(0, definitionA, "Lat Pulldown", 1, 2, 8, 12, 2, 90, "PrescribedLoad", 40m, null, false, "GoalFitMatch")
                { SlotId = SlotA, EquipmentCodes = ["Machine"], Pattern = "VerticalPull" },
            new GenerationExerciseV2(1, definitionB, "Back Squat", 1, 2, 8, 10, 2, 90, "PrescribedLoad", 60m, null, false, "GoalFitMatch")
                { SlotId = SlotB, EquipmentCodes = ["Barbell"], Pattern = "SquatPattern" }
        };
        var generation = new GenerationPlanV2("Feasible", WorkoutPolicyV2.Version, WorkoutPolicyV2.InputContractVersion,
            "MC-CATALOG-V2.0", 1, "synthetic-response-hash", [], [], [])
        {
            Sessions = [new GenerationSessionV2(0, today.DayOfWeek, today, (int)WorkoutActivityType.GeneralStrength, 5, 40m, generationExercises)]
        };
        database.WorkoutPlans.Add(new WorkoutPlanRecord { Id = planId, UserId = userId, Name = "Synthetic accepted plan", IsActive = true, CreatedAt = now });
        var proposalId = Guid.NewGuid();
        var revisionId = Guid.NewGuid();
        database.WorkoutPlanProposalsV02.Add(new WorkoutPlanProposalV02Record
        {
            Id = proposalId, UserId = userId, PlanId = planId, ExpectedRevisionId = Guid.Empty, RulesetVersion = "synthetic",
            TrainingPolicyVersion = WorkoutPolicyV2.Version, Status = "Accepted", InputSnapshotJson = "{}", ProposalJson = "{}",
            CreatedAtUtc = now, DecidedAtUtc = now, AcceptedRevisionId = revisionId
        });
        database.WorkoutPlanRevisionsV02.Add(new WorkoutPlanRevisionV02Record
        {
            Id = revisionId, UserId = userId, PlanId = planId, RevisionNumber = 1, SourceProposalId = proposalId,
            RulesetVersion = "synthetic", TrainingPolicyVersion = WorkoutPolicyV2.Version,
            PlanJson = JsonSerializer.Serialize(new { proposal = new { generationV2 = generation } }, new JsonSerializerOptions(JsonSerializerDefaults.Web)),
            InputSnapshotJson = "{}", AcceptedAtUtc = now
        });
        database.WorkoutDays.Add(new WorkoutDayRecord
        {
            Id = dayId, UserId = userId, WorkoutPlanId = planId, Date = today, DayOfWeek = (int)today.DayOfWeek, DayOrder = 1,
            WorkoutType = "Strength", ActivityTypeId = (int)WorkoutActivityType.GeneralStrength, Name = "Synthetic strength"
        });
        var rowA = new WorkoutDayExerciseRecord
        {
            Id = Guid.NewGuid(), UserId = userId, WorkoutDayId = dayId, ExerciseId = definitionA, PlanningTemplateId = "MC-V2",
            PlanningSlotId = SlotA, Sets = 2, Reps = 8
        };
        var rowB = new WorkoutDayExerciseRecord
        {
            Id = Guid.NewGuid(), UserId = userId, WorkoutDayId = dayId, ExerciseId = definitionB, PlanningTemplateId = "MC-V2",
            PlanningSlotId = SlotB, Sets = 2, Reps = 8
        };
        database.WorkoutDayExercises.AddRange(rowA, rowB);
        await database.SaveChangesAsync();
        return new SeededSession(dayId, PostgresWorkoutPlanAndSessionStore.ToStableWorkoutIntId(dayId), rowA.Id,
            PostgresWorkoutPlanAndSessionStore.ToStableWorkoutIntId(rowA.Id), rowB.Id,
            PostgresWorkoutPlanAndSessionStore.ToStableWorkoutIntId(rowB.Id), Guid.Empty, today, definitionA, definitionB, publicB);
    }

    private static WorkoutDayRecord Day(Guid userId, Guid planId, DateOnly date, WorkoutActivityType activity,
        int order) => new()
        {
            Id = Guid.CreateVersion7(),
            UserId = userId,
            WorkoutPlanId = planId,
            DayOfWeek = (int)date.DayOfWeek,
            WeekIndex = 0,
            Date = date,
            ActivityTypeId = (int)activity,
            DayOrder = order,
            WorkoutType = WorkoutPreferencesRule.IsStrengthStyle(activity) ? "Strength" : "Cardio",
            Name = activity.ToString(),
            PlannedMainDurationMinutes = 30m,
            PlannedActivityPrescriptionJson = $"{{\"synthetic\":\"{activity}\"}}"
        };

    private static async Task<int> DefinitionIdAsync(PostgresDbContext database, int planningId) =>
        await database.WorkoutExerciseDefinitions.AsNoTracking()
            .Where(definition => definition.SourceExerciseId == planningId)
            .Select(definition => definition.Id).SingleAsync();

    private static async Task<int> SeedStrengthDayAsync(PostgresDbContext database, Guid userId, int planningId)
    {
        var exerciseId = await database.Exercises.AsNoTracking()
            .Where(exercise => exercise.Code == $"ENGINE_{planningId}")
            .Select(exercise => exercise.Id).SingleAsync();
        var planId = Guid.CreateVersion7();
        var dayId = Guid.CreateVersion7();
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        database.WorkoutPlans.Add(new WorkoutPlanRecord
        {
            Id = planId,
            UserId = userId,
            Name = "Synthetic plan",
            IsActive = true,
            CreatedAt = DateTime.UtcNow
        });
        database.WorkoutDays.Add(new WorkoutDayRecord
        {
            Id = dayId,
            UserId = userId,
            WorkoutPlanId = planId,
            DayOfWeek = (int)today.DayOfWeek,
            WeekIndex = 0,
            Date = today,
            WorkoutType = "Strength",
            Name = "Synthetic strength",
            ActivityTypeId = (int)WorkoutActivityType.GeneralStrength
        });
        var dayExercise = new WorkoutDayExerciseRecord
        {
            Id = Guid.CreateVersion7(),
            UserId = userId,
            WorkoutDayId = dayId,
            ExerciseId = exerciseId,
            Sets = 2,
            Reps = 10
        };
        database.WorkoutDayExercises.Add(dayExercise);
        await database.SaveChangesAsync();
        return PostgresWorkoutPlanAndSessionStore.ToStableWorkoutIntId(dayExercise.Id);
    }

    private static async Task<Guid> SeedUserAsync(PostgresDbContext database, string equipment)
    {
        var userId = Guid.CreateVersion7();
        var now = DateTime.UtcNow;
        await SyntheticTenantSession.SetAsync(database, userId);
        database.Users.Add(new UserRecord
        {
            Id = userId,
            Email = $"swap-{userId:N}@example.invalid",
            Username = $"swp_{userId.ToString("N")[..10]}",
            CredentialType = "Password",
            PasswordHash = "synthetic-hash",
            CreatedAt = now,
            UpdatedAt = now,
            IsOnboardingComplete = true
        });
        database.UserProfiles.Add(new UserProfileRecord
        {
            Id = Guid.CreateVersion7(),
            UserId = userId,
            Name = "Swap Tester",
            Height = 170m,
            Weight = 64m,
            Goal = "BuildMuscle",
            WeightGoalPace = "Maintain",
            TrainingExperienceLevel = "Beginner",
            WorkoutDaysPerWeek = 3,
            CycleLength = 28,
            EquipmentLevel = equipment,
            PreferredWorkoutActivityTypes = nameof(WorkoutActivityType.GeneralStrength),
            UpdatedAt = now
        });
        database.WorkoutAccountPlanningStates.Add(new WorkoutAccountPlanningStateRecord
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            TimeZoneId = TimeZoneInfo.Utc.Id,
            TimeZoneVersion = 1,
            BaselineExperience = TrainingExperienceLevel.Beginner,
            EffectiveExperience = TrainingExperienceLevel.Beginner
        });
        await database.SaveChangesAsync();
        return userId;
    }

    private static PostgresDbContext Open()
    {
        var connectionString = Environment.GetEnvironmentVariable(ConnectionVariable);
        Xunit.Assert.False(string.IsNullOrWhiteSpace(connectionString),
            $"Set {ConnectionVariable} to a disposable local PostgreSQL test database.");
        var builder = new NpgsqlConnectionStringBuilder(connectionString);
        Xunit.Assert.Equal(LocalHost, builder.Host);
        Xunit.Assert.StartsWith(SyntheticDatabasePrefix, builder.Database, StringComparison.Ordinal);
        return new PostgresDbContext(new DbContextOptionsBuilder<PostgresDbContext>().UseNpgsql(connectionString).Options);
    }
}
