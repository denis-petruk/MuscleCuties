using MuscleCuties.UI.ViewModels.Workout;
using MuscleCuties.UseCases.Features.Workout.Injury;
using Xunit;

namespace MuscleCuties.Mobile.Contracts.Tests;

public sealed class InjuryAccountIsolationTests
{
    [Fact]
    public async Task RetiredLogIgnoresLateLoadAndCancelsRequest()
    {
        var store = new PendingInjuries();
        var vm = new InjuryLogViewModel(store, () => Task.CompletedTask);
        var loading = vm.LoadCommand.ExecuteAsync(null);
        vm.InvalidateForAccountChange();
        Assert.True(store.RequestToken.IsCancellationRequested);
        store.Load.SetResult([new WorkoutInjuryLogDto(1, WorkoutInjurySite.Knee,
            WorkoutInjuryStatus.Acute, 2, DateOnly.FromDateTime(DateTime.Today),
            DateOnly.FromDateTime(DateTime.Today), true)]);
        await loading;
        Assert.Empty(vm.ActiveInjuries);
        Assert.Empty(vm.ClearedInjuries);
    }

    [Fact]
    public async Task RetiredLogDoesNotRefreshAfterPendingMutationCompletes()
    {
        var store = new PendingInjuries();
        var callbacks = 0;
        var vm = new InjuryLogViewModel(store, () => Task.CompletedTask, () =>
        {
            callbacks++;
            return Task.CompletedTask;
        });
        var deleting = vm.DeleteInjuryCommand.ExecuteAsync(1);
        vm.InvalidateForAccountChange();
        Assert.True(store.RequestToken.IsCancellationRequested);
        store.Delete.SetResult();
        await deleting;
        Assert.Equal(0, store.LoadCount);
        Assert.Equal(0, store.ReconcileCount);
        Assert.Equal(0, callbacks);
    }

    private sealed class PendingInjuries : IWorkoutInjuryUseCase
    {
        public TaskCompletionSource<IReadOnlyList<WorkoutInjuryLogDto>> Load { get; } = new();
        public TaskCompletionSource Delete { get; } = new();
        public CancellationToken RequestToken { get; private set; }
        public int LoadCount { get; private set; }
        public int ReconcileCount { get; private set; }
        public Task<IReadOnlyList<WorkoutInjuryLogDto>> GetAllInjuriesAsync(CancellationToken ct = default)
        {
            RequestToken = ct;
            LoadCount++;
            return Load.Task;
        }
        public Task DeleteInjuryAsync(int injuryId, CancellationToken ct = default)
        {
            RequestToken = ct;
            return Delete.Task;
        }
        public Task RefreshPlanAfterInjuryChangeAsync(CancellationToken ct = default)
        {
            ReconcileCount++;
            return Task.CompletedTask;
        }
        public Task<WorkoutInjuryImpactDto> GetImpactAsync(CancellationToken ct = default) => throw new NotImplementedException();
        public Task SaveInjuryAsync(SaveWorkoutInjuryInput input, CancellationToken ct = default) => throw new NotImplementedException();
        public Task ClearInjuryAsync(int injuryId, CancellationToken ct = default) => throw new NotImplementedException();
    }
}
