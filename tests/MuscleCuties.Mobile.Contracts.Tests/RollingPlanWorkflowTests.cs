using MuscleCuties.UI.Services.Localization;
using MuscleCuties.UI.Services.Workout;
using MuscleCuties.UseCases.Features.Workout.Session;
using MuscleCuties.UseCases.Features.Workout.Session.Contracts;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MuscleCuties.Core.Domain.Workout.Planning;
using MuscleCuties.Infrastructure.ApiClient;
using MuscleCuties.Infrastructure.Caching;
using MuscleCuties.Infrastructure.Cloud;
using MuscleCuties.UseCases.Features.Caching;
using MuscleCuties.UseCases.Features.Cycle.Overview;
using MuscleCuties.UseCases.Features.Workout.ActiveSession;
using ActiveWorkoutSessionSnapshot = MuscleCuties.UseCases.Features.Workout.ActiveSession.ActiveWorkoutSessionSnapshot;
using MuscleCuties.UseCases.Features.Workout.Session;
using MuscleCuties.UseCases.Features.Workout.Overview;
using MuscleCuties.UseCases.Features.Workout.Overview.Contracts;
using MuscleCuties.UseCases.Features.Workout.Session.Contracts;
using MuscleCuties.UI.Models.UI.Workout;
using MuscleCuties.UseCases.Features.Workout.Planning;
using MuscleCuties.UseCases.Features.Workout.Planning.Contracts;
using MuscleCuties.UI.ViewModels.Workout;
using Xunit;

namespace MuscleCuties.Mobile.Contracts.Tests;

public sealed class RollingPlanWorkflowTests
{
    [Fact]
    public async Task InspectionDoesNotClaimRetiredPlanSessionWithSameNumericId()
    {
        var plan = Guid.NewGuid();
        var revision = Guid.NewGuid();
        var detail = new WorkoutSessionDetailDto(72, "Second session", "", "", false,
        [
            new(1, 2, "Row", "STRENGTH", false, []) { UsesWeight = true, RequiresInitialCalibration = true,
                TargetText = "2 × 8", RestSeconds = 60, TechniqueNotes = "Keep elbows close.",
                InspectionMuscle = "Lats", InspectionEquipment = "Cables",
                RecommendationCode = "Workout_Recommendation_EarnedFormat", RecommendationLoadKg = 99m },
            new(2, 3, "Press", "STRENGTH", false, []) { UsesWeight = true,
                RecommendationCode = "Workout_Recommendation_EarnedFormat", RecommendationLoadKg = 88m }
        ], []);
        var read = $"/api/v1/workouts/day-sessions/72/inspection/{plan:D}/{revision:D}";
        // The legacy endpoint cannot distinguish two occurrences sharing the same projected int.
        var retired = new MuscleCuties.UseCases.Features.Workout.ActiveSession.ActiveWorkoutSessionSnapshot(
            Guid.NewGuid(), "Retired workout", DateTime.UtcNow, null, 120, 0, null, null, false, false, [], PlannedWorkoutDayId: 72);
        using var host = new TestHost(request => request.RequestUri!.AbsolutePath switch
        {
            var path when path == read => JsonResponse(detail),
            "/api/v1/workouts/sessions/planned/72" => JsonResponse(retired),
            _ => new HttpResponseMessage(HttpStatusCode.NotFound)
        });
        var actions = new WorkoutSessionActionUseCase(new CloudWorkoutSessionActionStore(host.CreateApiClient(host.Cache)));
        var result = await RollingWorkoutInspection.ReadAsync(72, plan, revision, actions.InspectAsync);

        Assert.DoesNotContain("Workout_Inspection_InProgress", result);
        var call = Assert.Single(host.Calls);
        Assert.Equal(("GET", read, null, ""), (call.Method, call.Path, call.IdempotencyKey, call.Body));
        Assert.True(result.IndexOf("1. Row", StringComparison.Ordinal) < result.IndexOf("2. Press", StringComparison.Ordinal));
        Assert.Contains("2 × 8", result);
        Assert.Contains("60", result);
        Assert.Contains("Lats", result);
        Assert.Contains("Cables", result);
        Assert.Contains("Keep elbows close.", result);
        Assert.Contains("• " + MuscleCuties.UI.Services.Exercise.ExerciseCues.For(3, null)[0], result);
        Assert.Contains("Workout_Recommendation_Calibration", result);
        Assert.DoesNotContain("99", result);
        Assert.DoesNotContain("88", result);
        Assert.DoesNotContain("Earned", result);
    }

    [Fact]
    public async Task InspectionRejectsMismatchedDetail()
    {
        var wrong = new WorkoutSessionDetailDto(10, "Different workout", "", "", false, [], []);
        await Assert.ThrowsAsync<InvalidDataException>(() => RollingWorkoutInspection.ReadAsync(
            20, Guid.NewGuid(), Guid.NewGuid(), (_, _, _, _) => Task.FromResult(wrong)));
    }

