using MuscleCuties.Core.Domain.Health;
using MuscleCuties.Core.Domain.Workout.Planning;
using MuscleCuties.Core.Domain.Workout.Planning.V2;
using MuscleCuties.Core.Models.Enums.Users;
using MuscleCuties.Core.Models.Enums.Workout;

namespace MuscleCuties.Core.Tests.V2;

public sealed class TrainingResponseBudgetTests
{
    private static readonly DateOnly EarlierDate = new(2026, 11, 2);
    private static readonly DateOnly LaterDate = new(2026, 11, 9);

    private static WorkoutGenerationInputV2 BaseInput() =>
        WorkoutGenerationEngineV2Tests.CreateBaseInput(
            [DayOfWeek.Monday], TrainingFocus.Balanced, StrengthStyleV2.GeneralStrength);

    private static WorkoutGenerationInputV2 RestrictedInput()
    {
        var input = BaseInput();
        return input with
        {
            StrengthStyle = StrengthStyleV2.HighVolumeStrength,
            SelectedActivities = new HashSet<WorkoutActivityType> { WorkoutActivityType.HighVolumeStrength },
            SessionDurationMinutesByActivity = new Dictionary<WorkoutActivityType, int>
            {
                [WorkoutActivityType.HighVolumeStrength] = 90
            },
            Catalog = input.Catalog.Take(6).ToArray()
        };
    }

    private static PlannedSessionV2 SingleStrengthSession(WorkoutGenerationResultV2 result) =>
        Assert.Single(result.AdaptedSessions);

    private static PlannedExercisePrescriptionV2 FirstResponseTarget(PlannedSessionV2 session)
    {
        var ordered = session.Exercises.OrderBy(exercise => exercise.OrderIndex).ToArray();
        return ordered.First(exercise => exercise.IsPriorityOrCompound);
    }

    private static ObservedSetRecordV2[] FrozenExposure(
        PlannedExercisePrescriptionV2 target,
        IReadOnlyList<PlannedExercisePrescriptionV2> sessionExercises,
        int sessionIndex,
        DateOnly date,
        decimal load,
        int? reps = null,
        int? rir = null,
        string[]? equipmentCodes = null)
    {
        var prescription = new ObservedPrescriptionV2(
            Guid.Parse($"30000000-0000-0000-0000-{sessionIndex:D12}"),
            ResponseSlotId(sessionExercises, target),
            target.WorkingSets,
            target.MinRepetitions)
        {
            MaximumReps = target.MaxRepetitions,
            TargetRir = target.TargetRir,
            RestSeconds = target.RestSeconds,
            OrderIndex = target.OrderIndex,
            EquipmentCodes = equipmentCodes ?? target.EquipmentCodes
        };
        var sessionId = Guid.Parse($"20000000-0000-0000-0000-{sessionIndex:D12}");
        var completedAt = new DateTimeOffset(date.ToDateTime(new TimeOnly(12, 0)), TimeSpan.Zero);
        return Enumerable.Range(1, target.WorkingSets).Select(number => new ObservedSetRecordV2(
            sessionId,
            target.ExerciseId,
            date,
            completedAt,
            number,
            SetKindV2.Working,
            reps ?? target.MaxRepetitions,
            load,
            rir ?? target.TargetRir,
            TechniqueAcceptable: true) { Prescription = prescription }).ToArray();
    }

    private static ObservedSetRecordV2[] TwoFrozenExposures(
        PlannedExercisePrescriptionV2 target,
        IReadOnlyList<PlannedExercisePrescriptionV2> sessionExercises,
        int sessionOffset,
        decimal load,
        int? reps = null,
        int? rir = null)
    {
        return FrozenExposure(target, sessionExercises, sessionOffset + 1, EarlierDate, load, reps, rir)
            .Concat(FrozenExposure(target, sessionExercises, sessionOffset + 2, LaterDate, load, reps, rir))
            .ToArray();
    }

    private static string ResponseSlotId(IReadOnlyList<PlannedExercisePrescriptionV2> exercises,
        PlannedExercisePrescriptionV2 target)
    {
        var key = LogicalSlotKey(target.Pattern);
        var count = exercises
            .Where(exercise => exercise.OrderIndex < target.OrderIndex)
            .Count(exercise => string.Equals(LogicalSlotKey(exercise.Pattern), key, StringComparison.Ordinal));
        return $"v2-{key}-{count}";
    }

