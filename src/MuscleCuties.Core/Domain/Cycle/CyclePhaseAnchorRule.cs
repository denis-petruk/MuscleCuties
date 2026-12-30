using MuscleCuties.Core.Models.Enums.Cycle;

namespace MuscleCuties.Core.Domain.Cycle;

/// <summary>The one place that decides which phase log the estimate of a day counts from, on the server and in the app.</summary>
public static class CyclePhaseAnchorRule
{
    /// <summary>The log the day's phase counts from, or null when the cycle day alone decides. Only logs of the day's own
    /// cycle count. The day's own log always wins. Another day's menstrual log inside the running period says nothing new
    /// about the cycle, and a log that repeats the phase already estimated for its day corrects nothing, so neither
    /// moves the estimate.</summary>
    public static CyclePhaseObservation? Select(
        IEnumerable<CyclePhaseObservation>? logs, DateTime? cycleStart, DateTime date, int cycleLength)
    {
        CyclePhaseObservation? anchor = null;
        foreach (var log in (logs ?? []).OrderBy(log => log.LoggedAt.Date))
        {
            if (log.Phase == CyclePhase.Unknown || !Enum.IsDefined(log.Phase) || log.LoggedAt == default ||
                log.LoggedAt.Date > date.Date || log.LoggedAt.Date < cycleStart?.Date ||
                (log.LoggedAt.Date != date.Date &&
                 (ContinuesPeriod(log, cycleStart) || RepeatsEstimate(log, anchor, cycleStart, cycleLength))))
                continue;
            anchor = log;
        }

        return anchor;
    }

    /// <summary>True when the log is a correction: it moves the days after it. False when it only repeats what the cycle
    /// start already said, so it has no meaning of its own once that start is gone.</summary>
    public static bool IsCorrection(
        CyclePhaseObservation log, IEnumerable<CyclePhaseObservation> logs, DateTime cycleStart, int cycleLength) =>
        Select(logs.Where(item => item.LoggedAt.Date <= log.LoggedAt.Date), cycleStart, log.LoggedAt.Date.AddDays(1),
            cycleLength)?.LoggedAt.Date == log.LoggedAt.Date;

    /// <summary>True when the log names the phase that the start and the earlier logs already gave its day.</summary>
    private static bool RepeatsEstimate(
        CyclePhaseObservation log, CyclePhaseObservation? anchor, DateTime? cycleStart, int cycleLength) =>
        (anchor, cycleStart) switch
        {
            ({ } earlier, _) => CyclePhaseRule.ProjectPhaseFromLog(earlier, log.LoggedAt, cycleLength) == log.Phase,
            (null, { } start) => CyclePhaseRule.CalculatePhase((log.LoggedAt.Date - start.Date).Days + 1,
                CyclePhaseRule.NormalizeCycleLength(cycleLength)) == log.Phase,
            _ => false
        };

    /// <summary>True for a menstrual log on a later day of the period that opened the cycle.</summary>
    private static bool ContinuesPeriod(CyclePhaseObservation log, DateTime? cycleStart) =>
        log.Phase == CyclePhase.Menstrual && cycleStart is { } start && CyclePeriodStartRule.ContinuesCycle(
            DateOnly.FromDateTime(start), null, DateOnly.FromDateTime(log.LoggedAt), isExplicitStart: false);
}
