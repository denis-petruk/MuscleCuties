using MuscleCuties.Core.Domain.Health;
using MuscleCuties.Core.Domain.Workout.Planning;
using MuscleCuties.Core.Domain.Workout.Planning.V2;
using MuscleCuties.Core.Models.Enums.Users;
using MuscleCuties.Core.Models.Enums.Workout;
using MuscleCuties.UseCases.Features.Workout.Contracts;
using MuscleCuties.UseCases.Features.Workout.Planning;

namespace MuscleCuties.Core.Tests.V2;

public sealed class ExerciseIdentityContractTests
{
    private static readonly DateOnly AnchorMonday = new(2026, 1, 5);
    private static readonly TrainingExperienceLevel[] AllExperience =
    [
        TrainingExperienceLevel.Beginner,
        TrainingExperienceLevel.Intermediate,
        TrainingExperienceLevel.Advanced
    ];

    [Fact]
    public void Mapper_carries_identity_ordered_targets_equipment_and_reason_for_every_generated_exercise()
    {
        var item = new ExerciseCatalogItemV2(
            ExerciseId: 50,
            Name: "Barbell Back Squat",
            Pattern: MovementPattern.SquatPattern,
            MuscleContributions:
            [
                ExerciseMuscleContributionV2.Direct(MuscleGroupV2.GluteusMaximus),
                ExerciseMuscleContributionV2.Indirect(MuscleGroupV2.Core, 0.5m),
                ExerciseMuscleContributionV2.Direct(MuscleGroupV2.Quadriceps),
                ExerciseMuscleContributionV2.Indirect(MuscleGroupV2.Calves, 0.8m),
                new ExerciseMuscleContributionV2(MuscleGroupV2.Back, MuscleContributionKind.Direct, 1.5m)
            ],
            RequiredEquipment: new HashSet<ExerciseEquipmentKind>
            {
                ExerciseEquipmentKind.Machine, ExerciseEquipmentKind.Barbell, ExerciseEquipmentKind.Bodyweight
            },
            SupportedExperiences: AllExperience.ToHashSet(),
            Contraindications: InjuryFlag.None,
            IsCompound: true,
            IsUnilateral: false,
            IsBodyweightOnly: false,
            SetupMinutes: 1m,
            SecondsPerRep: 3,
            MinimumLoadIncrementKg: 2.5m);
        var input = WorkoutGenerationEngineV2Tests.CreateBaseInput(
            [DayOfWeek.Monday], TrainingFocus.Balanced, StrengthStyleV2.GeneralStrength) with
        {
            Catalog = [item]
        };

        var generation = WorkoutGenerationEngineV2.Generate(input);
        var session = Assert.Single(generation.AdaptedSessions);
        var generated = Assert.Single(session.Exercises);
        string[] targets = ["Back", "GluteusMaximus", "Quadriceps", "Calves", "Core"];
        string[] equipment = ["Barbell", "Bodyweight", "Machine"];

        Assert.Equal(targets, generated.PrimaryTargets);
        Assert.Equal(equipment, generated.EquipmentCodes);
        Assert.False(string.IsNullOrWhiteSpace(generated.SelectionReasonCode));

        var plan = GenerationPlanV2Mapper.ToPlan(generation, EmptySource(), AnchorMonday);
        var mapped = Assert.Single(Assert.Single(plan.Sessions).Exercises);
        Assert.Equal(50, mapped.ExerciseId);
        Assert.Equal(generated.SelectionReasonCode, mapped.SelectionReasonCode);
        Assert.Equal(targets, mapped.PrimaryTargets);
        Assert.Equal(equipment, mapped.EquipmentCodes);

        var canonical = GenerationPlanV2Mapper.ForCanonicalUse(
            new StrengthPlanPreviewResponseV020("fixture", "1", "1", "Feasible", 0, [], [], [], [])
            {
                GenerationV2 = plan
            });
        var projected = Assert.Single(Assert.Single(canonical.GenerationV2!.Sessions).Exercises);
        Assert.Equal(50, projected.ExerciseId);
        Assert.Equal(generated.SelectionReasonCode, projected.SelectionReasonCode);
        Assert.Equal(targets, projected.PrimaryTargets);
        Assert.Equal(equipment, projected.EquipmentCodes);
    }

