using System.Globalization;
using MuscleCuties.UI.ViewModels.Dashboard;
using MuscleCuties.UI.ViewModels.Workout;
using MuscleCuties.UseCases.Features.Caching;
using MuscleCuties.UseCases.Features.Cycle.Overview;
using MuscleCuties.UseCases.Features.Dashboard.Overview.Contracts;
using MuscleCuties.UseCases.Features.Profile.UnitsDisplay;
using MuscleCuties.UseCases.Features.Profile.UnitsDisplay.Contracts;
using MuscleCuties.UseCases.Features.Workout.Planning.Contracts;
using Xunit;

namespace MuscleCuties.Mobile.Contracts.Tests;

/// <summary>The dashboard paints its saved copy first, fetches units and overview in parallel, keeps the content when
/// the network is down, and shows the error state only when there is nothing to show.</summary>
public sealed class DashboardSnapshotTests
{
    private static readonly Guid Account = Guid.Parse("33333333-3333-3333-3333-333333333333");

    [Fact]
    public async Task SavedCopyPaintsBeforeTheServerAnswers()
    {
        using var rig = TodayRig();
        await rig.Cache.ActivateAccountAsync(Account);
        await rig.SaveAsync(Account, TodayKey(), Snapshot("Saved name"));
        var answer = Gate<DashboardOverviewResponse>();
        var viewModel = Build(rig, new GatedOverview(() => answer.Task));

        var load = viewModel.LoadDataCommand.ExecuteAsync(null);
        await WaitUntilAsync(() => viewModel.HasDashboardContent);

        Assert.Equal("Saved name", viewModel.DisplayName);
        Assert.False(viewModel.IsPageLoading);
        Assert.False(viewModel.IsInitialLoadPending);

        answer.SetResult(Summary("Fresh name"));
        await load;
        Assert.Equal("Fresh name", viewModel.DisplayName);
    }

    [Fact]
    public async Task UnitsAndOverviewAreRequestedTogether()
    {
        using var rig = TodayRig();
        await rig.Cache.ActivateAccountAsync(Account);
        var overviewAnswer = Gate<DashboardOverviewResponse>();
        var unitsAnswer = Gate<LoadProfileUnitsResult>();
        var overviewStarted = false;
        var unitsStarted = false;
        var viewModel = Build(rig,
            new GatedOverview(() => { overviewStarted = true; return overviewAnswer.Task; }),
            new GatedUnits(() => { unitsStarted = true; return unitsAnswer.Task; }));

        var load = viewModel.LoadDataCommand.ExecuteAsync(null);
        await WaitUntilAsync(() => overviewStarted && unitsStarted);

        Assert.True(overviewStarted && unitsStarted, "Both calls must be in flight before either answers.");
        overviewAnswer.SetResult(Summary("Fresh name"));
        unitsAnswer.SetResult(new LoadProfileUnitsResult(null, ProfileUnitsError.None));
        await load;
        Assert.Equal("Fresh name", viewModel.DisplayName);
    }

    [Fact]
    public async Task OfflineKeepsSavedContentWithoutAnError()
    {
        using var rig = TodayRig();
        await rig.Cache.ActivateAccountAsync(Account);
        await rig.SaveAsync(Account, TodayKey(), Snapshot("Saved name"));
        var viewModel = Build(rig, new FailingOverview(new HttpRequestException("offline")));

        await viewModel.LoadDataCommand.ExecuteAsync(null);

        Assert.True(viewModel.HasDashboardContent);
        Assert.False(viewModel.IsLoadError);
        Assert.Equal("Saved name", viewModel.DisplayName);
        Assert.True(viewModel.IsOfflineNoteVisible);
    }

    [Fact]
    public async Task OfflineNoteClearsWhenTheRefreshSucceeds()
    {
        using var rig = TodayRig();
        await rig.Cache.ActivateAccountAsync(Account);
        await rig.SaveAsync(Account, TodayKey(), Snapshot("Saved name"));
        var viewModel = Build(rig, new FailingOverview(new HttpRequestException("offline")));
        await viewModel.LoadDataCommand.ExecuteAsync(null);
        Assert.True(viewModel.IsOfflineNoteVisible);

        var fresh = Build(rig, new GatedOverview(() => Task.FromResult(Summary("Fresh name"))));
        await fresh.LoadDataCommand.ExecuteAsync(null);

        Assert.False(fresh.IsOfflineNoteVisible);
        Assert.Equal("Fresh name", fresh.DisplayName);
    }

