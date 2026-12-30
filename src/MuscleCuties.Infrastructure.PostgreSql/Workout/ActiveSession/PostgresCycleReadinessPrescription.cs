using MuscleCuties.Core.Domain.Health;
using MuscleCuties.Core.Domain.Workout;
using MuscleCuties.Core.Models.Enums.Cycle;
using MuscleCuties.Core.Models.Workout.Planning;
using MuscleCuties.Infrastructure.PostgreSql.Workout.Session;

namespace MuscleCuties.Infrastructure.PostgreSql.Workout.ActiveSession;

/// <summary>What the account-wide reconciler already read, so a per-day apply does not read it again.</summary>
internal sealed record CycleReadinessPreloadedContext(DateOnly? ChangedPainDate, string? ReproductiveContextJson,
    bool InjurySafetyConcern, IReadOnlyList<CycleReadinessRecordedCycle> EstimatedCycles,
    bool EstimatedStartsAnchored);

/// <summary>A recorded cycle start the estimate may read, with the end date that bounds the day's coverage.</summary>
internal sealed record CycleReadinessRecordedCycle(DateOnly StartDate, DateOnly? EndDate);

/// <summary>The check-in columns the day-level gate reads. The rest of the row can change without moving a dose.</summary>
internal sealed record CycleReadinessCheckInInputs(DateOnly Date, string? TimeZoneId, DateTime? RecordedAtUtc,
    long Revision, int? SleepQuality, int? Energy, int? Stress, int? Pain, decimal? SleepHours);

/// <summary>The phase-log columns that decide a day's phase and its cycle link.</summary>
internal sealed record CycleReadinessPhaseInputs(Guid? CycleLogId, DateOnly LocalDate, string Phase);

/// <summary>The per-day rows the reconciler already read, so a batched apply does not read them again.</summary>
/// <param name="CheckIn">The latest check-in for the day, read only for the current day.</param>
/// <param name="PhaseLog">The latest phase log for the day, read only for the current day.</param>
/// <param name="Symptoms">The symptoms inside the pattern observation window.</param>
/// <param name="PreviousPain">The latest recorded pain before the day, still inside that window.</param>
internal sealed record CycleReadinessPreloadedDay(
    DailyReadinessLogRecord? CheckIn,
    CyclePhaseLogRecord? PhaseLog,
    IReadOnlyList<CycleSafetySymptom> Symptoms,
    int? PreviousPain);

/// <summary>
///     The inputs that determine one day's prescription. The reconciler fingerprints exactly these members, so
///     its stored fingerprint can never cover a row the day-level prescription ignored, and it must change
///     whenever an input that can change the prescription changes.
/// </summary>
/// <param name="TargetDate">The day being applied.</param>
/// <param name="ZoneId">The zone the account's observed-through day is computed in.</param>
/// <param name="PolicyVersion">The rule version the decision was made with.</param>
/// <param name="Baseline">The planned session the prescription starts from.</param>
/// <param name="CheckIn">The day's latest check-in, read only on the current day.</param>
/// <param name="Phase">The day's latest phase log, read only on the current day.</param>
/// <param name="EstimatedLatestEndDate">The newest recorded cycle's end date, read only when the estimate runs.</param>
/// <param name="EstimatedCycleStarts">The recorded starts the estimate read, in the order it read them.</param>
/// <param name="ReproductiveContextJson">The profile consent, read only when a phase survived.</param>
/// <param name="Symptoms">The symptoms inside the day's pattern window.</param>
/// <param name="PreviousPain">The latest pain recorded before the day inside that window.</param>
/// <param name="ChangedPainDate">The day a new pain was recorded for review.</param>
/// <param name="InjurySafetyConcern">Whether a recorded injury names a worsening movement or a professional's advice to avoid.</param>
internal sealed record CycleReadinessConsumedInputs(
    DateOnly TargetDate,
    string ZoneId,
    string PolicyVersion,
    PlannedPrescriptionSnapshot Baseline,
    CycleReadinessCheckInInputs? CheckIn,
    CycleReadinessPhaseInputs? Phase,
    DateOnly? EstimatedLatestEndDate,
    IReadOnlyList<DateOnly> EstimatedCycleStarts,
    string? ReproductiveContextJson,
    IReadOnlyList<CycleSafetySymptom> Symptoms,
    int? PreviousPain,
    DateOnly? ChangedPainDate,
    bool InjurySafetyConcern);

/// <summary>The day's prescription together with exactly the inputs it read.</summary>
internal sealed record CycleReadinessDayResult(
    PlannedPrescriptionSnapshot Prescription,
    CycleReadinessConsumedInputs Inputs);

/// <summary>Turns the day's readiness into the prescription the active session shows, which is the one place an overlay is applied.</summary>
internal static class PostgresCycleReadinessPrescription
{
    private const int RequiredWorkingSets = 1;

