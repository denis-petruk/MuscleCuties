using MuscleCuties.Core.Models.Enums.Cycle;
using MuscleCuties.Core.Models.Enums.Workout;

namespace MuscleCuties.Core.Models.Workout.Planning;

/// <summary>One active injury, which removes the exercises it contraindicates.</summary>
public sealed record Injury(InjuryFlag Site, InjuryStatus Status, DateOnly Since);

/// <summary>One day's inputs for readiness, with unset signals left absent rather than zero.</summary>
public sealed record DailyInputs(
    DateOnly Date,
    double SleepHours,
    double Sleep3dAvg,
    int StepsYesterday,
    int Steps7dAvg,
    int Energy,
    int Pain,
    bool Bloating,
    double? WeightKg,
    int? RestingHeartRate = null,
    double? AverageActiveEnergyKcal = null,
    SleepQuality? SleepQuality = null,
    WorkoutLoad? PreviousDayLoad = null)
{
}

/// <summary>The computed readiness for a day, with the band it implies.</summary>
public sealed record Readiness(
    int Score,
    ReadinessTier Tier,
    IReadOnlyDictionary<string, int> Breakdown);

/// <summary>The per-phase baselines readiness compares against.</summary>
public sealed record CyclePhaseBaselines(
    PhaseBaseline Menstrual,
    PhaseBaseline Follicular,
    PhaseBaseline Ovulatory,
    PhaseBaseline Luteal)
{
    /// <summary>The baselines used when she has no cycle data.</summary>
    public static CyclePhaseBaselines Default => new(
        new PhaseBaseline(3, 2),
        new PhaseBaseline(1, 4),
        new PhaseBaseline(2, 5),
        new PhaseBaseline(3, 3));

    /// <summary>The baseline for one phase, falling back to the default for an unknown one.</summary>
    public PhaseBaseline ForPhase(CyclePhase phase)
    {
        return phase switch
        {
            CyclePhase.Menstrual => Menstrual,
            CyclePhase.Follicular => Follicular,
            CyclePhase.Ovulatory => Ovulatory,
            CyclePhase.Luteal => Luteal,
            _ => Follicular
        };
    }
}

/// <summary>One phase's expected signals, which a deviation is scored against.</summary>
public sealed record PhaseBaseline(int Pain, int Energy);
