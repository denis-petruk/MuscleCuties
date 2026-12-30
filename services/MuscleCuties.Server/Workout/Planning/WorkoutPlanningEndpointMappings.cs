using System.Security.Claims;
using Microsoft.AspNetCore.Mvc;
using MuscleCuties.UseCases.Features.Workout.Planning;
using MuscleCuties.UseCases.Features.Workout.Planning.Contracts;

namespace MuscleCuties.Server.Workout.Planning;

/// <summary>The plan-generation and regeneration routes.</summary>
public static class WorkoutPlanningEndpointMappings
{
    internal const string ReadyPreviewRoute = "/api/v1/workouts/ready-preview";
    private const string CatalogRoute = "/api/v1/workouts/catalog";
    private const string StrengthPreviewRoute = "/api/v1/workouts/plan/strength-preview";
    private const string ReconcileRoute = "/api/v1/workouts/plan/reconcile";
    private const string ExerciseExclusionCatalogRoute = "/api/v1/workouts/plan/exercise-exclusions";
    private const string StrengthProposalsRoute = "/api/v1/workouts/plan/strength-proposals";
    private const string StrengthProposalAcceptRoute =
        "/api/v1/workouts/plan/strength-proposals/{proposalId:guid}/accept";
    private const string LeaseActionRoute = "/api/v1/workouts/plan/lease/{action}";
    private const string AnswersRoute = "/api/v1/workouts/plan/answers";
    private const string HiitCaptureChallengeRoute = "/api/v1/workouts/plan/hiit-evidence-challenge";

    private const string StatusAccepted = "Accepted";
    private const string StatusInvalidInput = "InvalidInput";
    private const string StatusNotFound = "NotFound";
    private const string StatusConflict = "Conflict";
    private const string StatusStale = "Stale";
    private const string StatusLimited = "Limited";
    private const string StatusInvalidProposal = "InvalidProposal";

    private const string LeaseActionRenew = "renew";
    private const string LeaseActionClose = "close";
    private const string LeaseActionTakeover = "takeover";

    private const string ErrorCodeWorkoutPreviewOpen = "WorkoutPreviewOpen";
    private const string ErrorCodeWorkoutPlanningInputsChanged = "WorkoutPlanningInputsChanged";
    private const string ErrorCodeWorkoutAnswersUnavailable = "WorkoutAnswersUnavailable";
    private const string ErrorCodeWorkoutPreferencesRequireProposal = "WorkoutPreferencesRequireProposal";
    private const string ErrorMessageWorkoutPreferencesRequireProposal =
        "Upgrade the app and submit workout preferences with the proposal.";

