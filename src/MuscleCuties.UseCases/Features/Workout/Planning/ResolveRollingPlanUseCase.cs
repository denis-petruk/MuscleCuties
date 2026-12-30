using System.Data.Common;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MuscleCuties.Core.Domain.Workout.Planning;
using MuscleCuties.UseCases.Features.Workout.Planning.Contracts;

namespace MuscleCuties.UseCases.Features.Workout.Planning;

/// <summary>One tenant snapshot loaded before the pure rolling rule evaluates.</summary>
public sealed record RollingPlanStoreSnapshot(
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
    Guid? PendingWriteId = null);

/// <summary>Builds the pure rolling input from one tenant snapshot without mutating state.</summary>
public static class RollingPlanInputFactory
{
    public static RollingPlanInput FromSnapshot(Guid accountId, string timeZoneId, RollingPlanStoreSnapshot snapshot,
        RollingIntent? intent = null) =>
        new(accountId,
            snapshot.LocalDate,
            timeZoneId,
            snapshot.TimeZoneVersion,
            snapshot.Strategy,
            snapshot.Cycle,
            snapshot.ActivePlan,
            snapshot.ActiveSession,
            snapshot.Occurrences ?? [],
            snapshot.CompletedExposures ?? [],
            snapshot.AvailableWeekdays ?? new HashSet<DayOfWeek>(),
            snapshot.Restrictions ?? new RollingSafety(true, true, true, HasEligibleContent: false),
            snapshot.CatalogVersion ?? string.Empty,
            snapshot.EvidenceFingerprint ?? string.Empty,
            intent ?? new RollingIntent());
}

/// <summary>Atomic command payload; the store deduplicates by owner, key and request hash.</summary>
public sealed record RollingPlanCommitCommand(
    Guid AccountId,
    string IdempotencyKey,
    string RequestHash,
    int? ExpectedActivePlanVersion,
    RollingPlanInput Input,
    RollingPlanDecision Decision);

public enum RollingPlanCommitOutcome
{
    Applied = 0,
    Replay = 1,
    StaleVersion = 2,
    KeyConflict = 3,
    Refused = 4
}

public sealed record RollingPlanCommitResult(
    RollingPlanCommitOutcome Outcome,
    RollingPlanDecision? Decision,
    Guid? PlanId,
    Guid? RevisionId,
    int? Version,
    IReadOnlyList<RollingOccurrencePlan>? Occurrences)
{
    /// <summary>Checked changes for a refused first plan. Never part of a stored receipt.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public RollingPlanSetupDto? Setup { get; init; }

    /// <summary>The comparison a requested replacement was planned from. Never part of a stored receipt.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public RollingPlanReplacementDto? Replacement { get; init; }
}

/// <summary>One server-derived Apply intent for the existing one-occurrence route.</summary>
public sealed record OccurrenceAdjustmentIntent(
    Guid DayId,
    Guid PlanId,
    Guid RevisionId,
    string Kind,
    int? TargetDurationSeconds = null,
    int? PlanningSessionIndex = null,
    string? SlotId = null,
    int? SwapExerciseId = null);

/// <summary>One exact-version Undo intent for the existing one-occurrence route.</summary>
public sealed record OccurrenceAdjustmentUndo(
    Guid DayId,
    Guid PlanId,
    Guid RevisionId,
    Guid AdjustmentId,
    long ExpectedVersion);

/// <summary>Atomic occurrence adjustment command; the store deduplicates by owner, key and request hash.</summary>
public sealed record OccurrenceAdjustmentCommitCommand(
    Guid AccountId,
    string IdempotencyKey,
    string RequestHash,
    DateOnly LocalDate,
    string? TimeZoneId,
    string? CatalogVersion,
    string? EvidenceFingerprint,
    int? ActivePlanVersion,
    OccurrenceAdjustmentIntent? Apply,
    OccurrenceAdjustmentUndo? Undo);

/// <summary>Tenant-scoped storage port for rolling plan resolution.</summary>
public interface IRollingPlanStore
{
    Task<RollingPlanStoreSnapshot?> LoadAsync(Guid accountId, CancellationToken cancellationToken);

