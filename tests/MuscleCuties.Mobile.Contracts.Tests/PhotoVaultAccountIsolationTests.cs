using MuscleCuties.UI.Services.Privacy;
using MuscleCuties.UI.ViewModels.Profile;
using MuscleCuties.UseCases.Features.Cycle.Contracts;
using MuscleCuties.UseCases.Features.Profile.PhotoVault;
using Xunit;

namespace MuscleCuties.UI.ViewModels.Profile
{
    // The headless test host has no MAUI shell; these tests do not show confirmation dialogs.
    internal sealed class Shell
    {
        public static Shell? Current => null;
        public Task<bool> DisplayAlertAsync(string title, string message, string accept, string cancel) => Task.FromResult(false);
    }
}

namespace MuscleCuties.Mobile.Contracts.Tests
{
    public sealed class PhotoVaultAccountIsolationTests
    {
        [Fact]
        public async Task RetiredAccountCannotStartPhotoUpload()
        {
            var source = new FakeVault();
            var accountRevision = 0;
            var vm = new PhotoJourneyVaultViewModel(source, () => Task.CompletedTask, NoLock(), () => accountRevision);
            var visit = vm.VisitRevision;
            var account = vm.AccountRevision;
            accountRevision++;

            Assert.False(await vm.AddPhotoAsync("old.jpg", DateTime.Today, 70, "old note", visit, account));
            Assert.Equal(0, source.AddCalls);
        }

        [Fact]
        public async Task UploadAlreadyAcceptedDoesNotReloadOrRevealAfterLeaving()
        {
            var source = new FakeVault();
            var accountRevision = 0;
            var vm = new PhotoJourneyVaultViewModel(source, () => Task.CompletedTask, NoLock(), () => accountRevision);
            var pending = vm.AddPhotoAsync("old.jpg", DateTime.Today, null, "", vm.VisitRevision, vm.AccountRevision);
            vm.RetireVisit();
            Assert.True(source.AddToken.IsCancellationRequested);
            accountRevision++;
            source.AddResult.SetResult(true);

            Assert.True(await pending);
            Assert.Equal(0, source.LoadCalls);
            Assert.Empty(vm.Photos);
            Assert.True(vm.IsPrivacyBlurEnabled);
        }

        [Fact]
        public async Task AccountResetCancelsAnUploadBeforePageDeparture()
        {
            var source = new FakeVault();
            using var accountCancellation = new CancellationTokenSource();
            var accountRevision = 0;
            var vm = new PhotoJourneyVaultViewModel(source, () => Task.CompletedTask, NoLock(),
                () => accountRevision, () => accountCancellation.Token);
            var pending = vm.AddPhotoAsync("old.jpg", DateTime.Today, null, "", vm.VisitRevision, vm.AccountRevision);
            accountRevision++;
            accountCancellation.Cancel();
            Assert.True(source.AddToken.IsCancellationRequested);
            source.AddResult.SetResult(true);
            Assert.True(await pending);
            Assert.Equal(0, source.LoadCalls);
        }

        private static PhotoLock NoLock() => new(
            new PhotoLockTests.FakeAuthenticator { Method = DeviceUnlockMethod.None },
            new PhotoLockTests.FakeStorage(), _ => Task.FromResult(1));

        private sealed class FakeVault : IPhotoVaultUseCase
        {
            public int AddCalls { get; private set; }
            public int LoadCalls { get; private set; }
            public CancellationToken AddToken { get; private set; }
            public TaskCompletionSource<bool> AddResult { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
            public Task<bool> AddAsync(AddPhotoVaultEntryRequest request, CancellationToken cancellationToken = default)
            {
                AddCalls++;
                AddToken = cancellationToken;
                return AddResult.Task;
            }
            public Task<PhotoVaultLoadResult> LoadAsync(CancellationToken cancellationToken = default)
            {
                LoadCalls++;
                return Task.FromResult(new PhotoVaultLoadResult(CyclePhaseDto.Unknown, []));
            }
            public Task<PhotoComparisonResult?> CompareAsync(int firstEntryId, int secondEntryId, CancellationToken cancellationToken = default) => Task.FromResult<PhotoComparisonResult?>(null);
            public Task<bool> DeleteAsync(int entryId, CancellationToken cancellationToken = default) => Task.FromResult(true);
        }
    }
}
