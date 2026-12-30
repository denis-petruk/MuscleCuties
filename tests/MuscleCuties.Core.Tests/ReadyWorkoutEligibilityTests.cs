using MuscleCuties.Core.Domain.Workout.Planning;
using MuscleCuties.Core.Domain.Workout.Planning.V2;
using MuscleCuties.Core.Models.Enums.Workout;
using static MuscleCuties.Core.Domain.Workout.Planning.ReadyFieldState;
using static MuscleCuties.Core.Domain.Workout.Planning.ExerciseEquipmentKind;

namespace MuscleCuties.Core.Tests;

public sealed class ReadyWorkoutEligibilityTests
{
    private static StrengthExerciseCatalogEntry Row(int id, ExerciseEquipmentKind gear = Bodyweight,
        MovementPattern pattern = MovementPattern.ElbowFlexion, InjuryFlag site = InjuryFlag.None) =>
        new("fixture", new(id,"review-v1",pattern,new HashSet<ExerciseEquipmentKind> { gear },
            new HashSet<ActivityExperience> { ActivityExperience.Beginner },new HashSet<ActivityDemandTag>(),true,true,
            new HashSet<ActivityDemandTag>(),new HashSet<ExerciseTimingMethod> { ExerciseTimingMethod.StraightSets },
            0,new HashSet<int>(),site),[]);
    private static ReadyResolvedInputs Inputs(ReadyWorkoutEvidence e, ReadyWorkoutIntent? intent = null,
        ReadyWorkoutFacts? facts = null) => ReadyWorkoutInputResolver.Resolve(intent ?? new(), e, facts ?? new()).Inputs!;

    [Fact]
    public void MissingLocalProofDoesNotClearOrBlockASiblingAndOrderIsStable()
    {
        var e = ReadyWorkoutInputResolverTests.Evidence();
        var input = Inputs(e);
        var one = Row(1);
        var bad = new[] { Row(2) with { MetadataGaps = ["setup"] }, Row(3,Machine), Row(4) };
        var a = ReadyWorkoutEligibility.Filter([..bad,one], input, e);
        var b = ReadyWorkoutEligibility.Filter([one,..bad.Reverse()], input, e);
        Assert.Equal([1], a.EligibleCandidates.Select(x=>x.ExerciseId));
        Assert.Equal(a.Decisions.Select(x=>(x.Candidate!.ExerciseId,x.Status)), b.Decisions.Select(x=>(x.Candidate!.ExerciseId,x.Status)));
        Assert.Empty(ReadyWorkoutEligibility.Filter([one],input,e with { ReviewedExerciseConditions = new Dictionary<int,string>() }).EligibleCandidates);
    }

    [Fact]
    public void UnionOfPainSavedAndNewExclusionsRemainsBindingEvenWithFullGymOverride()
    {
        var e = ReadyWorkoutInputResolverTests.Evidence();
        e = e with { Profile = e.Profile with { Equipment = new(Present,Equipment.Bodyweight), ExcludedExerciseIds = new(Present,new HashSet<int>{1}) } };
        var req = new ReadyWorkoutIntent(Equipment:Equipment.FullGym, ExcludedExerciseIds:new HashSet<int>{2});
        var f = new ReadyWorkoutFacts { Pain = [new(null,MovementPattern.ElbowFlexion,InjuryFlag.None,null,false)] };
        var input = Inputs(e,req,f);
        Assert.Contains(1,input.Eligibility.ExcludedExerciseIds);
        Assert.Contains(2,input.Eligibility.ExcludedExerciseIds);
        Assert.DoesNotContain(Machine,input.Eligibility.AvailableEquipment);
        Assert.Empty(ReadyWorkoutEligibility.Filter([Row(1),Row(2),Row(3)],input,e).EligibleCandidates);
    }

    [Theory]
    [InlineData(ReadyFieldState.Absent, -1, false, false)]
    [InlineData(ReadyFieldState.Stale, -1, false, false)]
    [InlineData(ReadyFieldState.Present, 1, false, false)]
    [InlineData(ReadyFieldState.Stale, -1, true, false)]
    [InlineData(ReadyFieldState.Present, 1, true, false)]
    // Advice to avoid belongs to the injury and ends with it.
    [InlineData(ReadyFieldState.Present, -1, true, true)]
    [InlineData(ReadyFieldState.Present, -1, false, true)]
    public void ConditionalClearanceNeverLiftsAnIndependentConstraint(ReadyFieldState state,int offset,bool avoid,bool eligible)
    {
        var day = ReadyWorkoutInputResolverTests.Today;
        var e = ReadyWorkoutInputResolverTests.Evidence() with { Injuries = [new(InjuryFlag.Knee,day.AddDays(offset),state,avoid)] };
        Assert.Equal(eligible, ReadyWorkoutEligibility.Filter([Row(1,site:InjuryFlag.Knee)],Inputs(e),e).EligibleCandidates.Any());
        Assert.Empty(ReadyWorkoutEligibility.Filter([Row(1,site:InjuryFlag.Knee)],Inputs(e,facts:new() { ActiveInjuries=InjuryFlag.Knee }),e).EligibleCandidates);
    }

    [Fact]
    public void ReviewedDirectedSwapMustPassSameEvidenceAndRestrictions()
    {
        var e = ReadyWorkoutInputResolverTests.Evidence();
        var one = Row(1);
        one = one with { Candidate = one.Candidate with { DirectedSubstitutionReviews = [new(2,DirectedSubstitutionCategory.CloseProgrammingAlternative,"reviewed conditions")] } };
        var sibling = Row(2);
        var current = new ReadyWorkoutFacts { AcknowledgedSubstitutionPairs = new HashSet<string>{"1:2"} };
        Assert.Equal(ExerciseEligibilityStatus.Eligible, ReadyWorkoutEligibility.Substitute([one,sibling],1,2,Inputs(e,facts:current),e).Status);
        Assert.Equal(ExerciseEligibilityStatus.Blocked, ReadyWorkoutEligibility.Substitute([one,sibling,sibling],1,2,Inputs(e,facts:current),e).Status);
        Assert.NotEqual(ExerciseEligibilityStatus.Eligible, ReadyWorkoutEligibility.Substitute([one,sibling],1,2,Inputs(e),e).Status);
        Assert.Equal(ExerciseEligibilityStatus.Blocked, ReadyWorkoutEligibility.Substitute([one,Row(2,Machine)],1,2,Inputs(e,facts:current),e).Status);
        Assert.Equal(ExerciseEligibilityStatus.Blocked, ReadyWorkoutEligibility.Substitute([one,sibling with { MetadataGaps=["timing"] }],1,2,Inputs(e,facts:current),e).Status);
    }
}
