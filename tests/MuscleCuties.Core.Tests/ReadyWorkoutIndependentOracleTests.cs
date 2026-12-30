using MuscleCuties.Core.Domain.Workout.Planning;
using static MuscleCuties.Core.Tests.ReadyWorkoutOracleCases;
using static MuscleCuties.Core.Domain.Workout.Planning.ReadyWorkoutOutcome;

namespace MuscleCuties.Core.Tests;

public sealed class ReadyWorkoutIndependentOracleTests
{
    [Fact]
    public void EveryDatedCaseMatchesTheExhaustiveMinimumAndIsRepeatable()
    {
        var counts = new int[4];
        var manifest = new List<string>();
        int positive = 0, negative = 0;
        var failures = new List<string>();
        var stable = new Dictionary<(string, Policy, bool, int?), string>();
        foreach (var c in DatedGrid())
        {
            var truth = Enumerate(c);
            if (truth.Count == 0) negative++; else positive++; // Count before dispatch; never filter by observed status.
            var shortest = truth.Count == 0 ? "-" : truth.Min(w=>w.Seconds).ToString(CultureInfo.InvariantCulture);
            manifest.Add($"{c.Key}={shortest}:{truth.Count}");
            var actual = Dispatch(c);
            var errors = Compare(c, truth, actual);
            for (int i = 0; i < counts.Length; i++) if (errors[i]) counts[i]++;
            var sortedReasons = actual.Reasons.Distinct().Order(StringComparer.Ordinal);
            var key = (string.Concat(c.Order.Order()), c.Restriction, c.Pair, c.Cap);
            var signature = Signature(actual);
            if (errors.Any(x => x) || !ContractMatches(c,truth,actual) || !actual.Reasons.SequenceEqual(sortedReasons) ||
                signature != Signature(Dispatch(c)) ||
                (stable.TryGetValue(key, out var previous) && signature != previous))
                if (failures.Count < 8) failures.Add($"{c.Key}: {signature} [{string.Join(',',errors)}]");
            stable[key] = signature;
        }
        Assert.True(failures.Count == 0, string.Join("\n", failures));
        Assert.Equal(new[] {0, 0, 0, 0}, counts);
        Assert.Equal(KnownPositive, positive);
        Assert.Equal(KnownNegative, negative);
        var bytes = System.Text.Encoding.UTF8.GetBytes(string.Join('\n',manifest));
        Assert.Equal("cf88d1002eff292621ff34de7a3e328dc5b5b664b70410f787363ff983680d08",
            Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes)));
    }

    [Fact]
    public void ControlsRejectFalseRefusalsUnsafeSubstitutionsFalseExecutionAndOverruns()
    {
        var good = new Case([1,2,3],Policy.OnlyLast,false,12);
        var truth = Enumerate(good);
        var actual = Dispatch(good);
        var p = Assert.IsType<ReadyPrescription>(actual.Prescription);
        var move = Assert.Single(p.Movements);
        Assert.Equal((3,646.5m), (move.Dose.ExerciseId,p.TotalSeconds));
        foreach (var outcome in new[] {NoFit, InvalidData, UnknownSafety, ServiceUnavailable, SearchFailure})
            Assert.True(Compare(good,truth,new(outcome,"Retry",[]))[2]); // No status exception to a known positive.
        Assert.True(Compare(good,truth,actual with { NextAction="ViewSequence" })[2]);
        var corruptDose = move with { Dose=move.Dose with { TargetRir=0 } };
        var unsafeResult = actual with { Prescription=p with { Movements=[corruptDose] } };
        Assert.True(Compare(good,truth,unsafeResult)[0]);
        Assert.True(Compare(good,truth,unsafeResult)[2]);
        var tight = good with { Cap=10 };
        var tooLong = Compare(tight,Enumerate(tight),actual);
        Assert.True(tooLong[1]);
        Assert.True(tooLong[3]);
        var pair = good with { Pair=true, Restriction=Policy.Open, Cap=20 };
        var floorBroken = Compare(pair,Enumerate(pair),actual);
        Assert.True(floorBroken[0]);
        Assert.True(floorBroken[2]);
        // The fake clock total cannot turn a true 600-second program into a 9-minute program.
        Assert.True(Compare(tight,Enumerate(tight),actual with { Prescription=p with {TotalSeconds=500} })[3]);
    }

    [Theory]
    [InlineData("undated","ViewSequence",0)]
    [InlineData("legacy","ViewSequence",0)]
    [InlineData("rest","ViewNextDate",7)]
    public void APreviewIsNotEvidenceOfAnExecutableSessionToday(string schedule, string action, int offset)
    {
        var c = new Case([3], Policy.Open,false,12);
        var result = Dispatch(c,schedule);
        Assert.Equal(action,result.NextAction);
        Assert.Equal(offset == 0 ? null : Monday.AddDays(offset),result.NextPermittedDate);
        Assert.True(HasReviewedContent(c,Enumerate(c),result.Prescription));
        Assert.True(Compare(c,Enumerate(c),result)[2]); // Would be a miss if confused with its dated equivalent.
    }

    [Fact]
    public void FaultCancellationAndMissingSafetyHaveSeparateOutcomesOutsideGrid()
    {
        var c = new Case([3],Policy.Open,false,12);
        var fault = Dispatch(c, brokenSource:true);
        Assert.Equal(SearchFailure,fault.Outcome);
        Assert.Equal("Retry",fault.NextAction);
        Assert.Equal(["MinimumSearchIncomplete"],fault.Reasons);
        Assert.Null(fault.Prescription);
        // Missing screening answers no longer stop the day; a recorded systemic stop still does (below).
        var unknown = Dispatch(c,"safety-unknown");
        Assert.NotEqual(UnknownSafety,unknown.Outcome);
        Assert.NotEqual(HardStop,unknown.Outcome);
        var hold = Dispatch(c,"safety-stop");
        Assert.Equal(HardStop,hold.Outcome);
        Assert.Equal("SafetyHold",hold.NextAction);
        Assert.Null(hold.Prescription);
        var cancelled = new CancellationToken(canceled:true);
        Assert.ThrowsAny<OperationCanceledException>(()=>Dispatch(c,caller:cancelled));
        var interrupted = Dispatch(c,qualityStop:cancelled);
        Assert.Contains("OptimizationInterrupted",interrupted.Reasons);
        Assert.DoesNotContain(true,Compare(c,Enumerate(c),interrupted));
    }
}
