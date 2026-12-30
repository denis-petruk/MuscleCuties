using MuscleCuties.Core.Domain.Cycle;
using MuscleCuties.Core.Models.Enums.Cycle;

namespace MuscleCuties.Core.Domain.Workout.Planning;

/// <summary>A logged symptom with its date.</summary>
public sealed record CycleSafetySymptom(DateOnly Date, string Type, int Severity);
/// <summary>Whether pain is new or worse today, whether familiar symptoms are logged (either one eases the day),
/// and whether another symptom deserves a notice. None of them pauses a workout.</summary>
public sealed record CycleReadinessSafetyDecision(bool NewPain, bool RoutineSymptoms, bool SymptomNotice = false);

/// <summary>Only comparable recorded evidence can establish an unchanged symptom or pain level.</summary>
public static class CycleReadinessSafetyRule
{
    private const int NoPain = 0;
    private const int MaximumPain = 10;

    /// <summary>
    /// Pain that is new or worse, or a familiar symptom, eases today's session. A symptom without a comparable
    /// earlier record asks for a notice, and the person decides whether to train or rest. Nothing here holds it.
    /// </summary>
    public static CycleReadinessSafetyDecision Evaluate(DateOnly today, CyclePhase phase, bool phaseReliable,
        int? todayPain, int? previousPain, IReadOnlyList<CycleSafetySymptom> symptoms)
    {
        var newPain = todayPain is < NoPain or > MaximumPain || previousPain is < NoPain or > MaximumPain ||
            todayPain is > NoPain && (previousPain is null || todayPain > previousPain);
        var current = symptoms.Where(x => x.Date == today).ToArray();
        // Owner decision 2026-12-22: a logged symptom never pauses a workout. Only familiar period cramps or
        // fatigue still count: they drop one optional set and hold a load increase for the day.
        var routine = current.Length > 0 && phaseReliable && phase == CyclePhase.Menstrual && current.All(symptom =>
            Enum.TryParse<SymptomType>(symptom.Type, true, out var type) &&
            type is (SymptomType.Cramps or SymptomType.Fatigue) &&
            symptom.Severity is >= CycleSymptomRule.MinimumSeverity and <= CycleSymptomRule.MaximumSeverity &&
            symptoms.Any(previous => previous.Date < today &&
                today.DayNumber - previous.Date.DayNumber <= CycleReadinessPrescriptionRule.PatternObservationWindowDays &&
                string.Equals(previous.Type, symptom.Type, StringComparison.OrdinalIgnoreCase) &&
                previous.Severity >= symptom.Severity && previous.Severity <= CycleSymptomRule.MaximumSeverity));
        return new(newPain, !newPain && routine, current.Length > 0 && !routine);
    }
}
