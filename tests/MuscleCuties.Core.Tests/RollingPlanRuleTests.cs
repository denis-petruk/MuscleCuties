using MuscleCuties.Core.Domain.Workout.Planning;

namespace MuscleCuties.Core.Tests;

public sealed class RollingPlanRuleTests
{
    private static readonly DateOnly Monday = new(2026, 6, 1);
    private static readonly DateOnly Thursday = new(2026, 6, 4);
    private static readonly DateOnly Saturday = new(2026, 6, 6);
    private static readonly DateOnly Sunday = new(2026, 6, 7);
    private static readonly DateOnly NextMonday = new(2026, 6, 8);

    [Fact]
    public void First_plan_creates_one_usable_week_without_starting_a_session()
    {
        var decision = WorkoutRollingPlanRule.Evaluate(Input(noPlan: true, occurrences: []));

        Assert.Equal(RollingPlanAction.CreateFirst, decision.Action);
        Assert.Equal(RollingPlanOutcome.Ready, decision.Outcome);
        Assert.Equal(3, decision.Occurrences.Count);
        Assert.Equal([Saturday, NextMonday, new DateOnly(2026, 6, 11)], decision.Occurrences.Select(item => item.LocalDate));
        Assert.All(decision.Occurrences, item =>
        {
            Assert.Equal(RollingOccurrenceAction.Create, item.Action);
            Assert.Equal(4, item.Sets);
            Assert.False(item.IsStarted);
            Assert.Null(item.OccurrenceId);
        });
        Assert.Empty(decision.MissedPriorityOccurrenceIds);
        Assert.Contains(RollingPlanReason.FirstPlanCreated, decision.ReasonCodes);
        Assert.Null(decision.FuturePreference);
    }

    [Fact]
    public void Existing_plan_keeps_identity_and_started_history()
    {
        var started = Occurrence(Guid.NewGuid(), Saturday, started: true, sets: 4);
        var future = Occurrence(Guid.NewGuid(), NextMonday, sets: 4);
        var input = Input(occurrences: [started, future]);

        var decision = WorkoutRollingPlanRule.Evaluate(input);

        Assert.Equal(RollingPlanAction.Keep, decision.Action);
        Assert.Equal(RollingPlanOutcome.Ready, decision.Outcome);
        Assert.Collection(decision.Occurrences,
            item => Assert.Equal((started.OccurrenceId, RollingOccurrenceAction.Keep, true),
                (item.OccurrenceId, item.Action, item.IsStarted)),
            item => Assert.Equal((future.OccurrenceId, RollingOccurrenceAction.Keep, false),
                (item.OccurrenceId, item.Action, item.IsStarted)));
        Assert.False(decision.RequiresReplacementConfirmation);
        Assert.False(decision.RequiresSafetyReview);
    }

    [Fact]
    public void Same_input_is_deterministic_for_concurrent_equivalent_opens()
    {
        var input = Input(occurrences: [Occurrence(Guid.NewGuid(), Saturday)]);
        var first = WorkoutRollingPlanRule.Evaluate(input);
        var second = WorkoutRollingPlanRule.Evaluate(input with { });

        Assert.Equal(first.Action, second.Action);
        Assert.Equal(first.Outcome, second.Outcome);
        Assert.Equal(first.Fingerprint, second.Fingerprint);
        Assert.Equal(first.Occurrences, second.Occurrences);
        Assert.Equal(first.ReasonCodes, second.ReasonCodes);
    }

