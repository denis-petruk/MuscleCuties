using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using MuscleCuties.Core.Domain.Workout.Planning;
using MuscleCuties.Core.Models.Enums.Workout;
using MuscleCuties.Infrastructure.PostgreSql.Models.App;
using MuscleCuties.Infrastructure.PostgreSql.Workout.ActiveSession;
using MuscleCuties.UseCases.Features.Workout.Planning;
using MuscleCuties.UseCases.Features.Workout.Planning.Contracts;

namespace MuscleCuties.Infrastructure.PostgreSql.Workout.Planning;

/// <summary>Persists rolling resolutions atomically under the account lock with idempotent command replay.</summary>
public sealed class PostgresRollingPlanStore(PostgresDbContext dbContext, TimeProvider? clock = null,
    OccurrenceAdjustmentWriteMode? occurrenceAdjustmentWrites = null)
    : IRollingPlanStore
{
    private const string StrengthType = "Strength";
    private const string RestType = "Rest";
    private static readonly JsonSerializerOptions WebJson = CreateWebJson();

    private static JsonSerializerOptions CreateWebJson()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        options.Converters.Add(new PostgresRollingPlanSource.DayOfWeekSetConverter());
        return options;
    }

    public Task<RollingPlanStoreSnapshot?> LoadAsync(Guid accountId, CancellationToken cancellationToken) =>
        new PostgresRollingPlanSource(dbContext, clock).LoadAsync(accountId, cancellationToken);

    /// <summary>
    /// Lifts the review hold an injury left on a rolling plan: every injury cleared, no check-in pain today, and
    /// every upcoming session passes the current rules. Anything else leaves the account untouched.
    /// </summary>
    public Task LiftClearedInjuryHoldAsync(Guid accountId, CancellationToken cancellationToken) =>
        dbContext.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            dbContext.ChangeTracker.Clear();
            await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken)
                .ConfigureAwait(false);
            await PostgresTenantContext.SetForCurrentTransactionAsync(dbContext, accountId, cancellationToken)
                .ConfigureAwait(false);
            await WorkoutSessionAccountLock.AcquireAsync(dbContext, accountId, cancellationToken).ConfigureAwait(false);
            var state = await dbContext.WorkoutAccountPlanningStates
                .SingleOrDefaultAsync(row => row.UserId == accountId, cancellationToken).ConfigureAwait(false);
            if (state is not { SafetyRegenerationPending: true }) return;
            var snapshot = await new PostgresRollingPlanSource(dbContext, clock)
                .LoadInCurrentTransactionAsync(accountId, cancellationToken).ConfigureAwait(false);
            if (snapshot?.ActivePlan is not { } plan || snapshot.ActiveSession is not null) return;
            // Only a rolling plan; an accepted plan keeps its own regeneration path.
            if (await dbContext.WorkoutPlanRevisionsV02.AnyAsync(row => row.UserId == accountId && row.PlanId == plan.PlanId,
                    cancellationToken).ConfigureAwait(false)) return;
            var today = snapshot.LocalDate;
            var injuries = await dbContext.WorkoutInjuryLogs.AsNoTracking().Where(row => row.UserId == accountId)
                .ToListAsync(cancellationToken).ConfigureAwait(false);
            if (injuries.Any(row => !string.Equals(row.Status, "Cleared", StringComparison.OrdinalIgnoreCase) ||
                    row.ClearedDate is null || row.ClearedDate > today)) return;
            // The flag has other writers; without any injury on record this hold is not an injury hold.
            if (injuries.Count == 0 && !await dbContext.WorkoutInjuryEpisodes.AnyAsync(row => row.UserId == accountId,
                    cancellationToken).ConfigureAwait(false)) return;
            if (await dbContext.DailyReadinessLogs.AnyAsync(row => row.UserId == accountId && row.Date == today &&
                    row.Pain > 0, cancellationToken).ConfigureAwait(false)) return;
            // A session missed during the injury is carried to a new date later, so its mark is released too.
            var missed = snapshot.Occurrences.Where(o => !o.IsStarted && !o.IsCompleted && !o.IsRest && o.LocalDate < today)
                .Select(o => o.OccurrenceId).ToArray();
            var days = await dbContext.WorkoutDays
                .Where(row => row.UserId == accountId && row.WorkoutPlanId == plan.PlanId && (row.Date >= today ||
                    missed.Contains(row.Id) && row.SafetyInjuryId != null && row.SafetyActivityTypeId == null))
                .ToListAsync(cancellationToken).ConfigureAwait(false);
            // A day removed for any other safety reason keeps the whole hold.
            if (days.Any(day => day.IsRemovedBySafety && (day.SafetyInjuryId is null || day.SafetyActivityTypeId is not null)))
                return;

            var input = RollingPlanInputFactory.FromSnapshot(accountId, snapshot.TimeZoneId, snapshot);
            var decision = WorkoutRollingPlanRule.Evaluate(input with
                { Restrictions = input.Restrictions with { RequiresReview = false } });
            if (decision.Outcome is RollingPlanOutcome.Unsolved or RollingPlanOutcome.ServiceUnavailable ||
                !Enum.TryParse<WorkoutActivityType>(input.Strategy.StrengthStyle, true, out var style) ||
                !StrengthStyleSelectionRule.IsStrengthStyle(style)) return;
            var reader = await RollingEligiblePrescriptionReader.LoadAsync(dbContext, accountId, clock, cancellationToken)
                .ConfigureAwait(false);
            var checkedSessions = 0;
            // Upcoming sessions are checked on their own date, released missed ones on the date they move to.
            var marked = days.Where(day => day.SafetyInjuryId is not null).Select(day => day.Id).ToHashSet();
            foreach (var occurrence in snapshot.Occurrences.Where(o => !o.IsStarted && !o.IsCompleted && !o.IsRest))
            {
                var date = occurrence.LocalDate;
                if (date < today)
                {
                    var carried = marked.Contains(occurrence.OccurrenceId) ? decision.Occurrences.FirstOrDefault(item =>
                        item.OccurrenceId == occurrence.OccurrenceId && item.LocalDate >= today) : null;
                    if (carried is null) continue;
                    date = carried.LocalDate;
                }
                var rows = await dbContext.WorkoutDayExercises.AsNoTracking().Where(row => row.UserId == accountId &&
                    row.WorkoutDayId == occurrence.OccurrenceId && !row.IsRemovedByReadiness)
                    .ToArrayAsync(cancellationToken).ConfigureAwait(false);
                if (!await RollingEligiblePrescriptionReader.IsRollingAsync(dbContext, accountId, plan.PlanId,
                        occurrence.OccurrenceId, rows, cancellationToken).ConfigureAwait(false)) return;
                var selected = reader.Select(date, input.Strategy.SessionMinutes, style, cancellationToken,
                    rows, occurrence.AdjustmentId.HasValue);
                if (selected.Prescription is null || !await RollingEligiblePrescriptionReader.StoredDoseMatchesAsync(
                        dbContext, accountId, plan.PlanId, occurrence.OccurrenceId, selected.Prescription,
                        cancellationToken).ConfigureAwait(false)) return;
                checkedSessions++;
            }
            // With nothing upcoming to check, the current rules must still allow a session today.
            if (checkedSessions == 0 && reader.Select(today, input.Strategy.SessionMinutes, style, cancellationToken,
                    chosenDate: true).Prescription is null) return;

            foreach (var day in days.Where(day => day.SafetyInjuryId is not null))
            {
                if (day.SafetyActivityTypeId is null) day.IsRemovedBySafety = false;
                day.SafetyInjuryId = null;
            }
            state.SafetyRegenerationPending = false;
            await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        });

    /// <summary>Names the cause of a safety hold. Writes nothing.</summary>
    public Task<string?> ReadSafetyCauseAsync(Guid accountId, CancellationToken cancellationToken) =>
        dbContext.Database.CreateExecutionStrategy().ExecuteAsync<string?>(async () =>
        {
            dbContext.ChangeTracker.Clear();
            await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken)
                .ConfigureAwait(false);
            await PostgresTenantContext.SetForCurrentTransactionAsync(dbContext, accountId, cancellationToken)
                .ConfigureAwait(false);
            var state = await dbContext.WorkoutAccountPlanningStates.AsNoTracking()
                .SingleOrDefaultAsync(row => row.UserId == accountId, cancellationToken).ConfigureAwait(false);
            // An injury or check-in pain never holds the plan, so neither is ever the cause.
            return state?.SafetyRegenerationPending == true ? RollingSafetyCause.PlanUpdate : RollingSafetyCause.Other;
        });

    /// <summary>True when a symptom logged today deserves a notice before training. Writes nothing.</summary>
    public Task<bool> HasSymptomNoticeAsync(Guid accountId, CancellationToken cancellationToken) =>
        dbContext.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            dbContext.ChangeTracker.Clear();
            await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken)
                .ConfigureAwait(false);
            await PostgresTenantContext.SetForCurrentTransactionAsync(dbContext, accountId, cancellationToken)
                .ConfigureAwait(false);
            var zoneId = await dbContext.WorkoutAccountPlanningStates.AsNoTracking()
                .Where(row => row.UserId == accountId).Select(row => row.TimeZoneId)
                .SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
            var (today, zone, now) = AccountDay(zoneId);
            return await dbContext.SymptomLogs.AnyAsync(row => row.UserId == accountId && row.Date == today,
                    cancellationToken).ConfigureAwait(false) &&
                await PostgresCycleReadinessPrescription.HasSymptomNoticeAsync(dbContext, accountId, today, zone,
                    now, cancellationToken).ConfigureAwait(false);
        });

    private (DateOnly Today, string ZoneId, DateTimeOffset Now) AccountDay(string? zoneId)
    {
        var now = (clock ?? TimeProvider.System).GetUtcNow();
        TimeZoneInfo zone;
        try { zone = TimeZoneInfo.FindSystemTimeZoneById(zoneId ?? "UTC"); }
        catch (Exception exception) when (exception is TimeZoneNotFoundException or InvalidTimeZoneException)
        { zone = TimeZoneInfo.Utc; }
        return (DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime), zone.Id, now);
    }

    public async Task<RollingPlanResolutionResponse> ApplyOccurrenceAdjustmentAsync(
        OccurrenceAdjustmentCommitCommand command, CancellationToken cancellationToken)
    {
        try
        {
            return await new OccurrencePrescriptionTransaction(dbContext, clock,
                    occurrenceAdjustmentWrites ?? new OccurrenceAdjustmentWriteMode(false))
                .ExecuteAsync(command, cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateException exception) when (exception.InnerException is System.Data.Common.DbException failure)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
            throw;
        }
    }

    public Task<RollingPlanCommitResult> CommitAsync(RollingPlanCommitCommand command,
        CancellationToken cancellationToken) =>
        dbContext.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            dbContext.ChangeTracker.Clear();
            await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken)
                .ConfigureAwait(false);
            await PostgresTenantContext.SetForCurrentTransactionAsync(dbContext, command.AccountId, cancellationToken)
                .ConfigureAwait(false);
            await WorkoutSessionAccountLock.AcquireAsync(dbContext, command.AccountId, cancellationToken)
                .ConfigureAwait(false);
            var now = (clock ?? TimeProvider.System).GetUtcNow().UtcDateTime;
            var existingCommand = await dbContext.WorkoutPlanResolveCommands.AsNoTracking()
                .SingleOrDefaultAsync(row => row.UserId == command.AccountId &&
                    row.IdempotencyKey == command.IdempotencyKey, cancellationToken).ConfigureAwait(false);
            if (existingCommand is not null && !string.Equals(existingCommand.RequestHash, command.RequestHash, StringComparison.Ordinal))
                return new(RollingPlanCommitOutcome.KeyConflict, null, null, null, null, null);

            var activePlan = await dbContext.WorkoutPlans
                .Where(row => row.UserId == command.AccountId && row.IsActive)
                .OrderByDescending(row => row.CreatedAt)
                .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
            var latestSnapshot = activePlan is null
                ? null
                : await dbContext.WorkoutPlanSnapshots.AsNoTracking()
                    .Where(row => row.UserId == command.AccountId && row.PlanId == activePlan.Id)
                    .OrderByDescending(row => row.CreatedAtUtc).ThenByDescending(row => row.Version).ThenByDescending(row => row.Id)
                    .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
            var latestRevision = activePlan is null
                ? null
                : await dbContext.WorkoutPlanRevisionsV02.AsNoTracking()
                    .Where(row => row.UserId == command.AccountId && row.PlanId == activePlan.Id)
                    .OrderByDescending(row => row.RevisionNumber)
                    .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
            var currentVersion = activePlan is null ? 0 : latestSnapshot?.Version ??
                (latestRevision is null ? 1 : (int)Math.Max(1, latestRevision.RevisionNumber));
            if (command.ExpectedActivePlanVersion is { } expected && expected != currentVersion)
                return new RollingPlanCommitResult(RollingPlanCommitOutcome.StaleVersion, null, activePlan?.Id,
                    latestSnapshot?.RevisionId ?? latestRevision?.Id, currentVersion, null);

            var snapshot = await new PostgresRollingPlanSource(dbContext, clock)
                .LoadInCurrentTransactionAsync(command.AccountId, cancellationToken).ConfigureAwait(false);
            if (snapshot is null || snapshot.TimeZoneVersion != command.Input.TimeZoneVersion ||
                snapshot.TimeZoneId != command.Input.TimeZoneId ||
                snapshot.CatalogVersion != command.Input.CatalogVersion || snapshot.EvidenceFingerprint != command.Input.EvidenceFingerprint)
                return new(RollingPlanCommitOutcome.StaleVersion, null, activePlan?.Id, null, currentVersion, null);
            var locked = RollingPlanInputFactory.FromSnapshot(command.AccountId, snapshot.TimeZoneId, snapshot, command.Input.Intent) with { LocalDate = command.Input.LocalDate };
            command = command with { Input = locked, Decision = WorkoutRollingPlanRule.Evaluate(locked) };
            if (command.Decision.Outcome is RollingPlanOutcome.Unsolved or RollingPlanOutcome.ServiceUnavailable)
                return new(RollingPlanCommitOutcome.Refused, command.Decision, activePlan?.Id, null, currentVersion, []);
            var stored = existingCommand is null ? null : Deserialize(existingCommand.ResponseJson);
            if (existingCommand is not null && (stored is null || stored.PlanId != activePlan?.Id || stored.Version != currentVersion))
                return new(RollingPlanCommitOutcome.StaleVersion, null, activePlan?.Id, null, currentVersion, null);

            // Plan every new row before modifying a tracked day, preference, snapshot or receipt.
            var recipes = new Dictionary<DateOnly, ReadyPrescription>();
            // A requested replacement is planned before she confirms it, exactly as the confirmation will plan it.
            var replaced = locked.Intent.ExplicitReplace && stored is null
                ? snapshot.Occurrences.Where(o => !o.IsRest && !o.IsStarted && !o.IsCompleted && o.LocalDate >= locked.LocalDate).ToArray()
                : [];
            var current = await LoadUpcomingRowsAsync(command.AccountId, replaced, cancellationToken).ConfigureAwait(false);
            var currentIds = replaced.Length == 0 ? null : current.Select(row => row.ExerciseId).ToHashSet();
            RollingPlanReplacementDto? replacement = null;
            var creates = command.Decision.RequiresReplacementConfirmation ? [.. replaced.Select(o => o.LocalDate)]
                : command.Decision.Occurrences.Where(o => !o.IsRest && o.Action == RollingOccurrenceAction.Create)
                    .Select(o => o.LocalDate).ToArray();
            // A session about to change date is checked on its new date; otherwise an unchanged one on its own.
            // A day being replaced is planned afresh below, so its old rows are not checked against the plan.
            var replacedIds = replaced.Select(o => o.OccurrenceId).ToHashSet();
            var recheck = activePlan is not null && locked.ActiveSession is null && command.Decision.Outcome != RollingPlanOutcome.Rest
                ? snapshot.Occurrences.Where(o => !o.IsStarted && !o.IsCompleted && !o.IsRest && !replacedIds.Contains(o.OccurrenceId))
                    .Select(o =>
                    {
                        var target = stored is null ? command.Decision.Occurrences.FirstOrDefault(d =>
                            d.OccurrenceId == o.OccurrenceId &&
                            d.Action is RollingOccurrenceAction.Move or RollingOccurrenceAction.Reschedule) : null;
                        var due = target is not null || o.LocalDate >= snapshot.LocalDate &&
                            (stored is not null || command.Decision.Action == RollingPlanAction.Keep) &&
                            command.Decision.Occurrences.Any(d => d.OccurrenceId == o.OccurrenceId || d.SourceOccurrenceId == o.OccurrenceId);
                        return (Due: due, o.OccurrenceId, Date: target?.LocalDate ?? o.LocalDate,
                            Chosen: target is not null || o.AdjustmentId.HasValue);
                    }).Where(o => o.Due).ToArray()
                : [];
            if (creates.Length > 0 || recheck.Length > 0)
            {
                var reader = await RollingEligiblePrescriptionReader.LoadAsync(dbContext, command.AccountId, clock, cancellationToken).ConfigureAwait(false);
                if (!Enum.TryParse<WorkoutActivityType>(locked.Strategy.StrengthStyle, true, out var style) ||
                    !StrengthStyleSelectionRule.IsStrengthStyle(style))
                    return Refusal(command, new(ReadyWorkoutOutcome.InvalidData, "ReviewInvalidData", [RollingPlanReason.InvalidStrategy]));
                foreach (var date in creates.Distinct())
                {
                    var selected = reader.Select(date, locked.Strategy.SessionMinutes, style, cancellationToken,
                        currentExercises: currentIds);
                    if (selected.Prescription is null)
                    {
                        var refused = Refusal(command, selected);
                        return activePlan is not null || selected.Outcome != ReadyWorkoutOutcome.NoFit ? refused : refused with
                        {
                            Setup = reader.AdviseFirstSetup(date, locked.Strategy.SessionMinutes, style,
                                locked.AvailableWeekdays, cancellationToken)
                        };
                    }
                    recipes.Add(date, selected.Prescription);
                }
                if (replaced.Length > 0)
                {
                    replacement = await CompareAsync(replaced, current, recipes, locked.Strategy.DaysPerWeek, cancellationToken)
                        .ConfigureAwait(false);
                    // Reordered days are the same plan, so nothing is offered or saved.
                    if (current.Select(row => (row.ExerciseId, row.Sets, row.Reps)).ToHashSet().SetEquals(recipes.Values
                            .SelectMany(recipe => recipe.Movements).Select(m => (m.Dose.ExerciseId, m.Dose.WorkingSets, m.Dose.RepsMin ?? 0))))
                        return Refusal(command, new(ReadyWorkoutOutcome.NoFit, "ViewConstraints",
                            [RollingPlanReason.NoDifferentPlan])) with { Replacement = replacement };
                }
                foreach (var day in recheck)
                {
                    var rows = await dbContext.WorkoutDayExercises.AsNoTracking().Where(row => row.UserId == command.AccountId &&
                        row.WorkoutDayId == day.OccurrenceId && !row.IsRemovedByReadiness).ToArrayAsync(cancellationToken).ConfigureAwait(false);
                    if (!await RollingEligiblePrescriptionReader.IsRollingAsync(dbContext, command.AccountId,
                        activePlan!.Id, day.OccurrenceId, rows, cancellationToken).ConfigureAwait(false)) continue;
                    var selected = reader.Select(day.Date, locked.Strategy.SessionMinutes, style, cancellationToken, rows,
                        day.Chosen);
                    // A saved day that no longer fits her settings stays in the plan and starts as stored
                    // (PostgresWorkoutActiveSessionStore). Only a safety stop or a failed search is an answer here.
                    if (selected.Prescription is null && selected.Outcome is not (ReadyWorkoutOutcome.NoFit or ReadyWorkoutOutcome.InvalidData))
                        return Refusal(command, selected);
                }
            }
            if (stored is not null) return stored with { Outcome = RollingPlanCommitOutcome.Replay };

            RollingPlanDecision decision;
            RollingPlanCommitResult result;
            var recordCommand = true;
            if (command.Decision.Action == RollingPlanAction.CreateFirst)
            {
                (decision, result) = CreateFirst(command, recipes, now);
            }
            else if (activePlan is null)
            {
                return Refusal(command, new(ReadyWorkoutOutcome.ServiceUnavailable, "Retry", [RollingPlanReason.InvalidInput]));
            }
            else if (command.Decision.Action == RollingPlanAction.Keep)
            {
                var revisionId = latestSnapshot?.RevisionId ?? latestRevision?.Id ?? activePlan.Id;
                decision = command.Decision;
                // A comparison is only shown; the plan, its version and its receipts stay as they were.
                var noOp = replacement is not null || command.Decision.ReasonCodes.Count == 1 &&
                    command.Decision.ReasonCodes[0] == RollingPlanReason.PlanCurrent &&
                    command.Input.Intent == new RollingIntent();
                if (!noOp)
                    AddSnapshot(command.AccountId, activePlan.Id, revisionId, currentVersion, decision, now);
                else
                    recordCommand = false;
                result = new RollingPlanCommitResult(RollingPlanCommitOutcome.Applied, decision, activePlan.Id,
                    revisionId, currentVersion, decision.Occurrences) { Replacement = replacement };
            }
            else
            {
                (decision, result) = await ReviseAsync(command, activePlan, currentVersion, recipes, now, cancellationToken)
                    .ConfigureAwait(false);
            }

            if (recordCommand)
                dbContext.WorkoutPlanResolveCommands.Add(new WorkoutPlanResolveCommandRecord
                {
                    Id = Guid.NewGuid(),
                    UserId = command.AccountId,
                    IdempotencyKey = command.IdempotencyKey,
                    RequestHash = command.RequestHash,
                    ResponseJson = JsonSerializer.Serialize(result, WebJson),
                    CreatedAtUtc = now,
                    ConcurrencyVersion = 1
                });
            await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return result;
        });

    private async Task<WorkoutDayExerciseRecord[]> LoadUpcomingRowsAsync(Guid owner, IReadOnlyList<RollingOccurrence> days,
        CancellationToken ct)
    {
        if (days.Count == 0) return [];
        var ids = days.Select(day => day.OccurrenceId).ToArray();
        return await dbContext.WorkoutDayExercises.AsNoTracking().Where(row => row.UserId == owner &&
            ids.Contains(row.WorkoutDayId) && !row.IsRemovedByReadiness).OrderBy(row => row.Id).ToArrayAsync(ct).ConfigureAwait(false);
    }

    /// <summary>The same facts for the stored sessions and the planned ones.</summary>
    private async Task<RollingPlanReplacementDto> CompareAsync(IReadOnlyList<RollingOccurrence> days,
        IReadOnlyList<WorkoutDayExerciseRecord> current, IReadOnlyDictionary<DateOnly, ReadyPrescription> recipes,
        int daysPerWeek, CancellationToken ct)
    {
        var ids = days.Select(day => day.OccurrenceId).ToArray();
        var minutes = await dbContext.WorkoutDays.AsNoTracking().Where(day => ids.Contains(day.Id) &&
            day.PlannedMainDurationMinutes != null).Select(day => day.PlannedMainDurationMinutes!.Value).ToArrayAsync(ct).ConfigureAwait(false);
        var before = current.Select(row => row.ExerciseId).Distinct().ToArray();
        var after = recipes.OrderBy(recipe => recipe.Key).SelectMany(recipe => recipe.Value.Movements)
            .Select(m => m.Dose.ExerciseId).Distinct().ToArray();
        var all = before.Union(after).ToArray();
        var names = await dbContext.Exercises.AsNoTracking().Where(row => all.Contains(row.Id))
            .ToDictionaryAsync(row => row.Id, row => row.Name, ct).ConfigureAwait(false);
        RollingPlanFactsDto Facts(decimal[] sessions) => new(daysPerWeek,
            (int)Math.Round(sessions.DefaultIfEmpty(0).Min(), MidpointRounding.AwayFromZero),
            (int)Math.Round(sessions.DefaultIfEmpty(0).Max(), MidpointRounding.AwayFromZero));
        return new(Facts(minutes), Facts([.. recipes.Values.Select(recipe => recipe.TotalSeconds / 60m)]),
            [.. before.Except(after).Select(id => names[id])], [.. after.Except(before).Select(id => names[id])]);
    }

    private static RollingPlanCommitResult Refusal(RollingPlanCommitCommand command, ReadyWorkoutDecision selected)
    {
        var retry = selected.Outcome is ReadyWorkoutOutcome.SearchFailure or ReadyWorkoutOutcome.ServiceUnavailable;
        var safety = selected.Outcome is ReadyWorkoutOutcome.HardStop or ReadyWorkoutOutcome.StaleSafety or ReadyWorkoutOutcome.UnknownSafety;
        var rejected = command.Decision with { Outcome = retry ? RollingPlanOutcome.ServiceUnavailable : RollingPlanOutcome.Unsolved,
            Action = RollingPlanAction.None, ReasonCodes = selected.Reasons, Occurrences = [],
            RequiresSafetyReview = safety, RequiresReplacementConfirmation = false };
        return new(RollingPlanCommitOutcome.Refused, rejected, command.Input.ActivePlan?.PlanId,
            command.Input.ActivePlan?.RevisionId, command.Input.ActivePlan?.Version, []);
    }

    private (RollingPlanDecision, RollingPlanCommitResult) CreateFirst(RollingPlanCommitCommand command,
        IReadOnlyDictionary<DateOnly, ReadyPrescription> recipes, DateTime now)
    {
        var planId = Guid.NewGuid();
        var revisionId = Guid.NewGuid();
        var occurrencePlans = command.Decision.Occurrences
            .Select(item => item with { OccurrenceId = item.OccurrenceId ?? Guid.NewGuid() })
            .ToArray();
        var decision = command.Decision with { Occurrences = occurrencePlans };
        dbContext.WorkoutPlans.Add(new WorkoutPlanRecord
        {
            Id = planId,
            UserId = command.AccountId,
            Name = "Rolling plan",
            IsActive = true,
            CyclePhaseTarget = null,
            CreatedAt = now
        });
        var order = 0;
        foreach (var plan in occurrencePlans)
        {
            if (plan.OccurrenceId is not { } dayId) continue;
            order++;
            dbContext.WorkoutDays.Add(new WorkoutDayRecord
            {
                Id = dayId,
                UserId = command.AccountId,
                WorkoutPlanId = planId,
                Date = plan.LocalDate,
                DayOfWeek = (int)plan.LocalDate.DayOfWeek,
                DayOrder = order,
                WeekIndex = 0,
                WorkoutType = plan.IsRest ? RestType : StrengthType,
                ActivityTypeId = plan.IsRest ? null : (int)recipes[plan.LocalDate].Activity,
                PlannedMainDurationMinutes = plan.IsRest ? null : recipes[plan.LocalDate].TotalSeconds / 60m,
                Name = "Rolling plan",
                IsOptional = false
            });
            if (!plan.IsRest)
                dbContext.WorkoutDayExercises.AddRange(RollingEligiblePrescriptionReader.Rows(recipes[plan.LocalDate], command.AccountId, dayId));
        }
        AddSnapshot(command.AccountId, planId, revisionId, 1, decision, now, recipes);
        return (decision, new RollingPlanCommitResult(RollingPlanCommitOutcome.Applied, decision, planId,
            revisionId, 1, occurrencePlans));
    }

    private async Task<(RollingPlanDecision, RollingPlanCommitResult)> ReviseAsync(
        RollingPlanCommitCommand command, WorkoutPlanRecord activePlan, int currentVersion, IReadOnlyDictionary<DateOnly, ReadyPrescription> recipes, DateTime now,
        CancellationToken cancellationToken)
    {
        var revisionId = Guid.NewGuid();
        var version = checked(currentVersion + 1);
        var days = await dbContext.WorkoutDays
            .Where(row => row.UserId == command.AccountId && row.WorkoutPlanId == activePlan.Id)
            .OrderBy(row => row.Date).ThenBy(row => row.DayOrder).ThenBy(row => row.Id)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var byId = days.ToDictionary(row => row.Id);
        var occurrencePlans = new List<RollingOccurrencePlan>();
        foreach (var item in command.Decision.Occurrences)
        {
            switch (item.Action)
            {
                case RollingOccurrenceAction.Move:
                {
                    if (item.OccurrenceId is { } id && byId.TryGetValue(id, out var day))
                    {
                        day.Date = item.LocalDate;
                        day.DayOfWeek = (int)item.LocalDate.DayOfWeek;
                        var adjustmentId = AddOverride(command.AccountId, id, "OneOffMove", item.LocalDate, now);
                        occurrencePlans.Add(item with { AdjustmentId = adjustmentId });
                    }
                    break;
                }
                case RollingOccurrenceAction.CarryPriority:
                case RollingOccurrenceAction.Reschedule:
                {
                    if (item.OccurrenceId is { } id && byId.TryGetValue(id, out var day))
                    {
                        day.Date = item.LocalDate;
                        day.DayOfWeek = (int)item.LocalDate.DayOfWeek;
                        // The new date replaces an earlier one-time move, which would otherwise still win on reads.
                        if (command.Input.Occurrences.FirstOrDefault(o => o.OccurrenceId == id)?.AdjustmentId is { } replaced)
                            AddUndo(command.AccountId, id, day.Date, replaced, now);
                        occurrencePlans.Add(item);
                    }
                    break;
                }
                case RollingOccurrenceAction.Rest:
                {
                    if (item.OccurrenceId is { } id && byId.TryGetValue(id, out var day))
                    {
                        day.WorkoutType = RestType;
                        day.ActivityTypeId = null;
                        var adjustmentId = AddOverride(command.AccountId, id, "ExplicitRest", null, now);
                        occurrencePlans.Add(item with { IsRest = true, Sets = 0, AdjustmentId = adjustmentId });
                    }
                    break;
                }
                case RollingOccurrenceAction.Restore:
                {
                    if (item.OccurrenceId is { } id && byId.TryGetValue(id, out var day))
                    {
                        day.Date = item.LocalDate;
                        day.DayOfWeek = (int)day.Date.Value.DayOfWeek;
                        if (string.Equals(day.WorkoutType, RestType, StringComparison.OrdinalIgnoreCase))
                        {
                            day.WorkoutType = StrengthType;
                            day.ActivityTypeId = (int)WorkoutActivityType.GeneralStrength;
                        }
                        AddUndo(command.AccountId, id, day.Date, command.Input.Intent.UndoAdjustmentId, now);
                        occurrencePlans.Add(item with { OccurrenceId = id });
                    }
                    break;
                }
                case RollingOccurrenceAction.Create:
                {
                    WorkoutDayRecord? source = null;
                    if (item.SourceOccurrenceId is { } sourceId && byId.TryGetValue(sourceId, out var replaced))
                    {
                        source = replaced;
                        source.IsRemovedByUserAdjustment = true;
                    }
                    var newId = item.OccurrenceId ?? Guid.NewGuid();
                    var newDay = new WorkoutDayRecord
                    {
                        Id = newId,
                        UserId = command.AccountId,
                        WorkoutPlanId = activePlan.Id,
                        Date = item.LocalDate,
                        DayOfWeek = (int)item.LocalDate.DayOfWeek,
                        DayOrder = source?.DayOrder ?? (days.Count + 1),
                        WeekIndex = source?.WeekIndex ?? 0,
                        WorkoutType = item.IsRest ? RestType : StrengthType,
                        ActivityTypeId = item.IsRest ? null : (int)recipes[item.LocalDate].Activity,
                        PlannedMainDurationMinutes = item.IsRest ? null : recipes[item.LocalDate].TotalSeconds / 60m,
                        Name = source?.Name ?? "Rolling plan",
                        IsOptional = source?.IsOptional ?? false
                    };
                    dbContext.WorkoutDays.Add(newDay);
                    days.Add(newDay);
                    byId[newId] = newDay;
                    if (!item.IsRest)
                        dbContext.WorkoutDayExercises.AddRange(RollingEligiblePrescriptionReader.Rows(recipes[item.LocalDate], command.AccountId, newId));
                    occurrencePlans.Add(item with { OccurrenceId = newId });
                    break;
                }
                default:
                    occurrencePlans.Add(item);
                    break;
            }
        }
        if (command.Input.Intent.FuturePreference is { } preference)
        {
            var profile = await dbContext.UserProfiles
                .SingleOrDefaultAsync(row => row.UserId == command.AccountId, cancellationToken)
                .ConfigureAwait(false);
            if (profile is not null)
            {
                if (preference.AvailableWeekdays is { Count: > 0 } weekdays)
                {
                    profile.AvailableWorkoutWeekdaysJson = JsonSerializer.Serialize(
                        weekdays.OrderBy(day => day).Select(day => day.ToString()).ToArray(), WebJson);
                    profile.WorkoutWeekdaysAnswered = true;
                }
                if (preference.SessionsPerWeek is { } sessionsPerWeek)
                    profile.WorkoutDaysPerWeek = sessionsPerWeek;
                if (!string.IsNullOrWhiteSpace(preference.StrengthStyle))
                    profile.PreferredWorkoutActivityTypes = preference.StrengthStyle;
                profile.UpdatedAt = now;
                profile.ConcurrencyVersion = checked(profile.ConcurrencyVersion + 1);
            }
        }
        var decision = command.Decision with { Occurrences = occurrencePlans.ToArray() };
        AddSnapshot(command.AccountId, activePlan.Id, revisionId, version, decision, now, recipes,
            command.Input.Intent.FuturePreference?.AvailableWeekdays ?? command.Input.AvailableWeekdays);
        return (decision, new RollingPlanCommitResult(RollingPlanCommitOutcome.Applied, decision, activePlan.Id,
            revisionId, version, occurrencePlans.ToArray()));
    }

    private void AddUndo(Guid userId, Guid occurrenceId, DateOnly? date, Guid? targetAdjustmentId, DateTime now) =>
        dbContext.WorkoutPlanOccurrenceOverrides.Add(new WorkoutPlanOccurrenceOverrideRecord
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            OccurrenceId = occurrenceId,
            Kind = "Undo",
            TargetDate = date,
            AdjustmentId = Guid.NewGuid(),
            TargetAdjustmentId = targetAdjustmentId,
            CreatedAtUtc = now
        });

    private Guid AddOverride(Guid userId, Guid occurrenceId, string kind, DateOnly? targetDate, DateTime now)
    {
        var adjustmentId = Guid.NewGuid();
        dbContext.WorkoutPlanOccurrenceOverrides.Add(new WorkoutPlanOccurrenceOverrideRecord
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            OccurrenceId = occurrenceId,
            Kind = kind,
            TargetDate = targetDate,
            AdjustmentId = adjustmentId,
            CreatedAtUtc = now
        });
        return adjustmentId;
    }

    private void AddSnapshot(Guid userId, Guid planId, Guid revisionId, int version, RollingPlanDecision decision,
        DateTime now, IReadOnlyDictionary<DateOnly, ReadyPrescription>? recipes = null,
        IReadOnlySet<DayOfWeek>? trainingWeekdays = null)
    {
        var stored = JsonSerializer.SerializeToNode(decision, WebJson)!.AsObject();
        if (trainingWeekdays is not null)
            stored["trainingWeekdays"] = JsonSerializer.SerializeToNode(trainingWeekdays.Order().Select(day => day.ToString()).ToArray(), WebJson);
        if (recipes is not null)
            stored["reviewedStrength"] = JsonSerializer.SerializeToNode(decision.Occurrences
                .Where(o => o.Action == RollingOccurrenceAction.Create && !o.IsRest && o.OccurrenceId.HasValue)
                .ToDictionary(o => o.OccurrenceId!.Value, o => recipes[o.LocalDate]), WebJson);
        dbContext.WorkoutPlanSnapshots.Add(new WorkoutPlanSnapshotRecord
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            PlanId = planId,
            RevisionId = revisionId,
            Version = version,
            Fingerprint = decision.Fingerprint,
            DecisionJson = stored.ToJsonString(WebJson),
            CreatedAtUtc = now
        });
    }

    private static RollingPlanCommitResult? Deserialize(string json)
    {
        try { return JsonSerializer.Deserialize<RollingPlanCommitResult>(json, WebJson); }
        catch (JsonException) { return null; }
    }
}
