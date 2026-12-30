using MuscleCuties.Core.Models.Enums.Users;
using MuscleCuties.Core.Models.Enums.Workout;

namespace MuscleCuties.Core.Domain.Workout.Planning;

/// <summary>Empty is an answer; absent, ambiguous and invalid are not.</summary>
public enum ReadyFieldState { Absent, Present, LegacyAmbiguous, Invalid, Stale }

/// <summary>Only a present field carries a value, including an explicitly empty collection.</summary>
public sealed record ReadyField<T>(ReadyFieldState State, T? Value = default);

/// <summary>Persisted choices at the profile revision, before legacy defaults and lossy projections.</summary>
public sealed record ReadyProfileEvidence(
    int? Revision, ReadyField<UserGoal?> Goal, ReadyField<Equipment?> Equipment,
    ReadyField<IReadOnlySet<WorkoutActivityType>> Activities, ReadyField<IReadOnlySet<DayOfWeek>> Weekdays,
    ReadyField<IReadOnlyDictionary<WorkoutActivityType, int>> Minutes,
    ReadyField<IReadOnlySet<int>> ExcludedExerciseIds);

/// <summary>Only the applicable account day and stamped answer version can establish freshness.
/// Four measured readiness values do not assess systemic symptoms.</summary>
public sealed record ReadySafetyEvidence(
    DateOnly? AccountDate, long? AnswerRevision, ReadyFieldState ActivityAnswers,
    ReadyFieldState HiitCapture, DateOnly? HiitCaptureDate, long? HiitTimeZoneVersion,
    ReadyField<bool?> SystemicHold, string? PopulationLimitation);

/// <summary>Account-local injury clearance evidence; a missing or stale clearance is not a release.</summary>
public sealed record ReadyInjuryEvidence(InjuryFlag Site, DateOnly? ClaimedClearance, ReadyFieldState Clearance,
    bool? ClinicianAdvisedAvoid);

/// <summary>Cross-checked catalog identity is separate from local review tags and dose-floor evidence.</summary>
public sealed record ReadyWorkoutEvidence(ReadyProfileEvidence Profile, ReadySafetyEvidence Safety,
    IReadOnlySet<int> MatchedReviewExerciseIds, IReadOnlyDictionary<int, string> ReviewedExerciseConditions,
    IReadOnlySet<string> ProvenFloorTemplateIds,
    IReadOnlyList<ReadyInjuryEvidence> Injuries);

public enum ReadyOrigin { Explicit, Saved, Observed, Default }
public sealed record ReadyChoice<T>(T Value, ReadyOrigin Origin);
public enum ReadySchedule { Today, Future, Undated, Unconfirmed }
public enum ReadyFailureKind { NoFit, InvalidData, UnknownSafety, StaleSafety, HardStop }
public sealed record ReadyInputFailure(ReadyFailureKind Kind, string Reason);

/// <summary>Only choices, never assertions about clearance, review or activity capability.</summary>
public sealed record ReadyWorkoutIntent(
    DateOnly? LocalDate = null, IReadOnlySet<DayOfWeek>? Weekdays = null, int? MaximumMinutes = null,
    UserGoal? Goal = null, Equipment? Equipment = null, IReadOnlySet<WorkoutActivityType>? Activities = null,
    IReadOnlySet<int>? ExcludedExerciseIds = null);

/// <summary>Additional trusted restrictions and observations from the same snapshot as ReadyWorkoutEvidence.</summary>
public sealed record ReadyWorkoutFacts
{
    public bool RequiresSystemicEvidence { get; init; }
    public bool KnownSystemicStop { get; init; }
    public bool RestToday { get; init; }
    public IReadOnlySet<DateOnly> UnavailableDates { get; init; } = new HashSet<DateOnly>();
    public IReadOnlySet<DayOfWeek> UnavailableDays { get; init; } = new HashSet<DayOfWeek>();
    public IReadOnlySet<WorkoutActivityType> ProhibitedActivities { get; init; } = new HashSet<WorkoutActivityType>();
    public IReadOnlyList<ActivitySafetyAnswers> ActivityAnswers { get; init; } = [];
    public IReadOnlyList<V2.CardioActualRecordV2> PriorCardio { get; init; } = [];
    public IReadOnlyList<V2.ObservedSetRecordV2> PriorSets { get; init; } = [];
    public IReadOnlyList<V2.PainRestrictionV2> Pain { get; init; } = [];
    public InjuryFlag ActiveInjuries { get; init; }
    public IReadOnlySet<MovementPattern> BlockedPatterns { get; init; } = new HashSet<MovementPattern>();
    public IReadOnlySet<ActivityDemandTag> BlockedDemands { get; init; } = new HashSet<ActivityDemandTag>();
    public IReadOnlySet<int> RestrictedExerciseIds { get; init; } = new HashSet<int>();
    public bool HasUnmappedBodyZoneLimitation { get; init; }
    public IReadOnlySet<string>? AcknowledgedSubstitutionPairs { get; init; }
    public EquipmentCapabilities? Capabilities { get; init; }
    public ActivityExperience? StrengthExperience { get; init; }
}

/// <summary>A successful input resolution is not a prescription or authorization to start.</summary>
public sealed record ReadyResolvedInputs(ReadyChoice<UserGoal> Goal, ReadyChoice<Equipment> Equipment,
    ReadyChoice<IReadOnlyList<WorkoutActivityType>> Activities, ExerciseEligibilityContext Eligibility,
    IReadOnlyDictionary<WorkoutActivityType, int?> MaximumMinutes, IReadOnlySet<DayOfWeek>? Weekdays,
    ReadySchedule Schedule, DateOnly? NextPermittedDate, int PreferredStrengthDays,
    StrengthTemplateSplit Split = StrengthTemplateSplit.FullBody);

public sealed record ReadyInputResult(ReadyResolvedInputs? Inputs, ReadyInputFailure? Failure);
