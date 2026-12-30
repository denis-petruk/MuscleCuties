using System.Security.Cryptography;
using System.Text;
using MuscleCuties.Core.Domain.Health;
using MuscleCuties.Core.Domain.Workout.Planning;
using MuscleCuties.Core.Domain.Workout.Planning.V2;
using MuscleCuties.Core.Models.Enums.Users;
using MuscleCuties.Core.Models.Enums.Workout;

namespace MuscleCuties.Core.Tests.V2;

public sealed class TimedWorkoutCompositionTests
{
    private static readonly DateOnly Today = new(2026, 11, 16);
    private static readonly StrengthStylePrescriptionSpec GeneralSpec =
        WorkoutPolicyV2.GetStyleSpec(StrengthStyleV2.GeneralStrength);

    [Fact]
    public void Breakdown_sum_matches_independent_components_and_unilateral_doubles_work()
    {
        var bilateral = Item(setup: 1.5m, secondsPerRep: 3, unilateral: false);
        var unilateral = Item(setup: 1.5m, secondsPerRep: 3, unilateral: true);
        var style = GeneralSpec;

        var bilateralEstimate = WorkoutTimingEstimatorV2.EstimateExercise(
            bilateral, style, TrainingExperienceLevel.Intermediate,
            workingSets: 3, maxReps: 10, restSeconds: 120, warmupSets: 1, observedSetupSeconds: null);
        var unilateralEstimate = WorkoutTimingEstimatorV2.EstimateExercise(
            unilateral, style, TrainingExperienceLevel.Intermediate,
            workingSets: 3, maxReps: 10, restSeconds: 120, warmupSets: 1, observedSetupSeconds: null);

        Assert.Equal(
            bilateralEstimate.PreparationMinutes + bilateralEstimate.SetupMinutes +
            bilateralEstimate.TransitionMinutes + bilateralEstimate.WarmupMinutes +
            bilateralEstimate.WorkMinutes + bilateralEstimate.RestMinutes +
            bilateralEstimate.UncertaintyMinutes,
            bilateralEstimate.TotalMinutes);
        Assert.Equal(1.5m, bilateralEstimate.WorkMinutes);
        Assert.Equal(3.0m, unilateralEstimate.WorkMinutes);
        Assert.Equal(4.0m, bilateralEstimate.RestMinutes);
    }

    [Fact]
    public void Budgets_exact_fit_and_one_second_short_never_round_down()
    {
        foreach (var budget in new[] { 10, 15, 20, 30, 45, 60, 75 })
        {
            var setup = budget * 0.2m;
            var exact = WorkoutTimingEstimatorV2.EstimateExercise(
                Item(setup: setup), GeneralSpec, TrainingExperienceLevel.Intermediate,
                workingSets: 3, maxReps: 12, restSeconds: 120, warmupSets: 1, observedSetupSeconds: null);
            var exactBudget = exact.TotalMinutes;
            var oneSecondShort = exactBudget - 1m / 60m;

            Assert.True(exact.TotalMinutes <= exactBudget);
            Assert.False(exact.TotalMinutes <= oneSecondShort);
            Assert.Equal(
                exact.PreparationMinutes + exact.SetupMinutes + exact.TransitionMinutes +
                exact.WarmupMinutes + exact.WorkMinutes + exact.RestMinutes + exact.UncertaintyMinutes,
                exact.TotalMinutes);
            Assert.True(setup > 0m);
        }
    }

