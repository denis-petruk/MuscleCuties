using MuscleCuties.Core.Domain.Workout.Planning;
using MuscleCuties.UseCases.Features.Workout.Overview.Contracts;

namespace MuscleCuties.UseCases.Features.Workout.Planning.Contracts;

/// <summary>Append-only rolling-plan contract constants.</summary>
public static class RollingPlanContract
{
    public const string Version = "1";
    public const int SupportedVersion = 1;
}

/// <summary>Stable resolution outcomes shared by adapters and clients.</summary>
public static class RollingPlanResolutionOutcome
{
    public const string Ready = nameof(RollingPlanOutcome.Ready);
    public const string Adapted = nameof(RollingPlanOutcome.Adapted);
    public const string Rest = nameof(RollingPlanOutcome.Rest);
    public const string Unsolved = nameof(RollingPlanOutcome.Unsolved);
    public const string ServiceUnavailable = nameof(RollingPlanOutcome.ServiceUnavailable);
}

/// <summary>Fixed, versioned diagnostic codes without health details.</summary>
public static class RollingPlanDiagnosticCode
{
    public const string Resolved = "RollingPlanResolved";
    public const string Adapted = "RollingPlanAdapted";
    public const string Rest = "RollingPlanRest";
    public const string Unsolved = "RollingPlanUnsolved";
    public const string ServiceUnavailable = "RollingPlanServiceUnavailable";
    public const string InvalidAccount = "RollingPlanInvalidAccount";
    public const string InvalidRequest = "RollingPlanInvalidRequest";
    public const string UnsupportedContractVersion = "RollingPlanUnsupportedContractVersion";
    public const string StalePlanVersion = "RollingPlanStalePlanVersion";
    public const string StaleCatalogVersion = "RollingPlanStaleCatalogVersion";
    public const string StaleEvidenceVersion = "RollingPlanStaleEvidenceVersion";
    public const string StaleTimeZone = "RollingPlanStaleTimeZone";
    public const string IdempotencyKeyReused = "RollingPlanIdempotencyKeyReused";
    public const string SnapshotUnavailable = "RollingPlanSnapshotUnavailable";
    public const string StoreUnavailable = "RollingPlanStoreUnavailable";
    public const string StaleOccurrence = "RollingPlanStaleOccurrence";
    public const string OccurrenceAdjustmentWritesDisabled = "RollingPlanOccurrenceAdjustmentWritesDisabled";
}

/// <summary>Additive read-only adjustment contracts. Legacy callers remain unchanged.</summary>
public sealed record RollingAdjustmentPreviewRequest(
    Guid OccurrenceId,
    string AdjustmentKind,
    string? PreferredSwapExerciseId = null,
    int? TargetDurationMinutes = null,
    int? ExpectedPlanVersion = null);

/// <summary>One exercise or occurrence prescription change shown before an explicit commit.</summary>
public sealed record RollingExerciseChange(
    string ExerciseId,
    int? BeforeSets,
    int? AfterSets,
    string? BeforeExerciseId,
    string? AfterExerciseId);

/// <summary>Read-only preview of a shorter, easier or safe-swap adjustment.</summary>
public sealed record RollingAdjustmentPreview(
    string Outcome,
    string AdjustmentKind,
    Guid OccurrenceId,
    int? BeforeDurationMinutes,
    int? AfterDurationMinutes,
    IReadOnlyList<RollingExerciseChange> ExerciseChanges,
    string ReasonCode,
    Guid? AdjustmentId,
    bool CanUndo,
    bool IsReadOnly,
    bool SessionStarted);

/// <summary>Supported preview kinds shared by the API and clients.</summary>
public static class RollingAdjustmentKind
{
    public const string Shorter = "Shorter";
    public const string EasierVariation = "EasierVariation";
    public const string SafeSwap = "SafeSwap";
}

/// <summary>Additive read-only request for one exact occurrence; the server derives everything else.</summary>
public sealed record OccurrencePrescriptionReadRequest(
    Guid DayId,
    Guid PlanId,
    Guid RevisionId,
    string? AdjustmentKind = null,
    int? TargetDurationSeconds = null,
    int? PlanningSessionIndex = null,
    string? SlotId = null,
    int? SwapExerciseId = null);

