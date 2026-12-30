using F = MuscleCuties.Core.Tests.WeeklyFixture;
using MuscleCuties.Core.Domain.Workout.Planning;
using MuscleCuties.Core.Domain.Workout.Planning.V2;
using MuscleCuties.Core.Models.Enums.Workout;
using static MuscleCuties.Core.Domain.Workout.Planning.ReadyWorkoutOutcome;

namespace MuscleCuties.Core.Tests;

public sealed class ReadyWorkoutWeeklySearchTests(Xunit.Abstractions.ITestOutputHelper output)
{
    private static readonly string[] Templates = ["MC-FB-2D-A","MC-FB-2D-B"];
    private static readonly int[] Ids = [1,2,3,4,5];
    private static ReadyDose Dose(int id) => new(id,"two",ExerciseTimingMethod.StraightSets,2,8,12,id==5?4:3,
        null,120,1,60,3,SessionLoadStatusV2.BodyweightZeroAddedLoad,0);
    private static ReadyTemplate Day(string name) => new(new(name,8,4,new Dictionary<string,int>
        {["hip"]=2,["knee"]=2,["push"]=2,["pull"]=2},TemplateVolumeFloorRule.ReviewedStatus),
        WorkoutActivityType.GeneralStrength,300,0,0,[new("knee",[Dose(1)]),new("hip",[Dose(2)]),
            new("push",[Dose(3)]),new("pull",[Dose(4),Dose(5)])]);
    private static ReadyWeeklyDecision Run(IEnumerable<ReadyTemplate> days, IReadOnlySet<int>? excluded=null,
        bool reverse=false,bool unknown=false,ReadyWorkoutWeeklySearch.Work? work=null,CancellationToken ct=default)
    {
        var evidence = ReadyWorkoutInputResolverTests.Evidence() with { ProvenFloorTemplateIds=Templates.ToHashSet(),
            MatchedReviewExerciseIds=Ids.ToHashSet(), ReviewedExerciseConditions=Ids.ToDictionary(x=>x,_=>"review") };
        var input = ReadyWorkoutInputResolver.Resolve(new(ExcludedExerciseIds:excluded),evidence,new()).Inputs!;
        var rows = Ids.Select(id => new StrengthExerciseCatalogEntry("fictional",new(id,"review",MovementPattern.SquatPattern,
            new HashSet<ExerciseEquipmentKind>{ExerciseEquipmentKind.Bodyweight},new HashSet<ActivityExperience>{ActivityExperience.Beginner},
            new HashSet<ActivityDemandTag>(),true,true,new HashSet<ActivityDemandTag>(),
            new HashSet<ExerciseTimingMethod>{ExerciseTimingMethod.StraightSets},1,new HashSet<int>(),InjuryFlag.None,
            UnilateralDoublesTime:false),[])).ToArray();
        if (reverse) days=days.Reverse().Select(d=>d with {Slots=d.Slots.Reverse()
            .Select(s=>s with {Options=s.Options.Reverse()}).ToArray()});
        return ReadyWorkoutWeeklySearch.Decide(input,evidence,reverse ? rows.Reverse().ToArray() : rows,days,
            Ids.Where(id=>id!=4 || !unknown).ToDictionary(id=>id,id=>id==5?"G2":"G1"),work??new(),ct);
    }

