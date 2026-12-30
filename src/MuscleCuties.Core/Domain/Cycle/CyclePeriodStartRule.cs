namespace MuscleCuties.Core.Domain.Cycle;

/// <summary>Separates the first day of a period from the days after it, so one period never becomes two cycles.</summary>
public static class CyclePeriodStartRule
{
    /// <summary>The note a day carries when it is marked as a period start.</summary>
    public const string StartNote = "Period started";

    /// <summary>The note on the day of the phase picked at sign-up. It is an estimate, not an observed period.</summary>
    public const string OnboardingNote = "Set from onboarding quiz";

    private const int FirstDayAfterStart = 2;
    private const int LastDayOfSamePeriod = 10;
    private const int DaysBeforeNextPeriod = 7;

    /// <summary>True when a menstrual log belongs to the running cycle: days 2 to 10, unless she said that a period
    /// started that day. The end is the first day of the next cycle, so it is already outside.</summary>
    public static bool ContinuesCycle(DateOnly cycleStart, DateOnly? cycleEnd, DateOnly loggedDate, bool isExplicitStart)
    {
        var cycleDay = loggedDate.DayNumber - cycleStart.DayNumber + 1;
        return !isExplicitStart && cycleDay is >= FirstDayAfterStart and <= LastDayOfSamePeriod &&
               (cycleEnd is null || loggedDate < cycleEnd.Value);
    }

    /// <summary>Whether a flow on this day probably starts a period: the day has no estimate (null), the next period is
    /// at most a week away, or it is late. Never inside the days that belong to the current period.</summary>
    public static bool SuggestsStart(int? cycleDay, int cycleLength) =>
        cycleDay is not { } day ||
        (day > LastDayOfSamePeriod && cycleLength + 1 - day <= DaysBeforeNextPeriod);
}
