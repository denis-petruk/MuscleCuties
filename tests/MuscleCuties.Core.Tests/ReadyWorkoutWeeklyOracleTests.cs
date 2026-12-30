using MuscleCuties.Core.Domain.Workout.Planning;
using MuscleCuties.Core.Domain.Workout.Planning.V2;
using MuscleCuties.Core.Models.Enums.Workout;
using static MuscleCuties.Core.Domain.Workout.Planning.ReadyWorkoutOutcome;
using static MuscleCuties.Core.Tests.WeeklyFixture;

namespace MuscleCuties.Core.Tests;

// Synthetic producer adapter. The independent oracle below never asks the production solver,
// eligibility tables or timing calculator what should fit.
internal static class WeeklyFixture
{
    internal const string A = "MC-FB-2D-A", B = "MC-FB-2D-B";
    internal static ReadyDose Dose(int id, int cadence = 3, string version = "two") =>
        new(id,version,ExerciseTimingMethod.StraightSets,2,8,12,cadence,null,120,1,60,3,
            SessionLoadStatusV2.BodyweightZeroAddedLoad,0);
    internal static ReadyTemplate Day(string name, ReadySlot[] slots, int prep = 300) =>
        new(new(name,2*slots.Length,slots.Length,slots.ToDictionary(s=>s.Id,_=>2),
                TemplateVolumeFloorRule.ReviewedStatus),
            WorkoutActivityType.GeneralStrength,prep,0,0,slots);
    internal static ReadyWeeklyDecision Solve(IEnumerable<ReadyTemplate> days, IEnumerable<int> ids,
        IReadOnlyDictionary<int,string> groups, ReadyWorkoutWeeklySearch.Work work, int? minutes = null,
        IReadOnlySet<int>? excluded = null, CancellationToken ct = default)
    {
        var list=ids.ToArray();
        var e=ReadyWorkoutInputResolverTests.Evidence() with { ProvenFloorTemplateIds=new HashSet<string>{A,B},
            MatchedReviewExerciseIds=list.ToHashSet(), ReviewedExerciseConditions=list.ToDictionary(id=>id,_=>"review") };
        var input=ReadyWorkoutInputResolver.Resolve(new(MaximumMinutes:minutes,ExcludedExerciseIds:excluded),e,new()).Inputs!;
        var rows=list.Select(id=>new StrengthExerciseCatalogEntry("fictional",new(id,"review",MovementPattern.SquatPattern,
            new HashSet<ExerciseEquipmentKind>{ExerciseEquipmentKind.Bodyweight},new HashSet<ActivityExperience>{ActivityExperience.Beginner},
            new HashSet<ActivityDemandTag>(),true,true,new HashSet<ActivityDemandTag>(),
            new HashSet<ExerciseTimingMethod>{ExerciseTimingMethod.StraightSets},1,new HashSet<int>(),InjuryFlag.None,
            UnilateralDoublesTime:false),[])).ToArray();
        return ReadyWorkoutWeeklySearch.Decide(input,e,rows,days,groups,work,ct);
    }
}

public sealed class ReadyWorkoutWeeklyOracleTests
{
    // Grid v2: two independent pull masks (bit 0 = ordinary, bit 1 = slower alternate),
    // four policies, two overheads, two input orders. Slot 3 always offers the already-used
    // knee ID as a trap. 338 seconds + 3*359.1 + 384.3 == 1800 seconds (30 min);
    // 339 seconds exceeds it.
    private enum Policy { Open, ExcludeLong, ExcludeCheap, MissingLongGroup }
    private sealed record Scenario(int MaskA, int MaskB, Policy Rule, int Prep);
    private static decimal MovementSeconds(int cadence, int workingSets = 2) =>
        (1m + 0.5m + 1m + workingSets * 12m * cadence / 60m + (workingSets - 1) * 120m / 60m) * 1.05m * 60m;
    private sealed record DayWitness(string Template, int Pull)
    {
        internal decimal Seconds(int prep) => prep + 3*MovementSeconds(3) + (Pull==5?MovementSeconds(4):MovementSeconds(3));
    }