    /// <summary>Releases an injury review hold once every condition holds; otherwise changes nothing.</summary>
    Task LiftClearedInjuryHoldAsync(Guid accountId, CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>Names the cause of a safety review hold, one of <see cref="RollingSafetyCause"/>.</summary>
    Task<string?> ReadSafetyCauseAsync(Guid accountId, CancellationToken cancellationToken) =>
        Task.FromResult<string?>(null);

    /// <summary>True when a symptom logged today deserves a notice before training.</summary>
    Task<bool> HasSymptomNoticeAsync(Guid accountId, CancellationToken cancellationToken) => Task.FromResult(false);

    /// <summary>Applies the mutating decision once per idempotency key or replays its stored result.</summary>
    Task<RollingPlanCommitResult> CommitAsync(RollingPlanCommitCommand command,
        CancellationToken cancellationToken);

    /// <summary>Applies or undoes one reviewed occurrence once per owner and idempotency key.</summary>
    Task<RollingPlanResolutionResponse> ApplyOccurrenceAdjustmentAsync(OccurrenceAdjustmentCommitCommand command,
        CancellationToken cancellationToken);
}

/// <summary>Everything one occurrence's projection needs, read in one tenant snapshot.</summary>
public sealed record OccurrencePrescriptionReadModel(
    OccurrenceBaseline Baseline,
    OccurrenceFacts Facts,
    OccurrenceActiveEdit? ActiveEdit,
    OccurrenceSwapOption? Swap);

/// <summary>Read-only port for one occurrence. Returns null when the owner, day, plan and revision do not belong together.</summary>
public interface IOccurrencePrescriptionReader
{
    Task<OccurrencePrescriptionReadModel?> ReadAsync(Guid ownerId, OccurrencePrescriptionReadRequest request,
        CancellationToken cancellationToken);
}

/// <summary>Derives one occurrence's effective projection and exact proposal without any write.</summary>
public sealed class PreviewOccurrencePrescriptionUseCase(IOccurrencePrescriptionReader reader)
{
    public async Task<OccurrencePrescriptionReadResponse> ExecuteAsync(Guid ownerId,
        OccurrencePrescriptionReadRequest? request, CancellationToken cancellationToken = default)
    {
        OccurrenceIntent? intent = request?.AdjustmentKind switch
        {
            null => null,
            RollingAdjustmentKind.Shorter => OccurrenceIntent.Shorter,
            RollingAdjustmentKind.EasierVariation => OccurrenceIntent.EasierVariation,
            RollingAdjustmentKind.SafeSwap => OccurrenceIntent.SafeSwap,
            _ => (OccurrenceIntent)(-1)
        };
        if (ownerId == Guid.Empty || request is null || request.DayId == Guid.Empty ||
            request.PlanId == Guid.Empty || request.RevisionId == Guid.Empty ||
            intent is { } named && !Enum.IsDefined(named) || request.SlotId is { Length: > 128 })
            return Respond(OccurrenceProjectionStatus.Missing, null, null);

        var model = await reader.ReadAsync(ownerId, request, cancellationToken).ConfigureAwait(false);
        if (model is null) return Respond(OccurrenceProjectionStatus.Stale, null, null);
        var projection = OccurrencePrescriptionRule.Project(model.Baseline, model.Facts, model.ActiveEdit);
        var proposal = intent is { } value
            ? OccurrencePrescriptionRule.Propose(model.Baseline, model.Facts, model.ActiveEdit,
                new OccurrenceRequest(value, request.TargetDurationSeconds, request.PlanningSessionIndex,
                    request.SlotId, model.Swap))
            : null;
        return Respond(proposal?.Status ?? projection.Status, projection, proposal) with
        {
            ActiveAdjustmentVersion = model.ActiveEdit is { IsUndone: false } edit ? edit.Version : null
        };
    }

    private static OccurrencePrescriptionReadResponse Respond(OccurrenceProjectionStatus status,
        OccurrenceProjection? projection, OccurrenceProposal? proposal) =>
        new(status == OccurrenceProjectionStatus.Available ? RollingPlanResolutionOutcome.Ready
                : RollingPlanResolutionOutcome.Unsolved,
            OccurrencePrescriptionRule.Reason(status),
            projection ?? new OccurrenceProjection(status, OccurrencePrescriptionRule.Reason(status), [], null, [], null,
                null, null, null),
            proposal);
}

/// <summary>Validates one resolve request, applies the pure rule and commits only explicit changes.</summary>
public sealed class ResolveRollingPlanUseCase(IRollingPlanStore store)
{
    private static readonly JsonSerializerOptions RequestJson = JsonSerializerOptions.Web;

    public Task<RollingPlanResolutionResponse> ExecuteAsync(Guid accountId, ResolveWorkoutPlanRequest? request,
        CancellationToken cancellationToken = default) =>
        ExecuteAsync(accountId, request, occurrenceAdjustmentRoute: false, cancellationToken);

    public Task<RollingPlanResolutionResponse> ExecuteAsync(Guid accountId, ResolveWorkoutPlanRequest? request,
        bool occurrenceAdjustmentRoute, CancellationToken cancellationToken = default) =>
        ExecuteAsync(accountId, request, occurrenceAdjustmentRoute, adjustmentPreviewRoute: false, cancellationToken);

    public async Task<RollingPlanResolutionResponse> ExecuteAsync(Guid accountId, ResolveWorkoutPlanRequest? request,
        bool occurrenceAdjustmentRoute, bool adjustmentPreviewRoute, CancellationToken cancellationToken = default)
    {
        var response = await ResolveAsync(accountId, request, occurrenceAdjustmentRoute, adjustmentPreviewRoute,
            cancellationToken).ConfigureAwait(false);
        try
        {
            if (!response.RequiresSafetyReview)
                return response.ActiveSession is null && response.Outcome is RollingPlanResolutionOutcome.Ready
                        or RollingPlanResolutionOutcome.Adapted
                    ? response with
                    { SymptomNotice = await store.HasSymptomNoticeAsync(accountId, cancellationToken).ConfigureAwait(false) }
                    : response;
            return response with
            { SafetyCause = await store.ReadSafetyCauseAsync(accountId, cancellationToken).ConfigureAwait(false) };
        }
        catch (Exception exception) when (exception is TimeoutException or DbException or SocketException)
        {
            return response;
        }
    }