    [Fact]
    public async Task InspectionOfStaleRevisionDoesNotFallBackToLegacyDayOrSession()
    {
        var plan = Guid.NewGuid();
        var stale = Guid.NewGuid();
        var read = $"/api/v1/workouts/day-sessions/20/inspection/{plan:D}/{stale:D}";
        using var host = new TestHost(request => request.RequestUri!.AbsolutePath == read
            ? new HttpResponseMessage(HttpStatusCode.NotFound)
            : throw new InvalidOperationException("Unexpected legacy request."));
        var actions = new WorkoutSessionActionUseCase(new CloudWorkoutSessionActionStore(host.CreateApiClient(host.Cache)));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            RollingWorkoutInspection.ReadAsync(20, plan, stale, actions.InspectAsync));
        var call = Assert.Single(host.Calls);
        Assert.Equal(("GET", read, null, ""), (call.Method, call.Path, call.IdempotencyKey, call.Body));
    }

    private static readonly DateOnly Today = new(2026, 6, 1);

    [Fact]
    public async Task SafeCacheHitOfflineReturnsSameIdsSetsTimerAndPendingWriteWithoutNetwork()
    {
        using var host = new TestHost();
        var account = Guid.NewGuid();
        var planId = Guid.NewGuid();
        var occurrenceId = Guid.NewGuid();
        var pendingWrite = Guid.NewGuid();
        var session = new RollingPlanSession(Guid.NewGuid(), occurrenceId, Guid.NewGuid(),
            new DateTimeOffset(2026, 6, 1, 10, 45, 0, TimeSpan.Zero), 2);
        var resolution = Ready(planId, occurrenceId, pendingWriteId: pendingWrite, activeSession: session);
        await host.Cache.ActivateAccountAsync(account);
        await host.Cache.SaveRollingPlanSnapshotAsync(account,
            Snapshot(account, resolution), host.Clock.GetUtcNow());

        var response = await host.Gateway().ResolveOrLoadCachedAsync(account, Request("offline"),
            Context(network: false, version: 1));

        Assert.Equal("Ready", response.Outcome);
        Assert.Equal(planId, response.PlanId);
        Assert.Equal(pendingWrite, response.PendingWriteId);
        Assert.Equal(session.SessionId, response.ActiveSession!.SessionId);
        Assert.Equal(session.TimerDeadlineUtc, response.ActiveSession.TimerDeadlineUtc);
        Assert.Equal(3, Assert.Single(response.Occurrences!).SetCount);
        Assert.False(response.SessionStarted);
        Assert.Empty(host.Calls);
    }

    [Fact]
    public async Task ExpiredEvidenceOfflineReturnsRetryableUnsolvedNotEmptySuccess()
    {
        using var host = new TestHost();
        var account = Guid.NewGuid();
        await host.Cache.ActivateAccountAsync(account);
        await host.Cache.SaveRollingPlanSnapshotAsync(account,
            Snapshot(account, Ready(Guid.NewGuid(), Guid.NewGuid())), host.Clock.GetUtcNow());

        var response = await host.Gateway().ResolveOrLoadCachedAsync(account, Request("offline"),
            Context(network: false, version: 1, evidence: "rolling-evidence-new"));

        Assert.Equal("Unsolved", response.Outcome);
        Assert.True(response.Retryable);
        Assert.Equal("Reload", response.NextAction);
        Assert.Contains(RollingPlanReason.StaleEvidenceVersion, response.ReasonCodes);
        Assert.Empty(response.Occurrences!);
        Assert.False(response.SessionStarted);
    }

    [Fact]
    public async Task StaleRestrictionsOfflineNeverFabricateClearance()
    {
        using var host = new TestHost();
        var account = Guid.NewGuid();
        await host.Cache.ActivateAccountAsync(account);
        await host.Cache.SaveRollingPlanSnapshotAsync(account,
            Snapshot(account, Ready(Guid.NewGuid(), Guid.NewGuid())), host.Clock.GetUtcNow());

        var response = await host.Gateway().ResolveOrLoadCachedAsync(account, Request("offline"),
            Context(network: false, version: 1, restrictionsValid: false));

        Assert.Equal("Unsolved", response.Outcome);
        Assert.Equal("ReviewSafety", response.NextAction);
        Assert.Contains(RollingPlanReason.SafetyReviewRequired, response.ReasonCodes);
        Assert.Empty(response.Occurrences!);
    }

    [Fact]
    public async Task AccountSwitchRejectsOldAccountCacheAndStartsNothing()
    {
        using var host = new TestHost();
        var accountA = Guid.NewGuid();
        var accountB = Guid.NewGuid();
        await host.Cache.ActivateAccountAsync(accountA);
        await host.Cache.SaveRollingPlanSnapshotAsync(accountA,
            Snapshot(accountA, Ready(Guid.NewGuid(), Guid.NewGuid(),
                pendingWriteId: Guid.NewGuid())), host.Clock.GetUtcNow());
        await host.Cache.ActivateAccountAsync(accountB);

        var oldAccount = await host.Gateway().ResolveOrLoadCachedAsync(accountA, Request("a"),
            Context(network: false, version: 1));
        var newAccount = await host.Gateway().ResolveOrLoadCachedAsync(accountB, Request("b"),
            Context(network: false, version: 1));

        Assert.Equal("Unsolved", oldAccount.Outcome);
        Assert.Equal("Unsolved", newAccount.Outcome);
        Assert.Null(oldAccount.PendingWriteId);
        Assert.Null(oldAccount.ActiveSession);
        Assert.Empty(host.Calls);
    }

    [Fact]
    public async Task NoNetworkWithoutCacheIsTypedUnsolvedNotServiceFailure()
    {
        using var host = new TestHost();
        var response = await host.Gateway().ResolveOrLoadCachedAsync(Guid.NewGuid(), Request("offline"),
            Context(network: false, version: 1));

        Assert.Equal("Unsolved", response.Outcome);
        Assert.True(response.Retryable);
        Assert.Equal(RollingPlanDiagnosticCode.SnapshotUnavailable, response.DiagnosticCode);
        Assert.Empty(host.Calls);
    }

    [Fact]
    public async Task NoEligibleContentSuccessIsUnsolvedAndNotSavedAsEmptySuccess()
    {
        using var host = new TestHost(response => JsonResponse(Ready(Guid.NewGuid(), null, isEmpty: true)));
        var account = Guid.NewGuid();
        await host.Cache.ActivateAccountAsync(account);

        var response = await host.Gateway().ResolveAsync(account, Request("open"));

        Assert.Equal("Unsolved", response.Outcome);
        Assert.Contains(RollingPlanReason.NoEligibleContent, response.ReasonCodes);
        Assert.True(response.Retryable);
        Assert.Null(await host.Cache.LoadRollingPlanSnapshotAsync(account));
    }

    [Fact]
    public async Task RestOfflineStaysRestAndServiceFailureStaysServiceUnavailable()
    {
        using var host = new TestHost(response => JsonResponse(Rest(Guid.NewGuid(), Guid.NewGuid())));
        var account = Guid.NewGuid();
        await host.Cache.ActivateAccountAsync(account);
        var online = await host.Gateway().ResolveOrLoadCachedAsync(account, Request("open"),
            Context(network: true, version: 1));
        var offline = await host.Gateway().ResolveOrLoadCachedAsync(account, Request("open"),
            Context(network: false, version: 1));
        Assert.Equal("Rest", online.Outcome);
        Assert.Equal("Rest", offline.Outcome);
        Assert.Equal("Rest", offline.NextAction);

        using var failing = new TestHost(_ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
        {
            Content = new StringContent("{}", Encoding.UTF8, "application/json")
        });
        await failing.Cache.ActivateAccountAsync(account);
        var failed = await failing.Gateway().ResolveAsync(account, Request("open"));
        Assert.Equal("ServiceUnavailable", failed.Outcome);
        Assert.True(failed.Retryable);
        Assert.Equal("Retry", failed.NextAction);
        Assert.NotEqual("Unsolved", failed.Outcome);
    }

    [Fact]
    public async Task PendingWriteIdentitySurvivesRelaunchAndReconnect()
    {
        using var host = new TestHost(_ => JsonResponse(Ready(Guid.NewGuid(), Guid.NewGuid(),
            pendingWriteId: Guid.NewGuid(), activeSession: new RollingPlanSession(Guid.NewGuid(),
                Guid.NewGuid(), Guid.NewGuid(), DateTimeOffset.UtcNow.AddMinutes(5), 1))));
        var account = Guid.NewGuid();
        await host.Cache.ActivateAccountAsync(account);
        var online = await host.Gateway().ResolveOrLoadCachedAsync(account, Request("open"),
            Context(network: true, version: 1));
        Assert.NotNull(online.PendingWriteId);
        var sessionId = online.ActiveSession!.SessionId;
        var deadline = online.ActiveSession.TimerDeadlineUtc;

        // A second cache instance with the same key store simulates a relaunch.
        using var relaunchedCache = new EncryptedLocalSnapshotCacheService(host.Directory, host.KeyStore,
            defaultStaleWindow: TimeSpan.FromHours(1));
        await relaunchedCache.ActivateAccountAsync(account);
        var relaunchedApi = host.CreateApiClient(relaunchedCache);
        var relaunched = new CloudRollingPlanStore(relaunchedApi, relaunchedCache, host.Clock);
        var offline = await relaunched.ResolveOrLoadCachedAsync(account, Request("open"),
            Context(network: false, version: 1));

        Assert.Equal(online.PendingWriteId, offline.PendingWriteId);
        Assert.Equal(sessionId, offline.ActiveSession!.SessionId);
        Assert.Equal(deadline, offline.ActiveSession.TimerDeadlineUtc);
        Assert.Equal(online.Occurrences!.Select(item => item.OccurrenceId),
            offline.Occurrences!.Select(item => item.OccurrenceId));
    }

    [Fact]
    public async Task OneOffUndoAndFuturePreferenceUseSeparateRoutesAndPayloads()
    {
        using var host = new TestHost(_ => JsonResponse(Ready(Guid.NewGuid(), Guid.NewGuid())));
        var account = Guid.NewGuid();
        await host.Cache.ActivateAccountAsync(account);
        var adjustmentId = Guid.NewGuid();
        var preference = new RollingFuturePreferenceDto([DayOfWeek.Tuesday, DayOfWeek.Friday], 2);

        await host.Gateway().ResolveOrLoadCachedAsync(account,
            Request("future", preference: preference), Context(network: true, version: 1));
        await host.Gateway().AdjustOccurrenceAsync(account,
            Request("undo", undoId: adjustmentId));

        Assert.Equal(2, host.Calls.Count);
        Assert.Equal("/api/v1/workouts/plan/resolve", host.Calls[0].Path);
        Assert.Equal("/api/v1/workouts/plan/occurrence-adjustments", host.Calls[1].Path);
        using var first = JsonDocument.Parse(host.Calls[0].Body);
        Assert.Equal(2, first.RootElement.GetProperty("futurePreference").GetProperty("sessionsPerWeek").GetInt32());
        Assert.True(!first.RootElement.TryGetProperty("undoAdjustmentId", out var firstUndo) ||
            firstUndo.ValueKind == JsonValueKind.Null);
        using var second = JsonDocument.Parse(host.Calls[1].Body);
        Assert.Equal(adjustmentId, second.RootElement.GetProperty("undoAdjustmentId").GetGuid());
        Assert.True(!second.RootElement.TryGetProperty("futurePreference", out var secondPreference) ||
            secondPreference.ValueKind == JsonValueKind.Null);
        Assert.All(host.Calls, call => Assert.False(string.IsNullOrWhiteSpace(call.IdempotencyKey)));
        Assert.All(host.Calls, call => Assert.DoesNotContain("/session", call.Path, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task OpenAndInspectNeverStartASessionOnWire()
    {
        using var host = new TestHost(_ => JsonResponse(Ready(Guid.NewGuid(), Guid.NewGuid())));
        var account = Guid.NewGuid();
        await host.Cache.ActivateAccountAsync(account);
        var response = await host.Gateway().ResolveOrLoadCachedAsync(account, Request("open"),
            Context(network: true, version: 1));
        var offline = await host.Gateway().ResolveOrLoadCachedAsync(account, Request("open"),
            Context(network: false, version: 1));
        Assert.False(response.SessionStarted);
        Assert.False(offline.SessionStarted);
        Assert.True(response.IsReadOnly);
        Assert.True(offline.IsReadOnly);
        Assert.Single(host.Calls);
    }

    [Fact]
    public async Task LegacyOneOffSwapWireTrapRefusesWithoutSendingAndKeepsTheGlobalSwap()
    {
        using var host = new TestHost(request => request.RequestUri!.AbsolutePath ==
            "/api/v1/workouts/day-exercises/swap"
            ? JsonResponse(new { saved = true })
            : JsonResponse(Ready(Guid.NewGuid(), Guid.NewGuid())));
        var store = new CloudWorkoutSessionActionStore(host.CreateApiClient(host.Cache));

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            store.SwapAsync(new SwapWorkoutExerciseRequest(11, 42, false), default));
        Assert.Empty(host.Calls);

        await store.SwapAsync(new SwapWorkoutExerciseRequest(11, 42, true), default);
        var call = Assert.Single(host.Calls);
        Assert.Equal("/api/v1/workouts/day-exercises/swap", call.Path);
        using var body = JsonDocument.Parse(call.Body);
        Assert.True(body.RootElement.GetProperty("savePreference").GetBoolean());
    }

    [Fact]
    public async Task ReadyWorkoutStateProjectsSameIdentityAndActionForBothRootsWithoutWrites()
    {
        var sharedResponse = LocalReady(Guid.NewGuid(), Guid.NewGuid());
        var occurrence = sharedResponse.Occurrences!.Single().OccurrenceId!.Value;
        var activeAdjustment = Guid.NewGuid();
        var read = OccurrenceRead(occurrence, activeAdjustment, 2);
        using var host = new TestHost(request => request.RequestUri!.AbsolutePath ==
            "/api/v1/workouts/plan/occurrence-prescriptions" ? JsonResponse(read) : JsonResponse(sharedResponse));
        var account = Guid.NewGuid();
        await host.Cache.ActivateAccountAsync(account);
        using var today = new ReadyWorkoutStateTracker(host.Gateway(), _ => Task.FromResult<Guid?>(account),
            () => Context(network: true, version: 1));
        using var workout = new ReadyWorkoutStateTracker(host.Gateway(), _ => Task.FromResult<Guid?>(account),
            () => Context(network: true, version: 1));

        var first = await today.LoadAsync();
        var second = await workout.LoadAsync();
        using var fresh = new ReadyWorkoutStateTracker(host.Gateway(), _ => Task.FromResult<Guid?>(account),
            () => Context(network: true, version: 1));
        var third = await fresh.LoadAsync();

        Assert.Equal(ReadyWorkoutKind.Verified, first.Kind);
        Assert.Equal(first.Kind, second.Kind);
        Assert.Equal(first.PrimaryAction, second.PrimaryAction);
        Assert.Equal(first.PlanId, second.PlanId);
        Assert.Equal(first.RevisionId, second.RevisionId);
        Assert.Equal(first.OccurrenceId, second.OccurrenceId);
        Assert.True(first.CanStart);
        Assert.True(first.IsReadOnly);
        Assert.Equal("StartSession", first.PrimaryAction);
        Assert.DoesNotContain("phase", first.StatusText, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("cycle", first.StatusText, StringComparison.OrdinalIgnoreCase);
        foreach (var state in new[] { first, second, third })
        {
            Assert.Equal("stamp-1", state.InspectedStamp);
            Assert.Equal(activeAdjustment, state.ActiveAdjustmentId);
            Assert.Equal(2, state.ActiveAdjustmentVersion);
        }
        Assert.Equal(6, host.Calls.Count);
        Assert.Equal(3, host.Calls.Count(call => call.Path == "/api/v1/workouts/plan/resolve"));
        Assert.Equal(3, host.Calls.Count(call => call.Path == "/api/v1/workouts/plan/occurrence-prescriptions"));
        Assert.All(host.Calls, call => Assert.DoesNotContain("/session", call.Path,
            StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task TrainSecondaryFailureDoesNotPreventCurrentReady()
    {
        var plan = Guid.NewGuid();
        var occurrence = Guid.NewGuid();
        var gateway = new ControlledRollingGateway(_ => Task.FromResult(LocalReady(plan, occurrence)));
        var details = new TrainOverview(_ => throw new HttpRequestException());
        using var train = Train(details, gateway);
        await train.LoadDataCommand.ExecuteAsync(null);
        Assert.Equal(1, gateway.Calls);
        Assert.Equal(occurrence, train.ReadyWorkout.OccurrenceId);
        Assert.Equal("Dashboard_Workout_StartWorkout", train.ReadyPrimaryActionText);
    }

    // The page being left marks Train stale before, during or after the load that the return has started.
    [Theory]
    [InlineData("before", "before")]
    [InlineData("before", "during")]
    [InlineData("during", "before")]
    [InlineData("during", "during")]
    [InlineData("after", "during")]
    [InlineData("during", "after")]
    public async Task Coming_back_to_Train_twice_never_clears_the_decision_on_screen(string first, string second)
    {
        var (plan, occurrence) = (Guid.NewGuid(), Guid.NewGuid());
        TaskCompletionSource? hold = null;
        var gateway = new ControlledRollingGateway(async _ =>
        {
            if (hold is { } wait) await wait.Task;
            return LocalReady(plan, occurrence);
        });
        using var train = Train(new TrainOverview(_ => Task.FromResult(Overview())), gateway);
        await train.LoadDataCommand.ExecuteAsync(null);
        (bool, bool, bool, string, string, string) Shown() => (train.ReadyWorkout.CanStart, train.CanRequestReplacement,
            train.CanMoveReadyWorkout, train.MoveRowDetail, train.ReplaceRowDetail, train.TrainHeroTitle);
        var known = Shown();
        Assert.True(known.Item1 && known.Item2);
        var kinds = new List<ReadyWorkoutKind>();
        train.PropertyChanged += (_, change) =>
        {
            if (change.PropertyName == nameof(train.ReadyWorkout)) kinds.Add(train.ReadyWorkout.Kind);
        };

        foreach (var order in new[] { first, second })
        {
            hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var calls = gateway.Calls;
            if (order != "after") train.Invalidate();
            var load = train.LoadDataCommand.ExecuteAsync(null);
            if (order != "after")
            {
                await WaitForAsync(() => gateway.Calls > calls);
                Assert.Equal(known, Shown());
                if (order == "during") train.Invalidate();
            }
            hold.SetResult();
            await load;
            if (order == "after") train.Invalidate();
            Assert.Equal(occurrence, train.ReadyWorkout.OccurrenceId);
            Assert.Equal(known, Shown());
            Assert.False(train.IsBusy);
        }
        Assert.DoesNotContain(ReadyWorkoutKind.Preparing, kinds);
    }

    [Fact]
    public async Task A_first_Train_load_marked_stale_on_the_way_still_ends_with_a_decision()
    {
        var hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var gateway = new ControlledRollingGateway(async _ => { await hold.Task; return LocalReady(Guid.NewGuid(), Guid.NewGuid()); });
        var details = new TrainOverview(_ => Task.FromResult(Overview()));
        using var train = Train(details, gateway);
        var load = train.LoadDataCommand.ExecuteAsync(null);
        await WaitForAsync(() => gateway.Calls == 1);
        train.Invalidate();
        hold.SetResult();
        await load;
        Assert.True(train.ReadyWorkout.CanStart);
        Assert.True(train.HasLoadedOverview);
        Assert.Equal(2, gateway.Calls);
    }

    [Fact]
    public async Task A_failed_read_on_return_keeps_the_plan_and_offers_another_try()
    {
        var plan = Guid.NewGuid();
        var gateway = new ControlledRollingGateway(call => call == 2 ? throw new HttpRequestException()
            : Task.FromResult(LocalReady(plan, Guid.NewGuid())));
        using var train = Train(new TrainOverview(_ => Task.FromResult(Overview())), gateway);
        await train.LoadDataCommand.ExecuteAsync(null);
        train.Invalidate();
        await train.LoadDataCommand.ExecuteAsync(null);
        Assert.Equal(ReadyWorkoutKind.ServiceFailure, train.ReadyWorkout.Kind);
        Assert.True(train.CanRequestReplacement);
        Assert.True(train.ReadyHasAction);
        await train.ReadyPrimaryCommand.ExecuteAsync(null);
        Assert.True(train.ReadyWorkout.CanStart);
    }

    [Fact]
    public async Task Start_during_a_refresh_waits_for_the_answer_and_does_not_start_a_blocked_workout()
    {
        var hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var ready = LocalReady(Guid.NewGuid(), Guid.NewGuid());
        var gateway = new ControlledRollingGateway(async call =>
        {
            if (call == 1) return ready;
            await hold.Task;
            return ready with { RequiresSafetyReview = true };
        });
        var starts = 0;
        var intent = new WorkoutStartIntent(_ => Task.FromResult<ActiveWorkoutSessionSnapshot?>(null),
            _ => { starts++; throw new InvalidOperationException("Must not start."); }, _ => Task.CompletedTask);
        using var train = Train(new TrainOverview(_ => Task.FromResult(Overview())), gateway, startIntent: intent);
        await train.LoadDataCommand.ExecuteAsync(null);
        train.Invalidate();
        var load = train.LoadDataCommand.ExecuteAsync(null);
        await WaitForAsync(() => gateway.Calls == 2);
        var start = train.ReadyPrimaryCommand.ExecuteAsync(null);
        Assert.False(start.IsCompleted);
        hold.SetResult();
        await Task.WhenAll(load, start);
        Assert.Equal(ReadyWorkoutKind.SafetyBlocked, train.ReadyWorkout.Kind);
        Assert.Equal(0, starts);
    }

    [Fact]
    public async Task TrainFailedCurrentAuthorityCannotLeavePreviousStartExposed()
    {
        var fail = false;
        var gateway = new ControlledRollingGateway(_ => Task.FromResult(LocalReady(Guid.NewGuid(), Guid.NewGuid())));
        var details = new TrainOverview(_ => Task.FromResult(Overview()));
        using var train = Train(details, gateway, context: () => fail ? throw new InvalidOperationException() : Context(true, 1));
        await train.LoadDataCommand.ExecuteAsync(null);
        Assert.Equal(ReadyWorkoutKind.Verified, train.ReadyWorkout.Kind);
        fail = true;
        await train.RefreshCommand.ExecuteAsync(null);
        Assert.Equal(ReadyWorkoutKind.ServiceFailure, train.ReadyWorkout.Kind);
        Assert.False(train.ReadyWorkout.CanStart);
        Assert.Equal("Dashboard_Shared_Retry", train.ReadyPrimaryActionText);
    }

    [Fact]
    public async Task TrainFailedWeekStillOpensTheExactBoundSessionOnceAndRetriesOnlyWeek()
    {
        var occurrence = Guid.NewGuid();
        var plan = Guid.NewGuid();
        var details = new TrainOverview(call => call == 1 ? throw new HttpRequestException() : Task.FromResult(Overview()));
        var gateway = new ControlledRollingGateway(_ => Task.FromResult(LocalReady(plan, occurrence)));
        var starts = new List<StartWorkoutSessionCommand>();
        var opens = new List<ReadySessionRoute>();
        var startIntent = new WorkoutStartIntent(_ => Task.FromResult<ActiveWorkoutSessionSnapshot?>(null), command =>
        {
            starts.Add(command);
            return Task.FromResult(new ActiveWorkoutSessionSnapshot(command.SessionId, "Session", DateTime.UtcNow,
                null, 0, 0, null, null, false, false, [], PlannedWorkoutDayId: command.PlannedWorkoutDayId)
                { OccurrenceId = command.ReadyBinding!.OccurrenceId });
        }, route => { opens.Add(route); return Task.CompletedTask; });
        using var train = Train(details, gateway, startIntent: startIntent);
        await train.LoadDataCommand.ExecuteAsync(null);
        Assert.True(train.HasOverviewError && train.HasTrainContent && train.ReadyHasAction);
        Assert.True(train.ShowWorkoutAgenda);
        Assert.False(train.IsLoadError || train.IsPageLoading || train.ShowLegacyFeaturedCard || train.ShowInProgressBanner);
        Assert.Empty(starts);
        await train.ReadyPrimaryCommand.ExecuteAsync(null);
        Assert.Equal(occurrence, Assert.Single(starts).ReadyBinding!.OccurrenceId);
        Assert.Equal(occurrence, Assert.Single(opens).OccurrenceId);
        await train.RetryOverviewCommand.ExecuteAsync(null);
        Assert.False(train.HasOverviewError);
        Assert.Equal(2, details.Calls);
        Assert.Equal(1, gateway.Calls);
        Assert.Equal(plan, train.RollingPlanId);
        Assert.Single(starts);
    }

    [Fact]
    public async Task TrainAuthorityRetryRecoversWithWeekStillUnavailableAndNeverOpensSession()
    {
        var plan = Guid.NewGuid();
        var details = new TrainOverview(_ => throw new HttpRequestException());
        var gateway = new ControlledRollingGateway(call => Task.FromResult(call == 1 ? RetryResponse() : LocalReady(plan, Guid.NewGuid())));
        using var train = Train(details, gateway);
        await train.LoadDataCommand.ExecuteAsync(null);
        Assert.True(train.HasOverviewError);
        Assert.Equal("Dashboard_Shared_Retry", train.ReadyPrimaryActionText);
        Assert.Equal(ReadyWorkoutKind.ServiceFailure, train.ReadyWorkout.Kind);
        await train.ReadyPrimaryCommand.ExecuteAsync(null);
        Assert.Equal(plan, train.RollingPlanId);
        Assert.Equal("Dashboard_Workout_StartWorkout", train.ReadyPrimaryActionText);
        Assert.True(train.HasOverviewError && train.ShowWorkoutAgenda);
        Assert.Equal(2, gateway.Calls);
        Assert.Equal(1, details.Calls);
    }

    [Fact]
    public async Task TrainObsoleteWeekFailureDoesNotReplaceNewerWeekOrAction()
    {
        var slow = new TaskCompletionSource<WorkoutOverviewResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
        var plan = Guid.NewGuid();
        var details = new TrainOverview(call => call switch { 1 => throw new HttpRequestException(), 2 => slow.Task, _ => Task.FromResult(Overview("Updated week")) });
        var gateway = new ControlledRollingGateway(_ => Task.FromResult(LocalReady(plan, Guid.NewGuid())));
        using var train = Train(details, gateway);
        await train.LoadDataCommand.ExecuteAsync(null);
        var oldRetry = train.RetryOverviewCommand.ExecuteAsync(null);
        await train.RefreshCommand.ExecuteAsync(null);
        var current = train.ReadyWorkout;
        slow.SetException(new HttpRequestException());
        await oldRetry;
        Assert.Equal("Updated week", train.ActivePlanName);
        Assert.Equal(plan, train.RollingPlanId);
        Assert.Same(current, train.ReadyWorkout);
        Assert.False(train.HasOverviewError);
        Assert.Equal("Dashboard_Workout_StartWorkout", train.ReadyPrimaryActionText);
        Assert.Equal((3, 2), (details.Calls, gateway.Calls));
    }

    [Fact]
    public async Task TrainBothSupersededSourcesCompletingAfterAccountSwitchCannotAlterNewOwner()
    {
        var oldDetails = new TaskCompletionSource<WorkoutOverviewResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
        var oldReady = new TaskCompletionSource<RollingPlanResolutionResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
        var account = Guid.NewGuid();
        var newPlan = Guid.NewGuid();
        var details = new TrainOverview(call => call switch { 1 => throw new HttpRequestException(), 2 => oldDetails.Task, _ => Task.FromResult(Overview("Second week")) });
        var gateway = new ControlledRollingGateway(call => call switch { 1 => Task.FromResult(RetryResponse()), 2 => oldReady.Task, _ => Task.FromResult(LocalReady(newPlan, Guid.NewGuid())) });
        using var train = Train(details, gateway, owner: _ => Task.FromResult<Guid?>(account));
        await train.LoadDataCommand.ExecuteAsync(null);
        var aDetails = train.RetryOverviewCommand.ExecuteAsync(null);
        var aAuthority = train.ReadyPrimaryCommand.ExecuteAsync(null);
        await WaitForAsync(() => gateway.Calls == 2);
        account = Guid.NewGuid();
        train.ResetForAccountChange();
        await train.LoadDataCommand.ExecuteAsync(null);
        var newIdentity = train.ReadyWorkout;
        oldDetails.SetException(new HttpRequestException());
        oldReady.SetResult(RetryResponse());
        await Task.WhenAll(aDetails, aAuthority);
        Assert.Same(newIdentity, train.ReadyWorkout);
        Assert.Equal((newPlan, "Second week"), (train.RollingPlanId, train.ActivePlanName));
        Assert.False(train.HasOverviewError || train.IsLoadError);
        Assert.Equal("Dashboard_Workout_StartWorkout", train.ReadyPrimaryActionText);
        Assert.Equal((3, 3), (details.Calls, gateway.Calls));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TrainOfflineHasNoStartAndReconnectRetriesOnlyAuthority(bool validCache)
    {
        var online = false;
        var details = new TrainOverview(_ => Task.FromResult(Overview()));
        var verified = LocalReady(Guid.NewGuid(), Guid.NewGuid());
        var gateway = new ControlledRollingGateway(_ => Task.FromResult(online || validCache ? verified :
            verified with { Outcome = RollingPlanResolutionOutcome.Unsolved, Retryable = true, ReasonCodes = [RollingPlanReason.StaleEvidenceVersion] }));
        using var train = Train(details, gateway, context: () => Context(online, 1));
        await train.LoadDataCommand.ExecuteAsync(null);
        Assert.True(train.ReadyWorkout.IsOffline);
        Assert.Contains(validCache ? "CachedOffline" : "UnverifiedOffline", train.ReadyStatusText);
        Assert.Equal("Dashboard_Shared_Retry", train.ReadyPrimaryActionText);
        online = true;
        await train.ReadyPrimaryCommand.ExecuteAsync(null);
        Assert.False(train.ReadyWorkout.IsOffline);
        Assert.Equal("Dashboard_Workout_StartWorkout", train.ReadyPrimaryActionText);
        Assert.Equal((1, 2), (details.Calls, gateway.Calls));
    }

    [Fact]
    public async Task TrainSafetyHoldOpensReviewNotRetryAndBothRootsExposeTheReasonInTheSingleStatus()
    {
        var active = LocalReady(Guid.NewGuid(), Guid.NewGuid()) with { RequiresSafetyReview = true };
        var gateway = new ControlledRollingGateway(_ => Task.FromResult(active));
        var details = new TrainOverview(_ => Task.FromResult(Overview()));
        var legacyStarts = 0;
        using var train = Train(details, gateway, legacyOpen: _ => { legacyStarts++; return Task.CompletedTask; });
        await train.LoadDataCommand.ExecuteAsync(null);
        Assert.Equal(ReadyWorkoutKind.SafetyBlocked, train.ReadyWorkout.Kind);
        Assert.False(train.ReadyWorkout.CanStart);
        Assert.Equal("Workout_Ready_ReviewSafetyAction", train.ReadyPrimaryActionText);
        Assert.Contains("SafetyReview", train.ReadyStatusText);
        using var dashboard = AdaptivePhaseContextTests.CreateDashboard(null!, null!);
        dashboard.ReadyWorkout = train.ReadyWorkout;
        Assert.Equal(train.ReadyStatusText, dashboard.ReadyStatusText);
        Assert.NotEqual(dashboard.ReadyStatusText, dashboard.ReadySessionTitle);
        Assert.NotEqual(train.ReadyStatusText, train.ReadySessionTitle);
        await train.OpenWorkoutCommand.ExecuteAsync(new WorkoutItem { WorkoutDayId = 17 });
        Assert.Equal(0, legacyStarts);
        Assert.Equal(ReadyWorkoutKind.SafetyBlocked, train.ReadyWorkout.Kind);
        await train.ReadyPrimaryCommand.ExecuteAsync(null);
        Assert.True(train.IsInjuryModalVisible);
        Assert.Equal((1, 1), (details.Calls, gateway.Calls));
    }

    [Fact]
    public async Task TrainUnexpectedAuthorizationCancellationBlocksAnEarlierVerifiedStart()
    {
        var account = Guid.NewGuid();
        var abort = false;
        var gateway = new ControlledRollingGateway(_ => Task.FromResult(LocalReady(Guid.NewGuid(), Guid.NewGuid())));
        var details = new TrainOverview(_ => Task.FromResult(Overview()));
        using var train = Train(details, gateway, owner: _ => abort ? throw new OperationCanceledException() : Task.FromResult<Guid?>(account));
        await train.LoadDataCommand.ExecuteAsync(null);
        Assert.True(train.ReadyWorkout.CanStart);
        abort = true;
        await train.RefreshCommand.ExecuteAsync(null);
        Assert.False(train.ReadyWorkout.CanStart);
        Assert.Equal("Dashboard_Shared_Retry", train.ReadyPrimaryActionText);
        Assert.Equal(1, gateway.Calls);
    }

    [Fact]
    public async Task TrainOpenTimingIntervalOnLockedSessionStillResumesTheExactSessionAfterRelaunch()
    {
        // The server reports a locked session's open timing interval as its pending write; a process
        // kill mid-rest always leaves one, so it must never trap the session behind Sync pending.
        var occurrence = Guid.NewGuid();
        var session = Guid.NewGuid();
        var interval = Guid.NewGuid();
        var locked = new RollingPlanSession(session, occurrence, interval);
        var response = LocalReady(Guid.NewGuid(), occurrence, activeSession: locked) with { PendingWriteId = interval };
        var gateway = new ControlledRollingGateway(_ => Task.FromResult(response));
        var details = new TrainOverview(_ => Task.FromResult(Overview()));
        var day = MuscleCuties.Core.Domain.Workout.WorkoutSessionActionRule.ToLegacyIdentifier(occurrence);
        var reads = new List<Guid>();
        var opens = new List<ReadySessionRoute>();
        var startIntent = new WorkoutStartIntent(id =>
        {
            reads.Add(id);
            return Task.FromResult<ActiveWorkoutSessionSnapshot?>(new ActiveWorkoutSessionSnapshot(session, "Session",
                DateTime.UtcNow, null, 0, 0, null, null, false, false, [], PlannedWorkoutDayId: day) { OccurrenceId = occurrence });
        }, _ => throw new InvalidOperationException("Resume must never POST Start."),
            route => { opens.Add(route); return Task.CompletedTask; });
        using var train = Train(details, gateway, startIntent: startIntent);
        await train.LoadDataCommand.ExecuteAsync(null);
        Assert.Equal(interval, train.ReadyWorkout.PendingWriteId);
        Assert.True(train.ReadyWorkout.CanResume);
        Assert.NotEqual("Workout_Ready_PendingSync", train.ReadyStatusText);
        Assert.Equal("Workout_Ready_InProgress", train.ReadyStatusText);
        Assert.Equal("Workout_Overview_ResumeWorkout", train.ReadyPrimaryActionText);
        await train.ReadyPrimaryCommand.ExecuteAsync(null);
        Assert.Equal(session, Assert.Single(reads));
        Assert.Equal(new ReadySessionRoute(day, session, occurrence), Assert.Single(opens));
        Assert.NotEqual(ReadyWorkoutKind.ServiceFailure, train.ReadyWorkout.Kind);
        Assert.Equal((1, 1), (details.Calls, gateway.Calls));
    }

    [Fact]
    public async Task TrainPendingWriteWithResumeBlocksAgendaTapsOnOtherDays()
    {
        var occurrence = Guid.NewGuid();
        var session = Guid.NewGuid();
        var locked = new RollingPlanSession(session, occurrence, Guid.NewGuid());
        var response = LocalReady(Guid.NewGuid(), occurrence, activeSession: locked) with { PendingWriteId = Guid.NewGuid() };
        var gateway = new ControlledRollingGateway(_ => Task.FromResult(response));
        var details = new TrainOverview(_ => Task.FromResult(Overview()));
        var day = MuscleCuties.Core.Domain.Workout.WorkoutSessionActionRule.ToLegacyIdentifier(occurrence);
        var legacyStarts = 0;
        var opens = new List<ReadySessionRoute>();
        var startIntent = new WorkoutStartIntent(_ => Task.FromResult<ActiveWorkoutSessionSnapshot?>(
                new ActiveWorkoutSessionSnapshot(session, "Session", DateTime.UtcNow, null, 0, 0, null, null, false, false, [],
                    PlannedWorkoutDayId: day) { OccurrenceId = occurrence }),
            _ => throw new InvalidOperationException("Resume must never POST Start."),
            route => { opens.Add(route); return Task.CompletedTask; });
        using var train = Train(details, gateway, startIntent: startIntent,
            legacyOpen: _ => { legacyStarts++; return Task.CompletedTask; });
        await train.LoadDataCommand.ExecuteAsync(null);
        Assert.True(train.ReadyWorkout.CanResume);
        Assert.NotEqual(day + 1, train.ReadyWorkout.BoundDayId);
        await train.OpenWorkoutCommand.ExecuteAsync(new WorkoutItem { WorkoutDayId = day + 1 });
        Assert.Equal(0, legacyStarts);
        Assert.Empty(opens);
        await train.OpenWorkoutCommand.ExecuteAsync(new WorkoutItem { WorkoutDayId = day });
        Assert.Equal(0, legacyStarts);
        Assert.Equal(new ReadySessionRoute(day, session, occurrence), Assert.Single(opens));
    }

    [Fact]
    public async Task TrainPendingWriteWithoutLockedSessionOffersSyncAndNoStart()
    {
        var occurrence = Guid.NewGuid();
        var response = LocalReady(Guid.NewGuid(), occurrence) with { PendingWriteId = Guid.NewGuid() };
        var gateway = new ControlledRollingGateway(_ => Task.FromResult(response));
        var details = new TrainOverview(_ => Task.FromResult(Overview()));
        using var train = Train(details, gateway);
        await train.LoadDataCommand.ExecuteAsync(null);
        Assert.Equal("Workout_Ready_PendingSync", train.ReadyStatusText);
        Assert.Equal("Dashboard_Shared_Retry", train.ReadyPrimaryActionText);
        await train.ReadyPrimaryCommand.ExecuteAsync(null);
        Assert.Equal((1, 2), (details.Calls, gateway.Calls));
    }

    /// <summary>After a confirmed Finish the server still marks the occurrence started (completion implies started)
    /// but reports no active session, so there is no exact session to resume.</summary>
    private static RollingPlanResolutionResponse CompletedToday(Guid occurrence) =>
        LocalReady(Guid.NewGuid(), occurrence) with
        {
            Occurrences =
            [
                new RollingPlanOccurrenceDto(occurrence, null, DateOnly.FromDateTime(DateTime.Today), null, null,
                    "Strength", false, true, false, true, false, "Started", 3, "Keep", RollingPlanReason.PlanCurrent)
            ]
        };

    private static WorkoutStartIntent CountingIntent(List<Guid> reads, List<ReadySessionRoute> opens) =>
        new(id => { reads.Add(id); return Task.FromResult<ActiveWorkoutSessionSnapshot?>(null); },
            _ => throw new InvalidOperationException("A completed workout must never POST Start."),
            route => { opens.Add(route); return Task.CompletedTask; });

    [Fact]
    public async Task TrainCompletedOccurrenceShowsCompletedWithNoResumeOrStart()
    {
        var gateway = new ControlledRollingGateway(_ => Task.FromResult(CompletedToday(Guid.NewGuid())));
        var details = new TrainOverview(_ => Task.FromResult(Overview()));
        var reads = new List<Guid>();
        var opens = new List<ReadySessionRoute>();
        var legacyOpens = 0;
        using var train = Train(details, gateway, startIntent: CountingIntent(reads, opens),
            legacyOpen: _ => { legacyOpens++; return Task.CompletedTask; });
        await train.LoadDataCommand.ExecuteAsync(null);
        Assert.Equal(ReadyWorkoutKind.Completed, train.ReadyWorkout.Kind);
        Assert.Equal("Workout_Ready_Completed", train.ReadyWorkout.StatusKey);
        Assert.False(train.ReadyWorkout.CanResume || train.ReadyWorkout.CanStart);
        Assert.Equal("Workout_Featured_ViewHistory", train.ReadyPrimaryActionText);
        await train.ReadyPrimaryCommand.ExecuteAsync(null);
        Assert.Equal(ReadyWorkoutKind.Completed, train.ReadyWorkout.Kind);
        Assert.Empty(reads);
        Assert.Empty(opens);
        Assert.Equal(0, legacyOpens);
        Assert.Equal((1, 1), (details.Calls, gateway.Calls));
    }

    [Fact]
    public async Task TodayCompletedOccurrenceShowsCompletedWithNoResumeOrStart()
    {
        var occurrence = Guid.NewGuid();
        var account = Guid.NewGuid();
        var gateway = new ControlledRollingGateway(_ => Task.FromResult(CompletedToday(occurrence)));
        using var tracker = new ReadyWorkoutStateTracker(gateway, _ => Task.FromResult<Guid?>(account), () => Context(true, 1));
        var reads = new List<Guid>();
        var opens = new List<ReadySessionRoute>();
        var (workoutOpens, sessionOpens) = (0, 0);
        var day = MuscleCuties.Core.Domain.Workout.WorkoutSessionActionRule.ToLegacyIdentifier(occurrence);
        using var today = new MuscleCuties.UI.ViewModels.Dashboard.DashboardViewModel(
            new FixedDashboard(AdaptivePhaseContextTests.DashboardSummary("Luteal") with { WorkoutDayId = day }),
            new AdaptivePhaseContextTests.NoopInjuryUseCase(), new AdaptivePhaseContextTests.NoopDailyCheckInUseCase(),
            new CyclePhaseProjectionUseCase(), new AdaptivePhaseContextTests.NoopProfileUnitsUseCase(),
            () => Task.CompletedTask, () => { workoutOpens++; return Task.CompletedTask; },
            _ => { sessionOpens++; return Task.CompletedTask; }, () => Task.CompletedTask, () => { },
            rollingGateway: gateway, rollingAccountIdProvider: _ => Task.FromResult<Guid?>(account),
            rollingContextProvider: () => Context(true, 1), readyWorkoutTracker: tracker,
            startIntent: CountingIntent(reads, opens));
        await today.LoadDataCommand.ExecuteAsync(null);
        Assert.Equal(ReadyWorkoutKind.Completed, today.ReadyWorkout.Kind);
        Assert.Equal("Workout_Ready_Completed", today.ReadyWorkout.StatusKey);
        Assert.False(today.ReadyWorkout.CanResume || today.ReadyWorkout.CanStart);
        Assert.Equal("Workout_Featured_ViewHistory", today.ReadyPrimaryActionText);
        await today.ReadyPrimaryCommand.ExecuteAsync(null);
        Assert.NotEqual(ReadyWorkoutKind.ServiceFailure, today.ReadyWorkout.Kind);
        Assert.Equal(1, workoutOpens);
        Assert.Equal(0, sessionOpens);
        Assert.Empty(reads);
        Assert.Empty(opens);
        Assert.Equal(1, gateway.Calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TodayShowsTheFailureOrHoldReasonOnce(bool hold)
    {
        var account = Guid.NewGuid();
        var gateway = new ControlledRollingGateway(_ => Task.FromResult(hold
            ? LocalReady(Guid.NewGuid(), Guid.NewGuid()) with { RequiresSafetyReview = true }
            : RetryResponse()));
        Func<RollingPlanGatewayContext> context = () => Context(true, 1);
        using var tracker = new ReadyWorkoutStateTracker(gateway, _ => Task.FromResult<Guid?>(account), context);
        using var today = new MuscleCuties.UI.ViewModels.Dashboard.DashboardViewModel(
            new FixedDashboard(AdaptivePhaseContextTests.DashboardSummary("Luteal")),
            new AdaptivePhaseContextTests.NoopInjuryUseCase(), new AdaptivePhaseContextTests.NoopDailyCheckInUseCase(),
            new CyclePhaseProjectionUseCase(), new AdaptivePhaseContextTests.NoopProfileUnitsUseCase(),
            () => Task.CompletedTask, () => Task.CompletedTask, _ => Task.CompletedTask,
            () => Task.CompletedTask, () => { },
            rollingGateway: gateway, rollingAccountIdProvider: _ => Task.FromResult<Guid?>(account),
            rollingContextProvider: context, readyWorkoutTracker: tracker);
        await today.LoadDataCommand.ExecuteAsync(null);
        Assert.Equal(hold ? ReadyWorkoutKind.SafetyBlocked : ReadyWorkoutKind.ServiceFailure, today.ReadyWorkout.Kind);
        Assert.True(today.HasReadyWorkout);
        var visibleReasons = new[] { today.ShowWorkoutSubtitle ? today.WorkoutSubtitle : null, today.ReadyStatusText }
            .Count(text => text == today.ReadyStatusText);
        Assert.Equal(1, visibleReasons);
    }

    [Fact]
    public async Task StaleBasisConflictAfterFinishReloadsOnceInsteadOfShowingReview()
    {
        // A confirmed Finish can bump the server evidence (completion credit -> experience version).
        // The next read-only resolve still carries the pre-Finish basis and gets 409 "Reload".
        var plan = Guid.NewGuid();
        var occurrence = Guid.NewGuid();
        var evidence = "rolling-evidence-0-0-1";
        TestHost? hostRef = null;
        using var host = new TestHost(request =>
        {
            if (request.RequestUri!.AbsolutePath == "/api/v1/workouts/plan/occurrence-prescriptions")
                return JsonResponse(OccurrenceRead(occurrence));
            using var sent = JsonDocument.Parse(hostRef!.Calls
                .Last(call => call.Path == "/api/v1/workouts/plan/resolve").Body);
            string? sentEvidence = null;
            int? sentVersion = null;
            foreach (var property in sent.RootElement.EnumerateObject())
            {
                if (property.NameEquals("evidenceFingerprint") && property.Value.ValueKind == JsonValueKind.String)
                    sentEvidence = property.Value.GetString();
                if (property.NameEquals("activePlanVersion") && property.Value.ValueKind == JsonValueKind.Number)
                    sentVersion = property.Value.GetInt32();
            }
            var current = LocalReady(plan, occurrence) with { EvidenceFingerprint = evidence, PlanVersion = 1 };
            if (!string.IsNullOrWhiteSpace(sentEvidence) && sentEvidence != evidence || sentVersion is not (null or 1))
            {
                var stale = current with
                {
                    Outcome = RollingPlanResolutionOutcome.Unsolved, NextAction = "Reload",
                    ReasonCodes = [RollingPlanReason.StaleEvidenceVersion], Retryable = true,
                    DiagnosticCode = RollingPlanDiagnosticCode.StaleEvidenceVersion, Occurrences = []
                };
                return new HttpResponseMessage(HttpStatusCode.Conflict)
                {
                    Content = new StringContent(JsonSerializer.Serialize(stale, JsonSerializerOptions.Web),
                        Encoding.UTF8, "application/json")
                };
            }
            return JsonResponse(current);
        });
        hostRef = host;
        var account = Guid.NewGuid();
        await host.Cache.ActivateAccountAsync(account);
        using var tracker = new ReadyWorkoutStateTracker(host.Gateway(), _ => Task.FromResult<Guid?>(account));

        var before = await tracker.LoadAsync();
        Assert.Equal(ReadyWorkoutKind.Verified, before.Kind);
        Assert.Equal("rolling-evidence-0-0-1", tracker.EvidenceFingerprint);
        Assert.Equal("stamp-1", before.InspectedStamp);

        evidence = "rolling-evidence-0-1-1";
        var after = await tracker.LoadAsync();

        Assert.Equal(ReadyWorkoutKind.Verified, after.Kind);
        Assert.NotEqual("Workout_Rolling_Outcome_Unsolved", after.StatusKey);
        Assert.Equal("rolling-evidence-0-1-1", tracker.EvidenceFingerprint);
        var resolves = host.Calls.Where(call => call.Path == "/api/v1/workouts/plan/resolve").ToList();
        Assert.Equal(3, resolves.Count);
        Assert.Contains("rolling-evidence-0-0-1", resolves[1].Body);
        Assert.DoesNotContain("rolling-evidence-0-0-1", resolves[2].Body);
        Assert.NotEqual(resolves[1].IdempotencyKey, resolves[2].IdempotencyKey);

        var again = await tracker.LoadAsync();
        Assert.Equal(ReadyWorkoutKind.Verified, again.Kind);
        resolves = host.Calls.Where(call => call.Path == "/api/v1/workouts/plan/resolve").ToList();
        Assert.Equal(4, resolves.Count);
        Assert.Contains("rolling-evidence-0-1-1", resolves[3].Body);
        Assert.All(host.Calls, call => Assert.Contains(call.Path, new[]
        {
            "/api/v1/workouts/plan/resolve", "/api/v1/workouts/plan/occurrence-prescriptions"
        }));
    }

    private sealed class FixedDashboard(
        MuscleCuties.UseCases.Features.Dashboard.Overview.Contracts.DashboardOverviewResponse summary)
        : MuscleCuties.UseCases.Features.Dashboard.Overview.Contracts.IDashboardOverviewUseCase
    {
        public Task<MuscleCuties.UseCases.Features.Dashboard.Overview.Contracts.DashboardOverviewResponse> LoadAsync(
            MuscleCuties.UseCases.Features.Dashboard.Overview.Contracts.DashboardOverviewRequest request,
            CancellationToken ct = default) => Task.FromResult(summary);
        public Task<MuscleCuties.UseCases.Features.Dashboard.Overview.Contracts.DashboardCalendarResponse> LoadCalendarAsync(
            MuscleCuties.UseCases.Features.Dashboard.Overview.Contracts.DashboardCalendarRequest request,
            CancellationToken ct = default) => throw new NotSupportedException();
    }

    [Fact]
    public async Task TrainCachedRestIsLabeledOfflineAndHasNoStart()
    {
        var rest = LocalReady(Guid.NewGuid(), Guid.NewGuid()) with { Outcome = RollingPlanResolutionOutcome.Rest };
        var details = new TrainOverview(_ => Task.FromResult(Overview()));
        var gateway = new ControlledRollingGateway(_ => Task.FromResult(rest));
        using var train = Train(details, gateway, context: () => Context(false, 1));
        await train.LoadDataCommand.ExecuteAsync(null);
        Assert.Equal(ReadyWorkoutKind.Rest, train.ReadyWorkout.Kind);
        Assert.Contains("OfflineStatus", train.ReadyStatusText);
        Assert.Contains("Ready_Rest", train.ReadyStatusText);
        Assert.False(train.ReadyHasAction);
        await train.ReadyPrimaryCommand.ExecuteAsync(null);
        Assert.Equal((1, 1), (details.Calls, gateway.Calls));
    }

    [Fact]
    public async Task TrainMissingStartBindingShowsRetryNotAStartThatCannotOpen()
    {
        var plan = LocalReady(Guid.NewGuid(), Guid.NewGuid()) with { RevisionId = null };
        var gateway = new ControlledRollingGateway(_ => Task.FromResult(plan));
        using var train = Train(new TrainOverview(_ => Task.FromResult(Overview())), gateway);
        await train.LoadDataCommand.ExecuteAsync(null);
        Assert.Equal(ReadyWorkoutKind.ServiceFailure, train.ReadyWorkout.Kind);
        Assert.Equal("Dashboard_Shared_Retry", train.ReadyPrimaryActionText);
        Assert.False(train.ReadyWorkout.CanStart || train.ReadyWorkout.CanResume);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReadyLateFailedOwnerLookupDoesNotOverwriteNewAccount(bool throws)
    {
        var lookup = new TaskCompletionSource<Guid?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var lookups = 0;
        var newAccount = Guid.NewGuid();
        var newPlan = Guid.NewGuid();
        var gateway = new ControlledRollingGateway(_ => Task.FromResult(LocalReady(newPlan, Guid.NewGuid())));
        using var tracker = new ReadyWorkoutStateTracker(gateway,
            _ => ++lookups == 1 ? lookup.Task : Task.FromResult<Guid?>(newAccount), () => Context(true, 1));
        var old = tracker.LoadAsync();
        tracker.ResetForAccountChange();
        var current = await tracker.LoadAsync();
        if (throws) lookup.SetException(new HttpRequestException());
        else lookup.SetResult(null);
        await old;
        Assert.Same(current, tracker.State);
        Assert.Equal(newPlan, tracker.State.PlanId);
        Assert.Equal(1, gateway.Calls);
    }

    [Fact]
    public async Task FuturePreferenceConflictTakesTheRefreshedBasisAndTheNextTapSendsIt()
    {
        var planId = Guid.NewGuid();
        var adjusted = 0;
        var gateway = new ControlledRollingGateway(call => Task.FromResult(call == 1
            ? Ready(planId, Guid.NewGuid()) with
            {
                Outcome = "Unsolved",
                ReasonCodes = [RollingPlanReason.StaleEvidenceVersion],
                DiagnosticCode = RollingPlanDiagnosticCode.StalePlanVersion,
                PlanVersion = 7,
                EvidenceFingerprint = "fresh-evidence"
            }
            : Ready(planId, Guid.NewGuid()) with { PlanVersion = 8, EvidenceFingerprint = "fresh-evidence" }));
        using var viewModel = Train(new TrainOverview(_ => Task.FromResult(Overview())), gateway);
        viewModel.PlanAdjusted = () => adjusted++;
        var preference = new RollingFuturePreferenceDto([DayOfWeek.Monday, DayOfWeek.Thursday]);

        var first = await viewModel.SaveFuturePreferenceChangeAsync(preference);

        Assert.Equal(RollingPlanChangeStatus.Conflict, first!.Status);
        Assert.Equal("Workout_Plan_Conflict", first.MessageKey);
        Assert.Equal(1, gateway.Calls);
        Assert.Equal(0, adjusted);
        Assert.Equal(7, viewModel.CurrentPlanBasis().PlanVersion);
        Assert.Equal("fresh-evidence", viewModel.CurrentPlanBasis().EvidenceFingerprint);

        var second = await viewModel.SaveFuturePreferenceChangeAsync(preference);

        Assert.Equal(2, gateway.Calls);
        Assert.Equal(7, gateway.Requests[1].ActivePlanVersion);
        Assert.Equal("fresh-evidence", gateway.Requests[1].EvidenceFingerprint);
        Assert.Equal(RollingPlanChangeStatus.Saved, second!.Status);
        Assert.Equal(1, adjusted);
    }

    [Theory]
    [InlineData(1, RollingPlanChangeStatus.Saved)]
    [InlineData(2, RollingPlanChangeStatus.Conflict)]
    public async Task OwnPreferenceWriteStalingTheEvidenceRetriesExactlyOnce(int staleAnswers,
        RollingPlanChangeStatus expected)
    {
        var planId = Guid.NewGuid();
        var gateway = new ControlledRollingGateway(call => Task.FromResult(call <= staleAnswers
            ? Ready(planId, Guid.NewGuid()) with
            {
                Outcome = "Unsolved",
                ReasonCodes = [RollingPlanReason.StaleEvidenceVersion],
                DiagnosticCode = RollingPlanDiagnosticCode.StaleEvidenceVersion,
                PlanVersion = 7,
                EvidenceFingerprint = $"evidence-{call}",
                Occurrences = []
            }
            : Ready(planId, Guid.NewGuid()) with { PlanVersion = 8 }));
        using var viewModel = Train(new TrainOverview(_ => Task.FromResult(Overview())), gateway);
        var preference = new RollingFuturePreferenceDto([DayOfWeek.Tuesday, DayOfWeek.Thursday, DayOfWeek.Saturday]);

        var result = await viewModel.SaveFuturePreferenceChangeAsync(preference);

        Assert.Equal(expected, result!.Status);
        Assert.Equal(2, gateway.Calls);
        Assert.Equal("evidence-1", gateway.Requests[1].EvidenceFingerprint);
        Assert.Equal(7, gateway.Requests[1].ActivePlanVersion);
        Assert.Equal(preference, gateway.Requests[1].FuturePreference);
        Assert.NotEqual(gateway.Requests[0].IdempotencyKey, gateway.Requests[1].IdempotencyKey);
    }

    [Theory]
    [InlineData(RollingPlanDiagnosticCode.StaleCatalogVersion, RollingPlanReason.StaleCatalogVersion)]
    [InlineData(RollingPlanDiagnosticCode.StaleTimeZone, RollingPlanReason.TimeZoneRequired)]
    public async Task OtherStaleAnswersAreNotRetried(string diagnostic, string reason)
    {
        var gateway = new ControlledRollingGateway(_ => Task.FromResult(Ready(Guid.NewGuid(), Guid.NewGuid()) with
        {
            Outcome = "Unsolved",
            ReasonCodes = [reason],
            DiagnosticCode = diagnostic
        }));
        using var viewModel = Train(new TrainOverview(_ => Task.FromResult(Overview())), gateway);

        var result = await viewModel.SaveFuturePreferenceChangeAsync(
            new RollingFuturePreferenceDto([DayOfWeek.Tuesday, DayOfWeek.Thursday]));

        Assert.NotEqual(RollingPlanChangeStatus.Saved, result!.Status);
        Assert.Equal(1, gateway.Calls);
    }

    [Fact]
    public async Task PreferenceSaveReadsTheBasisFromTheServersConflictAnswerAndSavesInOneTap()
    {
        var plan = Guid.NewGuid();
        var occurrence = Guid.NewGuid();
        TestHost? hostRef = null;
        using var host = new TestHost(request =>
        {
            if (request.RequestUri!.AbsolutePath != "/api/v1/workouts/plan/resolve")
                return JsonResponse(OccurrenceRead(occurrence));
            var sent = hostRef!.Calls.Last(call => call.Path == "/api/v1/workouts/plan/resolve").Body;
            var current = LocalReady(plan, occurrence) with { EvidenceFingerprint = "after-put", PlanVersion = 1 };
            if (!sent.Contains("futurePreference", StringComparison.Ordinal))
                return JsonResponse(current with { EvidenceFingerprint = "before-put" });
            if (sent.Contains("after-put", StringComparison.Ordinal)) return JsonResponse(current);
            return new HttpResponseMessage(HttpStatusCode.Conflict)
            {
                Content = new StringContent(JsonSerializer.Serialize(current with
                {
                    Outcome = RollingPlanResolutionOutcome.Unsolved, NextAction = "Reload", Retryable = true,
                    ReasonCodes = [RollingPlanReason.StaleEvidenceVersion], Occurrences = [],
                    DiagnosticCode = RollingPlanDiagnosticCode.StaleEvidenceVersion
                }, JsonSerializerOptions.Web), Encoding.UTF8, "application/json")
            };
        });
        hostRef = host;
        var account = Guid.NewGuid();
        await host.Cache.ActivateAccountAsync(account);
        using var viewModel = Train(new TrainOverview(_ => Task.FromResult(Overview())), host.Gateway(),
            owner: _ => Task.FromResult<Guid?>(account));
        await viewModel.LoadDataCommand.ExecuteAsync(null);

        var result = await viewModel.SaveFuturePreferenceChangeAsync(
            new RollingFuturePreferenceDto([DayOfWeek.Tuesday, DayOfWeek.Thursday, DayOfWeek.Saturday]));

        Assert.Equal(RollingPlanChangeStatus.Saved, result!.Status);
    }

    private static WorkoutViewModel Train(TrainOverview details, IRollingPlanGateway gateway,
        Func<RollingPlanGatewayContext>? context = null, Func<CancellationToken, Task<Guid?>>? owner = null,
        WorkoutStartIntent? startIntent = null, Func<int, Task>? legacyOpen = null)
    {
        var account = Guid.NewGuid();
        return new WorkoutViewModel(details, new AdaptivePhaseContextTests.NoopInjuryUseCase(), openWorkoutSessionAsync: legacyOpen, rollingGateway: gateway,
            rollingAccountIdProvider: owner ?? (_ => Task.FromResult<Guid?>(account)),
            rollingContextProvider: context ?? (() => Context(true, 1)), startIntent: startIntent);
    }

    private static WorkoutOverviewResponse Overview(string title = "Week") => new(title, "", [], [], []);

    private sealed class TrainOverview(Func<int, Task<WorkoutOverviewResponse>> load) : IWorkoutOverviewUseCase
    {
        public int Calls { get; private set; }
        public Task<WorkoutOverviewResponse> LoadAsync(WorkoutOverviewRequest request, CancellationToken cancellationToken = default)
            => load(++Calls);
        public Task RescheduleAsync(RescheduleWorkoutDayRequest request, CancellationToken cancellationToken = default)
            => throw new InvalidOperationException("Read-only check");
        public Task SetSessionOptionalAsync(SetWorkoutSessionOptionalRequest request, CancellationToken cancellationToken = default)
            => throw new InvalidOperationException("Read-only check");
    }

    [Fact]
    public async Task ReadyWorkoutTrackerCoalescesDuplicateOpensAndRetriesAfterFailure()
    {
        var account = Guid.NewGuid();
        var planOne = Guid.NewGuid();
        var planTwo = Guid.NewGuid();
        var duplicateGate = new TaskCompletionSource<RollingPlanResolutionResponse>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var gateway = new ControlledRollingGateway(call => call switch
        {
            1 => duplicateGate.Task,
            2 => Task.FromResult(RetryResponse()),
            _ => Task.FromResult(LocalReady(planTwo, Guid.NewGuid()))
        });
        using var tracker = new ReadyWorkoutStateTracker(gateway, _ => Task.FromResult<Guid?>(account),
            () => Context(network: true, version: 1));

        var firstOpen = tracker.LoadAsync();
        var secondOpen = tracker.LoadAsync();
        await WaitForAsync(() => gateway.Calls == 1);
        duplicateGate.SetResult(LocalReady(planOne, Guid.NewGuid()));
        var states = await Task.WhenAll(firstOpen, secondOpen);

        Assert.Equal(1, gateway.Calls);
        Assert.Same(states[0], states[1]);
        Assert.Equal(planOne, tracker.State.PlanId);

        var failed = await tracker.RetryAsync();
        Assert.Equal(ReadyWorkoutKind.ServiceFailure, failed.Kind);
        Assert.Equal("Retry", failed.PrimaryAction);
        Assert.True(failed.Retryable);
        Assert.False(failed.CanStart);
        Assert.Equal(planOne, failed.PlanId);
        Assert.Equal(2, gateway.Calls);

        var recovered = await tracker.RetryAsync();
        Assert.Equal(ReadyWorkoutKind.Verified, recovered.Kind);
        Assert.Equal(planTwo, recovered.PlanId);
        Assert.True(recovered.CanStart);
        Assert.Equal(3, gateway.Calls);
        Assert.All(gateway.Requests, request => Assert.False(string.IsNullOrWhiteSpace(request.IdempotencyKey)));
        Assert.Equal(3, gateway.Requests.Select(request => request.IdempotencyKey).Distinct().Count());
    }

    [Fact]
    public async Task ReadyWorkoutTrackerDiscardsStaleAccountResponseArrivingLast()
    {
        var accountA = Guid.NewGuid();
        var accountB = Guid.NewGuid();
        var currentAccount = accountA;
        var planA = Guid.NewGuid();
        var planB = Guid.NewGuid();
        var firstGate = new TaskCompletionSource<RollingPlanResolutionResponse>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var gateway = new ControlledRollingGateway(call => call == 1
            ? firstGate.Task
            : Task.FromResult(LocalReady(planB, Guid.NewGuid())));
        using var tracker = new ReadyWorkoutStateTracker(gateway,
            _ => Task.FromResult<Guid?>(currentAccount), () => Context(network: true, version: 1));

        var staleOpen = tracker.LoadAsync();
        await WaitForAsync(() => gateway.Calls == 1);
        currentAccount = accountB;
        tracker.ResetForAccountChange();
        Assert.Equal(ReadyWorkoutKind.Preparing, tracker.State.Kind);
        var current = await tracker.LoadAsync();
        Assert.Equal(planB, current.PlanId);

        firstGate.SetResult(LocalReady(planA, Guid.NewGuid()));
        await staleOpen;

        Assert.Equal(planB, tracker.State.PlanId);
        Assert.Equal(2, gateway.Calls);
    }

    [Fact]
    public async Task ReadyWorkoutStateKeepsSafetyFirstAndActiveSessionBeforePendingContent()
    {
        using var host = new TestHost(_ => JsonResponse(Ready(Guid.NewGuid(), Guid.NewGuid())));
        var account = Guid.NewGuid();
        await host.Cache.ActivateAccountAsync(account);
        var planId = Guid.NewGuid();
        var occurrenceId = Guid.NewGuid();
        var active = new RollingPlanSession(Guid.NewGuid(), occurrenceId, Guid.NewGuid(),
            new DateTimeOffset(2026, 6, 1, 10, 45, 0, TimeSpan.Zero), 2);
        var withSession = LocalReady(planId, occurrenceId, activeSession: active);
        var context = Context(network: true, version: 1);
        var localDate = DateOnly.FromDateTime(DateTime.Today);
        var zone = TimeZoneInfo.Local.Id;

        var returning = ReadyWorkoutState.FromResolution(withSession, context, true, localDate, zone);
        Assert.Equal(ReadyWorkoutKind.Returning, returning.Kind);
        Assert.True(returning.CanResume);
        Assert.False(returning.CanStart);
        Assert.Equal("ResumeSession", returning.PrimaryAction);
        Assert.Equal(active.SessionId, returning.ActiveSessionId);
        Assert.Equal(active.TimerDeadlineUtc, returning.TimerDeadlineUtc);

        var unsafeResponse = withSession with { RequiresSafetyReview = true, NextAction = "ReviewSafety" };
        var blocked = ReadyWorkoutState.FromResolution(unsafeResponse, context, true, localDate, zone);
        Assert.Equal(ReadyWorkoutKind.SafetyBlocked, blocked.Kind);
        Assert.False(blocked.CanStart);
        Assert.False(blocked.CanResume);
        Assert.Equal("ReviewSafety", blocked.PrimaryAction);
        Assert.Equal("Workout_Session_StartSafetyReview", blocked.StatusKey);

        var emptyReady = LocalReady(planId, null, isEmpty: true);
        var empty = ReadyWorkoutState.FromResolution(emptyReady, context, true, localDate, zone);
        Assert.Equal(ReadyWorkoutKind.NoFit, empty.Kind);
        Assert.NotEqual(ReadyWorkoutKind.Rest, empty.Kind);
        Assert.False(empty.CanStart);

        var stale = await SafeCacheAfterEvidenceChange(host, account);
        Assert.Equal(ReadyWorkoutKind.UnverifiedOffline, stale.Kind);
        Assert.False(stale.CanStart);
        Assert.True(stale.IsOffline);
        Assert.True(stale.Retryable);
        Assert.Equal("Retry", stale.PrimaryAction);
    }

    private static async Task<ReadyWorkoutState> SafeCacheAfterEvidenceChange(TestHost host, Guid account)
    {
        var stored = LocalReady(Guid.NewGuid(), Guid.NewGuid());
        await host.Cache.SaveRollingPlanSnapshotAsync(account,
            Snapshot(account, stored), host.Clock.GetUtcNow());
        using var tracker = new ReadyWorkoutStateTracker(host.Gateway(), _ => Task.FromResult<Guid?>(account),
            () => Context(network: false, version: 1, evidence: "rolling-evidence-new"));
        return await tracker.LoadAsync();
    }

    private static RollingPlanResolutionResponse LocalReady(Guid planId, Guid? occurrenceId,
        RollingPlanSession? activeSession = null, bool isEmpty = false) =>
        Ready(planId, occurrenceId, activeSession: activeSession, isEmpty: isEmpty) with
        {
            LocalDate = DateOnly.FromDateTime(DateTime.Today),
            TimeZoneId = TimeZoneInfo.Local.Id
        };

    private static async Task WaitForAsync(Func<bool> condition)
    {
        for (var i = 0; i < 100 && !condition(); i++)
            await Task.Delay(10);
        Assert.True(condition());
    }

    private static RollingPlanResolutionResponse RetryResponse() => new(
        RollingPlanContract.Version, RollingPlanResolutionOutcome.ServiceUnavailable, "Retry",
        [RollingPlanReason.StaleEvidenceVersion], true, null, null, null, DateOnly.FromDateTime(DateTime.Today),
        TimeZoneInfo.Local.Id, null, null, null, null, RollingPlanDiagnosticCode.StoreUnavailable)
    {
        CatalogVersion = "rolling-catalog-1",
        EvidenceFingerprint = "rolling-evidence-1",
        IsReadOnly = true,
        SessionStarted = false,
        Occurrences = []
    };

    [Fact]
    public async Task InspectionAndClosedPreviewNeverWriteAndKeepRetainsPrescription()
    {
        var (viewModel, session, gateway, _) = await OpenAdjustableSessionAsync();
        var row = Assert.Single(viewModel.ActivityMovements);
        Assert.True(row.CanSwap);
        Assert.Contains("Workout_Inspect_FirstLoad", row.GuidanceText);
        Assert.True(viewModel.CanAdjustToday);
        var planId = viewModel.RollingPlanId;
        Assert.Equal("stamp-1", viewModel.TodayInspectedStamp);

        await viewModel.OpenIntroSwapCommand.ExecuteAsync(row);
        Assert.True(viewModel.IsSwapPanelVisible);
        viewModel.CloseSwapPanelCommand.Execute(null);
        await viewModel.PreviewShorterTodayCommand.ExecuteAsync(null);
        Assert.True(viewModel.HasTodayAdjustmentPreview);
        Assert.True(viewModel.CanUseTodayAdjustment);
        Assert.Contains("Workout_Adjust_DurationFormat", viewModel.TodayAdjustmentChangeText);
        viewModel.KeepTodayPlanCommand.Execute(null);

        Assert.False(viewModel.HasTodayAdjustmentPreview);
        Assert.Empty(session.Swaps);
        Assert.Null(session.StartedSessionId);
        Assert.Empty(gateway.Adjustments);
        Assert.Equal(planId, viewModel.RollingPlanId);
        Assert.All(gateway.Reads.Where(read => read.AdjustmentKind is not null),
            read => Assert.Equal(1800, read.TargetDurationSeconds));
        Assert.Equal("Bench press", viewModel.ActivityMovements.Single().Name);
    }

    [Fact]
    public async Task SafeSwapCommitsOnceForTodayAndUndoRestoresOnlyThatRow()
    {
        var (viewModel, session, gateway, reconciled) = await OpenAdjustableSessionAsync();
        await PreviewSwapAsync(viewModel);
        Assert.True(viewModel.CanUseTodayAdjustment);
        Assert.Contains("Workout_Adjust_SwapFormat", viewModel.TodayAdjustmentChangeText);

        await Task.WhenAll(viewModel.UseTodayAdjustmentCommand.ExecuteAsync(null),
            viewModel.UseTodayAdjustmentCommand.ExecuteAsync(null));
        await viewModel.UseTodayAdjustmentCommand.ExecuteAsync(null);

        var request = Assert.Single(gateway.Adjustments);
        var apply = request.OccurrenceAdjustment!.Apply!;
        Assert.Equal(gateway.OccurrenceId, apply.DayId);
        Assert.Equal(gateway.PlanId, apply.PlanId);
        Assert.Equal(gateway.RevisionId, apply.RevisionId);
        Assert.Equal(RollingAdjustmentKind.SafeSwap, apply.AdjustmentKind);
        Assert.Equal(42, apply.SwapExerciseId);
        Assert.Equal(1, reconciled());
        Assert.True(viewModel.CanUndoTodayAdjustment);
        Assert.Null(session.StartedSessionId);
        Assert.Empty(session.Swaps);
        Assert.Equal("stamp-2", viewModel.TodayInspectedStamp);
        var activeId = gateway.ActiveAdjustmentId;
        var activeVersion = gateway.ActiveAdjustmentVersion;
        Assert.NotNull(activeId);
        Assert.NotNull(activeVersion);

        await viewModel.UndoTodayAdjustmentCommand.ExecuteAsync(null);

        var undoRequest = gateway.Adjustments[1];
        var undo = undoRequest.OccurrenceAdjustment!.Undo!;
        Assert.Equal(gateway.OccurrenceId, undo.DayId);
        Assert.Equal(gateway.PlanId, undo.PlanId);
        Assert.Equal(gateway.RevisionId, undo.RevisionId);
        Assert.Equal(activeId, undo.AdjustmentId);
        Assert.Equal(activeVersion, undo.ExpectedVersion);
        Assert.False(viewModel.CanUndoTodayAdjustment);
        Assert.Equal("stamp-restored", viewModel.TodayInspectedStamp);
        Assert.Equal(2, reconciled());
        Assert.Empty(session.Swaps);
        Assert.DoesNotContain(gateway.Adjustments, item => item.OccurrenceAdjustment!.Apply is not null
            && item.OccurrenceAdjustment.Undo is not null);
    }

    [Fact]
    public async Task ConflictRecoversWithRetryAndOfflineKeepsTheSameKey()
    {
        var (viewModel, session, gateway, _) = await OpenAdjustableSessionAsync();
        await PreviewSwapAsync(viewModel);
        gateway.ConflictNext = true;
        await viewModel.UseTodayAdjustmentCommand.ExecuteAsync(null);

        Assert.False(viewModel.HasTodayAdjustmentPreview);
        Assert.Equal("Workout_Adjust_Stale", viewModel.TodayAdjustmentMessage);
        Assert.False(viewModel.CanUndoTodayAdjustment);
        Assert.Equal(2, viewModel.RollingPlanVersion);
        Assert.Empty(session.Swaps);

        await PreviewSwapAsync(viewModel);
        Assert.True(viewModel.CanUseTodayAdjustment);
        gateway.FailTransportNext = true;
        await viewModel.UseTodayAdjustmentCommand.ExecuteAsync(null);
        Assert.Equal("Workout_Adjust_SaveFailed", viewModel.TodayAdjustmentMessage);
        Assert.True(viewModel.HasTodayAdjustmentPreview);
        var lostKey = gateway.Adjustments[^1].IdempotencyKey;

        await viewModel.UseTodayAdjustmentCommand.ExecuteAsync(null);
        Assert.Equal(lostKey, gateway.Adjustments[^1].IdempotencyKey);
        Assert.True(viewModel.CanUndoTodayAdjustment);
        Assert.Equal(3, gateway.Adjustments.Count(item => item.OccurrenceAdjustment!.Apply is not null));
        Assert.Equal(2, gateway.Adjustments.Select(item => item.IdempotencyKey).Distinct().Count());
        Assert.Empty(session.Swaps);
    }

    [Fact]
    public async Task UndoAfterRelaunchTargetsTheExactActiveEditAndWritesOffStaysHonest()
    {
        var starts = new List<StartWorkoutSessionCommand>();
        var (viewModel, session, gateway, _) = await OpenAdjustableSessionAsync(starts);
        await viewModel.PreviewEasierTodayCommand.ExecuteAsync(null);
        Assert.True(viewModel.CanUseTodayAdjustment);
        Assert.Contains("Workout_Adjust_SetsFormat", viewModel.TodayAdjustmentChangeText);
        await viewModel.UseTodayAdjustmentCommand.ExecuteAsync(null);
        Assert.True(viewModel.CanUndoTodayAdjustment);
        var activeId = gateway.ActiveAdjustmentId;
        var activeVersion = gateway.ActiveAdjustmentVersion;
        Assert.NotNull(activeId);
        Assert.NotNull(activeVersion);
        viewModel.Dispose();

        using var relaunched = new WorkoutSessionViewModel(session, new NoCycle(), _ => Task.CompletedTask,
            rollingGateway: gateway, rollingAccountIdProvider: _ => Task.FromResult<Guid?>(gateway.Account));
        await relaunched.LoadSession(5);
        Assert.True(relaunched.CanUndoTodayAdjustment);
        Assert.Equal("stamp-2", relaunched.TodayInspectedStamp);
        Assert.Equal(activeId, relaunched.RollingOccurrences.Single().AdjustmentId);

        await relaunched.UndoTodayAdjustmentCommand.ExecuteAsync(null);
        var undo = gateway.Adjustments[^1].OccurrenceAdjustment!.Undo!;
        Assert.Equal(activeId, undo.AdjustmentId);
        Assert.Equal(activeVersion, undo.ExpectedVersion);
        Assert.False(relaunched.CanUndoTodayAdjustment);
        Assert.Empty(session.Swaps);

        gateway.WritesOff = true;
        await PreviewSwapAsync(relaunched);
        await relaunched.UseTodayAdjustmentCommand.ExecuteAsync(null);
        Assert.Equal("Workout_Adjust_WritesOff", relaunched.TodayAdjustmentMessage);
        Assert.False(relaunched.HasTodayAdjustmentPreview);
        Assert.Empty(session.Swaps);
    }

    [Fact]
    public async Task StartPassesTheInspectedStampAndRefusesAChangedPrescription()
    {
        var starts = new List<StartWorkoutSessionCommand>();
        var (viewModel, session, gateway, _) = await OpenAdjustableSessionAsync(starts);
        Assert.Equal("stamp-1", viewModel.TodayInspectedStamp);
        await viewModel.StartActivityCommand.ExecuteAsync(null);

        var command = Assert.Single(starts);
        Assert.Equal(new ReadySessionBinding(gateway.PlanId, gateway.RevisionId, gateway.PlanVersion,
            gateway.OccurrenceId, "stamp-1"), command.ReadyBinding);
        Assert.Equal(5, command.PlannedWorkoutDayId);
        Assert.Null(session.StartedSessionId);
        viewModel.Dispose();

        var refusing = new List<StartWorkoutSessionCommand>();
        var blocked = new AdjustSessionFake();
        var blockedGateway = new PreviewGateway();
        using var refused = new WorkoutSessionViewModel(blocked, new NoCycle(), _ => Task.CompletedTask,
            rollingGateway: blockedGateway, rollingAccountIdProvider: _ => Task.FromResult<Guid?>(blockedGateway.Account),
            startReadyAsync: command =>
            {
                refusing.Add(command);
                throw new WorkoutSessionStartBlockedException(WorkoutSessionStartBlockCode.PrescriptionChanged);
            });
        await refused.LoadSession(5);
        await refused.StartActivityCommand.ExecuteAsync(null);
        Assert.Single(refusing);
        Assert.Equal("Workout_Session_StartPrescriptionChanged", refused.ErrorText);
        Assert.True(refused.IsActivityIntro);
        Assert.Null(blocked.StartedSessionId);
    }

    [Fact]
    public async Task Starting_swapping_and_stopping_each_make_the_other_pages_read_the_plan_again()
    {
        var (viewModel, session, _, reconciled) = await OpenAdjustableSessionAsync([]);

        await viewModel.StartActivityCommand.ExecuteAsync(null);
        var afterStart = reconciled();
        Assert.True(afterStart > 0);

        await viewModel.OpenSwapPanelCommand.ExecuteAsync(null);
        viewModel.SelectSwapCandidateCommand.Execute(viewModel.SwapCandidates.Single());
        await viewModel.ConfirmSwapCommand.ExecuteAsync(null);
        Assert.Single(session.Swaps);
        var afterSwap = reconciled();
        Assert.True(afterSwap > afterStart);

        viewModel.AbandonPlannedSession();
        await viewModel.ConfirmAbandonPlannedSessionCommand.ExecuteAsync(null);
        Assert.False(viewModel.CanAbandonPlannedSession);
        Assert.True(reconciled() > afterSwap);
    }

    private static async Task PreviewSwapAsync(WorkoutSessionViewModel viewModel)
    {
        await viewModel.OpenIntroSwapCommand.ExecuteAsync(viewModel.ActivityMovements.Single());
        viewModel.SelectSwapCandidateCommand.Execute(viewModel.SwapCandidates.Single());
        await viewModel.ConfirmSwapCommand.ExecuteAsync(null);
        Assert.False(viewModel.IsSwapPanelVisible);
    }

    private static async Task<(WorkoutSessionViewModel, AdjustSessionFake, PreviewGateway, Func<int>)>
        OpenAdjustableSessionAsync(List<StartWorkoutSessionCommand>? readyStarts = null)
    {
        var session = new AdjustSessionFake();
        var gateway = new PreviewGateway();
        var reconciled = 0;
        var viewModel = new WorkoutSessionViewModel(session, new NoCycle(), _ => Task.CompletedTask,
            rollingGateway: gateway, rollingAccountIdProvider: _ => Task.FromResult<Guid?>(gateway.Account),
            startReadyAsync: readyStarts is null ? null : command =>
            {
                readyStarts.Add(command);
                return Task.FromResult(new ActiveWorkoutSessionSnapshot(command.SessionId, "Session",
                    DateTime.UtcNow, null, 0, 0, null, null, false, false, [],
                    PlannedWorkoutDayId: command.PlannedWorkoutDayId)
                    { OccurrenceId = command.ReadyBinding?.OccurrenceId });
            },
            planAdjustedAsync: () => { reconciled++; return Task.CompletedTask; });
        await viewModel.LoadSession(5);
        return (viewModel, session, gateway, () => reconciled);
    }

    [Fact]
    public async Task FuturePreferenceSavesOnceDuringActiveWorkAndKeepsSessionAndPlanLineage()
    {
        var gateway = new ChangeGateway();
        var flow = new RollingPlanChangeFlow(gateway, _ => Task.FromResult<Guid?>(gateway.Account));
        var basis = gateway.Basis(hasActiveWork: true);
        var preference = new RollingFuturePreferenceDto([DayOfWeek.Monday, DayOfWeek.Thursday]);
        gateway.Gate = new TaskCompletionSource();

        var first = flow.SaveFuturePreferenceAsync(preference, basis);
        var second = await flow.SaveFuturePreferenceAsync(preference, basis);
        gateway.Gate.SetResult();
        var saved = await first;

        Assert.Equal(RollingPlanChangeStatus.Busy, second.Status);
        Assert.Equal(RollingPlanChangeStatus.Saved, saved.Status);
        var request = Assert.Single(gateway.Resolves);
        Assert.Equal(preference, request.FuturePreference);
        Assert.False(request.ReplaceFuture || request.ReplaceConfirmed);
        Assert.Null(request.OneOffMoveOccurrenceId);
        Assert.Empty(gateway.Adjustments);
        Assert.Equal(gateway.PlanId, saved.Response!.PlanId);
        Assert.Equal(gateway.ActiveSession.SessionId, saved.Response.ActiveSession!.SessionId);
        Assert.Equal(gateway.Occurrences, saved.Response.Occurrences);
    }

    [Fact]
    public async Task ReplacementComparesWithoutWriteThenConfirmsOnceUnderPlanVersion()
    {
        var gateway = new ChangeGateway();
        var flow = new RollingPlanChangeFlow(gateway, _ => Task.FromResult<Guid?>(gateway.Account));

        var comparison = await flow.RequestReplacementAsync(gateway.Basis());
        Assert.Equal(RollingPlanChangeStatus.NeedsConfirmation, comparison.Status);
        var preview = Assert.Single(gateway.Resolves);
        Assert.True(preview.ReplaceFuture);
        Assert.False(preview.ReplaceConfirmed);
        Assert.NotNull(flow.PendingReplacement);

        gateway.Gate = new TaskCompletionSource();
        var confirm = flow.ConfirmReplacementAsync(hasActiveWork: false);
        var repeated = await flow.ConfirmReplacementAsync(hasActiveWork: false);
        gateway.Gate.SetResult();
        var confirmed = await confirm;
        var afterSuccess = await flow.ConfirmReplacementAsync(hasActiveWork: false);

        Assert.Equal(RollingPlanChangeStatus.Busy, repeated.Status);
        Assert.Equal(RollingPlanChangeStatus.Saved, confirmed.Status);
        Assert.Equal(RollingPlanChangeStatus.Refused, afterSuccess.Status);
        var commits = gateway.Resolves.Where(item => item.ReplaceConfirmed).ToArray();
        var commit = Assert.Single(commits);
        Assert.Equal(gateway.PlanVersion, commit.ActivePlanVersion);
        Assert.Null(commit.FuturePreference);
        Assert.Null(flow.PendingReplacement);
    }

    [Fact]
    public async Task ReplacementWithNothingElseThatFitsIsSaidBeforeConfirmAndSavesNothing()
    {
        var gateway = new ChangeGateway { NothingElseFits = true };
        var flow = new RollingPlanChangeFlow(gateway, _ => Task.FromResult<Guid?>(gateway.Account));

        var answer = await flow.RequestReplacementAsync(gateway.Basis());
        Assert.Equal((RollingPlanChangeStatus.Refused, "Workout_Replace_BestFit"), (answer.Status, answer.MessageKey));
        Assert.Null(flow.PendingReplacement);
        await flow.ConfirmReplacementAsync(hasActiveWork: false);
        Assert.Equal(0, gateway.CommittedReplacements);
    }

    [Fact]
    public void ReplacementShowsTheSameFactsForBothPlansAndNamesTheChanges()
    {
        var replacement = new RollingPlanReplacementDto(new(3, 26, 28), new(3, 31, 31), ["Goblet Squat"], ["Leg Press"]);
        Assert.Contains("26\u201328", RollingPlanChangeFlow.FactsText(replacement.Current));
        Assert.Contains("31", RollingPlanChangeFlow.FactsText(replacement.Proposed));
        Assert.DoesNotContain("\u2013", RollingPlanChangeFlow.FactsText(replacement.Proposed));
        Assert.Equal(UiTextCatalog.TranslateRuntimeText("Goblet Squat"), RollingPlanChangeFlow.ExerciseNames(replacement.Removed));
        Assert.Equal(UiTextCatalog.TranslateRuntimeText("Leg Press"), RollingPlanChangeFlow.ExerciseNames(replacement.Added));
        Assert.Empty(RollingPlanChangeFlow.ExerciseNames(null));
    }

    [Fact]
    public async Task ReplacementIsBlockedDuringActiveWorkAndKeepOrCancelWritesNothing()
    {
        var gateway = new ChangeGateway();
        var flow = new RollingPlanChangeFlow(gateway, _ => Task.FromResult<Guid?>(gateway.Account));

        var blocked = await flow.RequestReplacementAsync(gateway.Basis(hasActiveWork: true));
        Assert.Equal(RollingPlanChangeStatus.Blocked, blocked.Status);
        Assert.Equal("Workout_Replace_ActiveBlocked", blocked.MessageKey);
        Assert.Empty(gateway.Resolves);

        await flow.RequestReplacementAsync(gateway.Basis());
        var blockedConfirm = await flow.ConfirmReplacementAsync(hasActiveWork: true);
        Assert.Equal(RollingPlanChangeStatus.Blocked, blockedConfirm.Status);
        flow.KeepCurrentPlan();
        var afterKeep = await flow.ConfirmReplacementAsync(hasActiveWork: false);

        Assert.Equal(RollingPlanChangeStatus.Refused, afterKeep.Status);
        Assert.DoesNotContain(gateway.Resolves, item => item.ReplaceConfirmed);
        Assert.Single(gateway.Resolves);
    }

    [Fact]
    public async Task ReplacementRevisionConflictKeepsCurrentPlanAndClosesComparison()
    {
        var gateway = new ChangeGateway();
        var flow = new RollingPlanChangeFlow(gateway, _ => Task.FromResult<Guid?>(gateway.Account));
        await flow.RequestReplacementAsync(gateway.Basis());
        gateway.ConflictNext = true;

        var result = await flow.ConfirmReplacementAsync(hasActiveWork: false);

        Assert.Equal(RollingPlanChangeStatus.Conflict, result.Status);
        Assert.Null(flow.PendingReplacement);
        Assert.Equal(0, gateway.CommittedReplacements);
    }

    [Fact]
    public async Task OneDateMoveLabelsDatesUsesOneOffRouteAndConcurrentBookingMovesNothing()
    {
        var gateway = new ChangeGateway();
        var flow = new RollingPlanChangeFlow(gateway, _ => Task.FromResult<Guid?>(gateway.Account));
        var basis = gateway.Basis();
        var dates = RollingPlanChangeFlow.MoveDates(basis, gateway.TodayOccurrence);

        Assert.Equal(7, dates.Count);
        Assert.Equal("Workout_Move_Current", dates[0].StatusKey);
        Assert.False(dates[2].IsAvailable);
        Assert.Equal("Workout_Move_Taken", dates[2].StatusKey);
        Assert.True(dates[1].IsAvailable);

        var taken = await flow.MoveAsync(basis, gateway.TodayOccurrence, basis.Today.AddDays(2));
        Assert.Equal(RollingPlanChangeStatus.Refused, taken.Status);
        Assert.Empty(gateway.Adjustments);

        gateway.ConflictNext = true;
        var conflict = await flow.MoveAsync(basis, gateway.TodayOccurrence, basis.Today.AddDays(1));
        Assert.Equal(RollingPlanChangeStatus.Conflict, conflict.Status);

        gateway.FailTransportNext = true;
        var offline = await flow.MoveAsync(basis, gateway.TodayOccurrence, basis.Today.AddDays(1));
        var moved = await flow.MoveAsync(basis, gateway.TodayOccurrence, basis.Today.AddDays(1));

        Assert.Equal(RollingPlanChangeStatus.Offline, offline.Status);
        Assert.Equal(RollingPlanChangeStatus.Saved, moved.Status);
        Assert.Equal(3, gateway.Adjustments.Count);
        Assert.All(gateway.Adjustments, request =>
        {
            Assert.Equal(gateway.TodayOccurrence, request.OneOffMoveOccurrenceId);
            Assert.Null(request.FuturePreference);
            Assert.False(request.ReplaceFuture || request.ReplaceConfirmed);
        });
        Assert.Equal(gateway.Adjustments[1].IdempotencyKey, gateway.Adjustments[2].IdempotencyKey);
        Assert.Empty(gateway.Resolves);
        var unaffected = moved.Response!.Occurrences!.Single(item => item.OccurrenceId == gateway.OtherOccurrence);
        Assert.Equal(basis.Today.AddDays(2), unaffected.LocalDate);
        Assert.Equal(gateway.PlanId, moved.Response.PlanId);
    }

    [Fact]
    public async Task StartedWorkoutCannotMoveAndNoRequestLeaves()
    {
        var gateway = new ChangeGateway();
        var flow = new RollingPlanChangeFlow(gateway, _ => Task.FromResult<Guid?>(gateway.Account));
        var basis = gateway.Basis(hasActiveWork: true);

        var result = await flow.MoveAsync(basis, gateway.TodayOccurrence, basis.Today.AddDays(1));

        Assert.Equal(RollingPlanChangeStatus.Blocked, result.Status);
        Assert.Equal("Workout_Move_Started", result.MessageKey);
        Assert.Empty(gateway.Adjustments);
    }

    private sealed class ChangeGateway : IRollingPlanGateway
    {
        public Guid Account { get; } = Guid.NewGuid();
        public Guid PlanId { get; } = Guid.NewGuid();
        public Guid TodayOccurrence { get; } = Guid.NewGuid();
        public Guid OtherOccurrence { get; } = Guid.NewGuid();
        public int PlanVersion { get; } = 4;
        public RollingPlanSession ActiveSession { get; }
        public IReadOnlyList<RollingPlanOccurrenceDto> Occurrences { get; }
        public List<ResolveWorkoutPlanRequest> Resolves { get; } = [];
        public List<ResolveWorkoutPlanRequest> Adjustments { get; } = [];
        public TaskCompletionSource? Gate { get; set; }
        public bool ConflictNext { get; set; }
        public bool FailTransportNext { get; set; }
        public bool NothingElseFits { get; init; }
        public int CommittedReplacements { get; private set; }

        public ChangeGateway()
        {
            ActiveSession = new RollingPlanSession(Guid.NewGuid(), TodayOccurrence, Guid.NewGuid(),
                new DateTimeOffset(2026, 6, 1, 10, 45, 0, TimeSpan.Zero), 2);
            Occurrences =
            [
                new RollingPlanOccurrenceDto(TodayOccurrence, null, Today, null, null, "Strength", false, true,
                    false, false, false, "Scheduled", 3, "Keep", RollingPlanReason.PlanCurrent),
                new RollingPlanOccurrenceDto(OtherOccurrence, null, Today.AddDays(2), null, null, "Strength", false,
                    false, false, false, false, "Scheduled", 3, "Keep", RollingPlanReason.PlanCurrent)
            ];
        }

        public RollingPlanBasis Basis(bool hasActiveWork = false) =>
            new(Today, "UTC", PlanVersion, "rolling-evidence-1", Occurrences, hasActiveWork);

        private async Task<RollingPlanResolutionResponse> AnswerAsync(ResolveWorkoutPlanRequest request)
        {
            if (Gate is { } gate) await gate.Task;
            if (FailTransportNext)
            {
                FailTransportNext = false;
                throw new HttpRequestException("offline");
            }

            var response = Build("Ready", "StartSession", PlanId, null, null, ActiveSession, true) with
            {
                PlanVersion = PlanVersion
            };
            if (ConflictNext)
            {
                ConflictNext = false;
                return response with
                {
                    Outcome = "Unsolved",
                    ReasonCodes = [request.OneOffMoveOccurrenceId is null
                        ? RollingPlanReason.StaleEvidenceVersion
                        : RollingPlanReason.MoveTargetUnavailable],
                    DiagnosticCode = RollingPlanDiagnosticCode.StalePlanVersion
                };
            }

            if (NothingElseFits)
                return response with
                {
                    Outcome = "Unsolved", ReasonCodes = [RollingPlanReason.NoDifferentPlan],
                    DiagnosticCode = RollingPlanDiagnosticCode.Unsolved
                };

            if (request.ReplaceConfirmed) CommittedReplacements++;
            var occurrences = request.OneOffMoveOccurrenceId is { } moving
                ? Occurrences.Select(item => item.OccurrenceId == moving
                    ? item with { LocalDate = request.MoveTargetDate!.Value, MovedFromLocalDate = item.LocalDate }
                    : item).ToArray()
                : Occurrences;
            return response with
            {
                Occurrences = occurrences,
                RequiresReplacementConfirmation = request.ReplaceFuture && !request.ReplaceConfirmed
            };
        }

        public Task<RollingPlanResolutionResponse> ResolveAsync(Guid accountId, ResolveWorkoutPlanRequest request,
            CancellationToken cancellationToken = default)
        {
            Resolves.Add(request);
            return AnswerAsync(request);
        }

        public Task<RollingPlanResolutionResponse> AdjustOccurrenceAsync(Guid accountId,
            ResolveWorkoutPlanRequest request, CancellationToken cancellationToken = default)
        {
            Adjustments.Add(request);
            return AnswerAsync(request);
        }

        public Task<RollingPlanResolutionResponse> ResolveOrLoadCachedAsync(Guid accountId,
            ResolveWorkoutPlanRequest request, RollingPlanGatewayContext context,
            CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Passive load is not part of an explicit change.");
    }

    private sealed class PreviewGateway : IRollingPlanGateway
    {
        public Guid Account { get; } = Guid.NewGuid();
        public Guid PlanId { get; set; } = Guid.NewGuid();
        public Guid RevisionId { get; } = Guid.NewGuid();
        public Guid OccurrenceId { get; } = new Guid(5, 0, 0, new byte[8]);
        public int PlanVersion { get; set; } = 1;
        public bool RequiresSafetyReview { get; set; }
        public bool WritesOff { get; set; }
        public bool ConflictNext { get; set; }
        public bool FailTransportNext { get; set; }
        public string EffectiveStamp { get; private set; } = "stamp-1";
        public Guid? ActiveAdjustmentId { get; private set; }
        public long? ActiveAdjustmentVersion { get; private set; }
        public List<OccurrencePrescriptionReadRequest> Reads { get; } = [];
        public List<ResolveWorkoutPlanRequest> Adjustments { get; } = [];

        private static readonly OccurrencePrescriptionSlot Slot = new(0, "slot-0", 7, 7, 1, 3, 8, 10, 2, 90,
            40m, "Known");
        private static readonly OccurrencePrescriptionSlot SwappedSlot = Slot with { SourceExerciseId = 42, ExerciseId = 42 };
        private static readonly OccurrenceComponentSeconds BeforeSeconds = new(60, 240, 0, 1800, 600, 0, 0, 0, 0, 0);
        private static readonly OccurrenceComponentSeconds AfterSeconds = BeforeSeconds with { Work = 1200, Rest = 300 };

        private OccurrenceProjection Projection() => new(OccurrenceProjectionStatus.Available,
            RollingPlanReason.PlanCurrent, [Slot], BeforeSeconds, [Slot], BeforeSeconds, "baseline-fp",
            EffectiveStamp, ActiveAdjustmentId);

        private RollingPlanResolutionResponse Resolution()
        {
            var today = DateOnly.FromDateTime(DateTime.Today);
            return new RollingPlanResolutionResponse(RollingPlanContract.Version, RollingPlanResolutionOutcome.Ready,
                "StartSession", [RollingPlanReason.PlanCurrent], false, PlanId, RevisionId, PlanVersion, today,
                TimeZoneInfo.Local.Id, null, null, null, null, RollingPlanDiagnosticCode.Resolved)
            {
                CatalogVersion = RollingPlanUiCopy.DefaultCatalogVersion,
                EvidenceFingerprint = "rolling-evidence-1",
                IsReadOnly = true,
                Occurrences = [new RollingPlanOccurrenceDto(OccurrenceId, null, today, null, null, "Strength",
                    false, true, false, false, false, "Scheduled", 3, "Keep", RollingPlanReason.PlanCurrent)
                    { AdjustmentId = ActiveAdjustmentId }]
            };
        }

        public Task<RollingPlanResolutionResponse> ResolveAsync(Guid accountId, ResolveWorkoutPlanRequest request,
            CancellationToken cancellationToken = default) => Task.FromResult(Resolution());

        public Task<RollingPlanResolutionResponse> ResolveOrLoadCachedAsync(Guid accountId,
            ResolveWorkoutPlanRequest request, RollingPlanGatewayContext context,
            CancellationToken cancellationToken = default) => Task.FromResult(Resolution());

        public Task<OccurrencePrescriptionReadResponse?> ReadOccurrencePrescriptionAsync(Guid accountId,
            OccurrencePrescriptionReadRequest request, CancellationToken cancellationToken = default)
        {
            Reads.Add(request);
            if (request.AdjustmentKind is null)
                return Task.FromResult<OccurrencePrescriptionReadResponse?>(new OccurrencePrescriptionReadResponse(
                    RollingPlanResolutionOutcome.Ready, RollingPlanReason.PlanCurrent, Projection(), null)
                { ActiveAdjustmentVersion = ActiveAdjustmentVersion });
            var intent = request.AdjustmentKind == RollingAdjustmentKind.Shorter ? OccurrenceIntent.Shorter
                : request.AdjustmentKind == RollingAdjustmentKind.EasierVariation
                    ? OccurrenceIntent.EasierVariation
                    : OccurrenceIntent.SafeSwap;
            if (ActiveAdjustmentId is not null || RequiresSafetyReview)
            {
                var status = RequiresSafetyReview ? OccurrenceProjectionStatus.Unsafe
                    : OccurrenceProjectionStatus.AlreadyAdjusted;
                var code = RequiresSafetyReview ? RollingPlanReason.SafetyReviewRequired
                    : RollingPlanReason.OccurrenceAlreadyAdjusted;
                return Task.FromResult<OccurrencePrescriptionReadResponse?>(new OccurrencePrescriptionReadResponse(
                    RollingPlanResolutionOutcome.Unsolved, code, Projection() with { Status = status, ReasonCode = code },
                    new OccurrenceProposal(status, code, intent, [Slot], BeforeSeconds, [Slot], BeforeSeconds, null,
                        EffectiveStamp))
                { ActiveAdjustmentVersion = ActiveAdjustmentVersion });
            }
            var proposal = intent switch
            {
                OccurrenceIntent.Shorter => new OccurrenceProposal(OccurrenceProjectionStatus.Available,
                    RollingPlanReason.PlanCurrent, intent, [Slot], BeforeSeconds, [Slot], AfterSeconds,
                    "proposal-fp", EffectiveStamp),
                OccurrenceIntent.EasierVariation => new OccurrenceProposal(OccurrenceProjectionStatus.Available,
                    RollingPlanReason.PlanCurrent, intent, [Slot], BeforeSeconds, [Slot with { WorkingSets = 2 }],
                    BeforeSeconds, "proposal-fp", EffectiveStamp),
                _ => new OccurrenceProposal(OccurrenceProjectionStatus.Available, RollingPlanReason.PlanCurrent, intent,
                    [Slot], BeforeSeconds, [SwappedSlot], BeforeSeconds, "proposal-fp", EffectiveStamp)
            };
            return Task.FromResult<OccurrencePrescriptionReadResponse?>(new OccurrencePrescriptionReadResponse(
                RollingPlanResolutionOutcome.Ready, RollingPlanReason.PlanCurrent, Projection(), proposal)
            { ActiveAdjustmentVersion = ActiveAdjustmentVersion });
        }

        public Task<RollingPlanResolutionResponse> AdjustOccurrenceAsync(Guid accountId,
            ResolveWorkoutPlanRequest request, CancellationToken cancellationToken = default)
        {
            Adjustments.Add(request);
            if (FailTransportNext)
            {
                FailTransportNext = false;
                throw new HttpRequestException("offline");
            }
            if (WritesOff)
                return Task.FromResult(Resolution() with
                {
                    Outcome = RollingPlanResolutionOutcome.Unsolved, NextAction = "ReviewConstraints",
                    ReasonCodes = [RollingPlanReason.OccurrenceAdjustmentWritesDisabled],
                    DiagnosticCode = RollingPlanDiagnosticCode.OccurrenceAdjustmentWritesDisabled,
                    OccurrenceAdjustment = null
                });
            if (ConflictNext)
            {
                ConflictNext = false;
                PlanVersion++;
                return Task.FromResult(Resolution() with
                {
                    Outcome = RollingPlanResolutionOutcome.Unsolved, NextAction = "Reload",
                    ReasonCodes = [RollingPlanReason.StaleEvidenceVersion], Retryable = true,
                    DiagnosticCode = RollingPlanDiagnosticCode.StalePlanVersion, OccurrenceAdjustment = null
                });
            }
            var command = request.OccurrenceAdjustment!;
            if (command.Apply is { } apply)
            {
                ActiveAdjustmentId = Guid.NewGuid();
                ActiveAdjustmentVersion = (ActiveAdjustmentVersion ?? 0) + 1;
                var inspected = EffectiveStamp;
                EffectiveStamp = "stamp-" + (ActiveAdjustmentVersion.Value + 1);
                var receipt = new RollingOccurrenceAdjustmentReceipt("Applied", apply.AdjustmentKind, apply.DayId,
                    apply.PlanId, apply.RevisionId, ActiveAdjustmentId.Value, ActiveAdjustmentVersion.Value,
                    "baseline-fp", "proposal-fp", inspected, EffectiveStamp, false, true, [Slot], BeforeSeconds,
                    [SwappedSlot], BeforeSeconds);
                return Task.FromResult(Resolution() with
                {
                    Outcome = RollingPlanResolutionOutcome.Adapted, OccurrenceAdjustment = receipt
                });
            }
            var undo = command.Undo!;
            if (ActiveAdjustmentId != undo.AdjustmentId || ActiveAdjustmentVersion != undo.ExpectedVersion)
                return Task.FromResult(Resolution() with
                {
                    Outcome = RollingPlanResolutionOutcome.Unsolved, NextAction = "Reload",
                    ReasonCodes = [RollingPlanReason.OccurrenceStale], Retryable = true,
                    DiagnosticCode = RollingPlanDiagnosticCode.StalePlanVersion, OccurrenceAdjustment = null
                });
            ActiveAdjustmentId = null;
            ActiveAdjustmentVersion = undo.ExpectedVersion + 1;
            EffectiveStamp = "stamp-restored";
            var undone = new RollingOccurrenceAdjustmentReceipt("Undone", RollingAdjustmentKind.SafeSwap, undo.DayId,
                undo.PlanId, undo.RevisionId, undo.AdjustmentId, ActiveAdjustmentVersion.Value, "baseline-fp",
                "proposal-fp", "stamp-previous", EffectiveStamp, false, false, [SwappedSlot], BeforeSeconds,
                [Slot], BeforeSeconds);
            return Task.FromResult(Resolution() with
            {
                Outcome = RollingPlanResolutionOutcome.Adapted, OccurrenceAdjustment = undone
            });
        }
    }

    private sealed class NoCycle : ICycleOverviewUseCase
    {
        public Task<CycleOverviewSnapshot?> LoadAsync(DateTime start, DateTime end, CancellationToken ct = default) =>
            Task.FromResult<CycleOverviewSnapshot?>(null);
    }

    private sealed class AdjustSessionFake : IWorkoutSessionActionUseCase
    {
        public List<SwapWorkoutExerciseRequest> Swaps { get; } = [];
        public Guid? StartedSessionId { get; private set; }
        private int _exerciseId = 7;

        public Task<WorkoutSessionDetailDto> GetDetailAsync(int dayId, CancellationToken ct = default) =>
            Task.FromResult(new WorkoutSessionDetailDto(dayId, "Synthetic", "", "", false,
                [new WorkoutExerciseDetailDto(11, _exerciseId, _exerciseId == 7 ? "Bench press" : "Machine press",
                    "STRENGTH", false, []) { PlannedSets = 3, MinRepetitions = 8, MaxRepetitions = 10, TargetRir = 2, UsesWeight = true }],
                []));
        public Task<ActiveWorkoutSessionSnapshot?> GetPlannedSessionAsync(int dayId, CancellationToken ct = default) =>
            Task.FromResult<ActiveWorkoutSessionSnapshot?>(null);
        public Task<ActiveWorkoutSessionSnapshot> StartPlannedSessionAsync(int dayId, Guid id, DateTime started,
            CancellationToken ct = default)
        {
            StartedSessionId = id;
            return Task.FromResult(new ActiveWorkoutSessionSnapshot(id, "Session", started, null, 0, 0, null, null,
                false, false, [], PlannedWorkoutDayId: dayId) { TimingIntervalId = Guid.NewGuid() });
        }
        public Task<IReadOnlyList<WorkoutSwapCandidateDto>> GetSwapCandidatesAsync(int id, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<WorkoutSwapCandidateDto>>(
                [new WorkoutSwapCandidateDto(42, "Machine press", "Same pattern", "Machine", "Chest")]);
        public async Task SwapAsync(SwapWorkoutExerciseRequest request, CancellationToken ct = default)
        {
            Swaps.Add(request);
            await Task.Yield();
            _exerciseId = request.NewExerciseId;
        }
        public Task<ActiveWorkoutSessionSnapshot> FinishPlannedSessionAsync(Guid id, DateTime completed, int duration,
            int? rpe = null, decimal? distance = null, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<ActiveWorkoutSessionSnapshot> ResumePlannedTimingAsync(Guid id, Guid operationId,
            CancellationToken ct = default) =>
            Task.FromResult(new ActiveWorkoutSessionSnapshot(id, "Session", DateTime.UtcNow, null, 0, 0, null, null,
                false, false, []) { TimingIntervalId = Guid.NewGuid() });
        public Task<ActiveWorkoutSessionSnapshot> CheckpointPlannedTimingAsync(Guid id, Guid operationId,
            Guid intervalId, int measured, bool pause, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<PlannedWorkoutSessionHistoryEntry>> GetPlannedSessionHistoryAsync(int dayId,
            CancellationToken ct = default) => throw new NotSupportedException();
        public Task AbandonPlannedSessionAsync(Guid id, CancellationToken ct = default) => Task.CompletedTask;
        public Task LogAsync(LogWorkoutSessionRequest request, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<WorkoutMovementNoteDto> GetMovementNoteAsync(int id, CancellationToken ct = default) => throw new NotSupportedException();
        public Task SaveMovementNoteAsync(SaveWorkoutMovementNoteRequest request, CancellationToken ct = default) => throw new NotSupportedException();
        public Task SetExerciseOptionalAsync(SetWorkoutExerciseOptionalRequest request, CancellationToken ct = default) => throw new NotSupportedException();
        public Task SplitSupersetAsync(SplitWorkoutSupersetRequest request, CancellationToken ct = default) => throw new NotSupportedException();
    }

    private sealed class ControlledRollingGateway(Func<int, Task<RollingPlanResolutionResponse>> handler)
        : IRollingPlanGateway
    {
        private int _calls;
        public int Calls => Volatile.Read(ref _calls);
        public List<ResolveWorkoutPlanRequest> Requests { get; } = [];

        public Task<RollingPlanResolutionResponse> ResolveAsync(Guid accountId, ResolveWorkoutPlanRequest request,
            CancellationToken cancellationToken = default) => ResolveOrLoadCachedAsync(accountId, request,
            new RollingPlanGatewayContext(true, "rolling-catalog-1", "rolling-evidence-1", true, 1, "UTC"),
            cancellationToken);

        public Task<RollingPlanResolutionResponse> AdjustOccurrenceAsync(Guid accountId,
            ResolveWorkoutPlanRequest request, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("No adjustment expected.");

        public Task<RollingPlanResolutionResponse> ResolveOrLoadCachedAsync(Guid accountId,
            ResolveWorkoutPlanRequest request, RollingPlanGatewayContext context,
            CancellationToken cancellationToken = default)
        {
            var call = Interlocked.Increment(ref _calls);
            lock (Requests) Requests.Add(request);
            return handler(call);
        }
    }

    private static ResolveWorkoutPlanRequest Request(string key, RollingFuturePreferenceDto? preference = null,
        Guid? undoId = null) => new(Today, "UTC", key, "rolling-catalog-1", "rolling-evidence-1", 1,
        false, null, null, null, undoId, preference, RollingPlanContract.SupportedVersion, false);

    private static RollingPlanGatewayContext Context(bool network, int? version, bool restrictionsValid = true,
        string evidence = "rolling-evidence-1") =>
        new(network, "rolling-catalog-1", evidence, restrictionsValid, version, "UTC");

    private static RollingPlanCacheSnapshot Snapshot(Guid account, RollingPlanResolutionResponse resolution) =>
        new(account, resolution.LocalDate, resolution.TimeZoneId, resolution.CatalogVersion!,
            resolution.EvidenceFingerprint!, resolution.PlanVersion, true, resolution,
            resolution.PlanVersion ?? 0);

    private static RollingPlanResolutionResponse Ready(Guid planId, Guid? occurrenceId, Guid? pendingWriteId = null,
        RollingPlanSession? activeSession = null, bool isEmpty = false) =>
        Build("Ready", "StartSession", planId, occurrenceId, pendingWriteId, activeSession, isEmpty);

    private static RollingPlanResolutionResponse Rest(Guid planId, Guid occurrenceId) =>
        Build("Rest", "Rest", planId, occurrenceId, null, null, false);

    private static RollingPlanResolutionResponse Build(string outcome, string nextAction, Guid planId,
        Guid? occurrenceId, Guid? pendingWriteId, RollingPlanSession? activeSession, bool isEmpty)
    {
        var occurrences = isEmpty || occurrenceId is null
            ? []
            : new[]
            {
                new RollingPlanOccurrenceDto(occurrenceId, null, Today, null, null,
                    outcome == "Rest" ? "Rest" : "Strength", false, true, outcome == "Rest", false, false,
                    "Scheduled", outcome == "Rest" ? null : 3, "Keep", RollingPlanReason.PlanCurrent)
            };
        return new RollingPlanResolutionResponse(RollingPlanContract.Version, outcome, nextAction,
            [outcome == "Rest" ? RollingPlanReason.ExplicitRest : RollingPlanReason.PlanCurrent],
            outcome == "ServiceUnavailable", planId, Guid.NewGuid(), 1, Today, "UTC", null, null,
            pendingWriteId, null,
            outcome == "Rest" ? RollingPlanDiagnosticCode.Rest : RollingPlanDiagnosticCode.Resolved)
        {
            CatalogVersion = "rolling-catalog-1",
            EvidenceFingerprint = "rolling-evidence-1",
            IsReadOnly = true,
            SessionStarted = false,
            Occurrences = occurrences,
            ActiveSession = activeSession
        };
    }

    private static HttpResponseMessage JsonResponse<T>(T response) =>
        new(HttpStatusCode.OK)
        {
            Content = new StringContent(JsonSerializer.Serialize(response, JsonSerializerOptions.Web),
                Encoding.UTF8, "application/json")
        };

    private static OccurrencePrescriptionReadResponse OccurrenceRead(Guid occurrence, Guid? activeAdjustment = null,
        long? activeVersion = null, string stamp = "stamp-1") =>
        new(RollingPlanResolutionOutcome.Ready, RollingPlanReason.PlanCurrent,
            new OccurrenceProjection(OccurrenceProjectionStatus.Available, RollingPlanReason.PlanCurrent,
                [], null, [], null, "baseline-fp", stamp, activeAdjustment), null)
        { ActiveAdjustmentVersion = activeVersion };

    private sealed class TestHost : IDisposable
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> responder;
        private readonly StubTokenStore tokenStore = new();
        public string Directory { get; } = Path.Combine(Path.GetTempPath(), $"mc-rolling-{Guid.NewGuid():N}");
        public MemoryKeyStore KeyStore { get; } = new();
        public FixedTestClock Clock { get; } = new(new DateTimeOffset(2026, 6, 1, 10, 0, 0, TimeSpan.Zero));
        public EncryptedLocalSnapshotCacheService Cache { get; }
        public List<Call> Calls { get; } = [];

        public TestHost(Func<HttpRequestMessage, HttpResponseMessage>? responder = null)
        {
            this.responder = responder ?? (_ => JsonResponse(Ready(Guid.NewGuid(), Guid.NewGuid())));
            Cache = new EncryptedLocalSnapshotCacheService(Directory, KeyStore,
                defaultStaleWindow: TimeSpan.FromHours(1));
        }

        public MuscleCutiesBackendApiClient CreateApiClient(ILocalCacheService cache)
        {
            var httpClient = new HttpClient(new StubHandler(request =>
            {
                var body = request.Content?.ReadAsStringAsync().GetAwaiter().GetResult() ?? string.Empty;
                var key = request.Headers.TryGetValues("Idempotency-Key", out var values)
                    ? values.FirstOrDefault()
                    : null;
                Calls.Add(new Call(request.Method.Method, request.RequestUri!.AbsolutePath, key, body));
                return responder(request);
            }))
            {
                BaseAddress = new Uri("https://example.invalid")
            };
            return new MuscleCutiesBackendApiClient(httpClient, tokenStore, cache,
                new VersionedCloudAuthorityGate());
        }

        public CloudRollingPlanStore Gateway() => new(CreateApiClient(Cache), Cache, Clock);

        public void Dispose()
        {
            Cache.Dispose();
            if (System.IO.Directory.Exists(Directory)) System.IO.Directory.Delete(Directory, true);
        }
    }

    public sealed record Call(string Method, string Path, string? IdempotencyKey, string Body);

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
            CancellationToken cancellationToken) => Task.FromResult(responder(request));
    }

    private sealed class StubTokenStore : IBackendSessionTokenStore
    {
        private readonly BackendSessionTokens tokens = new(Guid.NewGuid(), "access", "refresh",
            new DateTimeOffset(2099, 1, 1, 0, 0, 0, TimeSpan.Zero));
        public Task<BackendSessionTokens?> ReadTokensAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<BackendSessionTokens?>(tokens);
        public Task WriteTokensAsync(BackendSessionTokens value, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
        public Task ClearTokensAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class MemoryKeyStore : ISnapshotCacheKeyStore
    {
        private byte[]? key;
        public Task<byte[]?> ReadAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(key is null ? null : key.ToArray());
        public Task WriteAsync(byte[] value, CancellationToken cancellationToken = default)
        {
            key = value.ToArray();
            return Task.CompletedTask;
        }
        public Task RemoveAsync(CancellationToken cancellationToken = default)
        {
            key = null;
            return Task.CompletedTask;
        }
    }

    private sealed class FixedTestClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