    /// <summary>Registers the planning endpoints.</summary>
    public static IEndpointRouteBuilder MapWorkoutPlanningEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/api/v1/workouts/plan/style-offer", async (ClaimsPrincipal principal,
            [FromServices] IStrengthStyleOfferStore store, CancellationToken cancellationToken) =>
        {
            if (!ApiApplication.TryGetUserId(principal, out var userId)) return Results.Unauthorized();
            return Results.Ok(new StrengthStyleOfferResponse(await store.GetCurrentAsync(userId, cancellationToken).ConfigureAwait(false)));
        }).RequireAuthorization();

        endpoints.MapPost("/api/v1/workouts/plan/style-offer/{offerId:guid}/dismiss", async (Guid offerId,
            ClaimsPrincipal principal, [FromServices] IStrengthStyleOfferStore store, CancellationToken cancellationToken) =>
        {
            if (!ApiApplication.TryGetUserId(principal, out var userId)) return Results.Unauthorized();
            return Results.Ok(new StrengthStyleOfferDismissResult(await store.DismissAsync(userId, offerId, cancellationToken).ConfigureAwait(false)));
        }).RequireAuthorization();
        endpoints.MapGet(CatalogRoute, async (
                [FromServices] IWorkoutPlanningApplicationService planningService,
                CancellationToken cancellationToken) =>
            Results.Ok(await planningService.GetCatalogAsync(cancellationToken).ConfigureAwait(false)))
            .RequireAuthorization();

        endpoints.MapGet(ExerciseExclusionCatalogRoute, async (
                ClaimsPrincipal principal,
                [FromServices] GetReviewedExerciseExclusionCatalogV020UseCase catalog,
                CancellationToken cancellationToken) =>
            {
                if (!ApiApplication.TryGetUserId(principal, out _))
                    return Results.Unauthorized();
                return Results.Ok(await catalog.ExecuteAsync(cancellationToken).ConfigureAwait(false));
            })
            .RequireAuthorization();

        endpoints.MapPost(ReconcileRoute, async (
                ClaimsPrincipal principal,
                [FromServices] WorkoutPendingRevisionJobHandler handler,
                CancellationToken cancellationToken) =>
            {
                if (!ApiApplication.TryGetUserId(principal, out var userId))
                    return Results.Unauthorized();
                var outcome = await handler.ExecuteAsync(userId, cancellationToken).ConfigureAwait(false);
                return Results.Ok(new WorkoutReconciliationResponse(outcome.ToString()));
            })
            .RequireAuthorization();

        endpoints.MapPost(ReadyPreviewRoute, async (HttpRequest http, ClaimsPrincipal principal,
            [FromServices] IWorkoutPlanningApplicationService planning, CancellationToken cancellationToken) =>
        {
            if (!ApiApplication.TryGetUserId(principal, out var owner)) return Results.Unauthorized();
            if (!http.HasJsonContentType()) return Results.StatusCode(StatusCodes.Status415UnsupportedMediaType);
            ReadyWorkoutRequest? request;
            try { request = await http.ReadFromJsonAsync<ReadyWorkoutRequest>(cancellationToken); }
            catch (System.Text.Json.JsonException) { request = null; }
            if (request is null) return Results.BadRequest(PreviewReadyWorkoutUseCase.InvalidRequest());
            const string capability = "X-Ready-Timed";
            var supportsTimed = http.Headers[capability] is { Count: 1 } values && values[0] == "1";
            var result = await planning.PreviewReadyAsync(owner, request, cancellationToken, supportsTimed);
            if (supportsTimed) http.HttpContext.Response.Headers[capability] = "1";
            return Results.Json(result, statusCode: result.Outcome switch
            {
                "TimedRepresentationRequired" => StatusCodes.Status406NotAcceptable,
                "InvalidData" => StatusCodes.Status400BadRequest,
                "ServiceUnavailable" => StatusCodes.Status503ServiceUnavailable,
                "SearchFailure" => StatusCodes.Status500InternalServerError,
                _ => StatusCodes.Status200OK
            });
        }).RequireAuthorization();

        endpoints.MapPost(StrengthPreviewRoute, async (
                StrengthPlanPreviewRequestV020 request,
                ClaimsPrincipal principal,
                [FromServices] IWorkoutPlanningApplicationService planningService,
                CancellationToken cancellationToken) =>
            {
                if (!ApiApplication.TryGetUserId(principal, out var ownerUserId))
                    return Results.Unauthorized();
                var result = await planningService.PreviewPlanAsync(ownerUserId, request, cancellationToken)
                    .ConfigureAwait(false);
                return result.Status == StatusInvalidInput
                    ? Results.BadRequest(result)
                    : Results.Ok(result);
            })
            .RequireAuthorization();

        endpoints.MapPost(StrengthProposalsRoute, async (
                StrengthPlanPreviewRequestV020 request,
                ClaimsPrincipal principal,
                [FromServices] IWorkoutPlanningApplicationService planningService,
                CancellationToken cancellationToken) =>
            {
                if (!ApiApplication.TryGetUserId(principal, out var ownerUserId))
                    return Results.Unauthorized();

                if (request.DraftPreferences is null)
                    return Results.Conflict(new
                    {
                        code = ErrorCodeWorkoutPreferencesRequireProposal,
                        message = ErrorMessageWorkoutPreferencesRequireProposal
                    });

                try
                {
                    var result = await planningService.CreateProposalAsync(ownerUserId, request, cancellationToken)
                        .ConfigureAwait(false);
                    return Results.Ok(result);
                }
                catch (WorkoutPreviewAlreadyOpenException exception)
                {
                    return Results.Conflict(new { code = ErrorCodeWorkoutPreviewOpen, message = exception.Message });
                }
                catch (WorkoutPlanningInputsChangedException exception)
                {
                    return Results.Conflict(new { code = ErrorCodeWorkoutPlanningInputsChanged, message = exception.Message });
                }
            })
            .RequireAuthorization();

        endpoints.MapPost(StrengthProposalAcceptRoute, async (
                Guid proposalId,
                AcceptStrengthPlanProposalRequestV020 request,
                ClaimsPrincipal principal,
                [FromServices] IWorkoutPlanningApplicationService planningService,
                CancellationToken cancellationToken) =>
            {
                if (!ApiApplication.TryGetUserId(principal, out var ownerUserId))
                    return Results.Unauthorized();

                if (request.ProposalId != proposalId)
                    return Results.BadRequest();
                var result = await planningService.AcceptProposalAsync(ownerUserId, request, cancellationToken)
                    .ConfigureAwait(false);
                return result.Status switch
                {
                    StatusAccepted => Results.Ok(result),
                    StatusInvalidInput => Results.BadRequest(result),
                    StatusNotFound => Results.NotFound(result),
                    StatusConflict or StatusStale => Results.Conflict(result),
                    StatusLimited or StatusInvalidProposal => Results.UnprocessableEntity(result),
                    _ => Results.Conflict(result)
                };
            })
            .RequireAuthorization();

        endpoints.MapGet("/api/v1/workouts/plan/lease/active", async (ClaimsPrincipal principal,
            [FromServices] IStrengthPlanProposalStoreV020 store, CancellationToken cancellationToken) =>
        {
            if (!ApiApplication.TryGetUserId(principal, out var userId)) return Results.Unauthorized();
            return Results.Ok(await store.GetActivePreviewAsync(userId, cancellationToken).ConfigureAwait(false));
        }).RequireAuthorization();

        endpoints.MapPost(LeaseActionRoute, async (
                string action, PlanningLeaseRequest request, ClaimsPrincipal principal,
                [FromServices] IStrengthPlanProposalStoreV020 store, CancellationToken cancellationToken) =>
            {
                if (!ApiApplication.TryGetUserId(principal, out var userId)) return Results.Unauthorized();
                var result = action switch
                {
                    LeaseActionRenew => await store.RenewAsync(userId, request, cancellationToken).ConfigureAwait(false),
                    LeaseActionClose => await store.CloseAsync(userId, request, cancellationToken).ConfigureAwait(false),
                    LeaseActionTakeover => await store.TakeoverAsync(userId, request.ProposalId, cancellationToken).ConfigureAwait(false),
                    _ => null
                };
                return result is null ? Results.NotFound() : Results.Ok(result);
            }).RequireAuthorization();

        endpoints.MapPost(HiitCaptureChallengeRoute, async (ClaimsPrincipal principal,
            [FromServices] IHiitEvidenceCaptureStore store, CancellationToken cancellationToken) =>
        {
            if (!ApiApplication.TryGetUserId(principal, out var userId)) return Results.Unauthorized();
            return Results.Ok(await store.IssueAsync(userId, cancellationToken).ConfigureAwait(false));
        }).RequireAuthorization();

        endpoints.MapGet(AnswersRoute, async (ClaimsPrincipal principal,
            [FromServices] IStrengthPlanProposalStoreV020 store, CancellationToken cancellationToken) =>
        {
            if (!ApiApplication.TryGetUserId(principal, out var userId)) return Results.Unauthorized();
            return Results.Ok(await store.ReadAnswersAsync(userId, cancellationToken).ConfigureAwait(false));
        }).RequireAuthorization();

        endpoints.MapPut(AnswersRoute, async (SaveActivityAnswersRequest request,
            ClaimsPrincipal principal, [FromServices] IStrengthPlanProposalStoreV020 store, CancellationToken cancellationToken) =>
        {
            if (!ApiApplication.TryGetUserId(principal, out var userId)) return Results.Unauthorized();
            try { return Results.Ok(await store.SaveAnswersAsync(userId, request, cancellationToken).ConfigureAwait(false)); }
            catch (WorkoutPreviewAlreadyOpenException exception)
            { return Results.Conflict(new { code = ErrorCodeWorkoutPreviewOpen, message = exception.Message }); }
            catch (WorkoutPlanningInputsChangedException exception)
            { return Results.Conflict(new { code = ErrorCodeWorkoutPlanningInputsChanged, message = exception.Message }); }
            catch (InvalidOperationException)
            {
                return Results.Conflict(new
                {
                    code = ErrorCodeWorkoutAnswersUnavailable,
                    message = "Workout planning answers cannot be updated right now."
                });
            }
        }).RequireAuthorization();

        return endpoints;
    }

}

