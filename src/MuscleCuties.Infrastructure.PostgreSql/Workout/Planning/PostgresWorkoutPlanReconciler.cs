using System.Diagnostics;
using System.Text.Json;
using MuscleCuties.Core.Domain.Workout.Planning;
using MuscleCuties.Infrastructure.PostgreSql.Workout.ActiveSession;
using MuscleCuties.UseCases.Features.Profile.WorkoutPreferences;
using MuscleCuties.UseCases.Features.Workout.Contracts;

namespace MuscleCuties.Infrastructure.PostgreSql.Workout.Planning;

/// <summary>Applies eligible promotion revisions under a tenant transaction and account lock.</summary>
public sealed class PostgresWorkoutPlanReconciler(PostgresDbContext context) : IWorkoutPlanReconciler
{
    private const int RequiredCurrentStrengthStyleCount = 1;
    private const string FeasibleStatus = "Feasible";
    private const string AcceptedStatus = "Accepted";
    private static readonly JsonSerializerOptions JsonOptions = WorkoutPlanningJson.Create();
    private static readonly JsonSerializerOptions RollingJson = new(JsonSerializerDefaults.Web);

    /// <summary>Brings the plan back in step with the rules and the catalogs, reporting what it changed.</summary>
    public async Task<WorkoutReconciliationOutcome> ReconcileAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        if (userId == Guid.Empty) throw new ArgumentException("An account is required.", nameof(userId));
        return await context.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            context.ChangeTracker.Clear();
            await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            await PostgresTenantContext.SetForCurrentTransactionAsync(context, userId, cancellationToken).ConfigureAwait(false);
            await WorkoutSessionAccountLock.AcquireAsync(context, userId, cancellationToken).ConfigureAwait(false);
            var outcome = await ReconcileInCurrentTransactionAsync(userId, cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return outcome;
        }).ConfigureAwait(false);
    }

    // Caller owns the tenant transaction and account lock.
    /// <summary>The same reconciliation inside the caller's transaction, so an apply and its reconcile commit together.</summary>
    internal async Task<WorkoutReconciliationOutcome> ReconcileInCurrentTransactionAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var state = await context.WorkoutAccountPlanningStates.SingleOrDefaultAsync(row => row.UserId == userId,
            cancellationToken).ConfigureAwait(false);
        if (state is null || (!state.PromotionPending && !state.SafetyRegenerationPending))
            return WorkoutReconciliationOutcome.Completed;
        if (state.TimeZoneId is null) return WorkoutReconciliationOutcome.NeedsReview;
        var now = DateTimeOffset.UtcNow;
        if (await WorkoutSessionAccountLock.HasActivePreviewAsync(context, userId, now.UtcDateTime, cancellationToken).ConfigureAwait(false))
            return WorkoutReconciliationOutcome.Deferred;
        TimeZoneInfo zone;
        try { zone = TimeZoneInfo.FindSystemTimeZoneById(state.TimeZoneId); }
        catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException) { return WorkoutReconciliationOutcome.NeedsReview; }
        var today = WorkoutAccountCalendarRule.LocalDate(now, zone);
        var injuries = await context.WorkoutInjuryLogs.AsNoTracking().Where(row => row.UserId == userId)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        // Episodes whose report was deleted stay only as history; they no longer restrict the plan,
        // so a deleted report must not leave the safety regeneration waiting for review.
        var hasInjuryHistory = state.SafetyRegenerationPending &&
            (injuries.Count > 0 || await context.WorkoutInjuryEpisodes.AsNoTracking()
                .AnyAsync(episode => episode.UserId == userId && !episode.SourceDeleted,
                    cancellationToken).ConfigureAwait(false));
        if (injuries.Any(injury => (string.Equals(injury.Status, "Cleared", StringComparison.OrdinalIgnoreCase) &&
                (injury.ClearedDate is null || injury.ClearedDate > today)) ||
            (!string.Equals(injury.Status, "Cleared", StringComparison.OrdinalIgnoreCase) &&
             !string.Equals(injury.Status, "Acute", StringComparison.OrdinalIgnoreCase) &&
             !string.Equals(injury.Status, "Recovering", StringComparison.OrdinalIgnoreCase))))
            return WorkoutReconciliationOutcome.NeedsReview;
        var activePlanId = await context.WorkoutPlans.AsNoTracking()
            .Where(row => row.UserId == userId && row.IsActive).OrderByDescending(row => row.CreatedAt)
            .Select(row => (Guid?)row.Id).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (activePlanId is null) return WorkoutReconciliationOutcome.NeedsReview;
        var rollingLatest = await context.WorkoutPlanSnapshots.AsNoTracking()
            .Where(row => row.UserId == userId && row.PlanId == activePlanId.Value &&
                row.DecisionJson != null && row.DecisionJson != "")
            .OrderByDescending(row => row.CreatedAtUtc).ThenByDescending(row => row.Version).ThenByDescending(row => row.Id)
            .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (rollingLatest is not null)
        {
            var rollingSnapshot = await new PostgresRollingPlanSource(context)
                .LoadInCurrentTransactionAsync(userId, cancellationToken).ConfigureAwait(false);
            if (rollingSnapshot is not null)
            {
                var rollingInput = RollingPlanInputFactory.FromSnapshot(userId, rollingSnapshot.TimeZoneId,
                    rollingSnapshot);
                var rollingDecision = WorkoutRollingPlanRule.Evaluate(rollingInput);
                if (rollingDecision.Outcome == RollingPlanOutcome.Adapted &&
                    rollingDecision.ReasonCodes.Contains(RollingPlanReason.MissedPriorityCarried))
                {
                    var days = await context.WorkoutDays
                        .Where(row => row.UserId == userId && row.WorkoutPlanId == activePlanId.Value)
                        .OrderBy(row => row.Date).ThenBy(row => row.DayOrder).ThenBy(row => row.Id)
                        .ToListAsync(cancellationToken).ConfigureAwait(false);
                    var byId = days.ToDictionary(row => row.Id);
                    foreach (var occurrence in rollingDecision.Occurrences.Where(item =>
                                 item.OccurrenceId is not null &&
                                 item.Action is RollingOccurrenceAction.Move or RollingOccurrenceAction.CarryPriority or
                                     RollingOccurrenceAction.Reschedule))
                    {
                        if (!byId.TryGetValue(occurrence.OccurrenceId!.Value, out var day)) continue;
                        day.Date = occurrence.LocalDate;
                        day.DayOfWeek = (int)occurrence.LocalDate.DayOfWeek;
                        day.WeekIndex = Math.Max(0, day.WeekIndex);
                    }
                    context.WorkoutPlanSnapshots.Add(new WorkoutPlanSnapshotRecord
                    {
                        Id = Guid.NewGuid(),
                        UserId = userId,
                        PlanId = activePlanId.Value,
                        RevisionId = Guid.NewGuid(),
                        Version = checked(rollingLatest.Version + 1),
                        Fingerprint = rollingDecision.Fingerprint,
                        DecisionJson = JsonSerializer.Serialize(rollingDecision, RollingJson),
                        CreatedAtUtc = now.UtcDateTime
                    });
                    state.PromotionPending = false;
                    if (!rollingDecision.RequiresSafetyReview) state.SafetyRegenerationPending = false;
                    await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                    return WorkoutReconciliationOutcome.Completed;
                }
            }
        }
        var acceptance = new PostgresAcceptStrengthPlanProposalStoreV020(context);
        var activeSessions = await acceptance.InspectPromotionActiveSessionsAsync(userId, activePlanId.Value, cancellationToken).ConfigureAwait(false);
        if (!activeSessions.Proven || (activeSessions.Any && (state.SafetyRegenerationPending || !state.PromotionPending)))
            return WorkoutReconciliationOutcome.Deferred;
        var styleIds = await context.WorkoutDays.AsNoTracking()
            .Where(row => row.UserId == userId && row.WorkoutPlanId == activePlanId && row.ActivityTypeId != null)
            .Select(row => row.ActivityTypeId!.Value).Distinct().ToArrayAsync(cancellationToken).ConfigureAwait(false);
        var styles = styleIds.Where(id => Enum.IsDefined((WorkoutActivityType)id) &&
            StrengthStyleSelectionRule.IsStrengthStyle((WorkoutActivityType)id)).ToArray();
        var profile = await context.UserProfiles.AsNoTracking().SingleOrDefaultAsync(row => row.UserId == userId,
            cancellationToken).ConfigureAwait(false);
        if (profile is null || !Enum.TryParse<Equipment>(profile.EquipmentLevel, true, out var equipment) || !Enum.IsDefined(equipment)) return WorkoutReconciliationOutcome.NeedsReview;
        var revision = await context.WorkoutPlanRevisionsV02.AsNoTracking()
            .Where(row => row.UserId == userId && row.PlanId == activePlanId)
            .OrderByDescending(row => row.RevisionNumber).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (revision is null) return WorkoutReconciliationOutcome.NeedsReview;
        if (string.IsNullOrWhiteSpace(revision.InputSnapshotJson)) return WorkoutReconciliationOutcome.NeedsReview;
        AppliedInput? input;
        try { input = JsonSerializer.Deserialize<AppliedInput>(revision.InputSnapshotJson, JsonOptions); }
        catch (JsonException ex)
        {
            Trace.WriteLine($"PostgresWorkoutPlanReconciler: failed to deserialize AppliedInput ({ex.GetType().Name}).");
            return WorkoutReconciliationOutcome.NeedsReview;
        }
        var previous = input?.Request;
        var draft = previous?.DraftPreferences;
        if (draft is null || previous!.WarmupMinutes is null || previous.CooldownMinutes is null ||
            !WorkoutPreferencesRule.IsValid(draft.ActivityTypes, draft.AvailableWeekdays,
                draft.ActivitySessionDurationsMinutes, draft.RequestedSessionsPerWeek) ||
            !WorkoutPreferencesRule.IsValidEquipmentLevel(draft.EquipmentLevel)) return WorkoutReconciliationOutcome.NeedsReview;
        if (styles.Length == 0 && await context.Set<WorkoutInjuryOmittedSlotRecord>().AsNoTracking().AnyAsync(row =>
                row.UserId == userId && row.PlanId == activePlanId && row.ScheduledDate >= today, cancellationToken).ConfigureAwait(false))
        {
            if (!Enum.IsDefined(previous.Activity)) return WorkoutReconciliationOutcome.NeedsReview;
            var previousStyle = WorkoutActivityContractMapper.ToCore(previous.Activity);
            if (StrengthStyleSelectionRule.IsStrengthStyle(previousStyle)) styles = [(int)previousStyle];
        }
        if (styles.Length != RequiredCurrentStrengthStyleCount) return WorkoutReconciliationOutcome.NeedsReview;
        var style = (WorkoutActivityType)styles[0];

        // Catalog serialization is needed only after account state proves this read can publish a plan.
        await PlanningCatalogFingerprint.LockCatalogAsync(context, cancellationToken).ConfigureAwait(false);
        var source = await new PostgresStrengthPlanPreviewSourceV020(context)
            .LoadInCurrentTransactionAsync(userId, cancellationToken).ConfigureAwait(false);
        if (source is null || source.ActivePlanId != activePlanId || source.ActiveRevisionId != revision.Id ||
            source.SavedAnswers is null || source.ProfileVersion is null || source.SelectedActivityTypes is null ||
            source.AvailableWeekdays is null || source.ActivitySessionDurationsMinutes is null ||
            source.RequestedSessionsPerWeek is null || source.ExcludedExerciseIds is null ||
            !source.SelectedActivityTypes.Contains((int)style) || !MatchesAppliedPreferences(draft, source, equipment))
            return WorkoutReconciliationOutcome.NeedsReview;
        // Confirmations belong to the accepted catalog evidence, never to a newly loaded catalog.
        // The full fingerprint deliberately invalidates reuse on any catalog/preference change.
        var acceptedProposal = await context.WorkoutPlanProposalsV02.AsNoTracking()
            .SingleOrDefaultAsync(row => row.UserId == userId && row.Id == revision.SourceProposalId &&
                row.PlanId == activePlanId && row.Status == "Accepted", cancellationToken).ConfigureAwait(false);
        if (acceptedProposal is null) return WorkoutReconciliationOutcome.NeedsReview;
        if (string.IsNullOrWhiteSpace(acceptedProposal.ProposalJson)) return WorkoutReconciliationOutcome.NeedsReview;
        AppliedCatalogEvidence? acceptedEvidence;
        try { acceptedEvidence = JsonSerializer.Deserialize<AppliedCatalogEvidence>(acceptedProposal.ProposalJson, JsonOptions); }
        catch (JsonException ex)
        {
            Trace.WriteLine($"PostgresWorkoutPlanReconciler: failed to deserialize AppliedCatalogEvidence ({ex.GetType().Name}).");
            return WorkoutReconciliationOutcome.NeedsReview;
        }
        if (string.IsNullOrWhiteSpace(acceptedEvidence?.SourceCatalogFingerprint) ||
            acceptedEvidence.SourceCatalogFingerprint != source.CatalogFingerprint)
            return WorkoutReconciliationOutcome.NeedsReview;

        var completedToday = await context.WorkoutCompletionDayCredits.AsNoTracking()
            .AnyAsync(row => row.UserId == userId && row.LocalDate == today, cancellationToken).ConfigureAwait(false);

        var styleDto = WorkoutActivityContractMapper.ToDto(style);
        var request = new StrengthPlanPreviewRequestV020(styleDto, today, previous.ActivityHistory,
            AcknowledgedSubstitutionPairKeys: previous.AcknowledgedSubstitutionPairKeys,
            WarmupMinutes: previous.WarmupMinutes, CooldownMinutes: previous.CooldownMinutes)
        {
            DraftPreferences = draft,
            ExplicitStrengthStyleChoice = styleDto
        };
        var preview = GenerationPlanV2Mapper.ForCanonicalUse(
            PreviewStrengthPlanV020UseCase.EvaluateAutomaticLoadedSource(userId, request, source, styleDto),
            source.ExerciseIdentity);
        var hasStrengthContent = preview.Sessions.Count > 0 && preview.Sessions.All(session =>
            session.Slots.Any(slot => slot.ExerciseId.HasValue));
        if (preview.Status != FeasibleStatus || !hasStrengthContent ||
            preview.EffectiveActivityTypeId != (int)style ||
            preview.MixedActivitySchedule?.Sessions is not { Count: > 0 })
            return WorkoutReconciliationOutcome.NeedsReview;
        var manualCompletedToday = await context.WorkoutLogs.AsNoTracking().AnyAsync(log =>
            log.UserId == userId && log.PlannedSessionId == null && log.Date == today &&
            log.CompletionPercent >= 100 && context.WorkoutDays.Any(day => day.UserId == userId &&
                day.Id == log.WorkoutDayId && day.WorkoutType != nameof(WorkoutType.Rest)), cancellationToken)
            .ConfigureAwait(false);
        manualCompletedToday |= await context.WorkoutSessionLogs.AsNoTracking().AnyAsync(session =>
            session.UserId == userId && !session.IsDeleted && session.PlannedWorkoutDayId == null &&
            session.UnplannedActivityType != null && session.UnplannedCompletionLocalDate == today &&
            session.UnplannedCompletionTimeZoneId != null && session.UnplannedCompletionTimeZoneVersion != null &&
            session.CompletedAt != null, cancellationToken).ConfigureAwait(false);
        int? sameDayStartOrder = null;
        if (state.PromotionPending && !state.SafetyRegenerationPending && (completedToday || activeSessions.Any) && !manualCompletedToday)
            sameDayStartOrder = await acceptance.FindProvenSameDayPromotionOrderAsync(userId, activePlanId.Value,
                today, preview.MixedActivitySchedule.Sessions, cancellationToken).ConfigureAwait(false);
        var eligibleStart = WorkoutPlanStartDateRule.FindNextEligibleDate(now, zone,
            source.AvailableWeekdays, completedToday || manualCompletedToday);
        var start = state.SafetyRegenerationPending ? eligibleStart :
            await acceptance.FindNextScheduledDateAsync(userId, activePlanId.Value, today,
                ((completedToday || activeSessions.Any) && sameDayStartOrder is null) || manualCompletedToday, cancellationToken)
                .ConfigureAwait(false) ?? eligibleStart;
        if (start is null || !source.AvailableWeekdays.Contains(start.Value.DayOfWeek))
            return WorkoutReconciliationOutcome.NeedsReview;
        var activeInjuries = injuries.Any(injury => !string.Equals(injury.Status, "Cleared", StringComparison.OrdinalIgnoreCase));
        var replacement = hasInjuryHistory && activeInjuries
            ? await AutomaticInjuryProvenance.LoadAsync(context, userId, activePlanId.Value, start.Value,
                preview.Sessions, source, cancellationToken).ConfigureAwait(false)
            : null;
        if (activeInjuries && replacement is null) return WorkoutReconciliationOutcome.NeedsReview;
        var deferredOmissions = new List<WorkoutInjuryOmittedSlotRecord>();
        var restoration = hasInjuryHistory && !activeInjuries
            ? await PrepareExactRestorationAsync(userId, activePlanId.Value, start.Value, preview, source, deferredOmissions, cancellationToken).ConfigureAwait(false)
            : [];
        if (restoration is null)
        {
            if (!await ProveNoRestorationNeededAsync(userId, activePlanId.Value, start.Value, preview, source,
                    cancellationToken).ConfigureAwait(false)) return WorkoutReconciliationOutcome.NeedsReview;
            restoration = [];
        }
        if (deferredOmissions.Count > 0 && restoration.Count == 0 &&
            !await context.WorkoutDays.AsNoTracking().AnyAsync(day => day.UserId == userId &&
                day.WorkoutPlanId == activePlanId && day.Date >= start && day.IsRemovedBySafety, cancellationToken).ConfigureAwait(false))
            return WorkoutReconciliationOutcome.Deferred;
        if (restoration.Count > 0 && restoration.All(item => item.TargetExerciseId != item.ExerciseId ||
                item.TargetSets != item.Sets || item.TargetReps != item.Reps) &&
            await ConservativeRestorationAlreadyAppliedAsync(userId, activePlanId.Value, start.Value, restoration, cancellationToken).ConfigureAwait(false))
            return WorkoutReconciliationOutcome.Deferred;
        var transaction = context.Database.CurrentTransaction ?? throw new InvalidOperationException("A planning transaction is required.");
        const string restorationSavepoint = "injury_restoration";
        await transaction.CreateSavepointAsync(restorationSavepoint, cancellationToken).ConfigureAwait(false);
        var saved = await new PostgresStrengthPlanProposalStoreV020(context).SaveInCurrentTransactionAsync(userId,
            request, preview, cancellationToken, automaticOrigin: true, automaticStartDate: start).ConfigureAwait(false);
        var result = await acceptance.AcceptInCurrentTransactionAsync(userId,
            new AcceptStrengthPlanProposalRequestV020(saved.ProposalId),
            PostgresAcceptStrengthPlanProposalStoreV020.AcceptanceOrigin.Automatic, cancellationToken,
            injuryProvenanceValidated: hasInjuryHistory).ConfigureAwait(false);
        if (result.Status != AcceptedStatus)
        {
            await transaction.RollbackToSavepointAsync(restorationSavepoint, cancellationToken).ConfigureAwait(false);
            context.ChangeTracker.Clear();
            return WorkoutReconciliationOutcome.NeedsReview;
        }
        if ((restoration.Count > 0 || replacement is not null || deferredOmissions.Count > 0) && (result.PlanId is not { } newPlan ||
            (restoration.Count > 0 && !await ApplyExactRestorationAsync(userId, newPlan, restoration, cancellationToken).ConfigureAwait(false)) ||
            (replacement is not null && !await ApplyActiveReplacementsAsync(userId, newPlan, replacement, cancellationToken).ConfigureAwait(false)) ||
            (deferredOmissions.Count > 0 && !await TransferDeferredOmissionsAsync(userId, newPlan, deferredOmissions, cancellationToken).ConfigureAwait(false))))
        {
            await transaction.RollbackToSavepointAsync(restorationSavepoint, cancellationToken).ConfigureAwait(false);
            context.ChangeTracker.Clear();
            return WorkoutReconciliationOutcome.NeedsReview;
        }
        if (result.PlanId is { } offerPlan && result.RevisionId is { } offerRevision)
        {
            var fittingStyles = new List<int>();
            foreach (var selectedStyleId in source.SelectedActivityTypes.Where(id =>
                         Enum.IsDefined((WorkoutActivityType)id) &&
                         StrengthStyleSelectionRule.IsStrengthStyle((WorkoutActivityType)id)).Distinct())
            {
                var selectedStyle = WorkoutActivityContractMapper.ToDto((WorkoutActivityType)selectedStyleId);
                var candidate = GenerationPlanV2Mapper.ForCanonicalUse(
                    PreviewStrengthPlanV020UseCase.EvaluateAutomaticLoadedSource(userId,
                        request with { Activity = selectedStyle, ExplicitStrengthStyleChoice = selectedStyle }, source, selectedStyle),
                    source.ExerciseIdentity);
                if (candidate.Status == FeasibleStatus && candidate.EffectiveActivityTypeId == selectedStyleId &&
                    !candidate.RequiresReducedVolumeAcknowledgment &&
                    candidate.Sessions.Any(session => session.Slots.Any(slot => slot.ExerciseId.HasValue)))
                    fittingStyles.Add(selectedStyleId);
            }
            await new PostgresStrengthStyleOfferStore(context).CreateInCurrentTransactionAsync(userId,
                offerPlan, offerRevision, (int)style, fittingStyles, cancellationToken).ConfigureAwait(false);
        }
        state.PromotionPending = false;
        state.SafetyRegenerationPending = deferredOmissions.Count > 0 || restoration.Any(item =>
            item.TargetExerciseId != item.ExerciseId || item.TargetSets != item.Sets || item.TargetReps != item.Reps);
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return WorkoutReconciliationOutcome.Completed;
    }

    /// <summary>A slot the reconciler can restore exactly, identified by the day and slot it came from.</summary>
    private sealed record ExactRestoration(DayOfWeek Weekday, string Template, string Version, int SessionIndex,
        string Slot, int ExerciseId, int TargetExerciseId, int Sets, int Reps, int TargetSets, int TargetReps, bool OriginallyOptional,
        IReadOnlyDictionary<DateOnly, Guid> OriginsByDate,
        IReadOnlyList<Guid> EpisodeIds, IReadOnlyList<InjuryRestorationEpisode> Episodes);

    /// <summary>True when the conservative restoration was already applied.</summary>
    private async Task<bool> ConservativeRestorationAlreadyAppliedAsync(Guid userId, Guid planId, DateOnly start,
        IReadOnlyCollection<ExactRestoration> restorations, CancellationToken ct)
    {
        var days = await context.WorkoutDays.AsNoTracking().Where(day => day.UserId == userId && day.WorkoutPlanId == planId &&
            day.Date >= start).ToListAsync(ct).ConfigureAwait(false);
        if (days.Any(day => day.IsRemovedBySafety)) return false;
        var ids = days.Select(day => day.Id).ToArray();
        var exercises = await context.WorkoutDayExercises.AsNoTracking().Where(row => row.UserId == userId &&
            ids.Contains(row.WorkoutDayId)).ToListAsync(ct).ConfigureAwait(false);
        return restorations.All(item =>
        {
            var relevantDays = days.Where(day => day.Date!.Value.DayOfWeek == item.Weekday &&
                day.WorkoutType == nameof(WorkoutType.Strength)).ToArray();
            return relevantDays.Length > 0 && relevantDays.All(day =>
            {
                var matches = exercises.Where(row => row.WorkoutDayId == day.Id && row.PlanningTemplateId == item.Template &&
                    row.PlanningTemplateVersion == item.Version && row.PlanningSessionIndex == item.SessionIndex &&
                    row.PlanningSlotId == item.Slot).ToArray();
                return matches.Length == 1 && matches[0].ExerciseId == item.TargetExerciseId &&
                    matches[0].Sets <= item.TargetSets && matches[0].Reps == item.TargetReps && matches[0].IsOptional &&
                    matches[0].InjuryOriginalExerciseId == item.ExerciseId;
            });
        });
    }

    // No lineage transfer is needed only when both old and proposed prescriptions
    // are proven unrelated to every explicitly cleared episode.
    /// <summary>True when the plan provably needs no restoration.</summary>
    private async Task<bool> ProveNoRestorationNeededAsync(Guid userId, Guid planId, DateOnly start,
        StrengthPlanPreviewResponseV020 preview, StrengthPlanPreviewSourceV020 source, CancellationToken ct)
    {
        if (await context.Set<WorkoutInjuryOmittedSlotRecord>().AsNoTracking().AnyAsync(row =>
                row.UserId == userId && row.PlanId == planId && row.ScheduledDate >= start, ct).ConfigureAwait(false)) return false;
        var logs = await context.WorkoutInjuryLogs.AsNoTracking().Where(row => row.UserId == userId).ToListAsync(ct).ConfigureAwait(false);
        var episodes = await context.WorkoutInjuryEpisodes.AsNoTracking().Where(row => row.UserId == userId).ToListAsync(ct).ConfigureAwait(false);
        if (logs.Count == 0 || episodes.Count == 0 ||
            logs.Any(log => !string.Equals(log.Status, "Cleared", StringComparison.OrdinalIgnoreCase) || log.ClearedDate is null ||
                episodes.Count(episode => episode.InjuryLogId == log.Id && episode.SiteFlag == log.SiteFlag &&
                    episode.ClearedOn == log.ClearedDate) != 1) ||
            episodes.Any(episode => episode.SourceDeleted || episode.SiteFlag == (int)InjuryFlag.None ||
                !Enum.IsDefined(typeof(InjuryFlag), episode.SiteFlag) || episode.ClearedOn is null || episode.ClearedOn > start ||
                string.IsNullOrWhiteSpace(episode.ClearanceTimeZoneId) || episode.ClearanceTimeZoneVersion is null ||
                logs.Count(log => log.Id == episode.InjuryLogId && log.SiteFlag == episode.SiteFlag) != 1)) return false;
        var days = await context.WorkoutDays.AsNoTracking().Where(day => day.UserId == userId && day.WorkoutPlanId == planId &&
            (day.Date == null || day.Date >= start)).ToListAsync(ct).ConfigureAwait(false);
        if (days.Any(day => day.Date is null || day.SafetyActivityTypeId is not null ||
            (day.IsRemovedBySafety && (day.SafetyInjuryId is null || episodes.All(e => e.InjuryLogId != day.SafetyInjuryId))) ||
            (!day.IsRemovedBySafety && day.SafetyInjuryId is not null))) return false;
        var dayIds = days.Select(day => day.Id).ToArray();
        var exercises = await context.WorkoutDayExercises.AsNoTracking().Where(row => row.UserId == userId &&
            dayIds.Contains(row.WorkoutDayId)).ToListAsync(ct).ConfigureAwait(false);
        var exerciseIds = exercises.Select(row => row.Id).ToArray();
        if (exercises.Any(row => row.InjuryOriginalExerciseId is not null || row.OriginWorkoutDayExerciseId is not null) ||
            await context.WorkoutInjuryPrescriptionLinks.AsNoTracking().AnyAsync(row => row.UserId == userId &&
                exerciseIds.Contains(row.WorkoutDayExerciseId), ct).ConfigureAwait(false)) return false;
        var snapshots = await context.WorkoutInjuryPrescriptions.AsNoTracking().Where(row => row.UserId == userId &&
            exerciseIds.Contains(row.OriginalWorkoutDayExerciseId)).ToListAsync(ct).ConfigureAwait(false);
        foreach (var snapshot in snapshots)
        {
            var exercise = exercises.SingleOrDefault(row => row.Id == snapshot.OriginalWorkoutDayExerciseId);
            var episode = episodes.SingleOrDefault(row => row.Id == snapshot.EpisodeId);
            var entry = source.Catalog.Where(row => row.Candidate.ExerciseId == snapshot.OriginalExerciseId).ToArray();
            if (exercise is null || episode is null || snapshot.WorkoutDayId != exercise.WorkoutDayId ||
                snapshot.OriginalExerciseId != exercise.ExerciseId || snapshot.OriginalOriginWorkoutDayExerciseId is not null ||
                entry.Length != 1 || entry[0].MetadataGaps.Count != 0 ||
                entry[0].Candidate.Contraindications is not { } flags ||
                (flags & (InjuryFlag)episode.SiteFlag) != InjuryFlag.None) return false;
        }
        var selectedIds = exercises.Select(row => row.ExerciseId)
            .Concat(preview.Sessions.SelectMany(session => session.Slots)
                .Where(slot => slot.ExerciseId.HasValue).Select(slot => slot.ExerciseId!.Value)).Distinct().ToArray();
        foreach (var exerciseId in selectedIds)
        {
            var entries = source.Catalog.Where(entry => entry.Candidate.ExerciseId == exerciseId).ToArray();
            if (entries.Length != 1 || entries[0].MetadataGaps.Count != 0 || entries[0].Candidate.Contraindications is not { } flags ||
                episodes.Any(episode => WorkoutInjuryClearanceRule.RequiresConservativeRestriction(
                    true, episode.ClearedOn, start) &&
                    (flags & (InjuryFlag)episode.SiteFlag) != InjuryFlag.None)) return false;
        }
        return true;
    }

    // Only exact, fully linked original prescriptions are admitted here. Alternatives
    // and ambiguous lineage stay pending until their reviewed mapping is available.
    /// <summary>The exact restoration mapping, when one can be applied.</summary>
    private async Task<List<ExactRestoration>?> PrepareExactRestorationAsync(Guid userId, Guid planId, DateOnly start,
        StrengthPlanPreviewResponseV020 preview, StrengthPlanPreviewSourceV020 source,
        List<WorkoutInjuryOmittedSlotRecord> deferredOmissions, CancellationToken ct)
    {
        var futureDays = await context.WorkoutDays.AsNoTracking().Where(day => day.UserId == userId && day.WorkoutPlanId == planId &&
            (day.Date == null || day.Date >= start)).ToListAsync(ct).ConfigureAwait(false);
        // An unrelated or unclassified suppression must not disappear as a side effect
        // of accepting an injury restoration.
        if (futureDays.Any(day => day.Date is null || day.SafetyActivityTypeId is not null ||
            (day.IsRemovedBySafety && day.SafetyInjuryId is null) ||
            (day.IsRemovedBySafety && day.WorkoutType != nameof(WorkoutType.Strength)) ||
            (!day.IsRemovedBySafety && day.SafetyInjuryId is not null))) return null;
        var days = futureDays.Where(day => day.WorkoutType == nameof(WorkoutType.Strength)).ToList();
        var otherDayIds = futureDays.Where(day => day.WorkoutType != nameof(WorkoutType.Strength)).Select(day => day.Id).ToArray();
        var otherExercises = await context.WorkoutDayExercises.AsNoTracking().Where(row => row.UserId == userId &&
            otherDayIds.Contains(row.WorkoutDayId)).ToListAsync(ct).ConfigureAwait(false);
        var otherExerciseIds = otherExercises.Select(row => row.Id).ToArray();
        if (otherExercises.Any(row => row.InjuryOriginalExerciseId is not null || row.OriginWorkoutDayExerciseId is not null) ||
            await context.WorkoutInjuryPrescriptionLinks.AsNoTracking().AnyAsync(row => row.UserId == userId &&
                otherExerciseIds.Contains(row.WorkoutDayExerciseId), ct).ConfigureAwait(false) ||
            await context.WorkoutInjuryPrescriptions.AsNoTracking().AnyAsync(row => row.UserId == userId &&
                otherExerciseIds.Contains(row.OriginalWorkoutDayExerciseId), ct).ConfigureAwait(false)) return null;
        var dayIds = days.Select(day => day.Id).ToArray();
        if (days.Any(day => day.SafetyActivityTypeId is not null) ||
            await context.WorkoutLogs.AsNoTracking().AnyAsync(row => row.UserId == userId && dayIds.Contains(row.WorkoutDayId), ct).ConfigureAwait(false) ||
            await context.WorkoutSessionLogs.AsNoTracking().AnyAsync(row => row.UserId == userId &&
                row.PlannedWorkoutDayId != null && dayIds.Contains(row.PlannedWorkoutDayId.Value), ct).ConfigureAwait(false)) return null;
        var exercises = await context.WorkoutDayExercises.AsNoTracking().Where(row => row.UserId == userId &&
            dayIds.Contains(row.WorkoutDayId)).ToListAsync(ct).ConfigureAwait(false);
        if (days.Any(day => day.IsRemovedBySafety && exercises.All(row => row.WorkoutDayId != day.Id))) return null;
        var exerciseIds = exercises.Select(row => row.Id).ToArray();
        var links = await context.WorkoutInjuryPrescriptionLinks.AsNoTracking().Where(row => row.UserId == userId &&
            exerciseIds.Contains(row.WorkoutDayExerciseId)).ToListAsync(ct).ConfigureAwait(false);
        var originals = await context.WorkoutInjuryPrescriptions.AsNoTracking().Where(row => row.UserId == userId &&
            exerciseIds.Contains(row.OriginalWorkoutDayExerciseId)).ToListAsync(ct).ConfigureAwait(false);
        var episodes = await context.WorkoutInjuryEpisodes.AsNoTracking().Where(row => row.UserId == userId)
            .ToDictionaryAsync(row => row.Id, ct).ConfigureAwait(false);
        var injuryLogs = await context.WorkoutInjuryLogs.AsNoTracking().Where(row => row.UserId == userId).ToListAsync(ct).ConfigureAwait(false);
        if (injuryLogs.Any(log => episodes.Values.Count(episode => episode.InjuryLogId == log.Id &&
                episode.SiteFlag == log.SiteFlag && episode.ClearedOn == log.ClearedDate) != 1) ||
            episodes.Values.Any(episode => injuryLogs.Count(log => log.Id == episode.InjuryLogId &&
                log.SiteFlag == episode.SiteFlag) != 1) ||
            episodes.Values.Any(episode => episode.SourceDeleted || episode.SiteFlag == (int)InjuryFlag.None ||
                !Enum.IsDefined(typeof(InjuryFlag), episode.SiteFlag) || episode.ClearedOn is null || episode.ClearedOn > start ||
                string.IsNullOrWhiteSpace(episode.ClearanceTimeZoneId) || episode.ClearanceTimeZoneVersion is null)) return null;
        if (days.Any(day => day.IsRemovedBySafety && episodes.Values.All(episode => episode.InjuryLogId != day.SafetyInjuryId)))
            return null;
        var result = new List<ExactRestoration>();
        foreach (var exercise in exercises)
        {
            var day = days.Single(row => row.Id == exercise.WorkoutDayId);
            if (day.Date is not { } scheduledDate) return null;
            var dayLinks = links.Where(link => link.WorkoutDayExerciseId == exercise.Id).ToArray();
            var candidateId = exercise.InjuryOriginalExerciseId ?? exercise.ExerciseId;
            var knownCandidate = source.Catalog.Where(entry => entry.Candidate.ExerciseId == candidateId).ToArray();
            if (knownCandidate.Length != 1 || knownCandidate[0].MetadataGaps.Count != 0 ||
                knownCandidate[0].Candidate.Contraindications is null) return null;
            var expectedEpisodeIds = dayLinks.Select(link => link.InjuryEpisodeId).Order().ToArray();
            if (dayLinks.Any(link => !episodes.TryGetValue(link.InjuryEpisodeId, out var episode) ||
                (knownCandidate[0].Candidate.Contraindications!.Value & (InjuryFlag)episode.SiteFlag) == InjuryFlag.None))
                return null;
            var snapshots = originals.Where(row => row.OriginalWorkoutDayExerciseId == exercise.Id &&
                expectedEpisodeIds.Contains(row.EpisodeId)).ToArray();
            if (expectedEpisodeIds.Length == 0)
            {
                // Suppression snapshots every prescription; unaffected rows need no episode link.
                if (exercise.InjuryOriginalExerciseId is not null || originals.Any(snapshot =>
                    snapshot.OriginalWorkoutDayExerciseId == exercise.Id &&
                    episodes.TryGetValue(snapshot.EpisodeId, out var episode) &&
                    (knownCandidate[0].Candidate.Contraindications!.Value & (InjuryFlag)episode.SiteFlag) != InjuryFlag.None)) return null;
                continue;
            }
            if (exercise.PlanningTemplateId is null || exercise.PlanningTemplateVersion is null ||
                exercise.PlanningSlotId is null || exercise.PlanningSessionIndex is null || dayLinks.Length == 0 ||
                dayLinks.Select(link => link.InjuryEpisodeId).Distinct().Count() != dayLinks.Length ||
                snapshots.Length != dayLinks.Length || snapshots.Select(snapshot => snapshot.EpisodeId).Distinct().Count() != snapshots.Length ||
                dayLinks.Any(link => !episodes.ContainsKey(link.InjuryEpisodeId)) ||
                dayLinks.Any(link => episodes[link.InjuryEpisodeId].SourceDeleted || episodes[link.InjuryEpisodeId].ClearedOn is null ||
                    !snapshots.Any(snapshot => snapshot.EpisodeId == link.InjuryEpisodeId &&
                        snapshot.OriginalExerciseId == link.OriginalExerciseId))) return null;
            var original = snapshots[0];
            if (original.OriginalExerciseId != candidateId || snapshots.Any(snapshot => snapshot.WorkoutDayId != day.Id ||
                snapshot.OriginalOriginWorkoutDayExerciseId != original.OriginalOriginWorkoutDayExerciseId ||
                snapshot.OriginalExerciseId != original.OriginalExerciseId ||
                snapshot.OriginalPlanningSlotId != exercise.PlanningSlotId || snapshot.OriginalSets != original.OriginalSets ||
                snapshot.OriginalReps != original.OriginalReps || snapshot.OriginalOptionalSets != original.OriginalOptionalSets ||
                snapshot.OriginalDurationSeconds != original.OriginalDurationSeconds || snapshot.OriginalIsOptional != original.OriginalIsOptional ||
                snapshot.OriginalIsRemovedByReadiness) || original.OriginalOptionalSets != 0 || original.OriginalDurationSeconds is not null)
                return null;
            var sessions = preview.Sessions.Where(session => session.PlannedWeekday == scheduledDate.DayOfWeek &&
                session.TemplateId == exercise.PlanningTemplateId && session.TemplateVersion == exercise.PlanningTemplateVersion &&
                session.SessionIndex == exercise.PlanningSessionIndex).ToArray();
            if (sessions.Length != 1) return null;
            var slots = sessions[0].Slots.Where(slot => slot.SlotId == exercise.PlanningSlotId).ToArray();
            if (slots.Length != 1 || slots[0].ExerciseId is not { } targetExerciseId) return null;
            var entries = source.Catalog.Where(entry => entry.Candidate.ExerciseId == targetExerciseId).ToArray();
            if (slots[0].Sets is not { } targetSets || targetSets <= 0 || targetSets > original.OriginalSets ||
                slots[0].MinimumRepetitions is not { } targetReps || targetReps <= 0 || targetReps > original.OriginalReps ||
                entries.Length != 1 || entries[0].MetadataGaps.Count != 0 ||
                entries[0].Candidate.Contraindications is not { } contraindications ||
                (targetExerciseId != original.OriginalExerciseId &&
                    episodes.Values.Any(episode => WorkoutInjuryClearanceRule.RequiresConservativeRestriction(
                        true, episode.ClearedOn, scheduledDate) &&
                        (contraindications & (InjuryFlag)episode.SiteFlag) != InjuryFlag.None))) return null;
            var episodeEvidence = dayLinks.Select(link => new InjuryRestorationEpisode(false, episodes[link.InjuryEpisodeId].ClearedOn)).ToArray();
            if (WorkoutInjuryClearanceRule.EvaluateRestoration(original.OriginalIsOptional, true,
                    episodeEvidence, scheduledDate) == InjuryClearanceRestorationDisposition.Blocked)
                return null;
            result.Add(new ExactRestoration(scheduledDate.DayOfWeek, exercise.PlanningTemplateId, exercise.PlanningTemplateVersion,
                exercise.PlanningSessionIndex.Value, exercise.PlanningSlotId, original.OriginalExerciseId, targetExerciseId, original.OriginalSets,
                original.OriginalReps, targetSets, targetReps, original.OriginalIsOptional, new Dictionary<DateOnly, Guid> { [scheduledDate] = original.OriginalOriginWorkoutDayExerciseId ?? exercise.Id },
                dayLinks.Select(link => link.InjuryEpisodeId).Order().ToArray(), episodeEvidence));
        }
        var omitted = await context.Set<WorkoutInjuryOmittedSlotRecord>().AsNoTracking().Where(row =>
            row.UserId == userId && row.PlanId == planId && row.ScheduledDate >= start).ToListAsync(ct).ConfigureAwait(false);
        foreach (var group in omitted.GroupBy(row => (row.ScheduledDate, row.TemplateId, row.TemplateVersion, row.SessionIndex, row.SlotId)))
        {
            var first = group.First();
            var causes = group.Select(row => row.EpisodeId).Order().ToArray();
            if (causes.Length == 0 || causes.Distinct().Count() != causes.Length ||
                group.Any(row => row.OriginalExerciseId != first.OriginalExerciseId ||
                    row.OriginWorkoutDayExerciseId != first.OriginWorkoutDayExerciseId || row.OriginalSets != first.OriginalSets ||
                    row.OriginalOptionalSets != first.OriginalOptionalSets || row.OriginalReps != first.OriginalReps ||
                    row.OriginalDurationSeconds != first.OriginalDurationSeconds || row.OriginalIsOptional != first.OriginalIsOptional ||
                    row.OriginalIsRemovedByReadiness != first.OriginalIsRemovedByReadiness) ||
                first.OriginalOptionalSets != 0 || first.OriginalDurationSeconds is not null || first.OriginalIsRemovedByReadiness ||
                causes.Any(id => !episodes.TryGetValue(id, out var episode) || episode.ClearedOn is null)) return null;
            var originalEntry = source.Catalog.Where(entry => entry.Candidate.ExerciseId == first.OriginalExerciseId).ToArray();
            if (originalEntry.Length != 1 || originalEntry[0].MetadataGaps.Count != 0 ||
                originalEntry[0].Candidate.Contraindications is not { } originalFlags ||
                causes.Any(id => (originalFlags & (InjuryFlag)episodes[id].SiteFlag) == InjuryFlag.None)) return null;
            var matchingDays = days.Where(day => day.Date == first.ScheduledDate).ToArray();
            if (matchingDays.Length > 1 || (matchingDays.Length == 1 && exercises.Any(row => row.WorkoutDayId == matchingDays[0].Id &&
                row.PlanningTemplateId == first.TemplateId && row.PlanningTemplateVersion == first.TemplateVersion &&
                row.PlanningSessionIndex == first.SessionIndex && row.PlanningSlotId == first.SlotId))) return null;
            var sessions = preview.Sessions.Where(session => session.PlannedWeekday == first.ScheduledDate.DayOfWeek &&
                session.TemplateId == first.TemplateId && session.TemplateVersion == first.TemplateVersion &&
                session.SessionIndex == first.SessionIndex).ToArray();
            var slots = sessions.Length == 1 ? sessions[0].Slots.Where(slot => slot.SlotId == first.SlotId).ToArray() : [];
            if (slots.Length != 1) return null;
            if (slots[0].ExerciseId is null)
            {
                if (slots[0].LimitationCodes.Contains(nameof(ExerciseEligibilityReason.MissingCatalogMetadata)) ||
                    slots[0].LimitationCodes.Contains(nameof(ExerciseEligibilityReason.UnreviewedCatalogMetadata))) return null;
                deferredOmissions.AddRange(group);
                continue;
            }
            if (slots[0].ExerciseId is not { } targetExerciseId || slots[0].Sets is not { } targetSets ||
                targetSets <= 0 || targetSets > first.OriginalSets || slots[0].MinimumRepetitions is not { } targetReps ||
                targetReps <= 0 || targetReps > first.OriginalReps) return null;
            var targetEntry = source.Catalog.Where(entry => entry.Candidate.ExerciseId == targetExerciseId).ToArray();
            if (targetEntry.Length != 1 || targetEntry[0].MetadataGaps.Count != 0 ||
                targetEntry[0].Candidate.Contraindications is not { } targetFlags ||
                (targetExerciseId != first.OriginalExerciseId && episodes.Values.Any(episode =>
                    WorkoutInjuryClearanceRule.RequiresConservativeRestriction(true, episode.ClearedOn, first.ScheduledDate) &&
                    (targetFlags & (InjuryFlag)episode.SiteFlag) != InjuryFlag.None))) return null;
            var episodeEvidence = causes.Select(id => new InjuryRestorationEpisode(false, episodes[id].ClearedOn)).ToArray();
            if (WorkoutInjuryClearanceRule.EvaluateRestoration(first.OriginalIsOptional, true, episodeEvidence,
                    first.ScheduledDate) == InjuryClearanceRestorationDisposition.Blocked) return null;
            result.Add(new ExactRestoration(first.ScheduledDate.DayOfWeek, first.TemplateId, first.TemplateVersion,
                first.SessionIndex, first.SlotId, first.OriginalExerciseId, targetExerciseId,
                first.OriginalSets, first.OriginalReps, targetSets, targetReps, first.OriginalIsOptional,
                new Dictionary<DateOnly, Guid> { [first.ScheduledDate] = first.OriginWorkoutDayExerciseId }, causes, episodeEvidence));
        }
        if (result.Count == 0 && deferredOmissions.Count == 0) return null;
        // Repeated weekly occurrences must agree on origin and episode coverage.
        if (result.GroupBy(item => (item.Weekday, item.Template, item.Version, item.SessionIndex, item.Slot))
            .Any(group => group.Any(item => item.ExerciseId != group.First().ExerciseId ||
                item.TargetExerciseId != group.First().TargetExerciseId || item.Sets != group.First().Sets ||
                item.Reps != group.First().Reps || item.TargetSets != group.First().TargetSets ||
                item.TargetReps != group.First().TargetReps || item.OriginallyOptional != group.First().OriginallyOptional ||
                !item.EpisodeIds.SequenceEqual(group.First().EpisodeIds)))) return null;
        var groups = result.GroupBy(item => (item.Weekday, item.Template, item.Version, item.SessionIndex, item.Slot)).ToArray();
        if (groups.Any(group => group.SelectMany(item => item.OriginsByDate.Keys).Distinct().Count() != group.Count())) return null;
        return groups.Select(group => group.First() with
        { OriginsByDate = group.SelectMany(item => item.OriginsByDate).ToDictionary(pair => pair.Key, pair => pair.Value) }).ToList();
    }

    /// <summary>Moves the deferred omissions onto the new plan.</summary>
    private async Task<bool> TransferDeferredOmissionsAsync(Guid userId, Guid planId,
        IReadOnlyCollection<WorkoutInjuryOmittedSlotRecord> omitted, CancellationToken ct)
    {
        var days = await context.WorkoutDays.AsNoTracking().Where(day => day.UserId == userId && day.WorkoutPlanId == planId &&
            day.Date != null && day.WorkoutType == nameof(WorkoutType.Strength)).ToListAsync(ct).ConfigureAwait(false);
        var dayIds = days.Select(day => day.Id).ToArray();
        var exercises = await context.WorkoutDayExercises.AsNoTracking().Where(row => row.UserId == userId &&
            dayIds.Contains(row.WorkoutDayId)).ToListAsync(ct).ConfigureAwait(false);
        foreach (var group in omitted.GroupBy(row => (row.ScheduledDate.DayOfWeek, row.TemplateId, row.TemplateVersion, row.SessionIndex, row.SlotId)))
        {
            var occurrences = group.GroupBy(row => row.ScheduledDate).OrderBy(group => group.Key).ToArray();
            var reference = occurrences[0].OrderBy(row => row.EpisodeId).ToArray();
            if (occurrences.Any(occurrence => !occurrence.Select(row => row.EpisodeId).Order().SequenceEqual(reference.Select(row => row.EpisodeId)) ||
                occurrence.Any(row => row.OriginalExerciseId != reference[0].OriginalExerciseId || row.OriginalSets != reference[0].OriginalSets ||
                    row.OriginalOptionalSets != reference[0].OriginalOptionalSets || row.OriginalReps != reference[0].OriginalReps ||
                    row.OriginalDurationSeconds != reference[0].OriginalDurationSeconds || row.OriginalIsOptional != reference[0].OriginalIsOptional ||
                    row.OriginalIsRemovedByReadiness != reference[0].OriginalIsRemovedByReadiness))) return false;
            var matchingDays = days.Where(day => day.Date!.Value.DayOfWeek == group.Key.DayOfWeek).ToArray();
            if (matchingDays.Select(day => day.Date).Distinct().Count() != matchingDays.Length ||
                exercises.Any(row => matchingDays.Any(day => day.Id == row.WorkoutDayId) && row.PlanningTemplateId == group.Key.TemplateId &&
                    row.PlanningTemplateVersion == group.Key.TemplateVersion && row.PlanningSessionIndex == group.Key.SessionIndex &&
                    row.PlanningSlotId == group.Key.SlotId)) return false;
            var dates = matchingDays.Length == 0 ? occurrences.Select(occurrence => occurrence.Key).ToArray() :
                matchingDays.Select(day => day.Date!.Value).ToArray();
            foreach (var date in dates)
            {
                var source = occurrences.FirstOrDefault(occurrence => occurrence.Key == date) ?? occurrences[^1];
                foreach (var item in source)
                    context.Set<WorkoutInjuryOmittedSlotRecord>().Add(new WorkoutInjuryOmittedSlotRecord
                    {
                        Id = Guid.NewGuid(),
                        UserId = userId,
                        PlanId = planId,
                        ScheduledDate = date,
                        TemplateId = item.TemplateId,
                        TemplateVersion = item.TemplateVersion,
                        SessionIndex = item.SessionIndex,
                        SlotId = item.SlotId,
                        EpisodeId = item.EpisodeId,
                        OriginWorkoutDayExerciseId = item.OriginWorkoutDayExerciseId,
                        OriginalExerciseId = item.OriginalExerciseId,
                        OriginalSets = item.OriginalSets,
                        OriginalOptionalSets = item.OriginalOptionalSets,
                        OriginalReps = item.OriginalReps,
                        OriginalDurationSeconds = item.OriginalDurationSeconds,
                        OriginalIsOptional = item.OriginalIsOptional,
                        OriginalIsRemovedByReadiness = item.OriginalIsRemovedByReadiness
                    });
            }
        }
        await context.SaveChangesAsync(ct).ConfigureAwait(false);
        return true;
    }

    /// <summary>Applies the replacements that are already active.</summary>
    private async Task<bool> ApplyActiveReplacementsAsync(Guid userId, Guid planId,
        AutomaticInjuryProvenance.Evidence evidence, CancellationToken ct)
    {
        var days = await context.WorkoutDays.AsNoTracking().Where(day => day.UserId == userId && day.WorkoutPlanId == planId &&
            day.Date != null).ToListAsync(ct).ConfigureAwait(false);
        var ids = days.Select(day => day.Id).ToArray();
        var exercises = await context.WorkoutDayExercises.Where(row => row.UserId == userId && ids.Contains(row.WorkoutDayId))
            .ToListAsync(ct).ConfigureAwait(false);
        var restoredEpisodeIds = evidence.Slots.Where(slot => slot.IsRestoredOriginal).SelectMany(slot => slot.EpisodeIds).Distinct().ToArray();
        var restoredEpisodes = await context.WorkoutInjuryEpisodes.AsNoTracking().Where(row => row.UserId == userId &&
            restoredEpisodeIds.Contains(row.Id)).ToDictionaryAsync(row => row.Id, ct).ConfigureAwait(false);
        foreach (var slot in evidence.Slots)
        {
            var matchingDays = days.Where(day => day.Date!.Value.DayOfWeek == slot.Identity.Weekday &&
                day.WorkoutType == nameof(WorkoutType.Strength)).ToArray();
            if (slot.AlternativeExerciseId is null)
            {
                if (matchingDays.Select(day => day.Date).Distinct().Count() != matchingDays.Length ||
                    exercises.Any(row => matchingDays.Any(day => day.Id == row.WorkoutDayId) &&
                        row.PlanningTemplateId == slot.Identity.TemplateId && row.PlanningTemplateVersion == slot.Identity.TemplateVersion &&
                        row.PlanningSessionIndex == slot.Identity.SessionIndex && row.PlanningSlotId == slot.Identity.SlotId)) return false;
                var dates = matchingDays.Length == 0 ? slot.OriginsByDate.Keys.ToArray() :
                    matchingDays.Select(day => day.Date!.Value).ToArray();
                foreach (var date in dates)
                {
                    var originId = slot.OriginsByDate.TryGetValue(date, out var exactOrigin)
                        ? exactOrigin : slot.OriginsByDate.OrderBy(pair => pair.Key).Last().Value;
                    foreach (var episodeId in slot.EpisodeIds)
                        context.Set<WorkoutInjuryOmittedSlotRecord>().Add(new WorkoutInjuryOmittedSlotRecord
                        {
                            Id = Guid.NewGuid(),
                            UserId = userId,
                            PlanId = planId,
                            ScheduledDate = date,
                            TemplateId = slot.Identity.TemplateId,
                            TemplateVersion = slot.Identity.TemplateVersion,
                            SessionIndex = slot.Identity.SessionIndex,
                            SlotId = slot.Identity.SlotId,
                            EpisodeId = episodeId,
                            OriginWorkoutDayExerciseId = originId,
                            OriginalExerciseId = slot.OriginalExerciseId,
                            OriginalSets = slot.Sets,
                            OriginalOptionalSets = slot.OptionalSets,
                            OriginalReps = slot.Reps,
                            OriginalDurationSeconds = slot.DurationSeconds,
                            OriginalIsOptional = slot.IsOptional,
                            OriginalIsRemovedByReadiness = slot.IsRemovedByReadiness
                        });
                }
                continue;
            }
            var matches = exercises.Where(row => matchingDays.Any(day => day.Id == row.WorkoutDayId) &&
                row.PlanningTemplateId == slot.Identity.TemplateId && row.PlanningTemplateVersion == slot.Identity.TemplateVersion &&
                row.PlanningSessionIndex == slot.Identity.SessionIndex && row.PlanningSlotId == slot.Identity.SlotId &&
                row.ExerciseId == slot.AlternativeExerciseId).ToArray();
            // Canonical recovery adjustments may reduce the accepted set count
            // after preview materialization. They must never raise the reviewed dose.
            if (matches.Length == 0 || matches.Length != matchingDays.Length ||
                matches.Select(row => row.WorkoutDayId).Distinct().Count() != matches.Length ||
                matches.Any(row => row.Sets <= 0 || row.Sets > slot.AlternativeSets || row.Reps != slot.AlternativeReps ||
                    row.IsOptional != slot.AlternativeIsOptional || row.OptionalSets != 0 ||
                    row.DurationSeconds is not null)) return false;
            foreach (var exercise in matches)
            {
                var day = matchingDays.Single(value => value.Id == exercise.WorkoutDayId);
                // A matching date retains its own origin. The final recurrence can
                // extend beyond the old horizon; the preflight proved every source
                // occurrence has the same original dose, slot and causal episodes.
                var originId = slot.OriginsByDate.TryGetValue(day.Date!.Value, out var exactOrigin)
                    ? exactOrigin : slot.OriginsByDate.OrderBy(pair => pair.Key).Last().Value;
                if (exercise.InjuryOriginalExerciseId is not null || exercise.OriginWorkoutDayExerciseId is not null) return false;
                if (slot.IsRestoredOriginal)
                {
                    if (slot.EpisodeIds.Any(id => !restoredEpisodes.ContainsKey(id))) return false;
                    var causes = slot.EpisodeIds.Select(id => new InjuryRestorationEpisode(
                        restoredEpisodes[id].ClearedOn is null, restoredEpisodes[id].ClearedOn)).ToArray();
                    var disposition = WorkoutInjuryClearanceRule.EvaluateRestoration(slot.IsOptional, true, causes, day.Date.Value);
                    if (disposition == InjuryClearanceRestorationDisposition.Blocked) return false;
                    exercise.IsOptional = disposition == InjuryClearanceRestorationDisposition.RestoreOptional;
                    exercise.InjuryRestorationRequiredFromDate = slot.IsOptional ? null :
                        WorkoutInjuryClearanceRule.RequiredFromForAllClearances(causes.Select(cause => cause.ClearedOn).ToArray());
                }
                exercise.InjuryOriginalExerciseId = slot.OriginalExerciseId;
                exercise.OriginWorkoutDayExerciseId = originId;
                foreach (var episodeId in slot.EpisodeIds)
                {
                    context.WorkoutInjuryPrescriptionLinks.Add(new MuscleCuties.Infrastructure.PostgreSql.Models.App.WorkoutInjuryPrescriptionLinkRecord
                    { Id = Guid.NewGuid(), UserId = userId, WorkoutDayExerciseId = exercise.Id, InjuryEpisodeId = episodeId, OriginalExerciseId = slot.OriginalExerciseId });
                    context.WorkoutInjuryPrescriptions.Add(new MuscleCuties.Infrastructure.PostgreSql.Models.App.WorkoutInjuryPrescriptionRecord
                    {
                        Id = Guid.NewGuid(),
                        UserId = userId,
                        EpisodeId = episodeId,
                        WorkoutDayId = exercise.WorkoutDayId,
                        OriginalWorkoutDayExerciseId = exercise.Id,
                        OriginalExerciseId = slot.OriginalExerciseId,
                        OriginalPlanningSlotId = slot.Identity.SlotId,
                        OriginalOriginWorkoutDayExerciseId = originId,
                        OriginalSets = slot.Sets,
                        OriginalOptionalSets = slot.OptionalSets,
                        OriginalReps = slot.Reps,
                        OriginalDurationSeconds = slot.DurationSeconds,
                        OriginalIsOptional = slot.IsOptional,
                        OriginalIsRemovedByReadiness = slot.IsRemovedByReadiness,
                        ReplacementWorkoutDayExerciseId = slot.IsRestoredOriginal ? null : exercise.Id,
                        ReplacementExerciseId = slot.IsRestoredOriginal ? null : slot.AlternativeExerciseId
                    });
                }
            }
        }
        await context.SaveChangesAsync(ct).ConfigureAwait(false);
        return true;
    }

    /// <summary>Applies the exact restoration mapping.</summary>
    private async Task<bool> ApplyExactRestorationAsync(Guid userId, Guid planId, IReadOnlyCollection<ExactRestoration> mapping,
        CancellationToken ct)
    {
        var episodeIds = mapping.SelectMany(item => item.EpisodeIds).Distinct().ToArray();
        var episodes = await context.WorkoutInjuryEpisodes.AsNoTracking().Where(row => row.UserId == userId && episodeIds.Contains(row.Id))
            .ToDictionaryAsync(row => row.Id, ct).ConfigureAwait(false);
        var days = await context.WorkoutDays.AsNoTracking().Where(day => day.UserId == userId && day.WorkoutPlanId == planId && day.Date != null)
            .ToListAsync(ct).ConfigureAwait(false);
        var ids = days.Select(day => day.Id).ToArray();
        var exercises = await context.WorkoutDayExercises.Where(row => row.UserId == userId && ids.Contains(row.WorkoutDayId))
            .ToListAsync(ct).ConfigureAwait(false);
        foreach (var item in mapping)
        {
            var matchingDays = days.Where(day => day.Date!.Value.DayOfWeek == item.Weekday &&
                day.WorkoutType == nameof(WorkoutType.Strength)).ToArray();
            var matches = exercises.Where(row => matchingDays.Any(day => day.Id == row.WorkoutDayId) &&
                row.PlanningTemplateId == item.Template && row.PlanningTemplateVersion == item.Version &&
                row.PlanningSessionIndex == item.SessionIndex && row.PlanningSlotId == item.Slot &&
                row.ExerciseId == item.TargetExerciseId).ToArray();
            if (matches.Length == 0 || matches.Length != matchingDays.Length ||
                matches.Select(row => row.WorkoutDayId).Distinct().Count() != matches.Length) return false;
            foreach (var exercise in matches)
            {
                var day = matchingDays.Single(value => value.Id == exercise.WorkoutDayId);
                var originId = item.OriginsByDate.TryGetValue(day.Date!.Value, out var exactOrigin)
                    ? exactOrigin : item.OriginsByDate.OrderBy(pair => pair.Key).Last().Value;
                if (exercise.Sets <= 0 || exercise.Sets > item.TargetSets || exercise.Reps != item.TargetReps) return false;
                if (item.EpisodeIds.Any(id => !episodes.ContainsKey(id)) ||
                    WorkoutInjuryClearanceRule.EvaluateRestoration(item.OriginallyOptional, true,
                        item.EpisodeIds.Select(id => new InjuryRestorationEpisode(episodes[id].ClearedOn is null, episodes[id].ClearedOn)).ToArray(),
                        day.Date!.Value) == InjuryClearanceRestorationDisposition.Blocked)
                    return false;
                var disposition = WorkoutInjuryClearanceRule.EvaluateRestoration(item.OriginallyOptional, true, item.Episodes, day.Date!.Value);
                if (disposition == InjuryClearanceRestorationDisposition.Blocked) return false;
                var isConservativeAlternative = item.TargetExerciseId != item.ExerciseId ||
                    item.TargetSets != item.Sets || item.TargetReps != item.Reps || exercise.Sets != item.Sets;
                exercise.IsOptional = isConservativeAlternative || disposition == InjuryClearanceRestorationDisposition.RestoreOptional;
                exercise.InjuryOriginalExerciseId = item.ExerciseId;
                exercise.OriginWorkoutDayExerciseId = originId;
                exercise.InjuryRestorationRequiredFromDate = item.OriginallyOptional || isConservativeAlternative ? null :
                    WorkoutInjuryClearanceRule.RequiredFromForAllClearances(
                        item.Episodes.Select(episode => episode.ClearedOn).ToArray());
                foreach (var episodeId in item.EpisodeIds)
                {
                    context.WorkoutInjuryPrescriptionLinks.Add(new MuscleCuties.Infrastructure.PostgreSql.Models.App.WorkoutInjuryPrescriptionLinkRecord
                    { Id = Guid.NewGuid(), UserId = userId, WorkoutDayExerciseId = exercise.Id, InjuryEpisodeId = episodeId, OriginalExerciseId = item.ExerciseId });
                    context.WorkoutInjuryPrescriptions.Add(new MuscleCuties.Infrastructure.PostgreSql.Models.App.WorkoutInjuryPrescriptionRecord
                    {
                        Id = Guid.NewGuid(),
                        UserId = userId,
                        EpisodeId = episodeId,
                        WorkoutDayId = exercise.WorkoutDayId,
                        OriginalWorkoutDayExerciseId = exercise.Id,
                        OriginalExerciseId = item.ExerciseId,
                        OriginalPlanningSlotId = item.Slot,
                        OriginalOriginWorkoutDayExerciseId = originId,
                        OriginalSets = item.Sets,
                        OriginalOptionalSets = 0,
                        OriginalReps = item.Reps,
                        OriginalDurationSeconds = null,
                        OriginalIsOptional = item.OriginallyOptional,
                        OriginalIsRemovedByReadiness = false,
                        ReplacementWorkoutDayExerciseId = item.TargetExerciseId == item.ExerciseId ? null : exercise.Id,
                        ReplacementExerciseId = item.TargetExerciseId == item.ExerciseId ? null : item.TargetExerciseId
                    });
                }
            }
        }
        await context.SaveChangesAsync(ct).ConfigureAwait(false);
        return true;
    }

    /// <summary>True when the draft preferences match the saved source.</summary>
    private static bool MatchesAppliedPreferences(WorkoutPreferencesDto draft, StrengthPlanPreviewSourceV020 source,
        Equipment equipment) => draft.ActivityTypes.ToHashSet().SetEquals(source.SelectedActivityTypes!) &&
        draft.AvailableWeekdays.Select(day => (DayOfWeek)day).ToHashSet().SetEquals(source.AvailableWeekdays!) &&
        EqualEntries(draft.ActivitySessionDurationsMinutes, source.ActivitySessionDurationsMinutes!) &&
        EqualEntries(draft.RequestedSessionsPerWeek ?? new Dictionary<int, int>(), source.RequestedSessionsPerWeek!) &&
        (draft.ExcludedExerciseIds ?? new HashSet<int>()).SetEquals(source.ExcludedExerciseIds!) &&
        Enum.TryParse<Equipment>(draft.EquipmentLevel, true, out var draftEquipment) && draftEquipment == equipment &&
        MatchesEquipmentCapabilities(draft, source.SavedAnswers?.EquipmentCapabilities);

    /// <summary>True when the draft's equipment matches the saved capabilities.</summary>
    private static bool MatchesEquipmentCapabilities(WorkoutPreferencesDto draft, EquipmentCapabilities? saved) =>
        (draft.HasSliders ?? false) == (saved?.HasSliders ?? false) &&
        (draft.HasConfirmedBandAnchor ?? false) == (saved?.HasConfirmedBandAnchor ?? false) &&
        (draft.HasDumbbells ?? true) == (saved?.HasDumbbells ?? true) &&
        (draft.HasBands ?? true) == (saved?.HasBands ?? true);

    /// <summary>True when two dictionaries hold the same entries.</summary>
    private static bool EqualEntries(IReadOnlyDictionary<int, int> left, IReadOnlyDictionary<int, int> right) =>
        left.Count == right.Count && left.All(pair => right.TryGetValue(pair.Key, out var value) && value == pair.Value);

    /// <summary>The catalog evidence the applied plan was built from, so a reconcile can tell whether it still holds.</summary>
    private sealed record AppliedCatalogEvidence(string? SourceCatalogFingerprint);
    /// <summary>The input the applied plan recorded, compared against the current one to decide if a rebuild is due.</summary>
    private sealed record AppliedInput(StrengthPlanPreviewRequestV020 Request);

}