    /// <summary>Whether a recorded injury names a worsening movement or advice to avoid, the same answer for every day.</summary>
    public static Task<bool> HasInjurySafetyConcernAsync(PostgresDbContext db, Guid userId,
        CancellationToken cancellationToken) =>
        db.WorkoutInjuryLogs.AsNoTracking()
            .AnyAsync(row => row.UserId == userId &&
                row.Status != InjuryObservationRule.ClearedStatus &&
                (row.ClinicianAdvisedAvoid == true ||
                 (row.WorseningTrigger != InjuryObservationRule.NotAnsweredStorage &&
                  row.WorseningTrigger != InjuryObservationRule.NoWorseningStorage)),
                cancellationToken);

    /// <summary>Applies the cycle readiness adjustment to a stored prescription.</summary>
    public static async Task<CycleReadinessDayResult> ApplyAsync(PostgresDbContext db,
        Guid userId, DateOnly localDate, string timeZoneId, DateTimeOffset nowUtc,
        PlannedPrescriptionSnapshot prescription, CancellationToken cancellationToken,
        CycleReadinessPreloadedContext? preloaded = null,
        CycleReadinessPreloadedDay? preloadedDay = null) =>
        (await ReadDayAsync(db, userId, localDate, timeZoneId, nowUtc, prescription, cancellationToken,
            preloaded, preloadedDay).ConfigureAwait(false)).Day!;

    /// <summary>True when a symptom logged for this day deserves a notice before training.</summary>
    internal static async Task<bool> HasSymptomNoticeAsync(PostgresDbContext db, Guid userId, DateOnly day,
        string zone, DateTimeOffset now, CancellationToken ct) =>
        (await ReadDayAsync(db, userId, day, zone, now, null, ct, null, null).ConfigureAwait(false)).SymptomNotice;

    private static async Task<(bool SymptomNotice, CycleReadinessDayResult? Day)> ReadDayAsync(PostgresDbContext db,
        Guid userId, DateOnly localDate, string timeZoneId, DateTimeOffset nowUtc,
        PlannedPrescriptionSnapshot? prescription, CancellationToken cancellationToken,
        CycleReadinessPreloadedContext? preloaded, CycleReadinessPreloadedDay? preloadedDay)
    {
        DateOnly observedThrough;
        try
        {
            observedThrough = WorkoutAccountCalendarRule.LocalDate(nowUtc,
            TimeZoneInfo.FindSystemTimeZoneById(timeZoneId));
        }
        catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException) { observedThrough = DateOnly.MinValue; }
        var isCurrentDay = localDate == observedThrough;
        var checkIn = !isCurrentDay ? null
            : preloadedDay is not null ? preloadedDay.CheckIn
            : await db.DailyReadinessLogs.AsNoTracking()
                .Where(row => row.UserId == userId && row.Date == localDate)
                .OrderByDescending(row => row.PlanningRevision)
                .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        var observation = checkIn is null ? null : new TodayCheckInObservation(
            checkIn.Date, checkIn.PlanningTimeZoneId ?? string.Empty,
            checkIn.PlanningRecordedAtUtc is { } recordedAt
                ? new DateTimeOffset(DateTime.SpecifyKind(recordedAt, DateTimeKind.Utc))
                : DateTimeOffset.MinValue,
            checkIn.PlanningRevision, checkIn.PlanningSleepQuality, checkIn.Energy,
            checkIn.PlanningStress);
        var score = TodayCheckInScoreRule.Evaluate(observation, nowUtc, timeZoneId);

