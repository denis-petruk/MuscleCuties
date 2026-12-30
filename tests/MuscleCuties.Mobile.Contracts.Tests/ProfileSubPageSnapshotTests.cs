using MuscleCuties.Core.Models.Enums.Users;
using MuscleCuties.UI.Services.Profile;
using MuscleCuties.UI.ViewModels.Profile;
using MuscleCuties.UseCases.Features.Caching;
using MuscleCuties.UseCases.Features.Profile.PersonalInfo.Contracts;
using MuscleCuties.UseCases.Features.Profile.UnitsDisplay;
using MuscleCuties.UseCases.Features.Profile.UnitsDisplay.Contracts;
using Xunit;

namespace MuscleCuties.Mobile.Contracts.Tests;

/// <summary>The personal-info page paints their saved copy at once, never show the first-open
/// cover once a copy exists, never overwrite an unsaved edit, and keep the content when the network is down.</summary>
public sealed class ProfileSubPageSnapshotTests
{
    private static readonly Guid Account = Guid.Parse("55555555-5555-5555-5555-555555555555");
    private static readonly ScreenSnapshotKey PersonalKey = new("profile-personal-info", null, null, 1);

    private static readonly PersonalInfoProfileDto SavedProfile =
        new("Saved Name", new DateTime(1990, 1, 2), 180f, 80f, (int)UserGoal.Strength,
            (int)WeightGoalPace.Steady, 1, 0);

    private static readonly PersonalInfoProfileDto ServerProfile =
        new("Server Name", new DateTime(1990, 1, 2), 181f, 81f, (int)UserGoal.Strength,
            (int)WeightGoalPace.Steady, 1, 0);

    [Fact]
    public async Task PersonalInfoShowsSavedCopyBeforeTheServerAnswersAndShowsNoCover()
    {
        using var rig = new CacheRig();
        await rig.Cache.ActivateAccountAsync(Account);
        await rig.SaveAsync(Account, PersonalKey, new ProfilePersonalInfoSnapshot("me@example.test", SavedProfile, true, true));
        var answer = new TaskCompletionSource<LoadPersonalInfoResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var viewModel = BuildPersonalInfo(rig, new GatedPersonalInfo(() => answer.Task));

        var load = viewModel.LoadDataCommand.ExecuteAsync(null);
        await WaitUntilAsync(() => viewModel.Name == "Saved Name");

        Assert.False(viewModel.IsPageLoading);
        Assert.False(viewModel.IsLoadError);

        answer.SetResult(new LoadPersonalInfoResult("me@example.test", ServerProfile));
        await load;
        Assert.Equal("Server Name", viewModel.Name);
    }

    [Fact]
    public async Task PersonalInfoServerAnswerDoesNotOverwriteAnUnsavedEdit()
    {
        using var rig = new CacheRig();
        await rig.Cache.ActivateAccountAsync(Account);
        await rig.SaveAsync(Account, PersonalKey, new ProfilePersonalInfoSnapshot("me@example.test", SavedProfile, true, true));
        var answer = new TaskCompletionSource<LoadPersonalInfoResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var viewModel = BuildPersonalInfo(rig, new GatedPersonalInfo(() => answer.Task));

        var load = viewModel.LoadDataCommand.ExecuteAsync(null);
        await WaitUntilAsync(() => viewModel.Name == "Saved Name");
        viewModel.Name = "Typed by the person";
        Assert.True(viewModel.HasUnsavedChanges);

        answer.SetResult(new LoadPersonalInfoResult("me@example.test", ServerProfile));
        await load;

        Assert.Equal("Typed by the person", viewModel.Name);
    }

    [Fact]
    public async Task PersonalInfoOfflineKeepsTheSavedCopyWithoutAnError()
    {
        using var rig = new CacheRig();
        await rig.Cache.ActivateAccountAsync(Account);
        await rig.SaveAsync(Account, PersonalKey, new ProfilePersonalInfoSnapshot("me@example.test", SavedProfile, true, true));
        var viewModel = BuildPersonalInfo(rig, new FailingPersonalInfo(new HttpRequestException("offline")));

        await viewModel.LoadDataCommand.ExecuteAsync(null);

        Assert.Equal("Saved Name", viewModel.Name);
        Assert.False(viewModel.IsLoadError);
        Assert.False(viewModel.IsPageLoading);
    }

    [Fact]
    public async Task PersonalInfoWithoutACopyShowsTheCoverUntilTheServerAnswers()
    {
        using var rig = new CacheRig();
        await rig.Cache.ActivateAccountAsync(Account);
        var answer = new TaskCompletionSource<LoadPersonalInfoResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var viewModel = BuildPersonalInfo(rig, new GatedPersonalInfo(() => answer.Task));

        var load = viewModel.LoadDataCommand.ExecuteAsync(null);
        await WaitUntilAsync(() => viewModel.IsPageLoading);
        Assert.True(viewModel.IsPageLoading);

        answer.SetResult(new LoadPersonalInfoResult("me@example.test", ServerProfile));
        await load;
        Assert.False(viewModel.IsPageLoading);
        Assert.Equal("Server Name", viewModel.Name);
    }

    private static ProfilePersonalInfoViewModel BuildPersonalInfo(CacheRig rig, IProfilePersonalInfoUseCase useCase) =>
        new(useCase,
            new NoopRefreshNotifier(),
            new NoUnits(),
            () => Task.CompletedTask,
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

    private sealed class NoopRefreshNotifier : IProfileRefreshNotifier
    {
        public void InvalidateAll() { }
        public void InvalidateWorkoutAndDashboard() { }
        public void InvalidateDashboard() { }
    }

    private sealed class NoUnits : IProfileUnitsUseCase
    {
        public Task<LoadProfileUnitsResult> LoadAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new LoadProfileUnitsResult(null, ProfileUnitsError.None));

        public Task<SaveProfileUnitsResult> SaveAsync(SaveProfileUnitsRequest request,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private sealed class GatedPersonalInfo(Func<Task<LoadPersonalInfoResult>> load) : IProfilePersonalInfoUseCase
    {
        public Task<LoadPersonalInfoResult> LoadAsync(CancellationToken cancellationToken = default) => load();
        public Task<SavePersonalInfoResult> SaveAsync(SavePersonalInfoRequest request,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<ChangeAccountPasswordResult> ChangePasswordAsync(ChangeAccountPasswordRequest request,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private sealed class FailingPersonalInfo(Exception failure) : IProfilePersonalInfoUseCase
    {
        public Task<LoadPersonalInfoResult> LoadAsync(CancellationToken cancellationToken = default) =>
            Task.FromException<LoadPersonalInfoResult>(failure);
        public Task<SavePersonalInfoResult> SaveAsync(SavePersonalInfoRequest request,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<ChangeAccountPasswordResult> ChangePasswordAsync(ChangeAccountPasswordRequest request,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
