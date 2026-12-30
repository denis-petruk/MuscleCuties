using System.Globalization;
using MuscleCuties.Core.Domain.Workout.Planning;
using MuscleCuties.Infrastructure.Cloud;
using MuscleCuties.UI.Services.Exercise;
using MuscleCuties.UI.Models.UI.Workout;
using MuscleCuties.UI.Services.Exercise;
using MuscleCuties.UI.Services.Formatting;
using MuscleCuties.UI.Services.Localization;
using MuscleCuties.UI.ViewModels.Dashboard;
using MuscleCuties.UI.ViewModels.Workout;
using MuscleCuties.UseCases.Features.Dashboard.CheckIn;
using MuscleCuties.UseCases.Features.Dashboard.Overview.Contracts;
using MuscleCuties.UseCases.Features.Profile.UnitsDisplay;
using MuscleCuties.UseCases.Features.Profile.UnitsDisplay.Contracts;
using MuscleCuties.UseCases.Features.Cycle.Overview;
using MuscleCuties.UseCases.Features.Workout.ActiveSession;
using MuscleCuties.UseCases.Features.Workout.Contracts;
using MuscleCuties.UseCases.Features.Workout.Session;
using MuscleCuties.UseCases.Features.Workout.Session.Contracts;
using MuscleCuties.UseCases.Features.Workout.Planning;
using MuscleCuties.UseCases.Features.Workout.Planning.Contracts;
using Xunit;

namespace MuscleCuties.Mobile.Contracts.Tests;

public sealed partial class WorkoutSessionWorkflowTests
{
    [Fact]
    public async Task Locked_resume_uses_exact_session_without_requiring_a_new_start_menu()
    {
        var owner = Guid.NewGuid();
        var active = Guid.NewGuid();
        var occurrence = Guid.Parse("00000011-0000-0000-0000-000000000000");
        var locked = Ready(occurrence) with { Kind = ReadyWorkoutKind.Returning, CanStart = false,
            CanResume = true, ActiveSessionId = active, PlanId = null, RevisionId = null, PlanVersion = null, Occurrences = [] };
        var exact = Snapshot(active) with { PlannedWorkoutDayId = 17, OccurrenceId = occurrence };
        List<ReadySessionRoute> routes = [];
        var intent = new WorkoutStartIntent(id => Task.FromResult<ActiveWorkoutSessionSnapshot?>(id == active ? exact : null),
            _ => throw new InvalidOperationException("Resume must never POST Start."), route => { routes.Add(route); return Task.CompletedTask; });
        Task<bool> Tap(ReadyWorkoutState s) => intent.OpenReadyAsync(s, 17, _ => Task.FromResult<Guid?>(owner), () => true);
        Assert.True(await Tap(locked));
        Assert.Equal(new ReadySessionRoute(17, active, occurrence), Assert.Single(routes));
        foreach (var invalid in new[] { locked with { ActiveSessionId = Guid.NewGuid() }, locked with { IsOffline = true },
                 locked with { OccurrenceId = Guid.NewGuid() } })
            Assert.False(await Tap(invalid));
        Assert.Single(routes);
        // An open timing interval left by a process kill is reported as the session's pending write;
        // Resume only reads the exact session, so it stays available and still never POSTs Start.
        Assert.True(await Tap(locked with { PendingWriteId = Guid.NewGuid() }));
        Assert.Equal(2, routes.Count);
        Assert.All(routes, route => Assert.Equal(new ReadySessionRoute(17, active, occurrence), route));
    }

    [Fact]
    public async Task Ready_start_reconciles_ambiguous_response_then_uses_returned_session_from_either_tab()
    {
        var account = Guid.NewGuid(); var occurrence = Guid.Parse("00000011-0000-0000-0000-000000000000"); var returned = Guid.NewGuid();
        var state = Ready(occurrence);
        var posted = new List<StartWorkoutSessionCommand>();
        var routes = new List<ReadySessionRoute>();
        var reads = new List<Guid>();
        var intent = new WorkoutStartIntent(id =>
        {
            reads.Add(id);
            return Task.FromResult<ActiveWorkoutSessionSnapshot?>(id == returned
                ? Snapshot(returned) with { OccurrenceId = occurrence, PlannedWorkoutDayId = 17 } : null);
        }, cmd =>
        {
            posted.Add(cmd);
            if (posted.Count == 1) throw new HttpRequestException();
            return Task.FromResult(Snapshot(returned) with { OccurrenceId = occurrence, PlannedWorkoutDayId = 17 });
        }, r => { routes.Add(r); return Task.CompletedTask; });
        Task<bool> Tap(ReadyWorkoutState selected) => intent.OpenReadyAsync(selected, 17,
            _ => Task.FromResult<Guid?>(account), () => true);
        await Assert.ThrowsAsync<HttpRequestException>(() => Tap(state));
        Assert.Empty(routes);
        Assert.True(await Tap(state));
        Assert.Equal(posted[0], posted[1]);
        Assert.Equal(posted[0].SessionId, Assert.Single(reads));
        Assert.NotEqual(returned, posted[0].SessionId);
        Assert.Equal(new ReadySessionRoute(17, returned, occurrence), Assert.Single(routes));
        Assert.True(await Tap(state with { CanStart = false, CanResume = true, ActiveSessionId = returned }));
        Assert.Equal(2, posted.Count);
        Assert.Equal(returned, reads[^1]);
        Assert.Equal(routes[0], routes[1]);
    }

    [Fact]
    public async Task Ready_start_never_guesses_when_evidence_or_returned_identity_is_invalid()
    {
        var occurrence = Guid.Parse("00000011-0000-0000-0000-000000000000"); var state = Ready(occurrence); var account = Guid.NewGuid();
        var calls = 0; var navigations = 0;
        var intent = new WorkoutStartIntent(_ => throw new InvalidOperationException(), cmd =>
        {
            calls++;
            return Task.FromResult(Snapshot() with { OccurrenceId = Guid.NewGuid(), PlannedWorkoutDayId = 17 });
        }, _ => { navigations++; return Task.CompletedTask; });
        Task<bool> Tap(ReadyWorkoutState s) => intent.OpenReadyAsync(s, 17, _ => Task.FromResult<Guid?>(account), () => true);
        foreach (var invalid in new[] { state with { Occurrences = [] }, state with { Occurrences = [..state.Occurrences, ..state.Occurrences] },
                     state with { PlanId = null }, state with { RevisionId = null }, state with { IsOffline = true },
                     state with { ActiveSessionId = Guid.NewGuid() }, state with { PendingWriteId = Guid.NewGuid() } })
            Assert.False(await Tap(invalid));
        Assert.Equal(0, calls);
        Assert.False(await Tap(state));
        Assert.Equal(1, calls);
        Assert.Equal(0, navigations);
    }

    [Fact]
    public async Task Relaunched_root_reconciles_the_saved_request_instead_of_starting_again()
    {
        var store = new PendingSlot(); var account = Guid.NewGuid();
        var occurrence = Guid.Parse("00000011-0000-0000-0000-000000000000");
        var state = Ready(occurrence); StartWorkoutSessionCommand? posted = null;
        var first = new WorkoutStartIntent(_ => throw new InvalidOperationException(), command =>
        {
            posted = command;
            throw new HttpRequestException();
        }, _ => throw new InvalidOperationException(), store);
        await Assert.ThrowsAsync<HttpRequestException>(() => first.OpenReadyAsync(state, 17,
            _ => Task.FromResult<Guid?>(account), () => true));
        Assert.NotNull(posted);
        var restored = Guid.Empty;
        var next = new WorkoutStartIntent(id =>
        {
            Assert.Equal(posted.SessionId, id);
            return Task.FromResult<ActiveWorkoutSessionSnapshot?>(Snapshot(id) with { PlannedWorkoutDayId = 17, OccurrenceId = occurrence });
        }, _ => throw new InvalidOperationException("Replayed a request that landed."),
            route => { restored = route.SessionId; return Task.CompletedTask; }, store);
        Assert.True(await next.OpenReadyAsync(state, 17, _ => Task.FromResult<Guid?>(account), () => true));
        Assert.Equal(posted.SessionId, restored);
        Assert.Empty(store.Values);
    }

    private sealed class RecoveryClock : TimeProvider
    {
        public DateTimeOffset Now = DateTimeOffset.Parse("2026-06-01T12:00:00Z");
        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Theory]
    [InlineData(40)]
    [InlineData(200)]
    public async Task Leaving_the_app_while_resting_keeps_the_rest_and_a_short_trip_needs_no_tap(int away)
    {
        var owner = Guid.NewGuid(); var clock = new RecoveryClock();
        var occurrence = Guid.Parse("00000011-0000-0000-0000-000000000000");
        var active = Snapshot() with { OccurrenceId = occurrence, PlannedWorkoutDayId = 17 };
        var session = new SessionFake { Existing = active,
            Detail = new(17, "Session", "", "", false, [new(21, 4, "Movement", "STRENGTH", false, [])
                { PlannedSets = 2 }], []) };
        using var page = new WorkoutSessionViewModel(session, new EmptyCycle(), _ => Task.CompletedTask,
            rollingAccountIdProvider: _ => Task.FromResult<Guid?>(owner), protectedRecovery: new PendingSlot(), clock: clock);
        await page.LoadSession(17, readyRoute: new ReadySessionRoute(17, active.SessionId, occurrence));
        if (page.IsSessionPaused) await page.ResumeSessionCommand.ExecuteAsync(null);
        Assert.True(page.IsSessionRunning);
        await page.StartRestTimerAsync(90);

        await page.SuspendForAppBackgroundAsync();
        Assert.True(page.IsSessionPaused);
        clock.Now = clock.Now.AddSeconds(away);
        await page.ReturnToForegroundAsync();

        Assert.True(page.IsRestTimerVisible);
        if (away < 90)
        {
            Assert.True(page.IsSessionRunning);
            Assert.True(page.IsRestTimerRunning);
            Assert.Equal(90 - away, page.RestTimerRemainingSeconds);
            return;
        }
        // Too long: the workout waits for her, and the rest says that it is over.
        Assert.True(page.IsSessionPaused);
        await page.ResumeSessionCommand.ExecuteAsync(null);
        Assert.True(page.IsSessionRunning);
        Assert.True(page.IsRestFinished);
        Assert.Equal("Workout_Live_RestFinished", page.RestTitleText);
    }

    [Fact]
    public async Task Pausing_during_rest_keeps_the_rest_and_leaving_the_paused_workout_never_resumes_it()
    {
        var owner = Guid.NewGuid(); var clock = new RecoveryClock();
        var occurrence = Guid.Parse("00000011-0000-0000-0000-000000000000");
        var active = Snapshot() with { OccurrenceId = occurrence, PlannedWorkoutDayId = 17 };
        var session = new SessionFake { Existing = active,
            Detail = new(17, "Session", "", "", false, [new(21, 4, "Movement", "STRENGTH", false, [])
                { PlannedSets = 2 }], []) };
        using var page = new WorkoutSessionViewModel(session, new EmptyCycle(), _ => Task.CompletedTask,
            rollingAccountIdProvider: _ => Task.FromResult<Guid?>(owner), protectedRecovery: new PendingSlot(), clock: clock);
        await page.LoadSession(17, readyRoute: new ReadySessionRoute(17, active.SessionId, occurrence));
        if (page.IsSessionPaused) await page.ResumeSessionCommand.ExecuteAsync(null);
        await page.StartRestTimerAsync(90);
        await page.PauseWorkoutCommand.ExecuteAsync(null);
        Assert.True(page.IsSessionPaused);

        await page.SuspendForAppBackgroundAsync();
        clock.Now = clock.Now.AddSeconds(20);
        await page.ReturnToForegroundAsync();
        Assert.True(page.IsSessionPaused);

        await page.ResumeSessionCommand.ExecuteAsync(null);
        Assert.True(page.IsRestTimerRunning);
        Assert.Equal(70, page.RestTimerRemainingSeconds);
    }

