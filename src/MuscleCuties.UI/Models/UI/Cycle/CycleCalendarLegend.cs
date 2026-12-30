using CyclePhase = MuscleCuties.UseCases.Features.Cycle.Contracts.CyclePhaseDto;

namespace MuscleCuties.UI.Models.UI.Cycle;

/// <summary>What the month on screen needs explained: only the phase colours and the marks its days are drawn with.
/// Today has its own accent circle, so its phase colour is not on the grid.</summary>
public sealed class CycleCalendarLegend
{
    /// <summary>Reads the days of one month.</summary>
    public CycleCalendarLegend(IReadOnlyCollection<CycleDayItem> days)
    {
        var coloured = days.Where(day => day is { IsNeutral: false, IsToday: false }).ToList();
        HasMenstrual = coloured.Exists(day => day.Phase == CyclePhase.Menstrual);
        HasFollicular = coloured.Exists(day => day.Phase == CyclePhase.Follicular);
        HasOvulatory = coloured.Exists(day => day.Phase == CyclePhase.Ovulatory);
        HasLuteal = coloured.Exists(day => day.Phase == CyclePhase.Luteal);
        HasFlow = days.Any(day => day.HasFlowLog);
        HasSymptoms = days.Any(day => day.HasSymptomLog);
        if (coloured.Count > 0)
            Note = UiTextCatalog.Get(coloured.Exists(day => day.IsPredictedFuture)
                ? "Cycle_Past_LegendNote"
                : "Cycle_Past_LegendEstimateNote");
    }

    /// <summary>The month has days in the menstrual colour.</summary>
    public bool HasMenstrual { get; }
    /// <summary>The month has days in the follicular colour.</summary>
    public bool HasFollicular { get; }
    /// <summary>The month has days in the ovulatory colour.</summary>
    public bool HasOvulatory { get; }
    /// <summary>The month has days in the luteal colour.</summary>
    public bool HasLuteal { get; }
    /// <summary>A day of the month has the filled flow mark.</summary>
    public bool HasFlow { get; }
    /// <summary>A day of the month has the open symptom mark.</summary>
    public bool HasSymptoms { get; }
    /// <summary>Says that phases are estimates, and what the lighter days are when there are any.</summary>
    public string Note { get; } = string.Empty;
    /// <summary>True when there is a phase note.</summary>
    public bool HasNote => Note.Length > 0;
    /// <summary>True when the month shows anything to explain.</summary>
    public bool IsVisible => HasNote || HasFlow || HasSymptoms;
}
