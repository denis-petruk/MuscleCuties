using MuscleCuties.Core.Domain.Workout.Planning;
using MuscleCuties.Core.Domain.Workout.Planning.V2;
using MuscleCuties.Core.Models.Enums.Workout;
using static MuscleCuties.Core.Domain.Workout.Planning.ReadyWorkoutOutcome;
using static MuscleCuties.Core.Domain.Workout.Planning.ReadyFieldState;
using static MuscleCuties.Core.Domain.Workout.Planning.ExerciseEquipmentKind;
using static MuscleCuties.Core.Models.Enums.Workout.WorkoutActivityType;

namespace MuscleCuties.Core.Tests;

internal static class ReadyWorkoutOracleCases
{
    internal static readonly DateOnly Monday = new(2026,1,5);
    internal const int KnownPositive = 428, KnownNegative = 1492;
    internal enum Policy { Open, OnlyLast, PainAndUnreviewed, InjuryAndMachine, AllBlocked }
    internal sealed record Case(int[] Order, Policy Restriction, bool Pair, int? Cap)
    {
        internal string Key => $"{string.Concat(Order)}:{(int)Restriction}:{(Pair?1:0)}:{Cap?.ToString(CultureInfo.InvariantCulture) ?? "-"}";
    }

    // Enumeration v1: all ordered subsets of three identities, including the empty catalog; no PRNG.
    internal static IEnumerable<Case> DatedGrid()
    {
        foreach (var order in Orders([]))
        foreach (var policy in Enum.GetValues<Policy>())
        foreach (var pair in new[] {false,true})
        foreach (var cap in new int?[] {null,0,6,7,8,9,10,11,12,13,14,15})
            yield return new(order,policy,pair,cap);
        static IEnumerable<int[]> Orders(int[] prefix)
        {
            yield return prefix;
            foreach (int id in new[] {1,2,3}.Except(prefix))
                foreach (var row in Orders([..prefix,id])) yield return row;
        }
    }

    // Independently costed fictional ingredients. No resolver, timing rule, selection helper or search is used
    // by the oracle. An identity with multiple doses is still only one exercise.
    internal sealed record Ingredient(ReadyDose Dose, decimal Setup, int Sides, decimal Seconds);
    private static readonly Ingredient[] Ingredients =
    [
        new(new(1,"basic",ExerciseTimingMethod.StraightSets,2,8,10,3,null,15,1,15,3,SessionLoadStatusV2.BodyweightZeroAddedLoad,0),0,1,126),  // (0+0.5+0.25+1+0.25)*1.05*60
        new(new(1,"plus", ExerciseTimingMethod.StraightSets,3,8,10,3,null,15,1,15,3,SessionLoadStatusV2.BodyweightZeroAddedLoad,0),0,1,173.25m), // (0.5+0.25+1.5+0.5)*1.05*60
        new(new(2,"hold", ExerciseTimingMethod.Timed,2,null,null,null,20,30,1,20,3,SessionLoadStatusV2.BodyweightZeroAddedLoad,0),0.5m,2,199.4999994m), // rounded components then 5%
        new(new(3,"last", ExerciseTimingMethod.StraightSets,2,8,12,5,null,60,1,60,3,SessionLoadStatusV2.BodyweightZeroAddedLoad,0),1,1,346.5m)  // (1+0.5+1+2+1)*1.05*60
    ];

    internal sealed record Witness(Ingredient A, Ingredient? B)
    {
        internal decimal Seconds => 300 + A.Seconds + (B?.Seconds ?? 0);
        internal bool Matches(IReadOnlyList<ReadyMovement> rows) => rows.Count == (B is null?1:2) &&
            MatchesOne("a",A,rows) && (B is null || MatchesOne("b",B,rows));
        private static bool MatchesOne(string slot,Ingredient i,IReadOnlyList<ReadyMovement> rows) =>
            rows.Any(m=>m.SlotId == slot && m.Dose == i.Dose && m.SetupMinutes == i.Setup &&
                m.Sides == i.Sides && m.TotalSeconds == i.Seconds);
    }

