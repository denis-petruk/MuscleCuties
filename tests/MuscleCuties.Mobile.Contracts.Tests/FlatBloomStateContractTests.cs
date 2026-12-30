using MuscleCuties.Core.Domain.Workout.Planning;
using MuscleCuties.Infrastructure.Cloud;
using MuscleCuties.UI.ViewModels.Workout;
using MuscleCuties.UseCases.Features.Workout.Planning;
using MuscleCuties.UseCases.Features.Workout.Planning.Contracts;
using Xunit;

namespace MuscleCuties.Mobile.Contracts.Tests;

/// <summary>P15 state contracts: the shared ready-workout states stay separate, only a verified ready or
/// resumable decision exposes an action, and a stale async result after an account switch is discarded.</summary>
public sealed class FlatBloomStateContractTests
{
    private static readonly DateOnly Today = DateOnly.FromDateTime(DateTime.Today);
    private static readonly string Zone = TimeZoneInfo.Local.Id;

    [Theory]
    [InlineData(true, ReadyWorkoutKind.ServiceFailure, "Workout_Rolling_Outcome_Retry")]
    [InlineData(false, ReadyWorkoutKind.UnverifiedOffline, "Workout_Ready_UnverifiedOffline")]
    public void Invalid_restrictions_keep_training_blocked_with_a_network_specific_retry(
        bool network, ReadyWorkoutKind kind, string status)
    {
        var state = ReadyWorkoutState.FromResolution(Resolution(Guid.NewGuid(), Guid.NewGuid()),
            Context(network, restrictionsValid: false), true, Today, Zone);

        Assert.Equal(kind, state.Kind);
        Assert.Equal(status, state.StatusKey);
        Assert.True(state.Retryable);
        Assert.False(state.CanStart || state.CanResume);
    }

    [Fact]
    public void An_online_plan_for_another_date_requests_a_retry_without_an_offline_warning()
    {
        var response = Resolution(Guid.NewGuid(), Guid.NewGuid()) with { LocalDate = Today.AddDays(-1) };
        var state = ReadyWorkoutState.FromResolution(response, Context(), true, Today, Zone);

        Assert.Equal("Workout_Rolling_Outcome_Retry", state.StatusKey);
        Assert.False(state.CanStart || state.CanResume);
    }

