using MuscleCuties.Core.Domain.Workout.Planning;
using MuscleCuties.Infrastructure.ApiClient;
using MuscleCuties.UseCases.Features.Caching;
using MuscleCuties.UseCases.Features.Workout.Planning;
using MuscleCuties.UseCases.Features.Workout.Planning.Contracts;

namespace MuscleCuties.Infrastructure.Cloud;

/// <summary>Context the mobile client must prove before an offline rolling snapshot can be shown.</summary>
public sealed record RollingPlanGatewayContext(
    bool NetworkAvailable,
    string CatalogVersion,
    string EvidenceFingerprint,
    bool RestrictionsValid,
    int? ActivePlanVersion,
    string? TimeZoneId = null);

/// <summary>Client boundary for rolling resolution, explicit occurrence adjustments and safe offline reads.</summary>
public interface IRollingPlanGateway
{
    Task<RollingPlanResolutionResponse> ResolveAsync(Guid accountId, ResolveWorkoutPlanRequest request,
        CancellationToken cancellationToken = default);

    Task<RollingPlanResolutionResponse> AdjustOccurrenceAsync(Guid accountId, ResolveWorkoutPlanRequest request,
        CancellationToken cancellationToken = default);

    Task<RollingPlanResolutionResponse> ResolveOrLoadCachedAsync(Guid accountId,
        ResolveWorkoutPlanRequest request, RollingPlanGatewayContext context,
        CancellationToken cancellationToken = default);

    /// <summary>Returns a read-only adjustment preview without committing or replacing the plan.</summary>
    Task<RollingPlanResolutionResponse> PreviewAdjustmentAsync(Guid accountId, ResolveWorkoutPlanRequest request,
        CancellationToken cancellationToken = default) =>
        ResolveAsync(accountId, request with { PreviewOnly = true }, cancellationToken);

    /// <summary>Reads one occurrence's effective prescription, active edit identity and optional exact proposal.
    /// Never writes; a missing answer leaves callers with no active edit and no inspected stamp.</summary>
    Task<OccurrencePrescriptionReadResponse?> ReadOccurrencePrescriptionAsync(Guid accountId,
        OccurrencePrescriptionReadRequest request, CancellationToken cancellationToken = default) =>
        Task.FromResult<OccurrencePrescriptionReadResponse?>(null);
}