/// <summary>The effective projection and, when an intent was named, one exact proposal. Never writes.</summary>
public sealed record OccurrencePrescriptionReadResponse(
    string Outcome,
    string ReasonCode,
    OccurrenceProjection Projection,
    OccurrenceProposal? Proposal)
{
    public bool IsReadOnly => true;

    /// <summary>The current active edit's version, when one is active, so Undo can name it exactly.</summary>
    public long? ActiveAdjustmentVersion { get; init; }
}

/// <summary>One server-derived Apply intent for the existing one-occurrence route. No client user or dose.</summary>
public sealed record OccurrenceAdjustmentApplyDto(
    Guid DayId,
    Guid PlanId,
    Guid RevisionId,
    string AdjustmentKind,
    int? TargetDurationSeconds = null,
    int? PlanningSessionIndex = null,
    string? SlotId = null,
    int? SwapExerciseId = null);

/// <summary>One exact-version Undo intent for the existing one-occurrence route.</summary>
public sealed record OccurrenceAdjustmentUndoDto(
    Guid DayId,
    Guid PlanId,
    Guid RevisionId,
    Guid AdjustmentId,
    long ExpectedVersion);

/// <summary>Dedicated mutually exclusive Apply or Undo intent; never mixed with legacy adjustments.</summary>
public sealed record OccurrenceAdjustmentCommandDto(
    OccurrenceAdjustmentApplyDto? Apply = null,
    OccurrenceAdjustmentUndoDto? Undo = null);

/// <summary>Server switch for occurrence adjustment writes. Off by default until the bound Start parity exists.</summary>
public sealed record OccurrenceAdjustmentWriteMode(bool Enabled = false);

/// <summary>The durable result of one Apply or Undo, including the exact version and effective stamp.</summary>
public sealed record RollingOccurrenceAdjustmentReceipt(
    string Outcome,
    string Kind,
    Guid DayId,
    Guid PlanId,
    Guid RevisionId,
    Guid AdjustmentId,
    long AdjustmentVersion,
    string BaselineFingerprint,
    string ProposalFingerprint,
    string? InspectedStamp,
    string? EffectiveStamp,
    bool Replayed,
    bool CanUndo,
    IReadOnlyList<OccurrencePrescriptionSlot> Before,
    OccurrenceComponentSeconds? BeforeSeconds,
    IReadOnlyList<OccurrencePrescriptionSlot> After,
    OccurrenceComponentSeconds? AfterSeconds);

/// <summary>Future recurring preference kept separate from one-off occurrence overrides.</summary>
public sealed record RollingFuturePreferenceDto(
    IReadOnlyList<DayOfWeek>? AvailableWeekdays = null,
    int? SessionsPerWeek = null,
    string? StrengthStyle = null);

/// <summary>Request to resolve the current plan or apply one explicit adjustment.</summary>
public sealed record ResolveWorkoutPlanRequest(
    DateOnly LocalDate,
    string? TimeZoneId = null,
    string? IdempotencyKey = null,
    string? CatalogVersion = null,
    string? EvidenceFingerprint = null,
    int? ActivePlanVersion = null,
    bool ReplaceConfirmed = false,
    Guid? OneOffMoveOccurrenceId = null,
    DateOnly? MoveTargetDate = null,
    Guid? RestOccurrenceId = null,
    Guid? UndoAdjustmentId = null,
    RollingFuturePreferenceDto? FuturePreference = null,
    int ContractVersion = RollingPlanContract.SupportedVersion,
    bool ReplaceFuture = false,
    bool PreviewOnly = false,
    RollingAdjustmentPreviewRequest? AdjustmentPreview = null,
    OccurrenceAdjustmentCommandDto? OccurrenceAdjustment = null);

/// <summary>Additive plan metadata for clients that need the full rolling snapshot.</summary>
public sealed record RollingPlanStrategyDto(string Goal, string StrengthStyle, int DaysPerWeek, int SessionMinutes,
    int DefaultWorkingSets, bool IsBeginner);