    [Fact]
    public async Task FirstRunEndsTheLaunchHoldAtTheLimitButKeepsPendingPresentation()
    {
        using var rig = TodayRig();
        await rig.Cache.ActivateAccountAsync(Account);
        var answer = Gate<DashboardOverviewResponse>();
        var viewModel = Build(rig, new GatedOverview(() => answer.Task));

        await viewModel.HoldForFirstContentAsync(TimeSpan.FromMilliseconds(100));

        Assert.False(viewModel.HasDashboardContent);
        Assert.True(viewModel.IsInitialLoadPending);
        Assert.False(viewModel.ShowTodayBody);
        Assert.False(viewModel.ShowTodayGreetingHeader);

        answer.SetResult(Summary("Fresh name"));
        await WaitUntilAsync(() => viewModel.HasDashboardContent);
        Assert.Equal("Fresh name", viewModel.DisplayName);
        Assert.False(viewModel.IsInitialLoadPending);
        Assert.True(viewModel.ShowTodayBody);
    }

    [Fact]
    public async Task DelayedFirstLoadFailureReplacesPendingPresentationWithRecovery()
    {
        using var rig = TodayRig();
        await rig.Cache.ActivateAccountAsync(Account);
        var answer = Gate<DashboardOverviewResponse>();
        var viewModel = Build(rig, new GatedOverview(() => answer.Task));

        await viewModel.HoldForFirstContentAsync(TimeSpan.FromMilliseconds(100));
        Assert.True(viewModel.IsInitialLoadPending);
        Assert.False(viewModel.ShowTodayBody);

        answer.SetException(new HttpRequestException("offline"));
        await WaitUntilAsync(() => viewModel.IsLoadError);

        Assert.False(viewModel.IsInitialLoadPending);
        Assert.True(viewModel.ShowTodayBody);
        Assert.True(viewModel.IsPlanUnavailable);
        Assert.True(viewModel.HasTodayRetryAction);
    }

    [Fact]
    public async Task LateFirstLoadFromDetachedAccountCannotReplacePendingPresentation()
    {
        using var rig = TodayRig();
        await rig.Cache.ActivateAccountAsync(Account);
        var answer = Gate<DashboardOverviewResponse>();
        var started = false;
        var viewModel = Build(rig, new GatedOverview(() => { started = true; return answer.Task; }));
        var load = viewModel.LoadDataCommand.ExecuteAsync(null);
        await WaitUntilAsync(() => started);

        viewModel.ResetCheckInForAccountChange();
        await rig.Cache.ActivateAccountAsync(Guid.NewGuid());
        answer.SetResult(Summary("Previous account"));
        await load;

        Assert.False(viewModel.HasDashboardContent);
        Assert.True(viewModel.IsInitialLoadPending);
        Assert.False(viewModel.ShowTodayBody);
        Assert.NotEqual("Previous account", viewModel.DisplayName);
    }