    [Fact]
    public void Ready_states_stay_separate_and_only_verified_or_resumable_states_expose_an_action()
    {
        var plan = Guid.NewGuid();
        var occurrence = Guid.NewGuid();
        var online = Context();

        var preparing = ReadyWorkoutState.Preparing();
        Assert.Equal(ReadyWorkoutKind.Preparing, preparing.Kind);
        Assert.False(preparing.CanStart || preparing.CanResume);
        Assert.True(preparing.IsReadOnly);

        var verified = ReadyWorkoutState.FromResolution(Resolution(plan, occurrence), online, true, Today, Zone);
        Assert.Equal(ReadyWorkoutKind.Verified, verified.Kind);
        Assert.True(verified.CanStart);
        Assert.False(verified.CanResume);
        Assert.Equal("StartSession", verified.PrimaryAction);

        var adapted = ReadyWorkoutState.FromResolution(
            Resolution(plan, occurrence, outcome: RollingPlanResolutionOutcome.Adapted), online, true, Today, Zone);
        Assert.Equal(ReadyWorkoutKind.Adapted, adapted.Kind);
        Assert.True(adapted.CanStart);
        Assert.False(adapted.CanResume);

        var blocked = ReadyWorkoutState.FromResolution(
            Resolution(plan, occurrence, nextAction: "ReviewSafety", requiresSafetyReview: true), online, true, Today, Zone);
        Assert.Equal(ReadyWorkoutKind.SafetyBlocked, blocked.Kind);
        Assert.False(blocked.CanStart || blocked.CanResume);
        Assert.Equal("ReviewSafety", blocked.PrimaryAction);

        var noFit = ReadyWorkoutState.FromResolution(
            Resolution(plan, null, outcome: RollingPlanResolutionOutcome.Unsolved, nextAction: "ViewConstraints",
                reasons: [RollingPlanReason.NoEligibleContent], occurrences: []), online, true, Today, Zone);
        Assert.Equal(ReadyWorkoutKind.NoFit, noFit.Kind);
        Assert.False(noFit.CanStart || noFit.CanResume);
        Assert.Equal("ReviewConstraints", noFit.PrimaryAction);

        var offline = ReadyWorkoutState.FromResolution(
            Resolution(plan, occurrence, retryable: true), Context(network: false), true, Today, Zone);
        Assert.Equal(ReadyWorkoutKind.UnverifiedOffline, offline.Kind);
        Assert.True(offline.IsOffline);
        Assert.True(offline.Retryable);
        Assert.False(offline.CanStart || offline.CanResume);
        Assert.Equal("Retry", offline.PrimaryAction);

        var failed = ReadyWorkoutState.TemporaryFailure(verified);
        Assert.Equal(ReadyWorkoutKind.ServiceFailure, failed.Kind);
        Assert.True(failed.Retryable);
        Assert.False(failed.CanStart || failed.CanResume);
        Assert.Equal("Retry", failed.PrimaryAction);

        var active = new RollingPlanSession(Guid.NewGuid(), occurrence, Guid.NewGuid(),
            DateTimeOffset.UtcNow.AddMinutes(10), 2);
        var returning = ReadyWorkoutState.FromResolution(
            Resolution(plan, occurrence, active: active), online, true, Today, Zone);
        Assert.Equal(ReadyWorkoutKind.Returning, returning.Kind);
        Assert.True(returning.CanResume);
        Assert.False(returning.CanStart);
        Assert.Equal("ResumeSession", returning.PrimaryAction);
        Assert.Equal(active.SessionId, returning.ActiveSessionId);

        var pending = ReadyWorkoutState.FromResolution(
            Resolution(plan, occurrence, pendingWriteId: Guid.NewGuid()), online, true, Today, Zone);
        Assert.Equal(ReadyWorkoutKind.PendingSync, pending.Kind);
        Assert.True(pending.Retryable);
        Assert.False(pending.CanStart || pending.CanResume);
        Assert.Equal("Retry", pending.PrimaryAction);

        var saved = ReadyWorkoutState.FromResolution(
            Resolution(plan, occurrence, occurrences: [Occurrence(occurrence, isStarted: true)]), online, true, Today, Zone);
        Assert.Equal(ReadyWorkoutKind.Completed, saved.Kind);
        Assert.False(saved.CanStart || saved.CanResume);
        Assert.Equal("ViewHistory", saved.PrimaryAction);

        var rest = ReadyWorkoutState.FromResolution(
            Resolution(plan, occurrence, outcome: RollingPlanResolutionOutcome.Rest, nextAction: "Rest",
                occurrences: [RestOccurrence(occurrence)]), online, true, Today, Zone);
        Assert.Equal(ReadyWorkoutKind.Rest, rest.Kind);
        Assert.False(rest.CanStart || rest.CanResume);
        Assert.Equal("Rest", rest.PrimaryAction);

        var startable = new[] { verified, adapted };
        var resumable = new[] { returning };
        Assert.All(startable, state => Assert.True(state.CanStart));
        Assert.All(resumable, state => Assert.True(state.CanResume));
        foreach (var state in new[] { preparing, blocked, noFit, offline, failed, pending, saved, rest })
            Assert.False(state.CanStart || state.CanResume, $"{state.Kind} must not expose Start or Resume.");
    }

    [Fact]
    public async Task Stale_result_after_account_switch_never_replaces_the_new_account_state()
    {
        var planA = Guid.NewGuid();
        var planB = Guid.NewGuid();
        var gate = new TaskCompletionSource<RollingPlanResolutionResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
        var currentAccount = Guid.NewGuid();
        var gateway = new SwitchGateway(call => call == 1
            ? gate.Task
            : Task.FromResult(Resolution(planB, Guid.NewGuid())));
        using var tracker = new ReadyWorkoutStateTracker(gateway, _ => Task.FromResult<Guid?>(currentAccount),
            () => Context());

        var staleLoad = tracker.LoadAsync();
        for (var i = 0; i < 100 && gateway.Calls < 1; i++)
            await Task.Delay(10);
        Assert.Equal(1, gateway.Calls);

        currentAccount = Guid.NewGuid();
        tracker.ResetForAccountChange();
        Assert.Equal(ReadyWorkoutKind.Preparing, tracker.State.Kind);

        var fresh = await tracker.LoadAsync();
        Assert.Equal(ReadyWorkoutKind.Verified, fresh.Kind);
        Assert.Equal(planB, fresh.PlanId);

        gate.SetResult(Resolution(planA, Guid.NewGuid()));
        await staleLoad;

        Assert.Equal(2, gateway.Calls);
        Assert.Equal(ReadyWorkoutKind.Verified, tracker.State.Kind);
        Assert.Equal(planB, tracker.State.PlanId);
    }