    private static string LogicalSlotKey(MovementPattern pattern) => pattern switch
    {
        MovementPattern.SquatPattern or MovementPattern.Lunge => "KneeDominant",
        MovementPattern.HipHinge or MovementPattern.HipThrust => "HipDominant",
        MovementPattern.HorizontalPush or MovementPattern.VerticalPush => "UpperPush",
        MovementPattern.HorizontalPull or MovementPattern.VerticalPull => "UpperPull",
        MovementPattern.AntiExtension or MovementPattern.AntiRotation or MovementPattern.AntiLateralFlexion => "Trunk",
        _ => pattern.ToString()
    };

    [Fact]
    public void Generation_uses_policy_load_replay_and_holds_conservative_cases()
    {
        var input = BaseInput();
        var baseline = WorkoutGenerationEngineV2.Generate(input);
        var baselineSession = SingleStrengthSession(baseline);
        var target = FirstResponseTarget(baselineSession);
        Assert.Equal(SessionLoadStatusV2.CalibrationRequired, target.LoadStatus);

        var increment = input.Catalog.Single(item => item.ExerciseId == target.ExerciseId).MinimumLoadIncrementKg;
        Assert.NotNull(increment);
        var replay = WorkoutGenerationEngineV2.Generate(input with
        {
            PriorObservedSets = TwoFrozenExposures(target, baselineSession.Exercises, 0, 40m)
        });
        var replayed = SingleStrengthSession(replay).Exercises.Single(exercise => exercise.ExerciseId == target.ExerciseId);

        Assert.Equal(SessionLoadStatusV2.PrescribedLoad, replayed.LoadStatus);
        Assert.Equal(40m + increment.Value, replayed.PrescribedLoadKg);
        Assert.Equal(TrainingResponsePolicy.EarnedExplanationCode, replayed.ResponseExplanationCode);
        Assert.Equal(replayed.ResponseBeforeWorkingSets, replayed.ResponseAfterWorkingSets);

        var changedMachine = WorkoutGenerationEngineV2.Generate(input with
        {
            PriorObservedSets = FrozenExposure(target, baselineSession.Exercises, 5, EarlierDate, 40m,
                    equipmentCodes: ["MachineA"])
                .Concat(FrozenExposure(target, baselineSession.Exercises, 6, LaterDate, 40m,
                    equipmentCodes: ["MachineA"]))
                .ToArray()
        });
        var held = SingleStrengthSession(changedMachine).Exercises.Single(exercise => exercise.ExerciseId == target.ExerciseId);
        Assert.Equal(SessionLoadStatusV2.PrescribedLoad, held.LoadStatus);
        Assert.Equal(40m, held.PrescribedLoadKg);
        Assert.Equal(TrainingResponsePolicy.HoldExplanationCode, held.ResponseExplanationCode);

        var bodyweightCatalog = input.Catalog
            .Select(item => item with { IsBodyweightOnly = true, MinimumLoadIncrementKg = null })
            .ToArray();
        var bodyweight = WorkoutGenerationEngineV2.Generate(input with { Catalog = bodyweightCatalog });
        var bodyweightExercises = SingleStrengthSession(bodyweight).Exercises;
        Assert.NotEmpty(bodyweightExercises);
        Assert.All(bodyweightExercises, exercise =>
        {
            Assert.Equal(SessionLoadStatusV2.BodyweightZeroAddedLoad, exercise.LoadStatus);
            Assert.Equal(0m, exercise.PrescribedLoadKg ?? 0m);
        });
    }

