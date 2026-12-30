using MuscleCuties.Core.Domain.Health;
using MuscleCuties.Core.Domain.Workout.Planning;
using MuscleCuties.Core.Domain.Workout.Planning.V2;
using MuscleCuties.Core.Models.Enums.Users;
using MuscleCuties.Core.Models.Enums.Workout;

namespace MuscleCuties.Core.Tests.V2;

public sealed class SupersetTimingTests
{
    private static readonly DateOnly Today = new(2026, 11, 16);

    [Fact]
    public void Paired_sets_save_only_overlapping_rest_and_straight_sets_stay_unpaired()
    {
        var first = Item(1, MovementPattern.KneeFlexion, MuscleGroupV2.Hamstrings,
            ExerciseEquipmentKind.Machine);
        var second = Item(2, MovementPattern.ElbowFlexion, MuscleGroupV2.Biceps,
            ExerciseEquipmentKind.Cable);

        var straight = WorkoutGenerationEngineV2.Generate(Input(30, [first, second]));
        var straightSession = Assert.Single(straight.AdaptedSessions);
        Assert.All(straightSession.Exercises, exercise => Assert.Null(exercise.SupersetGroupId));
        Assert.DoesNotContain(straight.RuleTrace, trace => trace.StartsWith("SupersetPaired:", StringComparison.Ordinal));

        var paired = WorkoutGenerationEngineV2.Generate(Input(15, [first, second]));
        var pairedSession = Assert.Single(paired.AdaptedSessions);
        Assert.Equal(2, pairedSession.Exercises.Count);
        Assert.All(pairedSession.Exercises, exercise => Assert.NotNull(exercise.SupersetGroupId));
        Assert.Contains(paired.RuleTrace, trace => trace.StartsWith("SupersetPaired:", StringComparison.Ordinal));
        Assert.Contains(WorkoutGenerationEngineV2.SupersetAppliedForBudgetCode, paired.RuleTrace);
        Assert.True(pairedSession.DurationBreakdown!.RestMinutes <
            straightSession.DurationBreakdown!.RestMinutes);
        Assert.All(pairedSession.Exercises, exercise => Assert.InRange(exercise.RestSeconds, 90, 180));
        Assert.Equal(pairedSession.EstimatedTotalMinutes, pairedSession.DurationBreakdown.TotalMinutes);

        var firstSets = pairedSession.Exercises.Single(e => e.ExerciseId == 1).WorkingSets;
        var secondSets = pairedSession.Exercises.Single(e => e.ExerciseId == 2).WorkingSets;
        Assert.Equal(Math.Max(firstSets - 1, secondSets - 1) * 90m / 60m,
            pairedSession.DurationBreakdown.RestMinutes);
    }

    [Fact]
    public void Incompatible_station_same_muscle_and_fatigue_priority_pairs_are_rejected()
    {
        var machineA = Item(1, MovementPattern.KneeFlexion, MuscleGroupV2.Hamstrings,
            ExerciseEquipmentKind.Machine, group: null);
        var machineB = Item(2, MovementPattern.ElbowFlexion, MuscleGroupV2.Biceps,
            ExerciseEquipmentKind.Machine, group: null);
        var sameStation = WorkoutGenerationEngineV2.Generate(Input(15, [machineA, machineB]));
        Assert.DoesNotContain(sameStation.RuleTrace, trace => trace.StartsWith("SupersetPaired:", StringComparison.Ordinal));
        Assert.All(sameStation.AdaptedSessions.SelectMany(s => s.Exercises), e => Assert.Null(e.SupersetGroupId));

        var sameMuscleA = Item(3, MovementPattern.ElbowFlexion, MuscleGroupV2.Biceps,
            ExerciseEquipmentKind.Cable);
        var sameMuscleB = Item(4, MovementPattern.HorizontalPull, MuscleGroupV2.Biceps,
            ExerciseEquipmentKind.Machine, compound: false);
        var sameMuscle = WorkoutGenerationEngineV2.Generate(Input(30, [sameMuscleA, sameMuscleB]));
        Assert.DoesNotContain(sameMuscle.RuleTrace, trace => trace.StartsWith("SupersetPaired:", StringComparison.Ordinal));
        Assert.All(sameMuscle.AdaptedSessions.SelectMany(s => s.Exercises), e => Assert.Null(e.SupersetGroupId));

        var groupMismatchA = Item(5, MovementPattern.KneeFlexion, MuscleGroupV2.Hamstrings,
            ExerciseEquipmentKind.Machine, group: "G1");
        var groupMismatchB = Item(6, MovementPattern.ElbowFlexion, MuscleGroupV2.Biceps,
            ExerciseEquipmentKind.Cable, group: "G2");
        var groupMismatch = WorkoutGenerationEngineV2.Generate(Input(30, [groupMismatchA, groupMismatchB]));
        Assert.DoesNotContain(groupMismatch.RuleTrace, trace => trace.StartsWith("SupersetPaired:", StringComparison.Ordinal));

        var compoundA = Item(7, MovementPattern.HipThrust, MuscleGroupV2.GluteusMaximus,
            ExerciseEquipmentKind.Machine, compound: true);
        var compoundB = Item(8, MovementPattern.SquatPattern, MuscleGroupV2.Quadriceps,
            ExerciseEquipmentKind.Machine, compound: true);
        var priority = WorkoutGenerationEngineV2.Generate(Input(20, [compoundA, compoundB]));
        Assert.DoesNotContain(priority.RuleTrace, trace => trace.StartsWith("SupersetPaired:", StringComparison.Ordinal));
        Assert.All(priority.AdaptedSessions.SelectMany(s => s.Exercises), e => Assert.Null(e.SupersetGroupId));
        Assert.All(priority.AdaptedSessions.SelectMany(s => s.Exercises),
            e => Assert.True(e.RestSeconds >= 90));
    }

    private static WorkoutGenerationInputV2 Input(int minutes, ExerciseCatalogItemV2[] catalog) =>
        WorkoutGenerationEngineV2Tests.CreateBaseInput(
            [DayOfWeek.Monday], TrainingFocus.Balanced, StrengthStyleV2.GeneralStrength,
            TrainingExperienceLevel.Intermediate) with
        {
            Goal = UserGoal.MuscleTone,
            Catalog = catalog,
            SessionDurationMinutesByActivity = new Dictionary<WorkoutActivityType, int>
            {
                [WorkoutActivityType.GeneralStrength] = minutes
            }
        };

    private static ExerciseCatalogItemV2 Item(
        int id,
        MovementPattern pattern,
        MuscleGroupV2 primary,
        ExerciseEquipmentKind equipment,
        bool compound = false,
        string? group = null) =>
        new(
            id,
            $"Superset Movement {id}",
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
            IsBodyweightOnly: false,
            SetupMinutes: 1m,
            SecondsPerRep: 3,
            MinimumLoadIncrementKg: 2.5m,
            SupersetCompatibilityGroup: group)
        {
            HasReviewedMuscleContributions = true
        };
}
