using MuscleCuties.Core.Domain.Workout.Planning;
using MuscleCuties.Core.Domain.Workout.Planning.V2;
using MuscleCuties.Core.Models.Enums.Workout;
using static MuscleCuties.Core.Domain.Workout.Planning.ExerciseEquipmentKind;
using static MuscleCuties.Core.Domain.Workout.Planning.ReadyWorkoutOutcome;
using static MuscleCuties.Core.Models.Enums.Workout.WorkoutActivityType;

namespace MuscleCuties.Core.Tests;

public sealed class ReadyWorkoutMinimumSearchTests
{
    private static StrengthExerciseCatalogEntry Row(int id, decimal setup = 0, ExerciseEquipmentKind equipment = Bodyweight,
        bool unilateral = false) => new("fixture", new(id, "review", MovementPattern.SquatPattern,
        new HashSet<ExerciseEquipmentKind> { equipment }, new HashSet<ActivityExperience> { ActivityExperience.Beginner },
        new HashSet<ActivityDemandTag>(), true, true, new HashSet<ActivityDemandTag>(),
        new HashSet<ExerciseTimingMethod> { ExerciseTimingMethod.StraightSets, ExerciseTimingMethod.Timed },
        setup, new HashSet<int>(), InjuryFlag.None, UnilateralDoublesTime: unilateral), []);

    private static ReadyDose Dose(int id, string key = "rep") => new(id, key, ExerciseTimingMethod.StraightSets, 2,
        8, 12, 5, null, 60, 1, 60, 3, SessionLoadStatusV2.BodyweightZeroAddedLoad, 0);

    private static ReadyTemplate Template(params ReadyDose[] options) => new(
        new("A",1,1,new Dictionary<string,int>{["s"]=1},TemplateVolumeFloorRule.ReviewedStatus),
        GeneralStrength, 300, 0, 0, [new("s",options)]);
    private static ReadyWorkoutDecision Run(int? cap, IReadOnlyList<StrengthExerciseCatalogEntry> rows,
        IReadOnlyList<ReadyTemplate> templates, int budget = 0, CancellationToken caller = default,
        CancellationToken optimization = default, IReadOnlySet<int>? excluded = null)
    {
        var e = ReadyWorkoutInputResolverTests.Evidence() with { ProvenFloorTemplateIds = new HashSet<string>{"A","B"} };
        var input = ReadyWorkoutInputResolver.Resolve(new(MaximumMinutes:cap, ExcludedExerciseIds:excluded), e, new());
        return ReadyWorkoutMinimumSearch.Decide(input,e,rows,templates,budget,caller,optimization);
    }

    [Theory]
    [InlineData(11, null, 0)]
    [InlineData(13, "straight-2", 766.2)]
    [InlineData(15, "goal-2", 867)]
    public void TodayKeepsAFeasibleShortFallbackPrefix(int minutes, string? firstDose, decimal seconds)
    {
        var evidence = ReadyWorkoutInputResolverTests.Evidence() with { ProvenFloorTemplateIds = new HashSet<string>{"A"} };
        var input = ReadyWorkoutInputResolver.Resolve(new(MaximumMinutes: minutes,
            Weekdays: new HashSet<DayOfWeek>{DayOfWeek.Monday}), evidence, new());
        var first = Dose(1, "goal-2");
        var fallback = first with { DoseId = "straight-2", SecondsPerRep = 1, GoalFallback = true };
        var last = Dose(2);
        var template = Template() with {
            Floor = new("A",4,2,new Dictionary<string,int>{["a"]=2,["b"]=2},TemplateVolumeFloorRule.ReviewedStatus),
            Slots = [new("a",[fallback, first]), new("b",[last])] };
        var result = ReadyWorkoutMinimumSearch.Decide(input,evidence,[Row(1),Row(2)],[template]);
        if (firstDose is null)
        {
            Assert.Equal(NoFit,result.Outcome);
            Assert.Null(result.Prescription);
            return;
        }
        var prescription = Assert.IsType<ReadyPrescription>(result.Prescription);
        Assert.Equal("StartSession",result.NextAction);
        Assert.Equal(seconds,prescription.TotalSeconds);
        Assert.Equal(prescription.PreparationSeconds + prescription.CooldownSeconds +
            prescription.FinisherSeconds + prescription.Movements.Sum(m => m.TotalSeconds), prescription.TotalSeconds);
        Assert.Equal(new[]{firstDose,last.DoseId},prescription.Movements.Select(m => m.Dose.DoseId));
        Assert.Equal(firstDose == fallback.DoseId,result.Reasons.Contains("GoalPriorityLimited"));
    }