        var phaseLog = !isCurrentDay ? null
            : preloadedDay is not null ? preloadedDay.PhaseLog
            : await db.CyclePhaseLogs.AsNoTracking()
                .Where(row => row.UserId == userId && row.LocalDate == localDate)
                .OrderByDescending(row => row.LoggedAt)
                .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        // Registration also writes an onboarding phase log, without a cycle link.
        // Only a same-day phase entry linked by the explicit phase logging path is
        // evidence of a current confirmation.
        var phase = phaseLog?.CycleLogId is not null &&
            Enum.TryParse<CyclePhase>(phaseLog.Phase, true, out var parsedPhase) &&
            parsedPhase is CyclePhase.Menstrual or CyclePhase.Follicular or
                CyclePhase.Ovulatory or CyclePhase.Luteal
            ? parsedPhase : CyclePhase.Unknown;
        var phaseProvenance = phase == CyclePhase.Unknown
            ? PhaseReviewProvenance.Unknown : PhaseReviewProvenance.UserConfirmed;
        DateOnly? estimatedLatestEndDate = null;
        IReadOnlyList<DateOnly> estimatedCycleStarts = [];
        string? consumedReproductiveContextJson = null;
        if (phase != CyclePhase.Unknown)
        {
            var coveredCycle = await db.CycleLogs.AsNoTracking().SingleOrDefaultAsync(row => row.UserId == userId &&
                row.Id == phaseLog!.CycleLogId && row.StartDate <= localDate &&
                (row.EndDate == null || localDate < row.EndDate), cancellationToken).ConfigureAwait(false);
            var hasMenstrualAnchor = coveredCycle is not null && await db.CyclePhaseLogs.AsNoTracking()
                .AnyAsync(row => row.UserId == userId && row.CycleLogId == coveredCycle.Id &&
                    row.LocalDate == coveredCycle.StartDate && row.Phase == nameof(CyclePhase.Menstrual),
                    cancellationToken).ConfigureAwait(false);
            if (!hasMenstrualAnchor)
            {
                phase = CyclePhase.Unknown;
                phaseProvenance = PhaseReviewProvenance.Unknown;
            }
        }
        if (phase == CyclePhase.Unknown && observedThrough != DateOnly.MinValue && localDate >= observedThrough)
        {
            DateOnly[] starts;
            DateOnly? latestEndDate;
            bool anchored;
            if (preloaded is not null)
            {
                // The batch read the account-wide starts once; the day-level gate still runs here.
                starts = preloaded.EstimatedCycles.Select(cycle => cycle.StartDate).ToArray();
                latestEndDate = preloaded.EstimatedCycles.Count ==
                    WorkoutEstimatedCyclePhaseRule.RequiredRecordedStarts
                    ? preloaded.EstimatedCycles[0].EndDate
                    : null;
                anchored = preloaded.EstimatedStartsAnchored;
            }
            else
            {
                var cycles = await db.CycleLogs.AsNoTracking().Where(row => row.UserId == userId &&
                    row.StartDate <= observedThrough).OrderByDescending(row => row.StartDate)
                    .ThenByDescending(row => row.Id).Take(WorkoutEstimatedCyclePhaseRule.RequiredRecordedStarts)
                    .Select(row => new { row.Id, row.StartDate, row.EndDate })
                    .ToArrayAsync(cancellationToken).ConfigureAwait(false);
                starts = cycles.Select(row => row.StartDate).ToArray();
                latestEndDate = cycles.Length == WorkoutEstimatedCyclePhaseRule.RequiredRecordedStarts
                    ? cycles[0].EndDate
                    : null;
                var ids = cycles.Select(row => row.Id).ToArray();
                var anchors = ids.Length < WorkoutEstimatedCyclePhaseRule.RequiredRecordedStarts
                    ? []
                    : await db.CyclePhaseLogs.AsNoTracking().Where(row => row.UserId == userId &&
                        row.CycleLogId != null && ids.Contains(row.CycleLogId.Value) &&
                        row.Phase == nameof(CyclePhase.Menstrual))
                        .Select(row => new { row.CycleLogId, row.LocalDate })
                        .ToArrayAsync(cancellationToken).ConfigureAwait(false);
                anchored = cycles.Length == WorkoutEstimatedCyclePhaseRule.RequiredRecordedStarts &&
                    cycles.All(cycle => anchors.Any(anchor => anchor.CycleLogId == cycle.Id &&
                        anchor.LocalDate == cycle.StartDate));
            }
            if (starts.Length == WorkoutEstimatedCyclePhaseRule.RequiredRecordedStarts && anchored &&
                (latestEndDate is null || localDate < latestEndDate))
            {
                var estimate = WorkoutEstimatedCyclePhaseRule.Estimate(localDate, observedThrough, starts);
                if (estimate != CyclePhase.Unknown)
                {
                    phase = estimate;
                    phaseProvenance = PhaseReviewProvenance.Estimated;
                    // The estimate read the newest end date and the starts it agreed on, so a cycle date
                    // edit must rewrite this day.
                    estimatedLatestEndDate = latestEndDate;
                    estimatedCycleStarts = starts;
                }
            }
        }
        // Owner decision S-03 / Decision 5 (2026-11-09): only the consent/eligibility of cycle-phase use matters here.
        // Phase baselines and cycle pattern history are no longer read: no rule uses them to change a dose.
        if (phase != CyclePhase.Unknown)
        {
            consumedReproductiveContextJson = preloaded is not null
                ? preloaded.ReproductiveContextJson
                : await db.UserProfiles.AsNoTracking()
                    .Where(row => row.UserId == userId)
                    .Select(row => row.ReproductiveContextJson)
                    .SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
            if (!ReproductiveContextCodec.Parse(consumedReproductiveContextJson)
                    .AllowsCyclePhaseTrainingAdjustments)
            {
                phase = CyclePhase.Unknown;
                phaseProvenance = PhaseReviewProvenance.Unknown;
            }
        }

