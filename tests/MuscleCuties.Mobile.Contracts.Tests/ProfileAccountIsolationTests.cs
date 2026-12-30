using MuscleCuties.Core.Models.Enums.Users;
using MuscleCuties.UI.ViewModels.Profile;
using MuscleCuties.UseCases.Features.Cycle.Contracts;
using MuscleCuties.UseCases.Features.Profile.Overview;
using Xunit;

namespace MuscleCuties.UI.Services.Profile
{
    public interface IProfileRefreshNotifier
    {
        void NutritionSettingsSaved(string dietaryTags) => InvalidateAll();
        void InvalidateAll();
        void InvalidateWorkoutAndDashboard();
        void InvalidateDashboard();
    }
}

namespace MuscleCuties.Mobile.Contracts.Tests
{
    public sealed class ProfileAccountIsolationTests
    {
        [Fact]
        public async Task AccountChangeHidesPreviousProfileAndRejectsLateOverview()
        {
            var source = new FakeProfile();
            var vm = new ProfileViewModel(source, new NoopRefresh(), () => Task.CompletedTask);
            var initial = vm.LoadDataCommand.ExecuteAsync(null);
            source.Pending.SetResult(Overview("First"));
            await initial;
            vm.ToggleVaultPrivacyCommand.Execute(null);
            Assert.True(vm.HasProfileContent);
            Assert.True(vm.IsVaultRevealed);

            vm.Invalidate();
            source.Pending = NewPending();
            var oldLoad = vm.LoadDataCommand.ExecuteAsync(null);
            vm.ResetForAccountChange();
            source.Pending.SetResult(Overview("Old response"));
            await oldLoad;

            Assert.False(vm.HasProfileContent);
            Assert.False(vm.IsVaultRevealed);
            Assert.Equal(string.Empty, vm.Name);
            Assert.Equal(string.Empty, vm.Email);
            Assert.Equal(string.Empty, vm.LatestVaultPhotoPath);

            source.Pending = NewPending();
            var newLoad = vm.LoadDataCommand.ExecuteAsync(null);
            source.Pending.SetResult(Overview("Next account"));
            await newLoad;
            Assert.True(vm.HasProfileContent);
            Assert.False(vm.IsVaultRevealed);
            Assert.Equal("Next account", vm.Name);
        }

        [Fact]
        public async Task LateAvatarUpdateCannotReplaceNextAccountsImage()
        {
            var source = new FakeProfile();
            var vm = new ProfileViewModel(source, new NoopRefresh(), () => Task.CompletedTask);
            var pending = vm.UpdateProfileImageAsync("old.jpg");
            vm.ResetForAccountChange();
            source.Avatar.SetResult("old.jpg");
            await pending;
            Assert.Equal(string.Empty, vm.ProfileImagePath);
        }

        private static TaskCompletionSource<ProfileOverviewDto> NewPending() =>
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        private static ProfileOverviewDto Overview(string name) => new(
            "synthetic@example.invalid", null, name, UserGoal.MaintainHealth, default,
            28, string.Empty, "Metric", "kg", "cm", 3, 1, 1, 1,
            CyclePhaseDto.Unknown, 1, null, 0, 1, "photo.jpg");

        private sealed class FakeProfile : IProfileOverviewUseCase
        {
            public TaskCompletionSource<ProfileOverviewDto> Pending { get; set; } = NewPending();
            public TaskCompletionSource<string?> Avatar { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
            public Task<ProfileOverviewDto> LoadAsync(CancellationToken cancellationToken = default) => Pending.Task;
            public Task LogoutAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
            public Task<string?> UpdateProfileImageAsync(string? imagePath, CancellationToken cancellationToken = default) => Avatar.Task;
            public Task<ProfilePurgeResult> PurgeCurrentAccountAsync(ConfirmedAccountDeletion confirmation, CancellationToken cancellationToken = default) => Task.FromResult(new ProfilePurgeResult(true, true));
        }

        private sealed class NoopRefresh : IProfileRefreshNotifier
        {
            public void InvalidateAll() { }
            public void InvalidateWorkoutAndDashboard() { }
            public void InvalidateDashboard() { }
        }
    }
}
