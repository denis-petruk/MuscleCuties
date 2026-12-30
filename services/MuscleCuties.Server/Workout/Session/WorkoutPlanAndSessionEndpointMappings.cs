using System.Security.Claims;
using Microsoft.AspNetCore.Mvc;
using MuscleCuties.Infrastructure.PostgreSql.Workout.Session;
using MuscleCuties.UseCases.Features.Workout.Overview.Contracts;
using MuscleCuties.UseCases.Features.Workout.Session.Contracts;

namespace MuscleCuties.Server.Workout.Session;

/// <summary>The routes that read the current plan and its session detail.</summary>
public static class WorkoutPlanAndSessionEndpointMappings
{
    /// <summary>Registers the plan and session endpoints.</summary>
    public static IEndpointRouteBuilder MapWorkoutPlanAndSessionEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/v1/workouts").RequireAuthorization();

        group.MapGet("/overview", async (
            ClaimsPrincipal principal,
            [FromServices] PostgresWorkoutPlanAndSessionStore store,
            [FromQuery] DateOnly? startDate,
            CancellationToken cancellationToken) =>
        {
            if (!ApiApplication.TryGetUserId(principal, out var userId))
                return Results.Unauthorized();

            var effectiveStart = startDate ?? DateOnly.FromDateTime(DateTime.UtcNow);
            var response = await store.LoadOverviewAsync(
                userId,
                new WorkoutOverviewRequest(effectiveStart),
                cancellationToken).ConfigureAwait(false);
            return Results.Ok(response);
        });

