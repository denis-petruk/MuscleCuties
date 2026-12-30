using System.Security.Claims;
using Microsoft.AspNetCore.Mvc;
using MuscleCuties.Infrastructure.PostgreSql.Persistence;
using MuscleCuties.UseCases.Features.Workout.ActiveSession;
using MuscleCuties.UseCases.Features.Workout.Contracts;

namespace MuscleCuties.Server.Workout.ActiveSession;

/// <summary>The active-session routes: starting, logging sets, timing and finishing a workout.</summary>
public static class WorkoutActiveSessionEndpointMappings
{
    private const string SessionsRoute = "/api/v1/workouts/sessions";

    /// <summary>Registers the active-session endpoints.</summary>
    public static IEndpointRouteBuilder MapWorkoutActiveSessionEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup(SessionsRoute).RequireAuthorization();

        group.MapGet("/planned/{workoutDayId:int}/history", async (int workoutDayId, ClaimsPrincipal principal,
            [FromServices] WorkoutActiveSessionUseCase useCase, CancellationToken cancellationToken) =>
        {
            if (!ApiApplication.TryGetUserId(principal, out var userId)) return Results.Unauthorized();
            try { return Results.Ok(await useCase.GetPlannedSessionHistoryAsync(userId, workoutDayId, cancellationToken).ConfigureAwait(false)); }
            catch (InvalidOperationException) { return Results.Conflict(); }
        });

        group.MapGet("/planned/{workoutDayId:int}", async (int workoutDayId, ClaimsPrincipal principal,
            [FromServices] WorkoutActiveSessionUseCase useCase, CancellationToken cancellationToken) =>
        {
            if (!ApiApplication.TryGetUserId(principal, out var userId)) return Results.Unauthorized();
            var snapshot = await useCase.GetPlannedSessionAsync(userId, workoutDayId, cancellationToken).ConfigureAwait(false);
            return snapshot is null ? Results.NotFound() : Results.Ok(snapshot);
        });

        group.MapPost("/{sessionId:guid}/timing/resume", async (Guid sessionId, TimingResumeBody body,
            HttpContext context, [FromServices] WorkoutActiveSessionUseCase useCase, CancellationToken cancellationToken) =>
        {
            if (!ApiApplication.TryGetUserId(context.User, out var userId)) return Results.Unauthorized();
            try
            {
                var result = await useCase.ResumeTimingAsync(userId, new ResumeWorkoutTimingCommand(
                    IdempotencyKeyResolver.Resolve(context, body.IdempotencyKey), sessionId), cancellationToken).ConfigureAwait(false);
                return result is null ? Results.NotFound() : Results.Ok(result);
            }
            catch (WorkoutActivityNoLongerSafeException exception)
            { return Results.Conflict(new { code = "WorkoutActivityNoLongerSafe", message = exception.Message }); }
            catch (WorkoutSessionStartBlockedException exception)
            { return Results.Conflict(new { code = exception.Code, message = exception.Message }); }
            catch (PostgresIdempotencyConflictException) { return Results.Conflict(); }
            catch (InvalidOperationException) { return Results.Conflict(); }
            catch (ArgumentException) { return Results.BadRequest(); }
        });

        group.MapPost("/{sessionId:guid}/timing/checkpoint", async (Guid sessionId, TimingCheckpointBody body,
            HttpContext context, [FromServices] WorkoutActiveSessionUseCase useCase, CancellationToken cancellationToken) =>
        {
            if (!ApiApplication.TryGetUserId(context.User, out var userId)) return Results.Unauthorized();
            try
            {
                var result = await useCase.CheckpointTimingAsync(userId, new CheckpointWorkoutTimingCommand(
                    IdempotencyKeyResolver.Resolve(context, body.IdempotencyKey), sessionId, body.IntervalId,
                    body.MeasuredSeconds, body.Pause), cancellationToken).ConfigureAwait(false);
                return result is null ? Results.NotFound() : Results.Ok(result);
            }
            catch (WorkoutActivityNoLongerSafeException exception)
            { return Results.Conflict(new { code = "WorkoutActivityNoLongerSafe", message = exception.Message }); }
            catch (WorkoutTimingIntervalExpiredException exception)
            { return Results.Conflict(new { code = "WorkoutTimingIntervalExpired", message = exception.Message }); }
            catch (WorkoutSessionStartBlockedException exception)
            { return Results.Conflict(new { code = exception.Code, message = exception.Message }); }
            catch (PostgresIdempotencyConflictException) { return Results.Conflict(); }
            catch (InvalidOperationException) { return Results.Conflict(); }
            catch (ArgumentException) { return Results.BadRequest(); }
        });

