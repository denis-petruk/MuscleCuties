using MuscleCuties.Core.Domain.Workout.Planning.V2;
using MuscleCuties.Core.Models.Enums.Workout;

namespace MuscleCuties.Core.Domain.Workout.Planning;

/// <summary>A complete dose variant from the reviewed programming source, never an HTTP input.
/// WorkSeconds is per side per set. WarmupSetSeconds is the full time for one warm-up set.
/// RestSeconds is between consecutive working sets; boundary transitions belong in setup.</summary>
public sealed record ReadyDose(int ExerciseId, string DoseId, ExerciseTimingMethod TimingMethod, int WorkingSets,
    int? RepsMin, int? RepsMax, int? SecondsPerRep, int? WorkSeconds, int RestSeconds,
    int WarmupSets, int? WarmupSetSeconds, int? TargetRir, SessionLoadStatusV2 LoadMode, decimal? LoadKg, bool GoalFallback = false);

/// <summary>Choices already joined to this template slot's reviewed allowed identities and prescription rules.</summary>
public sealed record ReadySlot(string Id, IEnumerable<ReadyDose?> Options)
{
    /// <summary>Every exercise that belongs in this slot, eligible or not, so a slot emptied by an injury can be told
    /// from one that never had content.</summary>
    public IReadOnlySet<int> MemberIds { get; init; } = new HashSet<int>();
    /// <summary>True for a saved day when this slot may stay empty: its stored exercise loads an injured area, or the day
    /// was saved without the slot.</summary>
    public bool MayStayEmpty { get; init; }
}
public sealed record ReadyTemplate(TemplateVolumeFloor Floor, WorkoutActivityType Activity, decimal? PreparationSeconds,
    decimal? CooldownSeconds, decimal? FinisherSeconds, IReadOnlyList<ReadySlot> Slots, string VariantId = "standard",
    int? MaximumExercises = null, int? MaximumWorkingSets = null,
    int? DirectSetCeiling = null, IReadOnlyDictionary<int,string>? PrimaryMuscles = null);
public sealed record ReadyMovement(string SlotId, ReadyDose Dose, decimal SetupMinutes, int Sides, decimal TotalSeconds);
public sealed record ReadyPrescription(string TemplateId, WorkoutActivityType Activity, decimal PreparationSeconds,
    decimal CooldownSeconds, decimal FinisherSeconds, IReadOnlyList<ReadyMovement> Movements, decimal TotalSeconds)
{
    /// <summary>The independent timing components that reconcile the returned dose to its total.</summary>
    public WorkoutTimingBreakdownV2? DurationBreakdown { get; init; }
}
public enum ReadyWorkoutOutcome { Ready, Adapted, NoFit, InvalidData, UnknownSafety, StaleSafety, HardStop, SearchFailure, ServiceUnavailable }
public sealed record ReadyWorkoutDecision(ReadyWorkoutOutcome Outcome, string NextAction, IReadOnlyList<string> Reasons,
    DateOnly? NextPermittedDate = null, ReadyPrescription? Prescription = null);

public sealed record ReadyWeeklyDecision(ReadyWorkoutOutcome Outcome, string NextAction, IReadOnlyList<string> Reasons,
    IReadOnlyList<ReadyPrescription> Sessions);