    [Fact]
    public async Task LaunchHoldReturnsAsSoonAsTheFirstContentArrives()
    {
        using var rig = TodayRig();
        await rig.Cache.ActivateAccountAsync(Account);
        var viewModel = Build(rig, new GatedOverview(() => Task.FromResult(Summary("Fresh name"))));

        var started = DateTime.UtcNow;
        await viewModel.HoldForFirstContentAsync(TimeSpan.FromSeconds(10));

        Assert.True(viewModel.HasDashboardContent);
        Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task LaunchHoldEndsWithTheSavedCopyWhileTheServerIsStillSilent()
    {
        using var rig = TodayRig();
        await rig.Cache.ActivateAccountAsync(Account);
        await rig.SaveAsync(Account, TodayKey(), Snapshot("Saved name"));
        // A cold start: a new process, no account active in memory, no network answer yet.
        using var restarted = rig.Restart();
        var answer = Gate<DashboardOverviewResponse>();
        var viewModel = Build(rig, new GatedOverview(() => answer.Task), cache: restarted);

        var hold = viewModel.HoldForFirstContentAsync(TimeSpan.FromSeconds(30));
        await hold.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.True(viewModel.HasDashboardContent);
        Assert.Equal("Saved name", viewModel.DisplayName);
        Assert.True(viewModel.ShowTodayPrimaryScreen || viewModel.ShowTodayRestScreen || viewModel.IsWorkoutOnHold);
        answer.SetResult(Summary("Fresh name"));
    }

    [Fact]
    public async Task WithoutACopyTodayShowsItsOwnLayoutWithDashes()
    {
        using var rig = TodayRig();
        await rig.Cache.ActivateAccountAsync(Account);
        var answer = Gate<DashboardOverviewResponse>();
        var viewModel = Build(rig, new GatedOverview(() => answer.Task));

        var load = viewModel.LoadDataCommand.ExecuteAsync(null);

        Assert.True(viewModel.ShowTodayPrimaryScreen);
        Assert.False(viewModel.ShowFirstEntry);
        var unknown = viewModel.TodayUnknownValue;
        Assert.Equal(unknown, viewModel.TodaySessionTitle);
        Assert.Equal(unknown, viewModel.TodayDurationText);
        Assert.Equal(unknown, viewModel.TodayIntensityText);
        Assert.Equal(unknown, viewModel.ReadyPrimaryActionText);

        answer.SetResult(Summary("Fresh name"));
        await load;
        Assert.NotEqual(unknown, viewModel.ReadyPrimaryActionText);
    }

    [Fact]
    public async Task ACopySavedAfterThePlanAnsweredRestoresTheSameToday()
    {
        using var rig = TodayRig();
        await rig.Cache.ActivateAccountAsync(Account);
        var review = FlatBloomStateContractTests.Resolution(Guid.NewGuid(), Guid.NewGuid(),
            nextAction: "ReviewSafety", requiresSafetyReview: true);
        var before = Build(rig, new GatedOverview(() => Task.FromResult(RestTagged("Name"))), plan: _ => Task.FromResult(review));
        await before.LoadDataCommand.ExecuteAsync(null);
        Assert.Equal(ReadyWorkoutKind.SafetyBlocked, before.ReadyWorkout.Kind);

        using var restarted = rig.Restart();
        var answer = Gate<DashboardOverviewResponse>();
        var plan = Gate<RollingPlanResolutionResponse>();
        var after = Build(rig, new GatedOverview(() => answer.Task), cache: restarted, plan: _ => plan.Task);
        var load = after.LoadDataCommand.ExecuteAsync(null);
        await WaitUntilAsync(() => after.HasDashboardContent);

        Assert.Equal(Visible(before), Visible(after));
        Assert.False(after.ShowTodayRestScreen);

        answer.SetResult(RestTagged("Name"));
        plan.SetResult(review);
        await load;
        Assert.Equal(Visible(before), Visible(after));
    }

    [Fact]
    public async Task AnUnconfirmedRestTagShowsTheNeutralLayoutNotARestDay()
    {
        using var rig = TodayRig();
        await rig.Cache.ActivateAccountAsync(Account);
        await rig.SaveAsync(Account, TodayKey(), new DashboardSnapshot(RestTagged("Saved name"), true, true));
        var plan = Gate<RollingPlanResolutionResponse>();
        var viewModel = Build(rig, new GatedOverview(() => Task.FromResult(RestTagged("Saved name"))), plan: _ => plan.Task);

        var load = viewModel.LoadDataCommand.ExecuteAsync(null);
        await WaitUntilAsync(() => viewModel.HasDashboardContent);

        Assert.False(viewModel.IsRestDay);
        Assert.False(viewModel.ShowTodayRestScreen);
        Assert.True(viewModel.ShowTodayPrimaryScreen);
        Assert.Equal(viewModel.TodayUnknownValue, viewModel.TodaySessionTitle);
        Assert.Equal(viewModel.TodayUnknownValue, viewModel.ReadyPrimaryActionText);

        plan.SetResult(FlatBloomStateContractTests.Resolution(Guid.NewGuid(), Guid.NewGuid(),
            nextAction: "ReviewSafety", requiresSafetyReview: true));
        await load;
    }

    [Fact]
    public async Task ThePlanStateIsAskedForTogetherWithTheOverviewAndShownInOneUpdate()
    {
        using var rig = TodayRig();
        await rig.Cache.ActivateAccountAsync(Account);
        var answer = Gate<DashboardOverviewResponse>();
        var plan = Gate<RollingPlanResolutionResponse>();
        var planAsked = false;
        var viewModel = Build(rig, new GatedOverview(() => answer.Task),
            plan: _ => { planAsked = true; return plan.Task; });

        var load = viewModel.LoadDataCommand.ExecuteAsync(null);
        await WaitUntilAsync(() => planAsked);
        Assert.False(answer.Task.IsCompleted);

        answer.SetResult(RestTagged("Fresh name"));
        await Task.Delay(50);
        Assert.False(viewModel.HasDashboardContent);
        plan.SetResult(FlatBloomStateContractTests.Resolution(Guid.NewGuid(), Guid.NewGuid(),
            nextAction: "ReviewSafety", requiresSafetyReview: true));
        await load;

        Assert.True(viewModel.HasDashboardContent);
        Assert.Equal(ReadyWorkoutKind.SafetyBlocked, viewModel.ReadyWorkout.Kind);
    }

    [Fact]
    public void FirstContentLimitIsAboutOneAndAHalfSeconds()
    {
        Assert.Equal(TimeSpan.FromMilliseconds(1500), DashboardViewModel.FirstContentLimit);
    }

    [Fact]
    public async Task OfflineWithoutSavedContentShowsTheErrorState()
    {
        using var rig = TodayRig();
        await rig.Cache.ActivateAccountAsync(Account);
        var viewModel = Build(rig, new FailingOverview(new HttpRequestException("offline")));

        await viewModel.LoadDataCommand.ExecuteAsync(null);

        Assert.False(viewModel.HasDashboardContent);
        Assert.True(viewModel.IsLoadError);
    }

    [Fact]
    public void ComparerTreatsEqualContentAsUnchangedWhateverTheArrayInstances()
    {
        var comparer = new DashboardSnapshotComparer();

        Assert.True(comparer.Equals(Snapshot("Same"), Snapshot("Same")));
        Assert.False(comparer.Equals(Snapshot("Same"), Snapshot("Other")));
        Assert.False(comparer.Equals(Snapshot("Same", units: true), Snapshot("Same", units: false)));
    }

    // The page asks for the real today, so the rig's clock (which counts days in UTC) stands at noon of that day.
    private static CacheRig TodayRig()
    {
        var rig = new CacheRig();
        rig.Clock.Utc = new DateTimeOffset(DateOnly.FromDateTime(DateTime.Today), new TimeOnly(12, 0), TimeSpan.Zero);
        return rig;
    }

    private static ScreenSnapshotKey TodayKey() =>
        new("dashboard", DateOnly.FromDateTime(DateTime.Today), CultureInfo.CurrentUICulture.Name, 1);

    private static DashboardSnapshot Snapshot(string name, bool units = true) =>
        new(Summary(name), units, units);

    private static DashboardOverviewResponse Summary(string name) =>
        AdaptivePhaseContextTests.DashboardSummary("Luteal", displayName: name);

    private static DashboardOverviewResponse RestTagged(string name) => Summary(name) with { WorkoutActivityTag = "REST" };

    private static string Visible(DashboardViewModel page) => string.Join("|", page.ReadyWorkout.Kind,
        page.ShowTodayRestScreen, page.ShowTodayPrimaryScreen, page.IsPlanUnavailable, page.IsWorkoutOnHold,
        page.TodaySessionTitle, page.ReadyStatusText, page.ReadyPrimaryActionText, page.ReadyIsCaution, page.TodayDurationText,
        page.HasTodayReadinessRecord, page.DisplayName, page.TodayCaloriesValueText);

    private static TaskCompletionSource<T> Gate<T>() =>
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    private static DashboardViewModel Build(CacheRig rig, IDashboardOverviewUseCase overview,
        IProfileUnitsUseCase? units = null, ILocalCacheService? cache = null,
        Func<int, Task<RollingPlanResolutionResponse>>? plan = null) =>
        new(overview,
            new AdaptivePhaseContextTests.NoopInjuryUseCase(),
            new AdaptivePhaseContextTests.NoopDailyCheckInUseCase(),
            new CyclePhaseProjectionUseCase(),
            units ?? new AdaptivePhaseContextTests.NoopProfileUnitsUseCase(),
            () => Task.CompletedTask,
            () => Task.CompletedTask,
            _ => Task.CompletedTask,
            () => Task.CompletedTask,
            () => { },
            rollingGateway: plan is null ? null : new FlatBloomStateContractTests.SwitchGateway(plan),
            rollingAccountIdProvider: _ => Task.FromResult<Guid?>(Account),
            snapshotCache: cache ?? rig.Cache,
            timeProvider: rig.Clock);

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        for (var waited = 0; !condition(); waited += 10)
        {
            if (waited > 3000)
                throw new TimeoutException("The condition was not met.");
            await Task.Delay(10);
        }
    }

    private sealed class GatedOverview(Func<Task<DashboardOverviewResponse>> load) : IDashboardOverviewUseCase
    {
        public Task<DashboardOverviewResponse> LoadAsync(DashboardOverviewRequest request, CancellationToken ct = default) =>
            load();

        public Task<DashboardCalendarResponse> LoadCalendarAsync(DashboardCalendarRequest request, CancellationToken ct = default) =>
            throw new NotSupportedException();
    }

    private sealed class FailingOverview(Exception failure) : IDashboardOverviewUseCase
    {
        public Task<DashboardOverviewResponse> LoadAsync(DashboardOverviewRequest request, CancellationToken ct = default) =>
            Task.FromException<DashboardOverviewResponse>(failure);

        public Task<DashboardCalendarResponse> LoadCalendarAsync(DashboardCalendarRequest request, CancellationToken ct = default) =>
            throw new NotSupportedException();
    }

    private sealed class GatedUnits(Func<Task<LoadProfileUnitsResult>> load) : IProfileUnitsUseCase
    {
        public Task<LoadProfileUnitsResult> LoadAsync(CancellationToken cancellationToken = default) => load();

        public Task<SaveProfileUnitsResult> SaveAsync(SaveProfileUnitsRequest request,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
