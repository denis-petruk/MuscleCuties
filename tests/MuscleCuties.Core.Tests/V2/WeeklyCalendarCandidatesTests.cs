using MuscleCuties.Core.Domain.Workout.Planning;
using MuscleCuties.Core.Domain.Workout.Planning.V2;
using static System.DayOfWeek;
using static MuscleCuties.Core.Domain.Workout.Planning.V2.WeeklySplitFamilyV2;

namespace MuscleCuties.Core.Tests.V2;

public sealed class WeeklyCalendarCandidatesTests
{
    private static readonly DateOnly MondayStart = new(2026, 1, 5);

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    [InlineData(5)]
    [InlineData(6)]
    public void EveryPermittedSubsetOncePerSplitAndPenaltyMatchesIndependentOracle(int startOffset)
    {
        var start = MondayStart.AddDays(startOffset);
        var week = Enumerable.Range(0,7).Select(start.AddDays).ToArray();
        var alternatives = WeeklyCalendarCandidatesV2.Dated(start, Enum.GetValues<DayOfWeek>(), 7).ToArray();
        var groups = alternatives.GroupBy(c => string.Join(",", c.Slots.Select(s => s.LocalDate))).ToArray();
        Assert.Equal(127, groups.Length);
        foreach (var group in groups)
        {
            var c = group.First();
            var dates = c.Slots.Select(s => s.LocalDate!.Value).ToArray();
            Assert.Equal(dates.Order(), dates);
            Assert.Equal(dates.Length, dates.Distinct().Count());
            Assert.All(dates, d => Assert.Contains(d, week));
            // Absolute date arithmetic including the final gap to next week's first occurrence.
            var nextDates = dates.Skip(1).Append(dates[0].AddDays(7));
            var expected = nextDates.Zip(dates, (next, prev) =>
                (long)Math.Pow((next.DayNumber - prev.DayNumber) * dates.Length - 7, 2)).Sum();
            Assert.All(group, x => Assert.Equal(expected, x.CircularGapPenalty));
            WeeklySplitFamilyV2[] families = dates.Length switch {
                1 or 2 => [RotatingFullBody], 3 => [RotatingFullBody,UpperLowerFull],
                4 => [UpperLower,ShortMixed], _ => [Distributed] };
            Assert.Equal(families, group.Select(x => x.Family));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SpacingUsesRealGapsNotTheNumberOfOtherOptionsBetweenDates(bool addThursday)
    {
        DayOfWeek[] allowed = addThursday ? [Monday, Tuesday, Thursday, Sunday] : [Monday, Tuesday, Sunday];
        var candidates = WeeklyCalendarCandidatesV2.Dated(MondayStart, allowed, 2)
            .Where(c => c.Slots.Count == 2).ToArray();
        var best = candidates.Min(c => c.CircularGapPenalty);
        Assert.All(candidates.Where(c => c.CircularGapPenalty == best), c =>
            Assert.Equal(addThursday ? 2L : 18L, c.CircularGapPenalty));
        var tueSun = candidates.Single(c => c.Slots[0].LocalDate!.Value.DayOfWeek == Tuesday &&
            c.Slots[1].LocalDate!.Value.DayOfWeek == Sunday);
        var monTue = candidates.Single(c => c.Slots[0].LocalDate!.Value.DayOfWeek == Monday &&
            c.Slots[1].LocalDate!.Value.DayOfWeek == Tuesday);
        Assert.True(tueSun.CircularGapPenalty < monTue.CircularGapPenalty);
        Assert.Equal(50L, monTue.CircularGapPenalty);
    }

    [Fact]
    public void CountAndOrderDoNotChangePermissionOrUseEveryAvailableDayByDefault()
    {
        DayOfWeek[] all = Enum.GetValues<DayOfWeek>();
        var allowed = all.Reverse().Concat(all).ToArray();
        var rest = MondayStart.AddDays(1);
        var a = WeeklyCalendarCandidatesV2.Dated(MondayStart, allowed, unavailableDates:new HashSet<DateOnly>{rest}).ToArray();
        var b = WeeklyCalendarCandidatesV2.Dated(MondayStart, all, unavailableDates:new HashSet<DateOnly>{rest}).ToArray();
        Assert.Equal(a.Select(Key), b.Select(Key));
        Assert.Equal(2, a.Max(c => c.Slots.Count));
        Assert.DoesNotContain(a.SelectMany(c=>c.Slots), s => s.LocalDate == rest);
        Assert.Equal(5, WeeklyCalendarCandidatesV2.Dated(MondayStart, allowed, 5).Max(c=>c.Slots.Count));
        foreach (int invalid in new[] { -1, 0, 8 }) Assert.Empty(WeeklyCalendarCandidatesV2.Dated(MondayStart, allowed, invalid));
        Assert.Empty(WeeklyCalendarCandidatesV2.Dated(MondayStart, null));
        Assert.Empty(WeeklyCalendarCandidatesV2.Dated(MondayStart, []));
        Assert.Empty(WeeklyCalendarCandidatesV2.Dated(MondayStart, [Monday,(DayOfWeek)9]));
        Assert.Empty(WeeklyCalendarCandidatesV2.Dated(MondayStart, [Tuesday], unavailableDates:new HashSet<DateOnly>{rest}));
    }

    [Fact]
    public void WeekendAndSundayToMondayRemainAdjacentAcrossCalendarBoundary()
    {
        var saturday = MondayStart.AddDays(5);
        foreach (var pair in new[] {new[]{Saturday,Sunday},new[]{Sunday,Monday}})
        {
            var c = WeeklyCalendarCandidatesV2.Dated(saturday,pair,2).Single(x=>x.Slots.Count==2);
            Assert.Equal(pair, c.Slots.Select(s=>s.LocalDate!.Value.DayOfWeek));
            Assert.Equal(50L,c.CircularGapPenalty);
        }
        var rotated = Assert.Single(WeeklyCalendarCandidatesV2.Dated(saturday, [Monday],1,singleStartsWithB:true));
        Assert.Equal(new WeeklyCalendarSlotV2(saturday.AddDays(2),1), Assert.Single(rotated.Slots));
    }

    [Fact]
    public void OnlyUnknownReadyAvailabilityProducesUndatedOrderedIdentities()
    {
        var evidence = ReadyWorkoutInputResolverTests.Evidence();
        ReadyResolvedInputs? Resolve(IReadOnlySet<DayOfWeek>? requested) =>
            ReadyWorkoutInputResolver.Resolve(new(Weekdays:requested),evidence,new()).Inputs;
        var input = Assert.IsType<ReadyResolvedInputs>(Resolve(null));
        foreach (var schedule in new[]{ReadySchedule.Undated,ReadySchedule.Unconfirmed})
        {
            var candidates = WeeklyCalendarCandidatesV2.Undated(input with { Schedule=schedule }).ToArray();
            Assert.Equal(new[]{"0,1","0","1"},candidates.Select(c=>string.Join(",",c.Slots.Select(s=>s.SplitPosition))));
            Assert.All(candidates,c=>Assert.Null(c.CircularGapPenalty));
            Assert.All(candidates.SelectMany(c=>c.Slots),s=>Assert.Null(s.LocalDate));
        }
        Assert.Empty(WeeklyCalendarCandidatesV2.Undated(Resolve(new HashSet<DayOfWeek>())));
        Assert.Empty(WeeklyCalendarCandidatesV2.Undated(Resolve(new HashSet<DayOfWeek>{Sunday})));
        Assert.Empty(WeeklyCalendarCandidatesV2.Undated(Resolve(new HashSet<DayOfWeek>{(DayOfWeek)11})));
    }

    private static string Key(WeeklyCalendarCandidateV2 c) =>
        $"{c.Family}:{string.Join(',',c.Slots.Select(s=>s.LocalDate!.Value.DayNumber))}";
}
