using MuscleCuties.Core.Domain.Workout.Planning;
using MuscleCuties.Core.Domain.Workout.Planning.V2;
using MuscleCuties.Core.Models.Enums.Workout;
using static MuscleCuties.Core.Domain.Workout.Planning.ExerciseEligibilityReason;
using static MuscleCuties.Core.Domain.Workout.Planning.ReadyFieldState;

namespace MuscleCuties.Core.Tests;

// An injury blocks only the exercises that load its area, and a pain with no named site stops nothing.
public sealed class InjuryPerExerciseTests
{
    private static ReviewedExerciseCandidate Candidate(int id, InjuryFlag? contraindications) => new(id, "synthetic-catalog-v1",
        MovementPattern.SquatPattern, new HashSet<ExerciseEquipmentKind> { ExerciseEquipmentKind.Bodyweight },
        new HashSet<ActivityExperience> { ActivityExperience.Beginner, ActivityExperience.Established },
        new HashSet<ActivityDemandTag>(), true, true, new HashSet<ActivityDemandTag>(),
        new HashSet<ExerciseTimingMethod> { ExerciseTimingMethod.StraightSets }, 0, new HashSet<int>(),
        contraindications);

    private static ExerciseEligibilityContext Context(InjuryFlag active) => new(
        new HashSet<ExerciseEquipmentKind> { ExerciseEquipmentKind.Bodyweight }, ActivityExperience.Beginner,
        new HashSet<int>(), new HashSet<MovementPattern>(), new HashSet<ActivityDemandTag>(),
        HasBodyZoneLimitation: false, ActiveInjuryFlags: active);

    [Fact]
    public void An_injured_site_blocks_only_its_exercise_and_an_unmapped_one_is_treated_as_affected()
    {
        var knee = Candidate(1, InjuryFlag.Knee);
        var none = Candidate(2, InjuryFlag.None);
        var unmapped = Candidate(3, null);

        var result = ExerciseEligibilityRule.Filter([knee, none, unmapped], Context(InjuryFlag.Knee));

        Assert.Equal([2], result.EligibleCandidates.Select(c => c.ExerciseId));
        Assert.Contains(ExplicitRestrictionConflict, result.Decisions.Single(d => d.Candidate == knee).Reasons);
        // An exercise with no reviewed site mapping is never offered (MissingCatalogMetadata), so it is affected too.
        Assert.Contains(MissingCatalogMetadata, result.Decisions.Single(d => d.Candidate == unmapped).Reasons);
    }

    [Fact]
    public void Pain_with_no_named_site_does_not_stop_the_day()
    {
        var evidence = ReadyWorkoutInputResolverTests.Evidence();
        var facts = new ReadyWorkoutFacts
        {
            Pain = [new PainRestrictionV2(null, null, InjuryFlag.None, null, IsResolved: false)]
        };

        var resolved = ReadyWorkoutInputResolver.Resolve(new(MaximumMinutes: 60), evidence, facts);

        Assert.NotEqual("PainRestrictionUnmapped", resolved.Failure?.Reason);
        Assert.NotNull(resolved.Inputs);
    }
}
