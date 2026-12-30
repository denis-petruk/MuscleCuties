using MuscleCuties.UI.Services.Privacy;
using MuscleCuties.UI.ViewModels.Profile;
using MuscleCuties.UseCases.Features.Caching;
using MuscleCuties.UseCases.Features.Cycle.Contracts;
using MuscleCuties.UseCases.Features.Profile.PhotoVault;
using Xunit;

namespace MuscleCuties.Mobile.Contracts.Tests;

/// <summary>The vault paints its saved frame (counts and dates) once unlocked, without a cover and without any picture
/// path in the copy; the server answer then brings the pictures.</summary>
public sealed class PhotoVaultFrameSnapshotTests
{
    private static readonly Guid Account = Guid.Parse("66666666-6666-6666-6666-666666666666");
    private static readonly ScreenSnapshotKey Key = new("profile-photo-vault", null, null, 1);
    private static readonly DateTime Day1 = new(2026, 12, 1);
    private static readonly DateTime Day2 = new(2026, 12, 8);

    [Fact]
    public async Task SavedFrameShowsCountsAndDatesBeforeTheServerAnswersWithoutACover()
    {
        using var rig = new CacheRig();
        await rig.Cache.ActivateAccountAsync(Account);
        await rig.SaveAsync(Account, Key, Frame(Day1, Day2));
        var vault = new GatedVault();
        var viewModel = Build(rig, vault);

        var enter = viewModel.EnterAsync();
        await WaitUntilAsync(() => viewModel.TotalPhotosCount == 2);

        Assert.False(viewModel.IsPageLoading);
        Assert.Equal(Day1, viewModel.Photos[0].Date);
        Assert.Equal(string.Empty, viewModel.Photos[0].ImagePath);

        vault.Answer.SetResult(Server(Day1, Day2));
        await enter;
        Assert.False(viewModel.IsPageLoading);
        Assert.Equal("https://example.test/one.jpg", viewModel.Photos[0].ImagePath);
    }

    [Fact]
    public async Task WithoutASavedFrameTheCoverStaysUntilTheServerAnswers()
    {
        using var rig = new CacheRig();
        await rig.Cache.ActivateAccountAsync(Account);
        var vault = new GatedVault();
        var viewModel = Build(rig, vault);

        var enter = viewModel.EnterAsync();
        await WaitUntilAsync(() => vault.LoadCalls == 1);

        Assert.True(viewModel.IsPageLoading);

        vault.Answer.SetResult(Server(Day1));
        await enter;
        Assert.False(viewModel.IsPageLoading);
        Assert.Equal(1, viewModel.TotalPhotosCount);
    }

    [Fact]
    public async Task OfflineWithASavedFrameKeepsItWithoutAnError()
    {
        using var rig = new CacheRig();
        await rig.Cache.ActivateAccountAsync(Account);
        await rig.SaveAsync(Account, Key, Frame(Day1, Day2));
        var viewModel = Build(rig, new FailingVault(new HttpRequestException("offline")));

        await viewModel.EnterAsync();

        Assert.Equal(2, viewModel.TotalPhotosCount);
        Assert.False(viewModel.IsPageLoading);
        Assert.False(viewModel.IsLoadError);
    }

    private static PhotoVaultSnapshot Frame(params DateTime[] dates) => new(CyclePhaseDto.Unknown,
        dates.Select((date, index) => new PhotoVaultSnapshotEntry(index + 1, date, true, CyclePhaseDto.Unknown)).ToList());

    private static PhotoVaultLoadResult Server(params DateTime[] dates) => new(CyclePhaseDto.Unknown,
        dates.Select((date, index) => new PhotoVaultEntryDto(index + 1, $"https://example.test/{(index == 0 ? "one" : "two")}.jpg",
            date, 70, "private note", CyclePhaseDto.Unknown, true)).ToList());

    private static PhotoJourneyVaultViewModel Build(CacheRig rig, IPhotoVaultUseCase vault) =>
        new(vault, () => Task.CompletedTask, NoLock(), () => 0, null, null,
            snapshotCache: rig.Cache,
            timeProvider: rig.Clock,
            accountIdProvider: _ => Task.FromResult<Guid?>(Account));

    private static PhotoLock NoLock() => new(
        new PhotoLockTests.FakeAuthenticator { Method = DeviceUnlockMethod.None },
        new PhotoLockTests.FakeStorage(), _ => Task.FromResult(1));

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        for (var waited = 0; !condition(); waited += 10)
        {
            if (waited > 3000)
                throw new TimeoutException("The condition was not met.");
            await Task.Delay(10);
        }
    }

    private sealed class GatedVault : IPhotoVaultUseCase
    {
        public int LoadCalls { get; private set; }
        public TaskCompletionSource<PhotoVaultLoadResult> Answer { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<PhotoVaultLoadResult> LoadAsync(CancellationToken cancellationToken = default)
        {
            LoadCalls++;
            return Answer.Task;
        }

        public Task<PhotoComparisonResult?> CompareAsync(int firstEntryId, int secondEntryId,
            CancellationToken cancellationToken = default) => Task.FromResult<PhotoComparisonResult?>(null);
        public Task<bool> AddAsync(AddPhotoVaultEntryRequest request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task<bool> DeleteAsync(int entryId, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private sealed class FailingVault(Exception failure) : IPhotoVaultUseCase
    {
        public Task<PhotoVaultLoadResult> LoadAsync(CancellationToken cancellationToken = default) =>
            Task.FromException<PhotoVaultLoadResult>(failure);
        public Task<PhotoComparisonResult?> CompareAsync(int firstEntryId, int secondEntryId,
            CancellationToken cancellationToken = default) => Task.FromResult<PhotoComparisonResult?>(null);
        public Task<bool> AddAsync(AddPhotoVaultEntryRequest request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task<bool> DeleteAsync(int entryId, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }
}