        group.MapGet("/{sessionId:guid}", async (
            Guid sessionId,
            ClaimsPrincipal principal,
            [FromServices] WorkoutActiveSessionUseCase useCase,
            CancellationToken cancellationToken) =>
        {
            if (!ApiApplication.TryGetUserId(principal, out var userId))
                return Results.Unauthorized();
            var snapshot = await useCase.GetSessionAsync(userId, sessionId, cancellationToken).ConfigureAwait(false);
            return snapshot is null ? Results.NotFound() : Results.Ok(snapshot);
        });

        group.MapPost("/start", StartSession);
        group.MapPost("/ready/start", (StartWorkoutSessionBody body, HttpContext context,
            [FromServices] WorkoutActiveSessionUseCase useCase, CancellationToken cancellationToken) =>
            body.ReadyBinding is null ? Task.FromResult<IResult>(Results.BadRequest()) :
                StartSession(body, context, useCase, cancellationToken));

        static async Task<IResult> StartSession(
            StartWorkoutSessionBody body, HttpContext context,
            [FromServices] WorkoutActiveSessionUseCase useCase, CancellationToken cancellationToken)
        {
            if (!ApiApplication.TryGetUserId(context.User, out var userId))
                return Results.Unauthorized();
            var idempotencyKey = IdempotencyKeyResolver.Resolve(context, body.IdempotencyKey);
            try
            {
                var snapshot = await useCase.StartSessionAsync(
                    userId,
                    new StartWorkoutSessionCommand(
                        idempotencyKey,
                        body.SessionId,
                        body.WorkoutName,
                        body.StartedAtUtc,
                        body.Notes,
                        body.PlannedWorkoutDayId,
                        body.UnplannedActivity, body.ReadyBinding),
                    cancellationToken).ConfigureAwait(false);
                return Results.Ok(snapshot);
            }
            catch (WorkoutRollingSourceUnavailableException)
            {
                return Results.Json(new { code = "PreviewSourceUnavailable" }, statusCode: 503);
            }
            catch (WorkoutHiitHistoryConfirmationRequiredException exception)
            {
                return Results.Conflict(new
                {
                    code = WorkoutHiitHistoryConfirmationRequiredException.ErrorCode,
                    message = exception.Message
                });
            }
            catch (WorkoutActivityNoLongerSafeException exception)
            {
                return Results.Conflict(new { code = "WorkoutActivityNoLongerSafe", message = exception.Message });
            }
            catch (WorkoutSessionStartBlockedException exception)
            {
                return Results.Conflict(new { code = exception.Code, message = exception.Message });
            }
            catch (PostgresIdempotencyConflictException)
            {
                return Results.Conflict();
            }
            catch (InvalidOperationException)
            {
                return Results.Conflict();
            }
            catch (ArgumentException)
            {
                return Results.BadRequest();
            }
        }

        group.MapPut("/{sessionId:guid}/sets", async (
            Guid sessionId,
            UpsertWorkoutSessionSetBody body,
            HttpContext context,
            [FromServices] WorkoutActiveSessionUseCase useCase,
            CancellationToken cancellationToken) =>
        {
            if (!ApiApplication.TryGetUserId(context.User, out var userId))
                return Results.Unauthorized();
            var idempotencyKey = IdempotencyKeyResolver.Resolve(context, body.IdempotencyKey);
            try
            {
                var snapshot = await useCase.UpsertSetAsync(
                    userId,
                    new UpsertWorkoutSessionSetCommand(idempotencyKey, sessionId, body.Set),
                    cancellationToken).ConfigureAwait(false);
                return snapshot is null ? Results.NotFound() : Results.Ok(snapshot);
            }
            catch (WorkoutActivityNoLongerSafeException exception)
            {
                return Results.Conflict(new { code = "WorkoutActivityNoLongerSafe", message = exception.Message });
            }
            catch (PostgresIdempotencyConflictException)
            {
                return Results.Conflict();
            }
            catch (InvalidOperationException)
            {
                return Results.Conflict();
            }
            catch (ArgumentException)
            {
                return Results.BadRequest();
            }
        });