    private static List<DayWitness[]> Truth(Scenario c, bool ignoreTime = false)
    {
        IEnumerable<DayWitness> Allowed(string name,int mask)
        {
            // Cartesian enumeration, including omissions. First three mandatory slots have
            // one named choice; the last may collide with the first or be explicitly excluded.
            int?[] pulls=[null,1,.. ((mask&1)!=0?new int?[]{4}:[]),.. ((mask&2)!=0?new int?[]{5}:[])];
            foreach(var knee in new int?[]{null,1})
            foreach(var hip in new int?[]{null,2})
            foreach(var push in new int?[]{null,3})
            foreach(var pull in pulls)
            {
                int?[] choices=[knee,hip,push,pull];
                var used=choices.OfType<int>().ToArray();
                if (choices.Any(id=>!id.HasValue) || used.Distinct().Count()!=4 || used.Length*2<8 ||
                    c.Rule==Policy.ExcludeCheap && used.Contains(4) || c.Rule==Policy.ExcludeLong && used.Contains(5)) continue;
                var day=new DayWitness(name,pull!.Value);
                if (ignoreTime || day.Seconds(c.Prep)<=1800) yield return day;
            }
        }
        var a=Allowed(A,c.MaskA).ToArray();
        var b=Allowed(B,c.MaskB).ToArray();
        List<DayWitness[]> answer=[[]];
        answer.AddRange(a.Concat(b).Select(day=>new[]{day}));
        foreach(var first in a)
        foreach(var second in b)
        {
            int[] ids=[1,2,3,first.Pull,1,2,3,second.Pull];
            var groups=ids.Select(id=>id==5 ? (c.Rule==Policy.MissingLongGroup?null:"G2") : "G1").ToArray();
            if (ids.Length*2<=12 || groups.All(g=>g is not null) && groups.GroupBy(g=>g).All(g=>g.Count()*2<=12))
                answer.Add([first,second]);
        }
        return answer;
    }

    private static ReadyWeeklyDecision Dispatch(Scenario c, bool reverse, ReadyWorkoutWeeklySearch.Work? meter=null,
        CancellationToken ct=default)
    {
        ReadyTemplate Template(string name,int mask)
        {
            List<ReadyDose?> pulls=[Dose(1)];
            if ((mask&1)!=0) pulls.Add(Dose(4));
            if ((mask&2)!=0) pulls.Add(Dose(5,4));
            ReadySlot[] slots=[new("0",[Dose(1)]),new("1",[Dose(2)]),new("2",[Dose(3)]),
                new("3",reverse?pulls.AsEnumerable().Reverse():pulls)];
            return Day(name,reverse?slots.Reverse().ToArray():slots,c.Prep);
        }
        var days=new[]{Template(A,c.MaskA),Template(B,c.MaskB)};
        int[] ids=[1,2,3,4,5];
        var groups=ids.Where(id=>id!=5 || c.Rule!=Policy.MissingLongGroup).ToDictionary(id=>id,id=>id==5?"G2":"G1");
        return Solve(reverse?days.Reverse():days,reverse?ids.Reverse():ids,groups,meter??new(),30,
            c.Rule switch {Policy.ExcludeLong=>new HashSet<int>{5},Policy.ExcludeCheap=>new HashSet<int>{4},_=>null},ct);
    }