    private async Task<RollingPlanResolutionResponse> ResolveAsync(Guid accountId, ResolveWorkoutPlanRequest? request,
        bool occurrenceAdjustmentRoute, bool adjustmentPreviewRoute, CancellationToken cancellationToken)
    {
        if (accountId == Guid.Empty)
            return Invalid(Guid.Empty, request, RollingPlanDiagnosticCode.InvalidAccount,
                RollingPlanReason.InvalidAccount);
        if (request is null)
            return Invalid(accountId, null, RollingPlanDiagnosticCode.InvalidRequest, RollingPlanReason.InvalidInput);
        if (request.ContractVersion != RollingPlanContract.SupportedVersion)
            return Invalid(accountId, request, RollingPlanDiagnosticCode.UnsupportedContractVersion,
                RollingPlanReason.InvalidInput);
        if (request.LocalDate == default || string.IsNullOrWhiteSpace(request.IdempotencyKey) ||
            request.IdempotencyKey.Length > 128 || request.IdempotencyKey.Any(char.IsControl))
            return Invalid(accountId, request, RollingPlanDiagnosticCode.InvalidRequest,
                RollingPlanReason.InvalidInput);
        if (!IsValidRequestIntent(request, occurrenceAdjustmentRoute, adjustmentPreviewRoute))
            return Invalid(accountId, request, RollingPlanDiagnosticCode.InvalidRequest,
                RollingPlanReason.InvalidInput);

        if (request.OccurrenceAdjustment is { } occurrenceAdjustment)
            return await ApplyOccurrenceAdjustmentAsync(accountId, request, occurrenceAdjustment,
                cancellationToken).ConfigureAwait(false);

        try
        {
            if (!request.PreviewOnly)
                await store.LiftClearedInjuryHoldAsync(accountId, cancellationToken).ConfigureAwait(false);
            var snapshot = await store.LoadAsync(accountId, cancellationToken).ConfigureAwait(false);
            if (snapshot is null)
                return Unavailable(accountId, request, RollingPlanDiagnosticCode.SnapshotUnavailable,
                    RollingPlanReason.InvalidInput);

            var timeZone = string.IsNullOrWhiteSpace(request.TimeZoneId)
                ? snapshot.TimeZoneId
                : request.TimeZoneId.Trim();
            if (!string.IsNullOrWhiteSpace(request.TimeZoneId) &&
                !string.Equals(timeZone, snapshot.TimeZoneId, StringComparison.Ordinal))
                return Stale(accountId, request, snapshot, RollingPlanDiagnosticCode.StaleTimeZone,
                    RollingPlanReason.TimeZoneRequired);
            if (request.ActivePlanVersion is { } expectedPlanVersion &&
                expectedPlanVersion != snapshot.ActivePlan?.Version)
                return Stale(accountId, request, snapshot, RollingPlanDiagnosticCode.StalePlanVersion,
                    RollingPlanReason.StaleSafetyVersion);
            if (request.AdjustmentPreview?.ExpectedPlanVersion is { } expectedPreviewVersion &&
                expectedPreviewVersion != snapshot.ActivePlan?.Version)
                return Stale(accountId, request, snapshot, RollingPlanDiagnosticCode.StalePlanVersion,
                    RollingPlanReason.StaleSafetyVersion);
            if (!string.IsNullOrWhiteSpace(request.CatalogVersion) &&
                !string.Equals(request.CatalogVersion, snapshot.CatalogVersion, StringComparison.Ordinal))
                return Stale(accountId, request, snapshot, RollingPlanDiagnosticCode.StaleCatalogVersion,
                    RollingPlanReason.StaleCatalogVersion);
            if (!string.IsNullOrWhiteSpace(request.EvidenceFingerprint) &&
                !string.Equals(request.EvidenceFingerprint, snapshot.EvidenceFingerprint, StringComparison.Ordinal))
                return Stale(accountId, request, snapshot, RollingPlanDiagnosticCode.StaleEvidenceVersion,
                    RollingPlanReason.StaleEvidenceVersion);

            if (request.PreviewOnly)
                return Preview(request, snapshot);

            var input = BuildInput(accountId, request, snapshot, timeZone);
            var decision = WorkoutRollingPlanRule.Evaluate(input);
            RollingPlanCommitResult? committed = null;
            if (decision.Outcome is not RollingPlanOutcome.Unsolved and not RollingPlanOutcome.ServiceUnavailable)
            {
                committed = await store.CommitAsync(new RollingPlanCommitCommand(
                    accountId,
                    request.IdempotencyKey!.Trim(),
                    RequestHash(request),
                    request.ActivePlanVersion,
                    input,
                    decision), cancellationToken).ConfigureAwait(false);
                if (committed.Outcome is RollingPlanCommitOutcome.StaleVersion)
                    return Stale(accountId, request, snapshot, RollingPlanDiagnosticCode.StalePlanVersion,
                        RollingPlanReason.StaleSafetyVersion);
                if (committed.Outcome is RollingPlanCommitOutcome.KeyConflict)
                    return Invalid(accountId, request, RollingPlanDiagnosticCode.IdempotencyKeyReused,
                        RollingPlanReason.InvalidInput);
            }

            // A write may have created or re-dated sessions; the move dates offered must describe what is stored.
            var current = committed is { Outcome: RollingPlanCommitOutcome.Applied or RollingPlanCommitOutcome.Replay }
                && decision.Action != RollingPlanAction.Keep
                ? await store.LoadAsync(accountId, cancellationToken).ConfigureAwait(false) ?? snapshot
                : snapshot;
            var response = Map(accountId, request, snapshot, decision, committed);
            return response with { Occurrences = WithMoveDates(response.Occurrences!, current, request.LocalDate) };
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is TimeoutException or DbException or SocketException
                                              or OperationCanceledException)
        {
            return Unavailable(accountId, request, RollingPlanDiagnosticCode.StoreUnavailable,
                RollingPlanReason.InvalidInput);
        }
    }

