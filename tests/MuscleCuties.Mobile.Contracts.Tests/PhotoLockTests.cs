using MuscleCuties.UI.Services.Privacy;
using MuscleCuties.UI.Services.Profile;
using MuscleCuties.UI.ViewModels.Profile;
using MuscleCuties.UseCases.Features.Cycle.Contracts;
using MuscleCuties.UseCases.Features.Profile.PhotoVault;
using Xunit;

namespace MuscleCuties.Mobile.Contracts.Tests;

/// <summary>Private photo lock: nothing private is loaded or shown before the device owner unlocks.</summary>
public sealed class PhotoLockTests
{
    [Fact]
    public async Task LockedByDefaultAndNoPhotoLoadBeforeUnlock()
    {
        var rig = new Rig();
        Assert.True(rig.Vm.IsLocked);

        await rig.Vm.LoadDataCommand.ExecuteAsync(null);

        Assert.Equal(0, rig.Vault.LoadCalls);
        Assert.Empty(rig.Vm.Photos);
        Assert.Equal(0, rig.Vm.TotalPhotosCount);
    }

    [Fact]
    public async Task EnteringAsksOnceAndLoadsOnlyAfterSuccess()
    {
        var rig = new Rig();
        rig.Device.Pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var entering = rig.Vm.EnterAsync();
        Assert.True(rig.Vm.IsLocked);
        Assert.Equal(0, rig.Vault.LoadCalls);

        rig.Device.Pending.SetResult(true);
        await entering;

        Assert.False(rig.Vm.IsLocked);
        Assert.Equal(1, rig.Device.Prompts);
        Assert.Equal(1, rig.Vault.LoadCalls);
        Assert.Single(rig.Vm.Photos);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CancelOrFailureStaysLockedUntilUnlockIsTapped(bool throws)
    {
        var rig = new Rig();
        rig.Device.Result = false;
        rig.Device.Throws = throws;

        await rig.Vm.EnterAsync();

        Assert.True(rig.Vm.IsLocked);
        Assert.True(rig.Vm.ShowLockPanel);
        Assert.Equal(1, rig.Device.Prompts);
        Assert.Equal(0, rig.Vault.LoadCalls);

        rig.Device.Result = true;
        rig.Device.Throws = false;
        await rig.Vm.UnlockCommand.ExecuteAsync(null);
        Assert.False(rig.Vm.IsLocked);
        Assert.Single(rig.Vm.Photos);
    }

    [Fact]
    public async Task BackgroundLocksAgainWithoutPrompting()
    {
        var rig = new Rig();
        await rig.Vm.EnterAsync();

        rig.Vm.Lock();

        Assert.True(rig.Vm.IsLocked);
        Assert.Empty(rig.Vm.Photos);
        Assert.Equal(0, rig.Vm.TotalPhotosCount);
        Assert.Equal(1, rig.Device.Prompts);
    }

    [Fact]
    public async Task LeavingThePageLocksAgain()
    {
        var rig = new Rig();
        await rig.Vm.EnterAsync();

        rig.Vm.RetireVisit();

        Assert.True(rig.Vm.IsLocked);
        Assert.Empty(rig.Vm.Photos);
    }

    [Fact]
    public async Task AccountChangeLocksAndAStaleUnlockIsIgnored()
    {
        var rig = new Rig();
        await rig.Vm.EnterAsync();

        rig.ChangeAccount();

        Assert.True(rig.Vm.IsLocked);
        Assert.Empty(rig.Vm.Photos);

        rig.Device.Pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var unlocking = rig.Vm.UnlockCommand.ExecuteAsync(null);
        rig.ChangeAccount();
        rig.Device.Pending.SetResult(true);
        await unlocking;

        Assert.True(rig.Vm.IsLocked);
        Assert.Equal(1, rig.Vault.LoadCalls);
    }

    [Fact]
    public async Task BackgroundDuringAPickDoesNotLoseThePhoto()
    {
        var rig = new Rig();
        await rig.Vm.EnterAsync();
        var visit = rig.Vm.VisitRevision;
        var account = rig.Vm.AccountRevision;

        rig.Vm.Lock();

        Assert.True(await rig.Vm.AddPhotoAsync("new.jpg", DateTime.Today, null, "", visit, account));
        Assert.Equal(1, rig.Vault.AddCalls);
        Assert.Equal(1, rig.Vault.LoadCalls);
        Assert.Empty(rig.Vm.Photos);
    }

    [Fact]
    public async Task TurningTheLockOffNeedsAuthenticationAndIsPerAccount()
    {
        var rig = new Rig();
        var setting = new PhotoLockSettingViewModel(rig.Lock);
        await setting.RefreshAsync();
        Assert.True(setting.IsOn);

        rig.Device.Result = false;
        await setting.SetAsync(false);
        Assert.True(setting.IsOn);
        Assert.Equal(PhotoLockState.On, (await rig.Lock.ReadAsync()).State);

        rig.Device.Result = true;
        await setting.SetAsync(false);
        Assert.False(setting.IsOn);
        Assert.Equal(PhotoLockState.Off, (await rig.Lock.ReadAsync()).State);

        var prompts = rig.Device.Prompts;
        await rig.Vm.EnterAsync();
        Assert.False(rig.Vm.IsLocked);
        Assert.Equal(prompts, rig.Device.Prompts);
        rig.Vm.Lock();
        Assert.False(rig.Vm.IsLocked);

        rig.UserId = 2;
        Assert.Equal(PhotoLockState.On, (await rig.Lock.ReadAsync()).State);
    }

    [Fact]
    public async Task AnUnreadableSettingKeepsTheLockOn()
    {
        var rig = new Rig();
        rig.Storage.Throws = true;

        Assert.Equal(PhotoLockState.On, (await rig.Lock.ReadAsync()).State);
    }

    [Fact]
    public async Task WithoutADevicePasscodeNothingClaimsALockOrBlocksThePhotos()
    {
        var rig = new Rig();
        rig.Device.Method = DeviceUnlockMethod.None;

        await rig.Vm.EnterAsync();

        Assert.False(rig.Vm.IsLocked);
        Assert.True(rig.Vm.IsLockUnavailable);
        Assert.True(rig.Vm.IsPrivacyBlurEnabled);
        Assert.Single(rig.Vm.Photos);
        rig.Vm.Lock();
        Assert.Single(rig.Vm.Photos);

        var setting = new PhotoLockSettingViewModel(rig.Lock);
        await setting.RefreshAsync();
        Assert.False(setting.IsOn);
        Assert.False(setting.CanChange);
        await setting.SetAsync(false);
        Assert.Equal(0, rig.Device.Prompts);
    }

    [Theory]
    [InlineData(DeviceUnlockMethod.TouchId)]
    [InlineData(DeviceUnlockMethod.Passcode)]
    public void WordingNeverNamesFaceIdOnOtherDevices(DeviceUnlockMethod method)
    {
        var status = new PhotoLockStatus(PhotoLockState.On, method);

        foreach (var text in new[]
                 {
                     PhotoLockText.RowDetail(status), PhotoLockText.CardTitle(status),
                     PhotoLockText.SettingSubtitle(status)
                 })
            Assert.DoesNotContain("Face ID", text, StringComparison.Ordinal);
    }

    private sealed class Rig
    {
        private CancellationTokenSource _accountCancellation = new();
        private int _accountRevision;

        public Rig()
        {
            Lock = new PhotoLock(Device, Storage, _ => Task.FromResult(UserId));
            Vm = new PhotoJourneyVaultViewModel(Vault, () => Task.CompletedTask, Lock,
                () => _accountRevision, () => _accountCancellation.Token);
        }

        public FakeAuthenticator Device { get; } = new();
        public FakeStorage Storage { get; } = new();
        public FakeVault Vault { get; } = new();
        public PhotoLock Lock { get; }
        public PhotoJourneyVaultViewModel Vm { get; }
        public int UserId { get; set; } = 1;

        public void ChangeAccount()
        {
            _accountRevision++;
            var previous = _accountCancellation;
            _accountCancellation = new CancellationTokenSource();
            previous.Cancel();
        }
    }

    internal sealed class FakeAuthenticator : IDeviceAuthenticator
    {
        public DeviceUnlockMethod Method { get; set; } = DeviceUnlockMethod.FaceId;
        public bool Result { get; set; } = true;
        public bool Throws { get; set; }
        public int Prompts { get; private set; }
        public TaskCompletionSource<bool>? Pending { get; set; }

        public Task<bool> AuthenticateAsync(string reason, CancellationToken cancellationToken = default)
        {
            Prompts++;
            if (Throws) throw new OperationCanceledException();
            return Pending?.Task ?? Task.FromResult(Result);
        }
    }

    internal sealed class FakeStorage : IProtectedPhaseVisibilityStorage
    {
        private readonly Dictionary<string, string> _values = [];
        public bool Throws { get; set; }

        public Task<string?> GetAsync(string key, CancellationToken cancellationToken = default) =>
            Throws ? throw new InvalidOperationException() : Task.FromResult(_values.GetValueOrDefault(key));

        public Task SetAsync(string key, string value, CancellationToken cancellationToken = default)
        {
            _values[key] = value;
            return Task.CompletedTask;
        }

        public Task RemoveAsync(string key, CancellationToken cancellationToken = default)
        {
            _values.Remove(key);
            return Task.CompletedTask;
        }
    }

    private sealed class FakeVault : IPhotoVaultUseCase
    {
        public int LoadCalls { get; private set; }
        public int AddCalls { get; private set; }

        public Task<PhotoVaultLoadResult> LoadAsync(CancellationToken cancellationToken = default)
        {
            LoadCalls++;
            return Task.FromResult(new PhotoVaultLoadResult(CyclePhaseDto.Unknown,
                [new PhotoVaultEntryDto(1, "photo.jpg", DateTime.Today, null, "", CyclePhaseDto.Unknown, true)]));
        }

        public Task<bool> AddAsync(AddPhotoVaultEntryRequest request, CancellationToken cancellationToken = default)
        {
            AddCalls++;
            return Task.FromResult(true);
        }

        public Task<PhotoComparisonResult?> CompareAsync(int firstEntryId, int secondEntryId,
            CancellationToken cancellationToken = default) => Task.FromResult<PhotoComparisonResult?>(null);

        public Task<bool> DeleteAsync(int entryId, CancellationToken cancellationToken = default) =>
            Task.FromResult(true);
    }
}
