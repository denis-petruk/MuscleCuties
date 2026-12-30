using MuscleCuties.Core.Domain.Health;
using MuscleCuties.Core.Domain.Workout.Planning;
using MuscleCuties.Core.Domain.Workout.Planning.V2;
using MuscleCuties.Core.Models.Enums.Users;
using MuscleCuties.Core.Models.Enums.Workout;

namespace MuscleCuties.Core.Tests.V2;

public sealed class ExerciseContinuitySelectionTests
{
    private static readonly DateOnly Today = new(2026, 11, 16);
    private static readonly IReadOnlySet<TrainingExperienceLevel> AllExperiences =
        new HashSet<TrainingExperienceLevel>
        {
            TrainingExperienceLevel.Beginner,
            TrainingExperienceLevel.Intermediate,
            TrainingExperienceLevel.Advanced
        };
    private static readonly IReadOnlySet<ExerciseEquipmentKind> AllEquipment =
        Enum.GetValues<ExerciseEquipmentKind>().ToHashSet();

    [Fact]
    public void Public_generate_is_invariant_to_catalog_permutation_and_repeated_regeneration()
    {
        var input = BaseInput([DayOfWeek.Monday, DayOfWeek.Wednesday, DayOfWeek.Friday],
            TrainingFocus.GluteSpecialization, TrainingExperienceLevel.Intermediate);
        var permuted = input with { Catalog = input.Catalog.AsEnumerable().Reverse().ToArray() };

        var first = WorkoutGenerationEngineV2.Generate(input);
        var repeated = WorkoutGenerationEngineV2.Generate(input);
        var shuffled = WorkoutGenerationEngineV2.Generate(permuted);

        Assert.Equal(first.NormalizedPrescriptionHash, repeated.NormalizedPrescriptionHash);
        Assert.Equal(first.NormalizedPrescriptionHash, shuffled.NormalizedPrescriptionHash);
        Assert.Equal(ExerciseIds(first), ExerciseIds(repeated));
        Assert.Equal(ExerciseIds(first), ExerciseIds(shuffled));
    }

    [Fact]
    public void Excluded_high_scorer_never_reappears_above_an_eligible_candidate()
    {
        var highScorer = Item(1, "Bench Press", MovementPattern.HorizontalPush,
            MuscleGroupV2.Chest, compound: true, equipment: [ExerciseEquipmentKind.Barbell]);
        var eligible = Item(2, "Push Up", MovementPattern.HorizontalPush,
            MuscleGroupV2.Chest, compound: true, equipment: [ExerciseEquipmentKind.Bodyweight],
            setup: 0.5m);
        var input = SmallInput([highScorer, eligible]) with
        {
            ActivePainRestrictions =
            [
                new PainRestrictionV2(1, null, InjuryFlag.None, null, IsResolved: false)
            ]
        };

        var result = WorkoutGenerationEngineV2.Generate(input);

        var session = Assert.Single(result.AdaptedSessions);
        Assert.DoesNotContain(session.Exercises, exercise => exercise.ExerciseId == 1);
        Assert.Contains(session.Exercises, exercise => exercise.ExerciseId == 2);
    }

    [Fact]
    public void Beginner_never_receives_a_movement_outside_reviewed_experience_support()
    {
        var advancedOnly = Item(1, "Advanced Hip Thrust", MovementPattern.HipThrust,
            MuscleGroupV2.GluteusMaximus, compound: true,
            supported: [TrainingExperienceLevel.Advanced]);
        var beginnerFriendly = Item(2, "Beginner Hip Hinge", MovementPattern.HipHinge,
            MuscleGroupV2.GluteusMaximus, compound: true,
            supported: [TrainingExperienceLevel.Beginner, TrainingExperienceLevel.Intermediate]);
        var input = SmallInput([advancedOnly, beginnerFriendly]) with
        {
            EffectiveExperience = TrainingExperienceLevel.Beginner,
            DistinctCompletedWorkoutDays = 5
        };

        var result = WorkoutGenerationEngineV2.Generate(input);

        foreach (var exercise in result.AdaptedSessions.SelectMany(session => session.Exercises))
        {
            var item = input.Catalog.Single(candidate => candidate.ExerciseId == exercise.ExerciseId);
            Assert.Contains(TrainingExperienceLevel.Beginner, item.SupportedExperiences);
        }
        Assert.DoesNotContain(result.AdaptedSessions.SelectMany(session => session.Exercises),
            exercise => exercise.ExerciseId == 1);
    }

