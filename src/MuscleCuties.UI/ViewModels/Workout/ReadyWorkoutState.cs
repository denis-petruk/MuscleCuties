using System.Diagnostics;
using MuscleCuties.Core.Domain.Workout.Planning;
using MuscleCuties.Infrastructure.Cloud;
using MuscleCuties.UseCases.Features.Workout.Planning.Contracts;

namespace MuscleCuties.UI.ViewModels.Workout;

/// <summary>The single presentation state shared by Today and Workout for the ready workout.</summary>
public enum ReadyWorkoutKind
{
    Preparing,
    Verified,
    Adapted,
    Returning,
    OneSafeChoice,
    Rest,
    Missed,
    Completed,
    Unscheduled,
    UnverifiedOffline,
    PendingSync,
    ServiceFailure,
    NoFit,
    SafetyBlocked,
    /// <summary>No plan has ever been built for this account.</summary>
    FirstSetup
}

/// <summary>Immutable projection of one rolling resolution. Reading it never starts or replaces a session.</summary>
public sealed record ReadyWorkoutState(
    ReadyWorkoutKind Kind,
    string PrimaryAction,
    string ReasonCode,
    string StatusKey,
    string StatusText,
    string Outcome,
    string NextAction,
    Guid? PlanId,
    Guid? RevisionId,
    int? PlanVersion,
    Guid? OccurrenceId,
    Guid? ActiveSessionId,
    Guid? PendingWriteId,
    DateTimeOffset? TimerDeadlineUtc,
    bool CanStart,
    bool CanResume,
    bool IsReadOnly,
    bool IsOffline,
    bool Retryable,
    IReadOnlyList<RollingPlanOccurrenceDto> Occurrences,
    bool IsPaused = false)
{
    /// <summary>True when a symptom logged today deserves a notice before the start. It never blocks the start.</summary>
    public bool SymptomNotice { get; init; }

    /// <summary>The effective prescription stamp the user inspected. Start sends this exact stamp.</summary>
    public string? InspectedStamp { get; init; }

    /// <summary>The durable active one-off edit identity when the server reports one for this occurrence.</summary>
    public Guid? ActiveAdjustmentId { get; init; }

    /// <summary>The durable active one-off edit version, so Undo can name the exact edit after a relaunch.</summary>
    public long? ActiveAdjustmentVersion { get; init; }

    /// <summary>What a new account can change to get its first plan.</summary>
    public RollingPlanSetupDto? Setup { get; init; }

    /// <summary>True when the durable server read names an active one-off edit for this occurrence.</summary>
    public bool HasActiveAdjustment => ActiveAdjustmentId is { } id && id != Guid.Empty &&
        ActiveAdjustmentVersion is > 0;

    /// <summary>Projection of the locked occurrence, used only to reach its authenticated exact session GET.</summary>
    public int? LockedSessionDayId => CanResume && ActiveSessionId is Guid session && session != Guid.Empty &&
        OccurrenceId is Guid occurrence && occurrence != Guid.Empty
        ? MuscleCuties.Core.Domain.Workout.WorkoutSessionActionRule.ToLegacyIdentifier(occurrence) : null;

    /// <summary>The numeric route of the selected full occurrence, only if unique in the verified plan.</summary>
    public int? BoundDayId
    {
        get
        {
            if (OccurrenceId is not Guid id || id == Guid.Empty) return null;
            var handle = MuscleCuties.Core.Domain.Workout.WorkoutSessionActionRule.ToLegacyIdentifier(id);
            var matching = Occurrences.Where(o => o.OccurrenceId is Guid candidate &&
                MuscleCuties.Core.Domain.Workout.WorkoutSessionActionRule.ToLegacyIdentifier(candidate) == handle).Take(2).ToArray();
            return matching is [{ IsRest: false } one] && one.OccurrenceId == id ? handle : null;
        }
    }

    public const string HelpRoute = "WorkoutGenerationPage";

    public static ReadyWorkoutState Preparing() => new(
        ReadyWorkoutKind.Preparing, "Wait", string.Empty, "Workout_Ready_Preparing",
        Get("Workout_Ready_Preparing"), string.Empty, string.Empty, null, null, null, null, null, null,
        null, false, false, true, false, false, []);

    public static ReadyWorkoutState FromResolution(RollingPlanResolutionResponse response,
        RollingPlanGatewayContext context, bool hasValidAccount, DateOnly localDate, string timeZoneId)
    {
        var reasons = response.ReasonCodes ?? [];
        var reasonCode = reasons.Count > 0 ? reasons[0] : RollingPlanReason.PlanCurrent;
        var reasonKey = RollingPlanUiCopy.ReasonKey(reasonCode);
        var occurrences = response.Occurrences ?? [];
        var active = response.ActiveSession;
        var planId = response.PlanId;
        var revisionId = response.RevisionId;
        var planVersion = response.PlanVersion;
        var occurrenceId = active?.OccurrenceId;
        var pendingWriteId = response.PendingWriteId;
        var timerDeadline = active?.TimerDeadlineUtc;
        var offline = !context.NetworkAvailable;
        var verificationStatus = offline ? "Workout_Ready_UnverifiedOffline" : "Workout_Rolling_Outcome_Retry";

        if (!hasValidAccount || reasons.Contains(RollingPlanReason.InvalidAccount))
            return Build(ReadyWorkoutKind.ServiceFailure, "SignIn", RollingPlanReason.InvalidAccount,
                "Workout_Rolling_Reason_AccountChanged", response, "SignIn", "Retry", null, null, null, null,
                null, null, null, context, occurrences, reasonKey: "Workout_Rolling_Reason_AccountChanged");
        if (!context.RestrictionsValid)
            return Build(offline ? ReadyWorkoutKind.UnverifiedOffline : ReadyWorkoutKind.ServiceFailure,
                "Retry", RollingPlanReason.StaleSafetyVersion,
                verificationStatus, response, "Reload", "Reload", null, null, null, null,
                null, null, null, context, occurrences, reasonKey: "Workout_Rolling_Reason_StalePlan", retryable: true);
        if (response.RequiresSafetyReview ||
            string.Equals(response.NextAction, "ReviewSafety", StringComparison.OrdinalIgnoreCase) ||
            reasons.Contains(RollingPlanReason.SafetyReviewRequired))
        {
            // Only an injury has a screen that can lift the hold; the rest get no button.
            var (action, holdKey) = response.SafetyCause switch
            {
                RollingSafetyCause.Injury => ("ReviewSafety", "Workout_Ready_HoldInjury"),
                RollingSafetyCause.CheckInPain => (string.Empty, "Workout_Ready_HoldPain"),
                RollingSafetyCause.PlanUpdate => (string.Empty, "Workout_Ready_HoldPlanUpdate"),
                RollingSafetyCause.Offline => (string.Empty, "Workout_Ready_HoldOffline"),
                RollingSafetyCause.Other => (string.Empty, "Workout_Session_StartSafetyReview"),
                _ => ("ReviewSafety", "Workout_Session_StartSafetyReview")
            };
            return Build(ReadyWorkoutKind.SafetyBlocked, action, RollingPlanReason.SafetyReviewRequired,
                holdKey, response, "ReviewSafety", string.Empty, planId, revisionId,
                planVersion, occurrenceId, active?.SessionId, pendingWriteId, timerDeadline, context, occurrences,
                reasonKey: string.Empty);
        }
        if (!string.IsNullOrWhiteSpace(response.TimeZoneId) && !string.IsNullOrWhiteSpace(timeZoneId) &&
            !string.Equals(response.TimeZoneId, timeZoneId, StringComparison.Ordinal))
            return Build(ReadyWorkoutKind.ServiceFailure, "Retry", RollingPlanReason.StaleEvidenceVersion,
                verificationStatus, response, "Reload", "Reload", planId, revisionId, planVersion,
                occurrenceId, active?.SessionId, pendingWriteId, timerDeadline, context, occurrences,
                reasonKey: "Workout_Rolling_Reason_StaleEvidence", retryable: true);
        if (response.LocalDate != default && localDate != default && response.LocalDate != localDate)
            return Build(ReadyWorkoutKind.ServiceFailure, "Retry", RollingPlanReason.StaleEvidenceVersion,
                verificationStatus, response, "Reload", "Reload", planId, revisionId, planVersion,
                occurrenceId, active?.SessionId, pendingWriteId, timerDeadline, context, occurrences,
                reasonKey: "Workout_Rolling_Reason_StaleEvidence", retryable: true);

        if (active is not null)
            return Build(ReadyWorkoutKind.Returning, "ResumeSession", reasonCode, "Workout_Ready_Returning",
                response, "ResumeSession", "StartSession", planId, revisionId, planVersion, active.OccurrenceId,
                active.SessionId, pendingWriteId, active.TimerDeadlineUtc, context, occurrences, reasonKey: reasonKey,
                canResume: true, isPaused: active.IsPaused);

        if (pendingWriteId is not null)
            return Build(ReadyWorkoutKind.PendingSync, "Retry", reasonCode, "Workout_Ready_PendingSync",
                response, "Retry", "StartSession", planId, revisionId, planVersion, occurrenceId, null,
                pendingWriteId, timerDeadline, context, occurrences, reasonKey: reasonKey, retryable: true);

        if (string.Equals(response.Outcome, RollingPlanResolutionOutcome.ServiceUnavailable, StringComparison.Ordinal) ||
            response.Retryable && string.IsNullOrWhiteSpace(response.Outcome))
            return Build(ReadyWorkoutKind.ServiceFailure, "Retry", RollingPlanDiagnosticCode.StoreUnavailable,
                "Workout_Rolling_Outcome_Retry", response, "Retry", "Retry", planId, revisionId, planVersion, null,
                null, null, null, context, occurrences, retryable: true);

        if (string.Equals(response.Outcome, RollingPlanResolutionOutcome.Unsolved, StringComparison.Ordinal))
        {
            if (offline && (response.Retryable ||
                            reasons.Contains(RollingPlanReason.StaleEvidenceVersion) ||
                            reasons.Contains(RollingPlanReason.StaleCatalogVersion) ||
                            reasons.Contains(RollingPlanReason.StaleSafetyVersion)))
                return Build(ReadyWorkoutKind.UnverifiedOffline, "Retry", reasonCode, "Workout_Ready_UnverifiedOffline",
                    response, "Reload", "Reload", planId, revisionId, planVersion, null, null, null, null, context,
                    occurrences, reasonKey: reasonKey ?? "Workout_Rolling_Reason_StaleEvidence", retryable: true);
            if (FirstSetupCopy.IsNeeded(response))
                return Build(ReadyWorkoutKind.FirstSetup, "SetUpWeek", reasonCode, FirstSetupCopy.BodyKey(response.Setup),
                    response, "SetUpWeek", string.Empty, null, null, null, null, null, null, null, context, occurrences,
                    reasonKey: string.Empty) with { Setup = response.Setup };
            if (reasons.Contains(RollingPlanReason.NoSafeOpportunity))
                return Build(ReadyWorkoutKind.OneSafeChoice, "ReviewConstraints", reasonCode,
                    "Workout_Ready_OneSafeChoice", response, "ReviewConstraints", string.Empty, planId, revisionId,
                    planVersion, null, null, null, null, context, occurrences, reasonKey: reasonKey);
            var noFit = reasons.Contains(RollingPlanReason.NoEligibleContent);
            return Build(ReadyWorkoutKind.NoFit, "ReviewConstraints", reasonCode,
                noFit ? "Workout_Ready_NoFit" : "Workout_Rolling_Outcome_Unsolved", response, "ReviewConstraints",
                string.Empty, planId, revisionId, planVersion, null, null, null, null, context, occurrences,
                reasonKey: noFit ? string.Empty : reasonKey, retryable: response.Retryable);
        }

        if (offline && (response.Retryable ||
                        reasons.Contains(RollingPlanReason.StaleEvidenceVersion) ||
                        reasons.Contains(RollingPlanReason.StaleCatalogVersion) ||
                        reasons.Contains(RollingPlanReason.StaleSafetyVersion)))
            return Build(ReadyWorkoutKind.UnverifiedOffline, "Retry", reasonCode, "Workout_Ready_UnverifiedOffline",
                response, "Reload", "Reload", planId, revisionId, planVersion, null, null, null, null, context,
                occurrences, reasonKey: reasonKey ?? "Workout_Rolling_Reason_StaleEvidence", retryable: true);

        if (string.Equals(response.Outcome, RollingPlanResolutionOutcome.Rest, StringComparison.Ordinal))
            return Build(ReadyWorkoutKind.Rest, "Rest", reasonCode, "Workout_Ready_Rest", response, "Rest",
                string.Empty, planId, revisionId, planVersion, null, null, pendingWriteId, timerDeadline, context,
                occurrences, reasonKey: reasonKey);

        if (response.TodayWorkout is { IsCompleted: true })
            return Build(ReadyWorkoutKind.Completed, "ViewHistory", reasonCode, "Workout_Ready_Completed", response,
                "ViewHistory", string.Empty, planId, revisionId, planVersion, null, null, pendingWriteId,
                timerDeadline, context, occurrences, reasonKey: reasonKey);

        var nonRest = occurrences.Where(item => !item.IsRest).ToArray();
        if (nonRest.Length == 0)
        {
            if (occurrences.Any(item => item.IsRest))
                return Build(ReadyWorkoutKind.Rest, "Rest", reasonCode, "Workout_Ready_Rest", response, "Rest",
                    string.Empty, planId, revisionId, planVersion, null, null, pendingWriteId, timerDeadline,
                    context, occurrences, reasonKey: reasonKey);
            return Build(ReadyWorkoutKind.NoFit, "ReviewConstraints", RollingPlanReason.NoEligibleContent,
                "Workout_Ready_NoFit", response, "ReviewConstraints", "Retry", planId, revisionId, planVersion,
                null, null, pendingWriteId, timerDeadline, context, occurrences,
                reasonKey: string.Empty);
        }

        var todayItems = nonRest.Where(item => item.LocalDate == response.LocalDate).ToArray();
        if (todayItems.Length > 1)
        {
            var exact = todayItems.Where(o => o.OccurrenceId is Guid id && response.TodayWorkout is not null &&
                MuscleCuties.Core.Domain.Workout.WorkoutSessionActionRule.ToLegacyIdentifier(id) ==
                response.TodayWorkout.WorkoutDayId).ToArray();
            if (exact.Length != 1)
                return Build(ReadyWorkoutKind.ServiceFailure, "Retry", RollingPlanReason.StaleEvidenceVersion,
                    verificationStatus, response, "Reload", "Reload", planId, revisionId,
                    planVersion, null, null, null, null, context, occurrences, retryable: true);
            todayItems = exact;
        }
        // Nothing planned today and a later session is a rest day, not a session to start early.
        if (todayItems.Length == 0 && !offline && planId is not null &&
            response.Outcome is RollingPlanResolutionOutcome.Ready or RollingPlanResolutionOutcome.Adapted &&
            nonRest.Any(item => item.LocalDate > response.LocalDate))
            return Build(ReadyWorkoutKind.Rest, "Rest", reasonCode, "Workout_Ready_Rest", response, "Rest",
                string.Empty, planId, revisionId, planVersion, null, null, pendingWriteId, timerDeadline, context,
                occurrences, reasonKey: reasonKey);
        var selected = todayItems.FirstOrDefault(item => item.IsStarted) ?? todayItems.FirstOrDefault() ??
                       nonRest.FirstOrDefault(item => item.LocalDate >= response.LocalDate) ?? nonRest[0];
        // An open session always arrives as ActiveSession (handled above). A started occurrence without one has no
        // exact session to resume: the server marks a completed occurrence as started, so it is shown as completed.
        if (selected.IsStarted || string.Equals(selected.Relationship, "Started", StringComparison.Ordinal))
            return Build(ReadyWorkoutKind.Completed, "ViewHistory", reasonCode, "Workout_Ready_Completed", response,
                "ViewHistory", string.Empty, planId, revisionId, planVersion, null, null, pendingWriteId,
                timerDeadline, context, occurrences, reasonKey: reasonKey);
        if (selected.IsCarriedPriority || string.Equals(selected.Relationship, "CarriedPriority",
                StringComparison.Ordinal))
            return Build(ReadyWorkoutKind.Missed, "StartSession", reasonCode, "Workout_Ready_Missed", response,
                "StartSession", string.Empty, planId, revisionId, planVersion, selected.OccurrenceId, null,
                pendingWriteId, timerDeadline, context, occurrences, reasonKey: reasonKey, canStart: true).WithSymptomNotice(response.SymptomNotice);

        var kind = string.Equals(response.Outcome, RollingPlanResolutionOutcome.Adapted, StringComparison.Ordinal)
            ? ReadyWorkoutKind.Adapted
            : ReadyWorkoutKind.Verified;
        var statusKey = kind == ReadyWorkoutKind.Adapted ? "Workout_Rolling_Outcome_Adapted" : "Workout_Rolling_Outcome_Ready";
        return Build(kind, "StartSession", reasonCode, statusKey, response, "StartSession", string.Empty, planId,
            revisionId, planVersion, selected.OccurrenceId, null, pendingWriteId, timerDeadline, context,
            occurrences, reasonKey: reasonKey, canStart: true).WithSymptomNotice(response.SymptomNotice);
    }

    public static ReadyWorkoutState TemporaryFailure(ReadyWorkoutState? previous)
    {
        previous ??= Preparing();
        var previousIsUsable = previous.Kind is not (ReadyWorkoutKind.Preparing or ReadyWorkoutKind.ServiceFailure);
        return previous with
        {
            Kind = ReadyWorkoutKind.ServiceFailure,
            PrimaryAction = "Retry",
            ReasonCode = RollingPlanDiagnosticCode.StoreUnavailable,
            StatusKey = "Workout_Rolling_Outcome_Retry",
            StatusText = Get("Workout_Rolling_Outcome_Retry"),
            NextAction = "Retry",
            PlanId = previousIsUsable ? previous.PlanId : null,
            RevisionId = previousIsUsable ? previous.RevisionId : null,
            PlanVersion = previousIsUsable ? previous.PlanVersion : null,
            OccurrenceId = previousIsUsable ? previous.OccurrenceId : null,
            ActiveSessionId = previousIsUsable ? previous.ActiveSessionId : null,
            PendingWriteId = previousIsUsable ? previous.PendingWriteId : null,
            TimerDeadlineUtc = previousIsUsable ? previous.TimerDeadlineUtc : null,
            Occurrences = previousIsUsable ? previous.Occurrences : [],
            CanStart = false,
            CanResume = false,
            IsReadOnly = true,
            Retryable = true,
            IsPaused = previousIsUsable && previous.IsPaused,
            SymptomNotice = false,
            InspectedStamp = null,
            ActiveAdjustmentId = null,
            ActiveAdjustmentVersion = null
        };
    }

    public static ReadyWorkoutState AccountChanged() => new(
        ReadyWorkoutKind.ServiceFailure, "SignIn", RollingPlanReason.InvalidAccount,
        "Workout_Rolling_Reason_AccountChanged", Get("Workout_Rolling_Reason_AccountChanged"), string.Empty, "Retry",
        null, null, null, null, null, null, null, false, false, true, false, false, []);

    private ReadyWorkoutState WithSymptomNotice(bool notice) => notice
        ? this with { SymptomNotice = true, StatusText = Get("Workout_Ready_SymptomNotice") }
        : this;

    private static ReadyWorkoutState Build(ReadyWorkoutKind kind, string action, string reasonCode, string statusKey,
        RollingPlanResolutionResponse response, string nextAction, string outcome, Guid? planId, Guid? revisionId,
        int? planVersion, Guid? occurrenceId, Guid? activeSessionId, Guid? pendingWriteId,
        DateTimeOffset? timerDeadline, RollingPlanGatewayContext context, IReadOnlyList<RollingPlanOccurrenceDto> occurrences,
        string? reasonKey = null, bool canStart = false, bool canResume = false, bool retryable = false,
        bool isPaused = false)
    {
        var resolvedReason = reasonKey ?? RollingPlanUiCopy.ReasonKey(reasonCode);
        var status = string.IsNullOrWhiteSpace(resolvedReason)
            ? Get(statusKey)
            : Format("Workout_Rolling_StatusFormat", Get(statusKey), Get(resolvedReason));
        return new ReadyWorkoutState(kind, action, reasonCode, statusKey, status,
            string.IsNullOrWhiteSpace(response.Outcome) ? outcome : response.Outcome,
            string.IsNullOrWhiteSpace(response.NextAction) ? nextAction : response.NextAction,
            planId, revisionId, planVersion, occurrenceId, activeSessionId, pendingWriteId, timerDeadline,
            canStart, canResume, true, !context.NetworkAvailable, retryable, occurrences, isPaused);
    }

    private static string Get(string key) => MuscleCuties.UI.Services.Localization.UiTextCatalog.Get(key);

    private static string Format(string key, string status, string reason) =>
        MuscleCuties.UI.Services.Localization.UiTextCatalog.Format(key, status, reason);
}

