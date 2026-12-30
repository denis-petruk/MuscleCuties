using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace MuscleCuties.Core.Domain.Workout.Planning;

/// <summary>Deterministic rolling-plan decision: local dates, miss carry, future-only changes and safety gates.</summary>
public static class WorkoutRollingPlanRule
{
    public const string PolicyVersion = "MC-ROLLING-PLAN-1.0";
    private const int MissedPriorityHorizonDays = 28;

    public static RollingPlanDecision Evaluate(RollingPlanInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var allKeep = KeepAll(input);
        if (input.AccountId == Guid.Empty)
            return Fail(input, allKeep, RollingPlanReason.InvalidAccount);
        if (input.LocalDate == default || input.AvailableWeekdays is null)
            return Fail(input, allKeep, RollingPlanReason.InvalidInput);
        if (string.IsNullOrWhiteSpace(input.TimeZoneId) || input.TimeZoneVersion <= 0)
            return Fail(input, allKeep, RollingPlanReason.TimeZoneRequired);
        if (input.Strategy is null || input.Strategy.DaysPerWeek is < 1 or > 7 ||
            input.Strategy.SessionMinutes < 1 || input.Strategy.DefaultWorkingSets < 1)
            return Fail(input, allKeep, RollingPlanReason.InvalidStrategy);
        if (input.AvailableWeekdays.Count is < 1 or > 7 || input.AvailableWeekdays.Any(day => !Enum.IsDefined(day)))
            return Fail(input, allKeep, RollingPlanReason.NoAvailableWeekdays);
        if (input.Occurrences is null || input.Occurrences.Any(occurrence => occurrence.OccurrenceId == Guid.Empty))
            return Fail(input, allKeep, RollingPlanReason.InvalidInput);
        if (input.ActivePlan is { } activePlan && (activePlan.PlanId == Guid.Empty || activePlan.RevisionId == Guid.Empty || activePlan.Version < 0))
            return Fail(input, allKeep, RollingPlanReason.InvalidInput);
        if (input.Restrictions is null)
            return Fail(input, allKeep, RollingPlanReason.InvalidInput, requiresSafetyReview: true);

        var adjustmentCount = (input.Intent.ExplicitReplace ? 1 : 0) +
            (input.Intent.OneOffMoveOccurrenceId.HasValue ? 1 : 0) +
            (input.Intent.RestOccurrenceId.HasValue ? 1 : 0) +
            (input.Intent.UndoAdjustmentId.HasValue ? 1 : 0);
        if (adjustmentCount > 1 ||
            (input.Intent.OneOffMoveOccurrenceId.HasValue && input.Intent.MoveTargetDate is null))
            return Fail(input, allKeep, RollingPlanReason.InvalidInput);

        if (input.Restrictions.IsStale)
            return Fail(input, allKeep, RollingPlanReason.StaleSafetyVersion, requiresSafetyReview: true);
        if (input.Restrictions.RequiresReview || input.Restrictions.HasUnresolvedPainOrRedFlag)
            return Fail(input, allKeep, RollingPlanReason.SafetyReviewRequired, requiresSafetyReview: true);
        var blocked = input.Restrictions.BlockedOccurrenceIds ?? [];
        if (blocked.Any(id => input.Occurrences.Any(occurrence => occurrence.OccurrenceId == id &&
                !occurrence.IsCompleted && !occurrence.IsStarted)))
            return Fail(input, allKeep, RollingPlanReason.SafetyReviewRequired, requiresSafetyReview: true);

        if (input.ActivePlan is { } plan)
        {
            if (!string.Equals(plan.CatalogVersion, input.CatalogVersion, StringComparison.Ordinal))
                return Fail(input, allKeep, RollingPlanReason.StaleCatalogVersion);
            if (!string.Equals(plan.EvidenceFingerprint, input.EvidenceFingerprint, StringComparison.Ordinal))
                return Fail(input, allKeep, RollingPlanReason.StaleEvidenceVersion);
        }
        if (!input.Restrictions.HasEligibleContent)
            return Fail(input, allKeep, RollingPlanReason.NoEligibleContent);

        if (input.ActivePlan is null)
            return CreateFirstPlan(input);

        var keep = allKeep.ToArray();

        if (input.Intent.ExplicitReplace)
        {
            if (!input.Intent.ReplacementConfirmed)
                return CreateDecision(input, RollingPlanAction.Keep, RollingPlanOutcome.Ready,
                    [RollingPlanReason.ReplacementConfirmationRequired], keep, [], requiresReplacementConfirmation: true,
                    requiresSafetyReview: false, futurePreference: null);
            var replaced = input.Occurrences.Select(occurrence =>
                occurrence.IsCompleted || occurrence.IsStarted || occurrence.IsRest || occurrence.LocalDate < input.LocalDate
                    ? Keep(occurrence)
                    : new RollingOccurrencePlan(null, occurrence.LocalDate, RollingOccurrenceAction.Create,
                        false, false, false, occurrence.Sets, RollingPlanReason.ReplacementFutureOnly,
                        SourceOccurrenceId: occurrence.OccurrenceId)).ToArray();
            return CreateDecision(input, RollingPlanAction.ReplaceFuture, RollingPlanOutcome.Adapted,
                [RollingPlanReason.ReplacementFutureOnly], replaced, [],
                requiresReplacementConfirmation: false, requiresSafetyReview: false, futurePreference: null);
        }

        if (input.Intent.UndoAdjustmentId is { } undoId)
        {
            var occurrence = input.Occurrences.SingleOrDefault(item => item.AdjustmentId == undoId);
            if (occurrence is null || occurrence.IsCompleted || occurrence.IsStarted)
                return Fail(input, keep, RollingPlanReason.AdjustmentNotFound);
            var restoredDate = occurrence.OriginalLocalDate ?? occurrence.LocalDate;
            var restoredSets = occurrence.OriginalSets > 0 ? occurrence.OriginalSets : occurrence.Sets;
            var restored = keep.Select(item => item.OccurrenceId == occurrence.OccurrenceId
                ? new RollingOccurrencePlan(occurrence.OccurrenceId, restoredDate, RollingOccurrenceAction.Restore,
                    false, false, false, restoredSets, RollingPlanReason.UndoApplied,
                    occurrence.OccurrenceId, occurrence.LocalDate)
                : item).ToArray();
            return CreateDecision(input, RollingPlanAction.ReviseFuture, RollingPlanOutcome.Adapted,
                [RollingPlanReason.UndoApplied], restored, [], false, false, input.Intent.FuturePreference);
        }

        if (input.Intent.RestOccurrenceId is { } restId)
        {
            var occurrence = FindMovable(input, restId);
            if (occurrence is null)
                return Fail(input, keep, RollingPlanReason.OccurrenceNotMovable);
            var rested = keep.Select(item => item.OccurrenceId == occurrence.OccurrenceId
                ? new RollingOccurrencePlan(occurrence.OccurrenceId, occurrence.LocalDate, RollingOccurrenceAction.Rest,
                    true, false, false, 0, RollingPlanReason.ExplicitRest, occurrence.OccurrenceId,
                    occurrence.LocalDate)
                : item).ToArray();
            var restOnlyToday = occurrence.LocalDate == input.LocalDate &&
                !input.Occurrences.Any(item => item.OccurrenceId != occurrence.OccurrenceId &&
                    item.LocalDate == input.LocalDate && !item.IsRest && !item.IsCompleted);
            return CreateDecision(input, RollingPlanAction.ReviseFuture,
                restOnlyToday ? RollingPlanOutcome.Rest : RollingPlanOutcome.Adapted,
                [RollingPlanReason.ExplicitRest], rested, [], false, false, input.Intent.FuturePreference);
        }

        if (input.Intent.OneOffMoveOccurrenceId is { } moveId)
        {
            var occurrence = FindMovable(input, moveId);
            var target = input.Intent.MoveTargetDate!.Value;
            if (occurrence is null)
                return Fail(input, keep, RollingPlanReason.MoveTargetUnavailable);
            var block = MoveBlock(occurrence, target, input.LocalDate, input.Occurrences);
            // A neighbouring session for the same muscles is a warning the person has seen, not a refusal.
            if (block is not (null or RollingMoveBlock.Current or RollingMoveBlock.Recovery))
                return Fail(input, keep, RollingPlanReason.MoveTargetUnavailable);
            var moved = keep.Select(item => item.OccurrenceId == occurrence.OccurrenceId
                ? new RollingOccurrencePlan(occurrence.OccurrenceId, target, RollingOccurrenceAction.Move,
                    false, false, false, occurrence.Sets, RollingPlanReason.OneOffMove,
                    occurrence.OccurrenceId, occurrence.LocalDate)
                : item).ToArray();
            return CreateDecision(input, RollingPlanAction.ReviseFuture, RollingPlanOutcome.Adapted,
                [RollingPlanReason.OneOffMove], moved, [], false, false, input.Intent.FuturePreference);
        }

        var preference = input.Intent.FuturePreference;
        if (preference is not null && (preference.AvailableWeekdays is null ||
                preference.AvailableWeekdays.Count is < 1 or > 7 ||
                preference.AvailableWeekdays.Any(day => !Enum.IsDefined(day)) ||
                preference.SessionsPerWeek is < 1 or > 7))
            return Fail(input, keep, RollingPlanReason.InvalidInput);
        var weekdays = preference?.AvailableWeekdays ?? input.AvailableWeekdays;
        if (input.ActivePlan.IsRolling &&
            input.Occurrences.Any(occurrence => IsDisplaced(occurrence, input.LocalDate, weekdays)))
            return Relocate(input, keep, weekdays);

        var missed = input.Occurrences
            .Where(occurrence => occurrence.IsPriority && !occurrence.IsCompleted && !occurrence.IsStarted &&
                !occurrence.IsRest && occurrence.LocalDate < input.LocalDate)
            .OrderBy(occurrence => occurrence.LocalDate).ThenBy(occurrence => occurrence.DayOrder)
            .ThenBy(occurrence => occurrence.OccurrenceId).ToArray();
        if (missed.Length > 0)
        {
            var occupiedDates = input.Occurrences.Select(occurrence => occurrence.LocalDate).ToHashSet();
            var carriedDates = new Dictionary<Guid, DateOnly>();
            foreach (var occurrence in missed)
            {
                var next = NextSafeOpportunity(input, weekdays, occupiedDates);
                if (next is null)
                    return Fail(input, keep, RollingPlanReason.NoSafeOpportunity);
                carriedDates[occurrence.OccurrenceId] = next.Value;
                occupiedDates.Add(next.Value);
            }
            var carried = keep.Select(item =>
            {
                var occurrence = missed.SingleOrDefault(miss => miss.OccurrenceId == item.OccurrenceId);
                return occurrence is null
                    ? item
                    : new RollingOccurrencePlan(occurrence.OccurrenceId, carriedDates[occurrence.OccurrenceId],
                        RollingOccurrenceAction.CarryPriority, false, false, true, occurrence.Sets,
                        RollingPlanReason.MissedPriorityCarried, occurrence.OccurrenceId, occurrence.LocalDate);
            }).ToArray();
            return CreateDecision(input, RollingPlanAction.ReviseFuture, RollingPlanOutcome.Adapted,
                [RollingPlanReason.MissedPriorityCarried], carried,
                carriedDates.Keys.OrderBy(id => id).ToArray(), false, false, input.Intent.FuturePreference);
        }

        if (preference is not null)
            return CreateDecision(input, RollingPlanAction.ReviseFuture, RollingPlanOutcome.Adapted,
                [RollingPlanReason.FuturePreferenceRecorded], keep, [], false, false, preference);

        return CreateDecision(input, RollingPlanAction.Keep, RollingPlanOutcome.Ready,
            [RollingPlanReason.PlanCurrent], keep, [], false, false, null);
    }