/// <summary>Talks to the rolling-plan routes and serves only a matching, current-account encrypted cache offline.</summary>
public sealed class CloudRollingPlanStore(
    IMuscleCutiesBackendApiClient apiClient,
    ILocalCacheService cache,
    TimeProvider? clock = null) : IRollingPlanGateway
{
    private const string ResolveRoute = "/api/v1/workouts/plan/resolve";
    private const string AdjustmentsRoute = "/api/v1/workouts/plan/occurrence-adjustments";
    private const string AdjustmentPreviewsRoute = "/api/v1/workouts/plan/adjustment-previews";
    private const string OccurrencePrescriptionsRoute = "/api/v1/workouts/plan/occurrence-prescriptions";
    private readonly TimeProvider timeProvider = clock ?? TimeProvider.System;

    /// <summary>Resolves the rolling plan online and caches only a non-empty safe success.</summary>
    public async Task<RollingPlanResolutionResponse> ResolveAsync(Guid accountId, ResolveWorkoutPlanRequest request,
        CancellationToken cancellationToken = default)
    {
        var result = await SendOnlineAsync(accountId, ResolveRoute, request, cancellationToken).ConfigureAwait(false);
        return result.Response;
    }

    /// <summary>Applies one explicit occurrence adjustment online.</summary>
    public async Task<RollingPlanResolutionResponse> AdjustOccurrenceAsync(Guid accountId,
        ResolveWorkoutPlanRequest request, CancellationToken cancellationToken = default)
    {
        var result = await SendOnlineAsync(accountId, AdjustmentsRoute, request, cancellationToken)
            .ConfigureAwait(false);
        return result.Response;
    }

    /// <summary>Requests one read-only shorter, easier-variation or safe-swap preview.</summary>
    public async Task<RollingPlanResolutionResponse> PreviewAdjustmentAsync(Guid accountId,
        ResolveWorkoutPlanRequest request, CancellationToken cancellationToken = default)
    {
        var previewRequest = request with { PreviewOnly = true };
        var result = await SendOnlineAsync(accountId, AdjustmentPreviewsRoute, previewRequest, cancellationToken)
            .ConfigureAwait(false);
        return result.Response;
    }

    /// <summary>Reads one occurrence's effective prescription and active edit from the server. Never writes.</summary>
    public async Task<OccurrencePrescriptionReadResponse?> ReadOccurrencePrescriptionAsync(Guid accountId,
        OccurrencePrescriptionReadRequest request, CancellationToken cancellationToken = default)
    {
        if (accountId == Guid.Empty || request.DayId == Guid.Empty || request.PlanId == Guid.Empty ||
            request.RevisionId == Guid.Empty) return null;
        try
        {
            var response = await apiClient
                .SendMutationAsync<OccurrencePrescriptionReadRequest, OccurrencePrescriptionReadResponse>(
                    HttpMethod.Post, OccurrencePrescriptionsRoute, request, cancellationToken: cancellationToken)
                .ConfigureAwait(false);
            return response.Status == BackendApiStatus.Success ? response.Data : null;
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException)
        {
            if (cancellationToken.IsCancellationRequested) throw;
            return null;
        }
    }

    /// <summary>Uses the server when online; offline serves only a matching cache or a typed retryable Unsolved.</summary>
    public async Task<RollingPlanResolutionResponse> ResolveOrLoadCachedAsync(Guid accountId,
        ResolveWorkoutPlanRequest request, RollingPlanGatewayContext context,
        CancellationToken cancellationToken = default)
    {
        if (context.NetworkAvailable)
        {
            var result = await SendOnlineAsync(accountId, ResolveRoute, request, cancellationToken)
                .ConfigureAwait(false);
            if (result.Status is not (BackendApiStatus.OfflineRejected or BackendApiStatus.Timeout))
                return result.Response;
        }

        return await LoadSafeCachedAsync(accountId, request, context, cancellationToken).ConfigureAwait(false);
    }

    private async Task<(RollingPlanResolutionResponse Response, BackendApiStatus Status)> SendOnlineAsync(
        Guid accountId, string route, ResolveWorkoutPlanRequest request, CancellationToken cancellationToken)
    {
        var key = string.IsNullOrWhiteSpace(request.IdempotencyKey)
            ? Guid.NewGuid().ToString("N")
            : request.IdempotencyKey.Trim();
        var normalized = request with { IdempotencyKey = key };
        BackendApiResponse<RollingPlanResolutionResponse> response;
        try
        {
            response = await apiClient.SendMutationAsync<ResolveWorkoutPlanRequest, RollingPlanResolutionResponse>(
                HttpMethod.Post, route, normalized, idempotencyKey: key, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException)
        {
            if (cancellationToken.IsCancellationRequested) throw;
            return (Unavailable(normalized), BackendApiStatus.Timeout);
        }

        if (response.Status == BackendApiStatus.Success && response.Data is not null)
        {
            var accepted = RejectEmptySuccess(normalized, response.Data);
            if (accepted.Outcome is RollingPlanResolutionOutcome.Ready or RollingPlanResolutionOutcome.Adapted &&
                accepted.Occurrences is not { Count: > 0 })
                return (accepted, response.Status);
            if (!normalized.PreviewOnly && accepted.AdjustmentPreview is null &&
                accepted.Outcome is RollingPlanResolutionOutcome.Ready or RollingPlanResolutionOutcome.Adapted or
                    RollingPlanResolutionOutcome.Rest &&
                !accepted.RequiresSafetyReview && !accepted.RequiresReplacementConfirmation &&
                accepted.IsReadOnly && !accepted.SessionStarted)
                await TrySaveCacheAsync(accountId, normalized, accepted, cancellationToken).ConfigureAwait(false);
            return (accepted, response.Status);
        }

        if (response.Data is not null && response.Status is BackendApiStatus.Conflict or BackendApiStatus.ValidationFailed)
            return (response.Data, response.Status);

        return response.Status switch
        {
            BackendApiStatus.Conflict => (Failure(normalized, RollingPlanResolutionOutcome.Unsolved, "Reload",
                [RollingPlanReason.StaleEvidenceVersion], true, RollingPlanDiagnosticCode.StalePlanVersion),
                response.Status),
            BackendApiStatus.ValidationFailed => (Failure(normalized, RollingPlanResolutionOutcome.Unsolved,
                "ReviewConstraints", [RollingPlanReason.InvalidInput], false,
                RollingPlanDiagnosticCode.InvalidRequest), response.Status),
            _ => (Unavailable(normalized), response.Status)
        };
    }

    private async Task TrySaveCacheAsync(Guid accountId, ResolveWorkoutPlanRequest request,
        RollingPlanResolutionResponse response, CancellationToken cancellationToken)
    {
        var catalog = string.IsNullOrWhiteSpace(response.CatalogVersion)
            ? request.CatalogVersion
            : response.CatalogVersion;
        var evidence = string.IsNullOrWhiteSpace(response.EvidenceFingerprint)
            ? request.EvidenceFingerprint
            : response.EvidenceFingerprint;
        if (accountId == Guid.Empty || string.IsNullOrWhiteSpace(catalog) ||
            string.IsNullOrWhiteSpace(evidence) || string.IsNullOrWhiteSpace(response.TimeZoneId))
            return;
        var snapshot = new RollingPlanCacheSnapshot(
            accountId,
            response.LocalDate,
            response.TimeZoneId,
            catalog,
            evidence,
            response.PlanVersion,
            RestrictionsValid: !response.RequiresSafetyReview &&
                response.Outcome != RollingPlanResolutionOutcome.Unsolved,
            response with { IsReadOnly = true, SessionStarted = false },
            response.PlanVersion ?? 0);
        try
        {
            await cache.SaveRollingPlanSnapshotAsync(accountId, snapshot, timeProvider.GetUtcNow(),
                cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is UnauthorizedAccessException or IOException)
        {
            // A cache write failure never turns a valid server result into a failure.
        }
    }

    private async Task<RollingPlanResolutionResponse> LoadSafeCachedAsync(Guid accountId,
        ResolveWorkoutPlanRequest request, RollingPlanGatewayContext context, CancellationToken cancellationToken)
    {
        CachedSnapshotEnvelope<RollingPlanCacheSnapshot>? envelope;
        try
        {
            envelope = await cache.LoadRollingPlanSnapshotAsync(accountId, cancellationToken).ConfigureAwait(false);
        }
        catch (UnauthorizedAccessException)
        {
            return Failure(request, RollingPlanResolutionOutcome.Unsolved, "Retry",
                [RollingPlanReason.InvalidAccount], true, RollingPlanDiagnosticCode.SnapshotUnavailable);
        }
        catch (IOException)
        {
            return Failure(request, RollingPlanResolutionOutcome.Unsolved, "Retry",
                [RollingPlanDiagnosticCode.StoreUnavailable], true, RollingPlanDiagnosticCode.SnapshotUnavailable);
        }

        if (envelope?.Payload is not { } payload || payload.AccountId != accountId ||
            payload.Resolution is null)
            return Failure(request, RollingPlanResolutionOutcome.Unsolved, "Retry",
                [RollingPlanReason.StaleEvidenceVersion], true, RollingPlanDiagnosticCode.SnapshotUnavailable);
        if (!context.RestrictionsValid || !payload.RestrictionsValid ||
            payload.Resolution.RequiresSafetyReview)
            return Failure(request, RollingPlanResolutionOutcome.Unsolved, "ReviewSafety",
                [RollingPlanReason.SafetyReviewRequired], true, RollingPlanDiagnosticCode.SnapshotUnavailable)
                with { SafetyCause = RollingSafetyCause.Offline };
        if (envelope.IsStale(timeProvider.GetUtcNow()))
            return Failure(request, RollingPlanResolutionOutcome.Unsolved, "Reload",
                [RollingPlanReason.StaleEvidenceVersion], true, RollingPlanDiagnosticCode.StaleEvidenceVersion);
        var expectedCatalog = string.IsNullOrWhiteSpace(context.CatalogVersion)
            ? request.CatalogVersion
            : context.CatalogVersion;
        if (string.IsNullOrWhiteSpace(expectedCatalog) ||
            !string.Equals(expectedCatalog, payload.CatalogVersion, StringComparison.Ordinal))
            return Failure(request, RollingPlanResolutionOutcome.Unsolved, "Reload",
                [RollingPlanReason.StaleCatalogVersion], true, RollingPlanDiagnosticCode.StaleCatalogVersion);
        var expectedEvidence = string.IsNullOrWhiteSpace(context.EvidenceFingerprint)
            ? request.EvidenceFingerprint
            : context.EvidenceFingerprint;
        if (string.IsNullOrWhiteSpace(payload.EvidenceFingerprint) ||
            (!string.IsNullOrWhiteSpace(expectedEvidence) &&
             !string.Equals(expectedEvidence, payload.EvidenceFingerprint, StringComparison.Ordinal)) ||
            (!string.IsNullOrWhiteSpace(request.EvidenceFingerprint) &&
             !string.Equals(request.EvidenceFingerprint, payload.EvidenceFingerprint, StringComparison.Ordinal)))
            return Failure(request, RollingPlanResolutionOutcome.Unsolved, "Reload",
                [RollingPlanReason.StaleEvidenceVersion], true, RollingPlanDiagnosticCode.StaleEvidenceVersion);
        if (context.ActivePlanVersion is { } expectedVersion && payload.ActivePlanVersion != expectedVersion)
            return Failure(request, RollingPlanResolutionOutcome.Unsolved, "Reload",
                [RollingPlanReason.StaleSafetyVersion], true, RollingPlanDiagnosticCode.StalePlanVersion);
        if (!string.IsNullOrWhiteSpace(payload.TimeZoneId) &&
            !string.IsNullOrWhiteSpace(request.TimeZoneId) &&
            !string.Equals(payload.TimeZoneId, request.TimeZoneId, StringComparison.Ordinal))
            return Failure(request, RollingPlanResolutionOutcome.Unsolved, "Reload",
                [RollingPlanReason.StaleSafetyVersion], true, RollingPlanDiagnosticCode.StaleTimeZone);
        if (request.LocalDate != default && payload.LocalDate != request.LocalDate)
            return Failure(request, RollingPlanResolutionOutcome.Unsolved, "Reload",
                [RollingPlanReason.StaleEvidenceVersion], true, RollingPlanDiagnosticCode.StaleEvidenceVersion);
        if (payload.Resolution.Outcome is RollingPlanResolutionOutcome.Ready or RollingPlanResolutionOutcome.Adapted &&
            payload.Resolution.Occurrences is not { Count: > 0 })
            return Failure(request, RollingPlanResolutionOutcome.Unsolved, "Retry",
                [RollingPlanReason.NoEligibleContent], true, RollingPlanDiagnosticCode.SnapshotUnavailable);
        if (payload.Resolution.Outcome is RollingPlanResolutionOutcome.Unsolved or
            RollingPlanResolutionOutcome.ServiceUnavailable)
            return Failure(request, RollingPlanResolutionOutcome.Unsolved, "Retry",
                [RollingPlanReason.StaleEvidenceVersion], true, RollingPlanDiagnosticCode.SnapshotUnavailable);
        return payload.Resolution with { IsReadOnly = true, SessionStarted = false };
    }

    private static RollingPlanResolutionResponse RejectEmptySuccess(ResolveWorkoutPlanRequest request,
        RollingPlanResolutionResponse response) =>
        response.Outcome is RollingPlanResolutionOutcome.Ready or RollingPlanResolutionOutcome.Adapted &&
        response.Occurrences is not { Count: > 0 }
            ? Failure(request, RollingPlanResolutionOutcome.Unsolved, "Retry",
                [RollingPlanReason.NoEligibleContent], true, RollingPlanDiagnosticCode.SnapshotUnavailable)
            : response;

    private static RollingPlanResolutionResponse Unavailable(ResolveWorkoutPlanRequest request) =>
        Failure(request, RollingPlanResolutionOutcome.ServiceUnavailable, "Retry",
            [RollingPlanDiagnosticCode.StoreUnavailable], true, RollingPlanDiagnosticCode.StoreUnavailable);

    private static RollingPlanResolutionResponse Failure(ResolveWorkoutPlanRequest request, RollingPlanOutcome outcome,
        string nextAction, IReadOnlyList<string> reasons, bool retryable, string diagnostic) =>
        Failure(request, outcome.ToString(), nextAction, reasons, retryable, diagnostic);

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
