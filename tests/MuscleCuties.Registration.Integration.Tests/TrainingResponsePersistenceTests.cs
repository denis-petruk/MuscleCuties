using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using MuscleCuties.Core.Domain.Workout.Planning;
using MuscleCuties.Core.Domain.Workout.Planning.V2;
using MuscleCuties.Core.Models.Enums.Users;
using MuscleCuties.Core.Models.Enums.Workout;
using MuscleCuties.Infrastructure.PostgreSql.Account.Deletion;
using MuscleCuties.Infrastructure.PostgreSql.Models.App;
using MuscleCuties.Infrastructure.PostgreSql.Models.Catalog;
using MuscleCuties.Infrastructure.PostgreSql.Persistence;
using MuscleCuties.Infrastructure.PostgreSql.Workout.ActiveSession;
using MuscleCuties.Infrastructure.PostgreSql.Workout.Planning;
using MuscleCuties.Infrastructure.PostgreSql.Workout.Session;
using MuscleCuties.UseCases.Features.Workout.ActiveSession;
using MuscleCuties.UseCases.Features.Workout.Planning;
using MuscleCuties.UseCases.Features.Workout.Session.Contracts;
using Npgsql;
using Xunit;

namespace MuscleCuties.Registration.Integration.Tests;

public sealed class TrainingResponsePersistenceTests
{
    private const string ConnectionVariable = "MC_REGISTRATION_WRITE_TEST_POSTGRES";
    private const string SyntheticPlanName = "Synthetic response plan";
    private const string SyntheticDayName = "Synthetic response day";
    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);

    private sealed record SeededResponse(
        Guid UserId,
        Guid PlanId,
        Guid DayId,
        WorkoutDayRecord Day,
        WorkoutExerciseDefinition[] Definitions,
        GenerationPlanV2 Generation,
        DateTime Now);

    [PostgresFact]
    public async Task Unstarted_overlay_reduces_12_to_8_once_and_started_snapshot_stays_frozen()
    {
        var connection = Environment.GetEnvironmentVariable(ConnectionVariable);
        Assert.False(string.IsNullOrWhiteSpace(connection));
        var parsed = new NpgsqlConnectionStringBuilder(connection);
        Assert.Equal("127.0.0.1", parsed.Host);
        Assert.StartsWith("mc_test_", parsed.Database, StringComparison.Ordinal);
        await using var db = new PostgresDbContext(new DbContextOptionsBuilder<PostgresDbContext>()
            .UseNpgsql(connection).Options);
        var seeded = await SeedAsync(db, "return");
        try
        {
            var store = new PostgresWorkoutPlanAndSessionStore(db, new FixedClock(new DateTimeOffset(seeded.Now)));
            var detail = await store.GetDetailAsync(seeded.UserId,
                PostgresWorkoutPlanAndSessionStore.ToStableWorkoutIntId(seeded.DayId));

            Assert.Equal(WorkoutDoseAdjustmentReason.ReturnAfterAbsence, detail.DoseAdjustmentReason);
            Assert.Equal(TrainingResponsePolicy.ReturnReduceExplanationCode, detail.DoseAdjustmentExplanationCode);
            Assert.Equal(12, detail.DoseAdjustmentBeforeWorkingSets);
            Assert.Equal(8, detail.DoseAdjustmentAfterWorkingSets);
            Assert.Equal(8, detail.Exercises.Sum(exercise => exercise.PlannedSets));
            Assert.Equal(12, detail.Exercises.Sum(exercise => exercise.RecommendationBeforeSets ?? 0));
            Assert.Equal(8, detail.Exercises.Sum(exercise => exercise.RecommendationAfterSets ?? 0));
            Assert.Equal(8, detail.Exercises.Sum(exercise => exercise.RecommendationSets ?? 0));
            Assert.All(detail.Exercises, exercise =>
            {
                Assert.Equal(TrainingResponsePolicy.ReturnReduceExplanationCode, exercise.RecommendationCode);
                Assert.Equal(40m, exercise.RecommendationLoadKg);
                Assert.Equal(3, exercise.RecommendationTargetRir);
                // Return-after-absence trial band is RIR 3 to 4 (TrainingResponsePolicy.TrialReturnRirMaximum = 4,
                // pinned by V2/TrainingResponsePolicyTests.cs), so the maximum is 4 here.
                Assert.Equal(TrainingResponsePolicy.TrialReturnRirMaximum, exercise.RecommendationMaxRir);
            });

            var occurrence = await db.WorkoutCycleReadinessOccurrences.AsNoTracking()
                .SingleAsync(row => row.UserId == seeded.UserId && row.WorkoutDayId == seeded.DayId);
            var updatedAt = occurrence.UpdatedAtUtc;
            var saved = PlannedPrescriptionSnapshot.Deserialize(occurrence.PrescriptionJson)!;
            Assert.Equal(12, saved.DoseAdjustmentBeforeWorkingSets);
            Assert.Equal(8, saved.DoseAdjustmentAfterWorkingSets);
            Assert.Equal(8, saved.Exercises.Sum(exercise => exercise.Sets));

            var second = await store.GetDetailAsync(seeded.UserId,
                PostgresWorkoutPlanAndSessionStore.ToStableWorkoutIntId(seeded.DayId));
            Assert.Equal(8, second.Exercises.Sum(exercise => exercise.RecommendationSets ?? 0));
            var unchanged = await db.WorkoutCycleReadinessOccurrences.AsNoTracking()
                .SingleAsync(row => row.UserId == seeded.UserId && row.WorkoutDayId == seeded.DayId);
            Assert.Equal(updatedAt, unchanged.UpdatedAtUtc);

            var sessionId = Guid.NewGuid();
            var command = new StartWorkoutSessionCommand(sessionId.ToString("N"), sessionId, "Synthetic", seeded.Now,
                PlannedWorkoutDayId: PostgresWorkoutPlanAndSessionStore.ToStableWorkoutIntId(seeded.DayId));
            var sessions = new PostgresWorkoutActiveSessionStore(db, new PostgresIdempotencyExecutor(),
                new FixedClock(new DateTimeOffset(seeded.Now)));
            await sessions.StartSessionAsync(seeded.UserId, command, CancellationToken.None);
            var started = await db.WorkoutSessionLogs.AsNoTracking()
                .SingleAsync(row => row.UserId == seeded.UserId && row.Id == sessionId);
            var frozen = PlannedPrescriptionSnapshot.Deserialize(started.PlannedPrescriptionSnapshotJson)!;
            Assert.Equal(8, frozen.Exercises.Sum(exercise => exercise.Sets));
            Assert.Equal(12, frozen.DoseAdjustmentBeforeWorkingSets);
            Assert.Equal(8, frozen.DoseAdjustmentAfterWorkingSets);

            var startedDetail = await store.GetDetailAsync(seeded.UserId,
                PostgresWorkoutPlanAndSessionStore.ToStableWorkoutIntId(seeded.DayId));
            Assert.Equal(WorkoutDoseAdjustmentReason.ReturnAfterAbsence, startedDetail.DoseAdjustmentReason);
            Assert.Equal(8, startedDetail.Exercises.Sum(exercise => exercise.PlannedSets));
            Assert.Equal(8, startedDetail.Exercises.Sum(exercise => exercise.RecommendationSets ?? 0));
        }
        finally
        {
            await CleanupAsync(db, seeded.UserId);
        }
    }

    [PostgresFact]
    public async Task Old_snapshot_without_metadata_holds_and_never_increases()
    {
        var connection = Environment.GetEnvironmentVariable(ConnectionVariable);
        Assert.False(string.IsNullOrWhiteSpace(connection));
        await using var db = new PostgresDbContext(new DbContextOptionsBuilder<PostgresDbContext>()
            .UseNpgsql(connection).Options);
        var seeded = await SeedAsync(db, "legacy");
        try
        {
            var store = new PostgresWorkoutPlanAndSessionStore(db, new FixedClock(new DateTimeOffset(seeded.Now)));
            var detail = await store.GetDetailAsync(seeded.UserId,
                PostgresWorkoutPlanAndSessionStore.ToStableWorkoutIntId(seeded.DayId));
            Assert.Equal(12, detail.Exercises.Sum(exercise => exercise.PlannedSets));
            Assert.Equal(12, detail.Exercises.Sum(exercise => exercise.RecommendationSets ?? 0));
            Assert.All(detail.Exercises, exercise =>
            {
                Assert.Equal(TrainingResponsePolicy.HoldExplanationCode, exercise.RecommendationCode);
                Assert.Equal(40m, exercise.RecommendationLoadKg);
            });
        }
        finally
        {
            await CleanupAsync(db, seeded.UserId);
        }
    }

    [PostgresFact]
    public async Task Single_regression_reduces_one_load_while_multi_lift_decline_reduces_session_sets()
    {
        var connection = Environment.GetEnvironmentVariable(ConnectionVariable);
        Assert.False(string.IsNullOrWhiteSpace(connection));
        await using var singleDb = new PostgresDbContext(new DbContextOptionsBuilder<PostgresDbContext>()
            .UseNpgsql(connection).Options);
        var singleSeed = await SeedAsync(singleDb, "regression-single");
        try
        {
            var store = new PostgresWorkoutPlanAndSessionStore(singleDb,
                new FixedClock(new DateTimeOffset(singleSeed.Now)));
            var detail = await store.GetDetailAsync(singleSeed.UserId,
                PostgresWorkoutPlanAndSessionStore.ToStableWorkoutIntId(singleSeed.DayId));
            var reduced = detail.Exercises.Single(exercise => exercise.RecommendationCode == TrainingResponsePolicy.ReduceExplanationCode);
            Assert.Equal(37.5m, reduced.RecommendationLoadKg);
            Assert.Equal(12, detail.Exercises.Sum(exercise => exercise.RecommendationSets ?? 0));
        }
        finally { await CleanupAsync(singleDb, singleSeed.UserId); }

        await using var multiDb = new PostgresDbContext(new DbContextOptionsBuilder<PostgresDbContext>()
            .UseNpgsql(connection).Options);
        var multiSeed = await SeedAsync(multiDb, "regression-systemic");
        try
        {
            var store = new PostgresWorkoutPlanAndSessionStore(multiDb,
                new FixedClock(new DateTimeOffset(multiSeed.Now)));
            var detail = await store.GetDetailAsync(multiSeed.UserId,
                PostgresWorkoutPlanAndSessionStore.ToStableWorkoutIntId(multiSeed.DayId));
            Assert.Equal(WorkoutDoseAdjustmentReason.RecoveryReduction, detail.DoseAdjustmentReason);
            Assert.Equal(TrainingResponsePolicy.SystemicRecoveryExplanationCode, detail.DoseAdjustmentExplanationCode);
            Assert.Equal(12, detail.DoseAdjustmentBeforeWorkingSets);
            Assert.Equal(8, detail.DoseAdjustmentAfterWorkingSets);
            Assert.Equal(8, detail.Exercises.Sum(exercise => exercise.RecommendationSets ?? 0));
            Assert.All(detail.Exercises, exercise =>
            {
                Assert.Equal(TrainingResponsePolicy.SystemicRecoveryExplanationCode, exercise.RecommendationCode);
                Assert.Equal(40m, exercise.RecommendationLoadKg);
            });
        }
        finally { await CleanupAsync(multiDb, multiSeed.UserId); }
    }

    private const string BodyweightMode = "return-bodyweight";
    /// <summary>
    /// An account whose stored day was already reduced once (d4b66c62). The read must recover the pre-policy sets
    /// from the stored overlay and land on 8, not reduce the stored 8 again to 4 or 5.
    /// </summary>
    [PostgresFact]
    public async Task Stored_sets_already_reduced_once_recover_to_the_pre_policy_eight()
    {
        var connection = Environment.GetEnvironmentVariable(ConnectionVariable);
        Assert.False(string.IsNullOrWhiteSpace(connection));
        var parsed = new NpgsqlConnectionStringBuilder(connection);
        Assert.Equal("127.0.0.1", parsed.Host);
        Assert.StartsWith("mc_test_", parsed.Database, StringComparison.Ordinal);
        await using var db = new PostgresDbContext(new DbContextOptionsBuilder<PostgresDbContext>()
            .UseNpgsql(connection).Options);
        var seeded = await SeedAsync(db, "return");
        try
        {
            var store = new PostgresWorkoutPlanAndSessionStore(db, new FixedClock(new DateTimeOffset(seeded.Now)));
            var dayKey = PostgresWorkoutPlanAndSessionStore.ToStableWorkoutIntId(seeded.DayId);
            // The first read stores the overlay: pre-policy sets 12 and the reduced 8.
            var first = await store.GetDetailAsync(seeded.UserId, dayKey);
            Assert.Equal(12, first.DoseAdjustmentBeforeWorkingSets);
            Assert.Equal(8, first.DoseAdjustmentAfterWorkingSets);
            // Simulate the stored day reduced a second time: each row one set lower, the overlay untouched.
            var rows = await db.WorkoutDayExercises.Where(row => row.UserId == seeded.UserId && row.WorkoutDayId == seeded.DayId)
                .ToListAsync();
            foreach (var row in rows) row.Sets = Math.Max(1, row.Sets - 1);
            await db.SaveChangesAsync();
            Assert.Equal(8, rows.Sum(row => row.Sets));
            // The read must recover from the stored pre-policy sets, not reduce the stored 8 again to 5.
            var second = await store.GetDetailAsync(seeded.UserId, dayKey);
            Assert.Equal(12, second.DoseAdjustmentBeforeWorkingSets);
            Assert.Equal(8, second.DoseAdjustmentAfterWorkingSets);
            Assert.Equal(8, second.Exercises.Sum(exercise => exercise.PlannedSets));
        }
        finally
        {
            await CleanupAsync(db, seeded.UserId);
        }
    }

    [PostgresFact]
    public async Task Bodyweight_exercise_keeps_zero_load_while_the_day_sets_reduce_to_eight()
    {
        var connection = Environment.GetEnvironmentVariable(ConnectionVariable);
        Assert.False(string.IsNullOrWhiteSpace(connection));
        var parsed = new NpgsqlConnectionStringBuilder(connection);
        Assert.Equal("127.0.0.1", parsed.Host);
        Assert.StartsWith("mc_test_", parsed.Database, StringComparison.Ordinal);
        await using var db = new PostgresDbContext(new DbContextOptionsBuilder<PostgresDbContext>()
            .UseNpgsql(connection).Options);
        var seeded = await SeedAsync(db, BodyweightMode);
        try
        {
            var store = new PostgresWorkoutPlanAndSessionStore(db, new FixedClock(new DateTimeOffset(seeded.Now)));
            var detail = await store.GetDetailAsync(seeded.UserId,
                PostgresWorkoutPlanAndSessionStore.ToStableWorkoutIntId(seeded.DayId));
            var bodyweightIds = (await db.WorkoutExerciseDefinitions.AsNoTracking()
                .Where(row => row.IsBodyweight).Select(row => row.Id).ToListAsync()).ToHashSet();

            Assert.Equal(8, detail.Exercises.Sum(exercise => exercise.PlannedSets));
            var bodyweight = Assert.Single(detail.Exercises, exercise => bodyweightIds.Contains(exercise.ExerciseId));
            Assert.Equal(0m, bodyweight.RecommendationLoadKg);
            Assert.Equal(3, detail.Exercises.Count(exercise => !bodyweightIds.Contains(exercise.ExerciseId)
                && exercise.RecommendationLoadKg == 40m));
        }
        finally
        {
            await CleanupAsync(db, seeded.UserId);
        }
    }

    private static async Task<SeededResponse> SeedAsync(PostgresDbContext db, string mode)
    {
        var userId = Guid.NewGuid();
        var now = DateTime.UtcNow;
        await SyntheticTenantSession.SetAsync(db, userId);
        db.Users.Add(new UserRecord
        {
            Id = userId,
            Email = $"response-{userId:N}@example.invalid",
            Username = $"resp_{userId.ToString("N")[..10]}",
            CredentialType = "Password",
            PasswordHash = "synthetic-hash",
            CreatedAt = now,
            UpdatedAt = now
        });
        db.UserProfiles.Add(new UserProfileRecord
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            Name = "Synthetic",
            TrainingExperienceLevel = nameof(TrainingExperienceLevel.Intermediate),
            UpdatedAt = now
        });
        db.WorkoutAccountPlanningStates.Add(new WorkoutAccountPlanningStateRecord
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            TimeZoneId = "UTC"
        });
        var planId = Guid.NewGuid();
        db.WorkoutPlans.Add(new WorkoutPlanRecord
        {
            Id = planId,
            UserId = userId,
            Name = SyntheticPlanName,
            IsActive = true,
            CyclePhaseTarget = "Follicular",
            CreatedAt = now
        });
        await db.SaveChangesAsync();
        // The loaded cases use four loaded exercises: a bodyweight-only exercise keeps load 0 by product rule
        // (TrainingResponsePolicy.BuildSessionOverride), so it would not carry the 40 kg these cases assert.
        // The bodyweight case seeds three loaded exercises and one bodyweight-only exercise instead.
        var loaded = await db.WorkoutExerciseDefinitions.AsNoTracking()
            .Where(row => !row.IsBodyweight).OrderBy(row => row.Id).Take(4).ToArrayAsync();
        Assert.Equal(4, loaded.Length);
        var definitions = mode == BodyweightMode
            ? loaded.Take(3).Concat(await db.WorkoutExerciseDefinitions.AsNoTracking()
                .Where(row => row.IsBodyweight).OrderBy(row => row.Id).Take(1).ToArrayAsync()).ToArray()
            : loaded;
        Assert.Equal(4, definitions.Length);
        var today = DateOnly.FromDateTime(now);
        var dayId = Guid.NewGuid();
        var day = new WorkoutDayRecord
        {
            Id = dayId,
            UserId = userId,
            WorkoutPlanId = planId,
            Date = today,
            DayOfWeek = (int)today.DayOfWeek,
            // Accepted session order is 1-based (WorkoutSessionOrderingRule.FirstSessionOrder); the first session is 1.
            DayOrder = 1,
            WorkoutType = "Strength",
            ActivityTypeId = (int)WorkoutActivityType.GeneralStrength,
            Name = SyntheticDayName
        };
        db.WorkoutDays.Add(day);
        var generationExercises = definitions.Select((definition, index) =>
            new GenerationExerciseV2(index, definition.Id, definition.Name, 1, 3, 8, 12, 3, 120,
                "PrescribedLoad", 40m, null, false, "GoalFitMatch")
            {
                Pattern = index switch { 0 => "SquatPattern", 1 => "HorizontalPush", 2 => "HorizontalPull", _ => "HipHinge" },
                SlotId = $"v2-{index}-0",
                EquipmentCodes = ["Machine"],
                IsOptional = index >= 2
            }).ToArray();
        var generation = new GenerationPlanV2("Feasible", WorkoutPolicyV2.Version, WorkoutPolicyV2.InputContractVersion,
            "MC-CATALOG-V2.0", 1, "synthetic-response-hash", [], [], [])
        {
            Sessions =
            [
                new GenerationSessionV2(0, today.DayOfWeek, today, (int)WorkoutActivityType.GeneralStrength,
                    5, 40m, generationExercises)
            ]
        };
        // A revision always comes from a proposal (composite FK user_id + source_proposal_id), so the fixture
        // must store that proposal first. The accepted revision id is the one set below.
        var revisionId = Guid.NewGuid();
        var sourceProposalId = Guid.NewGuid();
        db.WorkoutPlanProposalsV02.Add(new WorkoutPlanProposalV02Record
        {
            Id = sourceProposalId,
            UserId = userId,
            PlanId = planId,
            ExpectedRevisionId = Guid.Empty,
            RulesetVersion = "synthetic",
            TrainingPolicyVersion = WorkoutPolicyV2.Version,
            Status = "Accepted",
            InputSnapshotJson = "{}",
            ProposalJson = "{}",
            CreatedAtUtc = now,
            DecidedAtUtc = now,
            AcceptedRevisionId = revisionId
        });
        db.WorkoutPlanRevisionsV02.Add(new WorkoutPlanRevisionV02Record
        {
            Id = revisionId,
            UserId = userId,
            PlanId = planId,
            RevisionNumber = 1,
            SourceProposalId = sourceProposalId,
            RulesetVersion = "synthetic",
            TrainingPolicyVersion = WorkoutPolicyV2.Version,
            PlanJson = JsonSerializer.Serialize(new { proposal = new { generationV2 = generation } }, WebJson),
            InputSnapshotJson = "{}",
            AcceptedAtUtc = now
        });
        foreach (var exercise in generationExercises)
        {
            db.WorkoutDayExercises.Add(new WorkoutDayExerciseRecord
            {
                Id = Guid.NewGuid(),
                UserId = userId,
                WorkoutDayId = dayId,
                ExerciseId = exercise.ExerciseId,
                PlanningTemplateId = "MC-V2",
                PlanningSlotId = exercise.SlotId,
                Sets = exercise.WorkingSets,
                Reps = exercise.MinRepetitions,
                OptionalSets = exercise.IsOptional ? 1 : 0,
                IsOptional = exercise.IsOptional,
                TargetRepetitionsInReserve = exercise.TargetRir
            });
        }
        await db.SaveChangesAsync();

        var sessionCount = mode.StartsWith("regression", StringComparison.Ordinal) ? 2 : 1;
        for (var index = 0; index < sessionCount; index++)
        {
            var daysAgo = mode == "legacy" ? 2 : mode.StartsWith("regression", StringComparison.Ordinal)
                ? (index == 0 ? 2 : 9) : 29;
            var oldDate = today.AddDays(-daysAgo);
            var oldDayId = Guid.NewGuid();
            db.WorkoutDays.Add(new WorkoutDayRecord
            {
                Id = oldDayId,
                UserId = userId,
                WorkoutPlanId = planId,
                Date = oldDate,
                DayOfWeek = (int)oldDate.DayOfWeek,
                DayOrder = 10 + index,
                WorkoutType = "Strength",
                ActivityTypeId = (int)WorkoutActivityType.GeneralStrength,
                Name = "Old synthetic"
            });
            var started = now.AddDays(-daysAgo).AddHours(-1);
            GenerationPlanV2? oldGeneration = mode == "legacy" ? null : (generation with
            {
                Sessions =
                [
                    new GenerationSessionV2(0, oldDate.DayOfWeek, oldDate, (int)WorkoutActivityType.GeneralStrength,
                        5, 40m, generationExercises)
                ]
            });
            var oldExercises = generationExercises.Select(exercise => new PlannedExerciseSnapshot(
                Guid.NewGuid(), exercise.ExerciseId, exercise.WorkingSets, exercise.IsOptional ? 1 : 0,
                exercise.MinRepetitions, null, exercise.IsOptional)
            {
                PlanningSlotId = exercise.SlotId,
                MinRepetitions = exercise.MinRepetitions,
                MaxRepetitions = exercise.MaxRepetitions,
                RestSeconds = exercise.RestSeconds,
                TargetRepetitionsInReserve = exercise.TargetRir,
                LoadStatus = "PrescribedLoad",
                PrescribedLoadKg = 40m
            }).ToArray();
            var oldSnapshot = new PlannedPrescriptionSnapshot(oldDayId, "Old synthetic", "Strength",
                (int)WorkoutActivityType.GeneralStrength, null, oldExercises)
            {
                GenerationV2 = oldGeneration?.Sessions.Single()
            };
            var oldSessionId = Guid.NewGuid();
            db.WorkoutSessionLogs.Add(new WorkoutSessionLogRecord
            {
                Id = oldSessionId,
                UserId = userId,
                PlannedWorkoutDayId = oldDayId,
                PlannedLocalDate = oldDate,
                WorkoutName = "Old synthetic",
                StartedAt = started,
                CompletedAt = started.AddMinutes(30),
                CreatedAt = started,
                UpdatedAt = started,
                PlannedPrescriptionSnapshotJson = oldSnapshot.Serialize()
            });
            foreach (var exercise in generationExercises)
            {
                var reps = mode == "regression-systemic" || mode == "regression-single" && exercise.OrderIndex == 0
                    ? 4 : exercise.MaxRepetitions;
                for (var set = 1; set <= exercise.WorkingSets; set++)
                {
                    db.ExerciseSetLogs.Add(new ExerciseSetLogRecord
                    {
                        Id = Guid.NewGuid(),
                        UserId = userId,
                        WorkoutSessionLogId = oldSessionId,
                        ExerciseId = exercise.ExerciseId.ToString(),
                        ExerciseName = exercise.ExerciseName,
                        SetNumber = set,
                        WeightKg = 40m,
                        RepsCompleted = reps,
                        RirActual = exercise.TargetRir,
                        IsObserved = true,
                        TechniqueAcceptable = true,
                        CreatedAt = started,
                        UpdatedAt = started
                    });
                }
            }
        }
        await db.SaveChangesAsync();
        return new SeededResponse(userId, planId, dayId, day, definitions, generation, now);
    }

    private static async Task CleanupAsync(PostgresDbContext db, Guid userId)
    {
        db.ChangeTracker.Clear();
        await new PostgresAccountPurgeStore(db, TimeProvider.System).PurgeAccountDataAsync(userId);
    }
}