    private static RollingPlanDecision CreateFirstPlan(RollingPlanInput input)
    {
        var created = new List<RollingOccurrencePlan>();
        var dayOrder = 0;
        for (var offset = 0; offset < 7; offset++)
        {
            var date = input.LocalDate.AddDays(offset);
            if (!input.AvailableWeekdays.Contains(date.DayOfWeek)) continue;
            created.Add(new RollingOccurrencePlan(null, date, RollingOccurrenceAction.Create, false, false, false,
                input.Strategy.DefaultWorkingSets, RollingPlanReason.FirstPlanCreated));
            dayOrder++;
            if (dayOrder >= input.Strategy.DaysPerWeek) break;
        }
        if (created.Count == 0)
            return Fail(input, [], RollingPlanReason.NoAvailableWeekdays);
        return CreateDecision(input, RollingPlanAction.CreateFirst, RollingPlanOutcome.Ready,
            [RollingPlanReason.FirstPlanCreated], created, [], false, false, input.Intent.FuturePreference);
    }

    private static RollingOccurrence? FindMovable(RollingPlanInput input, Guid occurrenceId) =>
        input.Occurrences.SingleOrDefault(occurrence => occurrence.OccurrenceId == occurrenceId &&
            !occurrence.IsCompleted && !occurrence.IsStarted && !occurrence.IsRest &&
            occurrence.LocalDate >= input.LocalDate);