    [Fact]
    public void Familiar_barbell_outranks_unfamiliar_machine_in_generation()
    {
        var machine = Item(1, "Machine Chest Press", MovementPattern.HorizontalPush,
            MuscleGroupV2.Chest, compound: true, setup: 1m,
            equipment: [ExerciseEquipmentKind.Machine],
            varietyTag: ExerciseVarietyTag.HorizontalChestPress);
        var barbell = Item(2, "Barbell Bench Press", MovementPattern.HorizontalPush,
            MuscleGroupV2.Chest, compound: true, setup: 1.2m,
            equipment: [ExerciseEquipmentKind.Barbell],
            varietyTag: ExerciseVarietyTag.HorizontalChestPress);
        var input = SmallInput([machine, barbell]) with
        {
            EffectiveExperience = TrainingExperienceLevel.Intermediate,
            PriorObservedSets =
            [
                .. Enumerable.Range(1, 3).Select(number => new ObservedSetRecordV2(
                    Guid.NewGuid(), 2, Today.AddDays(-2),
                    new DateTimeOffset(Today.AddDays(-2).ToDateTime(new TimeOnly(12, 0)), TimeSpan.Zero),
                    number, SetKindV2.Working, 8, 40m))
            ]
        };

        var result = WorkoutGenerationEngineV2.Generate(input);

        Assert.True(machine.PrefersMachineOrCable);
        Assert.DoesNotContain(result.AdaptedSessions.SelectMany(session => session.Exercises),
            exercise => exercise.ExerciseId == 1);
        Assert.Contains(result.AdaptedSessions.SelectMany(session => session.Exercises),
            exercise => exercise.ExerciseId == 2);
    }

    [Fact]
    public void Bodyweight_only_catalog_and_single_remaining_movement_stay_selectable()
    {
        var bodyweightCatalog = new[]
        {
            Item(1, "Push Up", MovementPattern.HorizontalPush, MuscleGroupV2.Chest,
                compound: true, equipment: [ExerciseEquipmentKind.Bodyweight], setup: 0m),
            Item(2, "Bodyweight Squat", MovementPattern.SquatPattern, MuscleGroupV2.Quadriceps,
                compound: true, equipment: [ExerciseEquipmentKind.Bodyweight], setup: 0m),
            Item(3, "Glute Bridge", MovementPattern.HipThrust, MuscleGroupV2.GluteusMaximus,
                compound: true, equipment: [ExerciseEquipmentKind.Bodyweight], setup: 0m),
            Item(4, "Dead Bug", MovementPattern.AntiExtension, MuscleGroupV2.Core,
                compound: false, equipment: [ExerciseEquipmentKind.Bodyweight], setup: 0m,
                varietyTag: ExerciseVarietyTag.DynamicCore)
        };
        var bodyweightInput = SmallInput(bodyweightCatalog) with
        {
            AvailableEquipment = new HashSet<ExerciseEquipmentKind> { ExerciseEquipmentKind.Bodyweight },
            EquipmentProfile = Equipment.Bodyweight
        };
        var bodyweight = WorkoutGenerationEngineV2.Generate(bodyweightInput);
        var bodyweightExercises = bodyweight.AdaptedSessions.SelectMany(session => session.Exercises).ToArray();
        Assert.NotEmpty(bodyweightExercises);
        Assert.All(bodyweightExercises, exercise =>
        {
            var item = bodyweightCatalog.Single(candidate => candidate.ExerciseId == exercise.ExerciseId);
            Assert.Equal(new HashSet<ExerciseEquipmentKind> { ExerciseEquipmentKind.Bodyweight },
                item.RequiredEquipment.ToHashSet());
        });

        var singleItem = bodyweightCatalog[1];
        var singleInput = SmallInput([singleItem]) with
        {
            AvailableEquipment = new HashSet<ExerciseEquipmentKind> { ExerciseEquipmentKind.Bodyweight },
            EquipmentProfile = Equipment.Bodyweight
        };
        var single = WorkoutGenerationEngineV2.Generate(singleInput);
        var repeated = WorkoutGenerationEngineV2.Generate(singleInput);
        var session = Assert.Single(single.AdaptedSessions);
        var exercise = Assert.Single(session.Exercises);
        Assert.Equal(singleItem.ExerciseId, exercise.ExerciseId);
        Assert.Equal(ExerciseIds(single), ExerciseIds(repeated));
    }