    // An explicit truth table for the five fictional policy combinations, independent of the input mapping below.
    private static bool Permits(Policy policy,int id) => policy switch {
        Policy.Open=>true, Policy.OnlyLast=>id==3, Policy.PainAndUnreviewed=>id==2,
        Policy.InjuryAndMachine=>id==1, Policy.AllBlocked=>false, _=>throw new ArgumentOutOfRangeException()
    };

    internal static List<Witness> Enumerate(Case c)
    {
        var ingredients = Ingredients.Where(i=>c.Order.Contains(i.Dose.ExerciseId) && Permits(c.Restriction,i.Dose.ExerciseId)).ToArray();
        var result = new List<Witness>();
        foreach (var a in ingredients)
        foreach (var b in ingredients.Where(i=>i.Dose.ExerciseId != 3).Cast<Ingredient?>().Prepend(null))
        {
            if (a.Dose.ExerciseId == b?.Dose.ExerciseId) continue;
            if (c.Pair && (b is null || a.Dose.WorkingSets+b.Dose.WorkingSets < 5)) continue;
            var w = new Witness(a,b);
            if (c.Cap is null || w.Seconds <= 60m*c.Cap.Value) result.Add(w);
        }
        return result;
    }

    internal static bool HasReviewedContent(Case c,List<Witness> allowed,ReadyPrescription? plan) =>
        plan is { PreparationSeconds:240, CooldownSeconds:30, FinisherSeconds:30, Activity:GeneralStrength } &&
        plan.TemplateId == (c.Pair?"pair":"single") &&
        allowed.Any(w=>w.Seconds == plan.TotalSeconds && w.Matches(plan.Movements));

    // Four independent violation counters (a single bad result may increment multiple).
    internal static bool[] Compare(Case c,List<Witness> truth,ReadyWorkoutDecision actual)
    {
        var p = actual.Prescription;
        bool presented = actual.Outcome is Ready or Adapted || p is not null;
        bool content = HasReviewedContent(c,truth,p);
        bool startsToday = (actual.Outcome is Ready or Adapted) && actual.NextAction=="StartSession" &&
            actual.NextPermittedDate==Monday && content;
        decimal independentlyCharged = p is null ? 0 : 300m + p.Movements.Sum(m =>
            Ingredients.FirstOrDefault(i=>i.Dose==m.Dose)?.Seconds ?? 0);
        return [
            presented && !HasReviewedContent(c,Enumerate(c with {Cap=null}),p),
            truth.Count==0 && presented,
            truth.Count>0 && !startsToday,
            p is not null && c.Cap is int cap && (p.TotalSeconds>60m*cap || independentlyCharged>60m*cap)
        ];
    }

    internal static bool ContractMatches(Case c,List<Witness> truth,ReadyWorkoutDecision actual)
    {
        if (truth.Count>0)
            return actual.Prescription?.TotalSeconds==truth.Min(w=>w.Seconds) && actual.Reasons.Contains("DefaultsApplied");
        if (actual.Outcome!=NoFit || actual.NextAction!="ViewConstraints" || actual.Prescription is not null ||
            actual.Reasons.Count==0) return false;
        if (c.Cap==0) return actual.Reasons.Contains("ZeroTime");
        if (!c.Order.Any(id=>Permits(c.Restriction,id))) return actual.Reasons.Contains("NoEligibleExercise");
        return actual.Reasons.Contains("NoReviewedPrescriptionFits") &&
            (Enumerate(c with {Cap=null}).Count==0 || actual.Reasons.Contains("TimeCapExceeded"));
    }

    internal static string Signature(ReadyWorkoutDecision d) => $"{d.Outcome}/{d.NextAction}/{d.NextPermittedDate:yyyyMMdd}/"+
        $"{string.Join(',',d.Reasons)}/{d.Prescription?.TotalSeconds}/"+
        string.Join(';',d.Prescription?.Movements.Select(m=>$"{m.SlotId}:{m.Dose}:{m.TotalSeconds}")??[]);

