using MuscleCuties.Core.Domain.Workout.Planning;
using MuscleCuties.Core.Domain.Workout.Planning.V2;
using MuscleCuties.Core.Models.Enums.Users;
using MuscleCuties.Core.Models.Enums.Workout;
using static MuscleCuties.Core.Domain.Workout.Planning.ReadyFieldState;
using static MuscleCuties.Core.Models.Enums.Workout.WorkoutActivityType;

namespace MuscleCuties.Core.Tests;

public sealed class ReadyWorkoutInputResolverTests
{
    internal static readonly DateOnly Today = new(2026, 1, 5); // Monday
    internal static ReadyWorkoutEvidence Evidence() => new(
        new(1, new(Absent), new(Absent), new(Absent), new(Absent), new(Absent), new(Absent)),
        new(Today, null, Absent, Absent, null, null, new(Absent), null),
        new HashSet<int> { 1, 2, 3 }, new Dictionary<int, string> { [1]="review", [2]="review", [3]="review" },
        new HashSet<string>(), []);
    private static ReadyInputResult Resolve(ReadyWorkoutIntent? intent = null, ReadyProfileEvidence? profile = null,
        ReadyWorkoutFacts? facts = null, ReadySafetyEvidence? safety = null)
    {
        var e = Evidence();
        return ReadyWorkoutInputResolver.Resolve(intent ?? new(), e with { Profile = profile ?? e.Profile, Safety = safety ?? e.Safety }, facts ?? new());
    }

    [Fact]
    public void MissingPreferencesResolveWithoutInventingAvailabilityTimeOrExperience()
    {
        var input = Assert.IsType<ReadyResolvedInputs>(Resolve().Inputs);
        Assert.Equal(UserGoal.MaintainHealth, input.Goal.Value);
        Assert.Equal(ReadyOrigin.Default, input.Activities.Origin);
        Assert.Equal([GeneralStrength], input.Activities.Value);
        Assert.Equal(ActivityExperience.Beginner, input.Eligibility.Experience);
        Assert.Equal([ExerciseEquipmentKind.Bodyweight], input.Eligibility.AvailableEquipment);
        Assert.Null(input.MaximumMinutes[GeneralStrength]);
        Assert.Null(input.NextPermittedDate);
        Assert.Equal(ReadySchedule.Undated, input.Schedule);
        Assert.Equal(2, input.PreferredStrengthDays);
        Assert.Equal(StrengthTemplateSplit.FullBody, input.Split);
    }

    [Fact]
    public void PrecedenceHonoursActualObservationsButNeverLetsHistoryOverruleExplicitChoices()
    {
        var facts = new ReadyWorkoutFacts { PriorCardio = [new(Walking, Today.AddDays(1), 20, null, null, null, null, null),
            new(Cycling, Today, 15, null, null, null, null, null)] };
        var saved = Evidence().Profile with { Activities = new(Present, new HashSet<WorkoutActivityType> { Walking }) };
        Assert.Equal([Cycling], Resolve(facts: facts).Inputs!.Activities.Value);
        Assert.Equal(ReadyOrigin.Observed, Resolve(facts: facts).Inputs!.Activities.Origin);
        Assert.Equal([Walking], Resolve(profile: saved, facts: facts).Inputs!.Activities.Value);
        Assert.Equal([GeneralStrength], Resolve(new(Activities: new HashSet<WorkoutActivityType> { GeneralStrength }), saved, facts).Inputs!.Activities.Value);
    }

    [Fact]
    public void EmptyMixedAndProhibitedIntentsAreDistinctAndNoFallbackIsRanked()
    {
        var facts = new ReadyWorkoutFacts { ProhibitedActivities = new HashSet<WorkoutActivityType> { Walking } };
        ReadyInputResult With(params WorkoutActivityType[] a) => Resolve(new(Activities: a.ToHashSet()), facts: facts);
        Assert.Equal(new ReadyInputFailure(ReadyFailureKind.NoFit, "ActivitiesEmpty"), With().Failure);
        Assert.Equal(ReadyFailureKind.InvalidData, With(Walking,(WorkoutActivityType)999).Failure!.Kind);
        Assert.Equal(new ReadyInputFailure(ReadyFailureKind.NoFit, "ActivitiesDisallowed"), With(Walking).Failure);
        Assert.Equal([GeneralStrength], With(Walking, GeneralStrength).Inputs!.Activities.Value);
        Assert.Equal(ReadyFailureKind.InvalidData, Resolve(profile: Evidence().Profile with { Activities = new(LegacyAmbiguous) }).Failure!.Kind);
    }