/// <summary>Owns the single rolling resolution and presentation state shared by Today and Workout.</summary>
public sealed class ReadyWorkoutStateTracker : IDisposable
{
    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(15);
    private readonly IRollingPlanGateway _gateway;
    private readonly Func<CancellationToken, Task<Guid?>> _accountIdProvider;
    private readonly Func<RollingPlanGatewayContext>? _contextProvider;
    private readonly TimeSpan _timeout;
    private readonly Func<Guid, CancellationToken, Task>? _recoverFinish;
    private readonly Func<CancellationToken, Task>? _acceptTimeZone;
    private readonly object _gate = new();
    private CancellationTokenSource _sessionCancellation = new();
    private Task<ReadyWorkoutState>? _inFlight;
    private Guid _inFlightAccount;
    private DateOnly _inFlightDay;
    private string _inFlightZone = string.Empty;
    private int _inFlightRevision;
    private int _revision;
    private int? _planVersion;
    private string _evidenceFingerprint = string.Empty;
    private ReadyWorkoutState _lastValid = ReadyWorkoutState.Preparing();
    private ReadyWorkoutState _state = ReadyWorkoutState.Preparing();
    private bool _disposed;

    public ReadyWorkoutStateTracker(IRollingPlanGateway gateway,
        Func<CancellationToken, Task<Guid?>> accountIdProvider,
        Func<RollingPlanGatewayContext>? contextProvider = null, TimeSpan? timeout = null,
        Func<Guid, CancellationToken, Task>? recoverFinish = null,
        Func<CancellationToken, Task>? acceptTimeZone = null)
    {
        _acceptTimeZone = acceptTimeZone;
        _recoverFinish = recoverFinish;
        _gateway = gateway;
        _accountIdProvider = accountIdProvider;
        _contextProvider = contextProvider;
        _timeout = timeout ?? DefaultTimeout;
    }