    private static DateOnly? NextSafeOpportunity(RollingPlanInput input, IReadOnlySet<DayOfWeek> weekdays,
        HashSet<DateOnly> occupied)
    {
        for (var offset = 0; offset <= MissedPriorityHorizonDays; offset++)
        {
            var date = input.LocalDate.AddDays(offset);
            if (!weekdays.Contains(date.DayOfWeek)) continue;
            if (occupied.Contains(date)) continue;
            return date;
        }
        return null;
    }

    /// <summary>What stands on this date, or null when it is free. Recovery only warns; the rest refuse the move.</summary>
    public static string? MoveBlock(RollingOccurrence moving, DateOnly target, DateOnly today,
        IReadOnlyList<RollingOccurrence> occurrences)
    {
        ArgumentNullException.ThrowIfNull(moving);
        ArgumentNullException.ThrowIfNull(occurrences);
        if (target == moving.LocalDate) return RollingMoveBlock.Current;
        var others = occurrences.Where(item => item.OccurrenceId != moving.OccurrenceId).ToArray();
        if (target < today || others.Any(item => item.LocalDate == target && !item.IsRest))
            return RollingMoveBlock.Taken;
        if (others.Any(item => item.LocalDate == target)) return RollingMoveBlock.RestChosen;
        return others.Any(item => Happens(item, today) && Clashes(moving, target, item, item.LocalDate))
            ? RollingMoveBlock.Recovery
            : null;
    }