    [Fact]
    public void Missed_priority_moves_to_next_free_safe_opportunity_without_doubling_or_history_rewrite()
    {
        var completedMonday = Occurrence(Guid.NewGuid(), Monday, completed: true, priority: true, sets: 4);
        var missedThursday = Occurrence(Guid.NewGuid(), Thursday, priority: true, missed: true, sets: 4);
        var recoveryMonday = Occurrence(Guid.NewGuid(), NextMonday, recovery: true, sets: 2);
        var input = Input(occurrences: [completedMonday, missedThursday, recoveryMonday],
            exposures: [new RollingExposure(Guid.NewGuid(), Monday, 11, 4, 4, false, true)]);

        var decision = WorkoutRollingPlanRule.Evaluate(input);

        Assert.Equal(RollingPlanAction.ReviseFuture, decision.Action);
        Assert.Equal(RollingPlanOutcome.Adapted, decision.Outcome);
        Assert.Equal([missedThursday.OccurrenceId], decision.MissedPriorityOccurrenceIds);
        Assert.Contains(RollingPlanReason.MissedPriorityCarried, decision.ReasonCodes);
        var carried = decision.Occurrences.Single(item => item.OccurrenceId == missedThursday.OccurrenceId);
        Assert.Equal(RollingOccurrenceAction.CarryPriority, carried.Action);
        Assert.Equal(Saturday, carried.LocalDate);
        Assert.Equal(4, carried.Sets);
        Assert.True(carried.IsCarriedPriority);
        Assert.Equal(Thursday, carried.OriginalLocalDate);
        Assert.Single(decision.Occurrences, item => item.LocalDate == Saturday);
        Assert.Equal(4, decision.Occurrences.Where(item => item.LocalDate == Saturday).Sum(item => item.Sets));
        Assert.Equal(RollingOccurrenceAction.Keep,
            decision.Occurrences.Single(item => item.OccurrenceId == completedMonday.OccurrenceId).Action);
        Assert.Equal(RollingOccurrenceAction.Keep,
            decision.Occurrences.Single(item => item.OccurrenceId == recoveryMonday.OccurrenceId).Action);
        Assert.True(input.Occurrences.Single(item => item.OccurrenceId == completedMonday.OccurrenceId).IsCompleted);
    }

    [Fact]
    public void Local_date_boundary_changes_missed_handling()
    {
        var thursday = Occurrence(Guid.NewGuid(), Thursday, priority: true, sets: 4);
        var beforeReturn = Input(localDate: Thursday, occurrences: [thursday]);
        var afterReturn = Input(localDate: new DateOnly(2026, 6, 5), occurrences: [thursday]);

        var before = WorkoutRollingPlanRule.Evaluate(beforeReturn);
        var after = WorkoutRollingPlanRule.Evaluate(afterReturn);

        Assert.Equal(RollingPlanAction.Keep, before.Action);
        Assert.Equal(RollingPlanOutcome.Ready, before.Outcome);
        Assert.Empty(before.MissedPriorityOccurrenceIds);
        Assert.Equal(RollingPlanAction.ReviseFuture, after.Action);
        Assert.Equal(RollingPlanOutcome.Adapted, after.Outcome);
        Assert.Equal([thursday.OccurrenceId], after.MissedPriorityOccurrenceIds);
        Assert.NotEqual(before.Fingerprint, after.Fingerprint);
    }

    [Fact]
    public void Explicit_rest_is_one_occurrence_and_never_changes_future_preference()
    {
        var today = Occurrence(Guid.NewGuid(), Saturday, sets: 4);
        var future = Occurrence(Guid.NewGuid(), NextMonday, sets: 4);
        var input = Input(occurrences: [today, future]) with
        {
            Intent = new RollingIntent(RestOccurrenceId: today.OccurrenceId)
        };

        var decision = WorkoutRollingPlanRule.Evaluate(input);

        Assert.Equal(RollingPlanOutcome.Rest, decision.Outcome);
        Assert.Equal(RollingPlanAction.ReviseFuture, decision.Action);
        Assert.Contains(RollingPlanReason.ExplicitRest, decision.ReasonCodes);
        var rested = decision.Occurrences.Single(item => item.OccurrenceId == today.OccurrenceId);
        Assert.Equal(RollingOccurrenceAction.Rest, rested.Action);
        Assert.True(rested.IsRest);
        Assert.Equal(0, rested.Sets);
        Assert.Equal(RollingOccurrenceAction.Keep,
            decision.Occurrences.Single(item => item.OccurrenceId == future.OccurrenceId).Action);
        Assert.Null(decision.FuturePreference);
    }