    /// <summary>Raised whenever the shared state changes.</summary>
    public event Action<ReadyWorkoutState>? Changed;

    /// <summary>The latest state; Preparing before the first verified resolution.</summary>
    public ReadyWorkoutState State
    {
        get { lock (_gate) return _state; }
    }

    /// <summary>The last accepted plan version and evidence fingerprint for adjustment requests.</summary>
    public int? PlanVersion
    {
        get { lock (_gate) return _planVersion; }
    }

    /// <summary>The last accepted evidence fingerprint.</summary>
    public string? EvidenceFingerprint
    {
        get { lock (_gate) return _evidenceFingerprint; }
    }

    /// <summary>Clears account-bound identity and invalidates any request still in flight.</summary>
    public void ResetForAccountChange()
    {
        lock (_gate)
        {
            _revision++;
            _sessionCancellation.Cancel();
            _sessionCancellation.Dispose();
            _sessionCancellation = new CancellationTokenSource();
            _inFlight = null;
            _planVersion = null;
            _evidenceFingerprint = string.Empty;
            _lastValid = ReadyWorkoutState.Preparing();
            SetStateLocked(ReadyWorkoutState.Preparing());
        }
    }

    /// <summary>Projects an explicit adjustment response through the same state rules.</summary>
    public void ApplyResponse(RollingPlanResolutionResponse response)
    {
        var localDate = DateOnly.FromDateTime(DateTime.Today);
        var timeZoneId = TimeZoneInfo.Local.Id;
        var context = BuildContext(timeZoneId);
        var state = ReadyWorkoutState.FromResolution(response, context, true, localDate, timeZoneId);
        lock (_gate)
        {
            UpdateContextLocked(response);
            ApplyStateLocked(state);
        }
    }

