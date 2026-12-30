using MuscleCuties.UI.Services.Profile;
using MuscleCuties.UI.ViewModels.Cycle;
using MuscleCuties.UseCases.Features.Cycle.Contracts;
using MuscleCuties.UseCases.Features.Cycle.DailyLog;
using MuscleCuties.UseCases.Features.Cycle.Overview;
using MuscleCuties.UseCases.Features.Cycle.PhaseEdit;
using MuscleCuties.UseCases.Features.Dashboard.Overview.Contracts;
using Xunit;

namespace MuscleCuties.UI.ViewModels.Cycle
{
    internal sealed class Shell
    {
        public static Shell Current { get; } = new();
        public Task<bool> DisplayAlertAsync(string title, string message, string accept, string cancel) => Task.FromResult(false);
    }
}

namespace MuscleCuties.Mobile.Contracts.Tests
{
    public sealed class CycleAccountIsolationTests
    {
        [Fact]
        public async Task ResetDiscardsLateOverviewAndNextAccountCanLoad()
        {
            var source = new PendingOverview();
            using var vm = CreateViewModel(source, new UnusedDashboard());
            var oldLoad = vm.LoadDataCommand.ExecuteAsync(null);
            vm.ResetForAccountChange();
            source.Response.SetResult(Snapshot(17, CyclePhaseDto.Luteal));
            await oldLoad;

            Assert.False(vm.HasCycleContent);
            Assert.Empty(vm.CalendarDays);
            Assert.False(vm.IsLoadError);

            source.Response = NewResponse();
            var newLoad = vm.LoadDataCommand.ExecuteAsync(null);
            source.Response.SetResult(Snapshot(5, CyclePhaseDto.Follicular));
            await newLoad;
            Assert.True(vm.HasCycleContent);
            Assert.Equal(5, vm.CurrentDay);
            Assert.Equal(CyclePhaseDto.Follicular, vm.CurrentPhase);
            Assert.NotEmpty(vm.CalendarDays);
        }

        [Fact]
        public async Task ResetWhileFallbackLoadsDoesNotPublishPreviousPrediction()
        {
            var source = new PendingOverview();
            var dashboard = new PendingDashboard();
            using var vm = CreateViewModel(source, dashboard);
            var oldLoad = vm.LoadDataCommand.ExecuteAsync(null);
            source.Response.SetResult(Snapshot(17, CyclePhaseDto.Unknown));
            await dashboard.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            vm.ResetForAccountChange();
            dashboard.Response.SetResult(null!);
            await oldLoad;

            Assert.False(vm.HasCycleContent);
            Assert.Empty(vm.CalendarDays);
            Assert.False(vm.IsLoadError);
        }

        private static CycleViewModel CreateViewModel(PendingOverview source, IDashboardOverviewUseCase dashboard) =>
            new(source, new CyclePhaseProjectionUseCase(), new NoopDailyLog(), new NoopPhaseEdit(),
                new NoopRefresh(), dashboard, currentDateProvider: () => new DateTime(2026, 12, 2));

        private static TaskCompletionSource<CycleOverviewSnapshot?> NewResponse() =>
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        private static CycleOverviewSnapshot Snapshot(int day, CyclePhaseDto phase) => new(
            new CyclePredictionSummary(true, new DateTime(2026, 11, 28), day, 28, phase,
                null, 12, null, null, null, "personal"), [], [], []);

        private sealed class PendingOverview : ICycleOverviewUseCase
        {
            public TaskCompletionSource<CycleOverviewSnapshot?> Response { get; set; } = NewResponse();
            public Task<CycleOverviewSnapshot?> LoadAsync(DateTime rangeStart, DateTime rangeEnd, CancellationToken cancellationToken = default) => Response.Task;
        }
        private sealed class NoopDailyLog : ICycleDailyLogUseCase
        {
            public Task<CycleDailyLogSnapshot?> LoadAsync(DateTime date, CancellationToken cancellationToken = default) => Task.FromResult<CycleDailyLogSnapshot?>(null);
            public Task<bool> SaveAsync(CycleDailyLogRequest request, CancellationToken cancellationToken = default) => Task.FromResult(false);
        }
        private sealed class NoopPhaseEdit : ICyclePhaseEditUseCase
        {
            public Task<CyclePhaseEditResult> RemoveStartAsync(DateTime date, CancellationToken cancellationToken = default) =>
                throw new NotSupportedException();
            public Task<CyclePhaseEditResult> SaveAsync(CyclePhaseEditRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        }
        private class UnusedDashboard : IDashboardOverviewUseCase
        {
            public virtual Task<DashboardOverviewResponse> LoadAsync(DashboardOverviewRequest request, CancellationToken ct = default) => throw new NotSupportedException();
            public Task<DashboardCalendarResponse> LoadCalendarAsync(DashboardCalendarRequest request, CancellationToken ct = default) => throw new NotSupportedException();
        }
        private sealed class PendingDashboard : UnusedDashboard
        {
            public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
            public TaskCompletionSource<DashboardOverviewResponse> Response { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
            public override Task<DashboardOverviewResponse> LoadAsync(DashboardOverviewRequest request, CancellationToken ct = default)
            {
                Started.TrySetResult();
                return Response.Task;
            }
        }
        private sealed class NoopRefresh : IProfileRefreshNotifier
        {
            public void InvalidateAll() { }
            public void InvalidateWorkoutAndDashboard() { }
            public void InvalidateDashboard() { }
        }
    }
}
