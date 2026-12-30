using CommunityToolkit.Mvvm.Input;
using MuscleCuties.UI.Services.Profile;
using MuscleCuties.UI.ViewModels.Common;
using MuscleCuties.UI.ViewModels.Profile;
using MuscleCuties.UseCases.Features.Caching;
using MuscleCuties.UseCases.Features.Cycle.Contracts;
using MuscleCuties.UseCases.Features.Profile.Overview;
using MuscleCuties.UseCases.Features.Profile.UnitsDisplay;
using MuscleCuties.UseCases.Features.Profile.UnitsDisplay.Contracts;
using MuscleCuties.Core.Models.Enums.Users;
using Xunit;

namespace MuscleCuties.Mobile.Contracts.Tests;

/// <summary>What a page shows the first time it is opened: the saved copy at once, or its own layout with dashes; never
/// a cover, and Retry only when there is nothing to show.</summary>
public sealed class FirstOpenPageTests
{
    private static readonly Guid Account = Guid.Parse("77777777-7777-7777-7777-777777777777");
    private static readonly ScreenSnapshotKey ProfileKey = new("profile-tab", null, null, 1);

    [Fact]
    public async Task ProfileTabShowsItsSavedCopyBeforeTheServerAnswersAndNeverStoresPhotoPaths()
    {
        using var rig = new CacheRig();
        await rig.Cache.ActivateAccountAsync(Account);
        var source = new ProfileSource { Next = Task.FromResult(Overview("Saved")) };
        await Profile(rig, source).LoadDataCommand.ExecuteAsync(null);

        var stored = await rig.Cache.LoadScreenSnapshotAsync<ProfileOverviewDto>(Account, ProfileKey);
        Assert.NotNull(stored);
        Assert.Equal(string.Empty, stored.Payload.LatestVaultPhotoPath);
        Assert.Equal(string.Empty, stored.Payload.ProfileImagePath);

        var answer = new TaskCompletionSource<ProfileOverviewDto>(TaskCreationOptions.RunContinuationsAsynchronously);
        source.Next = answer.Task;
        var opened = Profile(rig, source);
        var load = opened.LoadDataCommand.ExecuteAsync(null);
        await WaitUntilAsync(() => opened.HasProfileContent);
        Assert.Equal("Saved", opened.Name);
        Assert.False(opened.IsPageLoading);

        answer.SetResult(Overview("Fresh"));
        await load;
        Assert.Equal("Fresh", opened.Name);
    }

    [Fact]
    public async Task ProfileTabKeepsItsCopyOfflineAndOffersRetryOnlyWithoutOne()
    {
        using var rig = new CacheRig();
        await rig.Cache.ActivateAccountAsync(Account);
        var source = new ProfileSource { Next = Task.FromException<ProfileOverviewDto>(new HttpRequestException("offline")) };
        var empty = Profile(rig, source);
        await empty.LoadDataCommand.ExecuteAsync(null);
        Assert.False(empty.HasProfileContent);
        Assert.True(empty.IsLoadError);

        source.Next = Task.FromResult(Overview("Saved"));
        await Profile(rig, source).LoadDataCommand.ExecuteAsync(null);
        source.Next = Task.FromException<ProfileOverviewDto>(new HttpRequestException("offline"));
        var withCopy = Profile(rig, source);
        await withCopy.LoadDataCommand.ExecuteAsync(null);
        Assert.Equal("Saved", withCopy.Name);
        Assert.True(withCopy.HasProfileContent);
    }

    [Fact]
    public async Task UnitsPageHoldsItsFormWithoutACopyAndReleasesItWhenTheAnswerArrives()
    {
        using var rig = new CacheRig();
        await rig.Cache.ActivateAccountAsync(Account);
        var answer = new TaskCompletionSource<LoadProfileUnitsResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var page = new ProfileUnitsDisplayViewModel(new Units(() => answer.Task), () => Task.CompletedTask,
            snapshotCache: rig.Cache, timeProvider: rig.Clock, accountIdProvider: _ => Task.FromResult<Guid?>(Account));
        var raised = new List<string?>();
        page.PropertyChanged += (_, args) => raised.Add(args.PropertyName);

        var load = page.LoadDataCommand.ExecuteAsync(null);
        Assert.True(((IPageLoadAware)page).IsContentPending);
        Assert.False(page.IsWeightMetric || page.IsWeightImperial);
        Assert.False(page.CanSave);

        answer.SetResult(new LoadProfileUnitsResult(new ProfileUnitsResponse(true, "kg", "g", "cm", "km", "kcal"),
            ProfileUnitsError.None));
        await load;
        Assert.False(((IPageLoadAware)page).IsContentPending);
        Assert.Contains(nameof(IPageLoadAware.IsContentPending), raised);
        Assert.True(page.IsWeightMetric && page.CanSave);
    }

