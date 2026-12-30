using MuscleCuties.UI.ViewModels.Profile;
using MuscleCuties.UseCases.Features.Caching;
using MuscleCuties.UseCases.Features.Profile.UnitsDisplay;
using MuscleCuties.UseCases.Features.Profile.UnitsDisplay.Contracts;
using Xunit;

namespace MuscleCuties.Mobile.Contracts.Tests;

/// <summary>The units page shows the saved choice at once, lets a server answer replace it only when the person has no
/// unsaved choice of their own, and keeps the content when the network is down.</summary>
public sealed class ProfileUnitsSnapshotTests
{
    private static readonly Guid Account = Guid.Parse("44444444-4444-4444-4444-444444444444");
    private static readonly ScreenSnapshotKey Key = new("profile-units", null, null, 1);
    private static readonly ProfileUnitsResponse SavedImperial =
        new(false, "lb", "oz", "in", "mi", "kcal");
    private static readonly ProfileUnitsResponse ServerMetric =
        new(true, "kg", "g", "cm", "km", "kcal");

    [Fact]
    public async Task SavedUnitsShowBeforeTheServerAnswers()
    {
        using var rig = new CacheRig();
        await rig.Cache.ActivateAccountAsync(Account);
        await rig.SaveAsync(Account, Key, SavedImperial);
        var answer = new TaskCompletionSource<LoadProfileUnitsResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var viewModel = Build(rig, new GatedUnits(() => answer.Task));

        var load = viewModel.LoadDataCommand.ExecuteAsync(null);
        await WaitUntilAsync(() => viewModel.BodyWeightUnit == "lb");

        Assert.False(viewModel.IsPageLoading);
        Assert.False(viewModel.IsLoadError);

        answer.SetResult(new LoadProfileUnitsResult(ServerMetric, ProfileUnitsError.None));
        await load;
        Assert.Equal("kg", viewModel.BodyWeightUnit);
        Assert.False(viewModel.HasUnsavedChanges);
    }

    [Fact]
    public async Task ServerAnswerDoesNotOverwriteAChoiceThePersonHasNotSavedYet()
    {
        using var rig = new CacheRig();
        await rig.Cache.ActivateAccountAsync(Account);
        await rig.SaveAsync(Account, Key, SavedImperial);
        var answer = new TaskCompletionSource<LoadProfileUnitsResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var viewModel = Build(rig, new GatedUnits(() => answer.Task));

        var load = viewModel.LoadDataCommand.ExecuteAsync(null);
        await WaitUntilAsync(() => viewModel.BodyWeightUnit == "lb");
        viewModel.SelectWeightUnitCommand.Execute("metric");
        Assert.True(viewModel.HasUnsavedChanges);

        answer.SetResult(new LoadProfileUnitsResult(SavedImperial, ProfileUnitsError.None));
        await load;

        Assert.Equal("kg", viewModel.BodyWeightUnit);
        Assert.True(viewModel.HasUnsavedChanges);
    }

    [Fact]
    public async Task OfflineWithSavedUnitsKeepsThemWithoutAnError()
    {
        using var rig = new CacheRig();
        await rig.Cache.ActivateAccountAsync(Account);
        await rig.SaveAsync(Account, Key, SavedImperial);
        var viewModel = Build(rig, new FailingUnits(new HttpRequestException("offline")));

        await viewModel.LoadDataCommand.ExecuteAsync(null);

        Assert.Equal("lb", viewModel.BodyWeightUnit);
        Assert.False(viewModel.IsLoadError);
    }

    [Fact]
    public async Task OfflineWithoutSavedUnitsShowsTheErrorState()
    {
        using var rig = new CacheRig();
        await rig.Cache.ActivateAccountAsync(Account);
        var viewModel = Build(rig, new FailingUnits(new HttpRequestException("offline")));

        await viewModel.LoadDataCommand.ExecuteAsync(null);

        Assert.True(viewModel.IsLoadError);
    }

    private static ProfileUnitsDisplayViewModel Build(CacheRig rig, IProfileUnitsUseCase useCase) =>
        new(useCase,
            () => Task.CompletedTask,
            refreshNotifier: null,
            snapshotCache: rig.Cache,
            timeProvider: rig.Clock,
            accountIdProvider: _ => Task.FromResult<Guid?>(Account));

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        for (var waited = 0; !condition(); waited += 10)
        {
            if (waited > 3000)
                throw new TimeoutException("The condition was not met.");
            await Task.Delay(10);
        }
    }

    private sealed class GatedUnits(Func<Task<LoadProfileUnitsResult>> load) : IProfileUnitsUseCase
    {
        public Task<LoadProfileUnitsResult> LoadAsync(CancellationToken cancellationToken = default) => load();

        public Task<SaveProfileUnitsResult> SaveAsync(SaveProfileUnitsRequest request,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private sealed class FailingUnits(Exception failure) : IProfileUnitsUseCase
    {
        public Task<LoadProfileUnitsResult> LoadAsync(CancellationToken cancellationToken = default) =>
            Task.FromException<LoadProfileUnitsResult>(failure);

        public Task<SaveProfileUnitsResult> SaveAsync(SaveProfileUnitsRequest request,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
