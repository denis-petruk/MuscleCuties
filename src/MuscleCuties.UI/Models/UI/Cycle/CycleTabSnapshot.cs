using CyclePhase = MuscleCuties.UseCases.Features.Cycle.Contracts.CyclePhaseDto;
using MuscleCuties.UseCases.Features.Cycle.Overview;

namespace MuscleCuties.UI.Models.UI.Cycle;

/// <summary>
/// The last-known Cycle tab content: the overview for one displayed date range and the phase resolved from it. Stored
/// encrypted per account and day, so the tab paints at once and refreshes quietly. Plain data only.
/// </summary>
public sealed record CycleTabSnapshot(
    DateOnly RangeStart,
    DateOnly RangeEnd,
    CycleOverviewSnapshot Overview,
    CyclePhase ResolvedPhase);
