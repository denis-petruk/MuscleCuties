using MuscleCuties.Core.Domain.Workout.Planning;
using static MuscleCuties.Core.Tests.WeeklyFixture;

namespace MuscleCuties.Core.Tests;

public sealed class GoalProgrammingReadySearchTests
{
    [Fact]
    public void ExactPairThenPreferenceThenTimeMatchesEnumeratedOutcomes()
    {
        // Each day has one required two-set slot. Total cost is 300 + (60 setup + 30 transition + 60 warm-up + work + 120 rest) * 1.05.
        // Preferred work may take longer. A mixed pair must beat a preferred single and an all-fallback pair.
        foreach (int maskA in Enumerable.Range(0,4))
        foreach (int maskB in Enumerable.Range(0,4))
        foreach (int minutes in new[] {9,10,11,12})
        foreach (bool reverse in new[] {false,true})
        {
            List<(bool Limited,int Cadence)> Options(int mask,int preferredCadence) =>
                [.. ((mask&1)!=0 ? new[]{(false,preferredCadence)} : []),
                 .. ((mask&2)!=0 ? new[]{(true,1)} : [])];
            var a = Options(maskA,3); var b = Options(maskB,5);
            ReadyTemplate Template(string name,int id,List<(bool Limited,int Cadence)> opts) =>
                Day(name,[new("s",(reverse ? opts.AsEnumerable().Reverse() : opts).Select(x =>
                    Dose(id,x.Cadence,x.Limited?"fallback":"preferred") with { GoalFallback=x.Limited }))]);
            var days = new[]{Template(A,1,a),Template(B,2,b)};
            var result = Solve(reverse ? days.Reverse() : days,[1,2],new Dictionary<int,string>(),new(),minutes);
            (int Days,int Limited,decimal Seconds) total = (0,0,0m);
            foreach (var x in a.Select(x=>((bool Limited,int Cadence)?)x).Append(null))
            foreach (var y in b.Select(x=>((bool Limited,int Cadence)?)x).Append(null))
            {
                var choices=new[]{x,y}.Where(v=>v.HasValue).Select(v=>v!.Value).ToArray();
                static decimal Cost(int cadence) => 300m + (4.5m + 0.4m * cadence) * 1.05m * 60m;
                if (choices.Any(v=>Cost(v.Cadence)>minutes*60)) continue;
                var rank=(-choices.Length,choices.Count(v=>v.Limited),choices.Sum(v=>Cost(v.Cadence)));
                if(rank.CompareTo(total)<0) total=rank;
            }
            Assert.Equal(-total.Days,result.Sessions.Count);
            Assert.Equal(total.Limited,result.Sessions.SelectMany(s=>s.Movements).Count(m=>m.Dose.GoalFallback));
            Assert.Equal(total.Seconds,result.Sessions.Sum(s=>s.TotalSeconds));
            Assert.Equal(total.Limited>0,result.Reasons.Contains("GoalPriorityLimited"));
        }
    }
}