    [Fact]
    public void One_off_move_changes_only_target_and_can_record_separate_future_preference()
    {
        var saturday = Occurrence(Guid.NewGuid(), Saturday, sets: 4);
        var nextMonday = Occurrence(Guid.NewGuid(), NextMonday, sets: 4);
        var preference = new RollingFuturePreference(new HashSet<DayOfWeek> { DayOfWeek.Sunday, DayOfWeek.Wednesday }, 2);
        var input = Input(occurrences: [saturday, nextMonday], weekdays: [DayOfWeek.Monday, DayOfWeek.Thursday, DayOfWeek.Saturday, DayOfWeek.Sunday]) with
        {
            Intent = new RollingIntent(OneOffMoveOccurrenceId: saturday.OccurrenceId, MoveTargetDate: Sunday,
                FuturePreference: preference)
        };

        var decision = WorkoutRollingPlanRule.Evaluate(input);

        Assert.Equal(RollingPlanOutcome.Adapted, decision.Outcome);
        Assert.Contains(RollingPlanReason.OneOffMove, decision.ReasonCodes);
        var moved = decision.Occurrences.Single(item => item.OccurrenceId == saturday.OccurrenceId);
        Assert.Equal(RollingOccurrenceAction.Move, moved.Action);
        Assert.Equal(Sunday, moved.LocalDate);
        Assert.Equal(Saturday, moved.OriginalLocalDate);
        Assert.Equal(RollingOccurrenceAction.Keep,
            decision.Occurrences.Single(item => item.OccurrenceId == nextMonday.OccurrenceId).Action);
        Assert.Equal(preference, decision.FuturePreference);
        Assert.Equal(new HashSet<DayOfWeek> { DayOfWeek.Sunday, DayOfWeek.Wednesday },
            decision.FuturePreference!.AvailableWeekdays);

        var blocked = WorkoutRollingPlanRule.Evaluate(Input(occurrences: [saturday, nextMonday]) with
        {
            Intent = new RollingIntent(OneOffMoveOccurrenceId: saturday.OccurrenceId, MoveTargetDate: NextMonday)
        });
        Assert.Equal(RollingPlanOutcome.Unsolved, blocked.Outcome);
        Assert.Contains(RollingPlanReason.MoveTargetUnavailable, blocked.ReasonCodes);
    }

    [Fact]
    public void Undo_restores_one_occurrence_and_keeps_future_preference_separate()
    {
        var adjustmentId = Guid.NewGuid();
        var moved = Occurrence(Guid.NewGuid(), Sunday, sets: 4, originalDate: Saturday, adjustmentId: adjustmentId);
        var future = Occurrence(Guid.NewGuid(), NextMonday, sets: 4);
        var preference = new RollingFuturePreference(new HashSet<DayOfWeek> { DayOfWeek.Wednesday }, 1);
        var input = Input(occurrences: [moved, future], weekdays: [DayOfWeek.Monday, DayOfWeek.Thursday, DayOfWeek.Saturday, DayOfWeek.Sunday]) with
        {
            Intent = new RollingIntent(UndoAdjustmentId: adjustmentId, FuturePreference: preference)
        };

        var decision = WorkoutRollingPlanRule.Evaluate(input);

        Assert.Equal(RollingPlanAction.ReviseFuture, decision.Action);
        Assert.Equal(RollingPlanOutcome.Adapted, decision.Outcome);
        Assert.Contains(RollingPlanReason.UndoApplied, decision.ReasonCodes);
        var restored = decision.Occurrences.Single(item => item.OccurrenceId == moved.OccurrenceId);
        Assert.Equal(RollingOccurrenceAction.Restore, restored.Action);
        Assert.Equal(Saturday, restored.LocalDate);
        Assert.Equal(4, restored.Sets);
        Assert.Equal(RollingOccurrenceAction.Keep,
            decision.Occurrences.Single(item => item.OccurrenceId == future.OccurrenceId).Action);
        Assert.Equal(preference, decision.FuturePreference);
        Assert.Equal(Sunday, moved.LocalDate);
    }