    [Fact]
    public void Restriction_replaces_midweek_glute_anchor_with_same_region_replacement_in_budget()
    {
        var replacement = Item(20, "Cable Pull Through", MovementPattern.HipHinge,
            MuscleGroupV2.GluteusMaximus, compound: true, setup: 1m);
        var input = BaseInput([DayOfWeek.Monday, DayOfWeek.Wednesday, DayOfWeek.Friday],
            TrainingFocus.GluteSpecialization, TrainingExperienceLevel.Intermediate) with
        {
            Catalog = [.. BaseCatalog(), replacement],
            PriorWeekExerciseIds = [1],
            ExistingAcceptedPlan = AcceptedPlan(1),
            ActivePainRestrictions =
            [
                new PainRestrictionV2(1, null, InjuryFlag.None, null, IsResolved: false)
            ],
            SessionDurationMinutesByActivity = new Dictionary<WorkoutActivityType, int>
            {
                [WorkoutActivityType.GeneralStrength] = 45
            }
        };

        var result = WorkoutGenerationEngineV2.Generate(input);
        var exercises = result.AdaptedSessions.SelectMany(session => session.Exercises).ToArray();

        Assert.NotEmpty(exercises);
        Assert.DoesNotContain(exercises, exercise => exercise.ExerciseId == 1);
        Assert.Contains(exercises, exercise => exercise.ExerciseId == 20);
        Assert.Contains(WorkoutGenerationEngineV2.SelectionRestrictionExcludedCode, result.RuleTrace);
        Assert.Contains(WorkoutGenerationEngineV2.CompatibleAlternativeSelectedCode, result.RuleTrace);
        Assert.All(result.AdaptedSessions, session => Assert.True(session.EstimatedTotalMinutes <= 45m));
        var replacementItem = input.Catalog.Single(item => item.ExerciseId == 20);
        Assert.Contains(replacementItem.MuscleContributions,
            contribution => contribution.Kind == MuscleContributionKind.Direct &&
                contribution.Muscle == MuscleGroupV2.GluteusMaximus &&
                contribution.CreditPerWorkingSet > 0m);
    }

    [Fact]
    public void No_equivalent_anchor_keeps_safe_work_and_reports_the_gap()
    {
        var input = BaseInput([DayOfWeek.Monday, DayOfWeek.Wednesday, DayOfWeek.Friday],
            TrainingFocus.GluteSpecialization, TrainingExperienceLevel.Intermediate) with
        {
            PriorWeekExerciseIds = [1],
            ExistingAcceptedPlan = AcceptedPlan(1),
            ActivePainRestrictions =
            [
                new PainRestrictionV2(1, null, InjuryFlag.None, null, IsResolved: false)
            ]
        };

        var result = WorkoutGenerationEngineV2.Generate(input);
        var exercises = result.AdaptedSessions.SelectMany(session => session.Exercises).ToArray();

        Assert.NotEmpty(exercises);
        Assert.DoesNotContain(exercises, exercise => exercise.ExerciseId == 1);
        Assert.Contains(WorkoutGenerationEngineV2.NoEquivalentMovementCode, result.RuleTrace);
        Assert.Contains(WorkoutGenerationEngineV2.NoEquivalentMovementCode, result.LimitationCodes);
        Assert.Contains(exercises, exercise => exercise.Pattern is MovementPattern.SquatPattern or MovementPattern.Lunge);
        Assert.NotNull(result.CoverageSummary);
        Assert.Equal(exercises.Sum(exercise => exercise.WorkingSets),
            result.CoverageSummary!.TotalPhysicalWorkingSets);
    }

