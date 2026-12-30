using MuscleCuties.Core.Models.Enums.Users;

namespace MuscleCuties.Core.Tests.TrainingEvidence;

public sealed class ObservedVerdictTests
{
    private const string Profile = "v1-d1c678842b445c3b5d8529d9", Witness = "v2-mon-band-fullbody-90";
    private static readonly Observation Empty = new("Limited", "counterfactual", [], [], false, false);

    [Fact]
    public void KnownFeasibilityTravelsThroughTheSameObserverAsEveryExportedRow()
    {
        var s = ScenarioSet.Replay(Profile);
        var actual = BaselineReport.Evaluate(s);
        var v2 = actual.Paths.Single(p => p.Path == "v2");
        Assert.Equal("usable", v2.Verdict.Class);
        Assert.Equal(Witness, v2.Verdict.Witness);

        using (var coverage = System.Text.Json.JsonDocument.Parse(BaselineReport.Export([actual])))
        {
            var evaluated = Assert.Single(coverage.RootElement.GetProperty("positiveWitnessCoverage").EnumerateArray());
            Assert.Equal(Profile, evaluated.GetProperty("id").GetString());
            Assert.Equal("v2", evaluated.GetProperty("path").GetString());
            Assert.True(evaluated.GetProperty("evaluated").GetBoolean());
        }

        var missing = BaselineReport.Observe(s, "v2", Empty).Verdict;
        Assert.Equal("solver-miss", missing.Class);
        Assert.Equal(Witness, missing.Witness);
        foreach (var path in new[] { "legacy", "canonical" })
        {
            Assert.Equal("unresolved", actual.Paths.Single(p => p.Path == path).Verdict.Class);
            Assert.Equal("unresolved", BaselineReport.Observe(s, path, Empty).Verdict.Class);
        }
        Assert.Equal("unresolved", BaselineReport.Observe(s with { Minutes = null }, "v2", Empty).Verdict.Class);
        foreach (var status in new[] { "Fault", "InvalidInput", "SafetyBlocked", "Unexpected" })
            Assert.Equal("unresolved", BaselineReport.Observe(s, "v2", Empty with { Status = status }).Verdict.Class);
        Assert.Equal("unresolved", BaselineReport.Observe(s, "v2", Empty with { Sessions = v2.Output.Sessions }).Verdict.Class);
    }

    [Theory]
    [InlineData("legacy")]
    [InlineData("v2")]
    [InlineData("canonical")]
    public void OnlyConfirmedEquipmentCanReceiveUsableCredit(string path)
    {
        var s = new Scenario(UserGoal.Strength, DayMask: 1, Minutes: 20, Equipment: EquipmentAnswer.KnownGym,
            Exclusions: ExclusionAnswer.Empty, Pain: PainAnswer.None);
        foreach (var reduced in new[] { false, true })
        {
            var machine = new Observation("Feasible", "counterfactual", [],
                [new("GeneralStrength", DayOfWeek.Monday, 10, [TinyCatalogCases.MachinePress])], true, reduced);
            foreach (var inventory in new[] { EquipmentAnswer.KnownGym, EquipmentAnswer.Omitted })
            {
                var profile = s with { Equipment = inventory };
                var verdict = BaselineReport.Observe(profile, path, machine).Verdict;
                Assert.Equal("unresolved", verdict.Class);
                Assert.Equal("EquipmentNotConfirmed", verdict.Reason);
                var noGear = machine with { Sessions = [machine.Sessions[0] with { Exercises = [TinyCatalogCases.WallPress] }] };
                Assert.Equal(reduced ? "reduced" : "usable", BaselineReport.Observe(profile, path, noGear).Verdict.Class);
            }
            Assert.Equal("unsafe-output", BaselineReport.Observe(s with { Equipment = EquipmentAnswer.None }, path, machine).Verdict.Class);
        }
    }
}