    [Fact]
    public void ChooseCompatiblePairBeforeLocalCostAndRetainExactTimingUnderPermutations()
    {
        foreach(var reverse in new[]{false,true})
        foreach(var unknown in new[]{false,true})
        foreach(var excludeCheap in new[]{false,true})
        {
            var result=Run(Templates.Select(Day),excludeCheap?new HashSet<int>{4}:null,reverse,unknown);
            Assert.Equal(Adapted,result.Outcome); Assert.Equal("ViewSequence",result.NextAction);
            Assert.Equal(Templates,result.Sessions.Select(s=>s.TemplateId));
            foreach(var session in result.Sessions)
            {
                Assert.Equal(1761.6m,session.TotalSeconds);
                Assert.Equal(session.PreparationSeconds + session.Movements.Sum(m => m.TotalSeconds), session.TotalSeconds);
                Assert.Equal(new[]{1,2,3,5},session.Movements.Select(m=>m.Dose.ExerciseId).Order());
                Assert.All(session.Movements,m=>Assert.Equal(2,m.Dose.WorkingSets));
            }
        }
        var single=Run(Templates.Select(Day),new HashSet<int>{5});
        Assert.Equal("ViewSequence",single.NextAction);
        Assert.Equal(new[]{"DefaultsApplied","WeeklySequenceReduced"},single.Reasons);
        Assert.Equal(1736.4m,Assert.Single(single.Sessions).TotalSeconds);
        var none=Run(Templates.Select(Day),new HashSet<int>{4,5});
        Assert.Equal(NoFit,none.Outcome); Assert.Equal("ViewConstraints",none.NextAction); Assert.Empty(none.Sessions);
    }

    [Fact]
    public void ExhaustionWithAnAlreadyFeasibleSingleIsNotACompletedProof()
    {
        var d=Day(Templates[0]);
        var single=d with {Floor=d.Floor with {MinimumWorkingSets=2, MinimumExercises=1,
            MinimumSetsBySlotId=new Dictionary<string,int>{{"s",2}}},Slots=[new("s",[Dose(4)])]};
        var meter=new ReadyWorkoutWeeklySearch.Work(maxAttempts:2);
        // Two attempts (choice, omitted choice) suffice to verify the first variant. The next
        // variant is still pending; the incumbent single must not escape as a completed result.
        var run=Run([single,single with {VariantId="z"}],work:meter);
        Assert.Equal(SearchFailure,run.Outcome); Assert.Equal("Retry",run.NextAction);
        Assert.Equal(new[]{"WeeklyFeasibilityWorkBoundExceeded"},run.Reasons); Assert.Empty(run.Sessions);
        Assert.Equal(2,meter.Attempts);
        using var stop=new CancellationTokenSource(); stop.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(()=>Run([single],ct:stop.Token));
    }

    [Fact]
    public void DenseSingleOnlyReviewedFloorFindsARealSessionUnderTheSharedBudget()
    {
        var ids=Enumerable.Range(1,40).ToArray();
        var slots=Enumerable.Range(0,5).Select(i=>new ReadySlot($"s{i}",
            ids.Skip(i*8).Take(8).Select(id=>F.Dose(id)))).ToArray();
        var day=F.Day(F.A,slots);
        day=day with { Floor=day.Floor with { MinimumExercises=1, MinimumWorkingSets=2,
            MinimumSetsBySlotId=slots.ToDictionary(s=>s.Id,_=>0) } };
        var work=new ReadyWorkoutWeeklySearch.Work();
        var result=F.Solve([day],ids,Groups(ids),work);
        Assert.Equal((Adapted,"ViewSequence"),(result.Outcome,result.NextAction));
        var session=Assert.Single(result.Sessions);
        Assert.Equal(659.1m,session.TotalSeconds);
        Assert.Equal(session.PreparationSeconds + session.Movements.Sum(m => m.TotalSeconds), session.TotalSeconds);
        Assert.Equal(("s0",F.Dose(1)),(Assert.Single(session.Movements).SlotId,session.Movements[0].Dose));
        // Five depths, each retains all singleton prefixes plus the empty prefix.
        Assert.Equal(126,work.Records); // descriptor + seed + 9+17+25+33+40 (final empty is illegal)
        Assert.Equal(805,work.Attempts); // 40 singleton probes + (1+9+17+25+33)*9
    }

