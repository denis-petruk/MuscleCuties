using MuscleCuties.Core.Domain.Workout.Planning;
using MuscleCuties.Core.Domain.Workout.Planning.V2;
using MuscleCuties.Core.Models.Enums.Workout;
using static MuscleCuties.Core.Domain.Workout.Planning.ReadyWorkoutOutcome;
using static MuscleCuties.Core.Models.Enums.Workout.WorkoutActivityType;

namespace MuscleCuties.Core.Tests;

// A template with no signed floor claims no minimum: the planner's own volume is offered, nothing is invented.
public sealed class NoClaimFloorTests
{
    private static StrengthExerciseCatalogEntry Row(int id) => new("fixture", new(id, "review", MovementPattern.SquatPattern,
        new HashSet<ExerciseEquipmentKind> { ExerciseEquipmentKind.Bodyweight },
        new HashSet<ActivityExperience> { ActivityExperience.Beginner }, new HashSet<ActivityDemandTag>(), true, true,
        new HashSet<ActivityDemandTag>(), new HashSet<ExerciseTimingMethod> { ExerciseTimingMethod.StraightSets },
        0, new HashSet<int>(), InjuryFlag.None), []);

    private static ReadyDose Dose(int id) => new(id, "rep", ExerciseTimingMethod.StraightSets, 2,
        8, 12, 5, null, 60, 1, 60, 3, SessionLoadStatusV2.BodyweightZeroAddedLoad, 0);

    [Fact]
    public void A_template_without_a_reviewed_floor_gets_an_explicit_no_claim_floor()
    {
        var floor = TemplateVolumeFloorRule.FloorOrNoClaim("A", [("s", true), ("t", false)]);

        Assert.True(TemplateVolumeFloorRule.IsNoClaim(floor));
        Assert.False(TemplateVolumeFloorRule.HasReviewedFloor("A", new Dictionary<string, TemplateVolumeFloor> { ["A"] = floor }));
        // Structure only: one set and one movement for the required slot, nothing for the optional one.
        Assert.Equal(1, floor.MinimumWorkingSets);
        Assert.Equal(1, floor.MinimumExercises);
        Assert.Equal(1, floor.MinimumSetsBySlotId["s"]);
        Assert.Equal(0, floor.MinimumSetsBySlotId["t"]);
    }

    [Fact]
    public void No_claim_accepts_the_planned_selection_while_a_missing_reviewed_floor_still_refuses()
    {
        var noClaim = new Dictionary<string, TemplateVolumeFloor> { ["A"] = TemplateVolumeFloorRule.NoClaimFloor("A", [("s", true)]) };

        var accepted = TemplateVolumeFloorRule.EvaluateSelections("A", [], noClaim);
        var refused = TemplateVolumeFloorRule.EvaluateSelections("A", [], new Dictionary<string, TemplateVolumeFloor>());

        Assert.True(accepted.IsAllowed);
        Assert.Null(accepted.LimitationCode);
        Assert.False(refused.IsAllowed);
        Assert.Equal(TemplateVolumeFloorRule.TemplateVolumeFloorReviewMissing, refused.LimitationCode);
    }

    [Fact]
    public void A_user_with_no_reviewed_floor_at_all_still_gets_a_strength_session()
    {
        // No ProvenFloorTemplateIds: the production catalog has no signed minimum.
        var evidence = ReadyWorkoutInputResolverTests.Evidence() with { ProvenFloorTemplateIds = new HashSet<string>() };
        var input = ReadyWorkoutInputResolver.Resolve(new(MaximumMinutes: 60,
            Weekdays: new HashSet<DayOfWeek> { DayOfWeek.Monday }), evidence, new());
        var template = new ReadyTemplate(TemplateVolumeFloorRule.NoClaimFloor("A", [("s", true)]), GeneralStrength,
            300, 0, 0, [new("s", [Dose(1)])]);

        var result = ReadyWorkoutMinimumSearch.Decide(input, evidence, [Row(1), Row(2)], [template]);

        Assert.Equal("StartSession", result.NextAction);
        var prescription = Assert.IsType<ReadyPrescription>(result.Prescription);
        Assert.Equal("A", prescription.TemplateId);
        Assert.Single(prescription.Movements);
    }
}
