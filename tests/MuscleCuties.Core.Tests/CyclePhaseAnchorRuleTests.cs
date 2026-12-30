using MuscleCuties.Core.Domain.Cycle;
using MuscleCuties.Core.Models.Enums.Cycle;
using Xunit;

namespace MuscleCuties.Core.Tests;

/// <summary>Days of the running period never move the estimate; a phase she corrects still does.</summary>
public sealed class CyclePhaseAnchorRuleTests
{
    private const int Length = 28;
    private static readonly DateTime Start = new(2026, 11, 2);

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    public void Daily_menstrual_logs_give_the_same_estimate_as_the_first_day_alone(int lastLoggedDay)
    {
        for (var today = 1; today <= Length + 10; today++)
        {
            var daily = Enumerable.Range(1, Math.Min(today, lastLoggedDay)).Select(day => Log(day, CyclePhase.Menstrual));
            Assert.Equal(Values(Estimate(today, Log(1, CyclePhase.Menstrual))), Values(Estimate(today, [.. daily])));
        }
    }

    [Theory]
    [InlineData(6)]
    [InlineData(8)]
    [InlineData(10)]
    public void A_long_period_shows_its_own_day_and_keeps_the_later_phases(int day)
    {
        CyclePhaseObservation[] logs = [Log(1, CyclePhase.Menstrual), Log(day, CyclePhase.Menstrual)];
        Assert.Equal(CyclePhase.Menstrual, Estimate(day, logs).CurrentPhase);
        for (var today = day + 1; today <= Length; today++)
            Assert.Equal(CyclePhaseRule.CalculatePhase(today, Length), Estimate(today, logs).CurrentPhase);
    }

    [Fact]
    public void Without_a_first_day_log_the_cycle_day_decides()
    {
        for (var today = 6; today <= Length; today++)
            Assert.Equal(CyclePhaseRule.CalculatePhase(today, Length),
                Estimate(today, Log(4, CyclePhase.Menstrual)).CurrentPhase);
    }

    [Fact]
    public void A_corrected_phase_still_shifts_the_later_estimate()
    {
        CyclePhaseObservation[] logs = [Log(1, CyclePhase.Menstrual), Log(2, CyclePhase.Menstrual), Log(12, CyclePhase.Ovulatory)];
        Assert.Equal(CyclePhase.Follicular, Estimate(11, logs[..2]).CurrentPhase);
        Assert.Equal(CyclePhase.Ovulatory, Estimate(14, logs).CurrentPhase);
        // Day 12 stands for ovulation day 14, so the luteal phase comes two days early.
        Assert.Equal(CyclePhase.Luteal, Estimate(15, logs).CurrentPhase);
        Assert.Equal(CyclePhase.Ovulatory, Estimate(15, logs[..2]).CurrentPhase);
    }

    [Fact]
    public void A_log_that_repeats_the_estimate_moves_no_later_day()
    {
        for (var logged = 1; logged <= Length; logged++)
        {
            var repeat = Log(logged, CyclePhaseRule.CalculatePhase(logged, Length));
            for (var today = logged; today <= Length; today++)
                Assert.Equal(CyclePhaseRule.CalculatePhase(today, Length), Estimate(today, repeat).CurrentPhase);
        }
    }

    [Fact]
    public void A_menstrual_day_after_a_correction_does_not_undo_it()
    {
        CyclePhaseObservation[] logs = [Log(1, CyclePhase.Menstrual), Log(6, CyclePhase.Ovulatory), Log(7, CyclePhase.Menstrual)];
        Assert.Equal(CyclePhase.Menstrual, Estimate(7, logs).CurrentPhase);
        Assert.Equal(CyclePhase.Luteal, Estimate(10, logs).CurrentPhase);
    }

    [Fact]
    public void A_log_of_an_earlier_cycle_is_not_an_anchor() =>
        Assert.Null(CyclePhaseAnchorRule.Select([Log(-4, CyclePhase.Luteal)], Start, Start.AddDays(3), Length));

    private static CyclePhaseObservation Log(int day, CyclePhase phase) => new(phase, Start.AddDays(day - 1));

    private static CyclePredictionEstimate Estimate(int today, params CyclePhaseObservation[] logs)
    {
        var cycle = new CycleObservation(Start, null, 0);
        return CyclePredictionDomainRule.CreatePrediction(cycle, [cycle], Length, Start.AddDays(today - 1),
            [.. logs.Where(log => log.LoggedAt <= Start.AddDays(today - 1))]);
    }

    // The source is left out: a day with its own log names that log, a day without one names the cycle.
    private static object?[] Values(CyclePredictionEstimate estimate) =>
        [.. typeof(CyclePredictionEstimate).GetProperties().Where(p => p.Name != nameof(estimate.PredictionSource))
            .Select(p => p.GetValue(estimate))];
}