    private static bool Matches(Scenario c,DayWitness w,ReadyPrescription p)
    {
        if(p.TemplateId!=w.Template || p.Activity!=WorkoutActivityType.GeneralStrength ||
           p.PreparationSeconds!=c.Prep || p.CooldownSeconds!=0 || p.FinisherSeconds!=0 ||
           p.TotalSeconds!=w.Seconds(c.Prep) || p.Movements.Count!=4) return false;
        int[] ids=[1,2,3,w.Pull];
        return ids.Select((id,i)=>p.Movements.Count(m=>m.SlotId==i.ToString(CultureInfo.InvariantCulture) &&
            m.Dose==Dose(id,id==5?4:3) && m.SetupMinutes==1 && m.Sides==1 &&
            m.TotalSeconds==MovementSeconds(id==5?4:3))==1).All(ok=>ok);
    }

    private static (bool Miss,bool Invalid,bool FalseFit,bool OverCap) Compare(Scenario c,List<DayWitness[]> truth,ReadyWeeklyDecision result)
    {
        int count=truth.Max(x=>x.Length);
        bool presented=result.Sessions.Count>0 || result.Outcome is Ready or Adapted;
        bool matches=Truth(c,ignoreTime:true).Any(w=>w.Length==result.Sessions.Count &&
            w.Zip(result.Sessions).All(z=>Matches(c,z.First,z.Second)));
        bool over=result.Sessions.Any(p=>p.TotalSeconds>1800 || c.Prep+p.Movements.Sum(m=>m.Dose.ExerciseId==5?MovementSeconds(4):MovementSeconds(3))>1800);
        bool accepted=result.Outcome is Ready or Adapted && result.NextAction=="ViewSequence" &&
            result.Sessions.Count==count && matches && !over;
        return (count>0 && !accepted,presented && (result.Sessions.Count==0 || !matches),count==0 && presented,over);
    }

    [Fact]
    public void CompleteSmallWeeklyGridUsesIndependentCardinalityAndContent()
    {
        int[] expected=new int[3], observed=new int[3], errors=new int[4];
        foreach(int a in Enumerable.Range(0,4))
        foreach(int b in Enumerable.Range(0,4))
        foreach(var rule in Enum.GetValues<Policy>())
        foreach(int prep in new[]{338,339})
        {
            var c=new Scenario(a,b,rule,prep);
            var truth=Truth(c);
            int max=truth.Max(x=>x.Length);
            string? signature=null;
            foreach(bool reverse in new[]{false,true})
            {
                expected[max]++; // Before dispatch. Faults, invalid witnesses and reductions cannot remove a positive.
                var result=Dispatch(c,reverse);
                var (miss,invalid,falseFit,over)=Compare(c,truth,result);
                if(miss) errors[0]++; if(invalid) errors[1]++; if(falseFit) errors[2]++; if(over) errors[3]++;
                observed[result.Sessions.Count]++;
                if(max==0) Assert.Equal((NoFit,"ViewConstraints"),(result.Outcome,result.NextAction));
                Assert.Equal(truth.Where(w=>w.Length==max).Min(w=>w.Sum(d=>d.Seconds(prep))),result.Sessions.Sum(p=>p.TotalSeconds));
                var key=$"{result.Outcome}/{result.NextAction}/{string.Join(',',result.Reasons)}/"+
                    string.Join(';',result.Sessions.Select(p=>$"{p.TemplateId}:{p.TotalSeconds}:{string.Join(',',p.Movements.Select(m=>m.Dose.ExerciseId))}"));
                if(signature is not null) Assert.Equal(signature,key);
                signature=key;
            }
        }
        // Hand-derived 2/1/0 across both orders: open 8/46/10, exclude-long 0/48/16,
        // exclude-cheap 8/16/40, no long attribution 0/54/10. Not from the solver.
        Assert.Equal(new[]{76,164,16},expected);
        Assert.Equal(expected,observed);
        Assert.Equal(new[]{0,0,0,0},errors);
    }

