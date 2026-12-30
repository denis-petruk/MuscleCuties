using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using MuscleCuties.Core.Domain.Workout.Planning;
using MuscleCuties.Core.Domain.Workout.Planning.V2;
using MuscleCuties.Core.Models.Enums.Cycle;
using MuscleCuties.Core.Models.Enums.Users;
using MuscleCuties.Infrastructure.PostgreSql.Workout.ActiveSession;
using MuscleCuties.Infrastructure.PostgreSql.Workout.Session;

namespace MuscleCuties.Infrastructure.PostgreSql.Workout.Planning;

/// <summary>Recomputes unstarted current and future occurrences while preserving accepted plan prescriptions.</summary>
internal static class PostgresCycleReadinessReconciler
{
    private const int MinimumWorkingSets = 1;
    private const int NoOptionalSets = 0;
    private const int SingleSetReduction = 1;
    // The caller owns the tenant transaction and workout account lock.
    /// <summary>Flags the account so the readiness change is folded into the plan before the next session.</summary>
    public static async Task MarkPendingAsync(PostgresDbContext db, Guid userId, CancellationToken ct)
    {
        var state = await db.WorkoutAccountPlanningStates.SingleOrDefaultAsync(x => x.UserId == userId, ct).ConfigureAwait(false);
        if (state is not null) state.CycleReadinessPending = true;
    }

