namespace MuscleCuties.Core.Domain.Workout.Planning;

/// <summary>What the response policy decided for one exercise.</summary>
public enum TrainingResponseAction
{
    Calibrate = 0,
    Hold = 1,
    IncreaseLoad = 2,
    DecreaseLoad = 3,
    AddTargetSet = 4,
    ReduceRecoveryDemand = 5,
    RestoreDemand = 6
}

/// <summary>One completed working set, compared with its frozen prescription.</summary>
public sealed record TrainingResponseSet(
    int Number,
    int Reps,
    decimal LoadKg,
    int? Rir,
    bool TechniqueAcceptable,
    int? LeftReps = null,
    int? RightReps = null);

/// <summary>The catalog and movement facts the response policy may compare.</summary>
public sealed record TrainingResponseExercise(
    int ExerciseId,
    string Pattern,
    bool IsCompound,
    bool IsUnilateral,
    bool IsBodyweightOnly,
    decimal? LoadIncrementKg,
    IReadOnlyList<string> EquipmentCodes,
    bool IsGluteDominant);

/// <summary>One completed exposure of an exercise against its immutable prescription.</summary>
public sealed record TrainingResponseExposure(
    Guid SessionId,
    DateOnly LocalDate,
    DateTimeOffset CompletedAtUtc,
    int ExerciseId,
    int PrescribedSets,
    int MinReps,
    int MaxReps,
    int TargetRir,
    int RestSeconds,
    int OrderIndex,
    string? SlotId,
    bool IsOptional,
    IReadOnlyList<string> EquipmentCodes,
    IReadOnlyList<TrainingResponseSet> Sets,
    bool PrescriptionComplete,
    bool IsDeload);

/// <summary>The next comparable prescription for one exercise.</summary>
public sealed record TrainingResponsePrescription(
    int WorkingSets,
    int MinReps,
    int MaxReps,
    int TargetRir,
    int RestSeconds,
    int OrderIndex,
    string? SlotId,
    bool IsOptional,
    int? BaselineWorkingSets = null);

/// <summary>One exercise's prescription and recorded exposures for this session.</summary>
public sealed record TrainingResponseExerciseInput(
    TrainingResponseExercise Exercise,
    TrainingResponsePrescription Prescription,
    decimal? CurrentLoadKg,
    IReadOnlyList<TrainingResponseExposure> Exposures);

/// <summary>All exercises and permitted signals for one response decision; no cycle phase enters.</summary>
public sealed record TrainingResponseSessionInput(
    IReadOnlyList<TrainingResponseExerciseInput> Exercises,
    bool ReturningAfterDetraining,
    bool RecoveryAdequate,
    bool HasUnresolvedPainOrSafetyStop,
    bool ConsentAllowsOptionalCycleSuggestion = false,
    bool HasRepeatedReliableCycleEvidence = false,
    bool CycleSafetyConcern = false,
    bool IsBeginner = false);

/// <summary>The next dose and explanation for one exercise.</summary>
public sealed record TrainingResponseDecision(
    int ExerciseId,
    TrainingResponseAction Action,
    decimal? PrescribedLoadKg,
    int WorkingSets,
    int? BaselineWorkingSets,
    int TargetRir,
    int MaxRir,
    string ExplanationCode);

/// <summary>The session-level working-set plan with before and after totals.</summary>
public sealed record TrainingResponseSetPlan(
    int BeforeWorkingSets,
    int AfterWorkingSets,
    string ExplanationCode,
    IReadOnlyDictionary<int, int> WorkingSetsByExerciseId);

/// <summary>An optional personal suggestion that never changes dose.</summary>
public sealed record TrainingResponseOptionalSuggestion(string ExplanationCode);

/// <summary>The deterministic result for one session.</summary>
public sealed record TrainingResponseSessionDecision(
    string PolicyVersion,
    IReadOnlyList<TrainingResponseDecision> Exercises,
    TrainingResponseSetPlan SetPlan,
    TrainingResponseOptionalSuggestion? OptionalSuggestion);