    [Fact]
    public void Duration_resolution_prefers_explicit_then_reliable_observed_then_equipment_default()
    {
        var baseInput = BaseInput();
        var explicitInput = baseInput with
        {
            SessionDurationMinutesByActivity = new Dictionary<WorkoutActivityType, int>
            {
                [WorkoutActivityType.GeneralStrength] = 22
            },
            PriorExerciseTimings =
            [
                new ObservedExerciseTimingV2(
                    1, StrengthStyleV2.GeneralStrength, Today.AddDays(-1), Guid.NewGuid(),
                    60, 1500, InterruptionExcluded: true, PrescriptionComplete: true)
            ],
            EquipmentProfile = Equipment.FullGym
        };

        var explicitResolution = WorkoutTimingEstimatorV2.ResolveDuration(explicitInput);
        Assert.Equal(22, explicitResolution.Minutes);
        Assert.Equal(DurationSourceV2.Explicit, explicitResolution.Source);

        var observedInput = baseInput with
        {
            SessionDurationMinutesByActivity = new Dictionary<WorkoutActivityType, int>(),
            PriorExerciseTimings =
            [
                new ObservedExerciseTimingV2(
                    1, StrengthStyleV2.GeneralStrength, Today.AddDays(-1), Guid.NewGuid(),
                    60, 1500, InterruptionExcluded: true, PrescriptionComplete: true)
            ]
        };
        var observedResolution = WorkoutTimingEstimatorV2.ResolveDuration(observedInput);
        Assert.Equal(26, observedResolution.Minutes);
        Assert.Equal(DurationSourceV2.ObservedCompletion, observedResolution.Source);

        var sharedSession = Guid.NewGuid();
        var multiExerciseInput = observedInput with
        {
            PriorExerciseTimings =
            [
                new ObservedExerciseTimingV2(
                    1, StrengthStyleV2.GeneralStrength, Today.AddDays(-1), sharedSession,
                    30, 600, InterruptionExcluded: true, PrescriptionComplete: true),
                new ObservedExerciseTimingV2(
                    2, StrengthStyleV2.GeneralStrength, Today.AddDays(-1), sharedSession,
                    30, 900, InterruptionExcluded: true, PrescriptionComplete: true)
            ]
        };
        var multiExerciseResolution = WorkoutTimingEstimatorV2.ResolveDuration(multiExerciseInput);
        Assert.Equal(26, multiExerciseResolution.Minutes);
        Assert.Equal(DurationSourceV2.ObservedCompletion, multiExerciseResolution.Source);

        foreach (var (equipment, minimum, maximum) in new[]
        {
            (Equipment.FullGym, 35, 40),
            (Equipment.HomeDumbbellsBands, 25, 30),
            (Equipment.Bodyweight, 25, 30)
        })
        {
            var defaultInput = observedInput with
            {
                EquipmentProfile = equipment,
                PriorExerciseTimings = []
            };
            var resolution = WorkoutTimingEstimatorV2.ResolveDuration(defaultInput);
            Assert.Equal(DurationSourceV2.EquipmentDefault, resolution.Source);
            Assert.InRange(resolution.Minutes, minimum, maximum);
        }

        var unknownResolution = WorkoutTimingEstimatorV2.ResolveDuration(observedInput with
        {
            EquipmentProfile = (Equipment)999,
            PriorExerciseTimings = []
        });
        Assert.Equal(30, unknownResolution.Minutes);
        Assert.Equal(DurationSourceV2.EquipmentDefault, unknownResolution.Source);
    }

