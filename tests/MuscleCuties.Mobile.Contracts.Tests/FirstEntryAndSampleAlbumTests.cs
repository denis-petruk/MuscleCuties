using MuscleCuties.UI.Services.Privacy;
using MuscleCuties.UI.ViewModels.Dashboard;
using MuscleCuties.UI.ViewModels.Profile;
using MuscleCuties.UseCases.Features.Cycle.Contracts;
using MuscleCuties.UseCases.Features.Cycle.Overview;
using MuscleCuties.UseCases.Features.Dashboard.CheckIn.Contracts;
using MuscleCuties.UseCases.Features.Dashboard.Overview.Contracts;
using MuscleCuties.UseCases.Features.Profile.PhotoVault;
using Xunit;

namespace MuscleCuties.Mobile.Contracts.Tests;

/// <summary>S45 first entry and B38 sample album: empty-state rules.</summary>
public sealed class FirstEntryAndSampleAlbumTests
{
    private static async Task<DashboardViewModel> LoadAsync(DashboardOverviewResponse summary, FirstEntryOffer? offer = null)
    {
        offer ??= Armed();
        var vm = new DashboardViewModel(
            new Stub(summary),
            new AdaptivePhaseContextTests.NoopInjuryUseCase(),
            new AdaptivePhaseContextTests.NoopDailyCheckInUseCase(),
            new CyclePhaseProjectionUseCase(),
            new AdaptivePhaseContextTests.NoopProfileUnitsUseCase(),
            () => Task.CompletedTask,
            () => Task.CompletedTask,
            _ => Task.CompletedTask,
            () => Task.CompletedTask,
            () => { },
            firstEntryOffer: offer);
        await vm.LoadDataCommand.ExecuteAsync(null);
        return vm;
    }

    [Fact]
    public async Task FirstEntryShowsOnlyWithNoCheckInAndNoTrendAndNeverBeforeData()
    {
        var empty = AdaptivePhaseContextTests.DashboardSummary("Luteal") with
        {
            TodayReadiness = null, TrendPoints = []
        };
        var vm = await LoadAsync(empty);
        Assert.True(vm.ShowFirstEntry);
        vm.DismissFirstEntryCommand.Execute(null);
        Assert.False(vm.ShowFirstEntry);

        var today = empty with { TodayReadiness = new TodayReadinessCheckInDto("Available", 70m, "Good", 4, 3, 2) };
        Assert.False((await LoadAsync(today)).ShowFirstEntry);

        var history = empty with
        {
            TrendPoints = [new DashboardTrendPointDto(new DateOnly(2026, 12, 1), null, 60)]
        };
        Assert.False((await LoadAsync(history)).ShowFirstEntry);

        var notLoaded = new DashboardViewModel(
            new Stub(empty),
            new AdaptivePhaseContextTests.NoopInjuryUseCase(),
            new AdaptivePhaseContextTests.NoopDailyCheckInUseCase(),
            new CyclePhaseProjectionUseCase(),
            new AdaptivePhaseContextTests.NoopProfileUnitsUseCase(),
            () => Task.CompletedTask, () => Task.CompletedTask, _ => Task.CompletedTask,
            () => Task.CompletedTask, () => { }, firstEntryOffer: Armed());
        Assert.False(notLoaded.ShowFirstEntry);
    }

    [Fact]
    public async Task FirstEntryIsOfferedOnceAfterSignUpAndNeverAgainOnALaterLaunch()
    {
        var empty = AdaptivePhaseContextTests.DashboardSummary("Luteal") with
        {
            TodayReadiness = null, TrendPoints = []
        };
        var stored = false;
        FirstEntryOffer Launch() => new(() => stored, value => stored = value);

        // An account that did not just sign up never sees it.
        Assert.False((await LoadAsync(empty, Launch())).ShowFirstEntry);

        Launch().Arm();
        var first = await LoadAsync(empty, Launch());
        Assert.True(first.ShowFirstEntry);
        // The covered page leaves the accessibility tree with its content, header included.
        Assert.False(first.ShowTodayBody || first.ShowTodayGreetingHeader);

        // The app is closed without any dismissal: the next launch opens on Today.
        Assert.False((await LoadAsync(empty, Launch())).ShowFirstEntry);

        // Dismissed, then refreshed in the same launch: Today stays uncovered.
        first.DismissFirstEntryCommand.Execute(null);
        Assert.True(first.ShowTodayBody);
        await first.RefreshCommand.ExecuteAsync(null);
        Assert.False(first.ShowFirstEntry);
    }

    [Fact]
    public async Task ACheckInMadeBeforeTheOfferWithdrawsIt()
    {
        var stored = true;
        var done = AdaptivePhaseContextTests.DashboardSummary("Luteal") with
        {
            TodayReadiness = new TodayReadinessCheckInDto("Available", 70m, "Good", 4, 3, 2), TrendPoints = []
        };

        Assert.False((await LoadAsync(done, new FirstEntryOffer(() => stored, value => stored = value))).ShowFirstEntry);
        Assert.False(stored);
    }

    private static FirstEntryOffer Armed()
    {
        var pending = true;
        return new FirstEntryOffer(() => pending, value => pending = value);
    }

    [Fact]
    public async Task SampleAlbumOpensOnlyWhenEmptyAndWritesNothing()
    {
        var source = new CountingVault();
        var vm = new PhotoJourneyVaultViewModel(source, () => Task.CompletedTask,
            new PhotoLock(new PhotoLockTests.FakeAuthenticator(), new PhotoLockTests.FakeStorage(),
                _ => Task.FromResult(1)), () => 0);
        vm.OpenSampleAlbumCommand.Execute(null);
        Assert.False(vm.IsSampleAlbumVisible);

        vm.IsEmpty = true;
        vm.OpenSampleAlbumCommand.Execute(null);
        Assert.True(vm.IsSampleAlbumVisible);
        Assert.Equal(4, vm.SampleTileLabels.Count);
        Assert.Empty(vm.Photos);
        vm.CloseSampleAlbumCommand.Execute(null);
        Assert.False(vm.IsSampleAlbumVisible);
        Assert.Equal(0, source.Writes);
    }

    private sealed class Stub(DashboardOverviewResponse summary) : IDashboardOverviewUseCase
    {
        public Task<DashboardOverviewResponse> LoadAsync(DashboardOverviewRequest request, CancellationToken ct = default) =>
            Task.FromResult(summary);
        public Task<DashboardCalendarResponse> LoadCalendarAsync(DashboardCalendarRequest request, CancellationToken ct = default) =>
            throw new NotSupportedException();
    }

    private sealed class CountingVault : IPhotoVaultUseCase
    {
        public int Writes { get; private set; }
        public Task<bool> AddAsync(AddPhotoVaultEntryRequest request, CancellationToken cancellationToken = default)
        { Writes++; return Task.FromResult(true); }
        public Task<PhotoVaultLoadResult> LoadAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new PhotoVaultLoadResult(CyclePhaseDto.Unknown, []));
        public Task<PhotoComparisonResult?> CompareAsync(int firstEntryId, int secondEntryId, CancellationToken cancellationToken = default) =>
            Task.FromResult<PhotoComparisonResult?>(null);
        public Task<bool> DeleteAsync(int entryId, CancellationToken cancellationToken = default)
        { Writes++; return Task.FromResult(true); }
    }
}