        group.MapPost("/reschedule", async (
            [FromBody] RescheduleWorkoutDayRequest request,
            ClaimsPrincipal principal,
            [FromServices] PostgresWorkoutPlanAndSessionStore store,
            CancellationToken cancellationToken) =>
        {
            if (!ApiApplication.TryGetUserId(principal, out var userId))
                return Results.Unauthorized();

            // Beta 1.0.0 gates rescheduling to 1.1. The deployed route fails closed instead of
            // relying on a client that no longer renders the action.
            if (!MuscleCuties.Core.Domain.Workout.BetaWorkoutScope.ReschedulingEnabled)
                return Results.Conflict(new
                {
                    error = MuscleCuties.Core.Domain.Workout.BetaWorkoutScope.ReschedulingGateCode
                });

            try
            {
                await store.RescheduleAsync(userId, request, cancellationToken).ConfigureAwait(false);
                return Results.Ok();
            }
            catch (KeyNotFoundException)
            {
                return Results.NotFound();
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });

        group.MapPut("/optional-session", async (
            [FromBody] SetWorkoutSessionOptionalRequest request,
            ClaimsPrincipal principal,
            [FromServices] PostgresWorkoutPlanAndSessionStore store,
            CancellationToken cancellationToken) =>
        {
            if (!ApiApplication.TryGetUserId(principal, out var userId)) return Results.Unauthorized();
            try
            {
                await store.SetSessionOptionalAsync(userId, request, cancellationToken).ConfigureAwait(false);
                return Results.Ok();
            }
            catch (KeyNotFoundException) { return Results.NotFound(); }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
            { return Results.BadRequest(new { error = ex.Message }); }
        });

        group.MapPut("/optional-exercise", async (
            [FromBody] SetWorkoutExerciseOptionalRequest request,
            ClaimsPrincipal principal,
            [FromServices] PostgresWorkoutPlanAndSessionStore store,
            CancellationToken cancellationToken) =>
        {
            if (!ApiApplication.TryGetUserId(principal, out var userId)) return Results.Unauthorized();
            try
            {
                await store.SetExerciseOptionalAsync(userId, request, cancellationToken).ConfigureAwait(false);
                return Results.Ok();
            }
            catch (KeyNotFoundException) { return Results.NotFound(); }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
            { return Results.BadRequest(new { error = ex.Message }); }
        });

        group.MapGet("/day-sessions/{workoutDayId:int}/inspection/{planId:guid}/{revisionId:guid}", async (
            int workoutDayId, Guid planId, Guid revisionId, ClaimsPrincipal principal,
            [FromServices] PostgresWorkoutPlanAndSessionStore store, CancellationToken ct) =>
        {
            if (!ApiApplication.TryGetUserId(principal, out var userId)) return Results.Unauthorized();
            if (workoutDayId <= 0 || planId == Guid.Empty || revisionId == Guid.Empty) return Results.BadRequest();
            try { return Results.Ok(await store.GetDetailAsync(userId, workoutDayId, ct, (planId, revisionId)).ConfigureAwait(false)); }
            catch (KeyNotFoundException) { return Results.NotFound(); }
        });

        group.MapGet("/day-sessions/{workoutDayId:int}", async (
            int workoutDayId,
            ClaimsPrincipal principal,
            [FromServices] PostgresWorkoutPlanAndSessionStore store,
            CancellationToken cancellationToken) =>
        {
            if (!ApiApplication.TryGetUserId(principal, out var userId))
                return Results.Unauthorized();

            try
            {
                var detail = await store.GetDetailAsync(userId, workoutDayId, cancellationToken).ConfigureAwait(false);
                return Results.Ok(detail);
            }
            catch (KeyNotFoundException)
            {
                return Results.NotFound();
            }
            catch (ArgumentOutOfRangeException)
            {
                return Results.BadRequest();
            }
        });

        group.MapPut("/day-sessions/superset-split", async (
            [FromBody] SplitWorkoutSupersetRequest request,
            ClaimsPrincipal principal,
            [FromServices] PostgresWorkoutPlanAndSessionStore store,
            CancellationToken cancellationToken) =>
        {
            if (!ApiApplication.TryGetUserId(principal, out var userId)) return Results.Unauthorized();
            try
            {
                await store.SplitSupersetAsync(userId, request, cancellationToken).ConfigureAwait(false);
                return Results.Ok();
            }
            catch (KeyNotFoundException) { return Results.NotFound(); }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
            { return Results.BadRequest(new { error = ex.Message }); }
        });

        group.MapPost("/day-sessions/log", async (
            [FromBody] LogWorkoutSessionRequest request,
            ClaimsPrincipal principal,
            [FromServices] PostgresWorkoutPlanAndSessionStore store,
            CancellationToken cancellationToken) =>
        {
            if (!ApiApplication.TryGetUserId(principal, out var userId))
                return Results.Unauthorized();

            try
            {
                await store.LogAsync(userId, request, cancellationToken).ConfigureAwait(false);
                return Results.Ok();
            }
            catch (KeyNotFoundException)
            {
                return Results.NotFound();
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });

        group.MapGet("/day-exercises/{workoutDayExerciseId:int}/swaps", async (
            int workoutDayExerciseId,
            ClaimsPrincipal principal,
            [FromServices] PostgresWorkoutPlanAndSessionStore store,
            CancellationToken cancellationToken) =>
        {
            if (!ApiApplication.TryGetUserId(principal, out var userId))
                return Results.Unauthorized();

            var candidates = await store.GetSwapCandidatesAsync(userId, workoutDayExerciseId, cancellationToken)
                .ConfigureAwait(false);
            return Results.Ok(candidates);
        });

        group.MapPost("/day-exercises/swap", async (
            [FromBody] SwapWorkoutExerciseRequest request,
            ClaimsPrincipal principal,
            [FromServices] PostgresWorkoutPlanAndSessionStore store,
            CancellationToken cancellationToken) =>
        {
            if (!ApiApplication.TryGetUserId(principal, out var userId))
                return Results.Unauthorized();

            try
            {
                await store.SwapAsync(userId, request, cancellationToken).ConfigureAwait(false);
                return Results.Ok();
            }
            catch (KeyNotFoundException)
            {
                return Results.NotFound();
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });

        group.MapGet("/day-exercises/{workoutDayExerciseId:int}/movement-note", async (
            int workoutDayExerciseId,
            ClaimsPrincipal principal,
            [FromServices] PostgresWorkoutPlanAndSessionStore store,
            CancellationToken cancellationToken) =>
        {
            if (!ApiApplication.TryGetUserId(principal, out var userId))
                return Results.Unauthorized();

            try
            {
                var note = await store.GetMovementNoteAsync(userId, workoutDayExerciseId, cancellationToken)
                    .ConfigureAwait(false);
                return Results.Ok(note);
            }
            catch (KeyNotFoundException)
            {
                return Results.NotFound();
            }
            catch (ArgumentOutOfRangeException)
            {
                return Results.BadRequest();
            }
        });

        group.MapPut("/day-exercises/movement-note", async (
            [FromBody] SaveWorkoutMovementNoteRequest request,
            ClaimsPrincipal principal,
            [FromServices] PostgresWorkoutPlanAndSessionStore store,
            CancellationToken cancellationToken) =>
        {
            if (!ApiApplication.TryGetUserId(principal, out var userId))
                return Results.Unauthorized();

            try
            {
                await store.SaveMovementNoteAsync(userId, request, cancellationToken).ConfigureAwait(false);
                return Results.Ok();
            }
            catch (KeyNotFoundException)
            {
                return Results.NotFound();
            }
            catch (ArgumentOutOfRangeException)
            {
                return Results.BadRequest();
            }
        });

        return endpoints;
    }

}