    [Fact]
    public void Absence_return_with_baseline_reduces_12_to_8_and_restore_is_gradual()
    {
        var input = RestrictedInput();
        var baseline = WorkoutGenerationEngineV2.Generate(input);
        var session = SingleStrengthSession(baseline);
        Assert.Equal(4, session.Exercises.Count);
        Assert.Equal(12, session.Exercises.Sum(exercise => exercise.WorkingSets));
        var baselineSets = session.Exercises.ToDictionary(exercise => exercise.ExerciseId, _ => 4);

        var returning = WorkoutGenerationEngineV2.Generate(input with
        {
            IsReturningAfterDetraining = true,
            BaselineWorkingSetsByExerciseId = baselineSets
        });
        var returnedSession = SingleStrengthSession(returning);
        Assert.Equal(12, returnedSession.Exercises.Sum(exercise => exercise.ResponseBeforeWorkingSets ?? 0));
        Assert.Equal(8, returnedSession.Exercises.Sum(exercise => exercise.ResponseAfterWorkingSets ?? 0));
        Assert.Equal(8, returnedSession.Exercises.Sum(exercise => exercise.WorkingSets));
        Assert.All(returnedSession.Exercises, exercise =>
            Assert.Equal(TrainingResponsePolicy.ReturnReduceExplanationCode, exercise.ResponseExplanationCode));

        var target = FirstResponseTarget(session);
        var restore = WorkoutGenerationEngineV2.Generate(input with
        {
            BaselineWorkingSetsByExerciseId = baselineSets,
            PriorObservedSets = FrozenExposure(target, session.Exercises, 20, LaterDate, 40m,
                reps: target.MinRepetitions)
        });
        var restoredSession = SingleStrengthSession(restore);
        Assert.Equal(12, restoredSession.Exercises.Sum(exercise => exercise.ResponseBeforeWorkingSets ?? 0));
        Assert.Equal(14, restoredSession.Exercises.Sum(exercise => exercise.ResponseAfterWorkingSets ?? 0));
        Assert.Equal(14, restoredSession.Exercises.Sum(exercise => exercise.WorkingSets));
        var restoredTarget = restoredSession.Exercises.Single(exercise => exercise.ExerciseId == target.ExerciseId);
        Assert.Equal(TrainingResponsePolicy.RestoreExplanationCode, restoredTarget.ResponseExplanationCode);
        Assert.Equal(SessionLoadStatusV2.PrescribedLoad, restoredTarget.LoadStatus);
        Assert.Equal(40m, restoredTarget.PrescribedLoadKg);
    }

    [Fact]
    public void Systemic_decline_reduces_session_sets_while_single_lift_reduces_only_that_load()
    {
        var input = BaseInput();
        var baseline = WorkoutGenerationEngineV2.Generate(input);
        var session = SingleStrengthSession(baseline);
        var targets = session.Exercises
            .OrderBy(exercise => exercise.OrderIndex)
            .Where(exercise => exercise.IsPriorityOrCompound)
            .Take(2)
            .ToArray();
        Assert.Equal(2, targets.Length);
        var beforeSets = session.Exercises.Sum(exercise => exercise.WorkingSets);

        var singleExposures = TwoFrozenExposures(targets[0], session.Exercises, 0, 40m,
            reps: Math.Max(1, targets[0].MinRepetitions - 1));
        var single = WorkoutGenerationEngineV2.Generate(input with { PriorObservedSets = singleExposures });
        var singleSession = SingleStrengthSession(single);
        var singleTarget = singleSession.Exercises.Single(exercise => exercise.ExerciseId == targets[0].ExerciseId);
        var singleIncrement = input.Catalog.Single(item => item.ExerciseId == targets[0].ExerciseId).MinimumLoadIncrementKg;
        Assert.NotNull(singleIncrement);
        Assert.Equal(40m - singleIncrement.Value, singleTarget.PrescribedLoadKg);
        Assert.Equal(TrainingResponsePolicy.ReduceExplanationCode, singleTarget.ResponseExplanationCode);
        Assert.Equal(beforeSets, singleSession.Exercises.Sum(exercise => exercise.WorkingSets));

        var twoExposures = TwoFrozenExposures(targets[0], session.Exercises, 0, 40m,
                reps: Math.Max(1, targets[0].MinRepetitions - 1))
            .Concat(TwoFrozenExposures(targets[1], session.Exercises, 4, 40m,
                reps: Math.Max(1, targets[1].MinRepetitions - 1)))
            .ToArray();
        var systemic = WorkoutGenerationEngineV2.Generate(input with { PriorObservedSets = twoExposures });
        var systemicSession = SingleStrengthSession(systemic);
        var systemicBefore = systemicSession.Exercises.Sum(exercise => exercise.ResponseBeforeWorkingSets ?? 0);
        var systemicAfter = systemicSession.Exercises.Sum(exercise => exercise.ResponseAfterWorkingSets ?? 0);
        Assert.Equal(beforeSets, systemicBefore);
        Assert.Equal((int)Math.Floor(systemicBefore * 2m / 3m), systemicAfter);
        Assert.True(systemicAfter < systemicBefore);
        Assert.All(systemicSession.Exercises.Where(exercise =>
                targets.Any(target => target.ExerciseId == exercise.ExerciseId)), exercise =>
        {
            Assert.Equal(TrainingResponsePolicy.SystemicRecoveryExplanationCode, exercise.ResponseExplanationCode);
            Assert.Equal(40m, exercise.PrescribedLoadKg);
        });
    }