    private static bool IsValidRequestIntent(ResolveWorkoutPlanRequest request, bool occurrenceAdjustmentRoute,
        bool adjustmentPreviewRoute)
    {
        var adjustmentCount = (request.ReplaceFuture || request.ReplaceConfirmed ? 1 : 0) +
            (request.OneOffMoveOccurrenceId.HasValue ? 1 : 0) +
            (request.RestOccurrenceId.HasValue ? 1 : 0) +
            (request.UndoAdjustmentId.HasValue ? 1 : 0);
        if (adjustmentCount > 1) return false;
        if (request.OneOffMoveOccurrenceId.HasValue != request.MoveTargetDate.HasValue) return false;
        if (request.OccurrenceAdjustment is { } occurrence)
        {
            if (!occurrenceAdjustmentRoute || request.PreviewOnly || adjustmentCount > 0 ||
                request.FuturePreference is not null || request.AdjustmentPreview is not null ||
                request.ReplaceFuture || request.ReplaceConfirmed || !IsValidOccurrenceAdjustment(occurrence))
                return false;
        }
        else
        {
            if (occurrenceAdjustmentRoute)
            {
                var hasAdjustment = adjustmentCount > 0 || request.FuturePreference is not null;
                if (!hasAdjustment) return false;
            }
            if (adjustmentPreviewRoute && !request.PreviewOnly) return false;
            if (request.PreviewOnly)
            {
                if (request.AdjustmentPreview is null || occurrenceAdjustmentRoute || adjustmentCount > 0 ||
                    request.FuturePreference is not null) return false;
                var preview = request.AdjustmentPreview;
                if (preview.OccurrenceId == Guid.Empty ||
                    !IsSupportedPreviewKind(preview.AdjustmentKind) ||
                    preview.PreferredSwapExerciseId is { Length: > 128 })
                    return false;
                if (string.Equals(preview.AdjustmentKind, RollingAdjustmentKind.SafeSwap, StringComparison.OrdinalIgnoreCase) &&
                    string.IsNullOrWhiteSpace(preview.PreferredSwapExerciseId)) return false;
                if (string.Equals(preview.AdjustmentKind, RollingAdjustmentKind.Shorter, StringComparison.OrdinalIgnoreCase) &&
                    preview.TargetDurationMinutes is < 5 or > 240) return false;
            }
            else if (request.AdjustmentPreview is not null)
            {
                return false;
            }
        }
        if (request.FuturePreference is { } preference)
        {
            if (preference.AvailableWeekdays is { Count: < 1 or > 7 } ||
                preference.AvailableWeekdays?.Any(day => !Enum.IsDefined(day)) == true ||
                preference.SessionsPerWeek is < 1 or > 7 ||
                preference.StrengthStyle is { Length: > 64 })
                return false;
        }
        if (request.OneOffMoveOccurrenceId == Guid.Empty || request.RestOccurrenceId == Guid.Empty ||
            request.UndoAdjustmentId == Guid.Empty)
            return false;
        return true;
    }

    private static bool IsValidOccurrenceAdjustment(OccurrenceAdjustmentCommandDto command)
    {
        if ((command.Apply is null) == (command.Undo is null)) return false;
        if (command.Apply is { } apply)
        {
            if (apply.DayId == Guid.Empty || apply.PlanId == Guid.Empty || apply.RevisionId == Guid.Empty) return false;
            if (!TryNormalizeKind(apply.AdjustmentKind, out var kind)) return false;
            if (apply.SlotId is { Length: > 128 }) return false;
            if (apply.TargetDurationSeconds is < 1 or > 86400) return false;
            return kind switch
            {
                RollingAdjustmentKind.Shorter => apply.TargetDurationSeconds is not null &&
                    apply.PlanningSessionIndex is null && apply.SlotId is null && apply.SwapExerciseId is null,
                RollingAdjustmentKind.EasierVariation => apply.TargetDurationSeconds is null &&
                    apply.PlanningSessionIndex is null && apply.SlotId is null && apply.SwapExerciseId is null,
                _ => apply.TargetDurationSeconds is null && apply.PlanningSessionIndex is >= 0 &&
                    !string.IsNullOrWhiteSpace(apply.SlotId) && apply.SwapExerciseId is > 0
            };
        }
        var undo = command.Undo!;
        return undo.DayId != Guid.Empty && undo.PlanId != Guid.Empty && undo.RevisionId != Guid.Empty &&
            undo.AdjustmentId != Guid.Empty && undo.ExpectedVersion > 0;
    }

    private static bool TryNormalizeKind(string? kind, out string normalized)
    {
        if (string.Equals(kind, RollingAdjustmentKind.Shorter, StringComparison.OrdinalIgnoreCase))
        {
            normalized = RollingAdjustmentKind.Shorter;
            return true;
        }
        if (string.Equals(kind, RollingAdjustmentKind.EasierVariation, StringComparison.OrdinalIgnoreCase))
        {
            normalized = RollingAdjustmentKind.EasierVariation;
            return true;
        }
        if (string.Equals(kind, RollingAdjustmentKind.SafeSwap, StringComparison.OrdinalIgnoreCase))
        {
            normalized = RollingAdjustmentKind.SafeSwap;
            return true;
        }
        normalized = string.Empty;
        return false;
    }

