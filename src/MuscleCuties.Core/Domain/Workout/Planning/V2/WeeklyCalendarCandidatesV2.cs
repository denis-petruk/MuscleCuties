namespace MuscleCuties.Core.Domain.Workout.Planning.V2;

/// <summary>Families considered before checking actual movements, recovery and capacity.</summary>
public enum WeeklySplitFamilyV2 { RotatingFullBody, UpperLowerFull, UpperLower, ShortMixed, Distributed }

/// <summary>Position in the split, not an accepted occurrence or proof of completed work.</summary>
public sealed record WeeklyCalendarSlotV2(DateOnly? LocalDate, int SplitPosition);

public sealed record WeeklyCalendarCandidateV2(WeeklySplitFamilyV2 Family,
    IReadOnlyList<WeeklyCalendarSlotV2> Slots, long? CircularGapPenalty);

/// <summary>Bounded calendar possibilities, never permission to prescribe a workout.</summary>
public static class WeeklyCalendarCandidatesV2
{
    /// <summary>Start is account-local. The caller supplies the intersection of all permitted
    /// weekdays; specific rest/unavailable dates cannot be regained by selecting another split.</summary>
    public static IEnumerable<WeeklyCalendarCandidateV2> Dated(DateOnly start,
        IReadOnlyCollection<DayOfWeek>? permittedWeekdays, int? requestedCount = null,
        IReadOnlySet<DateOnly>? unavailableDates = null, bool singleStartsWithB = false)
    {
        const int week = WorkoutPreferencesRule.MaximumDaysPerWeek;
        if (start == default || permittedWeekdays is null || permittedWeekdays.Any(d => !Enum.IsDefined(d)) ||
            requestedCount is < 1 or > week)
            yield break;

        var dates = Enumerable.Range(0, Math.Min(week, DateOnly.MaxValue.DayNumber - start.DayNumber + 1))
            .Select(start.AddDays)
            .Where(d => permittedWeekdays.Contains(d.DayOfWeek) && unavailableDates?.Contains(d) != true)
            .ToArray();
        var ceiling = requestedCount ?? StrengthWeekdayAssignmentRule.TwoSessionsPerWeek;
        for (var mask = 1; mask < 1 << dates.Length; mask++)
        {
            int count = System.Numerics.BitOperations.PopCount((uint)mask);
            if (count > ceiling) continue;
            var selected = dates.Where((_, i) => (mask & (1 << i)) != 0).ToArray();
            var gap = StrengthWeekdayAssignmentRule.CircularGapPenalty(selected.Select(d => d.DayOfWeek).ToArray());
            var slots = Array.AsReadOnly(selected.Select((d, i) =>
                new WeeklyCalendarSlotV2(d, count == 1 && singleStartsWithB ? 1 : i)).ToArray());
            foreach (var family in Families(count))
                yield return new(family, slots, gap);
        }
    }

    /// <summary>Only resolved unknown availability produces undated alternatives. Dated input,
    /// explicit rest/empty and invalid input do not fall back to an invented calendar.</summary>
    public static IEnumerable<WeeklyCalendarCandidateV2> Undated(ReadyResolvedInputs? inputs)
    {
        if (inputs is not { Schedule: ReadySchedule.Undated or ReadySchedule.Unconfirmed,
                Weekdays: null, NextPermittedDate: null, PreferredStrengthDays: 1 or 2 })
            yield break;
        if (inputs.PreferredStrengthDays == 2)
            yield return new(WeeklySplitFamilyV2.RotatingFullBody, [new(null, 0), new(null, 1)], null);
        yield return new(WeeklySplitFamilyV2.RotatingFullBody, [new(null, 0)], null);
        yield return new(WeeklySplitFamilyV2.RotatingFullBody, [new(null, 1)], null);
    }

    private static WeeklySplitFamilyV2[] Families(int count) => count switch
    {
        <= 2 => [WeeklySplitFamilyV2.RotatingFullBody],
        3 => [WeeklySplitFamilyV2.RotatingFullBody, WeeklySplitFamilyV2.UpperLowerFull],
        4 => [WeeklySplitFamilyV2.UpperLower, WeeklySplitFamilyV2.ShortMixed],
        _ => [WeeklySplitFamilyV2.Distributed]
    };
}
