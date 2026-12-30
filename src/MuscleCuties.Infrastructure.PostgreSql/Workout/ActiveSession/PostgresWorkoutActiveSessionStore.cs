using System.Text;
using MuscleCuties.Core.Domain.Workout.Planning;
using MuscleCuties.Infrastructure.PostgreSql.Common;
using MuscleCuties.Infrastructure.PostgreSql.Models.Catalog;
using MuscleCuties.Infrastructure.PostgreSql.Workout.Planning;
using MuscleCuties.Infrastructure.PostgreSql.Workout.Session;
using MuscleCuties.UseCases.Features.Workout.ActiveSession;
using MuscleCuties.UseCases.Features.Workout.Contracts;
using MuscleCuties.UseCases.Features.Workout.Planning.Contracts;

namespace MuscleCuties.Infrastructure.PostgreSql.Workout.ActiveSession;

/// <summary>The session in progress: what was prescribed, what has been logged, and the timer state.</summary>
public sealed class PostgresWorkoutActiveSessionStore(
    PostgresDbContext dbContext,
    PostgresIdempotencyExecutor idempotencyExecutor,
    TimeProvider timeProvider) : IWorkoutActiveSessionStore
{
    private const int MaximumPlannedSessionHistoryEntries = 20;
    /// <summary>The planned session's history.</summary>
    public async Task<IReadOnlyList<PlannedWorkoutSessionHistoryEntry>> GetPlannedSessionHistoryAsync(Guid userId,
        int workoutDayId, CancellationToken cancellationToken) =>
        await dbContext.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            await PostgresTenantContext.SetForCurrentTransactionAsync(dbContext, userId, cancellationToken).ConfigureAwait(false);
            var days = await dbContext.WorkoutDays.AsNoTracking().Where(day => day.UserId == userId)
                .Select(day => day.Id).ToListAsync(cancellationToken).ConfigureAwait(false);
            var matches = days.Where(id => PostgresWorkoutPlanAndSessionStore.ToStableWorkoutIntId(id) == workoutDayId).ToArray();
            if (matches.Length > 1) throw new InvalidOperationException("The workout day identifier is ambiguous.");
            if (matches.Length == 0) return (IReadOnlyList<PlannedWorkoutSessionHistoryEntry>)[];
            var dayId = matches[0];
            var result = await dbContext.WorkoutSessionLogs.AsNoTracking().Where(session => session.UserId == userId &&
                    !session.IsDeleted && session.PlannedWorkoutDayId == dayId)
                .OrderByDescending(session => session.StartedAt).ThenByDescending(session => session.Id)
                .Take(MaximumPlannedSessionHistoryEntries)
                .Select(session => new PlannedWorkoutSessionHistoryEntry(session.Id, session.StartedAt, session.CompletedAt))
                .ToListAsync(cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return (IReadOnlyList<PlannedWorkoutSessionHistoryEntry>)result;
        }).ConfigureAwait(false);
    /// <summary>The active session of a planned day.</summary>
    public async Task<ActiveWorkoutSessionSnapshot?> GetPlannedSessionAsync(Guid userId, int workoutDayId, CancellationToken cancellationToken) =>
        await dbContext.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            await PostgresTenantContext.SetForCurrentTransactionAsync(dbContext, userId, cancellationToken).ConfigureAwait(false);
            var sessions = await dbContext.WorkoutSessionLogs.AsNoTracking()
                .Where(row => row.UserId == userId && !row.IsDeleted && row.CompletedAt == null && row.PlannedWorkoutDayId != null)
                .OrderByDescending(row => row.StartedAt).ToListAsync(cancellationToken).ConfigureAwait(false);
            var session = sessions.FirstOrDefault(row => PostgresWorkoutPlanAndSessionStore.ToStableWorkoutIntId(row.PlannedWorkoutDayId!.Value) == workoutDayId);
            var result = session is null ? null : await LoadSessionSnapshotAsync(dbContext, userId, session.Id, cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return result;
        }).ConfigureAwait(false);
    private const string StartCommandPrefix = "workout.session.start:";
    private const string ResumeTimingCommandPrefix = "workout.session.timing.resume:";
    private const string CheckpointTimingCommandPrefix = "workout.session.timing.checkpoint:";
    private const string UpsertSetCommandPrefix = "workout.session.set:";
    private const string FinishCommandPrefix = "workout.session.finish:";

    /// <summary>Resumes the session's paused timing.</summary>
    public Task<ActiveWorkoutSessionSnapshot?> ResumeTimingAsync(Guid userId, ResumeWorkoutTimingCommand command,
        CancellationToken cancellationToken) => UpdateTimingAsync(userId, command.SessionId,
        IdempotencyCommandKey.Build(ResumeTimingCommandPrefix, command.IdempotencyKey),
        PostgresIdempotencyExecutor.ComputeRequestHash(new { command.SessionId }), null, cancellationToken);

    /// <summary>Records progress of the running interval.</summary>
    public Task<ActiveWorkoutSessionSnapshot?> CheckpointTimingAsync(Guid userId, CheckpointWorkoutTimingCommand command,
        CancellationToken cancellationToken) => UpdateTimingAsync(userId, command.SessionId,
        IdempotencyCommandKey.Build(CheckpointTimingCommandPrefix, command.IdempotencyKey),
        PostgresIdempotencyExecutor.ComputeRequestHash(new { command.SessionId, command.IntervalId, command.MeasuredSeconds, command.Pause }),
        command, cancellationToken);

    /// <summary>Applies a timing command once per key.</summary>
    private async Task<ActiveWorkoutSessionSnapshot?> UpdateTimingAsync(Guid userId, Guid sessionId, string commandKey,
        string requestHash, CheckpointWorkoutTimingCommand? checkpoint, CancellationToken cancellationToken)
    {
        var execution = await idempotencyExecutor.ExecuteAsync<ActiveWorkoutSessionSnapshot?>(dbContext, userId,
            commandKey, requestHash, async (context, ct) =>
            {
                await WorkoutSessionAccountLock.AcquireAsync(context, userId, ct).ConfigureAwait(false);
                await LockSessionAsync(context, sessionId, ct).ConfigureAwait(false);
                var session = await context.WorkoutSessionLogs.SingleOrDefaultAsync(row => row.UserId == userId && row.Id == sessionId, ct)
                    .ConfigureAwait(false);
                if (session is null) return null;
                if (session.IsDeleted || session.CompletedAt is not null || session.PlannedWorkoutDayId is null)
                    throw new WorkoutSessionStartBlockedException(WorkoutSessionStartBlockCode.SessionNotActive);
                var now = timeProvider.GetUtcNow().UtcDateTime;
                if ((checkpoint is null || !checkpoint.Pause) &&
                    await context.WorkoutDays.AsNoTracking().AnyAsync(day => day.UserId == userId &&
                        day.Id == session.PlannedWorkoutDayId && day.IsRemovedBySafety, ct).ConfigureAwait(false))
                    throw new WorkoutActivityNoLongerSafeException();
                if (checkpoint is null || !checkpoint.Pause)
                    await RequireRollingSafetyAsync(context, userId, ct).ConfigureAwait(false);
                if (checkpoint is null)
                {
                    // Discard unacknowledged time from any interrupted interval.
                    session.TimingIntervalId = Guid.CreateVersion7();
                    session.TimingIntervalStartedAtUtc = now;
                    session.TimingIntervalLastConfirmedAtUtc = now;
                    session.TimingIntervalConfirmedSeconds = WorkoutActiveTimeRule.NoSeconds;
                }
                else
                {
                    if (session.TimingIntervalId != checkpoint.IntervalId || session.TimingIntervalStartedAtUtc is not { } started ||
                        session.TimingIntervalLastConfirmedAtUtc is not { } lastConfirmed ||
                        !WorkoutActiveTimeRule.IsValidCheckpoint(checkpoint.MeasuredSeconds, session.TimingIntervalConfirmedSeconds, now - started) ||
                        !WorkoutActiveTimeRule.IsFreshCheckpoint(checkpoint.MeasuredSeconds, session.TimingIntervalConfirmedSeconds, now - lastConfirmed))
                        throw new WorkoutTimingIntervalExpiredException();
                    session.ConfirmedActiveSeconds = checked(session.ConfirmedActiveSeconds + checkpoint.MeasuredSeconds - session.TimingIntervalConfirmedSeconds);
                    session.TimingIntervalConfirmedSeconds = checkpoint.MeasuredSeconds;
                    session.TimingIntervalLastConfirmedAtUtc = now;
                    if (checkpoint.Pause)
                    {
                        session.TimingIntervalId = null;
                        session.TimingIntervalStartedAtUtc = null;
                        session.TimingIntervalLastConfirmedAtUtc = null;
                        session.TimingIntervalConfirmedSeconds = WorkoutActiveTimeRule.NoSeconds;
                    }
                }
                session.UpdatedAt = now;
                await context.SaveChangesAsync(ct).ConfigureAwait(false);
                return await LoadSessionSnapshotAsync(context, userId, sessionId, ct).ConfigureAwait(false);
            }, cancellationToken).ConfigureAwait(false);
        return execution.Replayed && execution.Response is not null ? execution.Response with { Replayed = true } : execution.Response;
    }
    private const string CancelCommandPrefix = "workout.session.cancel:";

    /// <summary>Loads the active session.</summary>
    public async Task<ActiveWorkoutSessionSnapshot?> GetSessionAsync(
        Guid userId,
        Guid sessionId,
        CancellationToken cancellationToken) =>
        await dbContext.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            dbContext.ChangeTracker.Clear();
            await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken)
                .ConfigureAwait(false);
            await PostgresTenantContext.SetForCurrentTransactionAsync(dbContext, userId, cancellationToken)
                .ConfigureAwait(false);
            var snapshot = await LoadSessionSnapshotAsync(dbContext, userId, sessionId, cancellationToken)
                .ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return snapshot;
        }).ConfigureAwait(false);

    /// <summary>Reads the canonical receipt target and current plan together, without changing the command journal.</summary>
    public Task<(ActiveWorkoutSessionSnapshot? Current, ReadySessionBinding? Binding, bool Held)> ReadStartReplayAsync(
        Guid userId, Guid sessionId, CancellationToken cancellationToken) =>
        dbContext.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            await PostgresTenantContext.SetForCurrentTransactionAsync(dbContext, userId, cancellationToken).ConfigureAwait(false);
            await WorkoutSessionAccountLock.AcquireAsync(dbContext, userId, cancellationToken).ConfigureAwait(false);
            await LockSessionAsync(dbContext, sessionId, cancellationToken).ConfigureAwait(false);
            var current = await LoadSessionSnapshotAsync(dbContext, userId, sessionId, cancellationToken).ConfigureAwait(false);
            ReadySessionBinding? binding = null;
            var held = false;
            if (current is { IsCompleted: false, IsCanceled: false, CompletedAtUtc: null, OccurrenceId: { } occurrence })
            {
                var authority = await new PostgresRollingPlanSource(dbContext, timeProvider)
                    .LoadInCurrentTransactionAsync(userId, cancellationToken).ConfigureAwait(false);
                if (authority is null) throw new WorkoutRollingSourceUnavailableException();
                if (authority.ActiveSession is { } active && active.SessionId == sessionId &&
                    active.OccurrenceId == occurrence && authority.ActivePlan is { } plan &&
                    authority.Occurrences.Any(o => o.OccurrenceId == occurrence && o.IsStarted && !o.IsCompleted && !o.IsRest))
                    binding = new(plan.PlanId, plan.RevisionId, plan.Version, occurrence, current.PrescriptionStamp);
                held = authority.Restrictions is not { RequiresReview: false, HasUnresolvedPainOrRedFlag: false, IsStale: false } ||
                    authority.Restrictions.BlockedOccurrenceIds?.Contains(occurrence) == true ||
                    await dbContext.WorkoutDays.AsNoTracking().AnyAsync(d => d.UserId == userId && d.Id == occurrence &&
                        d.IsRemovedBySafety, cancellationToken).ConfigureAwait(false);
            }
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return (current, binding, held);
        });

    /// <summary>Starts a planned session.</summary>
    public async Task<ActiveWorkoutSessionSnapshot> StartSessionAsync(
        Guid userId,
        StartWorkoutSessionCommand command,
        CancellationToken cancellationToken)
    {
        var commandKey = IdempotencyCommandKey.Build(StartCommandPrefix, command.IdempotencyKey);
        // Preserve the pre-classification hash shape for in-flight legacy retries.
        if (command.ReadyBinding is { } binding && (binding.PlanId == Guid.Empty ||
            binding.RevisionId == Guid.Empty || binding.Version < 1 || binding.OccurrenceId == Guid.Empty ||
            command.PlannedWorkoutDayId is not > 0 || command.UnplannedActivity is not null ||
            binding.InspectedStamp is { } suppliedStamp && (suppliedStamp.Length != 64 ||
                !suppliedStamp.All(Uri.IsHexDigit))))
            throw new WorkoutSessionStartBlockedException(WorkoutSessionStartBlockCode.PrescriptionChanged);
        var requestHash = command.ReadyBinding is { } readyBinding
            ? readyBinding.InspectedStamp is null
                ? PostgresIdempotencyExecutor.ComputeRequestHash(new
                {
                    command.IdempotencyKey,
                    command.SessionId,
                    command.WorkoutName,
                    command.StartedAtUtc,
                    command.Notes,
                    command.PlannedWorkoutDayId,
                    command.UnplannedActivity,
                    ReadyBinding = new { readyBinding.PlanId, readyBinding.RevisionId, readyBinding.Version, readyBinding.OccurrenceId }
                })
                : PostgresIdempotencyExecutor.ComputeRequestHash(command)
            : command.UnplannedActivity is null
            ? PostgresIdempotencyExecutor.ComputeRequestHash(new
            {
                command.SessionId,
                command.WorkoutName,
                command.StartedAtUtc,
                command.Notes,
                command.PlannedWorkoutDayId
            })
            : PostgresIdempotencyExecutor.ComputeRequestHash(new
            {
                command.SessionId,
                command.WorkoutName,
                command.StartedAtUtc,
                command.Notes,
                command.PlannedWorkoutDayId,
                command.UnplannedActivity
            });

        var execution = await idempotencyExecutor.ExecuteAsync(
            dbContext,
            userId,
            commandKey,
            requestHash,
            async (context, ct) =>
            {
                await WorkoutSessionAccountLock.AcquireAsync(context, userId, ct).ConfigureAwait(false);
                await LockSessionAsync(context, command.SessionId, ct).ConfigureAwait(false);
                var nowUtc = timeProvider.GetUtcNow().UtcDateTime;
                var session = await context.WorkoutSessionLogs.SingleOrDefaultAsync(
                        row => row.UserId == userId && row.Id == command.SessionId,
                        ct)
                    .ConfigureAwait(false);
                if (command.ReadyBinding is { } bound)
                {
                    // Same account lock as rolling-plan changes: validate selection and start atomically.
                    var active = await context.WorkoutPlans.AsNoTracking()
                        .Where(p => p.UserId == userId && p.IsActive)
                        .OrderByDescending(p => p.CreatedAt).Select(p => (Guid?)p.Id).FirstOrDefaultAsync(ct);
                    if (active != bound.PlanId || (session is not null && session.PlannedWorkoutDayId != bound.OccurrenceId))
                        throw new WorkoutSessionStartBlockedException(WorkoutSessionStartBlockCode.PrescriptionChanged);
                    var snapshot = await context.WorkoutPlanSnapshots.AsNoTracking()
                        .Where(s => s.UserId == userId && s.PlanId == bound.PlanId)
                        .OrderByDescending(s => s.CreatedAtUtc).ThenByDescending(s => s.Version).ThenByDescending(s => s.Id)
                        .Select(s => new { s.RevisionId, s.Version }).FirstOrDefaultAsync(ct);
                    var revision = snapshot is null ? await context.WorkoutPlanRevisionsV02.AsNoTracking()
                        .Where(r => r.UserId == userId && r.PlanId == bound.PlanId)
                        .OrderByDescending(r => r.RevisionNumber).Select(r => new { r.Id, r.RevisionNumber })
                        .FirstOrDefaultAsync(ct) : null;
                    if ((snapshot?.RevisionId ?? revision?.Id ?? bound.PlanId) != bound.RevisionId ||
                        (snapshot?.Version ?? Math.Max(1, revision?.RevisionNumber ?? 1)) != bound.Version)
                        throw new WorkoutSessionStartBlockedException(WorkoutSessionStartBlockCode.PrescriptionChanged);
                }
                if (session is not null)
                {
                    if (session.IsDeleted)
                        throw new InvalidOperationException("Cannot restart a canceled workout session.");
                    if (session.PlannedWorkoutDayId is not null)
                        await RequireRollingSafetyAsync(context, userId, ct).ConfigureAwait(false);
                    return (await LoadSessionSnapshotAsync(context, userId, command.SessionId, ct)
                        .ConfigureAwait(false))!;
                }

                WorkoutDayRecord? plannedDay = null;
                if (command.UnplannedActivity is { } unplanned &&
                    (!Enum.IsDefined(unplanned) || unplanned == WorkoutActivityDto.RestDay || command.PlannedWorkoutDayId is not null))
                    throw new InvalidOperationException("The unplanned activity is invalid.");
                // An unplanned HIIT request has no canonical prescription proving eligibility.
                if (command.UnplannedActivity == WorkoutActivityDto.Hiit)
                    throw new WorkoutActivityNoLongerSafeException();
                WorkoutAccountPlanningStateRecord? planningState = null;
                DateOnly? localDate = null;
                string? plannedPrescriptionJson = null;
                if (command.PlannedWorkoutDayId is { } plannedId)
                {
                    var activeDays = await context.WorkoutDays.AsNoTracking().Where(day => day.UserId == userId &&
                        !day.IsRemovedBySafety &&
                        ((!day.IsRemovedByReadiness && !day.IsRemovedByUserAdjustment &&
                          context.WorkoutPlans.Any(plan => plan.UserId == userId && plan.Id == day.WorkoutPlanId && plan.IsActive)) ||
                         context.WorkoutSessionLogs.Any(open => open.UserId == userId && !open.IsDeleted &&
                             open.CompletedAt == null && open.PlannedWorkoutDayId == day.Id)))
                        .ToListAsync(ct).ConfigureAwait(false);
                    var matches = activeDays.Where(day => PostgresWorkoutPlanAndSessionStore.ToStableWorkoutIntId(day.Id) == plannedId).ToArray();
                    if (matches.Length != 1 || matches[0].WorkoutType == nameof(WorkoutType.Rest))
                        throw new WorkoutSessionStartBlockedException(WorkoutSessionStartBlockCode.PlannedWorkoutUnavailable);
                    plannedDay = matches[0];
                    if (command.ReadyBinding is { } selected &&
                        (plannedDay.Id != selected.OccurrenceId || plannedDay.WorkoutPlanId != selected.PlanId))
                        throw new WorkoutSessionStartBlockedException(WorkoutSessionStartBlockCode.PrescriptionChanged);
                    if (await RollingSafetyNeedsReviewAsync(context, userId, ct).ConfigureAwait(false))
                        throw new WorkoutSessionStartBlockedException(WorkoutSessionStartBlockCode.SafetyReviewRequired);
                    // Re-entering a day that already has an unfinished session resumes it, so a retry after
                    // an interruption continues the same workout instead of being refused.
                    var unfinishedForThisDay = await context.WorkoutSessionLogs.AsNoTracking()
                        .Where(row => row.UserId == userId && !row.IsDeleted && row.CompletedAt == null &&
                            row.PlannedWorkoutDayId == plannedDay.Id)
                        .OrderByDescending(row => row.StartedAt).FirstOrDefaultAsync(ct).ConfigureAwait(false);
                    if (unfinishedForThisDay is not null)
                        return (await LoadSessionSnapshotAsync(context, userId, unfinishedForThisDay.Id, ct)
                            .ConfigureAwait(false))!;
                    // A finished planned day is closed: a second session would credit the same day twice.
                    if (await context.WorkoutSessionLogs.AnyAsync(row => row.UserId == userId && !row.IsDeleted &&
                        row.CompletedAt != null && row.PlannedWorkoutDayId == plannedDay.Id, ct).ConfigureAwait(false))
                        throw new WorkoutSessionStartBlockedException(WorkoutSessionStartBlockCode.WorkoutDayAlreadyCompleted);
                    if (await context.WorkoutSessionLogs.AnyAsync(row => row.UserId == userId && !row.IsDeleted &&
                        row.CompletedAt == null && row.PlannedWorkoutDayId != null, ct).ConfigureAwait(false))
                        throw new WorkoutSessionStartBlockedException(WorkoutSessionStartBlockCode.ActiveWorkoutInProgress);
                    planningState = await context.WorkoutAccountPlanningStates.AsNoTracking()
                        .SingleOrDefaultAsync(row => row.UserId == userId, ct).ConfigureAwait(false);
                    // The client offers Start on every day of the active plan, so a planned day is startable
                    // on its own date rather than only when that date is today. Gating on today and on an
                    // established timezone refused legitimate days without a reason the client could show.
                    if (plannedDay.Date is not { } plannedLocalDate)
                        throw new WorkoutSessionStartBlockedException(WorkoutSessionStartBlockCode.PlannedWorkoutUnavailable);
                    localDate = plannedLocalDate;
                    var plannedExercises = await context.WorkoutDayExercises.AsNoTracking()
                        .Where(row => row.UserId == userId && row.WorkoutDayId == plannedDay.Id && !row.IsRemovedByReadiness)
                        .OrderBy(row => row.Id).ToListAsync(ct).ConfigureAwait(false);
                    // Read under the same locks as the start: an injury logged a minute ago already counts.
                    var injured = await InjuredExercises.LoadAsync(context, userId, timeProvider, ct).ConfigureAwait(false);
                    // The activity itself is checked the same way. From here on the day is what she can do today.
                    switch (await injured.ApplyActivityAsync(plannedDay, ct).ConfigureAwait(false))
                    {
                        case PlannedActivityStart.Blocked: throw new WorkoutActivityNoLongerSafeException();
                        case PlannedActivityStart.ConfirmHiitHistory: throw new WorkoutHiitHistoryConfirmationRequiredException();
                    }
                    ReadyPrescription? reviewed = null;
                    if (plannedDay.WorkoutType == nameof(WorkoutType.Strength) &&
                        await RollingEligiblePrescriptionReader.IsRollingAsync(context, userId, plannedDay.WorkoutPlanId, plannedDay.Id, plannedExercises, ct).ConfigureAwait(false))
                    {
                        var rolling = await new PostgresRollingPlanSource(context, timeProvider).LoadInCurrentTransactionAsync(userId, ct).ConfigureAwait(false);
                        if (rolling is null) throw new WorkoutRollingSourceUnavailableException();
                        var reader = await RollingEligiblePrescriptionReader.LoadAsync(context, userId, timeProvider, ct).ConfigureAwait(false);
                        var selection = reader.Select(plannedLocalDate, rolling.Strategy.SessionMinutes,
                            (WorkoutActivityType)(plannedDay.ActivityTypeId ?? (int)WorkoutActivityType.GeneralStrength), ct, plannedExercises,
                            chosenDate: rolling.Occurrences.Any(o => o.OccurrenceId == plannedDay.Id && o.AdjustmentId.HasValue));
                        if (selection.Outcome is ReadyWorkoutOutcome.SearchFailure or ReadyWorkoutOutcome.ServiceUnavailable)
                            throw new WorkoutRollingSourceUnavailableException();
                        if (selection.Outcome is ReadyWorkoutOutcome.HardStop or ReadyWorkoutOutcome.StaleSafety or ReadyWorkoutOutcome.UnknownSafety)
                            throw new WorkoutSessionStartBlockedException(WorkoutSessionStartBlockCode.SafetyReviewRequired);
                        reviewed = selection.Prescription;
                        // Settings changed since the plan was saved (fewer minutes, another style) never refuse the day:
                        // when it no longer fits them, it starts as stored. The last step still takes out what an
                        // injury affects and what her equipment and exclusions rule out.
                        if (reviewed is not null && !await RollingEligiblePrescriptionReader.StoredDoseMatchesAsync(context, userId,
                            plannedDay.WorkoutPlanId, plannedDay.Id, reviewed, ct).ConfigureAwait(false))
                            reviewed = null;
                    }
                    var plannedPrescription = new PlannedPrescriptionSnapshot(plannedDay.Id, plannedDay.Name,
                        plannedDay.WorkoutType, plannedDay.ActivityTypeId, plannedDay.PlannedMainDurationMinutes,
                        reviewed is null ? plannedExercises.Select(PlannedExerciseSnapshot.FromRecord).ToArray() :
                            RollingEligiblePrescriptionReader.Freeze(reviewed, plannedExercises))
                    {
                        ActivityPrescriptionJson = plannedDay.PlannedActivityPrescriptionJson,
                        GenerationV2 = await AcceptedGenerationPlanV2.LoadSessionAsync(context, userId, plannedDay, ct)
                            .ConfigureAwait(false)
                    };
                    // Readiness reconciliation is best effort. An open preview, an unfinished session or a
                    // missing timezone leaves it without work; training must continue on the day's own
                    // prescription in that case instead of failing the start.
                    await PostgresCycleReadinessReconciler.ReconcileAsync(context, userId, timeProvider.GetUtcNow(), ct).ConfigureAwait(false);
                    var occurrence = await context.WorkoutCycleReadinessOccurrences.AsNoTracking()
                        .SingleOrDefaultAsync(row => row.UserId == userId && row.WorkoutDayId == plannedDay.Id && row.LocalDate == localDate, ct)
                        .ConfigureAwait(false);
                    var adjusted = PlannedPrescriptionSnapshot.Deserialize(occurrence?.PrescriptionJson);
                    // A stored occurrence can lag the plan whenever reconciliation could not run (an open
                    // preview or an unfinished session elsewhere). The plan's current prescription is what
                    // the preview showed the owner, so a stale adjustment is dropped instead of turning the
                    // day into a refusal that has no action behind it.
                    if (adjusted is not null &&
                        PostgresCycleReadinessReconciler.MatchesBaseline(plannedPrescription, adjusted) &&
                        // A hold stored by an earlier rule (a symptom, pain without an area) no longer stops the day.
                        adjusted.DoseAdjustmentReasonCode != CycleReadinessPrescriptionRule.SafetyReviewRequired)
                        plannedPrescription = adjusted with { GenerationV2 = plannedPrescription.GenerationV2 };
                    // A day without exercises (climbing, a light day) has no occurrence prescription to project.
                    if (plannedDay.WorkoutType == nameof(WorkoutType.Strength) && plannedExercises.Count > 0)
                    {
                        // The account lock stays held through reconciliation, projection and both frozen writes.
                        var revisionId = await CurrentRevisionIdAsync(context, userId, plannedDay.WorkoutPlanId, ct)
                            .ConfigureAwait(false);
                        var occurrenceModel = await new OccurrencePrescriptionReader(context, timeProvider)
                            .ReadInCurrentTransactionAsync(userId,
                                new OccurrencePrescriptionReadRequest(plannedDay.Id, plannedDay.WorkoutPlanId, revisionId), ct)
                            .ConfigureAwait(false);
                        if (occurrenceModel is null)
                            throw new WorkoutSessionStartBlockedException(WorkoutSessionStartBlockCode.PrescriptionChanged);
                        var projection = OccurrencePrescriptionRule.Project(occurrenceModel.Baseline, occurrenceModel.Facts,
                            occurrenceModel.ActiveEdit);
                        if (projection.Status != OccurrenceProjectionStatus.Available || projection.EffectiveStamp is null)
                            throw new WorkoutSessionStartBlockedException(projection.Status == OccurrenceProjectionStatus.Unsafe
                                ? WorkoutSessionStartBlockCode.SafetyReviewRequired
                                : WorkoutSessionStartBlockCode.PrescriptionChanged);
                        // An active edit needs the inspected effective stamp; any other supplied stamp must match too.
                        var suppliedStamp = command.ReadyBinding?.InspectedStamp;
                        if ((projection.ActiveAdjustmentId is not null && string.IsNullOrWhiteSpace(suppliedStamp)) ||
                            (suppliedStamp is not null &&
                             !string.Equals(suppliedStamp, projection.EffectiveStamp, StringComparison.Ordinal)))
                            throw new WorkoutSessionStartBlockedException(WorkoutSessionStartBlockCode.PrescriptionChanged);
                        var effectiveIds = projection.Effective.Select(slot => slot.ExerciseId).Where(id => id > 0)
                            .Distinct().ToArray();
                        IReadOnlyList<WorkoutExerciseDefinition> effectiveDefinitions = effectiveIds.Length == 0
                            ? []
                            : await context.WorkoutExerciseDefinitions.AsNoTracking()
                                .Where(definition => effectiveIds.Contains(definition.Id)).ToListAsync(ct)
                                .ConfigureAwait(false);
                        var exerciseNames = effectiveDefinitions.ToDictionary(definition => definition.Id,
                            definition => definition.Name);
                        var activeEdit = occurrenceModel.ActiveEdit is { IsUndone: false } edit ? edit : null;
                        var (applied, frozen) = OccurrencePrescriptionFreeze.Apply(plannedPrescription,
                            occurrenceModel.Baseline, projection, plannedExercises, exerciseNames,
                            activeEdit?.AdjustmentId, activeEdit?.Version);
                        if (!applied)
                            throw new WorkoutSessionStartBlockedException(WorkoutSessionStartBlockCode.PrescriptionChanged);
                        plannedPrescription = frozen;
                    }
                    else
                    {
                        plannedPrescription = plannedPrescription with
                        {
                            GenerationV2 = AcceptedGenerationPlanV2.ApplyOccurrenceDose(
                                plannedPrescription.GenerationV2, plannedPrescription.Exercises)
                        };
                    }
                    // Last, over the final exercises: nothing that loads an injured area is ever frozen into a session.
                    plannedPrescription = injured.Freeze(plannedPrescription, plannedExercises, reviewed is null
                        ? new Dictionary<Guid, ReadyMovement>()
                        : RollingEligiblePrescriptionReader.Swaps(reviewed, plannedExercises));
                    plannedPrescriptionJson = plannedPrescription.Serialize();
                }

                session = new WorkoutSessionLogRecord
                {
                    Id = command.SessionId,
                    UserId = userId,
                    WorkoutName = plannedDay?.Name ?? command.WorkoutName,
                    PlannedWorkoutDayId = plannedDay?.Id,
                    UnplannedActivityType = command.UnplannedActivity is { } activity ? (int)activity : null,
                    PlannedTimeZoneId = plannedDay is null ? null : planningState?.TimeZoneId,
                    PlannedTimeZoneVersion = plannedDay is null ? null : planningState?.TimeZoneVersion,
                    PlannedLocalDate = localDate,
                    PlannedPrescriptionSnapshotJson = plannedPrescriptionJson,
                    StartedAt = plannedDay is null ? DateTime.SpecifyKind(command.StartedAtUtc, DateTimeKind.Utc) : nowUtc,
                    Notes = command.Notes,
                    CreatedAt = nowUtc,
                    UpdatedAt = nowUtc
                };
                context.WorkoutSessionLogs.Add(session);
                try
                {
                    await context.SaveChangesAsync(ct).ConfigureAwait(false);
                }
                catch (DbUpdateException exception) when (IsUniqueViolation(exception))
                {
                    throw new InvalidOperationException("The workout session ID conflicts with another record.");
                }

                return (await LoadSessionSnapshotAsync(context, userId, command.SessionId, ct)
                    .ConfigureAwait(false))!;
            },
            cancellationToken).ConfigureAwait(false);

        return execution.Replayed
            ? execution.Response with { Replayed = true }
            : execution.Response;
    }

    /// <summary>Creates or updates one set.</summary>
    public async Task<ActiveWorkoutSessionSnapshot?> UpsertSetAsync(
        Guid userId,
        UpsertWorkoutSessionSetCommand command,
        CancellationToken cancellationToken)
    {
        var commandKey = IdempotencyCommandKey.Build(UpsertSetCommandPrefix, command.IdempotencyKey);
        var requestHash = PostgresIdempotencyExecutor.ComputeRequestHash(new
        {
            command.SessionId,
            command.Set
        });

        var execution = await idempotencyExecutor.ExecuteAsync<ActiveWorkoutSessionSnapshot?>(
            dbContext,
            userId,
            commandKey,
            requestHash,
            async (context, ct) =>
            {
                await WorkoutSessionAccountLock.AcquireAsync(context, userId, ct).ConfigureAwait(false);
                await LockSessionAsync(context, command.SessionId, ct).ConfigureAwait(false);
                var session = await context.WorkoutSessionLogs.SingleOrDefaultAsync(
                        row => row.UserId == userId && row.Id == command.SessionId,
                        ct)
                    .ConfigureAwait(false);
                if (session is null)
                    return null;
                if (session.IsDeleted || session.CompletedAt is not null)
                    throw new InvalidOperationException("Cannot modify sets on a completed or canceled workout session.");
                await RequireSafeSessionAsync(context, userId, session, ct).ConfigureAwait(false);

                var nowUtc = timeProvider.GetUtcNow().UtcDateTime;
                await ApplySetUpsertAsync(context, userId, session.Id, command.Set, nowUtc, ct).ConfigureAwait(false);
                await context.SaveChangesAsync(ct).ConfigureAwait(false);
                await RecalculateSessionVolumeAsync(context, userId, session, nowUtc, ct).ConfigureAwait(false);
                await context.SaveChangesAsync(ct).ConfigureAwait(false);

                return await LoadSessionSnapshotAsync(context, userId, command.SessionId, ct).ConfigureAwait(false);
            },
            cancellationToken).ConfigureAwait(false);

        return execution.Replayed && execution.Response is not null
            ? execution.Response with { Replayed = true }
            : execution.Response;
    }

    /// <summary>Finishes the session and stores its totals.</summary>
    public async Task<ActiveWorkoutSessionSnapshot?> FinishSessionAsync(
        Guid userId,
        FinishWorkoutSessionCommand command,
        CancellationToken cancellationToken)
    {
        var commandKey = IdempotencyCommandKey.Build(FinishCommandPrefix, command.IdempotencyKey);
        var requestHash = PostgresIdempotencyExecutor.ComputeRequestHash(new
        {
            command.SessionId,
            command.CompletedAtUtc,
            command.TotalDurationSeconds,
            command.RpeRating,
            command.DistanceKm,
            command.Notes,
            FinalSets = command.FinalSets ?? []
        });

        var execution = await idempotencyExecutor.ExecuteAsync<ActiveWorkoutSessionSnapshot?>(
            dbContext,
            userId,
            commandKey,
            requestHash,
            async (context, ct) =>
            {
                await WorkoutSessionAccountLock.AcquireAsync(context, userId, ct).ConfigureAwait(false);
                await LockSessionAsync(context, command.SessionId, ct).ConfigureAwait(false);
                var session = await context.WorkoutSessionLogs.SingleOrDefaultAsync(
                        row => row.UserId == userId && row.Id == command.SessionId,
                        ct)
                    .ConfigureAwait(false);
                if (session is null)
                    return null;
                if (session.IsDeleted)
                    throw new InvalidOperationException("Cannot finish a canceled workout session.");
                if (session.CompletedAt is not null)
                    return await LoadSessionSnapshotAsync(context, userId, command.SessionId, ct).ConfigureAwait(false);
                await RequireSafeSessionAsync(context, userId, session, ct).ConfigureAwait(false);

                var nowUtc = timeProvider.GetUtcNow().UtcDateTime;
                if (session.PlannedWorkoutDayId is { } plannedDayId)
                {
                    var plannedDay = await context.WorkoutDays.AsNoTracking().SingleOrDefaultAsync(
                        row => row.UserId == userId && row.Id == plannedDayId, ct).ConfigureAwait(false)
                        ?? throw new InvalidOperationException("The planned workout is unavailable.");
                    var prescription = PlannedPrescriptionSnapshot.Deserialize(session.PlannedPrescriptionSnapshotJson);
                    if (session.PlannedPrescriptionSnapshotJson is not null &&
                        (prescription is null || prescription.DayId != plannedDayId || prescription.Exercises is null))
                        throw new InvalidOperationException("The active workout prescription is unavailable.");
                    var hasExercises = prescription is not null ? prescription.Exercises.Count > 0 :
                        await context.WorkoutDayExercises.AnyAsync(row => row.UserId == userId &&
                            row.WorkoutDayId == plannedDayId, ct).ConfigureAwait(false);
                    if (session.TimingIntervalId is not null)
                    {
                        // A finish closes any interval that is still open: the time already confirmed
                        // stays banked and the unconfirmed tail since the last checkpoint is dropped.
                        // Without this a session reopened after a relaunch could never be finished.
                        session.TimingIntervalId = null;
                        session.TimingIntervalStartedAtUtc = null;
                        session.TimingIntervalLastConfirmedAtUtc = null;
                        session.TimingIntervalConfirmedSeconds = WorkoutActiveTimeRule.NoSeconds;
                    }
                    if (session.ConfirmedActiveSeconds <= 0 ||
                        command.TotalDurationSeconds != session.ConfirmedActiveSeconds)
                        throw new InvalidOperationException("Complete the activity before finishing the session.");
                    var sessionWorkoutType = prescription?.WorkoutType ?? plannedDay.WorkoutType;
                    if (!hasExercises && sessionWorkoutType != nameof(WorkoutType.Rest))
                        await PostgresWorkoutProgressStore.CreditPlannedSessionAsync(context, userId, session, nowUtc, ct).ConfigureAwait(false);
                    if (hasExercises)
                    {
                        // The session summary allows scheduled exercises to be skipped, so the logged
                        // exercises can be below 100%. Require a real saved log, not a perfect one.
                        var log = await context.WorkoutLogs.AsNoTracking().Where(row => row.UserId == userId &&
                                row.WorkoutDayId == plannedDayId && row.PlannedSessionId == session.Id &&
                                row.CompletionPercent > 0 &&
                                row.CreatedAt >= session.StartedAt)
                            .OrderByDescending(row => row.CreatedAt).FirstOrDefaultAsync(ct).ConfigureAwait(false);
                        if (log is null) throw new InvalidOperationException("Complete the planned exercises before finishing the session.");
                        if (plannedDay.WorkoutType != nameof(WorkoutType.Rest))
                            await PostgresWorkoutProgressStore.CreditPlannedSessionAsync(context, userId, session, nowUtc, ct).ConfigureAwait(false);
                    }
                }
                foreach (var set in command.FinalSets ?? [])
                    await ApplySetUpsertAsync(context, userId, session.Id, set, nowUtc, ct).ConfigureAwait(false);

                if (session.PlannedWorkoutDayId is null && session.UnplannedActivityType is not null)
                {
                    if (command.TotalDurationSeconds <= 0)
                        throw new InvalidOperationException("Complete the activity before finishing the session.");
                    var calendar = await context.WorkoutAccountPlanningStates.AsNoTracking()
                        .SingleOrDefaultAsync(row => row.UserId == userId, ct).ConfigureAwait(false);
                    if (calendar?.TimeZoneId is not { } timeZoneId)
                        throw new InvalidOperationException("Establish the account timezone before finishing a workout.");
                    var zone = TimeZoneInfo.FindSystemTimeZoneById(timeZoneId);
                    session.UnplannedCompletionLocalDate = WorkoutAccountCalendarRule.LocalDate(new DateTimeOffset(nowUtc, TimeSpan.Zero), zone);
                    session.UnplannedCompletionTimeZoneId = timeZoneId;
                    session.UnplannedCompletionTimeZoneVersion = calendar.TimeZoneVersion;
                }

                // A planned completion is credited using the accepted server instant. Keep its
                // archive timestamp on that same instant rather than trusting the device clock.
                session.CompletedAt = session.PlannedWorkoutDayId is not null || session.UnplannedActivityType is not null
                    ? nowUtc : DateTime.SpecifyKind(command.CompletedAtUtc, DateTimeKind.Utc);
                session.TotalDurationSeconds = command.TotalDurationSeconds;
                session.RpeRating = command.RpeRating;
                session.DistanceKm = command.DistanceKm;
                if (command.Notes is not null)
                    session.Notes = command.Notes;

                await context.SaveChangesAsync(ct).ConfigureAwait(false);
                await RecalculateSessionVolumeAsync(context, userId, session, nowUtc, ct).ConfigureAwait(false);
                await context.SaveChangesAsync(ct).ConfigureAwait(false);

                var committed = await LoadSessionSnapshotAsync(context, userId, command.SessionId, ct).ConfigureAwait(false);
                return committed is null ? null : committed with { FinishReceipt = true };
            },
            cancellationToken).ConfigureAwait(false);

        return execution.Replayed && execution.Response is not null
            ? execution.Response with { Replayed = true }
            : execution.Response;
    }

    /// <summary>Cancels the session.</summary>
    public async Task<ActiveWorkoutSessionSnapshot?> CancelSessionAsync(
        Guid userId,
        CancelWorkoutSessionCommand command,
        CancellationToken cancellationToken)
    {
        var commandKey = IdempotencyCommandKey.Build(CancelCommandPrefix, command.IdempotencyKey);
        var requestHash = PostgresIdempotencyExecutor.ComputeRequestHash(new { command.SessionId });

        var execution = await idempotencyExecutor.ExecuteAsync<ActiveWorkoutSessionSnapshot?>(
            dbContext,
            userId,
            commandKey,
            requestHash,
            async (context, ct) =>
            {
                await WorkoutSessionAccountLock.AcquireAsync(context, userId, ct).ConfigureAwait(false);
                await LockSessionAsync(context, command.SessionId, ct).ConfigureAwait(false);
                var session = await context.WorkoutSessionLogs.SingleOrDefaultAsync(
                        row => row.UserId == userId && row.Id == command.SessionId,
                        ct)
                    .ConfigureAwait(false);
                if (session is null)
                    return null;
                if (session.IsDeleted)
                    return await LoadSessionSnapshotAsync(context, userId, command.SessionId, ct).ConfigureAwait(false);
                if (session.CompletedAt is not null)
                    throw new InvalidOperationException("Cannot cancel an already completed workout session.");

                var nowUtc = timeProvider.GetUtcNow().UtcDateTime;
                session.IsDeleted = true;
                session.DeletedAt = nowUtc;
                session.UpdatedAt = nowUtc;

                // Abandoning the session removes it from active work but keeps its logged sets.
                await context.SaveChangesAsync(ct).ConfigureAwait(false);
                return await LoadSessionSnapshotAsync(context, userId, command.SessionId, ct).ConfigureAwait(false);
            },
            cancellationToken).ConfigureAwait(false);

        return execution.Replayed && execution.Response is not null
            ? execution.Response with { Replayed = true }
            : execution.Response;
    }

    /// <summary>Refuses a rolling-plan session while safety evidence needs review or is stale.</summary>
    private async Task RequireRollingSafetyAsync(PostgresDbContext context, Guid userId, CancellationToken cancellationToken)
    {
        // An open workout has logged sets, so the in-progress "abandon it" message applies here.
        if (await RollingSafetyNeedsReviewAsync(context, userId, cancellationToken).ConfigureAwait(false))
            throw new WorkoutActivityNoLongerSafeException();
    }

    /// <summary>
    /// True while rolling-plan safety evidence needs review, unresolved pain or a red flag, or is stale. A new start
    /// that is refused for this has nothing in progress, so it reports the coded safety review reason instead.
    /// </summary>
    private async Task<bool> RollingSafetyNeedsReviewAsync(PostgresDbContext context, Guid userId, CancellationToken cancellationToken)
    {
        var snapshot = await new PostgresRollingPlanSource(context, timeProvider)
            .LoadInCurrentTransactionAsync(userId, cancellationToken).ConfigureAwait(false);
        return snapshot?.Restrictions is { } restrictions &&
            (restrictions.RequiresReview || restrictions.HasUnresolvedPainOrRedFlag || restrictions.IsStale);
    }

    /// <summary>Refuses the write when the activity is no longer safe.</summary>
    private static async Task RequireSafeSessionAsync(PostgresDbContext context, Guid userId,
        WorkoutSessionLogRecord session, CancellationToken cancellationToken)
    {
        if (session.PlannedWorkoutDayId is { } dayId && await context.WorkoutDays.AsNoTracking()
            .AnyAsync(day => day.UserId == userId && day.Id == dayId && day.IsRemovedBySafety, cancellationToken)
            .ConfigureAwait(false))
            throw new WorkoutActivityNoLongerSafeException();
    }

    /// <summary>Writes one set's values onto the session's exercise.</summary>
    private static async Task ApplySetUpsertAsync(
        PostgresDbContext context,
        Guid userId,
        Guid sessionId,
        ActiveExerciseSetInput input,
        DateTime nowUtc,
        CancellationToken cancellationToken)
    {
        var row = await context.ExerciseSetLogs.SingleOrDefaultAsync(
                existing => existing.UserId == userId && existing.Id == input.SetId,
                cancellationToken)
            .ConfigureAwait(false);
        if (row is not null && row.WorkoutSessionLogId != sessionId)
            throw new InvalidOperationException("The exercise set ID belongs to a different workout session.");

        row ??= new ExerciseSetLogRecord
        {
            Id = input.SetId,
            UserId = userId,
            WorkoutSessionLogId = sessionId,
            CreatedAt = nowUtc
        };
        row.ExerciseId = input.ExerciseId;
        row.ExerciseName = input.ExerciseName;
        row.SetNumber = input.SetNumber;
        row.WeightKg = input.WeightKg;
        row.RepsCompleted = input.RepsCompleted;
        row.Rpe = input.Rpe;
        row.IsWarmup = input.IsWarmup;
        row.LeftSideReps = input.LeftSideReps;
        row.RightSideReps = input.RightSideReps;
        row.IsObserved = true;
        row.RestTimeSeconds = input.RestTimeSeconds;
        row.IsDeleted = false;
        row.DeletedAt = null;
        row.UpdatedAt = nowUtc;

        if (context.Entry(row).State == EntityState.Detached)
            context.ExerciseSetLogs.Add(row);

        try
        {
            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateException exception) when (IsUniqueViolation(exception))
        {
            throw new InvalidOperationException("The exercise set ID conflicts with another record.");
        }
    }

    /// <summary>Recalculates the session's volume from its sets.</summary>
    private static async Task RecalculateSessionVolumeAsync(
        PostgresDbContext context,
        Guid userId,
        WorkoutSessionLogRecord session,
        DateTime nowUtc,
        CancellationToken cancellationToken)
    {
        var activeWorkingSets = await context.ExerciseSetLogs.AsNoTracking()
            .Where(row => row.UserId == userId &&
                          row.WorkoutSessionLogId == session.Id &&
                          !row.IsDeleted &&
                          !row.IsWarmup)
            .Select(row => new { row.WeightKg, row.RepsCompleted })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        session.TotalVolumeKg = activeWorkingSets.Sum(set => set.WeightKg * set.RepsCompleted);
        session.UpdatedAt = nowUtc;
    }

    /// <summary>Loads the session snapshot the response returns.</summary>
    private static async Task<ActiveWorkoutSessionSnapshot?> LoadSessionSnapshotAsync(
        PostgresDbContext context,
        Guid userId,
        Guid sessionId,
        CancellationToken cancellationToken)
    {
        var session = await context.WorkoutSessionLogs.AsNoTracking()
            .SingleOrDefaultAsync(row => row.UserId == userId && row.Id == sessionId, cancellationToken)
            .ConfigureAwait(false);
        if (session is null)
            return null;

        var sets = await context.ExerciseSetLogs.AsNoTracking()
            .Where(row => row.UserId == userId && row.WorkoutSessionLogId == sessionId && !row.IsDeleted)
            .OrderBy(row => row.SetNumber)
            .ThenBy(row => row.CreatedAt)
            .ThenBy(row => row.Id)
            .Select(row => new ActiveExerciseSetSnapshot(
                row.Id,
                row.ExerciseId,
                row.ExerciseName,
                row.SetNumber,
                row.WeightKg,
                row.RepsCompleted,
                row.Rpe,
                row.IsWarmup,
                row.RestTimeSeconds,
                DateTime.SpecifyKind(row.UpdatedAt, DateTimeKind.Utc),
                row.LeftSideReps,
                row.RightSideReps))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        return new ActiveWorkoutSessionSnapshot(
            session.Id,
            session.WorkoutName,
            DateTime.SpecifyKind(session.StartedAt, DateTimeKind.Utc),
            session.CompletedAt is { } completed ? DateTime.SpecifyKind(completed, DateTimeKind.Utc) : null,
            session.TotalDurationSeconds,
            session.TotalVolumeKg,
            session.Notes,
            session.RpeRating,
            session.CompletedAt is not null && !session.IsDeleted,
            session.IsDeleted,
            sets,
            PlannedWorkoutDayId: session.PlannedWorkoutDayId is { } dayId
                ? PostgresWorkoutPlanAndSessionStore.ToStableWorkoutIntId(dayId) : null)
        {
            OccurrenceId = session.PlannedWorkoutDayId,
            ConfirmedActiveSeconds = session.ConfirmedActiveSeconds,
            TimingIntervalId = session.TimingIntervalId,
            TimingIntervalConfirmedSeconds = session.TimingIntervalConfirmedSeconds,
            DistanceKm = session.DistanceKm,
            PrescriptionStamp = PlannedPrescriptionSnapshot.Deserialize(session.PlannedPrescriptionSnapshotJson)?.OccurrenceStamp
        };
    }

    /// <summary>The current plan revision identity, matching the read-only occurrence projection.</summary>
    private static async Task<Guid> CurrentRevisionIdAsync(PostgresDbContext context, Guid userId, Guid planId,
        CancellationToken cancellationToken) =>
        await context.WorkoutPlanSnapshots.AsNoTracking()
            .Where(row => row.UserId == userId && row.PlanId == planId)
            .OrderByDescending(row => row.CreatedAtUtc).ThenByDescending(row => row.Id)
            .Select(row => (Guid?)row.RevisionId).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false) ??
        await context.WorkoutPlanRevisionsV02.AsNoTracking()
            .Where(row => row.UserId == userId && row.PlanId == planId)
            .OrderByDescending(row => row.RevisionNumber)
            .Select(row => (Guid?)row.Id).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false) ??
        planId;

    /// <summary>Takes the session row lock.</summary>
    private static Task<int> LockSessionAsync(
        PostgresDbContext context,
        Guid sessionId,
        CancellationToken cancellationToken) =>
        context.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(hashtextextended({sessionId.ToString("D")}, 0))",
            cancellationToken);

    /// <summary>True when the write failed on a unique constraint.</summary>
    private static bool IsUniqueViolation(DbUpdateException exception) =>
        exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation };
}
