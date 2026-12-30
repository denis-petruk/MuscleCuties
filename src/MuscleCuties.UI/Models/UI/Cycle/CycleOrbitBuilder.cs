using MuscleCuties.UI.Services.Localization;
using MuscleCuties.UseCases.Features.Cycle.Contracts;
using MuscleCuties.UseCases.Features.Cycle.Overview;
using CyclePhase = MuscleCuties.UseCases.Features.Cycle.Contracts.CyclePhaseDto;

namespace MuscleCuties.UI.Models.UI.Cycle;

/// <summary>Builds the B13/B14 orbit from the shared phase projection, so the orbit, the phase key and the detail page
/// never disagree. Unknown timing produces no days and no current marker: it never invents a cycle day.</summary>
public static class CycleOrbitBuilder
{
    /// <summary>The four phases in cycle order.</summary>
    public static IReadOnlyList<CyclePhase> PhaseOrder { get; } =
        [CyclePhase.Menstrual, CyclePhase.Follicular, CyclePhase.Ovulatory, CyclePhase.Luteal];

    /// <summary>"Day 6–13", "Day 14", or nothing when no day is known.</summary>
    public static string DescribeDays(IReadOnlyList<int> days)
    {
        ArgumentNullException.ThrowIfNull(days);
        if (days.Count == 0)
            return string.Empty;
        return days[0] == days[^1]
            ? UiTextCatalog.Format("Cycle_Bloom_DaySingleFormat", days[0])
            : UiTextCatalog.Format("Cycle_Bloom_DayRangeFormat", days[0], days[^1]);
    }

    /// <summary>True for one of the four cycle phases.</summary>
    public static bool IsKnownPhase(CyclePhase phase) =>
        phase is CyclePhase.Menstrual or CyclePhase.Follicular or CyclePhase.Ovulatory or CyclePhase.Luteal;

    /// <summary>One dot per estimated cycle day for today's active cycle, with today marked; an empty list when the
    /// cycle is not active or its timing is not known.</summary>
    public static List<CycleOrbitDay> BuildDays(
        ICyclePhaseProjectionUseCase projection,
        CyclePredictionSummary? prediction,
        DateTime today)
    {
        ArgumentNullException.ThrowIfNull(projection);
        if (prediction is null || !prediction.HasActiveCycle || prediction.CurrentDay <= 0 ||
            prediction.PredictedCycleLength <= 0)
            return [];

        today = today.Date;
        var normalized = projection.ProjectDashboardCalendar(new CyclePhaseProjectionInputDto(
            Date: today,
            Today: today,
            CycleLength: prediction.PredictedCycleLength,
            CycleStartDate: prediction.CurrentCycleStartDate,
            CycleDayOverride: prediction.CurrentDay,
            CycleDayOverrideDate: today,
            CurrentPhase: prediction.CurrentPhase,
            HasActiveCycle: true)).NormalizedCycleLength;
        if (normalized <= 0)
            return [];

        var start = prediction.CurrentCycleStartDate?.Date ?? today.AddDays(-(prediction.CurrentDay - 1));
        var currentDay = Math.Clamp(prediction.CurrentDay, 1, normalized);
        var days = new List<CycleOrbitDay>(normalized);
        for (var day = 1; day <= normalized; day++)
        {
            var date = start.AddDays(day - 1);
            var projected = projection.Project(new CyclePhaseProjectionInputDto(
                Date: date,
                Today: today,
                CycleLength: normalized,
                CycleStartDate: start,
                CycleDayOverride: day,
                CycleDayOverrideDate: date,
                CurrentPhase: prediction.CurrentPhase,
                HasActiveCycle: true));
            if (!IsKnownPhase(projected.Phase))
                return [];
            days.Add(new CycleOrbitDay(day, projected.Phase, day == currentDay));
        }

        return days;
    }
}