    /// <summary>Resolves once, coalescing duplicate opens and preserving the last valid plan on temporary failure.</summary>
    public async Task<ReadyWorkoutState> LoadAsync(CancellationToken cancellationToken = default)
    {
        int entryRevision;
        lock (_gate) entryRevision = _revision;
        Guid accountId;
        try
        {
            accountId = await _accountIdProvider(cancellationToken).ConfigureAwait(false) ?? Guid.Empty;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return State;
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Trace.WriteLine($"[ReadyWorkout] Account unavailable ({error.GetType().Name}).");
            lock (_gate)
            {
                if (!_disposed && entryRevision == _revision)
                    SetStateLocked(ReadyWorkoutState.TemporaryFailure(null));
                return _state;
            }
        }

        var localDate = DateOnly.FromDateTime(DateTime.Today);
        var timeZoneId = TimeZoneInfo.Local.Id;
        Task<ReadyWorkoutState> task;
        lock (_gate)
        {
            if (_disposed || entryRevision != _revision) return _state;
            if (accountId == Guid.Empty)
            {
                SetStateLocked(ReadyWorkoutState.AccountChanged());
                return _state;
            }
            if (_inFlight is { IsCompleted: false } && _inFlightRevision == _revision &&
                _inFlightAccount == accountId && _inFlightDay == localDate &&
                string.Equals(_inFlightZone, timeZoneId, StringComparison.Ordinal))
            {
                task = _inFlight;
            }
            else
            {
                if (_state.Kind is ReadyWorkoutKind.Preparing or ReadyWorkoutKind.ServiceFailure)
                    SetStateLocked(ReadyWorkoutState.Preparing());
                var revision = _revision;
                var sessionToken = _sessionCancellation.Token;
                task = ResolveCoreAsync(accountId, localDate, timeZoneId, revision, sessionToken);
                _inFlight = task;
                _inFlightAccount = accountId;
                _inFlightDay = localDate;
                _inFlightZone = timeZoneId;
                _inFlightRevision = revision;
            }
        }
        try
        {
            return await task.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return State;
        }
    }