        group.MapPost("/{sessionId:guid}/finish", async (
            Guid sessionId,
            FinishWorkoutSessionBody body,
            HttpContext context,
            [FromServices] WorkoutActiveSessionUseCase useCase,
            CancellationToken cancellationToken) =>
        {
            if (!ApiApplication.TryGetUserId(context.User, out var userId))
                return Results.Unauthorized();
            var idempotencyKey = IdempotencyKeyResolver.Resolve(context, body.IdempotencyKey);
            try
            {
                var snapshot = await useCase.FinishSessionAsync(
                    userId,
                    new FinishWorkoutSessionCommand(
                        idempotencyKey,
                        sessionId,
                        body.CompletedAtUtc,
                        body.TotalDurationSeconds,
                        body.RpeRating,
                        body.Notes,
                        body.FinalSets,
                        body.DistanceKm),
                    cancellationToken).ConfigureAwait(false);
                return snapshot is null ? Results.NotFound() : Results.Ok(snapshot);
            }
            catch (WorkoutActivityNoLongerSafeException exception)
            {
                return Results.Conflict(new { code = "WorkoutActivityNoLongerSafe", message = exception.Message });
            }
            catch (PostgresIdempotencyConflictException)
            {
                return Results.Conflict();
            }
            catch (InvalidOperationException)
            {
                return Results.Conflict();
            }
            catch (ArgumentException)
            {
                return Results.BadRequest();
            }
        });

        group.MapPost("/{sessionId:guid}/cancel", async (
            Guid sessionId,
            CancelWorkoutSessionBody body,
            HttpContext context,
            [FromServices] WorkoutActiveSessionUseCase useCase,
            CancellationToken cancellationToken) =>
        {
            if (!ApiApplication.TryGetUserId(context.User, out var userId))
                return Results.Unauthorized();
            var idempotencyKey = IdempotencyKeyResolver.Resolve(context, body.IdempotencyKey);
            try
            {
                var snapshot = await useCase.CancelSessionAsync(
                    userId,
                    new CancelWorkoutSessionCommand(idempotencyKey, sessionId),
                    cancellationToken).ConfigureAwait(false);
                return snapshot is null ? Results.NotFound() : Results.Ok(snapshot);
            }
            catch (PostgresIdempotencyConflictException)
            {
                return Results.Conflict();
            }
            catch (InvalidOperationException)
            {
                return Results.Conflict();
            }
            catch (ArgumentException)
            {
                return Results.BadRequest();
            }
        });

        return endpoints;
    }


    /// <summary>The body that starts a session, naming the plan it follows and the operation id that makes a retry safe.</summary>
    public sealed record StartWorkoutSessionBody(
        string? IdempotencyKey,
        Guid SessionId,
        string WorkoutName,
        DateTime StartedAtUtc,
        string? Notes = null,
        int? PlannedWorkoutDayId = null,
        WorkoutActivityDto? UnplannedActivity = null,
        ReadySessionBinding? ReadyBinding = null);

    /// <summary>One logged set: its exercise, the reps and weight actually done, and the key that makes a re-send the same set.</summary>
    public sealed record UpsertWorkoutSessionSetBody(
        string? IdempotencyKey,
        ActiveExerciseSetInput Set);

    /// <summary>The body that closes a session, carrying the notes and the operation id.</summary>
    public sealed record FinishWorkoutSessionBody(
        string? IdempotencyKey,
        DateTime CompletedAtUtc,
        int TotalDurationSeconds,
        int? RpeRating = null,
        decimal? DistanceKm = null,
        string? Notes = null,
        IReadOnlyList<ActiveExerciseSetInput>? FinalSets = null);

    /// <summary>The body that abandons a session.</summary>
    public sealed record CancelWorkoutSessionBody(string? IdempotencyKey);
    /// <summary>The body that resumes the session clock.</summary>
    public sealed record TimingResumeBody(string? IdempotencyKey);
    /// <summary>A timing checkpoint: how long the interval has run and the key that keeps a retry from double counting it.</summary>
    public sealed record TimingCheckpointBody(string? IdempotencyKey, Guid IntervalId, int MeasuredSeconds, bool Pause);
}