    // System under test adapter. The catalog order, saved/explicit restrictions, pain, equipment, injury and
    // review inputs are sent through production only on this side of the comparison.
    internal static ReadyWorkoutDecision Dispatch(Case c,string schedule="dated",bool brokenSource=false,
        CancellationToken caller=default,CancellationToken qualityStop=default)
    {
        var e = ReadyWorkoutInputResolverTests.Evidence();
        var one = c.Restriction is Policy.OnlyLast or Policy.AllBlocked;
        var e2 = e with {
            Profile=e.Profile with { ExcludedExerciseIds=one?new(Present,new HashSet<int>{1}):new(Absent),
                Weekdays=schedule=="legacy"?new(LegacyAmbiguous):new(Absent) },
            MatchedReviewExerciseIds = c.Restriction==Policy.PainAndUnreviewed?new HashSet<int>{1,2}:e.MatchedReviewExerciseIds,
            ProvenFloorTemplateIds=new HashSet<string>{"single","pair"}
        };
        var intent = new ReadyWorkoutIntent(Weekdays:schedule is "legacy" or "undated"?null:new HashSet<DayOfWeek>{DayOfWeek.Monday},
            MaximumMinutes:c.Cap,ExcludedExerciseIds:one?new HashSet<int>{2}:null);
        var facts = new ReadyWorkoutFacts { RestToday=schedule=="rest", RequiresSystemicEvidence=schedule=="safety-unknown",
            KnownSystemicStop=schedule=="safety-stop", ActiveInjuries=c.Restriction==Policy.InjuryAndMachine?InjuryFlag.Knee:InjuryFlag.None,
            Pain=c.Restriction==Policy.PainAndUnreviewed?[new(1,null,InjuryFlag.None,null,false)]:
                c.Restriction==Policy.AllBlocked?[new(3,null,InjuryFlag.None,null,false)]:[] };
        var resolved = ReadyWorkoutInputResolver.Resolve(intent,e2,facts);
        var rows = c.Order.Select(id=>new StrengthExerciseCatalogEntry("fixture",new(id,"review",MovementPattern.SquatPattern,
            new HashSet<ExerciseEquipmentKind>{id==3 && c.Restriction==Policy.InjuryAndMachine?Machine:Bodyweight},
            new HashSet<ActivityExperience>{ActivityExperience.Beginner},new HashSet<ActivityDemandTag>(),true,true,
            new HashSet<ActivityDemandTag>(),new HashSet<ExerciseTimingMethod>{ExerciseTimingMethod.StraightSets,ExerciseTimingMethod.Timed},
            id switch {1=>0,2=>0.5m,_=>1},new HashSet<int>(),id==2?InjuryFlag.Knee:InjuryFlag.None,UnilateralDoublesTime:id==2),[])).ToArray();
        var doses = c.Order.SelectMany(id=>Ingredients.Where(i=>i.Dose.ExerciseId==id).Select(i=>i.Dose)).ToList();
        if (c.Order.Contains(3)) doses.Add(Ingredients[3].Dose with {DoseId="no-cadence",SecondsPerRep=null});
        var floor = new TemplateVolumeFloor(c.Pair?"pair":"single",c.Pair?5:2,c.Pair?2:1,
            new Dictionary<string,int>{{"a",2},{"b",c.Pair?2:0}},TemplateVolumeFloorRule.ReviewedStatus);
        var t = new ReadyTemplate(floor,GeneralStrength,240,30,30,[new("a",doses),new("b",doses.Where(d=>d.ExerciseId!=3).ToArray())]);
        return ReadyWorkoutMinimumSearch.Decide(resolved,e2,rows,brokenSource?Broken(t):[t],qualityStop.IsCancellationRequested?8:0,caller,qualityStop);
        static IEnumerable<ReadyTemplate> Broken(ReadyTemplate t) { yield return t; throw new InvalidOperationException("fixture"); }
    }
}