    [Fact]
    public void Replacement_requires_explicit_confirmation_and_changes_only_future()
    {
        var started = Occurrence(Guid.NewGuid(), Saturday, started: true, sets: 4);
        var future = Occurrence(Guid.NewGuid(), NextMonday, sets: 4);
        var unconfirmed = WorkoutRollingPlanRule.Evaluate(Input(occurrences: [started, future]) with
        {
            Intent = new RollingIntent(ExplicitReplace: true)
        });

        Assert.Equal(RollingPlanAction.Keep, unconfirmed.Action);
        Assert.Equal(RollingPlanOutcome.Ready, unconfirmed.Outcome);
        Assert.True(unconfirmed.RequiresReplacementConfirmation);
        Assert.Contains(RollingPlanReason.ReplacementConfirmationRequired, unconfirmed.ReasonCodes);
        Assert.All(unconfirmed.Occurrences, item => Assert.Equal(RollingOccurrenceAction.Keep, item.Action));
        Assert.Equal([started.OccurrenceId, future.OccurrenceId],
            unconfirmed.Occurrences.Select(item => item.OccurrenceId));

        var confirmed = WorkoutRollingPlanRule.Evaluate(Input(occurrences: [started, future]) with
        {
            Intent = new RollingIntent(ExplicitReplace: true, ReplacementConfirmed: true)
        });
        Assert.Equal(RollingPlanAction.ReplaceFuture, confirmed.Action);
        Assert.Equal(RollingPlanOutcome.Adapted, confirmed.Outcome);
        Assert.False(confirmed.RequiresReplacementConfirmation);
        Assert.Contains(RollingPlanReason.ReplacementFutureOnly, confirmed.ReasonCodes);
        var preserved = confirmed.Occurrences.Single(item => item.OccurrenceId == started.OccurrenceId);
        Assert.Equal(RollingOccurrenceAction.Keep, preserved.Action);
        Assert.True(preserved.IsStarted);
        var replaced = confirmed.Occurrences.Single(item => item.SourceOccurrenceId == future.OccurrenceId);
        Assert.Equal(RollingOccurrenceAction.Create, replaced.Action);
        Assert.Null(replaced.OccurrenceId);
        Assert.Equal(NextMonday, replaced.LocalDate);
    }

    [Fact]
    public void Safety_stale_and_invalid_inputs_fail_closed_without_touching_plan()
    {
        var started = Occurrence(Guid.NewGuid(), Saturday, started: true, sets: 4);
        var future = Occurrence(Guid.NewGuid(), NextMonday, sets: 4);
        var baseInput = Input(occurrences: [started, future]);

        var pain = WorkoutRollingPlanRule.Evaluate(baseInput with
        {
            Restrictions = new RollingSafety(false, true, false)
        });
        Assert.Equal(RollingPlanOutcome.Unsolved, pain.Outcome);
        Assert.Equal(RollingPlanAction.None, pain.Action);
        Assert.True(pain.RequiresSafetyReview);
        Assert.Contains(RollingPlanReason.SafetyReviewRequired, pain.ReasonCodes);
        Assert.All(pain.Occurrences, item => Assert.Equal(RollingOccurrenceAction.Keep, item.Action));

        var staleSafety = WorkoutRollingPlanRule.Evaluate(baseInput with
        {
            Restrictions = new RollingSafety(false, false, true)
        });
        Assert.Equal(RollingPlanOutcome.Unsolved, staleSafety.Outcome);
        Assert.True(staleSafety.RequiresSafetyReview);
        Assert.Contains(RollingPlanReason.StaleSafetyVersion, staleSafety.ReasonCodes);

        var staleCatalog = WorkoutRollingPlanRule.Evaluate(baseInput with { CatalogVersion = "MC-CATALOG-V3.0" });
        Assert.Equal(RollingPlanOutcome.Unsolved, staleCatalog.Outcome);
        Assert.Contains(RollingPlanReason.StaleCatalogVersion, staleCatalog.ReasonCodes);
        Assert.All(staleCatalog.Occurrences, item => Assert.Equal(RollingOccurrenceAction.Keep, item.Action));

        var staleEvidence = WorkoutRollingPlanRule.Evaluate(baseInput with { EvidenceFingerprint = "evidence-2" });
        Assert.Equal(RollingPlanOutcome.Unsolved, staleEvidence.Outcome);
        Assert.Contains(RollingPlanReason.StaleEvidenceVersion, staleEvidence.ReasonCodes);

        var noContent = WorkoutRollingPlanRule.Evaluate(baseInput with
        {
            Restrictions = new RollingSafety(false, false, false, HasEligibleContent: false)
        });
        Assert.Equal(RollingPlanOutcome.Unsolved, noContent.Outcome);
        Assert.Contains(RollingPlanReason.NoEligibleContent, noContent.ReasonCodes);

        var blocked = WorkoutRollingPlanRule.Evaluate(baseInput with
        {
            Restrictions = new RollingSafety(false, false, false, BlockedOccurrenceIds: [future.OccurrenceId])
        });
        Assert.Equal(RollingPlanOutcome.Unsolved, blocked.Outcome);
        Assert.True(blocked.RequiresSafetyReview);

        var invalid = WorkoutRollingPlanRule.Evaluate(baseInput with { AccountId = Guid.Empty });
        Assert.Equal(RollingPlanOutcome.Unsolved, invalid.Outcome);
        Assert.Contains(RollingPlanReason.InvalidAccount, invalid.ReasonCodes);
    }