    // A past session that was never started did not happen, so it needs no recovery.
    private static bool Happens(RollingOccurrence item, DateOnly today) =>
        !item.IsRest && (item.IsStarted || item.IsCompleted || item.LocalDate >= today);

    // The same rule the weekly schedule check applies: consecutive days never share a muscle group.
    private static bool Clashes(RollingOccurrence first, DateOnly firstDate, RollingOccurrence second,
        DateOnly secondDate) =>
        Math.Abs(firstDate.DayNumber - secondDate.DayNumber) == 1 &&
        first.MuscleGroups is { } a && second.MuscleGroups is { } b &&
        (a.Count == 0 || b.Count == 0 || a.Overlaps(b));

    private static bool IsUnstarted(RollingOccurrence item) => !item.IsCompleted && !item.IsStarted && !item.IsRest;

    private static bool IsHeld(RollingOccurrence item, IReadOnlySet<DayOfWeek> weekdays) =>
        item.MovedUnderWeekdays?.SetEquals(weekdays) == true;

    private static bool IsDisplaced(RollingOccurrence item, DateOnly today, IReadOnlySet<DayOfWeek> weekdays) =>
        IsUnstarted(item) && item.LocalDate >= today && !weekdays.Contains(item.LocalDate.DayOfWeek) &&
        !IsHeld(item, weekdays);

