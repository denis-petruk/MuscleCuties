namespace MuscleCuties.Core.Domain.Workout.Planning;

/// <summary>What the rolling planner does to the current plan on open or explicit intent.</summary>
public enum RollingPlanAction
{
    None = 0,
    CreateFirst = 1,
    Keep = 2,
    ReviseFuture = 3,
    ReplaceFuture = 4
}

/// <summary>The externally observable resolution state.</summary>
public enum RollingPlanOutcome
{
    Ready = 0,
    Adapted = 1,
    Rest = 2,
    Unsolved = 3,
    ServiceUnavailable = 4
}

/// <summary>What happens to one planned occurrence in the decision.</summary>
public enum RollingOccurrenceAction
{
    Keep = 0,
    Create = 1,
    Move = 2,
    CarryPriority = 3,
    Rest = 4,
    Restore = 5,
    Reschedule = 6
}

/// <summary>Long-term strategy; stable cycle state stays separate and cannot change dose by phase.</summary>
public sealed record RollingStrategy(
    string Goal,
    string StrengthStyle,
    int DaysPerWeek,
    int SessionMinutes,
    int DefaultWorkingSets,
    bool IsBeginner = false);

/// <summary>Stable training cycle state; no predicted phase or health detail is needed.</summary>
public sealed record RollingCycleState(int StableWeekIndex, int? RecoveryWeekIndex = null);

/// <summary>Long-lived plan identity and version; occurrences are supplied separately.</summary>
public sealed record RollingPlanState(
    Guid PlanId,
    Guid RevisionId,
    int Version,
    string CatalogVersion,
    string EvidenceFingerprint,
    DateOnly StartDate,
    // False for an accepted plan, which keeps its own dates and regeneration path.
    bool IsRolling = true);

/// <summary>Active session identity that a plan resolution must never start or rewrite.</summary>
public sealed record RollingPlanSession(
    Guid SessionId,
    Guid OccurrenceId,
    Guid? ActiveTimerIntervalId = null,
    DateTimeOffset? TimerDeadlineUtc = null,
    int CompletedSets = 0,
    bool IsPaused = false);

/// <summary>One planned occurrence with enough history to keep stable identity and one-off overrides.</summary>
public sealed record RollingOccurrence(
    Guid OccurrenceId,
    DateOnly LocalDate,
    int DayOrder,
    bool IsPriority,
    bool IsOptional,
    bool IsRest,
    bool IsCompleted,
    bool IsStarted,
    bool IsMissed,
    int Sets,
    bool IsRecovery = false,
    DateOnly? OriginalLocalDate = null,
    Guid? AdjustmentId = null,
    int OriginalSets = 0,
    // Empty means the muscles are unknown and recovery fails closed; null means they were not read.
    IReadOnlySet<string>? MuscleGroups = null,
    // The training days in effect when a one-time move was made; the move holds while they stay the same.
    IReadOnlySet<DayOfWeek>? MovedUnderWeekdays = null);

/// <summary>A completed exposure used only as observable history, never rewritten by rolling.</summary>
public sealed record RollingExposure(
    Guid SessionId,
    DateOnly LocalDate,
    int ExerciseId,
    int CompletedSets,
    int PlannedSets,
    bool IsDeload,
    bool IsComplete);

/// <summary>Safety/catalog gates; any stale or unresolved flag fails closed.</summary>
public sealed record RollingSafety(
    bool RequiresReview,
    bool HasUnresolvedPainOrRedFlag,
    bool IsStale,
    IReadOnlyList<Guid>? BlockedOccurrenceIds = null,
    bool HasEligibleContent = true);

/// <summary>Recurring future availability or style preference, kept separate from one-off overrides.</summary>
public sealed record RollingFuturePreference(
    IReadOnlySet<DayOfWeek> AvailableWeekdays,
    int SessionsPerWeek,
    string? StrengthStyle = null);

/// <summary>All facts for one rolling decision; no phase or private health detail is required.</summary>
public sealed record RollingPlanInput(
    Guid AccountId,
    DateOnly LocalDate,
    string TimeZoneId,
    int TimeZoneVersion,
    RollingStrategy Strategy,
    RollingCycleState Cycle,
    RollingPlanState? ActivePlan,
    RollingPlanSession? ActiveSession,
    IReadOnlyList<RollingOccurrence> Occurrences,
    IReadOnlyList<RollingExposure> CompletedExposures,
    IReadOnlySet<DayOfWeek> AvailableWeekdays,
    RollingSafety Restrictions,
    string CatalogVersion,
    string EvidenceFingerprint,
    RollingIntent Intent);

