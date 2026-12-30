using MuscleCuties.UseCases.Features.Workout.Archive;

namespace MuscleCuties.UI.Models.UI.Workout;

/// <summary>
/// The last-known History page for the unfiltered list: the first page of sessions, the total and the months to filter
/// by. Stored encrypted per account, so the list paints at once and refreshes quietly. Plain data only.
/// </summary>
public sealed record WorkoutHistoryFirstPage(
    IReadOnlyList<WorkoutArchiveSummaryDto> Sessions,
    int TotalSessions,
    IReadOnlyList<HistoryMonthOptionDto> Months);