    [Fact]
    public void ExactLastSurvivorAtZeroOptimizationAndReversedOrder()
    {
        // 300 prep + (60 setup + 30 transition + 60 warm-up + 120 work + 60 rest) * 1.05 = 646.5 seconds.
        var rows = new[]{Row(1,0,Machine),Row(2),Row(3,1)};
        var options = new[]{Dose(1),Dose(2),Dose(3)};
        foreach (var reverse in new[]{false,true})
        {
            var decision = Run(11,reverse ? rows.Reverse().ToArray() : rows,
                [Template(reverse ? options.Reverse().ToArray() : options)], excluded:new HashSet<int>{2});
            var session = Assert.IsType<ReadyPrescription>(decision.Prescription);
            Assert.Equal(3,Assert.Single(session.Movements).Dose.ExerciseId);
            Assert.Equal(646.5m,session.TotalSeconds);
            Assert.Equal(session.PreparationSeconds + session.Movements.Sum(m => m.TotalSeconds), session.TotalSeconds);
            Assert.Equal("ViewSequence",decision.NextAction);
            Assert.Equal(decision.Reasons.Order(StringComparer.Ordinal),decision.Reasons);
        }
        var below = Run(11,[Row(3,1.22m)],[Template(Dose(3))]);
        Assert.Equal(NoFit,below.Outcome);
        Assert.Contains("TimeCapExceeded",below.Reasons);
    }

    [Fact]
    public void HistoricalZeroAndTenMinuteOverrunsAreNotReturnedByReadyPath()
    {
        // Minimal ready-path reproductions of the two cap failures, not replacements for the frozen 02a corpus.
        var t = Template(Dose(1));
        var zero = Run(0,[Row(1)],[t]);
        Assert.Equal(NoFit,zero.Outcome);
        Assert.Contains("ZeroTime",zero.Reasons);
        Assert.Null(zero.Prescription);
        Assert.Equal(NoFit,Run(12,[Row(1,2.2m)],[t]).Outcome); // 722.1 seconds > cap
        Assert.Equal(722.1m,Run(13,[Row(1,2.2m)],[t]).Prescription!.TotalSeconds);
        Assert.Equal(722.1m,Run(null,[Row(1,2.2m)],[t]).Prescription!.TotalSeconds);
    }

    [Fact]
    public void MinimumCanRequireTwoDistinctExercisesAndExtraSetsButNotAnUnrequiredPull()
    {
        var t = Template(Dose(1)) with {
            Floor = new("A",5,2,new Dictionary<string,int>{{"s",2},{"t",2},{"pull",0}},TemplateVolumeFloorRule.ReviewedStatus),
            Slots = [new("t",[Dose(1),Dose(2)]),new("s",[Dose(1),Dose(1,"long") with { WorkingSets=3 }])] };
        var result = Run(20,[Row(1),Row(2)],[t]).Prescription!;
        Assert.Equal(new[]{1,2},result.Movements.Select(x=>x.Dose.ExerciseId));
        Assert.Equal(5,result.Movements.Sum(x=>x.Dose.WorkingSets));
        Assert.Equal(993m,result.TotalSeconds);
        Assert.Equal(result.PreparationSeconds + result.Movements.Sum(m => m.TotalSeconds), result.TotalSeconds);
        Assert.Null(Run(20,[Row(1)],[t]).Prescription);
        Assert.Null(Run(14,[Row(1),Row(2)],[t]).Prescription);
    }