    /// <summary>
    /// Moves the sessions off the days that are no longer trained, keeping their order. A later session already on
    /// a training day slides only when the order or recovery requires it. All of them fit or nothing changes.
    /// </summary>
    private static RollingPlanDecision Relocate(RollingPlanInput input, RollingOccurrencePlan[] keep,
        IReadOnlySet<DayOfWeek> weekdays)
    {
        var today = input.LocalDate;
        var queue = input.Occurrences
            .Where(item => IsUnstarted(item) &&
                (item.LocalDate >= today ? !IsHeld(item, weekdays) : item.IsPriority))
            .OrderBy(item => item.LocalDate).ThenBy(item => item.DayOrder).ThenBy(item => item.OccurrenceId)
            .ToArray();
        var queued = queue.Select(item => item.OccurrenceId).ToHashSet();
        var fixedSessions = input.Occurrences
            .Where(item => !queued.Contains(item.OccurrenceId) && Happens(item, today)).ToArray();
        var taken = fixedSessions.Select(item => item.LocalDate)
            .Concat(input.Occurrences.Where(item => item.IsRest).Select(item => item.LocalDate)).ToHashSet();
        var moved = new Dictionary<Guid, DateOnly>();
        var shifted = new List<(RollingOccurrence Item, DateOnly Date)>();
        var displacedSeen = false;
        var previous = today.AddDays(-1);
        foreach (var item in queue)
        {
            var displaced = item.LocalDate < today || !weekdays.Contains(item.LocalDate.DayOfWeek);
            displacedSeen |= displaced;
            if (!displacedSeen || !displaced && item.LocalDate > previous &&
                !shifted.Any(other => Clashes(item, item.LocalDate, other.Item, other.Date)))
            {
                previous = item.LocalDate;
                continue;
            }
            var from = new[] { today, item.LocalDate, previous.AddDays(1) }.Max();
            DateOnly? target = null;
            for (var date = from; date <= today.AddDays(MissedPriorityHorizonDays); date = date.AddDays(1))
            {
                if (!weekdays.Contains(date.DayOfWeek) || taken.Contains(date) ||
                    fixedSessions.Any(other => Clashes(item, date, other, other.LocalDate)) ||
                    shifted.Any(other => Clashes(item, date, other.Item, other.Date)))
                    continue;
                target = date;
                break;
            }
            if (target is not { } next)
                return Fail(input, keep, RollingPlanReason.NoSafeOpportunity);
            moved[item.OccurrenceId] = next;
            shifted.Add((item, next));
            previous = next;
        }

        var missed = queue.Where(item => item.LocalDate < today && moved.ContainsKey(item.OccurrenceId))
            .Select(item => item.OccurrenceId).Order().ToArray();
        var plans = keep.Select(plan =>
        {
            if (plan.OccurrenceId is not { } id || !moved.TryGetValue(id, out var date)) return plan;
            var carried = missed.Contains(id);
            return new RollingOccurrencePlan(id, date,
                carried ? RollingOccurrenceAction.CarryPriority : RollingOccurrenceAction.Reschedule, false, false,
                carried, plan.Sets,
                carried ? RollingPlanReason.MissedPriorityCarried : RollingPlanReason.TrainingDaysChanged, id,
                plan.LocalDate);
        }).ToArray();
        var reasons = new List<string> { RollingPlanReason.TrainingDaysChanged };
        if (missed.Length > 0) reasons.Add(RollingPlanReason.MissedPriorityCarried);
        if (input.Intent.FuturePreference is not null) reasons.Add(RollingPlanReason.FuturePreferenceRecorded);
        return CreateDecision(input, RollingPlanAction.ReviseFuture, RollingPlanOutcome.Adapted, reasons, plans,
            missed, false, false, input.Intent.FuturePreference);
    }

    private static RollingOccurrencePlan Keep(RollingOccurrence occurrence) => new(
        occurrence.OccurrenceId, occurrence.LocalDate, RollingOccurrenceAction.Keep, occurrence.IsRest,
        occurrence.IsStarted, false, occurrence.Sets, RollingPlanReason.PlanCurrent);

    private static RollingOccurrencePlan[] KeepAll(RollingPlanInput input) =>
        (input.Occurrences ?? []).Select(Keep).ToArray();

    private static RollingPlanDecision Fail(RollingPlanInput input, IReadOnlyList<RollingOccurrencePlan> occurrences,
        string reason, bool requiresSafetyReview = false) =>
        CreateDecision(input, RollingPlanAction.None, RollingPlanOutcome.Unsolved, [reason], occurrences, [],
            requiresReplacementConfirmation: false, requiresSafetyReview: requiresSafetyReview,
            futurePreference: null);

    private static RollingPlanDecision CreateDecision(RollingPlanInput input, RollingPlanAction action,
        RollingPlanOutcome outcome, IReadOnlyList<string> reasons, IReadOnlyList<RollingOccurrencePlan> occurrences,
        IReadOnlyList<Guid> missedPriorityOccurrenceIds, bool requiresReplacementConfirmation,
        bool requiresSafetyReview, RollingFuturePreference? futurePreference)
    {
        var fingerprint = Fingerprint(input, action, outcome, reasons, occurrences, missedPriorityOccurrenceIds,
            requiresReplacementConfirmation, requiresSafetyReview, futurePreference);
        return new RollingPlanDecision(PolicyVersion, action, outcome, reasons, fingerprint, occurrences,
            missedPriorityOccurrenceIds, requiresReplacementConfirmation, requiresSafetyReview, futurePreference);
    }