    [Fact]
    public void Two_weeks_of_unchanged_evidence_reuse_anchor_and_expose_trace()
    {
        var priorSessionId = Guid.NewGuid();
        var input = BaseInput([DayOfWeek.Monday, DayOfWeek.Wednesday, DayOfWeek.Friday],
            TrainingFocus.GluteSpecialization, TrainingExperienceLevel.Intermediate) with
        {
            PriorWeekExerciseIds = [1],
            ExistingAcceptedPlan = AcceptedPlan(1),
            PriorObservedSets =
            [
                .. Enumerable.Range(1, 3).Select(number => new ObservedSetRecordV2(
                    priorSessionId, 1, Today.AddDays(-7),
                    new DateTimeOffset(Today.AddDays(-7).ToDateTime(new TimeOnly(12, 0)), TimeSpan.Zero),
                    number, SetKindV2.Working, 8, 40m))
            ]
        };

        var firstWeek = WorkoutGenerationEngineV2.Generate(input);
        var secondWeek = WorkoutGenerationEngineV2.Generate(input);

        var firstIds = ExerciseIds(firstWeek);
        var secondIds = ExerciseIds(secondWeek);
        Assert.Contains(1, firstIds);
        Assert.Equal(firstIds, secondIds);
        Assert.Contains(WorkoutGenerationEngineV2.ContinuityAnchorReusedCode, firstWeek.RuleTrace);
        Assert.Contains(WorkoutGenerationEngineV2.ContinuityAnchorReusedCode, secondWeek.RuleTrace);
    }

    private static int[] ExerciseIds(WorkoutGenerationResultV2 result) =>
        result.AdaptedSessions.SelectMany(session => session.Exercises)
            .Select(exercise => exercise.ExerciseId).ToArray();

    private static WorkoutGenerationInputV2 BaseInput(
        DayOfWeek[] days,
        TrainingFocus focus,
        TrainingExperienceLevel experience) =>
        WorkoutGenerationEngineV2Tests.CreateBaseInput(days, focus, StrengthStyleV2.GeneralStrength, experience);

    private static ExerciseCatalogItemV2[] BaseCatalog()
    {
        var input = BaseInput([DayOfWeek.Monday], TrainingFocus.Balanced, TrainingExperienceLevel.Intermediate);
        return input.Catalog.ToArray();
    }

    private static WorkoutGenerationInputV2 SmallInput(ExerciseCatalogItemV2[] catalog) =>
        BaseInput([DayOfWeek.Monday], TrainingFocus.Balanced, TrainingExperienceLevel.Intermediate) with
        {
            Catalog = catalog
        };

    private static ExistingAcceptedPlanV2 AcceptedPlan(params int[] exerciseIds) => new(
        Guid.Parse("11111111-1111-1111-1111-111111111111"), 1,
        exerciseIds.Select(id => new ExistingAcceptedPlanExerciseV2(id, null)).ToArray());

    private static ExerciseCatalogItemV2 Item(
        int id,
        string name,
        MovementPattern pattern,
        MuscleGroupV2 primary,
        bool compound = true,
        decimal setup = 1m,
        ExerciseVarietyTag varietyTag = ExerciseVarietyTag.None,
        IEnumerable<ExerciseEquipmentKind>? equipment = null,
        IEnumerable<TrainingExperienceLevel>? supported = null)
    {
        var equipmentSet = equipment is null ? AllEquipment : new HashSet<ExerciseEquipmentKind>(equipment);
        var supportedSet = supported is null ? AllExperiences : new HashSet<TrainingExperienceLevel>(supported);
        return new ExerciseCatalogItemV2(
            id,
            name,
            pattern,
            [ExerciseMuscleContributionV2.Direct(primary)],
            equipmentSet,
            supportedSet,
            InjuryFlag.None,
            compound,
            IsUnilateral: false,
            IsBodyweightOnly: equipmentSet.Count == 1 && equipmentSet.Contains(ExerciseEquipmentKind.Bodyweight),
            setup,
            3,
            2.5m,
            VarietyTag: varietyTag);
    }
}