    [Fact]
    public void MissingTimingDoesNotMeanZeroAndTimedOrUnilateralWorkIsChargedOnce()
    {
        var timed = Dose(1,"hold") with { TimingMethod=ExerciseTimingMethod.Timed, RepsMin=null, RepsMax=null,
            SecondsPerRep=null, WorkSeconds=30, WorkingSets=2 };
        var t = Template(timed) with { CooldownSeconds=30,FinisherSeconds=30 };
        Assert.Equal(643.5m,Run(11,[Row(1,unilateral:true)],[t]).Prescription!.TotalSeconds);
        Assert.Null(Run(10,[Row(1)],[t with {PreparationSeconds=null}]).Prescription);
        Assert.Null(Run(10,[Row(1)],[Template(Dose(1) with { SecondsPerRep=null })]).Prescription);
        Assert.Null(Run(9,[Row(1,unilateral:true)],[Template(Dose(1))]).Prescription);
        Assert.Null(Run(10,[Row(1)],[Template(timed with {WorkSeconds=0})]).Prescription);
    }

    [Fact]
    public void AFailedFeasibilityPassIsNotNegativeProofAndCancellationIsNotAResult()
    {
        var broken = new ThrowingTemplates(Template(Dose(1)));
        Assert.Equal(SearchFailure,Run(10,[Row(1)],broken).Outcome);
        using var stop = new CancellationTokenSource(); stop.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => Run(10,[Row(1)],broken,caller:stop.Token));
        var kept = Run(10,[Row(1)],[Template(Dose(1))],10,optimization:stop.Token);
        Assert.Equal(Adapted,kept.Outcome);
        Assert.Equal(583.5m,kept.Prescription!.TotalSeconds);
    }

    [Fact]
    public void DirectSetCeilingKeepsDistinctSearchStatesAndDoesNotAdmitAnUnmappedMovement()
    {
        var rows = new[] { Row(1), Row(2,1), Row(3) };
        var t = Template() with {
            Floor = new("A",4,2,new Dictionary<string,int>{ ["first"]=2, ["last"]=2 }, TemplateVolumeFloorRule.ReviewedStatus),
            Slots = [new("first",[Dose(1),Dose(2)]), new("last",[Dose(3)])],
            DirectSetCeiling = 2, PrimaryMuscles = new Dictionary<int,string>{ [1]="A", [2]="B", [3]="A" }
        };
        var feasible = Run(30,rows,[t],30);
        Assert.Equal(new[] { 2,3 }, Assert.IsType<ReadyPrescription>(feasible.Prescription).Movements.Select(m=>m.Dose.ExerciseId));
        Assert.Equal(NoFit,Run(30,rows,[t with { PrimaryMuscles = new Dictionary<int,string>{ [1]="A", [3]="A" } }],30).Outcome);
    }

    [Fact]
    public void V2ProjectionUsesReviewedSlotAndExactCadenceRatherThanRoundedDisplayEstimate()
    {
        const string name = "MC-FB-2D-A";
        var evidence = ReadyWorkoutInputResolverTests.Evidence() with { ProvenFloorTemplateIds = new HashSet<string>{name} };
        var row = Row(1,1);
        var data = new WorkoutGenerationInputV2(new(2026,1,5),"UTC",new(1990,1,1),
            MuscleCuties.Core.Domain.Health.PregnancyStatus.No,
            MuscleCuties.Core.Models.Enums.Users.TrainingExperienceLevel.Beginner,0,false,
            MuscleCuties.Core.Models.Enums.Users.UserGoal.MaintainHealth,TrainingFocus.Balanced,StrengthStyleV2.GeneralStrength,
            new HashSet<WorkoutActivityType>{GeneralStrength},new HashSet<DayOfWeek>(),new Dictionary<WorkoutActivityType,int>(),
            Equipment.Bodyweight,new HashSet<ExerciseEquipmentKind>{Bodyweight},[
                new(1,"fixture",MovementPattern.SquatPattern,[],new HashSet<ExerciseEquipmentKind>{Bodyweight},
                    new HashSet<MuscleCuties.Core.Models.Enums.Users.TrainingExperienceLevel>{MuscleCuties.Core.Models.Enums.Users.TrainingExperienceLevel.Beginner},
                    InjuryFlag.None,true,false,true,1,3,null,SupportedTimingMethods:new HashSet<ExerciseTimingMethod>{ExerciseTimingMethod.StraightSets})]);
        var floors = new Dictionary<string,TemplateVolumeFloor>{[name]=new(name,2,1,
            new Dictionary<string,int>{["knee-dominant"]=2},TemplateVolumeFloorRule.ReviewedStatus)};
        var slots = new Dictionary<string,IReadOnlySet<int>>{[name+"|knee-dominant"]=new HashSet<int>{1}};
        ReadyWorkoutDecision Preview(int minutes) => ReadyWorkoutMinimumSearch.Decide(
            ReadyWorkoutInputResolver.Resolve(new(MaximumMinutes:minutes),evidence,new()), evidence, [row],
            WorkoutGenerationEngineV2.ReadyStrengthTemplates(data,floors,slots,0,0));
        // 5-minute preparation + 1 setup + 0.5 transition + 1.25 warm-up + 1.2 work + 2 rest, with 5% uncertainty.
        Assert.Equal(NoFit,Preview(0).Outcome);
        Assert.Equal(NoFit,Preview(11).Outcome);
        Assert.Equal(674.85m,Preview(12).Prescription!.TotalSeconds);
        Assert.Equal("ViewSequence", Preview(12).NextAction);
        slots.Clear();
        Assert.Equal(NoFit,Preview(12).Outcome);
    }

    [Fact]
    public void IfTimeIsUnknownKeepTheMinimumAndIfKnownImproveOnlyWithinItsBudget()
    {
        var template = Template(Dose(1)) with { Slots=[new("s",[Dose(1)]),new("t",[Dose(2)])] };
        var rows = new[]{Row(1),Row(2)};
        Assert.Single(Run(null,rows,[template],budget:20).Prescription!.Movements);
        Assert.Single(Run(10,rows,[template],budget:20).Prescription!.Movements);
        var improved = Run(20,rows,[template],budget:20).Prescription!;
        Assert.Equal(2,improved.Movements.Count);
        Assert.Equal(867m,improved.TotalSeconds);
    }

    [Fact]
    public void TwoReviewedTimingVariantsCanShareATemplate()
    {
        var shortForm = Template(Dose(1));
        var longForm = shortForm with { VariantId="with-finisher", FinisherSeconds=120 };
        Assert.Equal(583.5m,Run(10,[Row(1)],[longForm,shortForm]).Prescription!.TotalSeconds);
        Assert.Equal(583.5m,Run(10,[Row(1)],[shortForm,longForm]).Prescription!.TotalSeconds);
    }

    [Fact]
    public void OptimizingDoesNotCrossReviewedSessionCeilings()
    {
        var a = Template(Dose(1)) with { Slots=[new("s",[Dose(1)]),new("t",[Dose(2)])] };
        Assert.Single(Run(30,[Row(1),Row(2)],[a with {MaximumExercises=1}],20).Prescription!.Movements);
        Assert.Single(Run(30,[Row(1),Row(2)],[a with {MaximumWorkingSets=3}],20).Prescription!.Movements);
        Assert.Null(Run(30,[Row(1)],[a with {MaximumWorkingSets=1}],20).Prescription);
    }

    private sealed class ThrowingTemplates(ReadyTemplate first) : IReadOnlyList<ReadyTemplate>
    {
        public int Count => 2;
        public ReadyTemplate this[int i] => i == 0 ? first : throw new InvalidOperationException();
        public IEnumerator<ReadyTemplate> GetEnumerator() { yield return first; throw new InvalidOperationException(); }
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