    [Fact]
    public void Catalog_without_media_still_yields_exercise_and_identity_lists()
    {
        var item = new ExerciseCatalogItemV2(
            ExerciseId: 60,
            Name: "Push Up",
            Pattern: MovementPattern.HorizontalPush,
            MuscleContributions: [ExerciseMuscleContributionV2.Direct(MuscleGroupV2.Chest)],
            RequiredEquipment: new HashSet<ExerciseEquipmentKind> { ExerciseEquipmentKind.Bodyweight },
            SupportedExperiences: AllExperience.ToHashSet(),
            Contraindications: InjuryFlag.None,
            IsCompound: true,
            IsUnilateral: false,
            IsBodyweightOnly: true,
            SetupMinutes: 0m,
            SecondsPerRep: 3,
            MinimumLoadIncrementKg: null);
        var input = WorkoutGenerationEngineV2Tests.CreateBaseInput(
            [DayOfWeek.Monday], TrainingFocus.Balanced, StrengthStyleV2.GeneralStrength) with
        {
            Catalog = [item],
            AvailableEquipment = new HashSet<ExerciseEquipmentKind> { ExerciseEquipmentKind.Bodyweight }
        };

        var generation = WorkoutGenerationEngineV2.Generate(input);
        var plan = GenerationPlanV2Mapper.ToPlan(generation, EmptySource(), AnchorMonday);
        var exercise = plan.Sessions.SelectMany(session => session.Exercises)
            .Single(row => row.ExerciseId == 60);

        Assert.Equal(["Chest"], exercise.PrimaryTargets);
        Assert.Equal(["Bodyweight"], exercise.EquipmentCodes);
        Assert.NotEmpty(exercise.SelectionReasonCode);
    }

    [Fact]
    public void Generated_exercise_ids_resolve_reviewed_technique_entries()
    {
        var source = Gate60V2GenerationTests.BuildCatalogSource(Equipment.FullGym, false) with
        {
            Goal = UserGoal.Strength,
            CurrentAccountLocalDate = AnchorMonday,
            ProfileTrainingExperience = TrainingExperienceLevel.Intermediate,
            AvailableWeekdays = new HashSet<DayOfWeek> { DayOfWeek.Monday, DayOfWeek.Wednesday, DayOfWeek.Friday },
            SelectedActivityTypes = new HashSet<int> { (int)WorkoutActivityDto.GeneralStrength },
            ActivitySessionDurationsMinutes = new Dictionary<int, int>
            {
                [(int)WorkoutActivityDto.GeneralStrength] = 60
            }
        };
        var request = new StrengthPlanPreviewRequestV020(
            WorkoutActivityDto.GeneralStrength,
            AnchorMonday,
            new ActivityTrainingHistoryInputV020("GeneralStrength", 16, 3m, AnchorMonday.AddDays(-2), true),
            WarmupMinutes: 5,
            CooldownMinutes: 5);

        var preview = PreviewStrengthPlanV020UseCase.EvaluateLoadedSource(Guid.NewGuid(), request, source);
        var generated = preview.GenerationV2!.Sessions.SelectMany(session => session.Exercises).ToArray();

        Assert.NotEmpty(generated);
        Assert.All(generated, exercise =>
        {
            Assert.True(exercise.ExerciseId > 0);
            Assert.NotEmpty(exercise.PrimaryTargets);
            Assert.NotEmpty(exercise.EquipmentCodes);
            Assert.False(string.IsNullOrWhiteSpace(exercise.SelectionReasonCode));
            Assert.Contains(source.Catalog, entry => entry.Candidate.ExerciseId == exercise.ExerciseId);
        });

        var reviewed = generated.Count(exercise =>
        {
            var entry = source.Catalog.Single(item => item.Candidate.ExerciseId == exercise.ExerciseId);
            return !string.IsNullOrWhiteSpace(entry.Candidate.ExperienceConditions) ||
                !string.IsNullOrWhiteSpace(entry.Candidate.ReviewConditions);
        });
        Assert.True(reviewed > 0, "Expected at least one generated exercise with reviewed technique text.");
        foreach (var exercise in generated)
        {
            var entry = source.Catalog.Single(item => item.Candidate.ExerciseId == exercise.ExerciseId);
            if (string.IsNullOrWhiteSpace(entry.Candidate.ExperienceConditions) &&
                string.IsNullOrWhiteSpace(entry.Candidate.ReviewConditions)) continue;
            var condition = Assert.Single(preview.ExerciseReviewConditions,
                row => row.ExerciseId == exercise.ExerciseId);
            Assert.Equal(entry.Candidate.ExperienceConditions?.Trim(), condition.ExperienceConditions);
            Assert.Equal(entry.Candidate.ReviewConditions?.Trim(), condition.GeneralConditions);
        }
    }