/// <summary>Explicit caller intent; ordinary first content never needs replacement confirmation.</summary>
public sealed record RollingIntent(
    bool ExplicitReplace = false,
    bool ReplacementConfirmed = false,
    Guid? OneOffMoveOccurrenceId = null,
    DateOnly? MoveTargetDate = null,
    Guid? RestOccurrenceId = null,
    Guid? UndoAdjustmentId = null,
    RollingFuturePreference? FuturePreference = null);

/// <summary>One planned occurrence in the decision; started history is emitted unchanged.</summary>
public sealed record RollingOccurrencePlan(
    Guid? OccurrenceId,
    DateOnly LocalDate,
    RollingOccurrenceAction Action,
    bool IsRest,
    bool IsStarted,
    bool IsCarriedPriority,
    int Sets,
    string ReasonCode,
    Guid? SourceOccurrenceId = null,
    DateOnly? OriginalLocalDate = null,
    Guid? AdjustmentId = null);

/// <summary>The deterministic rolling decision consumed by preview, API, reconciliation and UI adapters.</summary>
public sealed record RollingPlanDecision(
    string PolicyVersion,
    RollingPlanAction Action,
    RollingPlanOutcome Outcome,
    IReadOnlyList<string> ReasonCodes,
    string Fingerprint,
    IReadOnlyList<RollingOccurrencePlan> Occurrences,
    IReadOnlyList<Guid> MissedPriorityOccurrenceIds,
    bool RequiresReplacementConfirmation,
    bool RequiresSafetyReview,
    RollingFuturePreference? FuturePreference);

/// <summary>What a date means for one moved session. Every value but Recovery refuses it; Recovery is a warning.</summary>
public static class RollingMoveBlock
{
    public const string Current = "Current";
    public const string Taken = "Taken";
    public const string RestChosen = "RestChosen";
    public const string Recovery = "Recovery";
}

/// <summary>Stable explanation codes shared by API, persistence, diagnostics and presentation adapters.</summary>
public static class RollingPlanReason
{
    public const string InvalidAccount = "RollingPlanInvalidAccount";
    public const string InvalidInput = "RollingPlanInvalidInput";
    public const string TimeZoneRequired = "RollingPlanTimeZoneRequired";
    public const string InvalidStrategy = "RollingPlanInvalidStrategy";
    public const string NoAvailableWeekdays = "RollingPlanNoAvailableWeekdays";
    public const string NoEligibleContent = "RollingPlanNoEligibleContent";
    public const string FirstPlanCreated = "RollingPlanFirstPlanCreated";
    public const string PlanCurrent = "RollingPlanCurrent";
    public const string ReplacementConfirmationRequired = "RollingPlanReplacementConfirmationRequired";
    public const string ReplacementFutureOnly = "RollingPlanReplacementFutureOnly";
    public const string NoDifferentPlan = "RollingPlanNoDifferentPlan";
    public const string MissedPriorityCarried = "RollingPlanMissedPriorityCarried";
    public const string NoSafeOpportunity = "RollingPlanNoSafeOpportunity";
    public const string ExplicitRest = "RollingPlanExplicitRest";
    public const string OneOffMove = "RollingPlanOneOffMove";
    public const string UndoApplied = "RollingPlanUndoApplied";
    public const string AdjustmentNotFound = "RollingPlanAdjustmentNotFound";
    public const string OccurrenceNotMovable = "RollingPlanOccurrenceNotMovable";
    public const string MoveTargetUnavailable = "RollingPlanMoveTargetUnavailable";
    public const string TrainingDaysChanged = "RollingPlanTrainingDaysChanged";
    public const string FuturePreferenceRecorded = "RollingPlanFuturePreferenceRecorded";
    public const string SafetyReviewRequired = "RollingPlanSafetyReviewRequired";
    public const string StaleSafetyVersion = "RollingPlanStaleSafetyVersion";
    public const string StaleCatalogVersion = "RollingPlanStaleCatalogVersion";
    public const string StaleEvidenceVersion = "RollingPlanStaleEvidenceVersion";
    public const string ShorterSession = "RollingPlanShorterSession";
    public const string EasierVariation = "RollingPlanEasierVariation";
    public const string SafeSwap = "RollingPlanSafeSwap";
    public const string OccurrenceStale = "RollingPlanOccurrenceStale";
    public const string OccurrenceAmbiguous = "RollingPlanOccurrenceAmbiguous";
    public const string OccurrenceDeprecated = "RollingPlanOccurrenceDeprecated";
    public const string OccurrenceNoChange = "RollingPlanOccurrenceNoChange";
    public const string OccurrenceDoesNotFit = "RollingPlanOccurrenceDoesNotFit";
    public const string OccurrenceAlreadyAdjusted = "RollingPlanOccurrenceAlreadyAdjusted";
    public const string OccurrenceAdjustmentWritesDisabled = "RollingPlanOccurrenceAdjustmentWritesDisabled";
}