    [Fact]
    public void SingleFallbackMatchesOrderedExhaustiveChoicesNotJustFirstSingleton()
    {
        // IDs 1 and 2 have two sets each (359.1s); 3 and 4 have four sets with equal cost.
        // Four sets need (8.5 + 0.8*cadence) * 1.05 minutes including setup, transition, warmup and rests.
        foreach (int cadence in new[]{1,3,5})
        foreach (bool singles in new[]{false,true})
        foreach (bool reverse in new[]{false,true})
        foreach (int laterOverhead in new[]{61,60,59})
        {
            int[] ids=[1,2,3,4];
            var options=singles?new[]{Dose(1),Dose(3,cadence) with {WorkingSets=4},
                Dose(4,cadence) with {WorkingSets=4}}:[Dose(1)];
            ReadySlot[] slots=[new("a",reverse?options.Reverse():options),new("b",[Dose(2)])];
            var day=Day(A,reverse?slots.Reverse().ToArray():slots,60);
            day=day with { Floor=day.Floor with {MinimumExercises=1,MinimumWorkingSets=4,
                MinimumSetsBySlotId=slots.ToDictionary(s=>s.Id,_=>0)} };
            var later=day with {VariantId="z",PreparationSeconds=laterOverhead};
            var truth=(from overhead in new[]{60,laterOverhead}
                       from first in (singles?new[]{1,3,4,0}:new[]{1,0})
                       from second in new[]{2,0}
                       where (first==1?2:first==0?0:4)+(second==2?2:0)>=4
                       let seconds=overhead+(first switch {0=>0,1=>MovementSeconds(3),_=>MovementSeconds(cadence,4)})+(second==2?MovementSeconds(3):0)
                       orderby seconds
                       select (seconds, moves:new[]{first,second}.Where(id=>id!=0).ToArray())).First();
            var result=Solve(reverse?[later,day]:[day,later],ids,ids.ToDictionary(id=>id,id=>"group"),new());
            var winner=Assert.Single(result.Sessions);
            Assert.Equal(truth.seconds,winner.TotalSeconds);
            Assert.Equal(truth.moves,winner.Movements.Select(m=>m.Dose.ExerciseId));
        }
    }

    [Fact]
    public void CorruptedWitnessesAndIncompleteProofCannotPassTheOracle()
    {
        var c=new Scenario(3,3,Policy.Open,338);
        var truth=Truth(c);
        var good=Dispatch(c,false);
        var p=good.Sessions[0]; var q=good.Sessions[1];
        Assert.True(Compare(c,truth,good with {Sessions=[p]}).Miss);
        Assert.True(Compare(c,truth,good with {Sessions=[q,p]}).Invalid);
        var moves=p.Movements.ToArray();
        moves[3]=moves[3] with {Dose=moves[0].Dose};
        var invalid=Compare(c,truth,good with {Sessions=[p with {Movements=moves},q]});
        Assert.True(invalid.Miss && invalid.Invalid);
        Assert.True(Compare(c,truth,good with {Sessions=[p with {Movements=p.Movements.Take(3).ToArray()},q]}).Invalid);
        var noEvidence=c with {Rule=Policy.MissingLongGroup};
        Assert.True(Compare(noEvidence,Truth(noEvidence),good).Invalid);
        var excluded=c with {Rule=Policy.ExcludeLong};
        Assert.True(Compare(excluded,Truth(excluded),good).Invalid);
        var tooLong=c with {Prep=339};
        Assert.True(Compare(tooLong,Truth(tooLong),good).OverCap); // reported total still claims 1620
        var empty=c with {MaskA=0,MaskB=0};
        Assert.True(Compare(empty,Truth(empty),good).FalseFit);
        var fault=Dispatch(c,false,new(maxAttempts:1));
        Assert.Equal((SearchFailure,"Retry"),(fault.Outcome,fault.NextAction));
        Assert.Equal(["WeeklyFeasibilityWorkBoundExceeded"],fault.Reasons);
        Assert.Empty(fault.Sessions); Assert.True(Compare(c,truth,fault).Miss);
        Assert.ThrowsAny<OperationCanceledException>(()=>Dispatch(c,false,ct:new CancellationToken(true)));
    }
}