    [Fact]
    public void Low_readiness_reduces_one_optional_set_and_keeps_policy_loads()
    {
        var input = RestrictedInput();
        var baseline = WorkoutGenerationEngineV2.Generate(input);
        var session = SingleStrengthSession(baseline);
        var target = FirstResponseTarget(session);
        var lowReadiness = WorkoutGenerationEngineV2.Generate(input with
        {
            DailyReadiness = new DailyReadinessInputV2(EnergyLevel: 1, FatigueLevel: 3, SleepQuality: 1, SleepHours: 5.5m),
            PriorObservedSets = FrozenExposure(target, session.Exercises, 0, LaterDate, 40m)
        });
        var lowSession = SingleStrengthSession(lowReadiness);
        var originalSets = lowReadiness.OriginalSessions
            .SelectMany(item => item.Exercises).Sum(exercise => exercise.WorkingSets);
        var deliveredSets = lowSession.Exercises.Sum(exercise => exercise.WorkingSets);

        Assert.Equal(originalSets - 1, deliveredSets);
        Assert.Equal(deliveredSets, lowReadiness.CoverageSummary!.TotalPhysicalWorkingSets);
        Assert.True(lowReadiness.ReadinessAdaptationApplied);
        Assert.Equal(WorkoutGenerationEngineV2.ReadinessOptionalSetReducedExplanation, lowReadiness.CoachExplanation);
        var kept = lowSession.Exercises.Single(exercise => exercise.ExerciseId == target.ExerciseId);
        Assert.Equal(SessionLoadStatusV2.PrescribedLoad, kept.LoadStatus);
        Assert.Equal(40m, kept.PrescribedLoadKg);
    }

    [Fact]
    public void Budget_coverage_and_deterministic_hash_reconcile_after_policy_sets()
    {
        var input = RestrictedInput();
        var baseline = SingleStrengthSession(WorkoutGenerationEngineV2.Generate(input));
        var baselineSets = baseline.Exercises.ToDictionary(exercise => exercise.ExerciseId, _ => 4);
        var returningInput = input with
        {
            IsReturningAfterDetraining = true,
            BaselineWorkingSetsByExerciseId = baselineSets
        };

        var first = WorkoutGenerationEngineV2.Generate(returningInput);
        for (var run = 0; run < 10; run++)
            Assert.Equal(first.NormalizedPrescriptionHash, WorkoutGenerationEngineV2.Generate(returningInput).NormalizedPrescriptionHash);

        var session = SingleStrengthSession(first);
        Assert.True(session.EstimatedTotalMinutes > 0m);
        Assert.True(session.EstimatedTotalMinutes <= 90m);
        Assert.Equal(session.PhysicalWorkingSets, first.CoverageSummary!.TotalPhysicalWorkingSets);
        Assert.Equal(session.Exercises.Sum(exercise => exercise.WorkingSets),
            first.CoverageSummary.TotalPhysicalWorkingSets);
        Assert.Equal(8, session.Exercises.Sum(exercise => exercise.ResponseAfterWorkingSets ?? 0));
        Assert.All(session.Exercises, exercise =>
            Assert.Equal(exercise.WorkingSets, exercise.ResponseAfterWorkingSets));
    }