    /// <summary>
    /// Runs immediately after a cycle or check-in write commits. The pending flag was
    /// committed with that write, so a provider failure leaves durable retry work.
    /// </summary>
    public static async Task TryReconcileAfterWriteAsync(PostgresDbContext db, Guid userId,
        DateTimeOffset now, CancellationToken ct)
    {
        try
        {
            await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
            {
                db.ChangeTracker.Clear();
                await using var transaction = await db.Database.BeginTransactionAsync(ct).ConfigureAwait(false);
                await PostgresTenantContext.SetForCurrentTransactionAsync(db, userId, ct).ConfigureAwait(false);
                await WorkoutSessionAccountLock.AcquireAsync(db, userId, ct).ConfigureAwait(false);
                await ReconcileAsync(db, userId, now, ct).ConfigureAwait(false);
                await transaction.CommitAsync(ct).ConfigureAwait(false);
            }).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is DbUpdateException or NpgsqlException or TimeoutException)
        {
            Trace.WriteLine($"[PostgresCycleReadinessReconciler] Deferred reconciliation after write ({exception.GetType().Name}).");
            db.ChangeTracker.Clear();
        }
    }

    /// <summary>Applies any outstanding readiness change to the plan, answering whether anything was written.</summary>
    public static async Task<bool> ReconcileAsync(PostgresDbContext db, Guid userId, DateTimeOffset now, CancellationToken ct)
    {
        // Rolling snapshots own their own versions and started prescriptions; legacy readiness writes
        // must not replace them or create overlay rows on a read.
        var activePlanId = await db.WorkoutPlans.AsNoTracking()
            .Where(plan => plan.UserId == userId && plan.IsActive)
            .OrderByDescending(plan => plan.CreatedAt).Select(plan => (Guid?)plan.Id)
            .FirstOrDefaultAsync(ct).ConfigureAwait(false);
        if (activePlanId is { } rollingPlanId && await db.WorkoutPlanSnapshots.AsNoTracking().AnyAsync(
                row => row.UserId == userId && row.PlanId == rollingPlanId &&
                    row.DecisionJson != null && row.DecisionJson != "", ct).ConfigureAwait(false))
            return false;
        var scope = await LoadScopeAsync(db, userId, now, ct).ConfigureAwait(false);
        if (scope is null) return false;
        var observations = await LoadDayObservationsAsync(db, userId, scope.EligibleDays, ct).ConfigureAwait(false);
        foreach (var day in scope.EligibleDays)
            await ApplyDayAsync(db, userId, scope, observations, day, now, ct).ConfigureAwait(false);
        scope.State.CycleReadinessPending = scope.EligibleDays.Length < scope.UnstartedDays.Length;
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return true;
    }

    /// <summary>
    ///     The account-wide facts a reconcile needs — the gate, the eligible days and their exercises, the stored
    ///     occurrences and the inputs every day reads. Null means nothing can be reconciled right now: no zone, no
    ///     active preview and no open session.
    /// </summary>
    private static async Task<ReconcileScope?> LoadScopeAsync(PostgresDbContext db, Guid userId, DateTimeOffset now,
        CancellationToken ct)
    {
        var state = await db.WorkoutAccountPlanningStates.SingleOrDefaultAsync(x => x.UserId == userId, ct).ConfigureAwait(false);
        if (state?.TimeZoneId is not { } zoneId) return null;
        TimeZoneInfo zone;
        try { zone = TimeZoneInfo.FindSystemTimeZoneById(zoneId); }
        catch (Exception exception) when (exception is TimeZoneNotFoundException or InvalidTimeZoneException) { return null; }
        if (await WorkoutSessionAccountLock.HasActivePreviewAsync(db, userId, now.UtcDateTime, ct).ConfigureAwait(false) ||
            await db.WorkoutSessionLogs.AsNoTracking().AnyAsync(x => x.UserId == userId && !x.IsDeleted && x.CompletedAt == null, ct).ConfigureAwait(false))
            return null;
        var today = WorkoutAccountCalendarRule.LocalDate(now, zone);
        var days = await db.WorkoutDays.AsNoTracking().Where(day => day.UserId == userId && day.Date >= today &&
            !day.IsRemovedBySafety && !day.IsRemovedByReadiness && !day.IsRemovedByUserAdjustment &&
            db.WorkoutPlans.Any(plan => plan.UserId == userId && plan.Id == day.WorkoutPlanId && plan.IsActive))
            .OrderBy(day => day.Date).ThenBy(day => day.Id).ToListAsync(ct).ConfigureAwait(false);
        var dayIds = days.Select(day => day.Id).ToArray();
        var completedDayIds = dayIds.Length == 0 ? [] : (await db.WorkoutSessionLogs.AsNoTracking()
            .Where(session => session.UserId == userId && !session.IsDeleted && session.CompletedAt != null &&
                session.PlannedWorkoutDayId != null && dayIds.Contains(session.PlannedWorkoutDayId.Value))
            .Select(session => session.PlannedWorkoutDayId!.Value)
            .ToListAsync(ct).ConfigureAwait(false)).ToHashSet();
        var unstartedDays = days.Where(day => !completedDayIds.Contains(day.Id)).ToArray();
        var eligibleDays = state.SafetyRegenerationPending
            ? unstartedDays.Where(day => day.ActivityTypeId is { } activity &&
                Enum.IsDefined((WorkoutActivityType)activity) && StrengthStyleSelectionRule.IsStrengthStyle((WorkoutActivityType)activity)).ToArray()
            : unstartedDays;
        var eligibleDayIds = eligibleDays.Select(day => day.Id).ToArray();
        var exercises = eligibleDayIds.Length == 0 ? [] : await db.WorkoutDayExercises.AsNoTracking()
            .Where(x => x.UserId == userId && eligibleDayIds.Contains(x.WorkoutDayId) && !x.IsRemovedByReadiness)
            .OrderBy(x => x.Id).ToListAsync(ct).ConfigureAwait(false);
        var existingOccurrences = eligibleDayIds.Length == 0 ? [] : await db.WorkoutCycleReadinessOccurrences
            .Where(x => x.UserId == userId && eligibleDayIds.Contains(x.WorkoutDayId))
            .ToDictionaryAsync(x => x.WorkoutDayId, ct).ConfigureAwait(false);
        var preloaded = await LoadPreloadedContextAsync(db, userId, today, ct).ConfigureAwait(false);
        // Every eligible day of one plan reads the same accepted revision, so it is loaded once per plan here.
        var acceptedPlanJson = new Dictionary<Guid, string?>();
        foreach (var planId in eligibleDays.Select(day => day.WorkoutPlanId).Distinct())
            acceptedPlanJson[planId] = await AcceptedGenerationPlanV2.LoadLatestPlanJsonAsync(db, userId, planId, ct)
                .ConfigureAwait(false);
        return new ReconcileScope(state, zoneId, unstartedDays, eligibleDays, exercises.ToLookup(x => x.WorkoutDayId),
            existingOccurrences, preloaded, acceptedPlanJson);
    }

    /// <summary>
    ///     The profile consent, the pain-review date and the injury safety answer are the same for every eligible
    ///     day, and the estimate reads the same recorded starts and menstrual anchors for every future day, so each
    ///     is read once per account instead of once per day. The phase baselines are not read by the day's
    ///     prescription, so a baseline edit never rewrites a day.
    /// </summary>
    private static async Task<CycleReadinessPreloadedContext> LoadPreloadedContextAsync(PostgresDbContext db,
        Guid userId, DateOnly today, CancellationToken ct)
    {
        var reproductiveContextJson = await db.UserProfiles.AsNoTracking().Where(x => x.UserId == userId)
            .Select(x => x.ReproductiveContextJson).SingleOrDefaultAsync(ct).ConfigureAwait(false);
        var changedPainDate = await db.WorkoutAccountPlanningStates.AsNoTracking().Where(x => x.UserId == userId)
            .Select(x => x.CycleReadinessPainReviewDate).SingleOrDefaultAsync(ct).ConfigureAwait(false);
        var injurySafetyConcern = await PostgresCycleReadinessPrescription
            .HasInjurySafetyConcernAsync(db, userId, ct).ConfigureAwait(false);
        var recordedStartRows = await db.CycleLogs.AsNoTracking().Where(x => x.UserId == userId &&
            x.StartDate <= today).OrderByDescending(x => x.StartDate).ThenByDescending(x => x.Id)
            .Take(WorkoutEstimatedCyclePhaseRule.RequiredRecordedStarts)
            .Select(x => new { x.Id, x.StartDate, x.EndDate }).ToArrayAsync(ct).ConfigureAwait(false);
        var recordedStartIds = recordedStartRows.Select(x => x.Id).ToArray();
        var recordedAnchors = recordedStartIds.Length < WorkoutEstimatedCyclePhaseRule.RequiredRecordedStarts
            ? []
            : await db.CyclePhaseLogs.AsNoTracking().Where(x => x.UserId == userId && x.CycleLogId != null &&
                recordedStartIds.Contains(x.CycleLogId.Value) && x.Phase == "Menstrual")
                .Select(x => new { x.CycleLogId, x.LocalDate }).ToArrayAsync(ct).ConfigureAwait(false);
        var estimateStartsAnchored = recordedStartRows.Length ==
                WorkoutEstimatedCyclePhaseRule.RequiredRecordedStarts &&
            recordedStartRows.All(cycle => recordedAnchors.Any(anchor => anchor.CycleLogId == cycle.Id &&
                anchor.LocalDate == cycle.StartDate));
        return new CycleReadinessPreloadedContext(changedPainDate, reproductiveContextJson, injurySafetyConcern,
            recordedStartRows.Select(x => new CycleReadinessRecordedCycle(x.StartDate, x.EndDate)).ToArray(),
            estimateStartsAnchored);
    }

    /// <summary>
    ///     The per-date reads are batched over every eligible date: the loop filters these rows instead of asking the
    ///     database for each day's latest check-in, latest phase, symptoms and previous pain.
    /// </summary>
    private static async Task<DayObservations> LoadDayObservationsAsync(PostgresDbContext db, Guid userId,
        IReadOnlyList<WorkoutDayRecord> eligibleDays, CancellationToken ct)
    {
        var targetDates = eligibleDays.Select(day => day.Date!.Value).ToArray();
        var latestCheckIns = new Dictionary<DateOnly, DailyReadinessLogRecord>();
        var latestPhases = new Dictionary<DateOnly, CyclePhaseLogRecord>();
        if (targetDates.Length > 0)
        {
            var checkIns = await db.DailyReadinessLogs.AsNoTracking()
                .Where(x => x.UserId == userId && targetDates.Contains(x.Date))
                .OrderByDescending(x => x.PlanningRevision).ToListAsync(ct).ConfigureAwait(false);
            foreach (var checkIn in checkIns) latestCheckIns.TryAdd(checkIn.Date, checkIn);
            var phaseRows = await db.CyclePhaseLogs.AsNoTracking()
                .Where(x => x.UserId == userId && targetDates.Contains(x.LocalDate))
                .OrderByDescending(x => x.LoggedAt).ToListAsync(ct).ConfigureAwait(false);
            foreach (var phase in phaseRows) latestPhases.TryAdd(phase.LocalDate, phase);
        }

        var observationStart = targetDates.Length == 0
            ? DateOnly.MinValue
            : targetDates.Min().AddDays(-CycleReadinessPrescriptionRule.PatternObservationWindowDays);
        var observationEnd = targetDates.Length == 0 ? DateOnly.MinValue : targetDates.Max();
        var symptomRows = targetDates.Length == 0 ? [] : await db.SymptomLogs.AsNoTracking()
            .Where(x => x.UserId == userId && x.Date >= observationStart && x.Date <= observationEnd)
            .OrderBy(x => x.Id).Select(x => new CycleSafetySymptom(x.Date, x.SymptomType, x.Severity))
            .ToArrayAsync(ct).ConfigureAwait(false);
        var painRows = targetDates.Length == 0 ? [] : await db.DailyReadinessLogs.AsNoTracking()
            .Where(x => x.UserId == userId && x.Date >= observationStart && x.Date <= observationEnd && x.Pain != null)
            .OrderByDescending(x => x.Date).Select(x => new PainRow(x.Date, x.Pain)).ToArrayAsync(ct).ConfigureAwait(false);
        return new DayObservations(latestCheckIns, latestPhases, symptomRows, painRows);
    }

    /// <summary>Recomputes one day and rewrites its occurrence only when an input or the prescription changed.</summary>
    private static async Task ApplyDayAsync(PostgresDbContext db, Guid userId, ReconcileScope scope,
        DayObservations observations, WorkoutDayRecord day, DateTimeOffset now, CancellationToken ct)
    {
        var targetDate = day.Date!.Value;
        var baseline = new PlannedPrescriptionSnapshot(day.Id, day.Name, day.WorkoutType, day.ActivityTypeId,
            day.PlannedMainDurationMinutes, scope.ExercisesByDay[day.Id].Select(PlannedExerciseSnapshot.FromRecord).ToArray())
        { ActivityPrescriptionJson = day.PlannedActivityPrescriptionJson };
        var fromDate = targetDate.AddDays(-CycleReadinessPrescriptionRule.PatternObservationWindowDays);
        observations.LatestCheckIns.TryGetValue(targetDate, out var dayCheckIn);
        observations.LatestPhases.TryGetValue(targetDate, out var dayPhase);
        var symptoms = observations.Symptoms.Where(x => x.Date >= fromDate && x.Date <= targetDate).ToArray();
        var previousPain = observations.PreviousPains.FirstOrDefault(x => x.Date >= fromDate && x.Date < targetDate);
        var preloadedDay = new CycleReadinessPreloadedDay(dayCheckIn, dayPhase,
            symptoms,
            previousPain?.Pain);
        var outcome = await PostgresCycleReadinessPrescription.ApplyAsync(db, userId, targetDate, scope.ZoneId, now,
            baseline, ct, scope.Preloaded, preloadedDay).ConfigureAwait(false);
        var storedPrescription = outcome.Prescription;
        var fingerprint = BuildInputFingerprint(outcome.Inputs);
        var existingPolicy = scope.Occurrences.TryGetValue(day.Id, out var existingOccurrence)
            ? PlannedPrescriptionSnapshot.Deserialize(existingOccurrence.PrescriptionJson)
            : null;
        var appliedPolicy = await TryApplyResponsePolicyAsync(db, userId, day, targetDate, baseline,
            outcome, scope.State, existingPolicy, scope.AcceptedPlanJsonByPlanId.GetValueOrDefault(day.WorkoutPlanId),
            ct).ConfigureAwait(false);
        if (appliedPolicy is { } policyResult)
        {
            storedPrescription = policyResult.Prescription;
            fingerprint = $"{fingerprint}:{policyResult.InputFingerprint}";
        }
        if (!scope.Occurrences.TryGetValue(day.Id, out var row))
        {
            row = new WorkoutCycleReadinessOccurrenceRecord { Id = Guid.NewGuid(), UserId = userId, WorkoutDayId = day.Id };
            db.WorkoutCycleReadinessOccurrences.Add(row);
        }
        // Compare meaning, not text: the jsonb column normalizes member order and spacing, so a
        // text compare would rewrite an unchanged row on every read.
        var prescriptionJson = storedPrescription.Serialize();
        if (row.InputFingerprint != fingerprint || !SamePrescription(row.PrescriptionJson, prescriptionJson))
        {
            row.LocalDate = targetDate; row.InputFingerprint = fingerprint;
            row.PrescriptionJson = prescriptionJson; row.UpdatedAtUtc = now.UtcDateTime;
        }
    }

    private sealed record PolicyApplyResult(PlannedPrescriptionSnapshot Prescription, string InputFingerprint);

    private static async Task<PolicyApplyResult?> TryApplyResponsePolicyAsync(PostgresDbContext db, Guid userId,
        WorkoutDayRecord day, DateOnly targetDate, PlannedPrescriptionSnapshot baseline,
        CycleReadinessDayResult outcome, WorkoutAccountPlanningStateRecord state,
        PlannedPrescriptionSnapshot? existingPolicy, string? acceptedPlanJson, CancellationToken ct)
    {
        if (state.DeloadAppliedPlanId == day.WorkoutPlanId && state.DeloadStartDate is { } deloadStart &&
            state.DeloadEndExclusive is { } deloadEnd && targetDate >= deloadStart && targetDate < deloadEnd)
            return null;
        if (day.ActivityTypeId is not { } activityValue || !Enum.IsDefined((WorkoutActivityType)activityValue) ||
            !StrengthStyleSelectionRule.IsStrengthStyle((WorkoutActivityType)activityValue) ||
            baseline.Exercises.Count == 0 ||
            string.Equals(outcome.Prescription.DoseAdjustmentReasonCode,
                CycleReadinessPrescriptionRule.SafetyReviewRequired, StringComparison.Ordinal))
            return null;
        var generation = await AcceptedGenerationPlanV2.SessionFromPlanJsonAsync(db, userId, day, acceptedPlanJson, ct)
            .ConfigureAwait(false);
        if (generation is null || generation.Exercises.Count == 0) return null;
        var exerciseIds = baseline.Exercises.Select(exercise => exercise.ExerciseId).Distinct().ToArray();
        var history = await PostgresSnapshotProgressionHistory.LoadResponseAsync(db, userId, exerciseIds,
            null, ct).ConfigureAwait(false);
        var latestCompleted = history.Values.SelectMany(list => list)
            .Where(exposure => exposure.Sets is { Count: > 0 })
            .Select(exposure => (DateOnly?)exposure.LocalDate).Max();
        var returning = latestCompleted is { } last &&
            targetDate.DayNumber - last.DayNumber > WorkoutPolicyV2.DetrainingGapDays;
        var legacyReduced = outcome.Prescription.Exercises.Any(exercise =>
            baseline.Exercises.Any(original => original.Id == exercise.Id && exercise.Sets < original.Sets));
        var legacyDaily = string.Equals(outcome.Prescription.DoseAdjustmentReasonCode,
            CycleReadinessPrescriptionRule.DailyReadinessAdjustment, StringComparison.Ordinal);
        var recoveryAdequate = !(legacyDaily && legacyReduced);
        var generationById = generation.Exercises.GroupBy(item => item.ExerciseId)
            .ToDictionary(group => group.Key, group => group.First());
        var priorPolicy = existingPolicy is { DoseAdjustmentPolicyVersion: TrainingResponsePolicy.PolicyVersion }
            ? existingPolicy
            : null;
        var priorSetsByExerciseId = priorPolicy?.Exercises?
            .GroupBy(exercise => exercise.ExerciseId)
            .ToDictionary(group => group.Key, group => group.First().ResponseBeforeWorkingSets ?? group.First().Sets)
            ?? new Dictionary<int, int>();
        var inputs = new List<TrainingResponseExerciseInput>(baseline.Exercises.Count);
        foreach (var exercise in baseline.Exercises)
        {
            if (!generationById.TryGetValue(exercise.ExerciseId, out var generated)) return null;
            var exposures = history.GetValueOrDefault(exercise.ExerciseId) ?? [];
            var bodyweight = string.Equals(generated.LoadStatus, nameof(SessionLoadStatusV2.BodyweightZeroAddedLoad),
                StringComparison.Ordinal);
            var increment = bodyweight || generated.EquipmentCodes.Any(code =>
                code.Contains("Band", StringComparison.OrdinalIgnoreCase)) ? (decimal?)null : 2.5m;
            var pattern = generated.Pattern;
            var currentSets = priorSetsByExerciseId.TryGetValue(exercise.ExerciseId, out var priorSets) && priorSets > 0
                ? priorSets : exercise.Sets;
            var prescription = new TrainingResponsePrescription(
                currentSets,
                generated.MinRepetitions > 0 ? generated.MinRepetitions : exercise.Reps,
                generated.MaxRepetitions > 0 ? generated.MaxRepetitions : exercise.Reps,
                generated.TargetRir,
                generated.RestSeconds,
                generated.OrderIndex,
                generated.SlotId,
                exercise.IsOptional || generated.IsOptional,
                exercise.Sets);
            inputs.Add(new TrainingResponseExerciseInput(
                new TrainingResponseExercise(exercise.ExerciseId, pattern, !generated.IsOptional,
                    generated.IsUnilateral, bodyweight, increment, generated.EquipmentCodes,
                    pattern.Contains("HipThrust", StringComparison.OrdinalIgnoreCase)),
                prescription,
                LatestResponseLoad(exposures),
                exposures));
        }
        var experience = await db.UserProfiles.AsNoTracking().Where(row => row.UserId == userId)
            .Select(row => row.TrainingExperienceLevel).SingleOrDefaultAsync(ct).ConfigureAwait(false);
        var decision = TrainingResponsePolicy.EvaluateSession(new TrainingResponseSessionInput(
            inputs,
            ReturningAfterDetraining: returning,
            RecoveryAdequate: recoveryAdequate,
            HasUnresolvedPainOrSafetyStop: false,
            IsBeginner: string.Equals(experience, nameof(TrainingExperienceLevel.Beginner),
                StringComparison.OrdinalIgnoreCase)));
        var historyFingerprint = PlanningInputFingerprint.Hash(new
        {
            DayId = day.Id,
            Returning = returning,
            RecoveryAdequate = recoveryAdequate,
            PolicyVersion = TrainingResponsePolicy.PolicyVersion,
            History = history.OrderBy(pair => pair.Key).Select(pair => new
            {
                pair.Key,
                Exposures = pair.Value.Select(exposure => new
                {
                    exposure.SessionId, exposure.LocalDate, exposure.CompletedAtUtc, exposure.PrescribedSets,
                    exposure.MinReps, exposure.MaxReps, exposure.TargetRir, exposure.RestSeconds,
                    exposure.OrderIndex, exposure.SlotId, exposure.IsOptional, exposure.EquipmentCodes,
                    exposure.PrescriptionComplete, exposure.IsDeload,
                    Sets = exposure.Sets.Select(set => new { set.Number, set.Reps, set.LoadKg, set.Rir, set.TechniqueAcceptable })
                }).ToArray()
            }).ToArray()
        });
        var plan = decision.SetPlan;
        var isPolicySetChange = plan.AfterWorkingSets != plan.BeforeWorkingSets &&
            plan.ExplanationCode is TrainingResponsePolicy.ReturnReduceExplanationCode or
                TrainingResponsePolicy.SystemicRecoveryExplanationCode or
                TrainingResponsePolicy.RecoveryReduceExplanationCode or
                TrainingResponsePolicy.RestoreExplanationCode;
        if (!isPolicySetChange)
        {
            if (priorPolicy is not null)
                return new PolicyApplyResult(priorPolicy with { ResponseHistoryFingerprint = historyFingerprint },
                    historyFingerprint);
            return new PolicyApplyResult(outcome.Prescription with { ResponseHistoryFingerprint = historyFingerprint },
                historyFingerprint);
        }
        var decisionsByExercise = decision.Exercises.GroupBy(item => item.ExerciseId)
            .ToDictionary(group => group.Key, group => group.First());
        var adjusted = baseline with
        {
            Exercises = baseline.Exercises.Select(exercise =>
            {
                if (!decisionsByExercise.TryGetValue(exercise.ExerciseId, out var item)) return exercise;
                var sets = Math.Clamp(item.WorkingSets, TrainingResponsePolicy.MinimumWorkingSets,
                    TrainingResponsePolicy.MaximumWorkingSets);
                var optional = sets < exercise.Sets || sets == exercise.Sets && exercise.OptionalSets >= sets
                    ? Math.Min(exercise.OptionalSets, Math.Max(0, sets - 1))
                    : exercise.OptionalSets;
                var currentSets = priorSetsByExerciseId.TryGetValue(exercise.ExerciseId, out var priorSets) && priorSets > 0
                    ? priorSets : exercise.Sets;
                return exercise with
                {
                    Sets = sets,
                    OptionalSets = optional,
                    ResponseBeforeWorkingSets = currentSets,
                    ResponseAfterWorkingSets = sets,
                    ResponseExplanationCode = plan.ExplanationCode,
                    ResponseTargetRir = item.TargetRir,
                    ResponseMaxRir = item.MaxRir
                };
            }).ToArray(),
            DoseAdjustmentReasonCode = plan.ExplanationCode,
            DoseAdjustmentPolicyVersion = TrainingResponsePolicy.PolicyVersion,
            DoseAdjustmentExplanationCode = plan.ExplanationCode,
            DoseAdjustmentBeforeWorkingSets = plan.BeforeWorkingSets,
            DoseAdjustmentAfterWorkingSets = plan.AfterWorkingSets,
            DoseAdjustmentConfidence = nameof(CycleReadinessConfidence.Current),
            DoseAdjustmentCheckInRevision = outcome.Prescription.DoseAdjustmentCheckInRevision,
            DoseAdjustmentCyclePhase = outcome.Prescription.DoseAdjustmentCyclePhase,
            DoseAdjustmentPhaseProvenance = outcome.Prescription.DoseAdjustmentPhaseProvenance,
            ResponseHistoryFingerprint = historyFingerprint
        };
        return new PolicyApplyResult(adjusted, historyFingerprint);
    }

    private static decimal? LatestResponseLoad(IReadOnlyList<TrainingResponseExposure> exposures)
    {
        foreach (var exposure in exposures)
        {
            if (exposure.Sets is null || exposure.Sets.Count == 0 || exposure.PrescriptionComplete is false) continue;
            var load = exposure.Sets.OrderBy(set => set.Number).FirstOrDefault(set => set.LoadKg > 0m)?.LoadKg;
            if (load is > 0m) return load;
        }
        foreach (var exposure in exposures)
        {
            var load = exposure.Sets?.OrderBy(set => set.Number).FirstOrDefault(set => set.LoadKg > 0m)?.LoadKg;
            if (load is > 0m) return load;
        }
        return null;
    }

    /// <summary>The account-wide facts one reconcile shares with every day it applies.</summary>
    private sealed record ReconcileScope(
        WorkoutAccountPlanningStateRecord State,
        string ZoneId,
        WorkoutDayRecord[] UnstartedDays,
        WorkoutDayRecord[] EligibleDays,
        ILookup<Guid, WorkoutDayExerciseRecord> ExercisesByDay,
        Dictionary<Guid, WorkoutCycleReadinessOccurrenceRecord> Occurrences,
        CycleReadinessPreloadedContext Preloaded,
        Dictionary<Guid, string?> AcceptedPlanJsonByPlanId);

    /// <summary>A recorded pain date, read only when the row carries a pain answer.</summary>
    private sealed record PainRow(DateOnly Date, int? Pain);

    /// <summary>The batched per-date rows, filtered per day by the loop instead of read per day.</summary>
    private sealed record DayObservations(
        IReadOnlyDictionary<DateOnly, DailyReadinessLogRecord> LatestCheckIns,
        IReadOnlyDictionary<DateOnly, CyclePhaseLogRecord> LatestPhases,
        CycleSafetySymptom[] Symptoms,
        PainRow[] PreviousPains);

    /// <summary>
    ///     Whether two serialized prescriptions mean the same thing. The jsonb column normalizes key
    ///     order and spacing, so a text compare would rewrite an unchanged row on every read; skipping
    ///     the rewrite also means a stored value that jsonb normalized is never re-normalized.
    /// </summary>
    private static bool SamePrescription(string? stored, string current)
    {
        if (stored == current) return true;
        if (stored is null) return false;
        try
        {
            return JsonNode.DeepEquals(JsonNode.Parse(stored), JsonNode.Parse(current));
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>The consumed record's own members, so the hash cannot drift from the record it fingerprints.</summary>
    private static readonly PropertyInfo[] FingerprintedMembers = typeof(CycleReadinessConsumedInputs)
        .GetProperties(BindingFlags.Public | BindingFlags.Instance)
        .OrderBy(property => property.Name, StringComparer.Ordinal)
        .ToArray();

    /// <summary>
    ///     The fingerprint of exactly the members of <see cref="CycleReadinessConsumedInputs"/>, which is what
    ///     <c>ApplyAsync</c> returns. A batched read and a one-day read therefore hash the same members, and the
    ///     fingerprint cannot cover a row the day-level prescription ignored: the personalization history and the
    ///     list of active injuries are plan-level, not day-level, so only the injury safety answer is fingerprinted.
    ///     A covered cycle row and its menstrual-anchor answer are not members: a cycle or anchor change that can
    ///     alter a prescription also changes the estimate's recorded starts (or the consent the day carries),
    ///     which are members. The members are read from the record itself, each paired with its name, so adding a
    ///     member needs no second list here and two same-typed members cannot hash alike.
    ///     <c>FingerprintChangesForEachConsumedMember</c> asserts every member is load-bearing.
    /// </summary>
    internal static string BuildInputFingerprint(CycleReadinessConsumedInputs inputs) =>
        PlanningInputFingerprint.Hash(FingerprintedMembers
            .Select(member => new FingerprintMember(member.Name, member.GetValue(inputs)))
            .ToArray());

    /// <summary>One named fingerprint member; the name keeps two same-typed values from hashing alike.</summary>
    private sealed record FingerprintMember(string Name, object? Value);

    /// <summary>Whether an adjusted prescription is the same day with the same planned content, which is how an overlay that
    /// changed nothing is recognised and skipped.</summary>
    private static bool MatchesResponsePolicyBaseline(
        IReadOnlyDictionary<Guid, PlannedExerciseSnapshot> original, PlannedPrescriptionSnapshot adjusted)
    {
        var allowedReasons = new HashSet<string>(StringComparer.Ordinal)
        {
            TrainingResponsePolicy.ReturnReduceExplanationCode,
            TrainingResponsePolicy.SystemicRecoveryExplanationCode,
            TrainingResponsePolicy.RecoveryReduceExplanationCode,
            TrainingResponsePolicy.RestoreExplanationCode
        };
        if (adjusted.DoseAdjustmentReasonCode is not { } reason || !allowedReasons.Contains(reason) ||
            !string.Equals(adjusted.DoseAdjustmentExplanationCode, reason, StringComparison.Ordinal))
            return false;
        var changed = 0;
        foreach (var exercise in adjusted.Exercises)
        {
            if (!original.TryGetValue(exercise.Id, out var source) || exercise.ExerciseId != source.ExerciseId ||
                exercise.Sets < TrainingResponsePolicy.MinimumWorkingSets ||
                exercise.Sets > TrainingResponsePolicy.MaximumWorkingSets ||
                exercise.OptionalSets < NoOptionalSets || exercise.OptionalSets >= exercise.Sets ||
                exercise.Reps != source.Reps || exercise.DurationSeconds != source.DurationSeconds ||
                exercise.IsOptional != source.IsOptional ||
                exercise.TargetRepetitionsInReserve != source.TargetRepetitionsInReserve ||
                exercise.PlanningSlotId != source.PlanningSlotId) return false;
            if (exercise.Sets != source.Sets || exercise.OptionalSets != source.OptionalSets) changed++;
        }
        return changed > 0;
    }

    public static bool MatchesBaseline(PlannedPrescriptionSnapshot baseline, PlannedPrescriptionSnapshot? adjusted)
    {
        if (adjusted is null || adjusted.DayId != baseline.DayId || adjusted.Name != baseline.Name ||
            adjusted.WorkoutType != baseline.WorkoutType || adjusted.ActivityTypeId != baseline.ActivityTypeId ||
            adjusted.PlannedMainDurationMinutes != baseline.PlannedMainDurationMinutes ||
            adjusted.ActivityPrescriptionJson != baseline.ActivityPrescriptionJson ||
            adjusted.Exercises is null || adjusted.Exercises.Count != baseline.Exercises.Count)
            return false;
        var original = baseline.Exercises.ToDictionary(x => x.Id);
        if (original.Count != adjusted.Exercises.Select(x => x.Id).Distinct().Count()) return false;
        if (adjusted.DoseAdjustmentPolicyVersion == TrainingResponsePolicy.PolicyVersion)
            return MatchesResponsePolicyBaseline(original, adjusted);
        if (adjusted.DoseAdjustmentPolicyVersion != CycleReadinessPrescriptionRule.PolicyVersion) return false;
        if (adjusted.DoseAdjustmentCyclePhase is null)
        {
            if (adjusted.DoseAdjustmentPhaseProvenance is not null) return false;
        }
        else if (!Enum.TryParse<CyclePhase>(adjusted.DoseAdjustmentCyclePhase, out var phase) ||
                 phase is CyclePhase.Unknown ||
                 adjusted.DoseAdjustmentPhaseProvenance is not (nameof(PhaseReviewProvenance.UserConfirmed) or
                     nameof(PhaseReviewProvenance.Estimated)))
            return false;
        var valid = adjusted.Exercises.All(x => original.TryGetValue(x.Id, out var source) &&
            x.ExerciseId == source.ExerciseId && x.Sets >= MinimumWorkingSets && x.Sets <= source.Sets &&
            x.OptionalSets >= NoOptionalSets && x.OptionalSets < x.Sets && x.OptionalSets <= source.OptionalSets &&
            x.Reps == source.Reps && x.DurationSeconds == source.DurationSeconds && x.IsOptional == source.IsOptional &&
            x.TargetRepetitionsInReserve == source.TargetRepetitionsInReserve && x.PlanningSlotId == source.PlanningSlotId);
        if (!valid) return false;
        var changed = adjusted.Exercises.Where(x => x.Sets != original[x.Id].Sets || x.OptionalSets != original[x.Id].OptionalSets).ToArray();
        if (changed.Length == NoOptionalSets)
            return adjusted.DoseAdjustmentReasonCode is CycleReadinessPrescriptionRule.NoAdjustment or CycleReadinessPrescriptionRule.SafetyReviewRequired;
        if (changed.Length != SingleSetReduction) return false;
        var item = changed[0];
        var before = original[item.Id];
        return item.IsOptional && !string.IsNullOrWhiteSpace(before.PlanningSlotId) && before.Sets - item.Sets == SingleSetReduction &&
            item.OptionalSets == Math.Min(before.OptionalSets, item.Sets - MinimumWorkingSets) &&
            // Only a current daily-readiness reduction is a valid new adjustment (DK1). Phase-only and pattern reasons
            // remain readable for historical rows but can no longer be produced or accepted.
            ((adjusted.DoseAdjustmentReasonCode, adjusted.DoseAdjustmentConfidence) switch
            {
                (CycleReadinessPrescriptionRule.DailyReadinessAdjustment, nameof(CycleReadinessConfidence.Current)) => true,
                _ => false
            });
    }
}