public sealed record RollingPlanCycleDto(int StableWeekIndex, int? RecoveryWeekIndex, string State);

public sealed record RollingPlanOccurrenceDto(
    Guid? OccurrenceId,
    Guid? SourceOccurrenceId,
    DateOnly LocalDate,
    DateOnly? OriginalLocalDate,
    DateOnly? MovedFromLocalDate,
    string Type,
    bool IsOptional,
    bool IsPriority,
    bool IsRest,
    bool IsStarted,
    bool IsCarriedPriority,
    string Relationship,
    int? SetCount,
    string Action,
    string ReasonCode)
{
    /// <summary>The active one-off adjustment identity when this occurrence can be undone.</summary>
    public Guid? AdjustmentId { get; init; }

    /// <summary>The server's answer for each offered one-time move date of an unstarted session.</summary>
    public IReadOnlyList<RollingMoveDateDto>? MoveDates { get; init; }
}

/// <summary>One offered date; the server accepts it when the reason is null, or Recovery, which is a warning.</summary>
public sealed record RollingMoveDateDto(DateOnly Date, string? BlockedReason);

/// <summary>The real reason behind a safety review hold, so the app can name it and offer only a way out that works.</summary>
public static class RollingSafetyCause
{
    public const string Injury = "Injury";
    public const string CheckInPain = "CheckInPain";
    public const string PlanUpdate = "PlanUpdate";
    public const string Offline = "Offline";
    public const string Other = "Other";
}

/// <summary>One side of a replacement: workouts a week and the shortest and longest session.</summary>
public sealed record RollingPlanFactsDto(int WorkoutsPerWeek, int ShortestMinutes, int LongestMinutes);

/// <summary>Both plans in the same facts, and the exercises that leave and join.</summary>
public sealed record RollingPlanReplacementDto(RollingPlanFactsDto Current, RollingPlanFactsDto Proposed,
    IReadOnlyList<string> Removed, IReadOnlyList<string> Added);

/// <summary>Append-only rolling resolution response. Reading or resolving never starts a session.</summary>
public sealed record RollingPlanResolutionResponse(
    string ContractVersion,
    string Outcome,
    string NextAction,
    IReadOnlyList<string> ReasonCodes,
    bool Retryable,
    Guid? PlanId,
    Guid? RevisionId,
    int? PlanVersion,
    DateOnly LocalDate,
    string TimeZoneId,
    WorkoutOverviewResponse? Overview,
    WorkoutListEntry? TodayWorkout,
    Guid? PendingWriteId,
    IReadOnlyDictionary<Guid, DateOnly>? MovedOccurrenceDates,
    string DiagnosticCode)
{
    public RollingPlanStrategyDto? Strategy { get; init; }
    public RollingPlanCycleDto? Cycle { get; init; }
    public IReadOnlyList<RollingPlanOccurrenceDto>? Occurrences { get; init; }
    public RollingPlanSession? ActiveSession { get; init; }
    public string? CatalogVersion { get; init; }
    public string? EvidenceFingerprint { get; init; }
    public bool IsReadOnly { get; init; } = true;
    public bool SessionStarted { get; init; }
    public bool RequiresReplacementConfirmation { get; init; }
    public bool RequiresSafetyReview { get; init; }
    /// <summary>Why the review hold applies, one of <see cref="RollingSafetyCause"/>; null when not reported.</summary>
    public string? SafetyCause { get; init; }
    /// <summary>True when a symptom logged today deserves a notice; training stays available.</summary>
    public bool SymptomNotice { get; init; }
    /// <summary>What a new account can change so its first plan can be built; null once a plan exists.</summary>
    public RollingPlanSetupDto? Setup { get; init; }
    /// <summary>The upcoming sessions and what a requested replacement would make of them; null for any other answer.</summary>
    public RollingPlanReplacementDto? Replacement { get; init; }
    public RollingAdjustmentPreview? AdjustmentPreview { get; init; }
    public RollingOccurrenceAdjustmentReceipt? OccurrenceAdjustment { get; init; }
}