    [Fact]
    public void Accepted_reduced_plan_restores_gradually_from_eight_and_ten()
    {
        var input = RestrictedInput();
        var baselineSession = SingleStrengthSession(WorkoutGenerationEngineV2.Generate(input));
        var originalSets = baselineSession.Exercises.ToDictionary(exercise => exercise.ExerciseId,
            exercise => exercise.WorkingSets);
        var returned = WorkoutGenerationEngineV2.Generate(input with
        {
            IsReturningAfterDetraining = true,
            BaselineWorkingSetsByExerciseId = originalSets
        });
        var returnedSession = SingleStrengthSession(returned);
        Assert.Equal(8, returnedSession.Exercises.Sum(exercise => exercise.WorkingSets));
        var returnedSets = returnedSession.Exercises.ToDictionary(exercise => exercise.ExerciseId,
            exercise => exercise.WorkingSets);

        var restoreTarget = FirstResponseTarget(returnedSession);
        var restored = WorkoutGenerationEngineV2.Generate(input with
        {
            BaselineWorkingSetsByExerciseId = originalSets,
            CurrentWorkingSetsByExerciseId = returnedSets,
            PriorObservedSets = FrozenExposure(restoreTarget, returnedSession.Exercises, 20, LaterDate, 40m,
                reps: restoreTarget.MinRepetitions)
        });
        var restoredSession = SingleStrengthSession(restored);
        Assert.Equal(8, restoredSession.Exercises.Sum(exercise => exercise.ResponseBeforeWorkingSets ?? 0));
        Assert.Equal(10, restoredSession.Exercises.Sum(exercise => exercise.ResponseAfterWorkingSets ?? 0));
        Assert.Equal(10, restoredSession.Exercises.Sum(exercise => exercise.WorkingSets));
        Assert.Contains(restoredSession.Exercises,
            exercise => exercise.ResponseExplanationCode == TrainingResponsePolicy.RestoreExplanationCode);

        var nextTarget = FirstResponseTarget(restoredSession);
        var next = WorkoutGenerationEngineV2.Generate(input with
        {
            BaselineWorkingSetsByExerciseId = originalSets,
            CurrentWorkingSetsByExerciseId = restoredSession.Exercises.ToDictionary(
                exercise => exercise.ExerciseId, exercise => exercise.WorkingSets),
            PriorObservedSets = FrozenExposure(nextTarget, restoredSession.Exercises, 21, LaterDate.AddDays(2), 40m,
                reps: nextTarget.MinRepetitions)
        });
        var nextSession = SingleStrengthSession(next);
        var originalTotal = originalSets.Values.Sum();
        var nextTotal = nextSession.Exercises.Sum(exercise => exercise.WorkingSets);
        Assert.Equal(10, nextSession.Exercises.Sum(exercise => exercise.ResponseBeforeWorkingSets ?? 0));
        Assert.InRange(nextTotal, 11, originalTotal);
        Assert.Contains(nextSession.Exercises,
            exercise => exercise.ResponseExplanationCode == TrainingResponsePolicy.RestoreExplanationCode);
    }

    [Fact]
    public void Pain_return_hold_cannot_earn_load_or_volume_in_generation()
    {
        var input = BaseInput();
        var baseline = SingleStrengthSession(WorkoutGenerationEngineV2.Generate(input));
        var target = FirstResponseTarget(baseline);
        var painHold = WorkoutGenerationEngineV2.Generate(input with
        {
            PriorObservedSets = TwoFrozenExposures(target, baseline.Exercises, 0, 40m),
            ActivePainRestrictions =
            [
                new PainRestrictionV2(target.ExerciseId, target.Pattern, InjuryFlag.None,
                    DateTimeOffset.UtcNow, IsResolved: true, ConservativeReturnSessionsCompleted: 0,
                    ReturnBaselineLoadKg: 40m)
            ]
        });
        var session = SingleStrengthSession(painHold);
        var held = session.Exercises.Single(exercise => exercise.ExerciseId == target.ExerciseId);
        Assert.Equal(TrainingResponsePolicy.HoldExplanationCode, held.ResponseExplanationCode);
        Assert.NotEqual(TrainingResponsePolicy.EarnedExplanationCode, held.ResponseExplanationCode);
        Assert.True(held.PrescribedLoadKg is > 0m and <= 40m);
        Assert.Equal(baseline.Exercises.Sum(exercise => exercise.WorkingSets),
            session.Exercises.Sum(exercise => exercise.WorkingSets));
        Assert.DoesNotContain(session.Exercises,
            exercise => exercise.ResponseExplanationCode == TrainingResponsePolicy.EarnedExplanationCode);
    }
}
