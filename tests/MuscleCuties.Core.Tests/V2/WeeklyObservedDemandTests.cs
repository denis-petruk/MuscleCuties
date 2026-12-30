using MuscleCuties.Core.Domain.Workout.Planning;

using MuscleCuties.Core.Domain.Workout.Planning.V2;
using MuscleCuties.Core.Models.Enums.Users;

namespace MuscleCuties.Core.Tests.V2;

public sealed class WeeklyObservedDemandTests
{
    private static readonly WorkoutGenerationInputV2 Basis = GoalProgrammingEngineTests.Input(UserGoal.Strength);
    private static ObservedSetRecordV2[] Session(int days, int actual, int required, int? rir = 3,
        string slot = "v2-squat", decimal load = 25m, int exercise = 1)
    {
        var id = Guid.NewGuid();
        var day = Basis.AccountLocalDate.AddDays(-days);
        var link = new ObservedPrescriptionV2(Guid.NewGuid(), slot, required, 8);
        return Enumerable.Range(1, actual).Select(i => new ObservedSetRecordV2(id, exercise, day,
            new(day.ToDateTime(new TimeOnly(12, 0)), TimeSpan.Zero), i, SetKindV2.Working, 8, load, rir)
            { Prescription = link }).ToArray();
    }

    private static WeeklyDemandPreference Demand(WorkoutGenerationInputV2 input, bool priority = false) =>
        WeeklyObservedDemandV2.Resolve(input, MuscleGroupV2.Quadriceps, priority);

    [Theory]
    [InlineData(TrainingExperienceLevel.Beginner, false, 4, 6)]
    [InlineData(TrainingExperienceLevel.Beginner, true, 6, 8)]
    [InlineData(TrainingExperienceLevel.Intermediate, false, 6, 10)]
    [InlineData(TrainingExperienceLevel.Intermediate, true, 8, 14)]
    public void InitialBandsArePreferencesNotRequiredWork(TrainingExperienceLevel level, bool priority, int min, int max)
    {
        var preference = Demand(Basis with {EffectiveExperience = level}, priority);
        Assert.Equal(new WeeklyVolumeRange(min,max), preference.StartingBand);
        Assert.Equal(min, preference.PreferredDirectSets);
        Assert.False(preference.RepeatedShortfall);
    }

    [Fact]
    public void AdvancedUsesRecentCompletedWorkNotDefaultDoseAndReturnResetsIt()
    {
        var advanced = Basis with {EffectiveExperience = TrainingExperienceLevel.Advanced};
        Assert.Null(Demand(advanced).PreferredDirectSets);
        advanced = advanced with {PriorObservedSets = [..Session(2,4,4), ..Session(4,3,3), ..Session(9,5,5)]};
        Assert.Equal(7, Demand(advanced).PreferredDirectSets);
        var returning = Demand(advanced with {IsReturningAfterDetraining = true});
        Assert.True(returning.Returning);
        Assert.Equal(4, returning.PreferredDirectSets);
        Assert.Equal(0, returning.SuccessfulSetsInWindow);
    }

    [Fact]
    public void BeginnerWithLinkedConsistentResistanceHistoryGetsEstablishedPreferences()
    {
        var history = Enumerable.Range(0,12).SelectMany(i => Session(7*i+1,2,2)
            .Concat(Session(7*i+3,2,2))).ToArray();
        var established = Basis with {PriorObservedSets = history};
        Assert.Equal(new WeeklyVolumeRange(6,8), Demand(established).StartingBand);
        Assert.Equal(new WeeklyVolumeRange(8,10), Demand(established,true).StartingBand);
        Assert.Equal(new WeeklyVolumeRange(4,6), Demand(Basis with
            {PriorObservedSets = history.Select(x => x with {Prescription = null}).ToArray()}).StartingBand);
    }

    [Fact]
    public void EachCompletedOccurrenceUsesItsOwnRequiredSetsNotTheCurrentPlan()
    {
        var stable = Demand(Basis with {PriorObservedSets = [..Session(2,4,4), ..Session(5,2,2)]});
        Assert.False(stable.RepeatedShortfall);
        Assert.Equal(6, stable.PreferredDirectSets);
        var shortfall = Demand(Basis with {PriorObservedSets = [..Session(2,3,4), ..Session(5,2,3)]});
        Assert.True(shortfall.RepeatedShortfall);
        Assert.Equal(3,shortfall.PreferredDirectSets);
        var unlinked = Demand(Basis with {PriorObservedSets = [..Session(2,3,4), ..Session(5,2,2)]});
        Assert.False(unlinked.RepeatedShortfall);
    }

    [Fact]
    public void OldEquipmentCannotReduceDemandForAvailableMovements()
    {
        var previousMachine = Basis.Catalog.First() with {RequiredEquipment = new HashSet<ExerciseEquipmentKind>
            { ExerciseEquipmentKind.Machine }};
        var decision = Demand(Basis with {Catalog = [previousMachine], PriorObservedSets = [..Session(2,2,3), ..Session(4,2,3)]});
        Assert.False(decision.RepeatedShortfall);
    }

    [Theory]
    [InlineData("no-session")]
    [InlineData("slot")]
    [InlineData("load")]
    [InlineData("exercise")]
    [InlineData("unlinked")]
    [InlineData("stale")]
    [InlineData("future")]
    [InlineData("deload")]
    [InlineData("null-rir")]
    public void MissingOrNoncomparableEvidenceCannotManufactureRepeatedFailure(string reason)
    {
        var older = Session(6,1,3);
        var middle = Session(3,1,3, reason == "null-rir" ? null : 3);
        var last = Session(reason == "stale" ? 32 : reason == "future" ? -1 : 1, 2,3,
            slot: reason == "slot" ? "v2-other" : "v2-squat", load: reason == "load" ? 30 : 25,
            exercise: reason == "exercise" ? 2 : 1);
        if (reason == "no-session") last = [];
        if (reason == "unlinked") last = last.Select(x=>x with {Prescription = null}).ToArray();
        if (reason == "deload") last = last.Select(x=>x with {IsDeloadSession = true}).ToArray();
        var decision = Demand(Basis with {PriorObservedSets =
            [..older, ..(reason=="null-rir" ? middle : Array.Empty<ObservedSetRecordV2>()), ..last]});
        Assert.False(decision.RepeatedShortfall);
        Assert.Equal(4, decision.PreferredDirectSets);
    }
}