    [Fact]
    public void SavedMaximumAndIncapacitySurviveExplicitRequests()
    {
        var saved = Evidence().Profile with { Minutes = new(Present, new Dictionary<WorkoutActivityType,int> { [Walking] = 0, [GeneralStrength] = 8 }) };
        var selected = new HashSet<WorkoutActivityType> { GeneralStrength, Walking };
        var resolved = Resolve(new(Activities: selected, MaximumMinutes: 60), saved).Inputs!;
        Assert.Equal([GeneralStrength], resolved.Activities.Value);
        Assert.Equal(8, resolved.MaximumMinutes[GeneralStrength]);
        Assert.Equal("ZeroTime", Resolve(new(MaximumMinutes: 0)).Failure!.Reason);
        Assert.Equal(ReadyFailureKind.InvalidData, Resolve(new(MaximumMinutes: -1)).Failure!.Kind);
        Assert.Equal(ReadyFailureKind.InvalidData, Resolve(profile: saved with { ExcludedExerciseIds = new(Invalid) }).Failure!.Kind);
    }

    [Fact]
    public void DatesAreAnIntersectionNeverSyntheticAndRestSkipsToday()
    {
        var saved = Evidence().Profile with { Weekdays = new(Present, new HashSet<DayOfWeek> { DayOfWeek.Monday, DayOfWeek.Wednesday }) };
        var request = new ReadyWorkoutIntent(Weekdays: new HashSet<DayOfWeek> { DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday });
        var res = Resolve(request, saved, new() { RestToday = true }).Inputs!;
        Assert.Equal(Today.AddDays(2), res.NextPermittedDate);
        Assert.Equal(ReadySchedule.Future, res.Schedule);
        Assert.Equal("NoAvailableDates", Resolve(request with { Weekdays = new HashSet<DayOfWeek>() },saved).Failure!.Reason);
        Assert.Equal("NoAvailableDates", Resolve(request with { Weekdays = new HashSet<DayOfWeek> { DayOfWeek.Sunday } },saved).Failure!.Reason);
        Assert.Equal(ReadySchedule.Unconfirmed, Resolve(profile: saved with { Weekdays = new(LegacyAmbiguous) }).Inputs!.Schedule);
    }

    [Fact]
    public void EstablishedSystemicStopWinsAndMissingOrStaleScreeningNeverBlocks()
    {
        var invalid = new ReadyWorkoutIntent(MaximumMinutes: -1);
        var facts = new ReadyWorkoutFacts { RequiresSystemicEvidence = true };
        var s = Evidence().Safety;
        Assert.Equal(ReadyFailureKind.HardStop, Resolve(invalid, facts: facts, safety: s with { SystemicHold = new(Present,true) }).Failure!.Kind);
        // Missing or stale screening answers never stop the day; the default plan stays open.
        Assert.Null(Resolve(facts: facts).Failure);
        Assert.Null(Resolve(facts: facts, safety: s with { SystemicHold = new(Stale) }).Failure);
        Assert.Null(Resolve().Failure);
        Assert.Equal(ReadyFailureKind.HardStop, Resolve(safety:s with { PopulationLimitation = WorkoutPopulationScopeRule.AgeUnsupported }).Failure!.Kind);
        Assert.Equal(ReadyFailureKind.UnknownSafety, Resolve(safety:s with { PopulationLimitation = WorkoutPopulationScopeRule.BirthDateRequired }).Failure!.Kind);
    }

    [Fact]
    public void MalformedRestrictionIsInvalidNotAnInvitationToTrain()
    {
        Assert.Equal(ReadyFailureKind.InvalidData, Resolve(facts: new() { BlockedPatterns = new HashSet<MovementPattern> { (MovementPattern)999 } }).Failure?.Kind);
        Assert.Equal(ReadyFailureKind.InvalidData, Resolve(facts: new() { ActiveInjuries = (InjuryFlag)1024 }).Failure?.Kind);
        // Pain with no named site does not stop the day; it is advice, not a restriction.
        Assert.Null(Resolve(facts: new() { Pain = [new(null,null,InjuryFlag.None,null,false)] }).Failure);
    }

    [Fact]
    public void RestOnOnlyPermittedDayFindsFollowingWeekAndNeverInventsDatesForLegacyEmpty()
    {
        var m = new HashSet<DayOfWeek> { DayOfWeek.Monday };
        Assert.Equal(Today.AddDays(7), Resolve(new(Weekdays:m),facts:new() { RestToday=true }).Inputs?.NextPermittedDate);
        Assert.Null(Resolve(profile:Evidence().Profile with { Weekdays=new(LegacyAmbiguous) }).Inputs?.NextPermittedDate);
    }

    [Fact]
    public void SwimAndRopeNeedCurrentActivitySpecificEvidenceAndHiitIsDeferred()
    {
        var intent = new ReadyWorkoutIntent(Activities: new HashSet<WorkoutActivityType> { Swimming, Hiit, Walking, RockClimbing });
        var f = new ReadyWorkoutFacts { ActivityAnswers = [new(Swimming,true,true,true,null,null,null),
            new(RockClimbing,null,null,null,true,false,null)] };
        Assert.Equal([Walking], Resolve(intent, facts:f).Inputs!.Activities.Value);
        var current = Evidence().Safety with { ActivityAnswers = Present, AnswerRevision = 1 };
        Assert.Equal([Swimming,Walking], Resolve(intent, facts:f, safety:current).Inputs!.Activities.Value);
        Assert.Equal([Walking], Resolve(intent, facts:f, safety:current with { ActivityAnswers = Stale }).Inputs!.Activities.Value);
    }
}