        var fromDate = localDate.AddDays(-CycleReadinessPrescriptionRule.PatternObservationWindowDays);
        var symptoms = preloadedDay is not null
            ? preloadedDay.Symptoms
            : await db.SymptomLogs.AsNoTracking().Where(row => row.UserId == userId &&
                row.Date >= fromDate && row.Date <= localDate)
                .OrderBy(row => row.Id)
                .Select(row => new CycleSafetySymptom(row.Date, row.SymptomType, row.Severity))
                .ToArrayAsync(cancellationToken).ConfigureAwait(false);
        var previousPain = preloadedDay is not null
            ? preloadedDay.PreviousPain
            : await db.DailyReadinessLogs.AsNoTracking().Where(row => row.UserId == userId &&
                row.Date >= fromDate && row.Date < localDate && row.Pain != null)
                .OrderByDescending(row => row.Date).Select(row => row.Pain)
                .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        var changedPainDate = preloaded is not null
            ? preloaded.ChangedPainDate
            : await db.WorkoutAccountPlanningStates.AsNoTracking().Where(row => row.UserId == userId)
                .Select(row => row.CycleReadinessPainReviewDate).SingleOrDefaultAsync(cancellationToken)
                .ConfigureAwait(false);
        var safety = CycleReadinessSafetyRule.Evaluate(localDate, phase, phase != CyclePhase.Unknown,
            checkIn?.Pain, previousPain, symptoms);
        if (prescription is null) return (safety.SymptomNotice, null);
        // Owner rule: nothing recorded here withholds the session. New pain without a named area eases the day like a
        // familiar symptom does; a logged injury only leaves out the exercises that load it (InjuredExercises). The
        // injury answer stays a consumed input, so a day held by the earlier rule is rebuilt when the injury changes.
        var injurySafetyConcern = preloaded is not null
            ? preloaded.InjurySafetyConcern
            : await HasInjurySafetyConcernAsync(db, userId, cancellationToken).ConfigureAwait(false);
        var decision = CycleReadinessPrescriptionRule.Evaluate(new CycleReadinessPrescriptionInput(
            phase, phaseProvenance,
            null, score, safety.NewPain || changedPainDate == localDate,
            prescription.Exercises.Select(exercise => new CycleReadinessExercise(
                exercise.Id, exercise.Sets, exercise.OptionalSets, exercise.IsOptional,
                exercise.PlanningSlotId is not null)).ToArray(),
            PatternObservations: null,
            EvaluationDate: localDate, SleepHours: checkIn?.SleepHours, RoutineSymptoms: safety.RoutineSymptoms,
            PhaseEstimateReliable: phaseProvenance == PhaseReviewProvenance.Estimated,
            Approval: PlanningReleaseApproval.CycleReadinessPrescription));
        var adjusted = prescription with
        {
            Exercises = prescription.Exercises.Select(exercise => exercise.Id == decision.AdjustedPrescriptionId &&
                decision.AdjustedSets is { } adjustedSets
                ? exercise with { Sets = adjustedSets, OptionalSets = Math.Min(exercise.OptionalSets, adjustedSets - RequiredWorkingSets) }
                : exercise).ToArray(),
            DoseAdjustmentReasonCode = decision.ReasonCode,
            DoseAdjustmentPolicyVersion = CycleReadinessPrescriptionRule.PolicyVersion,
            DoseAdjustmentCheckInRevision = decision.CheckInRevision,
            DoseAdjustmentCyclePhase = decision.EvidencedPhase?.ToString(),
            DoseAdjustmentPhaseProvenance = decision.EvidencedPhase is null ? null : phaseProvenance.ToString(),
            DoseAdjustmentConfidence = decision.Confidence.ToString()
        };
        return (safety.SymptomNotice, new CycleReadinessDayResult(adjusted, new CycleReadinessConsumedInputs(
            localDate, timeZoneId, CycleReadinessPrescriptionRule.PolicyVersion, prescription,
            checkIn is null ? null : new CycleReadinessCheckInInputs(checkIn.Date, checkIn.PlanningTimeZoneId,
                checkIn.PlanningRecordedAtUtc, checkIn.PlanningRevision, checkIn.PlanningSleepQuality, checkIn.Energy,
                checkIn.PlanningStress, checkIn.Pain, checkIn.SleepHours),
            phaseLog is null ? null : new CycleReadinessPhaseInputs(phaseLog.CycleLogId, phaseLog.LocalDate,
                phaseLog.Phase),
            estimatedLatestEndDate, estimatedCycleStarts, consumedReproductiveContextJson,
            symptoms, previousPain, changedPainDate, injurySafetyConcern)));
    }
}