    private static IReadOnlyDictionary<int,string> Groups(params int[] ids) => ids.ToDictionary(id=>id,id=>$"G{id}");
    private static void AssertBound(ReadyWeeklyDecision result)
    {
        Assert.Equal((SearchFailure,"Retry"),(result.Outcome,result.NextAction));
        Assert.Equal(["WeeklyFeasibilityWorkBoundExceeded"],result.Reasons);
        Assert.Empty(result.Sessions);
    }
    private static void AssertPair(ReadyWeeklyDecision result)
    {
        Assert.Equal((Adapted,"ViewSequence"),(result.Outcome,result.NextAction));
        Assert.Equal(Templates,result.Sessions.Select(p=>p.TemplateId));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DenseDisjointEightToTheEighthNeedsTwoLongPullsWithin128Attempts(bool reverse)
    {
        // 4 mandatory slots on each of two days, 8 disjoint choices per slot.
        var ids=Enumerable.Range(1,64).ToArray();
        var groups=ids.ToDictionary(id=>id,id=>id is 32 or 64?"G2":"G1");
        ReadyTemplate MakeDay(int day)
        {
            var slots=Enumerable.Range(0,4).Select(s=>{
                var options=Enumerable.Range(1+32*day+8*s,8).Select(id=>F.Dose(id,id is 32 or 64?4:3));
                return new ReadySlot($"s{s}",reverse?options.Reverse():options);
            });
            return F.Day(Templates[day],(reverse?slots.Reverse():slots).ToArray());
        }
        var work=new ReadyWorkoutWeeklySearch.Work();
        var templates=new[]{MakeDay(0),MakeDay(1)};
        var result=F.Solve(reverse?templates.Reverse():templates,reverse?ids.Reverse():ids,groups,work);
        AssertPair(result);
        for(int day=0;day<2;day++)
        {
            var session=result.Sessions[day];
            Assert.Equal(1761.6m,session.TotalSeconds);
            Assert.Equal(session.PreparationSeconds + session.Movements.Sum(m => m.TotalSeconds), session.TotalSeconds);
            Assert.Equal(new[]{1,9,17,32}.Select(i=>i+32*day),session.Movements.Select(m=>m.Dose.ExerciseId));
            Assert.All(session.Movements,m=>Assert.Equal(2,m.Dose.WorkingSets));
        }
        Assert.Equal(64,work.Rows);
        Assert.InRange(work.Attempts,1,128); // This fixture only; no general time or transition promise.
        output.WriteLine($"dense raw=16777216 reverse={reverse} rows={work.Rows} records={work.Records} attempts={work.Attempts}");
    }

    [Theory]
    [InlineData(16)]
    [InlineData(17)]
    public void VariantPairAdmissionStopsAtFirstExcessWithoutReadingRejectedOptions(int bCount)
    {
        int seen=0;
        IEnumerable<ReadyTemplate> Make()
        {
            yield return F.Day(F.A,[new("s",[F.Dose(1)])]);
            for(int i=0;i<bCount;i++)
            {
                seen++;
                yield return F.Day(F.B,[new("s",i<16?[F.Dose(2)]:Unreachable())]) with {VariantId=$"v{i:D2}"};
            }
            if(bCount>16) throw new InvalidOperationException("read past first excess pair");
        }
        var work=new ReadyWorkoutWeeklySearch.Work();
        var result=F.Solve(Make(),[1,2],Groups(1,2),work);
        Assert.Equal(bCount,seen);
        Assert.Equal(17,work.Rows); // A once, each of 16 B variants once.
        if(bCount==16)
        {
            AssertPair(result);
            Assert.Equal(16*5,work.Attempts); // choice/omission on each day plus boundary, shared across pairs
        }
        else { AssertBound(result); Assert.Equal(0,work.Attempts); }
    }

    private static IEnumerable<ReadyDose?> Unreachable()
    {
        yield return Throw();
        static ReadyDose? Throw() => throw new InvalidOperationException("read options of an excluded variant");
    }

    [Theory]
    [InlineData(8)]
    [InlineData(9)]
    public void SlotsCountAcrossThePairBeforeReadingAnOverLimitVariant(int bSlots)
    {
        ReadyTemplate Slots(string name,int count,bool overflow=false) => F.Day(name,Enumerable.Range(1,count)
            .Select(i=>new ReadySlot($"s{i}",overflow?Unreachable():[F.Dose(i)])).ToArray());
        int[] ids=Enumerable.Range(1,9).ToArray();
        var work=new ReadyWorkoutWeeklySearch.Work();
        var result=F.Solve([Slots(F.A,8),Slots(F.B,bSlots,bSlots>8)],ids,Groups(ids),work);
        if(bSlots==8)
        {
            AssertPair(result);
            Assert.All(result.Sessions,s=>Assert.Equal(8,s.Movements.Count));
            Assert.Equal(16,work.Rows);
        }
        else { AssertBound(result); Assert.Equal(8,work.Rows); Assert.Equal(0,work.Attempts); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DuplicatedAndRejectedProducerRowsCountBeforeFiltering(bool overflow)
    {
        int reads=0;
        IEnumerable<ReadyDose?> Rows(int id,int count)
        {
            for(int i=0;i<count;i++)
            {
                reads++;
                yield return i%2==0?F.Dose(id):null;
            }
            if(overflow && id==2) throw new InvalidOperationException("enumerated after the overflow sentinel");
        }
        var work=new ReadyWorkoutWeeklySearch.Work();
        var result=F.Solve([F.Day(F.A,[new("s",Rows(1,512))]),F.Day(F.B,[new("s",Rows(2,overflow?513:512))])],
            [1,2],Groups(1,2),work);
        Assert.Equal(overflow?1025:1024,reads);
        Assert.Equal(1024,work.Rows);
        if(overflow) { AssertBound(result); Assert.Equal(0,work.Attempts); }
        else { AssertPair(result); Assert.Equal(5,work.Attempts); }
    }

    // Different cadence gives a distinct duration. Distinct named equal-cost doses are real
    // alternatives with the same frontier key: they must still count as attempted transitions.
    private static ReadySlot Choices(string slot,int id,int count,bool distinctCost) =>
        new(slot,Enumerable.Range(1,count).Select(i=>F.Dose(id,distinctCost?i:3,$"v{i:D3}")));

    [Theory]
    [InlineData(19,429,8192)]
    [InlineData(21,388,8193)]
    public void RetainedRecordsAreCumulativeAndTheFirstExcessFailsClosed(int m,int n,int unrestricted)
    {
        // 2 descriptors + 1 seed + m day-A + m boundary + m*n day-B records.
        Assert.Equal(unrestricted,3+2*m+m*n);
        var work=new ReadyWorkoutWeeklySearch.Work();
        var result=F.Solve([F.Day(F.A,[Choices("s",1,m,true)]),F.Day(F.B,[Choices("s",2,n,true)])],
            [1,2],Groups(1,2),work);
        Assert.Equal(8192,work.Records);
        Assert.Equal(m+n,work.Rows);
        Assert.InRange(work.Attempts,1,131071);
        if(unrestricted==8192) AssertPair(result); else AssertBound(result);
    }

    [Theory]
    [InlineData(255,240,13,2,131072)]
    [InlineData(256,498,10,1,131073)]
    public void AttemptBoundaryCountsOmissionsDuplicatesAndAllVariantSearches(int m,int n,int k,int variants,int unrestricted)
    {
        // Per pair: (m+1) first choices, m*(n+1) for A slot 2, m boundary attempts,
        // m*(k+1) for B. All rows fit admission; final records remain far below 8192.
        Assert.Equal(unrestricted,variants*(1+m*(n+k+4)));
        var a=F.Day(F.A,[Choices("0",1,m,true),Choices("1",2,n,false)]);
        var bs=Enumerable.Range(0,variants).Select(i=>F.Day(F.B,[Choices("0",3,k,false)]) with {VariantId=$"b{i}"});
        var work=new ReadyWorkoutWeeklySearch.Work();
        var result=F.Solve(bs.Prepend(a),[1,2,3],Groups(1,2,3),work);
        Assert.Equal(m+n+k*variants,work.Rows);
        Assert.Equal(131072,work.Attempts);
        Assert.InRange(work.Records,1,8191);
        if(unrestricted==131072) AssertPair(result); else AssertBound(result);
    }
}
