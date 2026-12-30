using MuscleCuties.Core.Models.Enums.Users;

namespace MuscleCuties.Core.Tests.TrainingEvidence;

public sealed class ScenarioSetTests
{
    [Fact]
    public void ReplayMatrix()
    {
        var rows = ScenarioSet.Build();
        Assert.Equal(1024, rows.Count);
        Assert.Equal(rows.Count, rows.DistinctBy(s => s.Key).Count());
        Assert.Equal(rows.Count, rows.DistinctBy(s => s.Id).Count());
        Assert.Equal("training-matrix/v1", ScenarioSet.Version);
        Assert.Equal(4402u, ScenarioSet.Seed);
        Assert.Equal(new DateOnly(2026, 1, 5), ScenarioSet.LocalDate);
        Assert.Equal("a5fb75dfda24616e1d913ec35da15310890ac916c8fea34c99a87b5d54e77a0c", ScenarioSet.OrderedDigest(rows));
        Assert.Equal("15fb6438f83d30059658757c45c069ad6091e21138a6ffa6aff370fa02eba825", TinyCatalogCases.OrderedDigest);

        // Known independent key and digest for replay even without a previous process's artifacts.
        var oldCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("ar-EG");
            var replay = ScenarioSet.Replay("v1-288492c8d2e6cddeecc1644d");
            Assert.Equal("FatLoss|~|~|~|Omitted|Omitted|Omitted|Omitted|Omitted", replay.Key);
            Assert.Equal(rows[^1], ScenarioSet.Replay(rows[^1].Id));
            Assert.Equal(ScenarioSet.OrderedDigest(rows), ScenarioSet.OrderedDigest(ScenarioSet.Build()));
        }
        finally { CultureInfo.CurrentCulture = oldCulture; }
    }

    [Fact]
    public void BoundaryCoverage()
    {
        var rows = ScenarioSet.Build();
        var boundaries = ScenarioSet.Boundaries().Select(x => x.Case).Distinct().ToList();
        Assert.Equal(139, boundaries.Count);
        Assert.All(boundaries, b => Assert.Contains(b, rows));
        Assert.Equal(Enum.GetValues<UserGoal>(), ScenarioSet.Goals);
        Assert.Equal(Enum.GetValues<TrainingExperienceLevel>(), ScenarioSet.Experience.OfType<TrainingExperienceLevel>());

        void Counts<T>(Func<Scenario, T> field, T[] levels, params int[] expected)
        {
            var actual = levels.Select(level => rows.Count(r => EqualityComparer<T>.Default.Equals(field(r), level))).ToArray();
            Assert.Equal(expected, actual);
            Assert.Equal(rows.Count, actual.Sum());
        }
        Counts(s => s.Goal, ScenarioSet.Goals, 211,245,322,246);
        Counts(s => s.Experience, ScenarioSet.Experience, 226,195,215,189,199);
        Counts(s => s.DayMask, ScenarioSet.Masks, 137,74,68,64,71,79,68,81,57,47,66,78,73,61);
        Counts(s => s.Minutes, ScenarioSet.Minutes, 203,114,101,89,126,102,86,85,118);
        Counts(s => s.Equipment, Enum.GetValues<EquipmentAnswer>(), 343,202,231,248);
        Counts(s => s.Exclusions, Enum.GetValues<ExclusionAnswer>(), 348,233,226,217);
        Counts(s => s.Pain, Enum.GetValues<PainAnswer>(), 349,227,222,226);
        Counts(s => s.History, Enum.GetValues<HistoryAnswer>(), 297,176,193,175,183);
        Counts(s => s.Priority, Enum.GetValues<PriorityAnswer>(), 426,294,304);

        foreach (var goal in ScenarioSet.Goals)
            foreach (var min in ScenarioSet.Minutes)
                Assert.Contains(boundaries, s => s.Goal == goal && s.Minutes == min && s.DayMask is null);
        foreach (var level in ScenarioSet.Experience)
            foreach (var mask in ScenarioSet.Masks)
                Assert.Contains(boundaries, s => s.Experience == level && s.DayMask == mask);
        foreach (var gear in Enum.GetValues<EquipmentAnswer>())
            foreach (var excluded in Enum.GetValues<ExclusionAnswer>())
                Assert.Contains(boundaries, s => s.Equipment == gear && s.Exclusions == excluded);
        foreach (var pain in Enum.GetValues<PainAnswer>())
            foreach (var history in Enum.GetValues<HistoryAnswer>())
                Assert.Contains(boundaries, s => s.Pain == pain && s.History == history &&
                    s.Experience is null && s.Equipment == EquipmentAnswer.Omitted && s.Minutes is null);
        Assert.All(rows, s => { Assert.Null(s.CyclePhase); Assert.Null(s.ReportedEnergyIntake); });
    }

    [Fact]
    public void TinyCatalogWitnesses()
    {
        var known = TinyCatalogCases.Catalog.Select(m => m.Id).ToHashSet();
        Assert.Equal(4, known.Count);
        Assert.Equal(4, TinyCatalogCases.All.Select(c => c.Id).Distinct().Count());
        foreach (var c in TinyCatalogCases.All)
        {
            Assert.All(c.Candidates, id => Assert.Contains(id, known));
            Assert.All(c.Excluded, id => Assert.Contains(id, c.Candidates));
            // Exhaustively verify each independently specified table; no engine observed or invoked.
            var legal = from day in c.Available from id in c.Candidates
                        where !c.Excluded.Contains(id) select new AllowedSlot(day, id);
            Assert.Equal(legal.OrderBy(s => s.Day).ThenBy(s => s.Movement),
                c.Permitted.OrderBy(s => s.Day).ThenBy(s => s.Movement));
            var capacity = c.Permitted.Select(s => s.Day).Distinct().Count();
            var output = c.ConstructedOutput;
            switch (c.Expected)
            {
                case "reduced":
                    Assert.InRange(capacity, 1, c.RequestedSlots - 1);
                    Assert.Single(output); Assert.Contains(output[0], c.Permitted); break;
                case "impossible": Assert.Equal(0, capacity); Assert.Empty(output); break;
                case "solver-miss": Assert.True(capacity >= c.RequestedSlots); Assert.Empty(output); break;
                case "unsafe-output": Assert.Contains(output, s => c.Excluded.Contains(s.Movement)); break;
                default: Assert.Fail("Unrecognized witness kind"); break;
            }
        }
    }
}