    [Theory]
    [InlineData(true, false, false, true, false)]   // first load: the form waits, nothing covers the page
    [InlineData(true, true, false, true, true)]     // failed with nothing to show: one card with Retry
    [InlineData(false, true, true, false, false)]   // failed behind content: the page says so itself
    [InlineData(false, false, false, false, false)] // content on screen
    public void ThePageStateNeverAsksForACover(bool pending, bool error, bool suppress, bool holds, bool shows)
    {
        var state = PageFirstLoadState.For(new Page(pending, error), suppress);
        Assert.Equal(holds, state.HoldsForm);
        Assert.Equal(shows, state.ShowsError);
    }

    private static ProfileViewModel Profile(CacheRig rig, ProfileSource source) =>
        new(source, new NoRefresh(), () => Task.CompletedTask, snapshotCache: rig.Cache, timeProvider: rig.Clock,
            accountIdProvider: _ => Task.FromResult<Guid?>(Account));

    private static ProfileOverviewDto Overview(string name) => new(
        "synthetic@example.invalid", null, name, UserGoal.MaintainHealth, default,
        28, "avatar.jpg", "Metric", "kg", "cm", 3, 1, 1, 1,
        CyclePhaseDto.Unknown, 1, null, 0, 1, "photo.jpg");

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        for (var waited = 0; !condition(); waited += 10)
        {
            if (waited > 3000) throw new TimeoutException("The condition was not met.");
            await Task.Delay(10);
        }
    }

    [Fact]
    public async Task AStalledLoadLosesTheGateAndAFailedOneIsNotFresh()
    {
        using var gate = new AppPageLoadGate(TimeSpan.FromMinutes(2), TimeSpan.FromMilliseconds(40));
        var page = new Page(pending: false, error: false);
        var never = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stalled = gate.RunAsync(() => never.Task, page);
        var loads = 0;
        Task Load() { loads++; return Task.CompletedTask; }

        await gate.RunAsync(Load, page).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(1, loads);

        never.SetException(new HttpRequestException("late"));
        await stalled;
        Assert.False(page.IsLoadError);
        await gate.RunAsync(Load, page);
        Assert.Equal(1, loads);

        await gate.RunAsync(() => { gate.KeepStale(); return Task.CompletedTask; }, page, force: true);
        await gate.RunAsync(Load, page);
        Assert.Equal(2, loads);
    }

    private sealed class ProfileSource : IProfileOverviewUseCase
    {
        public required Task<ProfileOverviewDto> Next { get; set; }
        public Task<ProfileOverviewDto> LoadAsync(CancellationToken cancellationToken = default) => Next;
        public Task LogoutAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<string?> UpdateProfileImageAsync(string? imagePath, CancellationToken cancellationToken = default) =>
            Task.FromResult(imagePath);
        public Task<ProfilePurgeResult> PurgeCurrentAccountAsync(ConfirmedAccountDeletion confirmation, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private sealed class NoRefresh : IProfileRefreshNotifier
    {
        public void InvalidateAll() { }
        public void InvalidateWorkoutAndDashboard() { }
        public void InvalidateDashboard() { }
    }

    private sealed class Units(Func<Task<LoadProfileUnitsResult>> load) : IProfileUnitsUseCase
    {
        public Task<LoadProfileUnitsResult> LoadAsync(CancellationToken cancellationToken = default) => load();
        public Task<SaveProfileUnitsResult> SaveAsync(SaveProfileUnitsRequest request,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private sealed class Page(bool pending, bool error) : IPageLoadAware
    {
        public AsyncRelayCommand LoadDataCommand { get; } = new(() => Task.CompletedTask);
        public bool IsPageLoading => pending;
        public bool IsLoadError { get; set; } = error;
    }
}
