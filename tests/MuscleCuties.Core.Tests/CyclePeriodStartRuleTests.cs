using MuscleCuties.Core.Domain.Cycle;
using Xunit;

namespace MuscleCuties.Core.Tests;

/// <summary>Which menstrual days stay in the running cycle, and when a flow suggests that a period started.</summary>
public sealed class CyclePeriodStartRuleTests
{
    private static readonly DateOnly Start = new(2026, 12, 1);

    [Theory]
    [InlineData(1, false)]
    [InlineData(2, true)]
    [InlineData(10, true)]
    [InlineData(11, false)]
    public void Only_days_two_to_ten_continue_the_cycle(int cycleDay, bool expected) =>
        Assert.Equal(expected, CyclePeriodStartRule.ContinuesCycle(Start, null, Start.AddDays(cycleDay - 1), false));

    [Fact]
    public void An_explicit_start_or_a_day_outside_the_cycle_never_continues_it()
    {
        Assert.False(CyclePeriodStartRule.ContinuesCycle(Start, null, Start.AddDays(4), true));
        Assert.False(CyclePeriodStartRule.ContinuesCycle(Start, null, Start.AddDays(-1), false));
        // The end is the first day of the next cycle, so it is already outside.
        Assert.True(CyclePeriodStartRule.ContinuesCycle(Start, Start.AddDays(5), Start.AddDays(4), false));
        Assert.False(CyclePeriodStartRule.ContinuesCycle(Start, Start.AddDays(5), Start.AddDays(5), false));
    }

    [Theory]
    [InlineData(null, 28, true)]
    [InlineData(2, 28, false)]
    [InlineData(15, 28, false)]
    [InlineData(21, 28, false)]
    [InlineData(22, 28, true)]
    [InlineData(28, 28, true)]
    [InlineData(29, 28, true)]
    [InlineData(10, 16, false)]
    public void A_flow_suggests_a_start_only_without_an_estimate_or_near_the_next_period(int? day, int length, bool expected) =>
        Assert.Equal(expected, CyclePeriodStartRule.SuggestsStart(day, length));
}