    [Fact]
    public void Swap_rule_offers_only_reviewed_eligible_close_alternatives_in_stable_order()
    {
        var reviews = new DirectedSubstitutionReview[]
        {
            new(8, DirectedSubstitutionCategory.CloseProgrammingAlternative, "reviewed close alternative"),
            new(2, DirectedSubstitutionCategory.CloseProgrammingAlternative, "reviewed close alternative"),
            new(3, DirectedSubstitutionCategory.CloseProgrammingAlternative, "reviewed close alternative"),
            new(4, DirectedSubstitutionCategory.RejectedAutomaticSubstitution, "rejected pair"),
            new(5, DirectedSubstitutionCategory.ManualProgrammingAlternative, "manual alternative"),
            new(6, DirectedSubstitutionCategory.CloseProgrammingAlternative, "reviewed close alternative"),
            new(7, DirectedSubstitutionCategory.CloseProgrammingAlternative, "reviewed close alternative")
        };
        var catalog = new[]
        {
            Entry(1, MovementPattern.HorizontalPush, reviews: reviews),
            Entry(2, MovementPattern.HorizontalPush),
            Entry(3, MovementPattern.HorizontalPush, contraindications: InjuryFlag.Knee),
            Entry(4, MovementPattern.HorizontalPush),
            Entry(5, MovementPattern.HorizontalPush),
            Entry(6, MovementPattern.HorizontalPush, equipment: [ExerciseEquipmentKind.Barbell]),
            Entry(7, MovementPattern.HorizontalPush),
            Entry(8, MovementPattern.HorizontalPush)
        };
        var input = new ExerciseSwapEligibilityInput(
            OriginalExerciseId: 1,
            Catalog: catalog,
            Equipment: Equipment.Bodyweight,
            Experience: ActivityExperience.Beginner,
            ExcludedExerciseIds: new HashSet<int> { 7 },
            BlockedMovementPatterns: new HashSet<MovementPattern>(),
            ActiveInjuryFlags: InjuryFlag.Knee);

        var result = ExerciseSwapEligibilityRule.Evaluate(input);

        Assert.Empty(result.ReasonCodes);
        Assert.Equal([2, 8], result.Candidates.Select(candidate =>
            candidate.Entry.Candidate.ExerciseId).ToArray());
        Assert.All(result.Candidates, candidate =>
            Assert.Equal("reviewed close alternative", candidate.Conditions));
        Assert.False(result.Allows(1));
        Assert.False(result.Allows(3));
        Assert.False(result.Allows(4));
        Assert.False(result.Allows(5));
        Assert.False(result.Allows(6));
        Assert.False(result.Allows(7));

        var blockedPattern = ExerciseSwapEligibilityRule.Evaluate(input with
        {
            BlockedMovementPatterns = new HashSet<MovementPattern> { MovementPattern.HorizontalPush }
        });
        Assert.Empty(blockedPattern.Candidates);
        Assert.False(blockedPattern.Allows(1));
        Assert.False(blockedPattern.Allows(2));
        Assert.Contains(ExerciseSwapEligibilityRule.NoEligibleReviewedSubstituteCode,
            blockedPattern.ReasonCodes);

        var noEquipmentProfile = ExerciseSwapEligibilityRule.Evaluate(input with { Equipment = null });
        Assert.Empty(noEquipmentProfile.Candidates);
        Assert.Contains(ExerciseSwapEligibilityRule.EquipmentProfileMissingCode,
            noEquipmentProfile.ReasonCodes);
    }

    private static StrengthPlanPreviewSourceV020 EmptySource() => new(
        UserGoal.MaintainHealth,
        Equipment.Bodyweight,
        InjuryFlag.None,
        false,
        [],
        new Dictionary<int, int>(),
        new HashSet<int>(),
        new Dictionary<int, int>(),
        new HashSet<int>(),
        new Dictionary<int, int>(),
        new Dictionary<int, string>(),
        new Dictionary<string, IReadOnlySet<int>>(),
        new Dictionary<string, string>());

    private static StrengthExerciseCatalogEntry Entry(
        int exerciseId,
        MovementPattern pattern,
        IEnumerable<ExerciseEquipmentKind>? equipment = null,
        InjuryFlag contraindications = InjuryFlag.None,
        IReadOnlyList<DirectedSubstitutionReview>? reviews = null) =>
        new($"Exercise {exerciseId}",
            new ReviewedExerciseCandidate(
                exerciseId,
                "synthetic-catalog-v1",
                pattern,
                (equipment ?? [ExerciseEquipmentKind.Bodyweight]).ToHashSet(),
                new HashSet<ActivityExperience> { ActivityExperience.Beginner, ActivityExperience.Established },
                new HashSet<ActivityDemandTag>(),
                true,
                true,
                new HashSet<ActivityDemandTag>(),
                new HashSet<ExerciseTimingMethod> { ExerciseTimingMethod.StraightSets },
                1m,
                reviews?.Select(review => review.TargetExerciseId).ToHashSet() ?? new HashSet<int>(),
                contraindications,
                ExperienceConditions: "Reviewed technique note.",
                ReviewConditions: null,
                ReviewEvidencePresent: true,
                DirectedSubstitutionReviews: reviews),
            []);
}
