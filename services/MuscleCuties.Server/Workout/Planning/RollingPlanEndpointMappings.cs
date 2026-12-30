using System.Security.Claims;
using Microsoft.AspNetCore.Mvc;
using MuscleCuties.UseCases.Features.Workout.Planning;
using MuscleCuties.UseCases.Features.Workout.Planning.Contracts;

namespace MuscleCuties.Server.Workout.Planning;

/// <summary>Idempotent rolling-plan resolution and explicit occurrence adjustment routes.</summary>
public static class RollingPlanEndpointMappings
{
    internal const string ResolveRoute = "/api/v1/workouts/plan/resolve";
    internal const string AdjustmentsRoute = "/api/v1/workouts/plan/occurrence-adjustments";
    internal const string AdjustmentPreviewsRoute = "/api/v1/workouts/plan/adjustment-previews";
    internal const string OccurrencePrescriptionsRoute = "/api/v1/workouts/plan/occurrence-prescriptions";

    public static IEndpointRouteBuilder MapRollingPlanEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapPost(ResolveRoute, (HttpRequest http, ClaimsPrincipal principal,
                [FromServices] ResolveRollingPlanUseCase useCase, CancellationToken cancellationToken) =>
            HandleAsync(http, principal, useCase, occurrenceAdjustmentRoute: false, adjustmentPreviewRoute: false,
                cancellationToken))
            .RequireAuthorization();
        endpoints.MapPost(AdjustmentsRoute, (HttpRequest http, ClaimsPrincipal principal,
                [FromServices] ResolveRollingPlanUseCase useCase, CancellationToken cancellationToken) =>
            HandleAsync(http, principal, useCase, occurrenceAdjustmentRoute: true, adjustmentPreviewRoute: false,
                cancellationToken))
            .RequireAuthorization();
        endpoints.MapPost(AdjustmentPreviewsRoute, (HttpRequest http, ClaimsPrincipal principal,
                [FromServices] ResolveRollingPlanUseCase useCase, CancellationToken cancellationToken) =>
            HandleAsync(http, principal, useCase, occurrenceAdjustmentRoute: false, adjustmentPreviewRoute: true,
                cancellationToken))
            .RequireAuthorization();
        endpoints.MapPost(OccurrencePrescriptionsRoute, async (HttpRequest http, ClaimsPrincipal principal,
                [FromServices] PreviewOccurrencePrescriptionUseCase useCase, CancellationToken cancellationToken) =>
            {
                if (!ApiApplication.TryGetUserId(principal, out var owner)) return Results.Unauthorized();
                if (!http.HasJsonContentType())
                    return Results.StatusCode(StatusCodes.Status415UnsupportedMediaType);
                OccurrencePrescriptionReadRequest? request;
                try
                {
                    request = await http.ReadFromJsonAsync<OccurrencePrescriptionReadRequest>(cancellationToken)
                        .ConfigureAwait(false);
                }
                catch (System.Text.Json.JsonException)
                {
                    request = null;
                }
                if (request is null) return Results.BadRequest();
                var result = await useCase.ExecuteAsync(owner, request, cancellationToken).ConfigureAwait(false);
                return Results.Json(result, statusCode: StatusCodes.Status200OK);
            })
            .RequireAuthorization();
        return endpoints;
    }

    private static async Task<IResult> HandleAsync(HttpRequest http, ClaimsPrincipal principal,
        ResolveRollingPlanUseCase useCase, bool occurrenceAdjustmentRoute, bool adjustmentPreviewRoute,
        CancellationToken cancellationToken)
    {
        if (!ApiApplication.TryGetUserId(principal, out var owner)) return Results.Unauthorized();
        if (!http.HasJsonContentType()) return Results.StatusCode(StatusCodes.Status415UnsupportedMediaType);
        ResolveWorkoutPlanRequest? request;
        try
        {
            request = await http.ReadFromJsonAsync<ResolveWorkoutPlanRequest>(cancellationToken)
                .ConfigureAwait(false);
        }
        catch (System.Text.Json.JsonException)
        {
            request = null;
        }
        var result = await useCase.ExecuteAsync(owner, request, occurrenceAdjustmentRoute, adjustmentPreviewRoute,
                cancellationToken)
            .ConfigureAwait(false);
        return Results.Json(result, statusCode: StatusFor(result));
    }

    private static int StatusFor(RollingPlanResolutionResponse result)
    {
        if (result.DiagnosticCode is RollingPlanDiagnosticCode.InvalidAccount or
            RollingPlanDiagnosticCode.InvalidRequest or RollingPlanDiagnosticCode.UnsupportedContractVersion)
            return StatusCodes.Status400BadRequest;
        if (result.DiagnosticCode is RollingPlanDiagnosticCode.StalePlanVersion or
            RollingPlanDiagnosticCode.StaleCatalogVersion or RollingPlanDiagnosticCode.StaleEvidenceVersion or
            RollingPlanDiagnosticCode.StaleTimeZone or RollingPlanDiagnosticCode.IdempotencyKeyReused or
            RollingPlanDiagnosticCode.StaleOccurrence or
            RollingPlanDiagnosticCode.OccurrenceAdjustmentWritesDisabled)
            return StatusCodes.Status409Conflict;
        if (result.Outcome == RollingPlanResolutionOutcome.ServiceUnavailable ||
            result.DiagnosticCode is RollingPlanDiagnosticCode.StoreUnavailable or
                RollingPlanDiagnosticCode.SnapshotUnavailable)
            return StatusCodes.Status503ServiceUnavailable;
        return StatusCodes.Status200OK;
    }
}