    /// <summary>Retries after a transient failure with a new request identity.</summary>
    public Task<ReadyWorkoutState> RetryAsync(CancellationToken cancellationToken = default) =>
        LoadAsync(cancellationToken);

    private async Task<ReadyWorkoutState> ResolveCoreAsync(Guid accountId, DateOnly localDate, string timeZoneId,
        int revision, CancellationToken sessionToken)
    {
        await Task.Yield();
        var context = BuildContext(timeZoneId);
        var request = RollingPlanUiCopy.Request(Guid.NewGuid().ToString("N"), localDate, timeZoneId,
            _planVersion, evidenceFingerprint: _evidenceFingerprint);
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(sessionToken);
            timeout.CancelAfter(_timeout);
            if (context.NetworkAvailable && _recoverFinish is not null) await _recoverFinish(accountId, timeout.Token);
            var response = await _gateway.ResolveOrLoadCachedAsync(accountId, request, context, timeout.Token)
                .ConfigureAwait(false);
            // A new account asks for its plan before the server has the phone's time zone.
            if (context.NetworkAvailable && _acceptTimeZone is not null &&
                response.DiagnosticCode == RollingPlanDiagnosticCode.StaleTimeZone)
            {
                await _acceptTimeZone(timeout.Token).ConfigureAwait(false);
                request = request with { IdempotencyKey = Guid.NewGuid().ToString("N") };
                response = await _gateway.ResolveOrLoadCachedAsync(accountId, request, context, timeout.Token)
                    .ConfigureAwait(false);
            }
            if (context.NetworkAvailable && IsStaleBasis(response) && !timeout.IsCancellationRequested &&
                (request.ActivePlanVersion is not null || !string.IsNullOrWhiteSpace(request.EvidenceFingerprint)))
                response = await ReloadWithoutBasisAsync(accountId, request, response, sessionToken, timeout.Token)
                    .ConfigureAwait(false);
            if (!IsCurrent(revision) || !await IsAccountCurrentAsync(accountId).ConfigureAwait(false))
                return State;
            var state = ReadyWorkoutState.FromResolution(response, context, true, localDate, timeZoneId);
            if (context.NetworkAvailable && state.CanStart &&
                state.Kind is not (ReadyWorkoutKind.SafetyBlocked or ReadyWorkoutKind.UnverifiedOffline) &&
                state.OccurrenceId is Guid occurrence && state.PlanId is Guid plan &&
                state.RevisionId is Guid planRevision && occurrence != Guid.Empty && plan != Guid.Empty &&
                planRevision != Guid.Empty)
                state = await AttachOccurrenceReceiptAsync(accountId, state, occurrence, plan, planRevision, timeout.Token)
                    .ConfigureAwait(false);
            lock (_gate)
            {
                if (_disposed || revision != _revision) return _state;
                if (state.Kind == ReadyWorkoutKind.ServiceFailure)
                {
                    UpdateContextLocked(response);
                    SetStateLocked(ReadyWorkoutState.TemporaryFailure(_lastValid));
                    return _state;
                }
                UpdateContextLocked(response);
                ApplyStateLocked(state);
                return _state;
            }
        }
        catch (OperationCanceledException) when (sessionToken.IsCancellationRequested)
        {
            return State;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Trace.WriteLine($"[ReadyWorkout] Resolution unavailable ({exception.GetType().Name}).");
            lock (_gate)
            {
                if (!_disposed && revision == _revision)
                    SetStateLocked(ReadyWorkoutState.TemporaryFailure(_lastValid));
                return _state;
            }
        }
    }

    // The server answers "Reload" when the plan or its evidence changed since the last accepted resolve
    // (for example a confirmed Finish). A read-only resolve has no intent bound to that basis, so it reloads
    // once online without it, exactly as a fresh launch does, instead of showing a review prompt.
    private static bool IsStaleBasis(RollingPlanResolutionResponse response) =>
        string.Equals(response.NextAction, "Reload", StringComparison.Ordinal) &&
        response.DiagnosticCode is RollingPlanDiagnosticCode.StalePlanVersion or
            RollingPlanDiagnosticCode.StaleEvidenceVersion or RollingPlanDiagnosticCode.StaleCatalogVersion;

    private async Task<RollingPlanResolutionResponse> ReloadWithoutBasisAsync(Guid accountId,
        ResolveWorkoutPlanRequest request, RollingPlanResolutionResponse stale, CancellationToken sessionToken,
        CancellationToken cancellationToken)
    {
        var reload = request with
        {
            IdempotencyKey = Guid.NewGuid().ToString("N"), ActivePlanVersion = null, EvidenceFingerprint = null
        };
        try
        {
            var response = await _gateway.ResolveAsync(accountId, reload, cancellationToken).ConfigureAwait(false);
            return IsStaleBasis(response) || string.Equals(response.Outcome,
                RollingPlanResolutionOutcome.ServiceUnavailable, StringComparison.Ordinal) ? stale : response;
        }
        catch (OperationCanceledException) when (!sessionToken.IsCancellationRequested)
        {
            return stale;
        }
    }

    private RollingPlanGatewayContext BuildContext(string timeZoneId) => _contextProvider?.Invoke() ??
        RollingPlanUiCopy.Context(activePlanVersion: _planVersion, timeZoneId: timeZoneId,
            evidenceFingerprint: _evidenceFingerprint);

    // The durable receipt and inspected stamp are read from the server for each tab and each fresh process,
    // never kept in memory as authority. A failed read leaves both empty; Start then asks the server typed.
    private async Task<ReadyWorkoutState> AttachOccurrenceReceiptAsync(Guid accountId, ReadyWorkoutState state,
        Guid occurrence, Guid plan, Guid revision, CancellationToken cancellationToken)
    {
        try
        {
            var read = await _gateway.ReadOccurrencePrescriptionAsync(accountId,
                new OccurrencePrescriptionReadRequest(occurrence, plan, revision), cancellationToken)
                .ConfigureAwait(false);
            if (read?.Projection is not { Status: OccurrenceProjectionStatus.Available } projection ||
                !string.Equals(read.Outcome, RollingPlanResolutionOutcome.Ready, StringComparison.Ordinal))
                return state;
            var active = projection.ActiveAdjustmentId is { } id && id != Guid.Empty &&
                read.ActiveAdjustmentVersion is > 0 ? id : (Guid?)null;
            return state with
            {
                InspectedStamp = projection.EffectiveStamp,
                ActiveAdjustmentId = active,
                ActiveAdjustmentVersion = active is null ? null : read.ActiveAdjustmentVersion
            };
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Trace.WriteLine($"[ReadyWorkout] Occurrence prescription unavailable ({exception.GetType().Name}).");
            return state;
        }
    }

    private async Task<bool> IsAccountCurrentAsync(Guid accountId)
    {
        try
        {
            var current = await _accountIdProvider(CancellationToken.None).ConfigureAwait(false) ?? Guid.Empty;
            return current == accountId;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return false;
        }
    }

    private bool IsCurrent(int revision)
    {
        lock (_gate) return !_disposed && revision == _revision;
    }

    private void UpdateContextLocked(RollingPlanResolutionResponse response)
    {
        if (response.PlanVersion is { } version) _planVersion = version;
        if (!string.IsNullOrWhiteSpace(response.EvidenceFingerprint))
            _evidenceFingerprint = response.EvidenceFingerprint;
    }

    private void ApplyStateLocked(ReadyWorkoutState state)
    {
        if (state.PlanId is not null || state.Kind is ReadyWorkoutKind.Rest or ReadyWorkoutKind.Completed or
                ReadyWorkoutKind.Unscheduled or ReadyWorkoutKind.NoFit or ReadyWorkoutKind.OneSafeChoice or
                ReadyWorkoutKind.FirstSetup)
            _lastValid = state;
        SetStateLocked(state);
    }

    private void SetStateLocked(ReadyWorkoutState state)
    {
        _state = state;
        Changed?.Invoke(state);
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _revision++;
            _sessionCancellation.Cancel();
            _sessionCancellation.Dispose();
            _inFlight = null;
        }
    }
}