    [Theory]
    [InlineData(false, 30, 60)]
    [InlineData(true, 30, 60)]
    [InlineData(false, 105, 0)]
    [InlineData(false, -1, 0)]
    public async Task Relaunched_exercise_rest_is_bound_to_session_owner_and_observed_clock(bool paused, int advance, int expected)
    {
        var owner = Guid.NewGuid(); var storage = new PendingSlot(); var clock = new RecoveryClock();
        var occurrence = Guid.Parse("00000011-0000-0000-0000-000000000000");
        var active = Snapshot() with { OccurrenceId = occurrence, PlannedWorkoutDayId = 17 };
        var session = new SessionFake { Existing = active,
            Detail = new(17, "Session", "", "", false, [new(21, 4, "Movement", "STRENGTH", false, [])
                { PlannedSets = 2 }], []) };
        var route = new ReadySessionRoute(17, active.SessionId, occurrence);
        WorkoutSessionViewModel New() => new(session, new EmptyCycle(), _ => Task.CompletedTask,
            rollingAccountIdProvider: _ => Task.FromResult<Guid?>(owner), protectedRecovery: storage, clock: clock);
        using (var original = New())
        {
            await original.LoadSession(17, readyRoute: route);
            Assert.True(original.IsExerciseFlow);
            var row = original.CurrentExercise!.Sets[0];
            row.RepsInput = "7"; row.WeightInput = "23.5"; row.RirInput = "";
            await original.StartRestTimerAsync(paused ? 60 : 90);
            if (paused) await original.PauseRestTimerAsync();
        }
        clock.Now = clock.Now.AddSeconds(advance);
        using (var reopened = New())
        {
            await reopened.LoadSession(17, readyRoute: route);
            Assert.True(reopened.IsExerciseFlow);
            Assert.Equal(expected, reopened.RestTimerRemainingSeconds);
            Assert.Equal(expected > 0 && !paused, reopened.IsRestTimerRunning);
            Assert.Equal(expected > 0, reopened.IsRestTimerVisible);
            var row = reopened.CurrentExercise!.Sets[0];
            Assert.Equal("7", row.RepsInput); Assert.Equal("23.5", row.WeightInput); Assert.Null(row.Rir);
            reopened.DetachWorkoutAccount();
            Assert.Null(reopened.CurrentExercise);
            Assert.Empty(reopened.ActivityCards);
            Assert.False(reopened.IsRestTimerVisible);
        }
        owner = Guid.NewGuid();
        using var other = New();
        await other.LoadSession(17, readyRoute: route);
        Assert.False(other.IsRestTimerVisible);
        Assert.NotEqual("23.5", other.CurrentExercise!.Sets[0].WeightInput);
        Assert.Empty(session.StartAttempts);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Relaunch_keeps_distinct_slot_inputs_and_last_position(bool editSecond)
    {
        var owner = Guid.NewGuid(); var storage = new PendingSlot();
        var occurrence = Guid.NewGuid();
        var active = Snapshot() with { OccurrenceId = occurrence, PlannedWorkoutDayId = 17 };
        var session = new SessionFake { Existing = active,
            Detail = new(17, "Session", "", "", false, [new(21, 4, "First", "STRENGTH", false, []) { PlannedSets = 2 },
                new(22, 4, "Again", "STRENGTH", false, []) { PlannedSets = 2 }], []) };
        var route = new ReadySessionRoute(17, active.SessionId, occurrence);
        WorkoutSessionViewModel New() => new(session, new EmptyCycle(), _ => Task.CompletedTask,
            rollingAccountIdProvider: _ => Task.FromResult<Guid?>(owner), protectedRecovery: storage);
        Guid rowA;
        using (var first = New())
        {
            await first.LoadSession(17, readyRoute: route);
            var a = first.CurrentExercise!.Sets[0]; rowA = a.Id;
            a.RepsInput = "7"; a.WeightInput = "23.5"; a.RirInput = "";
            first.JumpToExerciseCommand.Execute(1);
            Assert.Equal(22, first.CurrentExercise!.WorkoutDayExerciseId);
            if (editSecond) { var b = first.CurrentExercise.Sets[0]; b.RepsInput = "6"; b.RirInput = "0"; }
        }
        using var reopened = New();
        await reopened.LoadSession(17, readyRoute: route);
        Assert.Equal(22, reopened.CurrentExercise!.WorkoutDayExerciseId);
        if (editSecond) { Assert.Equal("6", reopened.CurrentExercise.Sets[0].RepsInput); Assert.Equal(0, reopened.CurrentExercise.Sets[0].Rir); }
        reopened.JumpToExerciseCommand.Execute(0);
        var old = reopened.CurrentExercise!.Sets[0];
        Assert.Equal(21, reopened.CurrentExercise.WorkoutDayExerciseId);
        Assert.Equal(rowA, old.Id); Assert.Equal("7", old.RepsInput); Assert.Equal("23.5", old.WeightInput); Assert.Null(old.Rir);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Explicit_finish_reopens_with_exact_operation_after_disconnection_or_lost_response(bool committed)
    {
        var owner = Guid.NewGuid(); var vault = new PendingSlot(); var occurrence = Guid.Parse("00000011-0000-0000-0000-000000000000");
        var original = Snapshot() with { PlannedWorkoutDayId = 17, OccurrenceId = occurrence };
        var route = new ReadySessionRoute(17, original.SessionId, occurrence);
        var session = new SessionFake { Existing = original, AllSetsLogged = true };
        var check = new RollingGatewayFake(RollingResponse("Ready", Guid.NewGuid(), occurrence));
        var clock = new RecoveryClock(); var end = clock.Now.UtcDateTime;
        var fault = true; int retirements = 0;
        List<(Guid Id, DateTime Time, int Seconds, int? Rpe, decimal? Km)> requests = [];
        session.FinishObserver = (id, time, seconds, effort, km) =>
        {
            requests.Add((id, time, seconds, effort, km));
            if (fault && !committed) throw new HttpRequestException("Disconnected before transport.");
            if (retirements == 0)
            {
                session.Existing = original with { IsCompleted = true, CompletedAtUtc = time.AddSeconds(2),
                    TotalDurationSeconds = seconds, RpeRating = effort, DistanceKm = km };
                retirements++;
            }
            if (fault) throw new HttpRequestException("Committed; response dropped.");
            return session.Existing! with { FinishReceipt = true, Replayed = committed };
        };
        Task<Guid?> Owner(CancellationToken _) => Task.FromResult<Guid?>(owner);
        WorkoutFinishRecovery New() => new(vault, Owner, _ => Task.FromResult<ActiveWorkoutSessionSnapshot?>(session.Existing), session);
        using (var source = new WorkoutSessionViewModel(session, new EmptyCycle(), _ => Task.CompletedTask,
            rollingGateway: check, rollingAccountIdProvider: Owner, finishRecovery: New(), clock: clock))
        {
            await source.LoadSession(17, readyRoute: route);
            Assert.True(source.IsActivitySummary);
            await source.CompleteSessionCommand.ExecuteAsync(null);
            Assert.Contains(vault.Values.Keys, k => k.StartsWith("workout.finish.", StringComparison.Ordinal));
            Assert.Equal("Workout_Session_ConnectionRetry", source.ErrorText);
        }
        fault = false;
        var recreated = New(); var otherOwner = Guid.NewGuid();
        await Assert.ThrowsAsync<InvalidOperationException>(() => recreated.RecoverAsync(otherOwner, default));
        var actual = session.Existing;
        session.Existing = null; // A bare 404 cannot retire or replay the intent.
        await Assert.ThrowsAsync<InvalidOperationException>(() => recreated.RecoverAsync(owner, default));
        Assert.Single(requests);
        session.Existing = actual;
        await recreated.RecoverAsync(owner, default);
        await recreated.RecoverAsync(owner, default);
        Assert.Equal(1, retirements);
        Assert.Equal(2, requests.Count);
        Assert.Equal((original.SessionId, end, 30, (int?)null, (decimal?)null), requests[0]);
        Assert.Equal(requests[0], requests[1]);
        Assert.Empty(vault.Values);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Recovery_after_expired_prefix_releases_roots_without_credit_until_explicit_finish(bool acknowledgedPrefix)
    {
        var owner = Guid.NewGuid(); var vault = new PendingSlot();
        var interval = Guid.NewGuid(); var occurrence = Guid.NewGuid(); var clock = new RecoveryClock();
        var original = Snapshot() with { PlannedWorkoutDayId = 17, OccurrenceId = occurrence,
            TimingIntervalId = interval, ConfirmedActiveSeconds = 30 };
        var route = new ReadySessionRoute(17, original.SessionId, occurrence);
        var session = new SessionFake { Existing = original };
        var last = clock.Now; var online = false; var checkpointCalls = 0;
        var first = new FinishTimingStep(Guid.NewGuid(), interval, 5, false);
        var pause = new FinishTimingStep(Guid.NewGuid(), interval, 9, true);
        var end = clock.Now.UtcDateTime;
        session.CheckpointObserver = (operation, measured, stopping) =>
        {
            checkpointCalls++;
            if (operation == first.Operation && acknowledgedPrefix)
            {
                session.Existing = original with { ConfirmedActiveSeconds = 35, TimingIntervalConfirmedSeconds = 5 };
                if (!online) throw new HttpRequestException("Checkpoint committed; reply lost.");
                return session.Existing; // idempotent replay returns the original result, even after the cutoff
            }
            if (!online) throw new HttpRequestException("offline");
            if (!WorkoutActiveTimeRule.IsFreshCheckpoint(measured, session.Existing!.TimingIntervalConfirmedSeconds, clock.Now - last))
                throw new WorkoutTimingIntervalExpiredException();
            throw new InvalidOperationException("Unexpected timing request.");
        };
        WorkoutFinishRecovery New() => new(vault, _ => Task.FromResult<Guid?>(owner),
            _ => Task.FromResult<ActiveWorkoutSessionSnapshot?>(session.Existing), session);
        using (var prior = New())
            await Assert.ThrowsAsync<HttpRequestException>(() => prior.FinishAsync(owner, route, end, 30, 7, 1.2m,
                acknowledgedPrefix ? [first, pause] : [pause]));
        Assert.Empty(session.Finishes);
        online = true;
        Assert.True(WorkoutActiveTimeRule.IsFreshCheckpoint(9, 5, TimeSpan.FromSeconds(120)));
        clock.Now = last.AddSeconds(121);
        using var reopened = New();
        var gateway = new RollingGatewayFake(RollingResponse("Ready", Guid.NewGuid(), occurrence,
            activeSession: new(original.SessionId, occurrence, interval)));
        ReadyWorkoutStateTracker Root() => new(gateway, _ => Task.FromResult<Guid?>(owner),
            () => new(true, "catalog", "evidence", true, null, "UTC"), recoverFinish: reopened.RecoverAsync);
        using var today = Root(); using var train = Root();
        Assert.Equal(original.SessionId, (await today.LoadAsync()).ActiveSessionId);
        var checkedOnce = checkpointCalls;
        Assert.Equal(original.SessionId, (await train.LoadAsync()).ActiveSessionId);
        Assert.Equal(checkedOnce, checkpointCalls);
        Assert.Empty(session.Finishes);
        Assert.Equal(((int?)7, (decimal?)1.2m), await reopened.ReadRejectedDraftAsync(owner, route));
        Assert.Null(await reopened.ReadRejectedDraftAsync(Guid.NewGuid(), route));
        Assert.Null(await reopened.ReadRejectedDraftAsync(owner, route with { SessionId = Guid.NewGuid() }));
        var banked = acknowledgedPrefix ? 35 : 30;
        using (var ui = new WorkoutSessionViewModel(session, new EmptyCycle(), _ => Task.CompletedTask,
            rollingGateway: gateway, rollingAccountIdProvider: _ => Task.FromResult<Guid?>(owner),
            finishRecovery: reopened, clock: clock))
        {
            await ui.LoadSession(17, readyRoute: route);
            Assert.Equal("Workout_Session_FinishTimingRejected", ui.ErrorText);
            Assert.Equal(7, ui.TimedActivityRpeValue); Assert.Equal("1.2", ui.TimedActivityDistanceText);
        }
        session.FinishObserver = (id, at, seconds, rpe, km) =>
        {
            Assert.Equal(banked, seconds);
            Assert.Equal(7, rpe); Assert.Equal(1.2m, km);
            return session.Existing! with { IsCompleted = true, CompletedAtUtc = at, FinishReceipt = true,
                TotalDurationSeconds = seconds, RpeRating = rpe, DistanceKm = km };
        };
        await reopened.FinishAsync(owner, route, clock.Now.UtcDateTime, banked, 7, 1.2m, []);
        Assert.Single(session.Finishes);
        Assert.Empty(vault.Values);
    }

    [Fact]
    public async Task Bare_completed_snapshot_even_with_matching_values_cannot_retire_a_finish()
    {
        var owner = Guid.NewGuid(); var vault = new PendingSlot(); var exact = Snapshot() with
            { PlannedWorkoutDayId = 17, OccurrenceId = Guid.Parse("00000011-0000-0000-0000-000000000000") };
        var route = new ReadySessionRoute(17, exact.SessionId, exact.OccurrenceId!.Value);
        var spoof = exact with { IsCompleted = true, TotalDurationSeconds = 30, CompletedAtUtc = DateTime.UtcNow, Replayed = true };
        var session = new SessionFake { FinishObserver = (_,_,_,_,_) => spoof };
        using var recover = new WorkoutFinishRecovery(vault, _ => Task.FromResult<Guid?>(owner),
            _ => Task.FromResult<ActiveWorkoutSessionSnapshot?>(spoof), session);
        await Assert.ThrowsAsync<InvalidOperationException>(() => recover.FinishAsync(owner, route, DateTime.UtcNow,
            30, null, null, []));
        await Assert.ThrowsAsync<InvalidOperationException>(() => recover.RecoverAsync(owner, default));
        Assert.Single(vault.Values);
    }

    [Theory]
    [InlineData(45)]
    [InlineData(50)]
    public async Task Expired_pause_after_old_receipt_preserves_current_server_time_for_explicit_retry(int latestSeconds)
    {
        var owner = Guid.NewGuid(); var vault = new PendingSlot();
        var occurrence = Guid.NewGuid(); var oldInterval = Guid.NewGuid();
        var initial = Snapshot() with { PlannedWorkoutDayId = 17, OccurrenceId = occurrence,
            ConfirmedActiveSeconds = 30, TimingIntervalId = oldInterval };
        var session = new SessionFake { Existing = initial };
        var route = new ReadySessionRoute(17, initial.SessionId, occurrence);
        var prefix = new FinishTimingStep(Guid.NewGuid(), oldInterval, 5, false);
        var pause = new FinishTimingStep(Guid.NewGuid(), oldInterval, 6, true);
        var end = DateTime.UtcNow; var online = false;
        session.CheckpointObserver = (operation, measured, stopping) =>
        {
            if (!online) throw new HttpRequestException();
            if (operation == prefix.Operation)
                return initial with { ConfirmedActiveSeconds = 35, TimingIntervalConfirmedSeconds = 5, Replayed = true };
            Assert.Equal(pause.Operation, operation);
            throw new WorkoutTimingIntervalExpiredException();
        };
        using var recovery = new WorkoutFinishRecovery(vault, _ => Task.FromResult<Guid?>(owner),
            _ => Task.FromResult<ActiveWorkoutSessionSnapshot?>(session.Existing), session);
        await Assert.ThrowsAsync<HttpRequestException>(() =>
            recovery.FinishAsync(owner, route, end, 30, 7, null, [prefix, pause]));
        online = true;
        session.Existing = initial with { ConfirmedActiveSeconds = 45, TimingIntervalId = Guid.NewGuid() };
        var rejected = await Assert.ThrowsAsync<FinishTimingRejectedException>(() =>
            recovery.FinishAsync(owner, route, end.AddSeconds(1), 45, 7, null, []));
        Assert.Empty(session.Finishes);
        Assert.Equal(session.Existing.ConfirmedActiveSeconds, rejected.ConfirmedSeconds);
        // Another foreground may bank time before the user explicitly presses Finish again.
        session.Existing = session.Existing with { ConfirmedActiveSeconds = latestSeconds };
        session.FinishObserver = (id, at, seconds, effort, distance) =>
        {
            Assert.Equal(session.Existing.ConfirmedActiveSeconds, seconds);
            return session.Existing with { IsCompleted = true, CompletedAtUtc = at, FinishReceipt = true,
                TotalDurationSeconds = seconds, RpeRating = effort, DistanceKm = distance };
        };
        await recovery.FinishAsync(owner, route, end.AddSeconds(2), rejected.ConfirmedSeconds, 7, null, []);
        Assert.Single(session.Finishes);
        Assert.Empty(vault.Values);
    }

    [Fact]
    public async Task Fresh_finish_survives_offline_preflight_and_freezes_before_transport()
    {
        var owner = Guid.NewGuid(); var vault = new PendingSlot(); var end = DateTime.UtcNow;
        var exact = Snapshot() with { PlannedWorkoutDayId = 17, OccurrenceId = Guid.NewGuid(), ConfirmedActiveSeconds = 50 };
        var route = new ReadySessionRoute(17, exact.SessionId, exact.OccurrenceId!.Value);
        var session = new SessionFake { Existing = exact };
        WorkoutFinishRecovery Open(bool offline = false) => new(vault, _ => Task.FromResult<Guid?>(owner),
            _ => offline ? throw new HttpRequestException() : Task.FromResult<ActiveWorkoutSessionSnapshot?>(session.Existing), session);
        using (var first = Open(offline: true))
            await Assert.ThrowsAsync<HttpRequestException>(() => first.FinishAsync(owner, route, end, 45, null, 1.2m, []));
        Assert.Empty(session.Finishes); Assert.Single(vault.Values);
        var ambiguous = true;
        session.FinishObserver = (id, at, seconds, effort, km) =>
        {
            Assert.Equal((route.SessionId, end, 50, (int?)null, (decimal?)1.2m), (id, at, seconds, effort, km));
            using var durable = System.Text.Json.JsonDocument.Parse(Assert.Single(vault.Values).Value);
            Assert.Equal(seconds, durable.RootElement.GetProperty("Seconds").GetInt32());
            if (ambiguous) throw new HttpRequestException();
            return exact with { IsCompleted = true, CompletedAtUtc = at, FinishReceipt = true,
                TotalDurationSeconds = seconds, RpeRating = effort, DistanceKm = km };
        };
        using (var reopened = Open())
            await Assert.ThrowsAsync<HttpRequestException>(() => reopened.RecoverAsync(owner, default));
        session.Existing = exact with { ConfirmedActiveSeconds = 55 }; ambiguous = false;
        using var replay = Open();
        await replay.FinishAsync(owner, route, end.AddMinutes(1), 55, 8, null, []);
        Assert.Equal(2, session.Finishes.Count); Assert.Empty(vault.Values);
    }

    [Fact]
    public async Task Legacy_zero_prefix_intent_is_not_rebound_after_ambiguous_transport()
    {
        var owner = Guid.NewGuid(); var vault = new PendingSlot(); var end = DateTime.UtcNow;
        var exact = Snapshot() with { PlannedWorkoutDayId = 17, OccurrenceId = Guid.NewGuid(), ConfirmedActiveSeconds = 50 };
        var route = new ReadySessionRoute(17, exact.SessionId, exact.OccurrenceId!.Value);
        var key = $"workout.finish.v1.{owner:N}";
        var original = System.Text.Json.JsonSerializer.Serialize(new { Version = 1, Owner = owner, Route = route,
            End = end, Seconds = 45, Effort = (int?)7, Distance = (decimal?)null, Steps = Array.Empty<FinishTimingStep>() });
        await vault.SetAsync(key, original);
        var session = new SessionFake { FinishObserver = (id, at, seconds, effort, distance) =>
        {
            Assert.Equal(original, vault.Values[key]);
            Assert.Equal((route.SessionId, end, 45, (int?)7, (decimal?)null), (id, at, seconds, effort, distance));
            throw new HttpRequestException();
        } };
        using var replay = new WorkoutFinishRecovery(vault, _ => Task.FromResult<Guid?>(owner),
            _ => Task.FromResult<ActiveWorkoutSessionSnapshot?>(exact), session);
        await Assert.ThrowsAsync<HttpRequestException>(() => replay.RecoverAsync(owner, default));
        Assert.Single(session.Finishes); Assert.Equal(original, vault.Values[key]);
    }

    [Fact]
    public async Task A_refused_finish_is_dropped_so_it_cannot_block_the_plan_forever()
    {
        var owner = Guid.NewGuid(); var vault = new PendingSlot();
        var exact = Snapshot() with { PlannedWorkoutDayId = 17, OccurrenceId = Guid.NewGuid(), ConfirmedActiveSeconds = 50 };
        var route = new ReadySessionRoute(17, exact.SessionId, exact.OccurrenceId!.Value);
        var session = new SessionFake { FinishObserver = (_, _, _, _, _) => throw new WorkoutFinishRefusedException() };
        await vault.SetAsync($"workout.finish.v1.{owner:N}", System.Text.Json.JsonSerializer.Serialize(new { Version = 1,
            Owner = owner, Route = route, End = DateTime.UtcNow, Seconds = 45, Effort = (int?)null,
            Distance = (decimal?)null, Steps = Array.Empty<FinishTimingStep>() }));
        using var recovery = new WorkoutFinishRecovery(vault, _ => Task.FromResult<Guid?>(owner),
            _ => Task.FromResult<ActiveWorkoutSessionSnapshot?>(exact), session);

        await recovery.RecoverAsync(owner, default);

        Assert.Single(session.Finishes);
        Assert.Empty(vault.Values);
    }

    private sealed class DelayedDraftSlot : MuscleCuties.Core.Services.Auth.ITokenStorage
    {
        private readonly PendingSlot _inner = new();
        internal bool DelayNextWrite;
        internal bool FailDelayedWrite;
        internal readonly TaskCompletionSource Entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource Settled = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<string?> GetAsync(string key) => _inner.GetAsync(key);
        public async Task SetAsync(string key, string value)
        {
            var delayed = DelayNextWrite; DelayNextWrite = false;
            try
            {
                if (delayed)
                {
                    Entered.SetResult(); await Release.Task;
                    if (FailDelayedWrite) throw new IOException("Protected write unavailable.");
                }
                await _inner.SetAsync(key, value);
            }
            finally { if (delayed) Settled.SetResult(); }
        }
        public void Remove(string key) => _inner.Remove(key);
        public void RemoveAll() => _inner.RemoveAll();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Disposed_page_write_cannot_replace_new_page_input_on_reopen(bool failOldWrite)
    {
        var owner = Guid.NewGuid(); var storage = new DelayedDraftSlot { FailDelayedWrite = failOldWrite }; var occurrence = Guid.NewGuid();
        var active = Snapshot() with { OccurrenceId = occurrence, PlannedWorkoutDayId = 17 };
        var session = new SessionFake { Existing = active, Detail = new(17, "Training", "", "", false,
            [new(21, 4, "Movement", "STRENGTH", false, []) { PlannedSets = 2 }], []) };
        var route = new ReadySessionRoute(17, active.SessionId, occurrence);
        WorkoutSessionViewModel New() => new(session, new EmptyCycle(), _ => Task.CompletedTask,
            rollingAccountIdProvider: _ => Task.FromResult<Guid?>(owner), protectedRecovery: storage);
        using (var first = New())
        {
            await first.LoadSession(17, readyRoute: route);
            storage.DelayNextWrite = true;
            first.CurrentExercise!.Sets[0].RepsInput = "7";
            await storage.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        }
        using var second = New();
        async Task EditNewPageAsync()
        {
            await second.LoadSession(17, readyRoute: route);
            second.CurrentExercise!.Sets[0].RepsInput = "9";
        }
        var newer = EditNewPageAsync();
        storage.Release.SetResult();
        await Task.WhenAll(storage.Settled.Task, newer).WaitAsync(TimeSpan.FromSeconds(5));
        using var reopened = New(); await reopened.LoadSession(17, readyRoute: route);
        Assert.Equal("9", reopened.CurrentExercise!.Sets[0].RepsInput);
    }

    private sealed class PendingSlot : MuscleCuties.Core.Services.Auth.ITokenStorage
    {
        internal Dictionary<string, string> Values { get; } = [];
        public Task<string?> GetAsync(string key) => Task.FromResult(Values.GetValueOrDefault(key));
        public Task SetAsync(string key, string value) { Values[key] = value; return Task.CompletedTask; }
        public void Remove(string key) => Values.Remove(key);
        public void RemoveAll() => Values.Clear();
    }

    private static ReadyWorkoutState Ready(Guid occurrence) => ReadyWorkoutState.Preparing() with
    {
        Kind = ReadyWorkoutKind.Verified, PlanId = Guid.NewGuid(), RevisionId = Guid.NewGuid(), PlanVersion = 1,
        OccurrenceId = occurrence, CanStart = true,
        Occurrences = [new(occurrence, null, new(2026, 6, 1), null, null, "Strength", false, false, false,
            false, false, "Planned", 3, "Keep", "PlanCurrent")]
    };

    [Fact]
    public async Task SimultaneousStartsFromTwoTabsOpenOneSession()
    {
        var intent = new WorkoutStartIntent();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var opened = 0;
        var key = WorkoutStartIntent.KeyFor(Guid.NewGuid(), 1);
        var first = intent.RunAsync(key, () => { opened++; return release.Task; });
        var second = await intent.RunAsync(key, () => { opened++; return Task.CompletedTask; });
        release.SetResult();
        Assert.True(await first);
        Assert.False(second);
        Assert.Equal(1, opened);
        Assert.Null(intent.InFlightKey);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LostStartResponseReconcilesBeforeReplay(bool firstWriteReachedServer)
    {
        var session = new SessionFake { PendingStart = new(TaskCreationOptions.RunContinuationsAsynchronously) };
        using var viewModel = CreateViewModel(session);
        await viewModel.LoadSession(1);
        var first = viewModel.StartActivityCommand.ExecuteAsync(null);
        var original = Assert.Single(session.StartAttempts);
        if (firstWriteReachedServer) session.Existing = Snapshot(original.Id);
        session.PendingStart.SetException(new HttpRequestException("Synthetic lost response"));
        await first;
        Assert.Equal(0, session.ResumeCalls);
        Assert.False(viewModel.IsTimedActivityRunning);
        session.PendingStart = null;
        await viewModel.StartActivityCommand.ExecuteAsync(null);
        Assert.Equal(firstWriteReachedServer ? 1 : 2, session.StartAttempts.Count);
        Assert.All(session.StartAttempts, attempt => Assert.Equal(original, attempt));
        Assert.Equal(1, session.ResumeCalls);
        Assert.True(viewModel.IsTimedActivityRunning);
    }

    [Fact]
    public async Task PickerRetryDoesNotResumeAnExistingSession()
    {
        var session = new SessionFake { Existing = Snapshot(), FailNextDetail = true };
        using var viewModel = CreateViewModel(session);

        await viewModel.LoadSession(1, pickerOnly: true);
        Assert.True(viewModel.CanRetryLoad);
        await viewModel.RetryLoadCommand.ExecuteAsync(null);

        Assert.False(viewModel.HasError);
        Assert.True(viewModel.IsActivityIntro);
        Assert.Equal(0, session.ResumeCalls);
    }

    [Fact]
    public async Task UnsafeExistingSessionStaysOnIntroWithAbandonAvailable()
    {
        var session = new SessionFake { Existing = Snapshot(), RejectResumeAsUnsafe = true };
        using var viewModel = CreateViewModel(session);

        await viewModel.LoadSession(1);

        Assert.True(viewModel.IsActivityIntro);
        Assert.True(viewModel.IsActivityUnsafe);
        Assert.True(viewModel.CanAbandonPlannedSession);
        Assert.Equal("Workout_Session_ActivityNoLongerSafe", viewModel.ErrorText);
        Assert.Equal(1, session.ResumeCalls);
    }

    [Fact]
    public async Task LeavingWhileStartIsPendingDoesNotResumeOrStartTimer()
    {
        var session = new SessionFake { PendingStart = new(TaskCreationOptions.RunContinuationsAsynchronously) };
        using var viewModel = CreateViewModel(session);
        await viewModel.LoadSession(1);

        var start = viewModel.StartActivityCommand.ExecuteAsync(null);
        Assert.NotNull(session.StartedSessionId);
        Assert.True(await viewModel.SuspendTimingAsync());
        session.PendingStart.SetResult(Snapshot(session.StartedSessionId));
        await start;

        Assert.Equal(0, session.ResumeCalls);
        Assert.True(viewModel.IsActivityIntro);
        Assert.False(viewModel.IsTimedActivityRunning);
    }

    [Fact]
    public async Task LeavingWhileResumeIsPendingClosesTheIntervalWithoutStartingTheTimer()
    {
        var session = new SessionFake { PendingResume = new(TaskCreationOptions.RunContinuationsAsynchronously) };
        using var viewModel = CreateViewModel(session);
        await viewModel.LoadSession(1);

        var start = viewModel.StartActivityCommand.ExecuteAsync(null);
        Assert.Equal(1, session.ResumeCalls);
        var suspend = viewModel.SuspendTimingAsync();
        session.PendingResume.SetResult(Snapshot(session.StartedSessionId) with { TimingIntervalId = Guid.NewGuid() });
        await Task.WhenAll(start, suspend);

        Assert.True(await suspend);
        Assert.Equal(1, session.PauseCalls);
        Assert.Equal(0, session.LastPauseSeconds);
        Assert.True(viewModel.IsActivityIntro);
        Assert.False(viewModel.IsTimedActivityRunning);
    }

    [Fact]
    public async Task RejectedUnsafeFinishLeavesTheSessionAvailableToAbandon()
    {
        var session = new SessionFake { Existing = Snapshot(), AllSetsLogged = true, RejectFinishAsUnsafe = true };
        using var viewModel = CreateViewModel(session);
        await viewModel.LoadSession(1);
        Assert.True(viewModel.IsActivitySummary);

        await viewModel.CompleteSessionCommand.ExecuteAsync(null);

        Assert.True(viewModel.IsActivityIntro);
        Assert.True(viewModel.IsActivityUnsafe);
        Assert.True(viewModel.CanAbandonPlannedSession);
        Assert.Equal("Workout_Session_ActivityNoLongerSafe", viewModel.ErrorText);
        viewModel.AbandonPlannedSession();
        Assert.True(viewModel.IsAbandonConfirmationVisible);
    }

    [Fact]
    public async Task StrengthFinishesWithoutLoggingItsOptionalWalk()
    {
        var session = new SessionFake { Existing = Snapshot(), AllSetsLogged = true,
            Walk = new((int)WorkoutActivityDto.Walking, 20, "Easy", 2, 3) };
        using var viewModel = CreateViewModel(session);
        await viewModel.LoadSession(1);
        Assert.Equal("Workout_Generation_OptionalWalkSplit:30,20", viewModel.ActivityFinisherText);
        Assert.Single(viewModel.ActivityCards);
        Assert.True(viewModel.IsActivitySummary);
        await viewModel.CompleteSessionCommand.ExecuteAsync(null);
        Assert.Equal((session.Existing.SessionId, 30, (int?)null, (decimal?)null), Assert.Single(session.Finishes));
        Assert.Null(session.StartedSessionId);
    }

    [Fact]
    public void PreviewRowsResolveTheRightSameDaySessionRegardlessOfWireOrder()
    {
        var day = DayOfWeek.Monday;
        var strength = (int)WorkoutActivityDto.GeneralStrength;
        GenerationExerciseV2 ex = new(1, 2, "Sample", 0, 1, 6, 8, 3, 30, "", null, null, false, "");
        GenerationSessionV2 a = new(3, day, default, strength, 2, 45.3m, [ex], new((int)WorkoutActivityDto.Walking, 20, "Easy", 2, 3));
        var b = a with { SessionIndex = 9, EstimatedTotalMinutes = 45.3m, AttachedFinisher = a.AttachedFinisher! with { DurationMinutes = 8 } };
        GenerationPlanV2 plan = new("Feasible","v","v","v",2,"",[],[],[]) { Sessions = [b, a] };
        MixedActivityScheduleSessionV020 r1 = new(strength, day, 45.3m, true, 1), r2 = r1 with { DayOrder = 2 };
        StrengthPlanPreviewResponseV020 preview = new("","","","Feasible",0,[],[],[],[],new([r2,r1],[],[])) { GenerationV2 = plan };
        string Row(MixedActivityScheduleSessionV020 row, StrengthPlanPreviewResponseV020 p) =>
            StrengthPlanGenerationDisplayMapper.ToMixedActivitySessionDisplay(row,p).Duration;
        Assert.Equal("Workout_Generation_OptionalWalkSplit:26,20", Row(r1, preview));
        Assert.Equal("Workout_Generation_OptionalWalkSplit:38,8", Row(r2, preview));
        Assert.Equal("Workout_Generation_AllInEstimate:46", Row(r1,preview with { MixedActivitySchedule = new([r1,r1],[],[]) }));
        Assert.Equal("Workout_Generation_AllInEstimate:46", Row(r1,preview with { GenerationV2 = null }));
        Assert.Equal("Workout_Generation_AllInEstimate:46", Row(r1,preview with { GenerationV2 = plan with { Sessions = [a with { AttachedFinisher = null },b] } }));
        Assert.DoesNotContain("OptionalWalk", Row(r1 with { ActivityTypeId = (int)WorkoutActivityDto.Walking }, preview));
        StrengthPlanPreviewSessionV020 detail = new("MC-V2","v",9,45.3m,[],[],new Dictionary<string,string>(),day);
        Assert.Equal("Workout_Generation_OptionalWalkSplit:38,8", StrengthPlanSessionDisplay.From(detail,false,plan).Duration);
        Assert.Equal("Workout_Generation_AllInEstimate:46", StrengthPlanSessionDisplay.From(detail,false,plan with { Sessions = [b,b] }).Duration);
    }

    [Theory]
    [InlineData(20, "4 exercises", "20", "Workout_Bloom_StopMin")]
    [InlineData(null, "25 min", "25", "Workout_Bloom_StopMin")]
    [InlineData(null, "4 exercises", "Workout_Bloom_EstimateUnknown", "")]
    public async Task Preview_estimate_is_minutes_or_unknown_never_the_exercise_count(
        int? estimate, string metric, string value, string unit)
    {
        var session = new SessionFake
        {
            Existing = Snapshot(),
            Detail = new WorkoutSessionDetailDto(1, "Synthetic", "", "", false, [],
                [new WorkoutActivityDetailDto(1, 1, "STRENGTH", "Synthetic", "", metric, "", [])])
            {
                EstimatedTotalMinutes = estimate
            }
        };
        using var viewModel = CreateViewModel(session);
        await viewModel.LoadSession(1, pickerOnly: true);

        Assert.Equal(value, viewModel.PreviewDurationValue);
        Assert.Equal(unit, viewModel.PreviewDurationUnit);
    }

    /// <summary>The technique sheet opens on the exercise's own cues, from the preview row and from the live set.</summary>
    [Fact]
    public async Task Technique_carries_the_cues_of_that_exercise_and_not_the_filler()
    {
        var session = new SessionFake
        {
            Existing = Snapshot(),
            Detail = DetailWithExercise(new WorkoutExerciseDetailDto(1, 16, "Back Squat", "STRENGTH", false, [])
            {
                PlannedSets = 2, MinRepetitions = 8, MaxRepetitions = 12,
                TechniqueNotes = "Move with controlled tempo and steady breathing."
            }, new WorkoutSessionDetailDto(1, "Synthetic", "", "", false, [], []))
        };
        using var viewModel = CreateViewModel(session);
        await viewModel.LoadSession(1, pickerOnly: true);

        Assert.Equal(ExerciseCues.For(16, null), Assert.Single(viewModel.ActivityMovements).Cues);
        Assert.Equal(ExerciseCues.For(16, null), Assert.Single(viewModel.SelectedActivity!.Exercises).CueLines);
    }

    [Theory]
    [InlineData("None", "")]
    [InlineData("Sliders", "")]
    [InlineData("Dumbbell", "Workout_Inspect_FirstLoad")]
    public async Task Preview_row_asks_for_a_first_load_only_when_weight_can_be_added(string equipment, string guidance)
    {
        var session = new SessionFake
        {
            Existing = Snapshot(),
            Detail = DetailWithExercise(new WorkoutExerciseDetailDto(1, 1, "Synthetic movement", "STRENGTH", false, [])
            {
                PlannedSets = 2, MinRepetitions = 8, MaxRepetitions = 12, UsesWeight = true,
                InspectionEquipment = equipment
            }, new WorkoutSessionDetailDto(1, "Synthetic", "", "", false, [], []))
        };
        using var viewModel = CreateViewModel(session);
        var shownCount = viewModel.PreviewExercisesCount;
        viewModel.PropertyChanged += (_, change) =>
        {
            if (change.PropertyName == nameof(viewModel.PreviewExercisesCount))
                shownCount = viewModel.PreviewExercisesCount;
        };
        await viewModel.LoadSession(1, pickerOnly: true);

        Assert.Equal(guidance, Assert.Single(viewModel.ActivityMovements).GuidanceText);
        // The header only repaints on a change notice, so the last one must carry the listed count.
        Assert.Equal("1", shownCount);
    }

    [Fact]
    public async Task Equal_rep_range_is_shown_as_one_number_with_counted_sets()
    {
        var session = new SessionFake
        {
            Existing = Snapshot(),
            Detail = DetailWithExercise(new WorkoutExerciseDetailDto(1, 1, "Synthetic movement", "STRENGTH", false, [])
            {
                PlannedSets = 1, MinRepetitions = 8, MaxRepetitions = 8, TargetRir = 4
            }, new WorkoutSessionDetailDto(1, "Synthetic", "", "", false, [], []))
        };
        using var viewModel = CreateViewModel(session);
        await viewModel.LoadSession(1, pickerOnly: true);

        var item = Assert.Single(Assert.Single(viewModel.ActivityCards).Exercises);
        Assert.Equal("Workout_Session_TargetExactFormat:Workout_Session_TargetSets:1,8,Workout_Session_RepsLeft:4",
            item.TargetText);
    }

    [Fact]
    public async Task ReturnRecommendationShowsBeforeAfterEffortLoadAndAdjustment()
    {
        var session = new SessionFake
        {
            Existing = Snapshot(),
            Detail = DetailWithExercise(new WorkoutExerciseDetailDto(1, 1, "Synthetic movement", "STRENGTH", false, [])
            {
                PlannedSets = 8, MinRepetitions = 8, MaxRepetitions = 12, TargetRir = 3,
                RecommendationCode = "Workout_Recommendation_ReturnReduce",
                RecommendationBeforeSets = 12, RecommendationAfterSets = 8, RecommendationSets = 8,
                RecommendationLoadKg = 40m, RecommendationTargetRir = 3, RecommendationMaxRir = 4,
                RecommendationText = "server fallback"
            }, new WorkoutSessionDetailDto(1, "Synthetic", "", "", false, [], [])
            {
                DoseAdjustmentReason = WorkoutDoseAdjustmentReason.ReturnAfterAbsence,
                DoseAdjustmentExplanationCode = "Workout_Recommendation_ReturnReduce",
                DoseAdjustmentBeforeWorkingSets = 12,
                DoseAdjustmentAfterWorkingSets = 8
            })
        };
        using var viewModel = CreateViewModel(session);
        await viewModel.LoadSession(1, pickerOnly: true);

        var item = Assert.Single(Assert.Single(viewModel.ActivityCards).Exercises);
        Assert.Contains("Workout_Recommendation_ReturnReduce:12,8", item.RecommendationText);
        Assert.Contains("Workout_Recommendation_EffortRangeFormat:3,4", item.RecommendationText);
        Assert.Contains("Workout_Recommendation_LoadFormat:40", item.RecommendationText);
        Assert.Contains("Workout_Session_TargetRangeFormat:Workout_Session_TargetSets:8,8,12,Workout_Session_RepsLeft:3", item.TargetText);
        Assert.Contains("Workout_Session_AdjustmentReturn", viewModel.DoseAdjustmentNote);
        Assert.Contains("Workout_Session_AdjustmentSetsFormat:12,8", viewModel.DoseAdjustmentNote);
        Assert.DoesNotContain("cycle", item.RecommendationText, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("phase", item.RecommendationText, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("cycle", viewModel.DoseAdjustmentNote, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("phase", viewModel.DoseAdjustmentNote, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("Workout_Recommendation_Hold")]
    [InlineData("Workout_Recommendation_Reduce")]
    [InlineData("Workout_Recommendation_MaintainFormat")]
    public void AnExerciseWithoutALoadIsNeverToldAboutOne(string code)
    {
        var source = new WorkoutExerciseDetailDto(1, 1, "Synthetic movement", "STRENGTH", false, [])
        {
            RecommendationCode = code, RecommendationLoadKg = 0m, RecommendationTargetRir = 3, RecommendationText = "Use 0 kg."
        };
        var detail = new WorkoutSessionDetailDto(1, "Synthetic", "", "", false, [], []);

        Assert.Equal("Workout_Recommendation_EffortSingleFormat:3", MuscleCuties.UI.Services.Workout.WorkoutSessionPresentationMapper.FormatRecommendation(source, detail));
    }

    [Fact]
    public async Task RecoveryRecommendationMapsAdjustmentAndEffortWithoutPrivateCopy()
    {
        var session = new SessionFake
        {
            Existing = Snapshot(),
            Detail = DetailWithExercise(new WorkoutExerciseDetailDto(1, 1, "Synthetic movement", "STRENGTH", false, [])
            {
                PlannedSets = 8, MinRepetitions = 8, MaxRepetitions = 12, TargetRir = 3,
                RecommendationCode = "Workout_Recommendation_SystemicRecovery",
                RecommendationBeforeSets = 12, RecommendationAfterSets = 8, RecommendationSets = 8,
                RecommendationLoadKg = 40m, RecommendationTargetRir = 1, RecommendationMaxRir = 3,
                RecommendationText = "server fallback"
            }, new WorkoutSessionDetailDto(1, "Synthetic", "", "", false, [], [])
            {
                DoseAdjustmentReason = WorkoutDoseAdjustmentReason.RecoveryReduction,
                DoseAdjustmentExplanationCode = "Workout_Recommendation_SystemicRecovery",
                DoseAdjustmentBeforeWorkingSets = 12,
                DoseAdjustmentAfterWorkingSets = 8
            })
        };
        using var viewModel = CreateViewModel(session);
        await viewModel.LoadSession(1, pickerOnly: true);

        var item = Assert.Single(Assert.Single(viewModel.ActivityCards).Exercises);
        Assert.Contains("Workout_Recommendation_SystemicRecovery:12,8", item.RecommendationText);
        Assert.Contains("Workout_Recommendation_EffortRangeFormat:1,3", item.RecommendationText);
        Assert.Contains("Workout_Recommendation_LoadFormat:40", item.RecommendationText);
        Assert.Contains("Workout_Session_AdjustmentRecovery", viewModel.DoseAdjustmentNote);
        Assert.Contains("Workout_Session_AdjustmentSetsFormat:12,8", viewModel.DoseAdjustmentNote);
        Assert.DoesNotContain("cycle", viewModel.DoseAdjustmentNote, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("phase", viewModel.DoseAdjustmentNote, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("cycle", item.RecommendationText, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("phase", item.RecommendationText, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task UnknownRecommendationCodeFallsBackToServerText()
    {
        var session = new SessionFake
        {
            Existing = Snapshot(),
            Detail = DetailWithExercise(new WorkoutExerciseDetailDto(1, 1, "Synthetic movement", "STRENGTH", false, [])
            {
                PlannedSets = 3, MinRepetitions = 8, MaxRepetitions = 12, TargetRir = 3,
                RecommendationCode = "Unknown_Recommendation_Code",
                RecommendationText = "Server fallback text"
            }, new WorkoutSessionDetailDto(1, "Synthetic", "", "", false, [], []))
        };
        using var viewModel = CreateViewModel(session);
        await viewModel.LoadSession(1, pickerOnly: true);

        Assert.Equal("Server fallback text", Assert.Single(Assert.Single(viewModel.ActivityCards).Exercises).RecommendationText);
    }

    [Fact]
    public void PreviewResponseGuidanceShowsBeforeAfterAndEffort()
    {
        var slot = new StrengthPlanSlotOutputV020("v2-squat-0", 0, true, 0, false, 1,
            "Synthetic movement", null, "v", 8, 8, 12, 3, 90, [])
        {
            ResponseBeforeWorkingSets = 12,
            ResponseAfterWorkingSets = 8,
            ResponseExplanationCode = "Workout_Recommendation_ReturnReduce",
            ResponseTargetRir = 3,
            ResponseMaxRir = 4
        };
        var preview = new StrengthPlanPreviewSessionV020("MC-V2", "v", 0, 45m, [slot], [],
            new Dictionary<string, string>(), DayOfWeek.Monday);
        var row = Assert.Single(StrengthPlanSessionDisplay.From(preview).Slots);

        Assert.Contains("Workout_Recommendation_ReturnReduce:12,8", row.Details);
        Assert.Contains("Workout_Recommendation_EffortRangeFormat:3,4", row.Details);
        Assert.DoesNotContain("cycle", row.Details, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("phase", row.Details, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void PreviewSaysTheStartAdviceOnceAndEachExerciseInOneShortLine()
    {
        var slot = new StrengthPlanSlotOutputV020("v2-squat-0", 0, true, 0, false, 1,
            "Synthetic movement", null, "v", 1, 8, 15, 3, 90, [])
        {
            ResponseExplanationCode = "Workout_Recommendation_Calibration",
            ResponseTargetRir = 3
        };
        var preview = new StrengthPlanPreviewSessionV020("MC-V2", "v", 0, 45m, [slot, slot], [],
            new Dictionary<string, string>(), DayOfWeek.Wednesday);

        var session = StrengthPlanSessionDisplay.From(preview);
        Assert.Equal(StrengthPlanGenerationDisplayMapper.FullWeekdayLabel(DayOfWeek.Wednesday), session.Title);
        Assert.All(session.Slots, row =>
        {
            Assert.DoesNotContain("Workout_Recommendation", row.Details);
            Assert.EndsWith(", " + UiTextCatalog.FormatPlural("Workout_Session_RepsLeft", 3), row.Details);
        });
        // The shared rule already names the reps to keep, so the advice next to it does not.
        Assert.NotNull(StrengthPlanSessionDisplay.SharedReserve([preview]));
        Assert.Equal("Workout_Generation_StartLight", StrengthPlanSessionDisplay.StartAdvice([preview]));
        Assert.Equal("Workout_Recommendation_Calibration", StrengthPlanSessionDisplay.StartAdvice([preview with { Slots = [slot] }]));
        Assert.Empty(StrengthPlanSessionDisplay.StartAdvice([preview with { Slots = [slot with { ResponseExplanationCode = null }] }]));
    }

    [Fact]
    public void PreviewSaysTheSharedEffortOnceAndKeepsADifferentOneOnItsRow()
    {
        var squat = new StrengthPlanSlotOutputV020("squat", 0, true, 0, false, 17,
            "Hack squat", null, "v", 3, 8, 12, 3, 90, []) { ResponseTargetRir = 3, PublicExerciseId = 17 };
        var press = squat with { SlotId = "press", ResponseTargetRir = 2 };
        var day = new StrengthPlanPreviewSessionV020("MC-V2", "v", 0, 45m, [squat, squat, press], [],
            new Dictionary<string, string>(), DayOfWeek.Monday);

        Assert.Equal(3, StrengthPlanSessionDisplay.SharedReserve([day]));
        Assert.Equal($"{UiTextCatalog.FormatPlural("Workout_Generation_SharedReps", 3)} Workout_Generation_SharedRepsExcept",
            StrengthPlanSessionDisplay.SharedReserveText([day]));
        var rows = StrengthPlanSessionDisplay.From(day, sharedReserve: 3).Slots;
        Assert.DoesNotContain("RepsLeft", rows[0].Details, StringComparison.Ordinal);
        Assert.EndsWith(UiTextCatalog.FormatPlural("Workout_Session_RepsLeft", 2), rows[2].Details, StringComparison.Ordinal);
        Assert.True(rows[0].HasPicture);

        // Nothing to share, or an exercise the rule would not hold for: every row keeps its own words.
        Assert.Null(StrengthPlanSessionDisplay.SharedReserve([day with { Slots = [squat, press] }]));
        Assert.Null(StrengthPlanSessionDisplay.SharedReserve([day with
            { Slots = [squat, squat, squat with { RepetitionsInReserve = null, ResponseTargetRir = null }] }]));
        Assert.Equal(UiTextCatalog.FormatPlural("Workout_Generation_SharedReps", 3),
            StrengthPlanSessionDisplay.SharedReserveText([day with { Slots = [squat, squat] }]));
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData(0, false)]
    [InlineData(20, true)]
    public void PreviewNamesALoadOnlyWhereThereIsOne(int? load, bool said)
    {
        var slot = new StrengthPlanSlotOutputV020("squat", 0, true, 0, false, 17,
            "Hack squat", null, "v", 3, 8, 12, 3, 90, []) { ResponseExplanationCode = "Workout_Recommendation_Hold" };
        GenerationExerciseV2 exercise = new(1, 17, "Hack squat", 0, 3, 8, 12, 3, 90, "", load, null, false, "") { SlotId = "squat" };
        GenerationPlanV2 plan = new("Feasible", "v", "v", "v", 2, "", [], [], [])
        {
            Sessions = [new(0, DayOfWeek.Monday, default, (int)WorkoutActivityDto.GeneralStrength, 1, 45m, [exercise], null)]
        };
        var day = new StrengthPlanPreviewSessionV020("MC-V2", "v", 0, 45m, [slot], [],
            new Dictionary<string, string>(), DayOfWeek.Monday);

        var details = Assert.Single(StrengthPlanSessionDisplay.From(day, plan: plan).Slots).Details;

        Assert.Equal(said, details.Contains("Workout_Recommendation", StringComparison.Ordinal));
        Assert.EndsWith(said ? "Workout_Recommendation_MaintainFormat:20" : "RepsLeft:3", details, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RollingOpenResolvesOnceShowsOutcomeAndNeverStartsSession()
    {
        var account = Guid.NewGuid();
        var planId = Guid.NewGuid();
        var occurrenceId = Guid.NewGuid();
        var pendingWrite = Guid.NewGuid();
        var deadline = DateTimeOffset.UtcNow.AddMinutes(10);
        var response = RollingResponse("Ready", planId, occurrenceId, pendingWrite,
            new RollingPlanSession(Guid.NewGuid(), occurrenceId, Guid.NewGuid(), deadline, 2));
        var gateway = new RollingGatewayFake(response);
        var session = new SessionFake();
        using var viewModel = CreateViewModel(session, gateway, account);

        await viewModel.LoadSession(1);

        Assert.Equal(1, gateway.ResolveCalls);
        Assert.Null(gateway.ResolveRequests[0].EvidenceFingerprint);
        Assert.NotNull(gateway.LastContext);
        Assert.Equal(RollingPlanUiCopy.DefaultCatalogVersion, gateway.LastContext!.CatalogVersion);
        Assert.Equal("Ready", viewModel.RollingOutcome);
        Assert.Equal(planId, viewModel.RollingPlanId);
        Assert.Equal(pendingWrite, viewModel.RollingPendingWriteId);
        Assert.Equal(deadline, viewModel.RollingTimerDeadlineUtc);
        Assert.Equal(3, Assert.Single(viewModel.RollingOccurrences).SetCount);
        Assert.Null(session.StartedSessionId);
        Assert.Empty(session.Finishes);
        Assert.DoesNotContain("phase", viewModel.RollingStatusText, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("cycle", viewModel.RollingStatusText, StringComparison.OrdinalIgnoreCase);

        await viewModel.LoadSession(1);
        Assert.Equal("rolling-evidence-0-0-1", gateway.ResolveRequests.Last().EvidenceFingerprint);
    }

    [Fact]
    public async Task RollingRestUnsolvedAndRetryStayDistinctWithoutStartingSession()
    {
        var account = Guid.NewGuid();
        var session = new SessionFake();
        using var restVm = CreateViewModel(session, new RollingGatewayFake(RollingResponse("Rest", Guid.NewGuid(), Guid.NewGuid())), account);
        await restVm.LoadSession(1);
        Assert.Equal("Rest", restVm.RollingOutcome);
        Assert.True(restVm.IsRestDaySession);
        Assert.False(restVm.ShowStartButton);

        var unsafeResponse = RollingResponse("Unsolved", Guid.NewGuid(), Guid.NewGuid(), safety: true,
            nextAction: "ReviewSafety");
        using var unsolvedVm = CreateViewModel(new SessionFake(), new RollingGatewayFake(unsafeResponse), account);
        await unsolvedVm.LoadSession(1);
        Assert.Equal("Unsolved", unsolvedVm.RollingOutcome);
        Assert.True(unsolvedVm.IsActivityUnsafe);
        Assert.Equal(unsolvedVm.RollingStatusText, unsolvedVm.ErrorText);

        var retryResponse = RollingResponse("ServiceUnavailable", null, null, nextAction: "Retry",
            retryable: true, diagnostic: RollingPlanDiagnosticCode.StoreUnavailable);
        using var retryVm = CreateViewModel(new SessionFake(), new RollingGatewayFake(retryResponse), account);
        await retryVm.LoadSession(1);
        Assert.Equal("ServiceUnavailable", retryVm.RollingOutcome);
        Assert.Equal("Retry", retryVm.RollingNextAction);
        Assert.False(retryVm.IsActivityUnsafe);
        Assert.Null(session.StartedSessionId);
    }

    [Fact]
    public async Task RollingRelaunchAndReconnectKeepIdsSetsTimerAndPendingWrite()
    {
        var account = Guid.NewGuid();
        var planId = Guid.NewGuid();
        var occurrenceId = Guid.NewGuid();
        var pendingWrite = Guid.NewGuid();
        var deadline = DateTimeOffset.UtcNow.AddMinutes(12);
        var response = RollingResponse("Ready", planId, occurrenceId, pendingWrite,
            new RollingPlanSession(Guid.NewGuid(), occurrenceId, Guid.NewGuid(), deadline, 2));
        using var first = CreateViewModel(new SessionFake(), new RollingGatewayFake(response), account);
        await first.LoadSession(1);
        using var relaunched = CreateViewModel(new SessionFake(), new RollingGatewayFake(response), account);
        await relaunched.LoadSession(1);
        using var reconnected = CreateViewModel(new SessionFake(), new RollingGatewayFake(response), account);
        await reconnected.LoadSession(1);

        foreach (var vm in new[] { first, relaunched, reconnected })
        {
            Assert.Equal(planId, vm.RollingPlanId);
            Assert.Equal(pendingWrite, vm.RollingPendingWriteId);
            Assert.Equal(deadline, vm.RollingTimerDeadlineUtc);
            Assert.Equal(occurrenceId, Assert.Single(vm.RollingOccurrences).OccurrenceId);
            Assert.Equal(3, Assert.Single(vm.RollingOccurrences).SetCount);
        }
    }

    [Fact]
    public async Task RollingOneOffMoveRestUndoAndFuturePreferenceStaySeparate()
    {
        var account = Guid.NewGuid();
        var occurrenceId = Guid.NewGuid();
        var adjustmentId = Guid.NewGuid();
        var gateway = new RollingGatewayFake(RollingResponse("Ready", Guid.NewGuid(), occurrenceId));
        var session = new SessionFake();
        using var viewModel = CreateViewModel(session, gateway, account);
        await viewModel.LoadSession(1);

        await viewModel.MoveOccurrenceAsync(occurrenceId, new DateOnly(2026, 6, 4), "move-key");
        await viewModel.RestOccurrenceAsync(occurrenceId, "rest-key");
        await viewModel.UndoOccurrenceAdjustmentAsync(adjustmentId, "undo-key");
        await viewModel.SaveFuturePreferenceAsync(new RollingFuturePreferenceDto([DayOfWeek.Tuesday], 2), "future-key");

        Assert.Equal(3, gateway.AdjustCalls.Count);
        Assert.Equal(2, gateway.ResolveCalls);
        Assert.Equal(occurrenceId, gateway.AdjustCalls[0].Request.OneOffMoveOccurrenceId);
        Assert.Equal(new DateOnly(2026, 6, 4), gateway.AdjustCalls[0].Request.MoveTargetDate);
        Assert.Null(gateway.AdjustCalls[0].Request.FuturePreference);
        Assert.Equal(occurrenceId, gateway.AdjustCalls[1].Request.RestOccurrenceId);
        Assert.Null(gateway.AdjustCalls[1].Request.OneOffMoveOccurrenceId);
        Assert.Equal(adjustmentId, gateway.AdjustCalls[2].Request.UndoAdjustmentId);
        Assert.Null(gateway.AdjustCalls[2].Request.RestOccurrenceId);
        Assert.NotNull(gateway.ResolveRequests.Last().FuturePreference);
        Assert.Null(gateway.ResolveRequests.Last().UndoAdjustmentId);
        Assert.Equal(account, gateway.AdjustCalls[0].AccountId);
        Assert.Null(session.StartedSessionId);
    }

    [Fact]
    public async Task RollingStaleAccountCompletionIsRejected()
    {
        var accountA = Guid.NewGuid();
        var accountB = Guid.NewGuid();
        var current = accountA;
        var gateway = new RollingGatewayFake(RollingResponse("Ready", Guid.NewGuid(), Guid.NewGuid()));
        var session = new SessionFake { Existing = Snapshot(), AllSetsLogged = true };
        using var viewModel = new WorkoutSessionViewModel(session, new EmptyCycle(), _ => Task.CompletedTask,
            rollingGateway: gateway,
            rollingAccountIdProvider: _ => Task.FromResult<Guid?>(current));
        await viewModel.LoadSession(1);
        Assert.True(viewModel.IsActivitySummary);

        current = accountB;
        await viewModel.CompleteSessionCommand.ExecuteAsync(null);

        Assert.Empty(session.Finishes);
        Assert.Equal("Workout_Session_AccountChanged", viewModel.ErrorText);
        Assert.True(viewModel.IsActivitySummary);
    }

    [Theory]
    [InlineData(7d, 3d)]
    [InlineData(8d, 2d)]
    [InlineData(10d, 0d)]
    [InlineData(0d, 10d)]
    [InlineData(null, null)]
    public void ResumedSetKeepsRecordedReserveWhenOnlyRepsChange(double? rpe, double? reserve)
    {
        var sessionId = Guid.NewGuid();
        var row = new ExerciseSetInputItem(Guid.NewGuid(), sessionId, "1", "Hack Squat",
            1, 20, 9, rpe, false, 90) { IsObserved = true };

        Assert.False(row.WasEdited);
        Assert.Equal(rpe, row.Rpe);
        Assert.Equal(reserve, row.Rir);
        Assert.Equal(reserve is null ? string.Empty : DisplayFormat.Decimal1(reserve.Value), row.RirInput);

        row.RepsInput = "11";
        var saved = row.ToDto(sessionId);
        Assert.True(row.WasEdited);
        Assert.Equal(11, saved.RepsCompleted);
        Assert.Equal(rpe, saved.Rpe);

        row.RirInput = string.Empty;
        Assert.Null(row.ToDto(sessionId).Rpe);
    }

    [Theory]
    [InlineData(null, null, 9, 3)]
    [InlineData("11", null, 11, 3)]
    [InlineData(null, "", 9, null)]
    [InlineData(null, "0", 9, 0)]
    public async Task ResavingLoggedExerciseReplacesOnlyEditedValues(
        string? reps, string? reserve, int expectedReps, int? expectedReserve)
    {
        var session = ResumedStrengthSession();
        using var viewModel = CreateViewModel(session);
        await viewModel.LoadSession(7);
        viewModel.JumpToExerciseCommand.Execute(0);
        var rows = viewModel.CurrentExercise!.Sets;
        if (reps is not null) rows[1].RepsInput = reps;
        if (reserve is not null) rows[1].RirInput = reserve;

        await viewModel.NextExerciseCommand.ExecuteAsync(null);

        Assert.False(viewModel.HasError);
        var request = Assert.IsType<LogWorkoutSessionRequest>(session.Saved);
        Assert.Equal(session.Existing!.SessionId, request.PlannedSessionId);
        Assert.Equal(7, request.WorkoutDayId);
        var log = Assert.Single(request.Exercises!);
        Assert.Equal((13, 42), (log.WorkoutDayExerciseId, log.ExerciseId));
        Assert.NotNull(log.ObservedSets);
        Assert.Collection(log.ObservedSets,
            first => Assert.Equal(new ObservedSetRecord(1, expectedReps, 20m, expectedReserve), first),
            second => Assert.Equal(new ObservedSetRecord(2, 10, 21.25m, 2, false), second));
        Assert.Equal(2, log.CompletedSets);
        Assert.Equal((int)Math.Round((expectedReps + 10) / 2d), log.CompletedReps);
        Assert.Equal(21.25f, log.WeightKg);
        Assert.False(rows[2].WasEdited);
    }

    [Theory]
    [InlineData("en-US", "12", null, null, 12, 2, 21.25)]
    [InlineData("ru-RU", "12", null, null, 12, 2, 21.25)]
    [InlineData("en-US", null, "0", null, 10, 0, 21.25)]
    [InlineData("ru-RU", null, "", null, 10, null, 21.25)]
    [InlineData("en-US", null, null, "23.75", 10, 2, 23.75)]
    [InlineData("ru-RU", null, null, "23,75", 10, 2, 23.75)]
    [InlineData("en-US", "12", null, "23,75", 12, 2, 23.75)]
    [InlineData("ru-RU", null, "3", "18.25", 10, 3, 18.25)]
    [InlineData("en-US", null, null, "23.26", 10, 2, 23.26)]
    [InlineData("en-US", null, null, "0", 10, 2, 0)]
    public async Task ResumedLoadChangesOnlyOnWeightEdit(
        string culture, string? reps, string? reserve, string? weight, int expectedReps, int? expectedRir, double expectedKg)
    {
        var previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(culture);
            var session = ResumedStrengthSession(includeDefault: false);
            using var viewModel = CreateViewModel(session);
            await viewModel.LoadSession(7);
            viewModel.JumpToExerciseCommand.Execute(0);
            var row = viewModel.CurrentExercise!.Sets[2];
            Assert.False(row.WasEdited);
            Assert.Equal(21.25, row.WeightKg);
            Assert.Equal(culture == "ru-RU" ? "21,25" : "21.25", row.WeightInput);
            if (weight is not null) row.WeightInput = weight;
            if (reps is not null) row.RepsInput = reps;
            if (reserve is not null) row.RirInput = reserve;

            await viewModel.NextExerciseCommand.ExecuteAsync(null);

            var request = Assert.Single(session.Saves);
            Assert.Equal(session.Existing!.SessionId, request.PlannedSessionId);
            var log = Assert.Single(request.Exercises!);
            Assert.Collection(log.ObservedSets!,
                first => Assert.Equal(new ObservedSetRecord(1, 9, 20m, 3), first),
                second => Assert.Equal(new ObservedSetRecord(2, expectedReps, (decimal)expectedKg, expectedRir, false), second));
            Assert.Equal((2, (int)Math.Round((9 + expectedReps) / 2d), (float?)Math.Max(20, expectedKg)),
                (log.CompletedSets, log.CompletedReps, log.WeightKg));
            Assert.Equal(expectedKg, row.WeightKg);
            Assert.Equal((decimal)expectedKg, (decimal?)row.EnteredWeightKg);
        }
        finally { CultureInfo.CurrentCulture = previous; }
    }

    [Theory]
    [InlineData("en-US", 21.25, "21.25")]
    [InlineData("ru-RU", 21.25, "21,25")]
    [InlineData("en-US", 21.125, "21.125")]
    [InlineData("ru-RU", 21.0625, "21,0625")]
    [InlineData("en-US", 125.75, "125.75")]
    [InlineData("ru-RU", 20.5, "20,5")]
    [InlineData("en-US", 20, "20")]
    [InlineData("ru-RU", 0, "0")]
    [InlineData("en-US", 1000, "1000")]
    public void SavedSetLoadStaysReadableAndEditableInSessionAndArchive(string culture, double kg, string expected)
    {
        var previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(culture);
            var setId = Guid.NewGuid();
            var sessionId = Guid.NewGuid();
            var row = new ExerciseSetInputItem(setId, sessionId, "1", "Hack Squat", 1, kg, 9, 7, false, 90);
            var archived = new EditableExerciseSetItem(setId, sessionId, "Hack Squat", 1, kg, 9, false, 90);
            Assert.Equal(expected, row.WeightInput);
            Assert.Equal(expected, archived.WeightInput);
            Assert.False(row.WasEdited);
            Assert.Equal((decimal)kg, row.EnteredWeightKg);

            archived.BeginEditCommand.Execute(null);
            archived.WeightInput = "15";
            archived.CancelEditCommand.Execute(null);
            Assert.Equal(expected, archived.WeightInput);
            archived.BeginEditCommand.Execute(null);
            archived.RepsInput = "11";
            archived.SyncFromInputs();
            Assert.Equal(kg, archived.WeightKg);
            Assert.Equal(11, archived.RepsCompleted);
        }
        finally { CultureInfo.CurrentCulture = previous; }
    }

    [Theory]
    [InlineData("")]
    [InlineData("-1")]
    [InlineData("x")]
    [InlineData("2..5")]
    public async Task InvalidLoadCannotBorrowAnotherSetsWeight(string weight)
    {
        var session = ResumedStrengthSession();
        using var viewModel = CreateViewModel(session);
        await viewModel.LoadSession(7);
        viewModel.JumpToExerciseCommand.Execute(0);
        var exercise = viewModel.CurrentExercise!;
        var row = exercise.Sets[2];
        row.WeightInput = weight;
        await viewModel.NextExerciseCommand.ExecuteAsync(null);

        Assert.Null(session.Saved?.Exercises?.Single());
        Assert.Equal("Ui_Workout_Error_Weight", viewModel.ErrorText);
        Assert.Same(exercise, viewModel.CurrentExercise);
        row.WeightInput = "21.2";
        Assert.False(viewModel.HasInputValidationMessage);
        await viewModel.NextExerciseCommand.ExecuteAsync(null);
        var log = Assert.Single(Assert.Single(session.Saves).Exercises!);
        Assert.Equal(21.2m, log.ObservedSets![1].LoadKg);
        Assert.Equal(21.2f, log.WeightKg);
    }

    [Fact]
    public async Task UnilateralSideEditKeepsExactLoad()
    {
        var session = ResumedStrengthSession(unilateral: true);
        using var viewModel = CreateViewModel(session);
        await viewModel.LoadSession(7);
        viewModel.JumpToExerciseCommand.Execute(0);
        viewModel.CurrentExercise!.Sets[2].RightSideRepsInput = "12";
        await viewModel.NextExerciseCommand.ExecuteAsync(null);

        var log = Assert.Single(Assert.Single(session.Saves).Exercises!);
        Assert.Equal(new ObservedSetRecord(2, 11, 21.25m, null, false, 11, 12), log.ObservedSets![1]);
        Assert.Equal(21.25f, log.WeightKg);
    }

    [Theory]
    [InlineData("15", 15)]
    [InlineData("15,5", 15.5)]
    public async Task CalibrationCanStillUseWarmupLoadForRepsOnlyEdit(string weight, double kg)
    {
        var previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-US");
            var session = PlannedStrengthSession(calibration: true);
            var clock = new SetClock();
            using var viewModel = CreateViewModel(session, clock: clock);
            await viewModel.LoadSession(7);
            var rows = viewModel.CurrentExercise!.Sets;
            rows[0].WeightInput = weight;
            rows[1].RepsInput = "8";
            await viewModel.CompleteExerciseAsync(clock);

            var log = Assert.Single(Assert.Single(session.Saves).Exercises!);
            Assert.Equal(Enumerable.Range(1, 3).Select(set => new ObservedSetRecord(set, 8, (decimal)kg)), log.ObservedSets!);
            Assert.Equal((float)kg, log.WeightKg);
        }
        finally { CultureInfo.CurrentCulture = previous; }
    }

    [Fact]
    public async Task ResavingAfterRemovalKeepsOnlyRemainingUnilateralObservation()
    {
        var session = ResumedStrengthSession(unilateral: true);
        using var viewModel = CreateViewModel(session);
        await viewModel.LoadSession(7);
        viewModel.JumpToExerciseCommand.Execute(0);
        var exercise = viewModel.CurrentExercise!;
        exercise.RemoveSet(exercise.Sets[1]);

        await viewModel.NextExerciseCommand.ExecuteAsync(null);

        Assert.False(viewModel.HasError);
        var log = Assert.Single(session.Saved!.Exercises!);
        Assert.Equal(1, log.CompletedSets);
        Assert.Equal(new ObservedSetRecord(1, 10, 21.25m, null, false, 11, 10),
            Assert.Single(log.ObservedSets!));
    }

    [Theory]
    [InlineData(true, true, false)]
    [InlineData(true, true, true)]
    [InlineData(true, false, false)]
    [InlineData(false, false, false)]
    public async Task RemovingLastWorkingSetCannotSaveWarmupAsWork(
        bool logged, bool observedWorking, bool observedWarmup)
    {
        var session = SingleWorkingSetSession(logged, observedWorking, observedWarmup);
        using var viewModel = CreateViewModel(session);
        await viewModel.LoadSession(7);
        viewModel.JumpToExerciseCommand.Execute(0);
        var exercise = viewModel.CurrentExercise!;
        var working = exercise.Sets[1];
        Assert.True(working.CanRemove);
        working.RemoveCommand!.Execute(working);
        var warmup = Assert.Single(exercise.Sets);
        Assert.True(warmup.IsWarmup);

        await viewModel.NextExerciseCommand.ExecuteAsync(null);

        Assert.Null(session.Saved?.Exercises?.Single());
        Assert.Equal("Ui_Workout_Error_SetsReps", viewModel.ErrorText);
        Assert.True(viewModel.HasInputValidationMessage);
        Assert.Same(exercise, viewModel.CurrentExercise);
        Assert.Equal(logged, exercise.IsLogged);
        warmup.RepsInput = "5";
        await viewModel.NextExerciseCommand.ExecuteAsync(null);
        Assert.Null(session.Saved);

        viewModel.SkipExerciseCommand.Execute(null);
        viewModel.SkipExerciseCommand.Execute(null);
        Assert.True(viewModel.IsActivitySummary);
        Assert.False(viewModel.IsActivityComplete);
        Assert.Equal(DisplayFormat.SummaryVolume(logged ? 180 : 0), viewModel.SummaryTotalVolume);
    }

    [Fact]
    public async Task AddingWorkAfterRemovalClearsHintAndSavesOnlyReplacementInSameSession()
    {
        var session = SingleWorkingSetSession(true, true, false);
        using var viewModel = CreateViewModel(session);
        await viewModel.LoadSession(7);
        viewModel.JumpToExerciseCommand.Execute(0);
        var exercise = viewModel.CurrentExercise!;
        exercise.RemoveSetCommand.Execute(exercise.Sets[1]);
        await viewModel.NextExerciseCommand.ExecuteAsync(null);
        Assert.Null(session.Saved);

        exercise.AddSetCommand.Execute(null);
        exercise.Sets[1].RepsInput = "11";
        exercise.Sets[1].WeightInput = "25";
        Assert.False(viewModel.HasInputValidationMessage);
        await viewModel.NextExerciseCommand.ExecuteAsync(null);

        var request = Assert.IsType<LogWorkoutSessionRequest>(session.Saved);
        Assert.Equal(session.Existing!.SessionId, request.PlannedSessionId);
        var log = Assert.Single(request.Exercises!);
        Assert.Equal((13, 42, 1, 11), (log.WorkoutDayExerciseId, log.ExerciseId, log.CompletedSets, log.CompletedReps));
        Assert.Equal(new ObservedSetRecord(1, 11, 25m), Assert.Single(log.ObservedSets!));
    }

    [Fact]
    public async Task EditingWarmupDoesNotInflateExistingAggregateOnlyLog()
    {
        var session = SingleWorkingSetSession(true, false, false);
        using var viewModel = CreateViewModel(session);
        await viewModel.LoadSession(7);
        viewModel.JumpToExerciseCommand.Execute(0);
        viewModel.CurrentExercise!.Sets[0].RepsInput = "6";

        await viewModel.NextExerciseCommand.ExecuteAsync(null);

        var log = Assert.Single(session.Saved!.Exercises!);
        Assert.Null(log.ObservedSets);
        Assert.Equal((1, 9, (float?)20f), (log.CompletedSets, log.CompletedReps, log.WeightKg));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RemovingOnlySavedSetCannotPromoteUntouchedDefaults(bool replace)
    {
        var session = PlannedStrengthSession();
        var clock = new SetClock();
        using var viewModel = CreateViewModel(session, clock: clock);
        await viewModel.LoadSession(7);
        var exercise = viewModel.CurrentExercise!;
        var entered = exercise.Sets[1];
        entered.RepsInput = "11";
        entered.WeightInput = "25";
        entered.RirInput = "2";
        await viewModel.TapAsync(clock);
        await viewModel.TapAsync(clock);
        // She stops after one working set: only that one is saved.
        await viewModel.SkipExerciseCommand.ExecuteAsync(null);

        var request = Assert.Single(session.Saves);
        Assert.Equal(session.Existing!.SessionId, request.PlannedSessionId);
        var log = Assert.Single(request.Exercises!);
        Assert.Equal((7, 13, 42, 1, 11, (float?)25), (request.WorkoutDayId, log.WorkoutDayExerciseId,
            log.ExerciseId, log.CompletedSets, log.CompletedReps, log.WeightKg));
        var original = new ObservedSetRecord(1, 11, 25m, 2);
        Assert.Equal(original, Assert.Single(log.ObservedSets!));

        viewModel.JumpToExerciseCommand.Execute(0);
        Assert.Same(exercise, viewModel.CurrentExercise);
        entered.RemoveCommand!.Execute(entered);
        Assert.Equal(2, exercise.Sets.Count(row => !row.IsWarmup && !row.WasEdited && !row.IsObserved));
        await viewModel.TapAsync(clock);

        Assert.Same(log, Assert.Single(session.Saves.SelectMany(save => save.Exercises!)));
        Assert.Equal("Workout_Session_EditWorkingSet", viewModel.ErrorText);
        Assert.Same(exercise, viewModel.CurrentExercise);
        Assert.True(exercise.IsLogged);
        exercise.Sets[0].RepsInput = "6";
        exercise.RemoveSetCommand.Execute(exercise.Sets[2]);
        Assert.True(viewModel.HasInputValidationMessage);
        await viewModel.NextExerciseCommand.ExecuteAsync(null);
        Assert.Single(session.Saves);

        if (replace)
        {
            exercise.Sets[1].RepsInput = "8";
            Assert.False(viewModel.HasInputValidationMessage);
            Assert.Single(session.Saves);
            await viewModel.NextExerciseCommand.ExecuteAsync(null);

            Assert.Equal(2, session.Saves.Count);
            var update = session.Saves[1];
            Assert.Equal(request.PlannedSessionId, update.PlannedSessionId);
            var replacement = Assert.Single(update.Exercises!);
            Assert.Equal((13, 42, 1), (replacement.WorkoutDayExerciseId, replacement.ExerciseId, replacement.CompletedSets));
            Assert.Equal(new ObservedSetRecord(1, 8, 25m), Assert.Single(replacement.ObservedSets!));
        }
        else
        {
            viewModel.SkipExerciseCommand.Execute(null);
            Assert.Equal(14, viewModel.CurrentExercise!.WorkoutDayExerciseId);
            viewModel.SkipExerciseCommand.Execute(null);
            Assert.True(viewModel.IsActivitySummary);
            Assert.Equal(DisplayFormat.SummaryVolume(275), viewModel.SummaryTotalVolume);
            Assert.Single(session.Saves);
        }
        Assert.Equal(original, Assert.Single(log.ObservedSets!));
    }

    [Theory]
    [InlineData("0")]
    [InlineData("")]
    [InlineData("x")]
    public async Task InvalidEditedRepsCannotReplaceSavedWork(string reps)
    {
        var session = ResumedStrengthSession();
        using var viewModel = CreateViewModel(session);
        await viewModel.LoadSession(7);
        viewModel.JumpToExerciseCommand.Execute(0);
        var exercise = viewModel.CurrentExercise!;
        exercise.Sets[1].RepsInput = reps;
        await viewModel.NextExerciseCommand.ExecuteAsync(null);

        Assert.Null(session.Saved?.Exercises?.Single());
        Assert.Equal("Ui_Workout_Error_SetsReps", viewModel.ErrorText);
        exercise.Sets[1].RepsInput = "11";
        Assert.False(viewModel.HasInputValidationMessage);
        await viewModel.NextExerciseCommand.ExecuteAsync(null);
        var log = Assert.Single(Assert.Single(session.Saves).Exercises!);
        Assert.Collection(log.ObservedSets!,
            first => Assert.Equal(new ObservedSetRecord(1, 11, 20m, 3), first),
            second => Assert.Equal(new ObservedSetRecord(2, 10, 21.25m, 2, false), second));
    }

    [Fact]
    public async Task RemovingAllObservationsFromMixedDetailCannotPromotePlan()
    {
        var session = ResumedStrengthSession();
        using var viewModel = CreateViewModel(session);
        await viewModel.LoadSession(7);
        viewModel.JumpToExerciseCommand.Execute(0);
        var exercise = viewModel.CurrentExercise!;
        foreach (var saved in exercise.Sets.Where(row => row.IsObserved).ToArray())
            exercise.RemoveSetCommand.Execute(saved);
        await viewModel.NextExerciseCommand.ExecuteAsync(null);

        Assert.Null(session.Saved?.Exercises?.Single());
        Assert.Equal("Workout_Session_EditWorkingSet", viewModel.ErrorText);
        Assert.Same(exercise, viewModel.CurrentExercise);
    }

    [Theory]
    [InlineData(false, false, 3, 20)]
    [InlineData(true, false, 3, 20)]
    [InlineData(false, true, 3, 15)]
    [InlineData(false, false, 1, 20)]
    [InlineData(true, false, 1, 20)]
    public async Task AggregateSaveWithoutObservedHistoryStillUsesWorkingRows(
        bool logged, bool calibration, int count, int load)
    {
        var session = PlannedStrengthSession(logged, calibration);
        var clock = new SetClock();
        using var viewModel = CreateViewModel(session, clock: clock);
        await viewModel.LoadSession(7);
        viewModel.JumpToExerciseCommand.Execute(0);
        var exercise = viewModel.CurrentExercise!;
        if (calibration) exercise.Sets[0].WeightInput = "15";
        while (exercise.Sets.Count > count + 1)
            exercise.RemoveSetCommand.Execute(exercise.Sets.Last());
        await viewModel.CompleteExerciseAsync(clock);

        var log = Assert.Single(Assert.Single(session.Saves).Exercises!);
        Assert.Equal((count, 9, (float?)load), (log.CompletedSets, log.CompletedReps, log.WeightKg));
        Assert.Null(log.ObservedSets);
    }

    [Fact]
    public async Task SavingObservedWorkDoesNotBlockNextExercisesDefaultLog()
    {
        var session = PlannedStrengthSession();
        var clock = new SetClock();
        using var viewModel = CreateViewModel(session, clock: clock);
        await viewModel.LoadSession(7);
        viewModel.CurrentExercise!.Sets[1].RepsInput = "8";
        await viewModel.CompleteExerciseAsync(clock);
        Assert.Equal(14, viewModel.CurrentExercise!.WorkoutDayExerciseId);
        await viewModel.CompleteExerciseAsync(clock);

        Assert.Equal(2, session.Saves.Count);
        var next = Assert.Single(session.Saves[1].Exercises!);
        Assert.Equal((14, 43, 3, 10), (next.WorkoutDayExerciseId, next.ExerciseId, next.CompletedSets, next.CompletedReps));
        Assert.Null(next.ObservedSets);
    }

    [Fact]
    public async Task InitialBodyStaysHiddenUntilExistingSessionResumeResolves()
    {
        var existing = Snapshot();
        var pending = new TaskCompletionSource<ActiveWorkoutSessionSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        var session = new SessionFake { Existing = existing, PendingResume = pending };
        using var viewModel = CreateViewModel(session);
        Assert.False(viewModel.IsSessionBodyReady);

        var load = viewModel.LoadSession(1);
        Assert.Equal(1, session.ResumeCalls);
        Assert.False(load.IsCompleted);
        Assert.False(viewModel.IsSessionBodyReady);

        pending.SetResult(existing with { TimingIntervalId = Guid.NewGuid() });
        await load;

        Assert.True(viewModel.IsSessionBodyReady);
        Assert.Equal(SessionScreen.TimedActivity, viewModel.CurrentScreen);
    }

    [Fact]
    public async Task LeavingDuringInitialResumeDoesNotRevealAbandonedBody()
    {
        var existing = Snapshot();
        var pending = new TaskCompletionSource<ActiveWorkoutSessionSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        var session = new SessionFake { Existing = existing, PendingResume = pending };
        using var viewModel = CreateViewModel(session);
        var load = viewModel.LoadSession(1);
        Assert.True(viewModel.CancelPendingSessionLoad());

        pending.SetResult(existing with { TimingIntervalId = Guid.NewGuid() });
        await load;

        Assert.False(viewModel.IsSessionBodyReady);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task FinishRefreshesTodayOnFirstReturn(bool timed, bool useContinue)
    {
        var active = Snapshot();
        var pending = new TaskCompletionSource<ActiveWorkoutSessionSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        var session = new SessionFake { Existing = active, AllSetsLogged = !timed, FinishResponse = pending.Task };
        var source = new TodaySource();
        using var today = source.CreateDashboard();
        await today.LoadDataCommand.ExecuteAsync(null);
        Assert.Equal("Workout_Overview_ResumeWorkout", today.WorkoutActionText);
        await today.LoadDataCommand.ExecuteAsync(null);
        Assert.Equal(1, source.Reads);

        var routes = new List<string>();
        var markedDays = new List<int>();
        using var vm = new WorkoutSessionViewModel(session, new EmptyCycle(), route =>
        {
            routes.Add(route);
            return today.LoadDataCommand.ExecuteAsync(null);
        }, sessionCompletedAsync: day =>
        {
            today.InvalidateFinishedWorkout(day);
            markedDays.Add(day);
            return Task.CompletedTask;
        });
        await vm.LoadSession(7);
        var exit = useContinue ? vm.FinishActivityCommand : vm.CompleteSessionCommand;
        var finish = (timed ? vm.FinishTimedActivityCommand : exit).ExecuteAsync(null);
        Assert.Single(session.Finishes);
        Assert.Empty(markedDays);
        Assert.Empty(routes);
        Assert.False(today.IsWorkoutRefreshPending);

        source.Completed = true;
        pending.SetResult(active with { IsCompleted = true, CompletedAtUtc = DateTime.UtcNow, PlannedWorkoutDayId = 7 });
        await finish;
        if (timed)
        {
            Assert.True(vm.IsActivitySummary);
            Assert.Empty(routes);
            Assert.Equal(1, source.Reads);
            await exit.ExecuteAsync(null);
        }
        else
        {
            // P11: a confirmed strength save shows B30 first; Done returns to Today.
            Assert.True(vm.IsSavedScreen);
            Assert.Empty(routes);
            Assert.Equal(1, source.Reads);
            await vm.SavedDoneCommand.ExecuteAsync(null);
        }

        Assert.Equal("..", Assert.Single(routes));
        Assert.Single(session.Finishes);
        Assert.False(today.IsWorkoutRefreshPending);
        Assert.Equal("Workout completed", today.WorkoutBadgeText);
        Assert.Equal("Dashboard_Workout_ViewCompleted", today.WorkoutActionText);
        Assert.Equal(7, Assert.Single(markedDays));
        Assert.Equal(2, source.Reads);
        await today.LoadDataCommand.ExecuteAsync(null);
        Assert.Equal(2, source.Reads);
    }

    [Theory]
    [InlineData("timeout")]
    [InlineData("offline")]
    [InlineData("incomplete")]
    [InlineData("canceled")]
    [InlineData("wrong session")]
    [InlineData("wrong day")]
    public async Task FinishWaitsForMatchingAcknowledgmentAndRetriesTheFrozenBody(string outcome)
    {
        var active = Snapshot() with { PlannedWorkoutDayId = 7 };
        var done = active with { IsCompleted = true, CompletedAtUtc = DateTime.UtcNow };
        var session = new SessionFake { Existing = active, AllSetsLogged = true };
        var pending = new TaskCompletionSource<ActiveWorkoutSessionSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        session.FinishResponse = pending.Task;
        var events = new List<string>();
        using var vm = new WorkoutSessionViewModel(session, new EmptyCycle(),
            route => { events.Add(route); return Task.CompletedTask; },
            sessionCompletedAsync: day => { events.Add($"finished:{day}"); return Task.CompletedTask; });
        await vm.LoadSession(7);

        var finish = vm.CompleteSessionCommand.ExecuteAsync(null);
        await vm.FinishActivityCommand.ExecuteAsync(null);
        Assert.Single(session.Finishes);
        Assert.Empty(events);
        if (outcome == "timeout") pending.SetCanceled();
        else if (outcome == "offline") pending.SetException(new HttpRequestException());
        else pending.SetResult(outcome switch
        {
            "incomplete" => active,
            "canceled" => done with { IsCanceled = true },
            "wrong session" => done with { SessionId = Guid.NewGuid() },
            _ => done with { PlannedWorkoutDayId = 8 }
        });
        await finish;
        Assert.Empty(events);
        Assert.Equal("Workout_Session_ConnectionRetry", vm.ErrorText);
        Assert.False(vm.CanAbandonPlannedSession);
        Assert.True(vm.IsSaveFailed);
        Assert.Equal(0, vm.ConfirmedSaveCelebrations);

        session.FinishResponse = Task.FromResult(done with { Replayed = true });
        await vm.FinishActivityCommand.ExecuteAsync(null);
        Assert.Equal(2, session.Finishes.Count);
        Assert.Equal(session.Finishes[0], session.Finishes[1]);
        Assert.True(vm.IsSavedScreen);
        Assert.Equal(["finished:7"], events);
        await vm.SavedDoneCommand.ExecuteAsync(null);
        Assert.Equal(["finished:7", ".."], events);
    }

    [Fact]
    public async Task FinishAfterSignOutCannotInvalidateOrNavigateTheNextAccount()
    {
        using var account = new CancellationTokenSource();
        var pending = new TaskCompletionSource<ActiveWorkoutSessionSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        var active = Snapshot();
        var session = new SessionFake { Existing = active, AllSetsLogged = true, FinishResponse = pending.Task };
        var calls = 0;
        using var vm = new WorkoutSessionViewModel(session, new EmptyCycle(),
            _ => { calls++; return Task.CompletedTask; },
            sessionCompletedAsync: _ => { calls++; return Task.CompletedTask; },
            accountCancellation: account.Token);
        await vm.LoadSession(7);
        var finish = vm.CompleteSessionCommand.ExecuteAsync(null);
        Assert.Single(session.Finishes);
        account.Cancel();
        pending.SetResult(active with { IsCompleted = true });
        await finish;
        await vm.FinishActivityCommand.ExecuteAsync(null);
        Assert.Equal(0, calls);
        Assert.Single(session.Finishes);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task FinishAfterDisposalCannotPublishOrNavigate(bool signOut, bool timeout)
    {
        using var account = new CancellationTokenSource();
        var pending = new TaskCompletionSource<ActiveWorkoutSessionSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        var active = Snapshot();
        var session = new SessionFake { Existing = active, AllSetsLogged = true, FinishResponse = pending.Task };
        var calls = 0;
        using var vm = new WorkoutSessionViewModel(session, new EmptyCycle(),
            _ => { calls++; return Task.CompletedTask; },
            sessionCompletedAsync: _ => { calls++; return Task.CompletedTask; },
            accountCancellation: account.Token);
        await vm.LoadSession(7);
        var finish = vm.CompleteSessionCommand.ExecuteAsync(null);
        Assert.Single(session.Finishes);
        if (signOut) account.Cancel();
        vm.Dispose();
        if (timeout) pending.SetCanceled();
        else pending.SetResult(active with { IsCompleted = true, PlannedWorkoutDayId = 7 });
        await finish;
        await vm.FinishActivityCommand.ExecuteAsync(null);
        Assert.Equal(0, calls);
        Assert.Single(session.Finishes);
        Assert.False(vm.HasError);
    }

    [Fact]
    public async Task FinishAcceptsMatchingCompletedSessionWithoutOptionalDayEcho()
    {
        var session = new SessionFake { Existing = Snapshot(), AllSetsLogged = true };
        var marked = new List<int>();
        using var vm = new WorkoutSessionViewModel(session, new EmptyCycle(), _ => Task.CompletedTask,
            sessionCompletedAsync: day => { marked.Add(day); return Task.CompletedTask; });
        await vm.LoadSession(7);
        await vm.CompleteSessionCommand.ExecuteAsync(null);
        Assert.Equal(7, Assert.Single(marked));
        Assert.Single(session.Finishes);
    }

    [Fact]
    public async Task FinishRejectsTheOldOverviewAndCoalescesCompetingLoads()
    {
        var source = new TodaySource();
        using var today = source.CreateDashboard();
        await today.LoadDataCommand.ExecuteAsync(null);
        var oldRead = new TaskCompletionSource<DashboardOverviewResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
        source.NextRead = oldRead.Task;
        var oldLoad = today.RefreshCommand.ExecuteAsync(null);
        Assert.Equal(2, source.Reads);
        var publishedTitles = new List<string>();
        today.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(today.WorkoutTitle)) publishedTitles.Add(today.WorkoutTitle);
        };
        today.InvalidateFinishedWorkout(7);
        Assert.True(today.IsWorkoutRefreshPending);
        Assert.False(today.IsTodaysWorkoutCompleted);
        await today.StartWorkoutCommand.ExecuteAsync(null);
        Assert.Equal(0, source.LastOpenedDay);

        source.Completed = true;
        var first = today.LoadDataCommand.ExecuteAsync(null);
        var second = today.LoadDataCommand.ExecuteAsync(null);
        oldRead.SetResult(TodaySource.Summary(false) with { WorkoutTitle = "late" });
        await Task.WhenAll(oldLoad, first, second);
        Assert.DoesNotContain("late", publishedTitles);
        Assert.Equal(3, source.Reads);
        Assert.False(today.IsWorkoutRefreshPending);
        Assert.True(today.IsTodaysWorkoutCompleted);
    }

    [Fact]
    public async Task FinishKeepsStaleResumeHiddenUntilRetryReadsTodaysActualSelection()
    {
        var source = new TodaySource();
        using var today = source.CreateDashboard();
        await today.LoadDataCommand.ExecuteAsync(null);
        today.InvalidateFinishedWorkout(7);
        source.NextRead = Task.FromException<DashboardOverviewResponse>(new HttpRequestException());
        await today.LoadDataCommand.ExecuteAsync(null);
        Assert.True(today.HasRefreshError);
        Assert.True(today.IsWorkoutRefreshPending);
        Assert.True(today.HasDashboardContent);

        source.NextRead = Task.FromResult(TodaySource.Summary(false) with
            { WorkoutDayId = 8, WorkoutSubtitle = "", SessionProgressText = "Scheduled for today" });
        await today.RetryLoadCommand!.ExecuteAsync(null);
        Assert.False(today.IsWorkoutRefreshPending);
        Assert.False(today.IsTodaysWorkoutCompleted);
        Assert.Equal("Dashboard_Workout_StartWorkout", today.WorkoutActionText);
        await today.StartWorkoutCommand.ExecuteAsync(null);
        Assert.Equal(8, source.LastOpenedDay);
    }

    [Fact]
    public async Task FinishRefreshInFlightIsDiscardedWhenTheAccountChanges()
    {
        var source = new TodaySource();
        using var today = source.CreateDashboard();
        await today.LoadDataCommand.ExecuteAsync(null);
        today.InvalidateFinishedWorkout(7);
        var old = new TaskCompletionSource<DashboardOverviewResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
        source.NextRead = old.Task;
        var load = today.LoadDataCommand.ExecuteAsync(null);
        today.ResetCheckInForAccountChange();
        old.SetResult(TodaySource.Summary(true));
        await load;
        Assert.False(today.HasDashboardContent);
        Assert.False(today.IsWorkoutRefreshPending);
        await today.StartWorkoutCommand.ExecuteAsync(null);
        Assert.Equal(0, source.LastOpenedDay);
        await today.LoadDataCommand.ExecuteAsync(null);
        Assert.True(today.HasDashboardContent);
        Assert.False(today.IsTodaysWorkoutCompleted);
        Assert.Equal(3, source.Reads);
    }

    private sealed class TodaySource : IDashboardOverviewUseCase, IProfileUnitsUseCase
    {
        public int Reads { get; private set; }
        public bool Completed { get; set; }
        public int LastOpenedDay { get; private set; }
        public Task<DashboardOverviewResponse>? NextRead { get; set; }

        public DashboardViewModel CreateDashboard() =>
            new(this, null!, new DailyCheckInUseCase(null!), new CyclePhaseProjectionUseCase(), this,
                () => Task.CompletedTask, () => Task.CompletedTask,
                day => { LastOpenedDay = day; return Task.CompletedTask; }, () => Task.CompletedTask, () => { });

        public Task<DashboardOverviewResponse> LoadAsync(DashboardOverviewRequest request, CancellationToken ct)
        {
            Reads++;
            var next = NextRead;
            NextRead = null;
            return next ?? Task.FromResult(Summary(Completed));
        }

        public static DashboardOverviewResponse Summary(bool completed) => new(
                "Synthetic", "Unknown", "", false, null, 0, 28, 0, 0, false, false,
                0, 0, 0, 0, 0, 0, 0, 0, 0, 0, false, "", "", "", "", 0, "", 0, "",
                "Synthetic workout", completed ? "Completed Today" : "In Progress", "1 min", "1 sets completed",
                "Moderate", completed ? "Completed (100 kg volume)" : "Active Session", "Strength", 7, [], []);

        public Task<DashboardCalendarResponse> LoadCalendarAsync(DashboardCalendarRequest request, CancellationToken ct) =>
            throw new NotSupportedException();
        public Task<LoadProfileUnitsResult> LoadAsync(CancellationToken ct) =>
            Task.FromResult(new LoadProfileUnitsResult(null, ProfileUnitsError.ProfileMissing));
        public Task<SaveProfileUnitsResult> SaveAsync(SaveProfileUnitsRequest request, CancellationToken ct) =>
            throw new NotSupportedException();
    }

    [Fact]
    public async Task Pain_pauses_at_once_skips_the_painful_movement_and_never_auto_resumes()
    {
        var session = PlannedStrengthSession();
        using var vm = CreateViewModel(session);
        await vm.LoadSession(7);
        Assert.True(vm.IsSessionPaused);
        await vm.ResumeSessionCommand.ExecuteAsync(null);
        Assert.False(vm.IsSessionPaused);
        Assert.Equal(1, session.ResumeCalls);
        var painful = vm.CurrentExercise!.WorkoutDayExerciseId;

        await vm.ReportPainCommand.ExecuteAsync(null);

        Assert.True(vm.IsSessionPaused);
        Assert.True(vm.IsPainReportVisible);
        Assert.True(vm.HasPainReports);
        Assert.True(session.PauseCalls >= 1);
        Assert.NotEqual(painful, vm.CurrentExercise!.WorkoutDayExerciseId);
        Assert.True(vm.HasPainSkippedText); // The pause says which movement was left out and why.
        Assert.StartsWith("Workout_Session_PainSkippedFormat", vm.PainSkippedText);
        Assert.Empty(session.Saves);
        Assert.Empty(session.Finishes);
        vm.KeepPausedCommand.Execute(null);
        Assert.False(vm.IsPainReportVisible);
        Assert.True(vm.IsSessionPaused);
        Assert.Equal(1, session.ResumeCalls);
        Assert.Empty(session.StartAttempts);
        vm.SelectPainLocationCommand.Execute(vm.PainLocations[0]);
        Assert.True(vm.PainLocations[0].IsSelected);
        vm.SelectPainLocationCommand.Execute(vm.PainLocations[1]);
        Assert.False(vm.PainLocations[0].IsSelected);
        Assert.True(vm.PainLocations[1].IsSelected);
    }

    [Fact]
    public async Task Explicit_start_from_today_opens_set_one_running()
    {
        var occurrence = Guid.NewGuid();
        var active = Snapshot() with { ConfirmedActiveSeconds = 0, StartedAtUtc = DateTime.UtcNow,
            OccurrenceId = occurrence, PlannedWorkoutDayId = 17 };
        var session = new SessionFake
        {
            Existing = active,
            Detail = new(17, "Session", "", "", false, [new(21, 4, "Movement", "STRENGTH", false, []) { PlannedSets = 2 }], [])
        };
        using var vm = CreateViewModel(session);
        await vm.LoadSession(17, readyRoute: new ReadySessionRoute(17, active.SessionId, occurrence));
        Assert.True(vm.IsExerciseFlow);
        Assert.False(vm.IsSessionPaused);
        Assert.Equal(1, session.ResumeCalls);
        Assert.Empty(session.StartAttempts);
    }

    [Fact]
    public async Task Resume_after_relaunch_keeps_session_id_set_reps_and_timer()
    {
        var owner = Guid.NewGuid(); var storage = new PendingSlot();
        var occurrence = Guid.NewGuid();
        var active = Snapshot() with { OccurrenceId = occurrence, PlannedWorkoutDayId = 17 };
        var session = new SessionFake
        {
            Existing = active,
            Detail = new(17, "Session", "", "", false, [new(21, 4, "Movement", "STRENGTH", false, []) { PlannedSets = 2 }], [])
        };
        var route = new ReadySessionRoute(17, active.SessionId, occurrence);
        WorkoutSessionViewModel New() => new(session, new EmptyCycle(), _ => Task.CompletedTask,
            rollingAccountIdProvider: _ => Task.FromResult<Guid?>(owner), protectedRecovery: storage);
        using (var first = New())
        {
            await first.LoadSession(17, readyRoute: route);
            Assert.False(first.IsSessionPaused);
            Assert.Equal(1, session.ResumeCalls);
            var set = first.CurrentExercise!.Sets[0];
            set.RepsInput = "8"; set.WeightInput = "22.5";
            await first.StartRestTimerAsync(90);
        }
        using var reopened = New();
        await reopened.LoadSession(17, readyRoute: route);
        Assert.False(reopened.IsSessionPaused);
        Assert.True(reopened.IsExerciseFlow);
        Assert.Equal(2, session.ResumeCalls);
        Assert.Empty(session.StartAttempts);
        Assert.Equal("8", reopened.CurrentExercise!.Sets[0].RepsInput);
        Assert.Equal("22.5", reopened.CurrentExercise.Sets[0].WeightInput);
        reopened.AbandonPlannedSession();
        await reopened.PauseWorkoutCommand.ExecuteAsync(null);
        Assert.True(reopened.IsSessionPaused);
        await reopened.ResumeSessionCommand.ExecuteAsync(null);
        Assert.False(reopened.IsSessionPaused);
        Assert.Equal(3, session.ResumeCalls);
        Assert.Equal("8", reopened.CurrentExercise!.Sets[0].RepsInput);
        Assert.Empty(session.StartAttempts);
    }

    [Fact]
    public async Task Stop_sheet_pause_shows_the_paused_surface_and_keeps_every_logged_set()
    {
        var session = PlannedStrengthSession();
        var clock = new SetClock();
        using var vm = CreateViewModel(session, clock: clock);
        await vm.LoadSession(7);
        await vm.ResumeSessionCommand.ExecuteAsync(null);
        await vm.CompleteExerciseAsync(clock);
        var current = vm.CurrentExercise!.WorkoutDayExerciseId;
        var pauses = session.PauseCalls;

        vm.AbandonPlannedSession();
        Assert.True(vm.CanPauseWorkout);
        await vm.PauseWorkoutCommand.ExecuteAsync(null);

        Assert.False(vm.IsAbandonConfirmationVisible);
        Assert.True(vm.IsSessionPaused);
        Assert.False(vm.IsPainReportVisible);
        Assert.False(vm.HasPainReports);
        Assert.True(vm.CanLeavePaused);
        Assert.True(session.PauseCalls > pauses);
        Assert.Equal(current, vm.CurrentExercise!.WorkoutDayExerciseId);
        Assert.Single(session.Saves);
        Assert.Empty(session.Finishes);
        Assert.Empty(session.Abandons);

        // A second Stop sheet has nothing left to pause.
        vm.AbandonPlannedSession();
        Assert.False(vm.CanPauseWorkout);
        vm.CancelAbandonPlannedSession();
        Assert.True(vm.IsSessionPaused);

        await vm.ResumeSessionCommand.ExecuteAsync(null);
        Assert.False(vm.IsSessionPaused);
        Assert.Equal(current, vm.CurrentExercise!.WorkoutDayExerciseId);
        Assert.Single(session.Saves);
    }

    [Fact]
    public async Task Cancelling_the_stop_sheet_leaves_the_session_running()
    {
        var session = PlannedStrengthSession();
        using var vm = CreateViewModel(session);
        await vm.LoadSession(7);
        await vm.ResumeSessionCommand.ExecuteAsync(null);
        var pauses = session.PauseCalls;

        vm.AbandonPlannedSession();
        vm.CancelAbandonPlannedSession();

        Assert.False(vm.IsAbandonConfirmationVisible);
        Assert.False(vm.IsSessionPaused);
        Assert.Equal(pauses, session.PauseCalls);
        Assert.Equal(1, session.ResumeCalls);
    }

    [Fact]
    public async Task Back_to_today_from_pause_keeps_the_session_and_resume_returns_to_it()
    {
        var owner = Guid.NewGuid(); var storage = new PendingSlot();
        var occurrence = Guid.NewGuid();
        var active = Snapshot() with { OccurrenceId = occurrence, PlannedWorkoutDayId = 17 };
        var session = new SessionFake
        {
            Existing = active,
            Detail = new(17, "Session", "", "", false, [new(21, 4, "Movement", "STRENGTH", false, []) { PlannedSets = 2 }], [])
        };
        var route = new ReadySessionRoute(17, active.SessionId, occurrence);
        var navigated = new List<string>();
        WorkoutSessionViewModel New() => new(session, new EmptyCycle(), target => { navigated.Add(target); return Task.CompletedTask; },
            rollingAccountIdProvider: _ => Task.FromResult<Guid?>(owner), protectedRecovery: storage);
        using (var first = New())
        {
            await first.LoadSession(17, readyRoute: route);
            await first.ResumeSessionCommand.ExecuteAsync(null);
            var set = first.CurrentExercise!.Sets[0];
            set.RepsInput = "8"; set.WeightInput = "22.5";
            await first.StartRestTimerAsync(90);
            first.AbandonPlannedSession();
            await first.PauseWorkoutCommand.ExecuteAsync(null);

            await first.LeavePausedCommand.ExecuteAsync(null);
        }
        Assert.Equal(["..", "//DashboardPage"], navigated);
        Assert.Empty(session.Finishes);
        Assert.Empty(session.Abandons);
        Assert.Empty(session.StartAttempts);

        using var reopened = New();
        await reopened.LoadSession(17, readyRoute: route);
        Assert.False(reopened.IsSessionPaused);
        Assert.Equal(2, session.ResumeCalls);
        Assert.Equal("8", reopened.CurrentExercise!.Sets[0].RepsInput);
        Assert.Equal("22.5", reopened.CurrentExercise.Sets[0].WeightInput);
        Assert.Empty(session.StartAttempts);
        Assert.Empty(session.Saves);
    }

    [Fact]
    public async Task A_pain_skip_survives_a_restart_and_resume_never_offers_the_movement_again()
    {
        var storage = new PendingSlot();
        var session = PlannedStrengthSession();
        WorkoutSessionViewModel New() => new(session, new EmptyCycle(), _ => Task.CompletedTask,
            protectedRecovery: storage);
        int painful;
        using (var first = New())
        {
            await first.LoadSession(7);
            await first.ResumeSessionCommand.ExecuteAsync(null);
            painful = first.CurrentExercise!.WorkoutDayExerciseId;
            await first.ReportPainCommand.ExecuteAsync(null);
        }

        using var reopened = New();
        await reopened.LoadSession(7);
        Assert.True(reopened.IsSessionPaused);
        Assert.True(reopened.HasPainReports);
        await reopened.ResumeSessionCommand.ExecuteAsync(null);
        Assert.NotEqual(painful, reopened.CurrentExercise!.WorkoutDayExerciseId);
        await reopened.NextExerciseCommand.ExecuteAsync(null);
        Assert.NotEqual(painful, reopened.CurrentExercise?.WorkoutDayExerciseId);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_pain_skipped_movement_is_passed_over_when_the_order_wraps_around(bool restart)
    {
        var storage = new PendingSlot();
        var template = PlannedStrengthSession().LoggedExercise!;
        var session = new SessionFake
        {
            Existing = Snapshot(),
            Detail = new WorkoutSessionDetailDto(7, "Synthetic", "", "", false,
                [template, template with { WorkoutDayExerciseId = 14 }, template with { WorkoutDayExerciseId = 15 }], [])
        };
        var clock = new SetClock();
        WorkoutSessionViewModel New() => new(session, new EmptyCycle(), _ => Task.CompletedTask,
            protectedRecovery: storage, clock: clock);
        var vm = New();
        await vm.LoadSession(7);
        await vm.ResumeSessionCommand.ExecuteAsync(null);
        vm.JumpToExerciseCommand.Execute(1);
        await vm.ReportPainCommand.ExecuteAsync(null);
        if (restart)
        {
            vm.Dispose();
            vm = New();
            await vm.LoadSession(7);
        }
        using var current = vm;
        await vm.ResumeSessionCommand.ExecuteAsync(null);

        vm.JumpToExerciseCommand.Execute(2);
        vm.PreviousExerciseCommand.Execute(null);
        Assert.Equal(13, vm.CurrentExercise!.WorkoutDayExerciseId);

        vm.JumpToExerciseCommand.Execute(2);
        await vm.CompleteExerciseAsync(clock);
        Assert.Equal(13, vm.CurrentExercise.WorkoutDayExerciseId);
        await vm.CompleteExerciseAsync(clock);
        Assert.NotEqual(14, vm.CurrentExercise?.WorkoutDayExerciseId);
    }

    [Fact]
    public async Task A_pain_report_from_the_paused_screen_skips_the_movement_and_survives_a_restart()
    {
        var storage = new PendingSlot();
        var session = PlannedStrengthSession();
        WorkoutSessionViewModel New() => new(session, new EmptyCycle(), _ => Task.CompletedTask,
            protectedRecovery: storage);
        int painful;
        using (var first = New())
        {
            await first.LoadSession(7);
            Assert.True(first.IsSessionPaused);
            painful = first.CurrentExercise!.WorkoutDayExerciseId;
            await first.ReportPainCommand.ExecuteAsync(null);
            Assert.NotEqual(painful, first.CurrentExercise!.WorkoutDayExerciseId);
        }

        using var reopened = New();
        await reopened.LoadSession(7);
        await reopened.ResumeSessionCommand.ExecuteAsync(null);
        Assert.NotEqual(painful, reopened.CurrentExercise!.WorkoutDayExerciseId);
        Assert.Empty(session.Saves);
    }

    [Fact]
    public async Task After_a_pain_report_the_paused_surface_offers_no_way_out_that_forgets_it()
    {
        var session = PlannedStrengthSession();
        var navigated = new List<string>();
        using var vm = new WorkoutSessionViewModel(session, new EmptyCycle(), target => { navigated.Add(target); return Task.CompletedTask; });
        await vm.LoadSession(7);
        await vm.ResumeSessionCommand.ExecuteAsync(null);
        await vm.ReportPainCommand.ExecuteAsync(null);
        vm.KeepPausedCommand.Execute(null);

        Assert.True(vm.IsSessionPaused);
        Assert.False(vm.CanLeavePaused);
        await vm.LeavePausedCommand.ExecuteAsync(null);
        Assert.Empty(navigated);
        Assert.True(vm.IsSessionPaused);
        Assert.Equal(1, session.ResumeCalls);

        // The report still counts after an explicit Resume and a later ordinary pause.
        await vm.ResumeSessionCommand.ExecuteAsync(null);
        vm.AbandonPlannedSession();
        await vm.PauseWorkoutCommand.ExecuteAsync(null);
        Assert.True(vm.IsSessionPaused);
        Assert.False(vm.CanLeavePaused);
    }

    [Fact]
    public async Task Stop_sheet_pause_on_a_timed_activity_is_the_timed_pause()
    {
        var session = new SessionFake { Existing = Snapshot() };
        using var vm = CreateViewModel(session);
        await vm.LoadSession(7);
        Assert.True(vm.IsTimedActivityScreen);

        vm.AbandonPlannedSession();
        Assert.True(vm.CanPauseWorkout);
        await vm.PauseWorkoutCommand.ExecuteAsync(null);

        Assert.False(vm.IsAbandonConfirmationVisible);
        Assert.True(vm.IsTimedActivityPaused);
        Assert.False(vm.IsSessionPaused);
        Assert.True(vm.CanResumeTimedActivity);
        Assert.Empty(session.Finishes);
    }

    [Fact]
    public async Task Double_tap_on_complete_logs_one_set_and_advances_once()
    {
        var session = PlannedStrengthSession();
        session.PendingLog = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var clock = new SetClock();
        using var vm = CreateViewModel(session, clock: clock);
        await vm.LoadSession(7);
        await vm.ResumeSessionCommand.ExecuteAsync(null);
        await vm.CompleteSetsBeforeLastAsync(clock);
        var first = vm.NextExerciseCommand.ExecuteAsync(null);
        var second = vm.NextExerciseCommand.ExecuteAsync(null);
        session.PendingLog.SetResult();
        await Task.WhenAll(first, second);
        Assert.Single(session.Saves);
        Assert.Equal(14, vm.CurrentExercise!.WorkoutDayExerciseId);
    }

    [Fact]
    public async Task Pause_and_resume_keep_typed_inputs()
    {
        var session = PlannedStrengthSession();
        using var vm = CreateViewModel(session);
        await vm.LoadSession(7);
        await vm.ResumeSessionCommand.ExecuteAsync(null);
        var set = vm.ActiveSet!;
        set.WeightInput = "27.5"; set.RepsInput = "11"; set.RirInput = "2";
        vm.StepWeightCommand.Execute("2.5");
        Assert.Equal("30", set.WeightInput);
        vm.StepRepsCommand.Execute("1");
        Assert.Equal("12", set.RepsInput);
        await vm.ReportPainCommand.ExecuteAsync(null);
        Assert.True(vm.IsSessionPaused);
        await vm.ResumeSessionCommand.ExecuteAsync(null);
        vm.JumpToExerciseCommand.Execute(0);
        var kept = vm.ActiveSet!;
        Assert.Equal("30", kept.WeightInput);
        Assert.Equal("12", kept.RepsInput);
        Assert.Equal(2, kept.Rir);
    }

    [Fact]
    public async Task Hide_toggle_mid_edit_keeps_typed_inputs_timer_and_safety_state()
    {
        var session = PlannedStrengthSession();
        var cycle = new ToggleableCycle();
        using var vm = new WorkoutSessionViewModel(session, cycle, _ => Task.CompletedTask);
        await vm.LoadSession(7);
        await vm.ResumeSessionCommand.ExecuteAsync(null);
        var set = vm.ActiveSet!;
        set.WeightInput = "27.5"; set.RepsInput = "11"; set.RirInput = "2";
        await vm.StartRestTimerAsync(90);
        await vm.PauseRestTimerAsync();
        Assert.True(vm.IsRestTimerVisible);
        Assert.False(vm.HasPainReports);
        var timerBefore = vm.RestTimerRemainingSeconds;
        Assert.InRange(timerBefore, 1, 90);

        cycle.Hidden = true;
        Assert.Equal("27.5", set.WeightInput);
        Assert.Equal("11", set.RepsInput);
        Assert.Equal(timerBefore, vm.RestTimerRemainingSeconds);
        Assert.True(vm.IsRestTimerVisible);
        Assert.False(vm.HasPainReports);

        cycle.Hidden = false;
        vm.JumpToExerciseCommand.Execute(0);
        var kept = vm.ActiveSet!;
        Assert.Equal("27.5", kept.WeightInput);
        Assert.Equal("11", kept.RepsInput);
        Assert.Equal(2, kept.Rir);
        Assert.Equal(timerBefore, vm.RestTimerRemainingSeconds);
    }

    [Fact]
    public async Task Pain_in_one_place_leaves_out_only_the_exercises_that_load_it_and_the_workout_goes_on()
    {
        var session = ReviewSession();
        var template = PlannedStrengthSession().LoggedExercise!;
        session.Detail = ReviewSession().Detail! with
        {
            Exercises =
            [
                template with { WorkoutDayExerciseId = 21, Name = "Walking Lunge" },
                template with { WorkoutDayExerciseId = 22, Name = "Goblet Squat" },
                template with { WorkoutDayExerciseId = 23, Name = "Dead Bug" }
            ]
        };
        using var vm = CreateViewModel(session);
        await vm.LoadSession(7);
        await vm.ResumeSessionCommand.ExecuteAsync(null);
        await vm.ReportPainCommand.ExecuteAsync(null);
        Assert.True(vm.CanContinueAfterPain);
        Assert.False(vm.HasPainAreaText);

        vm.SelectPainLocationCommand.Execute(vm.PainLocations.Single(item => item.Key == "Knee"));
        Assert.True(vm.HasPainAreaText); // Says that the squat goes too, before she agrees.
        await vm.ContinueAfterPainCommand.ExecuteAsync(null);

        Assert.False(vm.IsPainReportVisible);
        Assert.False(vm.IsSessionPaused);
        Assert.True(vm.IsExerciseFlow);
        Assert.Equal(23, vm.CurrentExercise!.WorkoutDayExerciseId);
        Assert.Empty(session.Finishes);
    }

    [Fact]
    public async Task Going_on_after_pain_does_not_jump_over_an_exercise_the_pain_does_not_touch()
    {
        var session = ReviewSession();
        var template = PlannedStrengthSession().LoggedExercise!;
        session.Detail = ReviewSession().Detail! with
        {
            Exercises =
            [
                template with { WorkoutDayExerciseId = 21, Name = "Walking Lunge" },
                template with { WorkoutDayExerciseId = 22, Name = "Dead Bug" },
                template with { WorkoutDayExerciseId = 23, Name = "Goblet Squat" }
            ]
        };
        using var vm = CreateViewModel(session);
        await vm.LoadSession(7);
        await vm.ResumeSessionCommand.ExecuteAsync(null);
        await vm.ReportPainCommand.ExecuteAsync(null);
        Assert.True(vm.CanContinueAfterPain);
        Assert.False(vm.HasPainAreaText);

        vm.SelectPainLocationCommand.Execute(vm.PainLocations.Single(item => item.Key == "Knee"));
        Assert.True(vm.HasPainAreaText); // Says that the squat goes too, before she agrees.
        await vm.ContinueAfterPainCommand.ExecuteAsync(null);

        Assert.False(vm.IsPainReportVisible);
        Assert.False(vm.IsSessionPaused);
        Assert.True(vm.IsExerciseFlow);
        Assert.Equal(22, vm.CurrentExercise!.WorkoutDayExerciseId);
        Assert.Empty(session.Finishes);
    }

    [Fact]
    public async Task Haptics_fire_only_on_set_logged_pain_and_stop()
    {
        var session = PlannedStrengthSession();
        var haptics = new HapticFake();
        using var vm = new WorkoutSessionViewModel(session, new EmptyCycle(), _ => Task.CompletedTask, haptics: haptics);
        await vm.LoadSession(7);
        Assert.Equal(0, haptics.Clicks);
        await vm.ResumeSessionCommand.ExecuteAsync(null);
        Assert.Equal(0, haptics.Clicks);
        vm.ToggleTipsCommand.Execute(null);
        Assert.Equal(0, haptics.Clicks);
        await vm.NextExerciseCommand.ExecuteAsync(null);
        Assert.Equal(1, haptics.Clicks);
        await vm.ReportPainCommand.ExecuteAsync(null);
        Assert.Equal(2, haptics.Clicks);
        vm.KeepPausedCommand.Execute(null);
        Assert.Equal(2, haptics.Clicks);
        vm.AbandonPlannedSessionCommand.Execute(null);
        Assert.Equal(3, haptics.Clicks);
        Assert.True(vm.IsAbandonConfirmationVisible);
    }

    [Fact]
    public async Task Stop_sheet_keeps_going_and_stop_and_save_completes_the_same_session()
    {
        var session = PlannedStrengthSession();
        var clock = new SetClock();
        using var vm = CreateViewModel(session, clock: clock);
        await vm.LoadSession(7);
        await vm.ResumeSessionCommand.ExecuteAsync(null);
        await vm.CompleteExerciseAsync(clock);
        vm.AbandonPlannedSession();
        Assert.True(vm.IsAbandonConfirmationVisible);
        Assert.Empty(session.Finishes);
        vm.CancelAbandonPlannedSession();
        Assert.False(vm.IsAbandonConfirmationVisible);
        vm.AbandonPlannedSession();
        await vm.StopAndSaveCommand.ExecuteAsync(null);
        var finish = Assert.Single(session.Finishes);
        Assert.Equal(session.Existing!.SessionId, finish.Item1);
    }

    [Fact]
    public async Task Stop_with_no_logged_sets_ends_the_session_without_a_save_or_a_dead_retry()
    {
        var session = PlannedStrengthSession();
        var navigated = new List<string>();
        using var vm = new WorkoutSessionViewModel(session, new EmptyCycle(), route => { navigated.Add(route); return Task.CompletedTask; });
        await vm.LoadSession(7);
        await vm.ResumeSessionCommand.ExecuteAsync(null);
        vm.AbandonPlannedSession();
        Assert.Equal("0", vm.StopSetsText);

        await vm.StopAndSaveCommand.ExecuteAsync(null);

        Assert.Empty(session.Finishes);
        Assert.Equal(session.Existing!.SessionId, Assert.Single(session.Abandons));
        Assert.False(vm.IsSaveFailed);
        Assert.False(vm.IsAbandonConfirmationVisible);
        Assert.Equal("..", Assert.Single(navigated));
    }

    [Fact]
    public async Task Ending_from_the_pain_page_with_no_logged_sets_cancels_instead_of_finishing()
    {
        var session = PlannedStrengthSession();
        using var vm = new WorkoutSessionViewModel(session, new EmptyCycle(), _ => Task.CompletedTask);
        await vm.LoadSession(7);
        await vm.ResumeSessionCommand.ExecuteAsync(null);
        await vm.ReportPainCommand.ExecuteAsync(null);

        await vm.EndSessionNowCommand.ExecuteAsync(null);

        Assert.Empty(session.Finishes);
        Assert.Equal(session.Existing!.SessionId, Assert.Single(session.Abandons));
        Assert.False(vm.IsSaveFailed);
    }

    [Fact]
    public async Task Failed_save_keeps_every_set_and_retries_the_same_session_id()
    {
        var session = ReviewSession();
        var failed = new TaskCompletionSource<ActiveWorkoutSessionSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        session.FinishResponse = failed.Task;
        var haptics = new HapticFake();
        using var vm = new WorkoutSessionViewModel(session, new EmptyCycle(), _ => Task.CompletedTask, haptics: haptics);
        await vm.LoadSession(7);
        Assert.True(vm.IsReviewScreen);
        Assert.Equal(2, vm.ReviewExercises.Count);
        Assert.Equal(3, vm.ReviewExercises.Sum(exercise => exercise.Sets.Count));
        Assert.Equal("3", vm.ReviewSetsValueText);
        var sessionId = session.Existing!.SessionId;

        var save = vm.SaveWorkoutCommand.ExecuteAsync(null);
        Assert.Single(session.Finishes);
        failed.SetException(new HttpRequestException("offline"));
        await save;

        Assert.True(vm.IsSaveFailed);
        Assert.Equal("Workout_Session_ConnectionRetry", vm.ErrorText);
        // S41 states the failure itself, so neither the banner nor the Back header repeats above it.
        Assert.False(vm.HasInlineError);
        Assert.False(vm.ShowsSessionHeader);
        Assert.Equal(3, vm.ReviewExercises.Sum(exercise => exercise.Sets.Count));
        Assert.Equal(UiTextCatalog.FormatPlural("Workout_Bloom_SetsKept", 3), vm.SaveFailedSetsKeptText);
        Assert.Equal(0, vm.ConfirmedSaveCelebrations);
        Assert.Equal(0, haptics.Clicks);

        session.FinishResponse = Task.FromResult(session.Existing with { IsCompleted = true, CompletedAtUtc = DateTime.UtcNow, PlannedWorkoutDayId = 7 });
        await vm.RetrySaveCommand.ExecuteAsync(null);
        Assert.Equal(2, session.Finishes.Count);
        Assert.All(session.Finishes, finish => Assert.Equal(sessionId, finish.Item1));
        Assert.Equal(session.Finishes[0], session.Finishes[1]);
        Assert.True(vm.IsSavedScreen);
        Assert.False(vm.ShowsSessionHeader);
        Assert.Equal(1, vm.ConfirmedSaveCelebrations);
        Assert.Equal(1, haptics.Clicks);
    }

    [Fact]
    public async Task Celebration_and_haptic_fire_only_in_the_confirmed_save_callback_once()
    {
        var session = ReviewSession();
        var pending = new TaskCompletionSource<ActiveWorkoutSessionSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        session.FinishResponse = pending.Task;
        var haptics = new HapticFake();
        var celebrations = 0;
        using var vm = new WorkoutSessionViewModel(session, new EmptyCycle(), _ => Task.CompletedTask, haptics: haptics);
        vm.SaveCelebrationRequested += (_, _) => celebrations++;
        await vm.LoadSession(7);

        var save = vm.SaveWorkoutCommand.ExecuteAsync(null);
        Assert.Single(session.Finishes);
        Assert.False(vm.IsSavedScreen);
        Assert.Equal(0, vm.ConfirmedSaveCelebrations);
        Assert.Equal(0, celebrations);
        Assert.Equal(0, haptics.Clicks);

        pending.SetResult(session.Existing! with { IsCompleted = true, CompletedAtUtc = DateTime.UtcNow, PlannedWorkoutDayId = 7 });
        await save;
        Assert.True(vm.IsSavedScreen);
        Assert.Equal(1, vm.ConfirmedSaveCelebrations);
        Assert.Equal(1, celebrations);
        Assert.Equal(1, haptics.Clicks);

        await vm.SaveWorkoutCommand.ExecuteAsync(null);
        await vm.CompleteSessionCommand.ExecuteAsync(null);
        Assert.Single(session.Finishes);
        Assert.Equal(1, vm.ConfirmedSaveCelebrations);
        Assert.Equal(1, celebrations);
        Assert.Equal(1, haptics.Clicks);
    }

    [Fact]
    public async Task Replay_after_relaunch_shows_no_second_celebration()
    {
        var session = ReviewSession();
        var done = session.Existing! with { IsCompleted = true, CompletedAtUtc = DateTime.UtcNow, PlannedWorkoutDayId = 7 };
        session.FinishResponse = Task.FromResult(done);
        var haptics = new HapticFake();
        using (var first = new WorkoutSessionViewModel(session, new EmptyCycle(), _ => Task.CompletedTask, haptics: haptics))
        {
            await first.LoadSession(7);
            await first.SaveWorkoutCommand.ExecuteAsync(null);
            Assert.True(first.IsSavedScreen);
            Assert.Equal(1, first.ConfirmedSaveCelebrations);
        }

        session.Existing = done;
        session.FinishResponse = null;
        var replayHaptics = new HapticFake();
        var replayCelebrations = 0;
        using var replay = new WorkoutSessionViewModel(session, new EmptyCycle(), _ => Task.CompletedTask, haptics: replayHaptics);
        replay.SaveCelebrationRequested += (_, _) => replayCelebrations++;
        await replay.LoadSession(7);
        Assert.False(replay.IsSavedScreen);
        Assert.False(replay.IsSavedSummary);
        Assert.False(replay.IsActivitySummary);
        Assert.Equal(0, replay.ConfirmedSaveCelebrations);
        Assert.Equal(0, replayCelebrations);
        Assert.Equal(0, replayHaptics.Clicks);
        Assert.Single(session.Finishes);
    }

    [Fact]
    public async Task Review_set_edit_updates_the_saved_log_on_the_same_session()
    {
        var session = ReviewSession();
        using var vm = new WorkoutSessionViewModel(session, new EmptyCycle(), _ => Task.CompletedTask);
        await vm.LoadSession(7);
        var exercise = vm.ReviewExercises[0];
        var set = exercise.Sets[1];
        Assert.Equal(22.5, set.WeightKg);
        Assert.Equal(8, set.RepsCompleted);
        Assert.Equal(UiTextCatalog.Format("Workout_Bloom_ReviewSetValueFormat", "22.5", 8), set.ValueText);
        vm.BeginReviewSetEditCommand.Execute(set);
        Assert.True(set.IsEditing);
        Assert.True(exercise.HasEditingSet);
        set.WeightInput = "25";
        set.RepsInput = "10";
        await vm.SaveReviewSetEditCommand.ExecuteAsync(set);
        Assert.False(set.IsEditing);
        Assert.False(exercise.HasEditingSet);
        Assert.Equal(25, set.WeightKg);
        Assert.Equal(10, set.RepsCompleted);
        Assert.Equal(UiTextCatalog.Format("Workout_Bloom_ReviewSetValueFormat", "25", 10), set.ValueText);
        Assert.Equal(string.Join(" · ", exercise.Sets.Select(item => item.ValueText)), exercise.SetsJoinedText);
        Assert.False(vm.HasReviewError);
        var save = Assert.Single(session.Saves);
        Assert.Equal(session.Existing!.SessionId, save.PlannedSessionId);
        var savedSet = Assert.Single(save.Exercises!).ObservedSets!.Single(record => record.SetIndex == 2);
        Assert.Equal(10, savedSet.RepsCompleted);
        Assert.Equal(25m, savedSet.LoadKg);
    }

    [Theory]
    [InlineData("", "", 1)]
    [InlineData("7/10", "", 2)]
    [InlineData("", "2.5 km", 2)]
    [InlineData("7/10", "2.5 km", 3)]
    public void Timed_summary_shows_a_tile_only_for_a_recorded_number(string effort, string distance, int tiles)
    {
        using var vm = new WorkoutSessionViewModel(ReviewSession(), new EmptyCycle(), _ => Task.CompletedTask);
        vm.SummaryDuration = "20 min";
        vm.SummaryEffortText = effort;
        vm.SummaryDistanceText = distance;
        Assert.Equal(tiles, vm.TimedSummaryMetrics.Count);
        Assert.All(vm.TimedSummaryMetrics, metric => Assert.NotEmpty(metric.Value));
    }

    [Theory]
    [InlineData(20, "<1", "Workout_Label_MinutesUnderOne")]
    [InlineData(80, "1", "Workout_Label_Minutes:1")]
    [InlineData(100, "2", "Workout_Label_Minutes:2")]
    public async Task Saved_screen_rounds_the_time_like_every_other_place(int seconds, string value, string label)
    {
        var session = ReviewSession();
        session.FinishObserver = (id, at, _, _, _) => Snapshot(id) with
        {
            IsCompleted = true, CompletedAtUtc = at, TotalDurationSeconds = seconds, PlannedWorkoutDayId = 7
        };
        using var vm = new WorkoutSessionViewModel(session, new EmptyCycle(), _ => Task.CompletedTask);
        await vm.LoadSession(7);
        await vm.SaveWorkoutCommand.ExecuteAsync(null);
        Assert.Equal((value, label), (vm.SavedMinutesText, vm.SavedMinutesLabel));
        Assert.Equal(DisplayFormat.CompletedWorkoutDuration(seconds), vm.ReviewDurationText);
    }

    [Fact]
    public async Task A_workout_left_closed_for_an_hour_shows_its_measured_minutes_not_the_hour()
    {
        var session = ReviewSession();
        session.Existing = session.Existing! with { StartedAtUtc = DateTime.UtcNow.AddHours(-1), ConfirmedActiveSeconds = 480 };
        // A finish sent from the phone's queue returns no snapshot, so the screen relies on its own measure.
        session.FinishObserver = (id, at, _, _, _) => Snapshot(id) with
        {
            IsCompleted = true, CompletedAtUtc = at, TotalDurationSeconds = 0, PlannedWorkoutDayId = 7
        };
        using var vm = new WorkoutSessionViewModel(session, new EmptyCycle(), _ => Task.CompletedTask);
        await vm.LoadSession(7);
        await vm.SaveWorkoutCommand.ExecuteAsync(null);

        Assert.Equal(DisplayFormat.CompletedWorkoutDuration(480), vm.ReviewDurationText);
    }

    [Fact]
    public async Task Saved_screen_shows_real_totals_and_summary_matches_the_saved_session()
    {
        var session = ReviewSession();
        var sessionId = session.Existing!.SessionId;
        session.FinishObserver = (id, at, seconds, rpe, distance) => Snapshot(id) with
        {
            IsCompleted = true, CompletedAtUtc = at, TotalDurationSeconds = 1680, TotalVolumeKg = 820,
            RpeRating = 6, PlannedWorkoutDayId = 7
        };
        Guid? historyId = null;
        using var vm = new WorkoutSessionViewModel(session, new EmptyCycle(), _ => Task.CompletedTask,
            openHistoryAsync: id => { historyId = id; return Task.CompletedTask; });
        await vm.LoadSession(7);
        await vm.SaveWorkoutCommand.ExecuteAsync(null);
        Assert.True(vm.IsSavedScreen);
        Assert.Equal("28", vm.SavedMinutesText);
        Assert.Equal("2", vm.SavedExercisesText);
        Assert.Equal("3", vm.SavedSetsText);
        Assert.Equal("Workout_Label_Exercises:2", vm.SavedExercisesLabel);
        Assert.Equal("Workout_Label_Sets:3", vm.SavedSetsLabel);
        Assert.Equal("Workout_Label_Minutes:28", vm.SavedMinutesLabel);
        Assert.Contains("Lower body", vm.SavedSubtitleText);
        Assert.Contains("Hack squat", vm.SaveFailedContextText);
        Assert.Equal(UiTextCatalog.Get("Workout_Bloom_SummaryFeltModerate"), vm.SavedFeltText);
        Assert.False(vm.HasPainReports);
        Assert.Equal(UiTextCatalog.FormatPlural("Workout_Bloom_SummaryDone", 2), vm.SavedHeadlineText);
        Assert.Equal(
        [
            new(UiTextCatalog.Format("Workout_History_DurationValueFormat", 28), UiTextCatalog.Get("Workout_History_DurationHeader")),
            new("3", UiTextCatalog.FormatPlural("Workout_Heading_Sets", 3)),
            new(UiTextCatalog.Format("Workout_Session_SummaryEffortFormat", 6), UiTextCatalog.Get("Workout_Session_SummaryEffortHeader"))
        ], vm.SavedMetrics);
        // The page header names the workout, so the card over the summary does not name it again.
        Assert.DoesNotContain("LOWER BODY", vm.SavedEyebrowText, StringComparison.OrdinalIgnoreCase);

        vm.SavedViewSummaryCommand.Execute(null);
        Assert.True(vm.IsSavedSummary);
        Assert.Equal(UiTextCatalog.Format("Workout_History_DurationValueFormat", 28), vm.ReviewDurationText);
        Assert.Equal(string.Join(" · ", vm.ReviewExercises[0].Sets.Select(item => item.ValueText)),
            vm.ReviewExercises[0].SetsJoinedText);
        await vm.OpenSavedHistoryCommand.ExecuteAsync(null);
        Assert.Equal(sessionId, historyId);
    }

    [Fact]
    public async Task Summary_states_reported_pain_and_never_an_answer_nobody_gave()
    {
        var session = ReviewSession();
        session.Detail = session.Detail! with
        {
            Exercises = [session.Detail.Exercises[0], PlannedStrengthSession().LoggedExercise! with { WorkoutDayExerciseId = 14 }]
        };
        session.FinishObserver = (id, at, _, _, _) => Snapshot(id) with
        {
            IsCompleted = true, CompletedAtUtc = at, TotalDurationSeconds = 120, RpeRating = null, PlannedWorkoutDayId = 7
        };
        using var vm = new WorkoutSessionViewModel(session, new EmptyCycle(), _ => Task.CompletedTask);
        await vm.LoadSession(7);
        await vm.ResumeSessionCommand.ExecuteAsync(null);
        await vm.ReportPainCommand.ExecuteAsync(null);
        await vm.EndSessionNowCommand.ExecuteAsync(null);
        Assert.True(vm.IsSavedScreen);
        vm.SavedViewSummaryCommand.Execute(null);

        Assert.True(vm.IsSavedSummary);
        Assert.True(vm.HasPainReports);
        Assert.False(vm.HasSavedFelt);
        Assert.Empty(vm.SavedFeltText);
        Assert.Equal(["Workout_History_DurationValueFormat:2", "2"], vm.SavedMetrics.Select(metric => metric.Value));
        Assert.Equal(UiTextCatalog.FormatPlural("Workout_Bloom_SummaryDone", 1), vm.SavedHeadlineText);
        // The same muscle map tile as every other exercise list.
        Assert.Same(ExerciseTileArt.ForExercise(42), Assert.Single(vm.ReviewExercises).Picture);
    }

    [Fact]
    public async Task Save_failed_review_returns_to_recorded_sets_and_back_keeps_the_session()
    {
        var session = ReviewSession();
        session.FinishResponse = Task.FromException<ActiveWorkoutSessionSnapshot>(new HttpRequestException("offline"));
        var routes = new List<string>();
        using var vm = new WorkoutSessionViewModel(session, new EmptyCycle(), route => { routes.Add(route); return Task.CompletedTask; });
        await vm.LoadSession(7);
        await vm.SaveWorkoutCommand.ExecuteAsync(null);
        Assert.True(vm.IsSaveFailed);
        vm.ReviewWorkoutCommand.Execute(null);
        Assert.True(vm.IsReviewScreen);
        Assert.Equal(3, vm.ReviewExercises.Sum(exercise => exercise.Sets.Count));
        Assert.False(vm.CanAbandonPlannedSession);

        await vm.BackToTodayCommand.ExecuteAsync(null);
        Assert.Equal(["..", "//DashboardPage"], routes);
        Assert.Single(session.Finishes);
    }

    private static SessionFake ReviewSession() => new()
    {
        Existing = Snapshot(),
        Detail = new WorkoutSessionDetailDto(7, "Lower body", "", "", false,
            [
                new WorkoutExerciseDetailDto(13, 42, "Hack squat", "STRENGTH", true,
                [
                    new(1, 20, 10, null, false, 90) { IsObserved = true },
                    new(2, 22.5, 8, null, false, 90) { IsObserved = true }
                ])
                {
                    PlannedSets = 2, UsesWeight = true, LoggedSetsText = "2", LoggedRepsText = "9", LoggedWeightText = "22.5"
                },
                new WorkoutExerciseDetailDto(14, 43, "Leg curl", "STRENGTH", true,
                [
                    new(1, 15, 12, null, false, 90) { IsObserved = true }
                ])
                {
                    PlannedSets = 1, UsesWeight = true, LoggedSetsText = "1", LoggedRepsText = "12", LoggedWeightText = "15"
                }
            ], [])
    };

    private sealed class HapticFake : Microsoft.Maui.Devices.IHapticFeedback
    {
        public int Clicks { get; private set; }
        public bool IsSupported => true;
        public void Perform(Microsoft.Maui.Devices.HapticFeedbackType type)
        {
            if (type == Microsoft.Maui.Devices.HapticFeedbackType.Click) Clicks++;
        }
    }

    private static SessionFake PlannedStrengthSession(bool logged = false, bool calibration = false) => new()
    {
        Existing = Snapshot(),
        LoggedExercise = new WorkoutExerciseDetailDto(13, 42, "Synthetic strength", "STRENGTH", logged,
        [
            new(1, 20, 9, null, true, 90),
            new(2, 20, 9, null, false, 90),
            new(3, 20, 9, null, false, 90),
            new(4, 20, 9, null, false, 90)
        ])
        {
            PlannedSets = 3, PlannedWarmUpSets = 1, UsesWeight = true, InspectionEquipment = "Machine", RequiresInitialCalibration = calibration,
            LoggedSetsText = "3", LoggedRepsText = "9", LoggedWeightText = calibration ? "" : "20"
        }
    };

    private static SessionFake SingleWorkingSetSession(bool logged, bool observedWorking, bool observedWarmup) => new()
    {
        Existing = Snapshot(),
        LoggedExercise = new WorkoutExerciseDetailDto(13, 42, "Synthetic strength", "STRENGTH", logged,
        [
            new(1, observedWarmup ? 10 : 20, observedWarmup ? 6 : 9, null, true, 90) { IsObserved = observedWarmup },
            new(2, 20, 9, observedWorking ? 7 : null, false, 90) { IsObserved = observedWorking }
        ]) { UsesWeight = true, LoggedSetsText = "1", LoggedRepsText = "9", LoggedWeightText = "20" }
    };

    private static SessionFake ResumedStrengthSession(bool unilateral = false, bool includeDefault = true) => new()
    {
        Existing = Snapshot(),
        LoggedExercise = new WorkoutExerciseDetailDto(13, 42, "Synthetic strength", "STRENGTH", true,
        [
            new(1, 10, 8, null, true, 90),
            new(2, 20, 9, 7, false, 90, unilateral ? 9 : null, unilateral ? 9 : null) { IsObserved = true },
            new(3, 21.25, 10, unilateral ? null : 8, false, 90, unilateral ? 11 : null, unilateral ? 10 : null)
                { IsObserved = true, TechniqueAcceptable = false },
            .. (includeDefault ? new[] { new WorkoutSetDetailDto(4, 40, 12, null, false, 90) } : [])
        ]) { UsesWeight = true, IsUnilateral = unilateral, LoggedSetsText = "2", LoggedRepsText = "10" }
    };

    private static RollingPlanResolutionResponse RollingResponse(string outcome, Guid? planId, Guid? occurrenceId,
        Guid? pendingWriteId = null, RollingPlanSession? activeSession = null, bool safety = false,
        string? nextAction = null, bool retryable = false, string? diagnostic = null)
    {
        var today = DateOnly.FromDateTime(DateTime.Today);
        var occurrences = occurrenceId is null
            ? []
            : new[] { new RollingPlanOccurrenceDto(occurrenceId, null, today, null, null,
                outcome == "Rest" ? "Rest" : "Strength", false, true, outcome == "Rest", false, false,
                "Scheduled", outcome == "Rest" ? null : 3, "Keep", RollingPlanReason.PlanCurrent) };
        return new RollingPlanResolutionResponse(RollingPlanContract.Version, outcome,
            nextAction ?? (outcome == "Rest" ? "Rest" : "StartSession"),
            [outcome == "Unsolved" ? RollingPlanReason.SafetyReviewRequired : RollingPlanReason.PlanCurrent],
            retryable, planId, Guid.NewGuid(), 1, today, TimeZoneInfo.Local.Id, null, null, pendingWriteId,
            null, diagnostic ?? (outcome == "Rest" ? RollingPlanDiagnosticCode.Rest : RollingPlanDiagnosticCode.Resolved))
        {
            CatalogVersion = RollingPlanUiCopy.DefaultCatalogVersion,
            EvidenceFingerprint = "rolling-evidence-0-0-1",
            IsReadOnly = true,
            SessionStarted = false,
            RequiresSafetyReview = safety,
            Occurrences = occurrences,
            ActiveSession = activeSession
        };
    }

    private static WorkoutSessionDetailDto DetailWithExercise(WorkoutExerciseDetailDto exercise,
        WorkoutSessionDetailDto template) => template with { Exercises = [exercise] };

    private static WorkoutSessionViewModel CreateViewModel(SessionFake session,
        IRollingPlanGateway? gateway = null, Guid? accountId = null, TimeProvider? clock = null)
    {
        Func<CancellationToken, Task<Guid?>>? account = accountId is null
            ? null
            : _ => Task.FromResult<Guid?>(accountId.Value);
        return new WorkoutSessionViewModel(session, new EmptyCycle(), _ => Task.CompletedTask,
            rollingGateway: gateway, rollingAccountIdProvider: account, clock: clock);
    }

    private sealed class RollingGatewayFake(RollingPlanResolutionResponse response) : IRollingPlanGateway
    {
        public int ResolveCalls { get; private set; }
        public int AdjustCallsCount => AdjustCalls.Count;
        public List<(Guid AccountId, ResolveWorkoutPlanRequest Request)> AdjustCalls { get; } = [];
        public List<ResolveWorkoutPlanRequest> ResolveRequests { get; } = [];
        public RollingPlanGatewayContext? LastContext { get; private set; }

        public Task<RollingPlanResolutionResponse> ResolveAsync(Guid accountId, ResolveWorkoutPlanRequest request,
            CancellationToken cancellationToken = default)
        {
            ResolveCalls++;
            ResolveRequests.Add(request);
            return Task.FromResult(response);
        }

        public Task<RollingPlanResolutionResponse> AdjustOccurrenceAsync(Guid accountId,
            ResolveWorkoutPlanRequest request, CancellationToken cancellationToken = default)
        {
            AdjustCalls.Add((accountId, request));
            return Task.FromResult(response);
        }

        public Task<RollingPlanResolutionResponse> ResolveOrLoadCachedAsync(Guid accountId,
            ResolveWorkoutPlanRequest request, RollingPlanGatewayContext context,
            CancellationToken cancellationToken = default)
        {
            ResolveCalls++;
            ResolveRequests.Add(request);
            LastContext = context;
            return Task.FromResult(response);
        }
    }

    private static ActiveWorkoutSessionSnapshot Snapshot(Guid? id = null) =>
        new(id ?? Guid.NewGuid(), "Synthetic workout", DateTime.UtcNow, null, 0, 0, null, null,
            false, false, []) { ConfirmedActiveSeconds = 30 };

    private sealed class EmptyCycle : ICycleOverviewUseCase
    {
        public Task<CycleOverviewSnapshot?> LoadAsync(DateTime start, DateTime end, CancellationToken ct = default) =>
            Task.FromResult<CycleOverviewSnapshot?>(null);
    }

    private sealed class ToggleableCycle : ICycleOverviewUseCase
    {
        public bool Hidden { get; set; }

        public Task<CycleOverviewSnapshot?> LoadAsync(DateTime start, DateTime end, CancellationToken ct = default) =>
            Task.FromResult<CycleOverviewSnapshot?>(null);
    }

    private sealed class SessionFake : IWorkoutSessionActionUseCase
    {
        public ActiveWorkoutSessionSnapshot? Existing { get; set; }
        public WorkoutSessionDetailDto? Detail { get; set; }
        public bool FailNextDetail { get; set; }
        public bool RejectResumeAsUnsafe { get; set; }
        public bool RejectFinishAsUnsafe { get; set; }
        public Task<ActiveWorkoutSessionSnapshot>? FinishResponse { get; set; }
        public WorkoutExerciseDetailDto? LoggedExercise { get; init; }
        public List<LogWorkoutSessionRequest> Saves { get; } = [];
        public LogWorkoutSessionRequest? Saved => Saves.LastOrDefault();
        public Func<Guid, DateTime, int, int?, decimal?, ActiveWorkoutSessionSnapshot>? FinishObserver { get; set; }
        public GenerationFinisherV2? Walk { get; init; }
        public List<(Guid, int, int?, decimal?)> Finishes { get; } = [];
        public bool AllSetsLogged { get; set; }
        public int ResumeCalls { get; private set; }
        public Guid? StartedSessionId { get; private set; }
        public List<(Guid Id, DateTime Start)> StartAttempts { get; } = [];
        public TaskCompletionSource<ActiveWorkoutSessionSnapshot>? PendingStart { get; set; }
        public TaskCompletionSource<ActiveWorkoutSessionSnapshot>? PendingResume { get; set; }
        public TaskCompletionSource? PendingLog { get; set; }
        public Func<Guid, int, bool, ActiveWorkoutSessionSnapshot>? CheckpointObserver { get; set; }
        public int PauseCalls { get; private set; }
        public int LastPauseSeconds { get; private set; }

        public Task<WorkoutSessionDetailDto> GetDetailAsync(int dayId, CancellationToken ct = default)
        {
            if (FailNextDetail)
            {
                FailNextDetail = false;
                throw new HttpRequestException("Synthetic failure");
            }
            if (LoggedExercise is not null)
                return Task.FromResult(new WorkoutSessionDetailDto(dayId, "Synthetic", "", "", false,
                    [LoggedExercise, new(14, 43, "Pending", "STRENGTH", false, [])], []));
            if (Detail is not null)
                return Task.FromResult(Detail with { WorkoutDayId = dayId });
            if (AllSetsLogged)
                return Task.FromResult(new WorkoutSessionDetailDto(dayId, "Synthetic", "", "", false,
                    [new WorkoutExerciseDetailDto(1, 1, "Synthetic movement", "STRENGTH", true, [])], []) { EstimatedTotalMinutes = 50, AttachedFinisher = Walk });
            return Task.FromResult(new WorkoutSessionDetailDto(dayId, "Synthetic", "", "", false, [],
                [new WorkoutActivityDetailDto(1, 1, "CARDIO", "Walk", "", "", "", [])
                    { ActivityType = WorkoutActivityDto.Walking }]));
        }
        public Task<ActiveWorkoutSessionSnapshot?> GetPlannedSessionAsync(int dayId, CancellationToken ct = default) => Task.FromResult(Existing);
        public Task<ActiveWorkoutSessionSnapshot> StartPlannedSessionAsync(int dayId, Guid id, DateTime started, CancellationToken ct = default)
        {
            StartAttempts.Add((id, started));
            StartedSessionId = id;
            return PendingStart?.Task ?? Task.FromResult(Snapshot(id));
        }
        public Task<ActiveWorkoutSessionSnapshot> ResumePlannedTimingAsync(Guid id, Guid operationId, CancellationToken ct = default)
        {
            ResumeCalls++;
            if (RejectResumeAsUnsafe) throw new WorkoutActivityNoLongerSafeException();
            return PendingResume?.Task ?? Task.FromResult(Snapshot(id) with { TimingIntervalId = Guid.NewGuid() });
        }
        public Task<ActiveWorkoutSessionSnapshot> FinishPlannedSessionAsync(Guid id, DateTime completed, int duration, int? rpe = null, decimal? distance = null, CancellationToken ct = default)
        {
            Finishes.Add((id, duration, rpe, distance));
            if (FinishObserver is not null) return Task.FromResult(FinishObserver(id, completed, duration, rpe, distance));
            if (RejectFinishAsUnsafe) throw new WorkoutActivityNoLongerSafeException();
            if (FinishResponse is not null) return FinishResponse;
            return Task.FromResult(Snapshot(id) with { IsCompleted = true, CompletedAtUtc = completed });
        }
        public Task<ActiveWorkoutSessionSnapshot> CheckpointPlannedTimingAsync(Guid id, Guid operationId, Guid intervalId, int measured, bool pause, CancellationToken ct = default)
        {
            if (pause) { PauseCalls++; LastPauseSeconds = measured; }
            if (CheckpointObserver is not null) return Task.FromResult(CheckpointObserver(operationId, measured, pause));
            return Task.FromResult(Snapshot(id));
        }
        public Task<IReadOnlyList<PlannedWorkoutSessionHistoryEntry>> GetPlannedSessionHistoryAsync(int dayId, CancellationToken ct = default) => throw new NotSupportedException();
        public List<Guid> Abandons { get; } = [];
        public Task AbandonPlannedSessionAsync(Guid id, CancellationToken ct = default) { Abandons.Add(id); return Task.CompletedTask; }
        public Task LogAsync(LogWorkoutSessionRequest request, CancellationToken ct = default)
        {
            Saves.Add(request);
            return PendingLog?.Task ?? Task.CompletedTask;
        }
        public Task<IReadOnlyList<WorkoutSwapCandidateDto>> GetSwapCandidatesAsync(int id, CancellationToken ct = default) => throw new NotSupportedException();
        public Task SwapAsync(SwapWorkoutExerciseRequest request, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<WorkoutMovementNoteDto> GetMovementNoteAsync(int id, CancellationToken ct = default) => throw new NotSupportedException();
        public Task SaveMovementNoteAsync(SaveWorkoutMovementNoteRequest request, CancellationToken ct = default) => throw new NotSupportedException();
        public Task SetExerciseOptionalAsync(SetWorkoutExerciseOptionalRequest request, CancellationToken ct = default) => throw new NotSupportedException();
        public Task SplitSupersetAsync(SplitWorkoutSupersetRequest request, CancellationToken ct = default) => throw new NotSupportedException();
    }
}