    [Fact]
    public void New_training_days_move_every_unstarted_session_in_order_and_a_repeat_moves_nothing()
    {
        RollingOccurrence[] sessions = [Session(1), Session(3), Session(5)];
        var input = ChangingDays(sessions, DayOfWeek.Tuesday, DayOfWeek.Thursday, DayOfWeek.Saturday);

        var decision = WorkoutRollingPlanRule.Evaluate(input);

        Assert.Equal(RollingPlanOutcome.Adapted, decision.Outcome);
        Assert.Contains(RollingPlanReason.TrainingDaysChanged, decision.ReasonCodes);
        Assert.Equal(sessions.Select(item => (Guid?)item.OccurrenceId), decision.Occurrences.Select(item => item.OccurrenceId));
        Assert.Equal([June(2), June(4), June(6)], decision.Occurrences.Select(item => item.LocalDate));
        Assert.All(decision.Occurrences, item => Assert.Equal(4, item.Sets));

        var repeat = WorkoutRollingPlanRule.Evaluate(input with
        {
            Occurrences = decision.Occurrences
                .Select((item, index) => sessions[index] with { LocalDate = item.LocalDate }).ToArray()
        });
        Assert.All(repeat.Occurrences, item => Assert.Equal(RollingOccurrenceAction.Keep, item.Action));
    }

    [Fact]
    public void New_training_days_leave_completed_and_started_sessions_alone()
    {
        RollingOccurrence[] sessions =
            [Session(1) with { IsCompleted = true, IsStarted = true }, Session(3) with { IsStarted = true }, Session(5)];

        var decision = WorkoutRollingPlanRule.Evaluate(
            ChangingDays(sessions, DayOfWeek.Tuesday, DayOfWeek.Thursday, DayOfWeek.Saturday));

        Assert.Equal([June(1), June(3), June(6)], decision.Occurrences.Select(item => item.LocalDate));
    }

    [Fact]
    public void Sessions_that_do_not_fit_the_horizon_change_nothing()
    {
        var sessions = Enumerable.Range(1, 5).Select(Session).ToArray();

        var decision = WorkoutRollingPlanRule.Evaluate(ChangingDays(sessions, DayOfWeek.Saturday));

        Assert.Equal(RollingPlanOutcome.Unsolved, decision.Outcome);
        Assert.Contains(RollingPlanReason.NoSafeOpportunity, decision.ReasonCodes);
        Assert.All(decision.Occurrences, item => Assert.Equal(RollingOccurrenceAction.Keep, item.Action));
    }

    [Fact]
    public void An_accepted_plan_keeps_its_dates_when_the_training_days_change()
    {
        var sessions = Enumerable.Range(1, 5).Select(Session).ToArray();
        var input = ChangingDays(sessions, DayOfWeek.Saturday);

        var decision = WorkoutRollingPlanRule.Evaluate(input with
            { ActivePlan = input.ActivePlan! with { IsRolling = false } });

        Assert.Equal(RollingPlanOutcome.Ready, decision.Outcome);
        Assert.Equal(sessions.Select(item => item.LocalDate), decision.Occurrences.Select(item => item.LocalDate));
    }