    internal static RollingPlanGatewayContext Context(bool network = true, bool restrictionsValid = true) =>
        new(network, "rolling-catalog-1", "rolling-evidence-1", restrictionsValid, 1, Zone);

    private static RollingPlanOccurrenceDto Occurrence(Guid id, bool isStarted = false) =>
        new(id, null, Today, null, null, "Strength", false, true, false, isStarted, false, "Scheduled", 3, "Keep",
            RollingPlanReason.PlanCurrent);

    private static RollingPlanOccurrenceDto RestOccurrence(Guid id) =>
        new(id, null, Today, null, null, "Rest", false, true, true, false, false, "Scheduled", null, "Keep",
            RollingPlanReason.ExplicitRest);

    [Theory]
    [InlineData(RollingSafetyCause.Injury, "ReviewSafety", "Workout_Ready_HoldInjury")]
    [InlineData(RollingSafetyCause.CheckInPain, "", "Workout_Ready_HoldPain")]
    [InlineData(RollingSafetyCause.PlanUpdate, "", "Workout_Ready_HoldPlanUpdate")]
    [InlineData(RollingSafetyCause.Offline, "", "Workout_Ready_HoldOffline")]
    public void A_safety_hold_names_its_cause_and_offers_only_a_way_out_that_works(string cause, string action,
        string sentence)
    {
        var state = ReadyWorkoutState.FromResolution(
            Resolution(Guid.NewGuid(), Guid.NewGuid(), nextAction: "ReviewSafety", requiresSafetyReview: true)
                with { SafetyCause = cause },
            RollingPlanUiCopy.Context(timeZoneId: Zone), true, Today, Zone);

        Assert.Equal(ReadyWorkoutKind.SafetyBlocked, state.Kind);
        Assert.Equal(action, state.PrimaryAction);
        Assert.Equal(MuscleCuties.UI.Services.Localization.UiTextCatalog.Get(sentence), state.StatusText);
    }

    internal static RollingPlanResolutionResponse Resolution(Guid planId, Guid? occurrenceId,
        string outcome = RollingPlanResolutionOutcome.Ready, string nextAction = "StartSession",
        bool retryable = false, bool requiresSafetyReview = false, RollingPlanSession? active = null,
        Guid? pendingWriteId = null, IReadOnlyList<string>? reasons = null,
        IReadOnlyList<RollingPlanOccurrenceDto>? occurrences = null) =>
        new(RollingPlanContract.Version, outcome, nextAction, reasons ?? [RollingPlanReason.PlanCurrent],
            retryable, planId, Guid.NewGuid(), 1, Today, Zone, null, null, pendingWriteId, null,
            RollingPlanDiagnosticCode.Resolved)
        {
            CatalogVersion = "rolling-catalog-1",
            EvidenceFingerprint = "rolling-evidence-1",
            IsReadOnly = true,
            RequiresSafetyReview = requiresSafetyReview,
            Occurrences = occurrences ?? (occurrenceId is null ? [] : [Occurrence(occurrenceId.Value)]),
            ActiveSession = active
        };

    internal sealed class SwitchGateway(Func<int, Task<RollingPlanResolutionResponse>> answer) : IRollingPlanGateway
    {
        private int _calls;
        public int Calls => Volatile.Read(ref _calls);

        public Task<RollingPlanResolutionResponse> ResolveOrLoadCachedAsync(Guid accountId,
            ResolveWorkoutPlanRequest request, RollingPlanGatewayContext context,
            CancellationToken cancellationToken = default) =>
            answer(Interlocked.Increment(ref _calls));

        public Task<RollingPlanResolutionResponse> ResolveAsync(Guid accountId, ResolveWorkoutPlanRequest request,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<RollingPlanResolutionResponse> AdjustOccurrenceAsync(Guid accountId,
            ResolveWorkoutPlanRequest request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }
}