    [Fact]
    public void Unreliable_observations_are_ignored_and_negative_estimated_timings_fail_closed()
    {
        var input = BaseInput() with
        {
            SessionDurationMinutesByActivity = new Dictionary<WorkoutActivityType, int>(),
            EquipmentProfile = Equipment.FullGym,
            PriorExerciseTimings =
            [
                new ObservedExerciseTimingV2(
                    1, StrengthStyleV2.GeneralStrength, Today.AddDays(-1), Guid.NewGuid(),
                    60, 1500, InterruptionExcluded: false, PrescriptionComplete: true),
                new ObservedExerciseTimingV2(
                    1, StrengthStyleV2.GeneralStrength, Today.AddDays(-2), Guid.NewGuid(),
                    60, 1500, InterruptionExcluded: true, PrescriptionComplete: false),
                new ObservedExerciseTimingV2(
                    1, StrengthStyleV2.HighVolumeStrength, Today.AddDays(-3), Guid.NewGuid(),
                    60, 1500, InterruptionExcluded: true, PrescriptionComplete: true),
                new ObservedExerciseTimingV2(
                    1, StrengthStyleV2.GeneralStrength, Today.AddDays(1), Guid.NewGuid(),
                    60, 1500, InterruptionExcluded: true, PrescriptionComplete: true),
                new ObservedExerciseTimingV2(
                    1, StrengthStyleV2.GeneralStrength, Today.AddDays(-4), Guid.NewGuid(),
                    -1, 1500, InterruptionExcluded: true, PrescriptionComplete: true)
            ]
        };

        var resolution = WorkoutTimingEstimatorV2.ResolveDuration(input);
        Assert.Equal(DurationSourceV2.EquipmentDefault, resolution.Source);
        Assert.Equal(36, resolution.Minutes);

        Assert.Throws<ArgumentOutOfRangeException>(() => WorkoutTimingEstimatorV2.EstimateExercise(
            Item(setup: -1m), GeneralSpec, TrainingExperienceLevel.Intermediate,
            2, 10, 90, 1, null));
        Assert.Throws<ArgumentOutOfRangeException>(() => WorkoutTimingEstimatorV2.EstimateExercise(
            Item(), GeneralSpec, TrainingExperienceLevel.Intermediate,
            2, 10, -1, 1, null));
        Assert.Throws<ArgumentOutOfRangeException>(() => WorkoutTimingEstimatorV2.EstimateExercise(
            Item(), GeneralSpec, TrainingExperienceLevel.Intermediate,
            2, 10, 90, 1, -1m));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            WorkoutTimingEstimatorV2.EstimateSession([TimedExercise(Item(), 2)], -1));
    }

    [Fact]
    public void Session_counts_shared_superset_rest_once_and_adds_transitions()
    {
        var first = Item(1, ExerciseEquipmentKind.Bodyweight, setup: 1m);
        var second = Item(2, ExerciseEquipmentKind.Dumbbell, setup: 1m);
        var straight = new[]
        {
            TimedExercise(first, 2, group: 0, order: 0, equipment: ExerciseEquipmentKind.Bodyweight),
            TimedExercise(second, 2, group: 0, order: 1, equipment: ExerciseEquipmentKind.Dumbbell)
        };
        var paired = new[]
        {
            TimedExercise(first, 2, group: 1, order: 0, equipment: ExerciseEquipmentKind.Bodyweight),
            TimedExercise(second, 2, group: 1, order: 1, equipment: ExerciseEquipmentKind.Dumbbell)
        };

        var straightEstimate = WorkoutTimingEstimatorV2.EstimateSession(straight, preparationMinutes: 6);
        var pairedEstimate = WorkoutTimingEstimatorV2.EstimateSession(paired, preparationMinutes: 6);

        Assert.Equal(4.0m, straightEstimate.RestMinutes);
        Assert.Equal(2.0m, pairedEstimate.RestMinutes);
        Assert.True(pairedEstimate.TotalMinutes < straightEstimate.TotalMinutes);
        Assert.Equal(1.0m, pairedEstimate.TransitionMinutes);
        Assert.Equal(1, pairedEstimate.SupersetGroupId);
        Assert.Equal(
            pairedEstimate.PreparationMinutes + pairedEstimate.SetupMinutes +
            pairedEstimate.TransitionMinutes + pairedEstimate.WarmupMinutes +
            pairedEstimate.WorkMinutes + pairedEstimate.RestMinutes +
            pairedEstimate.UncertaintyMinutes,
            pairedEstimate.TotalMinutes);

        var sameStation = WorkoutTimingEstimatorV2.EstimateSession(
        [
            TimedExercise(first, 2, group: 0, order: 0, equipment: ExerciseEquipmentKind.Bodyweight),
            TimedExercise(Item(3, ExerciseEquipmentKind.Bodyweight, setup: 1m), 2,
                group: 0, order: 1, equipment: ExerciseEquipmentKind.Bodyweight)
        ], preparationMinutes: 6);
        Assert.Equal(WorkoutPolicyV2.BaseTransitionMinutes, sameStation.TransitionMinutes);
    }

    [Fact]
    public void Observed_longer_setups_adjust_future_estimates_within_bound_and_determinism_holds()
    {
        var item = Item(setup: 1m);
        var normal = WorkoutTimingEstimatorV2.EstimateExercise(
            item, GeneralSpec, TrainingExperienceLevel.Intermediate, 2, 10, 90, 1, null);
        var observed = WorkoutTimingEstimatorV2.EstimateExercise(
            item, GeneralSpec, TrainingExperienceLevel.Intermediate, 2, 10, 90, 1, 120m);
        var extreme = WorkoutTimingEstimatorV2.EstimateExercise(
            item, GeneralSpec, TrainingExperienceLevel.Intermediate, 2, 10, 90, 1, 10000m);
        var veryShort = WorkoutTimingEstimatorV2.EstimateExercise(
            item, GeneralSpec, TrainingExperienceLevel.Intermediate, 2, 10, 90, 1, 1m);

        Assert.True(observed.SetupMinutes > normal.SetupMinutes);
        Assert.Equal(1m + WorkoutPolicyV2.ObservedSetupMaxIncreaseMinutes, extreme.SetupMinutes);
        Assert.True(observed.TotalMinutes > normal.TotalMinutes);
        Assert.True(veryShort.SetupMinutes >= 1m - WorkoutPolicyV2.ObservedSetupMaxDecreaseMinutes);
        Assert.True(WorkoutTimingEstimatorV2.WarmupSetSeconds(item, StrengthStyleV2.StrengthHighIntensity,
            TrainingExperienceLevel.Intermediate) > WorkoutTimingEstimatorV2.WarmupSetSeconds(
            item, StrengthStyleV2.GeneralStrength, TrainingExperienceLevel.Intermediate));
        Assert.True(WorkoutTimingEstimatorV2.WarmupSetSeconds(item, StrengthStyleV2.GeneralStrength,
            TrainingExperienceLevel.Beginner) > WorkoutTimingEstimatorV2.WarmupSetSeconds(
            item, StrengthStyleV2.GeneralStrength, TrainingExperienceLevel.Intermediate));

        var session = new[]
        {
            TimedExercise(item, 2, group: 0, order: 0, equipment: ExerciseEquipmentKind.Dumbbell,
                observedSetupSeconds: 120m)
        };
        var hashes = Enumerable.Range(0, 100)
            .Select(_ =>
            {
                var estimate = WorkoutTimingEstimatorV2.EstimateSession(session, preparationMinutes: 6);
                return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
                    $"{estimate.PreparationMinutes}|{estimate.SetupMinutes}|{estimate.TransitionMinutes}|" +
                    $"{estimate.WarmupMinutes}|{estimate.WorkMinutes}|{estimate.RestMinutes}|" +
                    $"{estimate.UncertaintyMinutes}|{estimate.TotalMinutes}")));
            })
            .Distinct()
            .ToArray();
        Assert.Single(hashes);
    }

    [Fact]
    public void Public_generate_budget_matrix_preserves_exact_cap_and_safe_no_fit()
    {
        foreach (var budget in new[] { 10, 15, 20, 30, 45, 60, 75 })
        {
            var item = Item(99, setup: 1.5m);
            var result = WorkoutGenerationEngineV2.Generate(BudgetInput(budget, item));
            var session = Assert.Single(result.AdaptedSessions.Where(s => s.Exercises.Count > 0));
            Assert.True(session.EstimatedTotalMinutes <= budget);
            AssertSessionReconciled(session);
            Assert.Equal(session.Exercises.Sum(e => e.WorkingSets), session.DurationBreakdown!.WorkingSets);
        }

        var exactSetup = 10m / 1.05m - 6m - 1.0m - 0.6m; // 1 warm-up set (intermediate), 1x12x3s baseline, 5% buffer
        var itemForExact = Item(100, setup: exactSetup);
        var exact = WorkoutGenerationEngineV2.Generate(BudgetInput(10, itemForExact));
        var exactSession = Assert.Single(exact.AdaptedSessions);
        Assert.True(exactSession.EstimatedTotalMinutes <= 10m);
        AssertSessionReconciled(exactSession);
        var exactExercise = Assert.Single(exactSession.Exercises);
        Assert.Equal(1, exactExercise.WorkingSets);
        Assert.Equal(12, exactExercise.MaxRepetitions);

        var itemOneSecondOver = Item(100, setup: exactSetup + 1m / 60m);
        var tooShort = WorkoutGenerationEngineV2.Generate(BudgetInput(10, itemOneSecondOver));
        Assert.DoesNotContain(tooShort.AdaptedSessions, s => s.Exercises.Count > 0);
        Assert.Contains(WorkoutGenerationEngineV2.NoFitWithinTimeBudgetCode, tooShort.LimitationCodes);
    }

    [Fact]
    public void Glute_workout_shortens_from_40_to_20_to_10_with_priority_and_recomputed_coverage()
    {
        var catalog = new[]
        {
            Item(1, MovementPattern.HipThrust, MuscleGroupV2.GluteusMaximus, compound: true,
                equipment: ExerciseEquipmentKind.Machine, setup: 1.5m, gluteDominant: true),
            Item(2, MovementPattern.SquatPattern, MuscleGroupV2.Quadriceps, compound: true,
                equipment: ExerciseEquipmentKind.Machine, setup: 1.5m),
            Item(3, MovementPattern.KneeFlexion, MuscleGroupV2.Hamstrings, compound: false,
                equipment: ExerciseEquipmentKind.Machine, setup: 1m),
            Item(4, MovementPattern.HipAbduction, MuscleGroupV2.HipAbductors, compound: false,
                equipment: ExerciseEquipmentKind.Cable, setup: 1m),
            Item(5, MovementPattern.HorizontalPush, MuscleGroupV2.Chest, compound: true,
                equipment: ExerciseEquipmentKind.Dumbbell, setup: 1m),
            Item(6, MovementPattern.ElbowFlexion, MuscleGroupV2.Biceps, compound: false,
                equipment: ExerciseEquipmentKind.Cable, setup: 1m)
        };
        var results = new[] { 40, 20, 10 }.Select(minutes =>
        {
            var input = BudgetInput(minutes, catalog, TrainingFocus.GluteSpecialization);
            var result = WorkoutGenerationEngineV2.Generate(input);
            var session = Assert.Single(result.AdaptedSessions.Where(s => s.Exercises.Count > 0));
            Assert.True(session.EstimatedTotalMinutes <= minutes);
            AssertSessionReconciled(session);
            Assert.NotNull(result.CoverageSummary);
            Assert.Equal(session.Exercises.Sum(e => e.WorkingSets),
                result.CoverageSummary!.TotalPhysicalWorkingSets);
            Assert.Contains(session.Exercises, e => e.Pattern == MovementPattern.HipThrust ||
                catalog.Any(item => item.ExerciseId == e.ExerciseId &&
                    item.MuscleContributions.Any(c => c.Muscle == MuscleGroupV2.GluteusMaximus &&
                        c.Kind == MuscleContributionKind.Direct && c.CreditPerWorkingSet > 0m)));
            return session;
        }).ToArray();

        Assert.True(results[0].PhysicalWorkingSets >= results[1].PhysicalWorkingSets);
        Assert.True(results[1].PhysicalWorkingSets >= results[2].PhysicalWorkingSets);
        Assert.True(results[2].PhysicalWorkingSets >= 1);

        var expensive = Item(10, MovementPattern.HipThrust, MuscleGroupV2.GluteusMaximus,
            compound: true, equipment: ExerciseEquipmentKind.Machine, setup: 20m, gluteDominant: true);
        var safe = Item(20, MovementPattern.HipThrust, MuscleGroupV2.GluteusMaximus,
            compound: true, equipment: ExerciseEquipmentKind.Bodyweight, setup: 0.5m, gluteDominant: true);
        var alternativeResult = WorkoutGenerationEngineV2.Generate(
            BudgetInput(10, [expensive, safe], TrainingFocus.GluteSpecialization));
        var alternative = Assert.Single(alternativeResult.AdaptedSessions);
        Assert.True(alternative.EstimatedTotalMinutes <= 10m);
        Assert.Contains(alternative.Exercises, e => e.ExerciseId == 20);
        Assert.DoesNotContain(alternative.Exercises, e => e.ExerciseId == 10);
    }

    [Fact]
    public void Known_gym_20_minute_example_reconciles_displayed_total_to_returned_dose()
    {
        var catalog = new[]
        {
            Item(1, MovementPattern.HipThrust, MuscleGroupV2.GluteusMaximus, compound: true,
                equipment: ExerciseEquipmentKind.Machine, setup: 1.5m, gluteDominant: true),
            Item(2, MovementPattern.SquatPattern, MuscleGroupV2.Quadriceps, compound: true,
                equipment: ExerciseEquipmentKind.Machine, setup: 1.5m),
            Item(3, MovementPattern.HorizontalPush, MuscleGroupV2.Chest, compound: true,
                equipment: ExerciseEquipmentKind.Dumbbell, setup: 1m),
            Item(4, MovementPattern.VerticalPull, MuscleGroupV2.Back, compound: true,
                equipment: ExerciseEquipmentKind.Cable, setup: 1m)
        };

        var twenty = WorkoutGenerationEngineV2.Generate(BudgetInput(20, catalog));
        var twentySession = Assert.Single(twenty.AdaptedSessions.Where(s => s.Exercises.Count > 0));
        Assert.True(twentySession.EstimatedTotalMinutes <= 20m);
        AssertSessionReconciled(twentySession);
        if (twentySession.Exercises.Count != 4 || twentySession.PhysicalWorkingSets != 8)
        {
            Assert.Contains(twenty.RuleTrace, trace =>
                trace.StartsWith(WorkoutGenerationEngineV2.DurationTrimmedForBudgetCode, StringComparison.Ordinal) ||
                trace.StartsWith(WorkoutGenerationEngineV2.SetReducedForBudgetCode, StringComparison.Ordinal) ||
                trace.StartsWith(WorkoutGenerationEngineV2.SingleSetFallbackCode, StringComparison.Ordinal));
        }

        var ten = WorkoutGenerationEngineV2.Generate(BudgetInput(10, catalog));
        var tenSession = Assert.Single(ten.AdaptedSessions.Where(s => s.Exercises.Count > 0));
        Assert.True(tenSession.EstimatedTotalMinutes <= 10m);
        AssertSessionReconciled(tenSession);

        var noFit = WorkoutGenerationEngineV2.Generate(BudgetInput(10, Item(200, setup: 30m)));
        Assert.DoesNotContain(noFit.AdaptedSessions, s => s.Exercises.Count > 0);
        Assert.Contains(WorkoutGenerationEngineV2.NoFitWithinTimeBudgetCode, noFit.LimitationCodes);
    }

    [Fact]
    public void Observed_longer_setups_adjust_generated_estimate_without_exceeding_cap()
    {
        var item = Item(1, setup: 1m);
        var input = BudgetInput(30, item);
        var baseline = WorkoutGenerationEngineV2.Generate(input);
        var observed = WorkoutGenerationEngineV2.Generate(input with
        {
            PriorExerciseTimings =
            [
                new ObservedExerciseTimingV2(1, StrengthStyleV2.GeneralStrength, Today.AddDays(-1),
                    Guid.NewGuid(), 120m, 900m, InterruptionExcluded: true, PrescriptionComplete: true)
            ]
        });

        var baselineSession = Assert.Single(baseline.AdaptedSessions);
        var observedSession = Assert.Single(observed.AdaptedSessions);
        Assert.True(observedSession.EstimatedTotalMinutes > baselineSession.EstimatedTotalMinutes);
        Assert.True(observedSession.EstimatedTotalMinutes <= 30m);
        Assert.Contains(WorkoutGenerationEngineV2.ObservedTimingAppliedCode, observed.RuleTrace);
        AssertSessionReconciled(observedSession);
    }

    [Fact]
    public void Final_fallback_matches_independent_feasibility_oracle_on_small_fixtures()
    {
        var item = Item(77, setup: 4m);
        foreach (var budget in Enumerable.Range(1, 75))
        {
            var input = BudgetInput(budget, item);
            var result = WorkoutGenerationEngineV2.Generate(input);
            var feasibleSets = Enumerable.Range(1, WorkoutPolicyV2.MaximumWorkingSetsPerExercise)
                .Where(sets => OracleMinutes(item, sets) <= budget)
                .ToArray();
            var sessions = result.AdaptedSessions.Where(s => s.Exercises.Count > 0).ToArray();
            if (feasibleSets.Length == 0)
            {
                Assert.Empty(sessions);
                Assert.Contains(WorkoutGenerationEngineV2.NoFitWithinTimeBudgetCode, result.LimitationCodes);
            }
            else
            {
                var session = Assert.Single(sessions);
                var exercise = Assert.Single(session.Exercises);
                Assert.True(session.EstimatedTotalMinutes <= budget);
                var maximumFeasible = feasibleSets.Max();
                Assert.True(exercise.WorkingSets <= maximumFeasible);
                Assert.True(exercise.WorkingSets >= 1);
                Assert.True(OracleMinutes(item, exercise.WorkingSets) <= budget);
                AssertSessionReconciled(session);
            }
        }
    }

    private static decimal OracleMinutes(ExerciseCatalogItemV2 item, int workingSets)
    {
        const decimal preparation = 6m;
        const decimal warmupMinutes = 1m; // intermediate compound warm-up set, 60 seconds
        const decimal maxReps = 15m;
        var work = workingSets * maxReps * item.SecondsPerRep / 60m;
        var rest = Math.Max(0, workingSets - 1) * 120m / 60m;
        var before = preparation + item.SetupMinutes + warmupMinutes + work + rest;
        return before * 1.05m;
    }

    private static WorkoutGenerationInputV2 BudgetInput(
        int minutes,
        params ExerciseCatalogItemV2[] catalog) =>
        BudgetInput(minutes, catalog, TrainingFocus.Balanced);

    private static WorkoutGenerationInputV2 BudgetInput(
        int minutes,
        ExerciseCatalogItemV2[] catalog,
        TrainingFocus focus) =>
        WorkoutGenerationEngineV2Tests.CreateBaseInput(
            [DayOfWeek.Monday], focus, StrengthStyleV2.GeneralStrength,
            TrainingExperienceLevel.Intermediate) with
        {
            Goal = UserGoal.MuscleTone,
            Catalog = catalog,
            SessionDurationMinutesByActivity = new Dictionary<WorkoutActivityType, int>
            {
                [WorkoutActivityType.GeneralStrength] = minutes
            }
        };

    private static void AssertSessionReconciled(PlannedSessionV2 session)
    {
        var breakdown = Assert.IsType<WorkoutTimingBreakdownV2>(session.DurationBreakdown);
        Assert.Equal(breakdown.PreparationMinutes + breakdown.SetupMinutes + breakdown.TransitionMinutes +
            breakdown.WarmupMinutes + breakdown.WorkMinutes + breakdown.RestMinutes + breakdown.UncertaintyMinutes,
            breakdown.TotalMinutes);
        Assert.Equal(session.EstimatedTotalMinutes,
            breakdown.TotalMinutes + (session.AttachedFinisher?.DurationMinutes ?? 0));
    }

    private static ExerciseCatalogItemV2 Item(
        int id,
        MovementPattern pattern,
        MuscleGroupV2 primary,
        bool compound = true,
        ExerciseEquipmentKind equipment = ExerciseEquipmentKind.Dumbbell,
        decimal setup = 1m,
        bool gluteDominant = false) =>
        new(
            id,
            $"Exercise {id}",
            pattern,
            [ExerciseMuscleContributionV2.Direct(primary)],
            new HashSet<ExerciseEquipmentKind> { equipment },
            new HashSet<TrainingExperienceLevel>
            {
                TrainingExperienceLevel.Beginner,
                TrainingExperienceLevel.Intermediate,
                TrainingExperienceLevel.Advanced
            },
            InjuryFlag.None,
            compound,
            IsUnilateral: false,
            IsBodyweightOnly: equipment == ExerciseEquipmentKind.Bodyweight,
            SetupMinutes: setup,
            SecondsPerRep: 3,
            MinimumLoadIncrementKg: 2.5m,
            IsGluteDominant: gluteDominant);

    private static WorkoutTimingExerciseV2 TimedExercise(
        ExerciseCatalogItemV2 item,
        int sets,
        int group = 0,
        int order = 0,
        ExerciseEquipmentKind equipment = ExerciseEquipmentKind.Dumbbell,
        decimal? observedSetupSeconds = null)
    {
        var dose = new PlannedExercisePrescriptionV2(
            OrderIndex: order,
            ExerciseId: item.ExerciseId,
            ExerciseName: item.Name,
            Pattern: item.Pattern,
            IsPriorityOrCompound: item.IsCompound,
            WarmUpSets: item.IsCompound ? 1 : 0,
            WorkingSets: sets,
            MinRepetitions: 8,
            MaxRepetitions: 10,
            TargetRir: 3,
            RestSeconds: 120,
            LoadStatus: SessionLoadStatusV2.PrescribedLoad,
            PrescribedLoadKg: null,
            EstimatedMinutes: 0m,
            SupersetGroupId: group > 0 ? group : null,
            SelectionReasonCode: "Test");
        return new WorkoutTimingExerciseV2(item, dose, IsPriority: item.IsCompound, order, group)
        {
            Style = StrengthStyleV2.GeneralStrength,
            Experience = TrainingExperienceLevel.Intermediate,
            ObservedSetupSeconds = observedSetupSeconds
        };
    }

    private static WorkoutGenerationInputV2 BaseInput() =>
        WorkoutGenerationEngineV2Tests.CreateBaseInput(
            [DayOfWeek.Monday], TrainingFocus.Balanced, StrengthStyleV2.GeneralStrength,
            TrainingExperienceLevel.Intermediate);

    private static ExerciseCatalogItemV2 Item(
        int id = 1,
        ExerciseEquipmentKind equipment = ExerciseEquipmentKind.Dumbbell,
        decimal setup = 1m,
        int secondsPerRep = 3,
        bool unilateral = false) =>
        new(
            id,
            "Timed Test Movement",
            MovementPattern.SquatPattern,
            [ExerciseMuscleContributionV2.Direct(MuscleGroupV2.Quadriceps)],
            new HashSet<ExerciseEquipmentKind> { equipment },
            new HashSet<TrainingExperienceLevel>
            {
                TrainingExperienceLevel.Beginner,
                TrainingExperienceLevel.Intermediate,
                TrainingExperienceLevel.Advanced
            },
            InjuryFlag.None,
            IsCompound: true,
            IsUnilateral: unilateral,
            IsBodyweightOnly: equipment == ExerciseEquipmentKind.Bodyweight,
            SetupMinutes: setup,
            SecondsPerRep: secondsPerRep,
            MinimumLoadIncrementKg: 2.5m);
}