    private static string Fingerprint(RollingPlanInput input, RollingPlanAction action, RollingPlanOutcome outcome,
        IReadOnlyList<string> reasons, IReadOnlyList<RollingOccurrencePlan> occurrences,
        IReadOnlyList<Guid> missedPriorityOccurrenceIds, bool requiresReplacementConfirmation,
        bool requiresSafetyReview, RollingFuturePreference? futurePreference)
    {
        var builder = new StringBuilder();
        void Add(object? value)
        {
            builder.Append(Convert.ToString(value, CultureInfo.InvariantCulture)).Append('|');
        }
        Add(PolicyVersion); Add(input.AccountId); Add(input.LocalDate); Add(input.TimeZoneId); Add(input.TimeZoneVersion);
        Add(input.CatalogVersion); Add(input.EvidenceFingerprint); Add(action); Add(outcome);
        if (input.Strategy is { } strategy)
        {
            Add(strategy.Goal); Add(strategy.StrengthStyle); Add(strategy.DaysPerWeek); Add(strategy.SessionMinutes);
            Add(strategy.DefaultWorkingSets); Add(strategy.IsBeginner);
        }
        if (input.Cycle is { } cycle) { Add(cycle.StableWeekIndex); Add(cycle.RecoveryWeekIndex); }
        if (input.ActivePlan is { } plan)
        {
            Add(plan.PlanId); Add(plan.RevisionId); Add(plan.Version); Add(plan.CatalogVersion);
            Add(plan.EvidenceFingerprint); Add(plan.StartDate);
        }
        if (input.ActiveSession is { } session)
        {
            Add(session.SessionId); Add(session.OccurrenceId); Add(session.ActiveTimerIntervalId);
            Add(session.TimerDeadlineUtc); Add(session.CompletedSets); Add(session.IsPaused);
        }
        foreach (var weekday in input.AvailableWeekdays.Order()) Add(weekday);
        if (input.Restrictions is { } safety)
        {
            Add(safety.RequiresReview); Add(safety.HasUnresolvedPainOrRedFlag); Add(safety.IsStale);
            Add(safety.HasEligibleContent);
            foreach (var id in (safety.BlockedOccurrenceIds ?? []).Order()) Add(id);
        }
        foreach (var occurrence in input.Occurrences.OrderBy(item => item.OccurrenceId))
        {
            Add(occurrence.OccurrenceId); Add(occurrence.LocalDate); Add(occurrence.DayOrder);
            Add(occurrence.IsPriority); Add(occurrence.IsOptional); Add(occurrence.IsRest);
            Add(occurrence.IsCompleted); Add(occurrence.IsStarted); Add(occurrence.IsMissed);
            Add(occurrence.Sets); Add(occurrence.IsRecovery); Add(occurrence.OriginalLocalDate);
            Add(occurrence.AdjustmentId); Add(occurrence.OriginalSets);
        }
        foreach (var exposure in input.CompletedExposures.OrderBy(item => item.SessionId)
                     .ThenBy(item => item.ExerciseId).ThenBy(item => item.LocalDate))
        {
            Add(exposure.SessionId); Add(exposure.LocalDate); Add(exposure.ExerciseId);
            Add(exposure.CompletedSets); Add(exposure.PlannedSets); Add(exposure.IsDeload); Add(exposure.IsComplete);
        }
        var intent = input.Intent;
        Add(intent.ExplicitReplace); Add(intent.ReplacementConfirmed); Add(intent.OneOffMoveOccurrenceId);
        Add(intent.MoveTargetDate); Add(intent.RestOccurrenceId); Add(intent.UndoAdjustmentId);
        if (intent.FuturePreference is { } preference)
        {
            Add(preference.SessionsPerWeek); Add(preference.StrengthStyle);
            foreach (var weekday in preference.AvailableWeekdays.Order()) Add(weekday);
        }
        foreach (var reason in reasons) Add(reason);
        foreach (var occurrence in occurrences)
        {
            Add(occurrence.OccurrenceId); Add(occurrence.LocalDate); Add(occurrence.Action);
            Add(occurrence.IsRest); Add(occurrence.IsStarted); Add(occurrence.IsCarriedPriority);
            Add(occurrence.Sets); Add(occurrence.ReasonCode); Add(occurrence.SourceOccurrenceId);
            Add(occurrence.OriginalLocalDate);
        }
        foreach (var id in missedPriorityOccurrenceIds) Add(id);
        Add(requiresReplacementConfirmation); Add(requiresSafetyReview);
        if (futurePreference is { } preferenceResult)
        {
            Add(preferenceResult.SessionsPerWeek); Add(preferenceResult.StrengthStyle);
            foreach (var weekday in preferenceResult.AvailableWeekdays.Order()) Add(weekday);
        }
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(builder.ToString()));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }
}