    [Fact]
    public void One_time_move_takes_a_rest_day_even_next_to_a_session_unless_safety_refuses()
    {
        RollingOccurrence[] sessions = [Session(1), Session(3), Session(5)];
        var input = ChangingDays(sessions, DayOfWeek.Monday, DayOfWeek.Wednesday, DayOfWeek.Friday);
        RollingPlanDecision Move(int session, int day, RollingSafety? safety = null) =>
            WorkoutRollingPlanRule.Evaluate(input with
            {
                Restrictions = safety ?? input.Restrictions,
                Intent = new RollingIntent(OneOffMoveOccurrenceId: sessions[session].OccurrenceId,
                    MoveTargetDate: June(day))
            });

        var saturday = Move(2, 6);
        Assert.Equal(RollingOccurrenceAction.Move, saturday.Occurrences[2].Action);
        Assert.Equal(June(6), saturday.Occurrences[2].LocalDate);

        // Tuesday is next to Monday's session for the same muscles: a warning in the sheet, not a refusal.
        Assert.Equal(RollingMoveBlock.Recovery, WorkoutRollingPlanRule.MoveBlock(sessions[1], June(2), June(1), sessions));
        Assert.Equal(June(2), Move(1, 2).Occurrences[1].LocalDate);
        var pain = Move(2, 6, new RollingSafety(false, true, false));
        Assert.Equal(RollingPlanOutcome.Unsolved, pain.Outcome);
        Assert.True(pain.RequiresSafetyReview);
    }

    private static DateOnly June(int day) => new(2026, 6, day);

    private static RollingOccurrence Session(int day) =>
        Occurrence(Guid.NewGuid(), June(day), priority: true) with { MuscleGroups = new HashSet<string> { "glutes" } };

    private static RollingPlanInput ChangingDays(RollingOccurrence[] sessions, params DayOfWeek[] days) =>
        Input(localDate: Monday, occurrences: sessions, weekdays: days);

    private static RollingOccurrence Occurrence(Guid id, DateOnly date, int sets = 4, bool priority = false,
        bool missed = false, bool completed = false, bool started = false, bool recovery = false,
        DateOnly? originalDate = null, Guid? adjustmentId = null) =>
        new(id, date, DayOrder: 1, IsPriority: priority, IsOptional: false, IsRest: false, IsCompleted: completed,
            IsStarted: started, IsMissed: missed, Sets: sets, IsRecovery: recovery,
            OriginalLocalDate: originalDate, AdjustmentId: adjustmentId, OriginalSets: originalDate is null ? 0 : sets);

    private static RollingPlanInput Input(bool noPlan = false, IReadOnlyList<RollingOccurrence>? occurrences = null,
        DateOnly? localDate = null, DayOfWeek[]? weekdays = null, IReadOnlyList<RollingExposure>? exposures = null)
    {
        var activePlan = noPlan ? null : new RollingPlanState(Guid.NewGuid(), Guid.NewGuid(), 1,
            "MC-CATALOG-V2.0", "evidence-1", Monday);
        return new RollingPlanInput(
            AccountId: Guid.Parse("11111111-1111-1111-1111-111111111111"),
            LocalDate: localDate ?? Saturday,
            TimeZoneId: "Europe/Berlin",
            TimeZoneVersion: 1,
            Strategy: new RollingStrategy("Strength", "GeneralStrength", 3, 45, 4),
            Cycle: new RollingCycleState(1),
            ActivePlan: activePlan,
            ActiveSession: null,
            Occurrences: occurrences ?? [],
            CompletedExposures: exposures ?? [],
            AvailableWeekdays: new HashSet<DayOfWeek>(weekdays ?? [DayOfWeek.Monday, DayOfWeek.Thursday, DayOfWeek.Saturday]),
            Restrictions: new RollingSafety(false, false, false),
            CatalogVersion: "MC-CATALOG-V2.0",
            EvidenceFingerprint: "evidence-1",
            Intent: new RollingIntent());
    }
}