    private async Task<RollingPlanResolutionResponse> ApplyOccurrenceAdjustmentAsync(Guid accountId,
        ResolveWorkoutPlanRequest request, OccurrenceAdjustmentCommandDto occurrenceAdjustment,
        CancellationToken cancellationToken)
    {
        var normalized = occurrenceAdjustment.Apply is { } apply
            ? new OccurrenceAdjustmentCommandDto(new OccurrenceAdjustmentApplyDto(apply.DayId, apply.PlanId,
                apply.RevisionId, NormalizePreviewKind(apply.AdjustmentKind), apply.TargetDurationSeconds,
                apply.PlanningSessionIndex, apply.SlotId?.Trim(), apply.SwapExerciseId), null)
            : new OccurrenceAdjustmentCommandDto(null,
                occurrenceAdjustment.Undo! with { });
        var normalizedRequest = request with
        {
            IdempotencyKey = request.IdempotencyKey!.Trim(),
            TimeZoneId = string.IsNullOrWhiteSpace(request.TimeZoneId) ? null : request.TimeZoneId.Trim(),
            CatalogVersion = string.IsNullOrWhiteSpace(request.CatalogVersion) ? null : request.CatalogVersion.Trim(),
            EvidenceFingerprint = string.IsNullOrWhiteSpace(request.EvidenceFingerprint)
                ? null
                : request.EvidenceFingerprint.Trim(),
            OccurrenceAdjustment = normalized
        };
        var command = new OccurrenceAdjustmentCommitCommand(
            accountId,
            normalizedRequest.IdempotencyKey,
            RequestHash(normalizedRequest),
            normalizedRequest.LocalDate,
            normalizedRequest.TimeZoneId,
            normalizedRequest.CatalogVersion,
            normalizedRequest.EvidenceFingerprint,
            normalizedRequest.ActivePlanVersion,
            normalized.Apply is { } intent
                ? new OccurrenceAdjustmentIntent(intent.DayId, intent.PlanId, intent.RevisionId, intent.AdjustmentKind,
                    intent.TargetDurationSeconds, intent.PlanningSessionIndex, intent.SlotId, intent.SwapExerciseId)
                : null,
            normalized.Undo is { } undo
                ? new OccurrenceAdjustmentUndo(undo.DayId, undo.PlanId, undo.RevisionId, undo.AdjustmentId,
                    undo.ExpectedVersion)
                : null);
        try
        {
            return await store.ApplyOccurrenceAdjustmentAsync(command, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is TimeoutException or DbException or SocketException
                                              or OperationCanceledException)
        {
            return Unavailable(accountId, normalizedRequest, RollingPlanDiagnosticCode.StoreUnavailable,
                RollingPlanReason.InvalidInput);
        }
    }

    private static bool IsSupportedPreviewKind(string? kind) =>
        string.Equals(kind, RollingAdjustmentKind.Shorter, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(kind, RollingAdjustmentKind.EasierVariation, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(kind, RollingAdjustmentKind.SafeSwap, StringComparison.OrdinalIgnoreCase);

    private static string NormalizePreviewKind(string kind) =>
        string.Equals(kind, RollingAdjustmentKind.Shorter, StringComparison.OrdinalIgnoreCase)
            ? RollingAdjustmentKind.Shorter
            : string.Equals(kind, RollingAdjustmentKind.EasierVariation, StringComparison.OrdinalIgnoreCase)
                ? RollingAdjustmentKind.EasierVariation
                : RollingAdjustmentKind.SafeSwap;

    private static RollingPlanResolutionResponse Preview(ResolveWorkoutPlanRequest request,
        RollingPlanStoreSnapshot snapshot)
    {
        var previewRequest = request.AdjustmentPreview!;
        var kind = NormalizePreviewKind(previewRequest.AdjustmentKind);
        var occurrence = snapshot.Occurrences?.FirstOrDefault(item =>
            item.OccurrenceId == previewRequest.OccurrenceId);
        if (snapshot.ActivePlan is null || occurrence is null)
            return PreviewFailure(request, snapshot, null, kind, RollingPlanReason.AdjustmentNotFound,
                "ReviewConstraints", beforeDuration: null);
        if (occurrence.IsStarted || occurrence.IsCompleted || snapshot.ActiveSession is not null)
            return PreviewFailure(request, snapshot, occurrence, kind, RollingPlanReason.OccurrenceNotMovable,
                "ReviewConstraints", snapshot.Strategy.SessionMinutes);
        if (snapshot.Restrictions.IsStale)
            return PreviewFailure(request, snapshot, occurrence, kind, RollingPlanReason.StaleSafetyVersion,
                "ReviewSafety", snapshot.Strategy.SessionMinutes, requiresSafetyReview: true);
        if (snapshot.Restrictions.RequiresReview || snapshot.Restrictions.HasUnresolvedPainOrRedFlag ||
            snapshot.Restrictions.BlockedOccurrenceIds?.Contains(occurrence.OccurrenceId) == true)
            return PreviewFailure(request, snapshot, occurrence, kind, RollingPlanReason.SafetyReviewRequired,
                "ReviewSafety", snapshot.Strategy.SessionMinutes, requiresSafetyReview: true);
        if (!snapshot.Restrictions.HasEligibleContent || occurrence.IsRest)
            return PreviewFailure(request, snapshot, occurrence, kind, RollingPlanReason.NoEligibleContent,
                "ReviewConstraints", snapshot.Strategy.SessionMinutes);

        var beforeDuration = snapshot.Strategy.SessionMinutes;
        var afterDuration = beforeDuration;
        IReadOnlyList<RollingExerciseChange> changes;
        string reason;
        switch (kind)
        {
            case RollingAdjustmentKind.Shorter:
            {
                afterDuration = previewRequest.TargetDurationMinutes ??
                    Math.Max(5, beforeDuration - Math.Max(5, beforeDuration / 3));
                if (afterDuration >= beforeDuration || afterDuration < 5)
                    return Invalid(Guid.Empty, request, RollingPlanDiagnosticCode.InvalidRequest,
                        RollingPlanReason.InvalidInput);
                changes = [];
                reason = RollingPlanReason.ShorterSession;
                break;
            }
            case RollingAdjustmentKind.EasierVariation:
            {
                var beforeSets = Math.Max(2, occurrence.Sets);
                if (occurrence.Sets <= 1 || occurrence.Sets == 0)
                    return Invalid(Guid.Empty, request, RollingPlanDiagnosticCode.InvalidRequest,
                        RollingPlanReason.InvalidInput);
                changes = [new RollingExerciseChange(occurrence.OccurrenceId.ToString("N"), beforeSets,
                    Math.Max(1, beforeSets - 1), null, null)];
                reason = RollingPlanReason.EasierVariation;
                break;
            }
            default:
                changes = [new RollingExerciseChange(occurrence.OccurrenceId.ToString("N"), null, null,
                    occurrence.OccurrenceId.ToString("N"), previewRequest.PreferredSwapExerciseId!.Trim())];
                reason = RollingPlanReason.SafeSwap;
                break;
        }

        return new RollingPlanResolutionResponse(RollingPlanContract.Version,
            RollingPlanResolutionOutcome.Ready, "StartSession", [reason], false,
            snapshot.ActivePlan.PlanId, snapshot.ActivePlan.RevisionId, snapshot.ActivePlan.Version,
            request.LocalDate, snapshot.TimeZoneId, null, null, snapshot.PendingWriteId, null,
            RollingPlanDiagnosticCode.Adapted)
        {
            Strategy = new RollingPlanStrategyDto(snapshot.Strategy.Goal, snapshot.Strategy.StrengthStyle,
                snapshot.Strategy.DaysPerWeek, snapshot.Strategy.SessionMinutes, snapshot.Strategy.DefaultWorkingSets,
                snapshot.Strategy.IsBeginner),
            Cycle = new RollingPlanCycleDto(snapshot.Cycle.StableWeekIndex, snapshot.Cycle.RecoveryWeekIndex,
                snapshot.Cycle.RecoveryWeekIndex is null ? "Stable" : "Recovery"),
            Occurrences = MapSnapshotOccurrences(snapshot.Occurrences!),
            ActiveSession = snapshot.ActiveSession,
            CatalogVersion = snapshot.CatalogVersion,
            EvidenceFingerprint = snapshot.EvidenceFingerprint,
            IsReadOnly = true,
            SessionStarted = false,
            AdjustmentPreview = new RollingAdjustmentPreview(RollingPlanResolutionOutcome.Ready, kind,
                occurrence.OccurrenceId, beforeDuration, afterDuration, changes, reason,
                occurrence.AdjustmentId, occurrence.AdjustmentId is not null, true, false)
        };
    }

    private static RollingPlanResolutionResponse PreviewFailure(ResolveWorkoutPlanRequest request,
        RollingPlanStoreSnapshot snapshot, RollingOccurrence? occurrence, string kind, string reason,
        string nextAction, int? beforeDuration, bool requiresSafetyReview = false)
    {
        var outcome = RollingPlanResolutionOutcome.Unsolved;
        return new RollingPlanResolutionResponse(RollingPlanContract.Version, outcome, nextAction, [reason], false,
            snapshot.ActivePlan?.PlanId, snapshot.ActivePlan?.RevisionId, snapshot.ActivePlan?.Version,
            request.LocalDate, snapshot.TimeZoneId, null, null, snapshot.PendingWriteId, null,
            RollingPlanDiagnosticCode.Unsolved)
        {
            Strategy = new RollingPlanStrategyDto(snapshot.Strategy.Goal, snapshot.Strategy.StrengthStyle,
                snapshot.Strategy.DaysPerWeek, snapshot.Strategy.SessionMinutes, snapshot.Strategy.DefaultWorkingSets,
                snapshot.Strategy.IsBeginner),
            Cycle = new RollingPlanCycleDto(snapshot.Cycle.StableWeekIndex, snapshot.Cycle.RecoveryWeekIndex,
                snapshot.Cycle.RecoveryWeekIndex is null ? "Stable" : "Recovery"),
            Occurrences = snapshot.Occurrences is null ? [] : MapSnapshotOccurrences(snapshot.Occurrences),
            ActiveSession = snapshot.ActiveSession,
            CatalogVersion = snapshot.CatalogVersion,
            EvidenceFingerprint = snapshot.EvidenceFingerprint,
            IsReadOnly = true,
            SessionStarted = false,
            RequiresSafetyReview = requiresSafetyReview,
            AdjustmentPreview = new RollingAdjustmentPreview(outcome, kind, request.AdjustmentPreview!.OccurrenceId,
                beforeDuration, null, [], reason, occurrence?.AdjustmentId, false, true, false)
        };
    }

    private const int MoveDateDays = 7;

    private static IReadOnlyList<RollingPlanOccurrenceDto> WithMoveDates(
        IReadOnlyList<RollingPlanOccurrenceDto> mapped, RollingPlanStoreSnapshot snapshot, DateOnly today)
    {
        var all = snapshot.Occurrences ?? [];
        return mapped.Select(dto =>
        {
            var source = all.FirstOrDefault(item => item.OccurrenceId == dto.OccurrenceId);
            if (source is null || source.IsRest || source.IsStarted || source.IsCompleted || source.LocalDate < today)
                return dto;
            return dto with
            {
                MoveDates = Enumerable.Range(0, MoveDateDays).Select(offset =>
                {
                    var date = today.AddDays(offset);
                    return new RollingMoveDateDto(date, WorkoutRollingPlanRule.MoveBlock(source, date, today, all));
                }).ToArray()
            };
        }).ToArray();
    }

    private static IReadOnlyList<RollingPlanOccurrenceDto> MapSnapshotOccurrences(
        IReadOnlyList<RollingOccurrence> occurrences) =>
        MapOccurrences(occurrences, occurrences.Select(item => new RollingOccurrencePlan(
            item.OccurrenceId, item.LocalDate, RollingOccurrenceAction.Keep, item.IsRest, item.IsStarted,
            false, item.Sets, RollingPlanReason.PlanCurrent, item.OccurrenceId, item.OriginalLocalDate,
            item.AdjustmentId)).ToArray());

    private static RollingPlanInput BuildInput(Guid accountId, ResolveWorkoutPlanRequest request,
        RollingPlanStoreSnapshot snapshot, string timeZone)
    {
        var preference = request.FuturePreference is null
            ? null
            : new RollingFuturePreference(
                request.FuturePreference.AvailableWeekdays?.ToHashSet() ??
                snapshot.AvailableWeekdays?.ToHashSet() ?? new HashSet<DayOfWeek>(),
                request.FuturePreference.SessionsPerWeek ?? snapshot.Strategy.DaysPerWeek,
                request.FuturePreference.StrengthStyle ?? snapshot.Strategy.StrengthStyle);
        return new RollingPlanInput(
            accountId,
            request.LocalDate,
            timeZone,
            snapshot.TimeZoneVersion,
            snapshot.Strategy,
            snapshot.Cycle,
            snapshot.ActivePlan,
            snapshot.ActiveSession,
            snapshot.Occurrences ?? [],
            snapshot.CompletedExposures ?? [],
            snapshot.AvailableWeekdays ?? new HashSet<DayOfWeek>(),
            snapshot.Restrictions ?? new RollingSafety(true, true, true, HasEligibleContent: false),
            snapshot.CatalogVersion ?? string.Empty,
            snapshot.EvidenceFingerprint ?? string.Empty,
            new RollingIntent(
                ExplicitReplace: request.ReplaceFuture || request.ReplaceConfirmed,
                ReplacementConfirmed: request.ReplaceConfirmed,
                OneOffMoveOccurrenceId: request.OneOffMoveOccurrenceId,
                MoveTargetDate: request.MoveTargetDate,
                RestOccurrenceId: request.RestOccurrenceId,
                UndoAdjustmentId: request.UndoAdjustmentId,
                FuturePreference: preference));
    }

    private static RollingPlanResolutionResponse Map(Guid accountId, ResolveWorkoutPlanRequest request,
        RollingPlanStoreSnapshot snapshot, RollingPlanDecision evaluated, RollingPlanCommitResult? committed)
    {
        var decision = committed?.Decision ?? evaluated;
        var planId = committed?.PlanId ?? snapshot.ActivePlan?.PlanId;
        var revisionId = committed?.RevisionId ?? snapshot.ActivePlan?.RevisionId;
        var version = committed?.Version ?? snapshot.ActivePlan?.Version;
        var occurrencePlans = committed?.Occurrences ?? decision.Occurrences;
        var occurrences = MapOccurrences(snapshot.Occurrences ?? [], occurrencePlans);
        var moved = decision.Occurrences
            .Where(item => item.Action == RollingOccurrenceAction.Move && item.OccurrenceId is not null)
            .GroupBy(item => item.OccurrenceId!.Value)
            .ToDictionary(group => group.Key, group => group.Last().LocalDate);
        var outcome = decision.Outcome.ToString();
        var nextAction = decision.RequiresReplacementConfirmation ? "ConfirmReplacement" : decision.Outcome switch
        {
            RollingPlanOutcome.ServiceUnavailable => "Retry",
            RollingPlanOutcome.Unsolved => decision.RequiresSafetyReview ? "ReviewSafety" : "ReviewConstraints",
            RollingPlanOutcome.Rest => "Rest",
            _ => snapshot.ActiveSession is not null ? "ResumeSession" : "StartSession"
        };
        var diagnostic = decision.Outcome switch
        {
            RollingPlanOutcome.Ready => RollingPlanDiagnosticCode.Resolved,
            RollingPlanOutcome.Adapted => RollingPlanDiagnosticCode.Adapted,
            RollingPlanOutcome.Rest => RollingPlanDiagnosticCode.Rest,
            RollingPlanOutcome.Unsolved => RollingPlanDiagnosticCode.Unsolved,
            _ => RollingPlanDiagnosticCode.ServiceUnavailable
        };
        return new RollingPlanResolutionResponse(
            RollingPlanContract.Version,
            outcome,
            nextAction,
            decision.ReasonCodes,
            decision.Outcome == RollingPlanOutcome.ServiceUnavailable,
            planId,
            revisionId,
            version,
            request.LocalDate,
            snapshot.TimeZoneId,
            null,
            null,
            snapshot.PendingWriteId,
            moved.Count == 0 ? null : moved,
            diagnostic)
        {
            Strategy = new RollingPlanStrategyDto(snapshot.Strategy.Goal, snapshot.Strategy.StrengthStyle,
                snapshot.Strategy.DaysPerWeek, snapshot.Strategy.SessionMinutes, snapshot.Strategy.DefaultWorkingSets,
                snapshot.Strategy.IsBeginner),
            Cycle = new RollingPlanCycleDto(snapshot.Cycle.StableWeekIndex, snapshot.Cycle.RecoveryWeekIndex,
                snapshot.Cycle.RecoveryWeekIndex is null ? "Stable" : "Recovery"),
            Occurrences = occurrences,
            ActiveSession = snapshot.ActiveSession,
            CatalogVersion = snapshot.CatalogVersion,
            EvidenceFingerprint = snapshot.EvidenceFingerprint,
            IsReadOnly = true,
            SessionStarted = false,
            RequiresReplacementConfirmation = decision.RequiresReplacementConfirmation,
            RequiresSafetyReview = decision.RequiresSafetyReview,
            Setup = committed?.Setup,
            Replacement = committed?.Replacement
        };
    }

    private static IReadOnlyList<RollingPlanOccurrenceDto> MapOccurrences(
        IReadOnlyList<RollingOccurrence> originalOccurrences, IReadOnlyList<RollingOccurrencePlan> plans)
    {
        var originals = originalOccurrences
            .Where(occurrence => occurrence.OccurrenceId != Guid.Empty)
            .GroupBy(occurrence => occurrence.OccurrenceId)
            .ToDictionary(group => group.Key, group => group.First());
        return plans.Select(plan =>
        {
            originals.TryGetValue(plan.OccurrenceId ?? Guid.Empty, out var original);
            var isRest = plan.IsRest || (original?.IsRest ?? false);
            var relationship = plan.Action switch
            {
                RollingOccurrenceAction.Rest => "Rest",
                RollingOccurrenceAction.Restore => "Restored",
                RollingOccurrenceAction.Move => "Moved",
                RollingOccurrenceAction.CarryPriority => "CarriedPriority",
                RollingOccurrenceAction.Reschedule => "Rescheduled",
                RollingOccurrenceAction.Create => "Scheduled",
                _ => plan.IsStarted || (original?.IsStarted ?? false)
                    ? "Started"
                    : plan.IsCarriedPriority ? "CarriedPriority" : "Scheduled"
            };
            var originalDate = plan.OriginalLocalDate ?? original?.OriginalLocalDate;
            return new RollingPlanOccurrenceDto(
                plan.OccurrenceId,
                plan.SourceOccurrenceId,
                plan.LocalDate,
                originalDate,
                plan.Action is RollingOccurrenceAction.Move or RollingOccurrenceAction.CarryPriority or
                    RollingOccurrenceAction.Reschedule or RollingOccurrenceAction.Restore ? originalDate : null,
                isRest ? "Rest" : "Strength",
                original?.IsOptional ?? false,
                original?.IsPriority ?? plan.IsCarriedPriority,
                isRest,
                plan.IsStarted || (original?.IsStarted ?? false),
                plan.IsCarriedPriority,
                relationship,
                isRest ? null : plan.Sets > 0 ? plan.Sets : null,
                plan.Action.ToString(),
                plan.ReasonCode)
            {
                AdjustmentId = plan.AdjustmentId ??
                    (plan.Action == RollingOccurrenceAction.Restore ? null : original?.AdjustmentId)
            };
        }).ToArray();
    }

    private static string RequestHash(ResolveWorkoutPlanRequest request)
    {
        var normalized = request with
        {
            TimeZoneId = request.TimeZoneId?.Trim(),
            IdempotencyKey = request.IdempotencyKey?.Trim(),
            CatalogVersion = request.CatalogVersion?.Trim(),
            EvidenceFingerprint = request.EvidenceFingerprint?.Trim()
        };
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(normalized, RequestJson)));
        return Convert.ToHexString(bytes);
    }
    private static RollingPlanResolutionResponse Invalid(Guid accountId, ResolveWorkoutPlanRequest? request,
        string diagnostic, string reason)
    {
        _ = accountId;
        return Failure(request, RollingPlanResolutionOutcome.Unsolved,
            diagnostic is RollingPlanDiagnosticCode.IdempotencyKeyReused ? "Reload" : "ReviewConstraints",
            [reason], false, diagnostic);
    }

    private static RollingPlanResolutionResponse Stale(Guid accountId, ResolveWorkoutPlanRequest request,
        RollingPlanStoreSnapshot snapshot, string diagnostic, string reason)
    {
        _ = accountId;
        return Failure(request, RollingPlanResolutionOutcome.Unsolved, "Reload", [reason], true, diagnostic) with
        {
            PlanId = snapshot.ActivePlan?.PlanId,
            RevisionId = snapshot.ActivePlan?.RevisionId,
            PlanVersion = snapshot.ActivePlan?.Version,
            TimeZoneId = snapshot.TimeZoneId,
            CatalogVersion = snapshot.CatalogVersion,
            EvidenceFingerprint = snapshot.EvidenceFingerprint,
            Strategy = new RollingPlanStrategyDto(snapshot.Strategy.Goal, snapshot.Strategy.StrengthStyle,
                snapshot.Strategy.DaysPerWeek, snapshot.Strategy.SessionMinutes, snapshot.Strategy.DefaultWorkingSets,
                snapshot.Strategy.IsBeginner),
            Cycle = new RollingPlanCycleDto(snapshot.Cycle.StableWeekIndex, snapshot.Cycle.RecoveryWeekIndex,
                snapshot.Cycle.RecoveryWeekIndex is null ? "Stable" : "Recovery"),
            ActiveSession = snapshot.ActiveSession,
            PendingWriteId = snapshot.PendingWriteId
        };
    }

    private static RollingPlanResolutionResponse Unavailable(Guid accountId, ResolveWorkoutPlanRequest request,
        string diagnostic, string reason)
    {
        _ = accountId;
        return Failure(request, RollingPlanResolutionOutcome.ServiceUnavailable, "Retry", [reason], true, diagnostic);
    }

    private static RollingPlanResolutionResponse Failure(ResolveWorkoutPlanRequest? request, string outcome,
        string nextAction, IReadOnlyList<string> reasons, bool retryable, string diagnostic) => new(
        RollingPlanContract.Version,
        outcome,
        nextAction,
        reasons,
        retryable,
        null,
        null,
        null,
        request?.LocalDate ?? default,
        request?.TimeZoneId ?? string.Empty,
        null,
        null,
        null,
        null,
        diagnostic)
    {
        IsReadOnly = true,
        SessionStarted = false,
        Occurrences = []
    };
}
