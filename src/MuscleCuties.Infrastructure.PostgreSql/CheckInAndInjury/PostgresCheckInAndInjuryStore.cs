using System.Data;
using System.Diagnostics;
using MuscleCuties.Core.Domain.Dashboard;
using MuscleCuties.Core.Domain.Health;
using MuscleCuties.Core.Domain.Workout;
using MuscleCuties.Core.Models.Enums.Cycle;
using MuscleCuties.Core.Models.Workout.Planning;
using MuscleCuties.Infrastructure.PostgreSql.Cycle.History;
using MuscleCuties.Infrastructure.PostgreSql.Workout.ActiveSession;
using MuscleCuties.Infrastructure.PostgreSql.Workout.Planning;
using MuscleCuties.UseCases.Features.CheckInAndInjury;
using MuscleCuties.UseCases.Features.Cycle.History;

namespace MuscleCuties.Infrastructure.PostgreSql.CheckInAndInjury;

/// <summary>Daily check-ins and injuries: the write that records today's answers and the rules that turn them into planning restrictions.</summary>
public sealed class PostgresCheckInAndInjuryStore(PostgresDbContext dbContext, TimeProvider timeProvider)
    : ICheckInAndInjuryStore
{
    private const int SleepWindowLookbackDays = 2;
    private const int StepsWindowLookbackDays = 6;
    private const string ClearedStatus = "Cleared";
    private const int NoReportedPain = 0;

    /// <summary>Loads the check-ins inside a date range.</summary>
    public async Task<IReadOnlyList<DailyCheckInRecord>> LoadCheckInsAsync(
        Guid userId,
        DateOnly from,
        DateOnly through,
        CancellationToken cancellationToken) =>
        await dbContext.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            dbContext.ChangeTracker.Clear();
            await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken)
                .ConfigureAwait(false);
            await PostgresTenantContext.SetForCurrentTransactionAsync(dbContext, userId, cancellationToken)
                .ConfigureAwait(false);
            var rows = await dbContext.DailyReadinessLogs.AsNoTracking()
                .Where(row => row.UserId == userId && row.Date >= from && row.Date <= through)
                .OrderBy(row => row.Date)
                .ThenBy(row => row.Id)
                .Select(row => MapCheckIn(row))
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return (IReadOnlyList<DailyCheckInRecord>)rows;
        }).ConfigureAwait(false);

    /// <summary>Saves the day's check-in, replacing the existing one.</summary>
    public async Task<DailyCheckInRecord> SaveCheckInAsync(
        SaveDailyCheckInRequest request,
        CancellationToken cancellationToken) =>
        await dbContext.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            dbContext.ChangeTracker.Clear();
            await using var transaction = await dbContext.Database
                .BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken)
                .ConfigureAwait(false);
            await PostgresTenantContext.SetForCurrentTransactionAsync(dbContext, request.UserId, cancellationToken)
                .ConfigureAwait(false);
            await WorkoutSessionAccountLock.AcquireAsync(dbContext, request.UserId, cancellationToken).ConfigureAwait(false);
            await LockRecordIdAsync(request.Id, cancellationToken).ConfigureAwait(false);

            var row = await dbContext.DailyReadinessLogs.SingleOrDefaultAsync(
                    item => item.UserId == request.UserId && item.Id == request.Id,
                    cancellationToken)
                .ConfigureAwait(false);
            var sameDateRow = await dbContext.DailyReadinessLogs.FirstOrDefaultAsync(
                    item => item.UserId == request.UserId && item.Date == request.Date && item.Id != request.Id,
                    cancellationToken)
                .ConfigureAwait(false);
            if (sameDateRow is not null)
                throw new CheckInAndInjuryDateConflictException();

            var recentLogs = await dbContext.DailyReadinessLogs.AsNoTracking()
                .Where(item => item.UserId == request.UserId &&
                               item.Id != request.Id &&
                               item.Date >= request.Date.AddDays(-StepsWindowLookbackDays) &&
                               item.Date < request.Date)
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);

            var sleepSamples = recentLogs
                .Where(item => item.Date >= request.Date.AddDays(-SleepWindowLookbackDays))
                .Select(item => item.SleepHours)
                .Append(request.SleepHours)
                .ToArray();
            var computedSleep3dAvg = CheckInCoverageRule.AverageSleep(sleepSamples);

            var stepSamples = recentLogs
                .Select(item => item.StepsYesterday)
                .Append(request.StepsYesterday)
                .ToArray();
            var computedSteps7dAvg = CheckInCoverageRule.AverageSteps(stepSamples);

            var profile = await dbContext.UserProfiles.AsNoTracking()
                .SingleOrDefaultAsync(item => item.UserId == request.UserId, cancellationToken)
                .ConfigureAwait(false);
            var reproductiveContext = ReproductiveContextCodec.Parse(profile?.ReproductiveContextJson);
            // The profile only holds the last logged phase, so the day's phase comes from the same estimate as Today.
            var requestedPhase = request.Phase is not null
                ? TryParsePhase(request.Phase)
                : DashboardPhaseSelectionRule.Resolve(
                    CycleHistoryUseCase.Estimate(await PostgresCyclePredictionInputs.LoadAsync(
                        dbContext, request.UserId, request.Date, cancellationToken).ConfigureAwait(false),
                        request.Date).CurrentPhase,
                    TryParsePhase(profile?.CurrentCyclePhase));
            var effectivePhase = reproductiveContext.AllowsCyclePhaseTrainingAdjustments
                ? requestedPhase
                : CyclePhase.Unknown;

            var sleep3dAvg = request.Sleep3dAvg ?? computedSleep3dAvg;
            var steps7dAvg = request.Steps7dAvg ?? computedSteps7dAvg;
            var dailyInputs = new DailyInputs(
                request.Date,
                (double)(request.SleepHours ?? 0m),
                (double)(sleep3dAvg ?? 0m),
                request.StepsYesterday ?? 0,
                steps7dAvg ?? 0,
                request.Energy ?? 1,
                request.Pain ?? 3,
                request.Bloating ?? false,
                (double?)request.WeightKg,
                SleepQuality: request.SleepQuality is { } sq ? (SleepQuality)sq : null,
                PreviousDayLoad: request.PreviousDayLoad is { } load
                    ? new WorkoutLoad(WorkoutLoadKind.AggregateOnly, (double)load)
                    : null);
            var readiness = ReadinessRule.ComputeForCheckInCoverage(
                dailyInputs,
                request.SleepHours.HasValue,
                request.Energy.HasValue,
                request.Pain.HasValue,
                effectivePhase,
                WorkoutPlanningConfig.CreateDefault());

            if (row is not null && row.Date == request.Date && row.SleepHours == request.SleepHours &&
                row.Sleep3dAvg == sleep3dAvg && row.StepsYesterday == request.StepsYesterday &&
                row.Steps7dAvg == steps7dAvg && row.Energy == request.Energy && row.Pain == request.Pain &&
                row.Bloating == request.Bloating && row.WeightKg == request.WeightKg &&
                row.SleepQuality == request.SleepQuality &&
                row.PlanningSleepQuality == request.PlanningSleepQuality &&
                row.PlanningFatigue == request.PlanningFatigue &&
                row.PlanningStress == request.PlanningStress && row.PlanningTimeZoneId == request.PlanningTimeZoneId &&
                row.PreviousDayLoad == request.PreviousDayLoad && row.ReadinessScore == readiness.Score &&
                row.ReadinessTier == readiness.Tier && row.Phase == effectivePhase.ToString())
            {
                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                return MapCheckIn(row);
            }

            var changedPainNeedsReview = row is not null && row.Date == request.Date && request.Pain is > NoReportedPain &&
                (row.Pain is null || request.Pain > row.Pain);

            row ??= new DailyReadinessLogRecord
            {
                Id = request.Id,
                UserId = request.UserId,
                CreatedAt = timeProvider.GetUtcNow().UtcDateTime
            };
            row.Date = request.Date;
            row.SleepHours = request.SleepHours;
            row.Sleep3dAvg = sleep3dAvg;
            row.StepsYesterday = request.StepsYesterday;
            row.Steps7dAvg = steps7dAvg;
            row.Energy = request.Energy;
            row.Pain = request.Pain;
            row.Bloating = request.Bloating;
            row.WeightKg = request.WeightKg;
            row.SleepQuality = request.SleepQuality;
            row.PlanningSleepQuality = request.PlanningSleepQuality;
            row.PlanningFatigue = request.PlanningFatigue;
            row.PlanningStress = request.PlanningStress;
            row.PlanningTimeZoneId = request.PlanningTimeZoneId;
            row.PlanningRecordedAtUtc = timeProvider.GetUtcNow().UtcDateTime;
            row.PlanningRevision = checked(row.PlanningRevision + 1);
            row.PreviousDayLoad = request.PreviousDayLoad;
            row.ReadinessScore = readiness.Score;
            row.ReadinessTier = readiness.Tier;
            row.Phase = effectivePhase.ToString();

            if (dbContext.Entry(row).State == EntityState.Detached)
                dbContext.DailyReadinessLogs.Add(row);

            await PostgresCycleReadinessReconciler.MarkPendingAsync(dbContext, request.UserId, cancellationToken).ConfigureAwait(false);
            var planningState = await dbContext.WorkoutAccountPlanningStates.SingleOrDefaultAsync(
                item => item.UserId == request.UserId, cancellationToken).ConfigureAwait(false);
            if (planningState is not null)
            {
                if (changedPainNeedsReview) planningState.CycleReadinessPainReviewDate = request.Date;
                else if (request.Pain == NoReportedPain && planningState.CycleReadinessPainReviewDate == request.Date)
                    planningState.CycleReadinessPainReviewDate = null;
            }

            try
            {
                await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (DbUpdateException exception) when (IsUniqueIdCollision(exception))
            {
                throw new CheckInAndInjuryIdConflictException();
            }

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            await PostgresCycleReadinessReconciler.TryReconcileAfterWriteAsync(dbContext, request.UserId,
                timeProvider.GetUtcNow(), cancellationToken).ConfigureAwait(false);
            return MapCheckIn(row);
        }).ConfigureAwait(false);

    /// <summary>Deletes the day's check-in.</summary>
    public async Task<bool> DeleteCheckInAsync(
        Guid userId,
        Guid checkInId,
        CancellationToken cancellationToken) =>
        await dbContext.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            dbContext.ChangeTracker.Clear();
            await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken)
                .ConfigureAwait(false);
            await PostgresTenantContext.SetForCurrentTransactionAsync(dbContext, userId, cancellationToken)
                .ConfigureAwait(false);
            await WorkoutSessionAccountLock.AcquireAsync(dbContext, userId, cancellationToken).ConfigureAwait(false);
            var row = await dbContext.DailyReadinessLogs.SingleOrDefaultAsync(
                    item => item.UserId == userId && item.Id == checkInId,
                    cancellationToken)
                .ConfigureAwait(false);
            if (row is null)
            {
                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                return false;
            }

            dbContext.DailyReadinessLogs.Remove(row);
            await PostgresCycleReadinessReconciler.MarkPendingAsync(dbContext, userId, cancellationToken).ConfigureAwait(false);
            await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            await PostgresCycleReadinessReconciler.TryReconcileAfterWriteAsync(dbContext, userId,
                timeProvider.GetUtcNow(), cancellationToken).ConfigureAwait(false);
            return true;
        }).ConfigureAwait(false);

    /// <summary>Loads the user's injuries.</summary>
    public async Task<IReadOnlyList<InjuryObservationRecord>> LoadInjuriesAsync(
        Guid userId,
        bool activeOnly,
        CancellationToken cancellationToken) =>
        await dbContext.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            dbContext.ChangeTracker.Clear();
            await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken)
                .ConfigureAwait(false);
            await PostgresTenantContext.SetForCurrentTransactionAsync(dbContext, userId, cancellationToken)
                .ConfigureAwait(false);
            var query = dbContext.WorkoutInjuryLogs.AsNoTracking().Where(row => row.UserId == userId);
            if (activeOnly)
                query = query.Where(row => row.Status.ToLower() != ClearedStatus.ToLower());

            var rows = await query
                .OrderByDescending(row => row.Date)
                .ThenBy(row => row.Id)
                .Select(row => MapInjury(row))
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return (IReadOnlyList<InjuryObservationRecord>)rows;
        }).ConfigureAwait(false);

    /// <summary>Saves an injury and links the prescriptions it affects.</summary>
    public async Task<InjuryObservationRecord> SaveInjuryAsync(
        SaveInjuryObservationRequest request,
        CancellationToken cancellationToken) =>
        await dbContext.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            dbContext.ChangeTracker.Clear();
            await using var transaction = await dbContext.Database
                .BeginTransactionAsync(cancellationToken)
                .ConfigureAwait(false);
            await PostgresTenantContext.SetForCurrentTransactionAsync(dbContext, request.UserId, cancellationToken)
                .ConfigureAwait(false);
            await WorkoutSessionAccountLock.AcquireAsync(dbContext, request.UserId, cancellationToken)
                .ConfigureAwait(false);
            var isClearing = string.Equals(request.Status, ClearedStatus, StringComparison.OrdinalIgnoreCase);
            if (!isClearing && await dbContext.WorkoutSessionLogs.AnyAsync(
                    session => session.UserId == request.UserId && !session.IsDeleted && session.CompletedAt == null,
                    cancellationToken).ConfigureAwait(false))
                throw new ActiveWorkoutPreventsInjuryException();
            await LockRecordIdAsync(request.Id, cancellationToken).ConfigureAwait(false);

            var row = await dbContext.WorkoutInjuryLogs.SingleOrDefaultAsync(
                    item => item.UserId == request.UserId && item.Id == request.Id,
                    cancellationToken)
                .ConfigureAwait(false);

            var isNewInjury = row is null;
            var wasAlreadyCleared = row is not null && string.Equals(row.Status, ClearedStatus, StringComparison.OrdinalIgnoreCase);
            if (isClearing && row is null)
                throw new InvalidOperationException("The injury must exist before it can be cleared.");
            var originalClearanceDate = wasAlreadyCleared ? row!.ClearedDate :
                isClearing ? await AccountLocalDateAsync(request.UserId, cancellationToken).ConfigureAwait(false) : null;

            var episode = await dbContext.WorkoutInjuryEpisodes.SingleOrDefaultAsync(item => item.UserId == request.UserId &&
                item.InjuryLogId == request.Id && item.ClearedOn == null && !item.SourceDeleted, cancellationToken).ConfigureAwait(false);
            if (!isClearing && episode is null && (isNewInjury || wasAlreadyCleared))
            {
                episode = new WorkoutInjuryEpisodeRecord
                {
                    Id = Guid.CreateVersion7(),
                    UserId = request.UserId,
                    InjuryLogId = request.Id,
                    SiteFlag = request.SiteFlag,
                    StartedOn = request.Since
                };
                dbContext.WorkoutInjuryEpisodes.Add(episode);
            }
            if ((episode is not null && episode.SiteFlag != request.SiteFlag) ||
                     (row is not null && row.SiteFlag != request.SiteFlag))
                throw new InvalidOperationException("Record a separate injury for a different site.");
            if (isClearing && !wasAlreadyCleared && episode is not null)
            {
                var calendar = await dbContext.WorkoutAccountPlanningStates.AsNoTracking().SingleAsync(
                    state => state.UserId == request.UserId, cancellationToken).ConfigureAwait(false);
                episode.ClearedOn = originalClearanceDate;
                episode.ClearanceTimeZoneId = calendar.TimeZoneId;
                episode.ClearanceTimeZoneVersion = calendar.TimeZoneVersion;
            }
            row ??= new WorkoutInjuryLogRecord
            {
                Id = request.Id,
                UserId = request.UserId,
                CreatedAt = timeProvider.GetUtcNow().UtcDateTime
            };
            row.SiteFlag = request.SiteFlag;
            row.Status = request.Status;
            row.Since = request.Since;
            row.Pain = request.Pain;
            row.WorseningTrigger = request.WorseningTrigger.ToString();
            row.ClinicianAdvisedAvoid = request.ClinicianAdvisedAvoid;
            row.Date = request.Date;
            row.ClearedDate = isClearing ? originalClearanceDate : null;
            if (!isClearing && (isNewInjury || wasAlreadyCleared || row.ReportedAtUtc is null))
                row.ReportedAtUtc = timeProvider.GetUtcNow().UtcDateTime;
            if (isClearing && !wasAlreadyCleared)
                row.ClearedAtUtc = timeProvider.GetUtcNow().UtcDateTime;
            else if (!isClearing)
                row.ClearedAtUtc = null;

            if (dbContext.Entry(row).State == EntityState.Detached)
                dbContext.WorkoutInjuryLogs.Add(row);

            if (!isClearing)
                await SuppressFutureStrengthForInjuryAsync(request.UserId, request.Id, episode?.Id, cancellationToken).ConfigureAwait(false);

            await InvalidatePlanningPreviewsAsync(request.UserId, cancellationToken).ConfigureAwait(false);

            try
            {
                await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (DbUpdateException exception) when (IsUniqueIdCollision(exception))
            {
                throw new CheckInAndInjuryIdConflictException();
            }

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return MapInjury(row);
        }).ConfigureAwait(false);

    /// <summary>Deletes an injury.</summary>
    public async Task<bool> DeleteInjuryAsync(
        Guid userId,
        Guid injuryId,
        CancellationToken cancellationToken) =>
        await dbContext.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            dbContext.ChangeTracker.Clear();
            await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken)
                .ConfigureAwait(false);
            await PostgresTenantContext.SetForCurrentTransactionAsync(dbContext, userId, cancellationToken)
                .ConfigureAwait(false);
            await WorkoutSessionAccountLock.AcquireAsync(dbContext, userId, cancellationToken).ConfigureAwait(false);
            var row = await dbContext.WorkoutInjuryLogs.SingleOrDefaultAsync(
                    item => item.UserId == userId && item.Id == injuryId,
                    cancellationToken)
                .ConfigureAwait(false);
            if (row is null)
            {
                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                return false;
            }

            var episodes = await dbContext.WorkoutInjuryEpisodes.Where(episode => episode.UserId == userId &&
                    episode.InjuryLogId == injuryId && !episode.SourceDeleted)
                .ToListAsync(cancellationToken).ConfigureAwait(false);
            foreach (var episode in episodes) episode.SourceDeleted = true;
            dbContext.WorkoutInjuryLogs.Remove(row);
            // A deleted report must not keep its future sessions hidden: clear the days it removed,
            // or hand them to another injury that still restricts strength work.
            await RestoreDaysSuppressedByDeletedInjuryAsync(userId, injuryId, cancellationToken).ConfigureAwait(false);
            await InvalidatePlanningPreviewsAsync(userId, cancellationToken).ConfigureAwait(false);
            await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }).ConfigureAwait(false);

    /// <summary>
    /// Restores the future workout days that the deleted injury removed, so no day is left removed
    /// for an injury that no longer exists. When another injury still restricts strength work, the
    /// days stay removed and point to that injury instead.
    /// </summary>
    private async Task RestoreDaysSuppressedByDeletedInjuryAsync(Guid userId, Guid injuryId,
        CancellationToken cancellationToken)
    {
        var today = await AccountLocalDateOrUtcAsync(userId, cancellationToken).ConfigureAwait(false);
        var remainingInjuries = await dbContext.WorkoutInjuryLogs.AsNoTracking()
            .Where(item => item.UserId == userId && item.Id != injuryId)
            .Select(item => new { item.Id, item.Status, item.ClearedDate })
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var otherActiveInjuryId = remainingInjuries
            .Where(item => !string.Equals(item.Status, ClearedStatus, StringComparison.OrdinalIgnoreCase) ||
                item.ClearedDate is null || item.ClearedDate > today)
            .OrderBy(item => item.Id)
            .Select(item => (Guid?)item.Id)
            .FirstOrDefault();
        var suppressedDays = await dbContext.WorkoutDays
            .Where(day => day.UserId == userId && day.SafetyInjuryId == injuryId &&
                day.Date != null && day.Date >= today)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        foreach (var day in suppressedDays)
        {
            // A day also removed by an activity safety rule keeps that removal; only its reason changes.
            if (otherActiveInjuryId is { } remainingInjuryId)
            {
                day.SafetyInjuryId = remainingInjuryId;
                continue;
            }

            day.SafetyInjuryId = null;
            if (day.IsRemovedBySafety && day.SafetyActivityTypeId == null)
                day.IsRemovedBySafety = false;
        }
    }

    /// <summary>Today in the account's own zone, falling back to UTC when the account has none, so a delete still finishes.</summary>
    private async Task<DateOnly> AccountLocalDateOrUtcAsync(Guid userId, CancellationToken cancellationToken)
    {
        var zoneId = await dbContext.WorkoutAccountPlanningStates.AsNoTracking()
            .Where(state => state.UserId == userId).Select(state => state.TimeZoneId)
            .SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        var now = timeProvider.GetUtcNow();
        if (string.IsNullOrWhiteSpace(zoneId)) return DateOnly.FromDateTime(now.UtcDateTime);
        try
        {
            return WorkoutAccountCalendarRule.LocalDate(now, TimeZoneInfo.FindSystemTimeZoneById(zoneId));
        }
        catch (TimeZoneNotFoundException)
        {
            return DateOnly.FromDateTime(now.UtcDateTime);
        }
        catch (InvalidTimeZoneException)
        {
            return DateOnly.FromDateTime(now.UtcDateTime);
        }
    }

    /// <summary>Drops any cached planning preview, because a new check-in makes the previous preview wrong.</summary>
    private async Task InvalidatePlanningPreviewsAsync(Guid userId, CancellationToken cancellationToken)
    {
        var proposals = await dbContext.WorkoutPlanProposalsV02
            .Where(item => item.UserId == userId && item.Status == "Proposed" && item.LeaseId != null)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var now = timeProvider.GetUtcNow().UtcDateTime;
        foreach (var proposal in proposals)
        {
            proposal.Status = "Expired";
            proposal.DecidedAtUtc = now;
            proposal.LeaseExpiresAtUtc = now;
            proposal.ConcurrencyVersion++;
        }
    }

    /// <summary>Marks the future strength work the injury rules out.</summary>
    private async Task SuppressFutureStrengthForInjuryAsync(Guid userId, Guid injuryId, Guid? episodeId,
        CancellationToken cancellationToken)
    {
        var activePlanId = await dbContext.WorkoutPlans.AsNoTracking()
            .Where(plan => plan.UserId == userId && plan.IsActive).Select(plan => (Guid?)plan.Id)
            .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (activePlanId is null) return;
        var today = await AccountLocalDateAsync(userId, cancellationToken).ConfigureAwait(false);
        var days = await dbContext.WorkoutDays.Where(day => day.UserId == userId && day.WorkoutPlanId == activePlanId &&
                day.Date >= today && day.WorkoutType == nameof(WorkoutType.Strength) &&
                !dbContext.WorkoutCompletionDayCredits.Any(credit => credit.UserId == userId &&
                    credit.SourceWorkoutLogId != null && dbContext.WorkoutLogs.Any(log =>
                        log.UserId == userId && log.Id == credit.SourceWorkoutLogId && log.WorkoutDayId == day.Id)) &&
                !dbContext.WorkoutSessionLogs.Any(session => session.UserId == userId &&
                    !session.IsDeleted && session.PlannedWorkoutDayId == day.Id && session.CompletedAt != null))
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        if (episodeId is { } observedEpisodeId && days.Count > 0)
        {
            var dayIds = days.Select(day => day.Id).ToArray();
            var prescriptions = await dbContext.WorkoutDayExercises.AsNoTracking()
                .Where(exercise => exercise.UserId == userId && dayIds.Contains(exercise.WorkoutDayId))
                .ToListAsync(cancellationToken).ConfigureAwait(false);
            var alreadyCaptured = await dbContext.WorkoutInjuryPrescriptions.AsNoTracking()
                .Where(item => item.UserId == userId && item.EpisodeId == observedEpisodeId)
                .Select(item => item.OriginalWorkoutDayExerciseId).ToListAsync(cancellationToken).ConfigureAwait(false);
            var exerciseIds = prescriptions.Select(item => item.Id).ToArray();
            var priorSnapshots = await dbContext.WorkoutInjuryPrescriptions.AsNoTracking()
                .Where(item => item.UserId == userId && exerciseIds.Contains(item.OriginalWorkoutDayExerciseId))
                .ToListAsync(cancellationToken).ConfigureAwait(false);
            var priorLinks = await dbContext.WorkoutInjuryPrescriptionLinks.AsNoTracking()
                .Where(item => item.UserId == userId && exerciseIds.Contains(item.WorkoutDayExerciseId))
                .ToListAsync(cancellationToken).ConfigureAwait(false);
            var planSnapshot = await dbContext.WorkoutPlanRevisionsV02.AsNoTracking()
                .Where(item => item.UserId == userId && item.PlanId == activePlanId.Value)
                .OrderBy(item => item.RevisionNumber).Select(item => item.PlanJson)
                .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
            var canonicalOriginals = ReadUnambiguousOriginals(planSnapshot);
            var daysById = days.ToDictionary(day => day.Id);
            var known = alreadyCaptured.ToHashSet();
            foreach (var original in prescriptions.Where(item => !known.Contains(item.Id)))
            {
                var prior = priorSnapshots.Where(item => item.OriginalWorkoutDayExerciseId == original.Id).ToArray();
                var links = priorLinks.Where(item => item.WorkoutDayExerciseId == original.Id).ToArray();
                WorkoutInjuryPrescriptionRecord? source = null;
                if (!canonicalOriginals.Contains(((DayOfWeek)daysById[original.WorkoutDayId].DayOfWeek,
                    original.InjuryOriginalExerciseId ?? original.ExerciseId)))
                    continue;
                // A replacement or inherited identity requires a linked, consistent original snapshot.
                if (original.InjuryOriginalExerciseId is not null ||
                    original.OriginWorkoutDayExerciseId is not null || links.Length > 0)
                {
                    if (original.InjuryOriginalExerciseId is not { } originalId || links.Length == 0 ||
                        links.Any(link => link.OriginalExerciseId != originalId) ||
                        prior.Any(item => item.OriginalExerciseId != originalId) ||
                        !prior.Any(item => links.Any(link => link.InjuryEpisodeId == item.EpisodeId)))
                        continue;
                    source = prior[0];
                    if (prior.Any(item => item.OriginalSets != source.OriginalSets ||
                        item.OriginalOptionalSets != source.OriginalOptionalSets || item.OriginalReps != source.OriginalReps ||
                        item.OriginalDurationSeconds != source.OriginalDurationSeconds ||
                        item.OriginalIsOptional != source.OriginalIsOptional ||
                        item.OriginalIsRemovedByReadiness != source.OriginalIsRemovedByReadiness ||
                        item.OriginalPlanningSlotId != source.OriginalPlanningSlotId ||
                        item.OriginalOriginWorkoutDayExerciseId != source.OriginalOriginWorkoutDayExerciseId))
                        continue;
                }
                dbContext.WorkoutInjuryPrescriptions.Add(new WorkoutInjuryPrescriptionRecord
                {
                    Id = Guid.CreateVersion7(),
                    UserId = userId,
                    EpisodeId = observedEpisodeId,
                    WorkoutDayId = original.WorkoutDayId,
                    OriginalWorkoutDayExerciseId = original.Id,
                    OriginalExerciseId = source?.OriginalExerciseId ?? original.ExerciseId,
                    OriginalPlanningSlotId = source is null ? original.PlanningSlotId : source.OriginalPlanningSlotId,
                    OriginalOriginWorkoutDayExerciseId = source is null ? original.OriginWorkoutDayExerciseId : source.OriginalOriginWorkoutDayExerciseId,
                    OriginalSets = source?.OriginalSets ?? original.Sets,
                    OriginalOptionalSets = source?.OriginalOptionalSets ?? original.OptionalSets,
                    OriginalReps = source?.OriginalReps ?? original.Reps,
                    OriginalDurationSeconds = source is null ? original.DurationSeconds : source.OriginalDurationSeconds,
                    OriginalIsOptional = source?.OriginalIsOptional ?? original.IsOptional,
                    OriginalIsRemovedByReadiness = source?.OriginalIsRemovedByReadiness ?? original.IsRemovedByReadiness
                });
            }
        }
        // The injury no longer removes whole days. Its exercises are swapped or skipped one by one at planning time.
        foreach (var day in days) day.SafetyInjuryId ??= injuryId;
        await LinkKnownAffectedPrescriptionsAsync(userId, activePlanId.Value, days, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>Links the prescriptions the injury is known to affect.</summary>
    private async Task LinkKnownAffectedPrescriptionsAsync(Guid userId, Guid planId,
        IReadOnlyList<WorkoutDayRecord> suppressedDays, CancellationToken cancellationToken)
    {
        var snapshot = await dbContext.WorkoutPlanRevisionsV02.AsNoTracking()
            .Where(revision => revision.UserId == userId && revision.PlanId == planId)
            .OrderBy(revision => revision.RevisionNumber).Select(revision => revision.PlanJson)
            .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        var originals = ReadUnambiguousOriginals(snapshot);
        if (originals.Count == 0) return;
        var dayIds = suppressedDays.Select(day => day.Id).ToArray();
        var protectedDayIds = (await dbContext.WorkoutLogs.AsNoTracking()
            .Where(log => log.UserId == userId && dayIds.Contains(log.WorkoutDayId))
            .Select(log => log.WorkoutDayId).ToArrayAsync(cancellationToken).ConfigureAwait(false))
            .Concat(await dbContext.WorkoutSessionLogs.AsNoTracking()
                .Where(session => session.UserId == userId && session.PlannedWorkoutDayId != null &&
                    dayIds.Contains(session.PlannedWorkoutDayId.Value))
                .Select(session => session.PlannedWorkoutDayId!.Value).ToArrayAsync(cancellationToken).ConfigureAwait(false))
            .ToHashSet();
        var daysById = suppressedDays.Where(day => !protectedDayIds.Contains(day.Id)).ToDictionary(day => day.Id);
        var unloggedDayIds = daysById.Keys.ToArray();
        var exercises = await dbContext.WorkoutDayExercises.Where(exercise => exercise.UserId == userId &&
                unloggedDayIds.Contains(exercise.WorkoutDayId) &&
                !dbContext.WorkoutExerciseLogs.Any(log => log.UserId == userId && log.WorkoutDayExerciseId == exercise.Id))
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        if (exercises.Count == 0) return;
        // Each original is read in the space of its own slot. A legacy public id with no proven definition is skipped.
        var exerciseIdentity = await ExerciseIdentityLoader.LoadAsync(dbContext, cancellationToken).ConfigureAwait(false);
        var definitionOf = exercises.ToDictionary(exercise => exercise.Id, exercise =>
            WorkoutDayExerciseIdSpace.DefinitionIdOf(exerciseIdentity, exercise.PlanningTemplateId, exercise.PlanningSlotId,
                exercise.InjuryOriginalExerciseId ?? exercise.ExerciseId));
        var definitionIds = definitionOf.Values.Where(id => id is not null).Select(id => id!.Value).Distinct().ToArray();
        // The caller already holds the account lock; retain the catalog lock until commit.
        await PlanningCatalogFingerprint.LockCatalogAsync(dbContext, cancellationToken).ConfigureAwait(false);
        var definitions = await dbContext.WorkoutExerciseDefinitions.AsNoTracking()
            .Where(definition => definitionIds.Contains(definition.Id)).ToListAsync(cancellationToken).ConfigureAwait(false);
        var reviewed = definitions.Where(definition => WorkoutExerciseV020CatalogMapper.Map(definition).MetadataGaps.Count == 0)
            .ToDictionary(definition => definition.Id);
        var episodes = await dbContext.WorkoutInjuryEpisodes.Where(episode => episode.UserId == userId &&
                episode.ClearedOn == null && !episode.SourceDeleted)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        episodes.AddRange(dbContext.ChangeTracker.Entries<WorkoutInjuryEpisodeRecord>()
            .Where(entry => entry.State == EntityState.Added && entry.Entity.UserId == userId)
            .Select(entry => entry.Entity));
        episodes = episodes.Where(episode => !episode.SourceDeleted && episode.ClearedOn is null)
            .DistinctBy(episode => episode.Id).ToList();
        var ambiguousSources = episodes.GroupBy(episode => episode.InjuryLogId)
            .Where(group => group.Count() != 1).Select(group => group.Key).ToHashSet();
        var exerciseIds = exercises.Select(exercise => exercise.Id).ToArray();
        var existingLinks = await dbContext.WorkoutInjuryPrescriptionLinks.AsNoTracking()
            .Where(link => link.UserId == userId && exerciseIds.Contains(link.WorkoutDayExerciseId))
            .Select(link => new { link.WorkoutDayExerciseId, link.InjuryEpisodeId }).ToListAsync(cancellationToken).ConfigureAwait(false);
        foreach (var exercise in exercises)
        {
            var originalId = exercise.InjuryOriginalExerciseId ?? exercise.ExerciseId;
            var day = daysById[exercise.WorkoutDayId];
            if (definitionOf[exercise.Id] is not { } definitionId ||
                // The stored proposal names definition ids, so the proof is checked in definition space.
                !originals.Contains(((DayOfWeek)day.DayOfWeek, definitionId)) ||
                exercises.Count(other => other.WorkoutDayId == day.Id && definitionOf[other.Id] == definitionId) != 1 ||
                !reviewed.TryGetValue(definitionId, out var definition)) continue;
            foreach (var episode in episodes.Where(episode => !ambiguousSources.Contains(episode.InjuryLogId) &&
                (definition.Contraindications & (InjuryFlag)episode.SiteFlag) != InjuryFlag.None))
            {
                if (existingLinks.Any(link => link.WorkoutDayExerciseId == exercise.Id && link.InjuryEpisodeId == episode.Id)) continue;
                exercise.InjuryOriginalExerciseId = originalId;
                dbContext.WorkoutInjuryPrescriptionLinks.Add(new WorkoutInjuryPrescriptionLinkRecord
                {
                    Id = Guid.NewGuid(),
                    UserId = userId,
                    WorkoutDayExerciseId = exercise.Id,
                    InjuryEpisodeId = episode.Id,
                    OriginalExerciseId = originalId
                });
            }
        }
    }

    /// <summary>The exercises already omitted for a weekday, so a second injury report does not omit the same slot twice.</summary>
    private static HashSet<(DayOfWeek Weekday, int ExerciseId)> ReadUnambiguousOriginals(string? json)
    {
        var result = new HashSet<(DayOfWeek, int)>();
        if (string.IsNullOrWhiteSpace(json)) return result;
        try
        {
            using var document = JsonDocument.Parse(json);
            if (!document.RootElement.TryGetProperty("proposal", out var proposal) ||
                !proposal.TryGetProperty("sessions", out var sessions) || sessions.ValueKind != JsonValueKind.Array ||
                !document.RootElement.TryGetProperty("weekdayAssignments", out var assignments) ||
                assignments.ValueKind != JsonValueKind.Array) return result;
            var assignmentList = new List<(int Session, DayOfWeek Weekday)>();
            foreach (var assignment in assignments.EnumerateArray())
            {
                if (!assignment.TryGetProperty("sessionIndex", out var index) || index.ValueKind != JsonValueKind.Number || !index.TryGetInt32(out var session) ||
                    !assignment.TryGetProperty("weekday", out var weekday) || weekday.ValueKind != JsonValueKind.Number || !weekday.TryGetInt32(out var day) ||
                    !Enum.IsDefined(typeof(DayOfWeek), day)) return [];
                assignmentList.Add((session, (DayOfWeek)day));
            }
            foreach (var session in sessions.EnumerateArray())
            {
                if (session.ValueKind != JsonValueKind.Object || !session.TryGetProperty("sessionIndex", out var index) ||
                    index.ValueKind != JsonValueKind.Number || !index.TryGetInt32(out _) ||
                    !session.TryGetProperty("slots", out var slots) || slots.ValueKind != JsonValueKind.Array) return [];
                foreach (var slot in slots.EnumerateArray())
                    if (slot.ValueKind != JsonValueKind.Object || !slot.TryGetProperty("exerciseId", out var id) ||
                        (id.ValueKind != JsonValueKind.Null &&
                         (id.ValueKind != JsonValueKind.Number || !id.TryGetInt32(out _)))) return [];
            }
            foreach (var assignment in assignmentList)
            {
                if (assignmentList.Count(item => item.Session == assignment.Session || item.Weekday == assignment.Weekday) != 1) continue;
                var matchingSessions = sessions.EnumerateArray().Where(session =>
                    session.ValueKind == JsonValueKind.Object && session.TryGetProperty("sessionIndex", out var index) && index.ValueKind == JsonValueKind.Number && index.TryGetInt32(out var value) &&
                    value == assignment.Session).ToArray();
                if (matchingSessions.Length != 1 || !matchingSessions[0].TryGetProperty("slots", out var slots) ||
                    slots.ValueKind != JsonValueKind.Array) continue;
                var ids = new List<int>();
                foreach (var slot in slots.EnumerateArray())
                    if (slot.ValueKind == JsonValueKind.Object && slot.TryGetProperty("exerciseId", out var id) && id.ValueKind == JsonValueKind.Number && id.TryGetInt32(out var value)) ids.Add(value);
                foreach (var id in ids.Where(id => ids.Count(candidate => candidate == id) == 1))
                    result.Add((assignment.Weekday, id));
            }
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException)
        {
            Trace.WriteLine($"PostgresCheckInAndInjuryStore: failed to parse plan revision JSON ({exception.GetType().Name}).");
            return [];
        }
        return result;
    }

    /// <summary>Today in the account's own zone, failing closed when no valid timezone is established.</summary>
    private async Task<DateOnly> AccountLocalDateAsync(Guid userId, CancellationToken cancellationToken)
    {
        var zoneId = await dbContext.WorkoutAccountPlanningStates.AsNoTracking()
            .Where(state => state.UserId == userId).Select(state => state.TimeZoneId)
            .SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(zoneId))
            throw new InvalidOperationException("Establish the account timezone before changing an injury.");
        try
        {
            return WorkoutAccountCalendarRule.LocalDate(timeProvider.GetUtcNow(), TimeZoneInfo.FindSystemTimeZoneById(zoneId));
        }
        catch (Exception exception) when (exception is TimeZoneNotFoundException or InvalidTimeZoneException)
        {
            throw new InvalidOperationException("Establish the account timezone before changing an injury.");
        }
    }

    /// <summary>Maps a stored readiness row onto a check-in record.</summary>
    private static DailyCheckInRecord MapCheckIn(DailyReadinessLogRecord row) =>
        new(
            row.Id,
            row.Date,
            row.SleepHours,
            row.Sleep3dAvg,
            row.StepsYesterday,
            row.Steps7dAvg,
            row.Energy,
            row.Pain,
            row.Bloating,
            row.WeightKg,
            row.SleepQuality,
            row.PreviousDayLoad,
            row.ReadinessScore,
            row.ReadinessTier.ToString(),
            row.Phase,
            row.PlanningSleepQuality,
            row.PlanningStress,
            row.PlanningTimeZoneId,
            row.PlanningRecordedAtUtc is { } recorded ? new DateTimeOffset(DateTime.SpecifyKind(recorded, DateTimeKind.Utc)) : null,
            row.PlanningRevision,
            row.PlanningFatigue);

    /// <summary>Maps a stored injury row onto an injury record.</summary>
    private static InjuryObservationRecord MapInjury(WorkoutInjuryLogRecord row) =>
        new(
            row.Id,
            row.SiteFlag,
            row.Status,
            row.Since,
            row.Pain,
            row.Date,
            !string.Equals(row.Status, ClearedStatus, StringComparison.OrdinalIgnoreCase),
            InjuryObservationRule.TryNormalizeWorseningTrigger(row.WorseningTrigger, out var worsening)
                ? worsening
                : InjuryWorseningTrigger.NotAnswered,
            row.ClinicianAdvisedAvoid,
            row.ReportedAtUtc is { } reported && !string.Equals(row.Status, ClearedStatus, StringComparison.OrdinalIgnoreCase)
                ? new DateTimeOffset(DateTime.SpecifyKind(reported, DateTimeKind.Utc)).AddHours(
                    MuscleCuties.Core.Domain.Workout.Planning.V2.WorkoutPolicyV2.PainReassessmentHours) : null);

    /// <summary>The cycle phase for its stored value, or unknown.</summary>
    private static CyclePhase TryParsePhase(string? phase) =>
        Enum.TryParse<CyclePhase>(phase, ignoreCase: true, out var parsed) && Enum.IsDefined(parsed)
            ? parsed
            : CyclePhase.Unknown;

    /// <summary>Takes a row lock on the record id to serialize writes.</summary>
    private Task<int> LockRecordIdAsync(Guid id, CancellationToken cancellationToken) =>
        dbContext.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(hashtextextended({id.ToString("D")}, 0))",
            cancellationToken);

    /// <summary>True when the update failed because the id already exists.</summary>
    private static bool IsUniqueIdCollision(DbUpdateException exception) =>
        exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation };
}
