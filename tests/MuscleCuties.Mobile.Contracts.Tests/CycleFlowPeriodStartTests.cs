using System.Runtime.CompilerServices;
using System.Text.Json;
using MuscleCuties.Core.Domain.Cycle;
using MuscleCuties.Infrastructure.ApiClient;
using MuscleCuties.Infrastructure.Cloud;
using MuscleCuties.UI.Models.UI.Cycle;
using MuscleCuties.UI.Services.Localization;
using MuscleCuties.UI.Services.Profile;
using MuscleCuties.UI.ViewModels.Cycle;
using MuscleCuties.UseCases.Features.Cycle;
using MuscleCuties.UseCases.Features.Cycle.Contracts;
using MuscleCuties.UseCases.Features.Cycle.DailyLog;
using MuscleCuties.UseCases.Features.Cycle.History;
using MuscleCuties.UseCases.Features.Cycle.Overview;
using MuscleCuties.UseCases.Features.Cycle.PhaseEdit;
using MuscleCuties.UseCases.Features.Dashboard.Overview;
using MuscleCuties.UseCases.Features.Dashboard.Overview.Contracts;
using Xunit;
using CycleObservation = MuscleCuties.UseCases.Features.Cycle.History.CycleObservation;
using CyclePhase = MuscleCuties.UseCases.Features.Cycle.Contracts.CyclePhaseDto;

namespace MuscleCuties.Mobile.Contracts.Tests;

/// <summary>Logging a flow never starts a cycle silently: the period start is a visible choice with a sensible preset.</summary>
public sealed class CycleFlowPeriodStartTests
{
    private const int Length = 28;
    private static readonly DateTime Today = new(2026, 12, 18);

    [Theory]
    [InlineData(null, true)]
    [InlineData(2, false)]
    [InlineData(6, false)]
    [InlineData(15, false)]
    [InlineData(21, false)]
    [InlineData(24, true)]
    [InlineData(30, true)]
    public async Task The_mark_is_shown_with_a_preset_that_fits_the_day(int? cycleDay, bool expected)
    {
        var rig = await Rig.CreateAsync(cycleDay);
        using var vm = rig.Vm;
        vm.OpenQuickLogCommand.Execute(null);
        Assert.False(vm.ShowsPeriodStartRow);

        Tap(vm, FlowIntensityDto.Medium);
        Assert.True(vm.ShowsPeriodStartRow);
        Assert.Equal(expected, vm.IsPeriodStarted);

        Tap(vm, FlowIntensityDto.None);
        Assert.False(vm.ShowsPeriodStartRow);
        Assert.False(vm.IsPeriodStarted);
    }

    [Theory]
    [InlineData(24)]
    [InlineData(2)]
    public async Task Her_choice_survives_a_change_of_flow(int cycleDay)
    {
        var rig = await Rig.CreateAsync(cycleDay);
        using var vm = rig.Vm;
        vm.OpenQuickLogCommand.Execute(null);
        Tap(vm, FlowIntensityDto.Light);
        vm.TogglePeriodStartedCommand.Execute(null);
        var chosen = vm.IsPeriodStarted;
        Assert.Equal(cycleDay == 2, chosen);

        Tap(vm, FlowIntensityDto.Heavy);
        Assert.Equal(chosen, vm.IsPeriodStarted);
        Tap(vm, FlowIntensityDto.None);
        Tap(vm, FlowIntensityDto.Medium);
        Assert.Equal(chosen, vm.IsPeriodStarted);
    }

    [Fact]
    public async Task A_mark_she_set_stays_visible_when_the_flow_goes_back_to_none()
    {
        var rig = await Rig.CreateAsync(15);
        using var vm = rig.Vm;
        vm.OpenQuickLogCommand.Execute(null);
        Tap(vm, FlowIntensityDto.Light);
        vm.TogglePeriodStartedCommand.Execute(null);
        Tap(vm, FlowIntensityDto.None);

        Assert.True(vm.IsPeriodStarted);
        Assert.True(vm.ShowsPeriodStartRow);
    }

    [Theory]
    [InlineData(2, false, CyclePhase.Menstrual)]
    // Bleeding on days 2 to 10 is the running period, even after the estimate has moved on.
    [InlineData(6, false, CyclePhase.Menstrual)]
    [InlineData(10, false, CyclePhase.Menstrual)]
    [InlineData(11, false, CyclePhase.Follicular)]
    [InlineData(15, false, CyclePhase.Ovulatory)]
    [InlineData(24, true, CyclePhase.Luteal)]
    // Past the estimated length the calendar wraps to a menstrual day; sending that would start a cycle.
    [InlineData(30, true, CyclePhase.Luteal)]
    public async Task A_flow_without_the_mark_sends_the_estimated_phase(int cycleDay, bool turnOff, CyclePhase phase)
    {
        var rig = await Rig.CreateAsync(cycleDay);
        using var vm = rig.Vm;
        vm.OpenQuickLogCommand.Execute(null);
        Tap(vm, FlowIntensityDto.Medium);
        if (turnOff) vm.TogglePeriodStartedCommand.Execute(null);
        await vm.SaveQuickLogCommand.ExecuteAsync(null);

        var save = Assert.Single(rig.Log.Saves);
        Assert.False(save.IsPeriodStart);
        Assert.Equal(phase, save.PhaseOverride);
        Assert.Equal(FlowIntensityDto.Medium, save.FlowIntensity);
    }

    [Fact]
    public async Task The_sheet_closes_before_the_answer_and_a_failed_save_brings_the_entry_back()
    {
        var rig = await Rig.CreateAsync(12);
        using var vm = rig.Vm;
        var before = vm.LoggedTodayText;
        rig.Log.SaveResult = new TaskCompletionSource<bool>();
        vm.OpenQuickLogCommand.Execute(null);
        vm.ToggleSymptomCommand.Execute(vm.SymptomOptions[0]);
        var saving = vm.SaveQuickLogCommand.ExecuteAsync(null);

        Assert.False(vm.IsQuickLogSheetVisible);
        Assert.NotEqual(before, vm.LoggedTodayText);

        rig.Log.SaveResult.SetException(new HttpRequestException());
        await saving;

        Assert.True(vm.IsQuickLogSheetVisible);
        Assert.True(vm.SymptomOptions[0].IsSelected);
        Assert.NotEmpty(vm.QuickLogStatusText);
        Assert.Equal(before, vm.LoggedTodayText);
        Assert.True(vm.SaveQuickLogCommand.CanExecute(null));
    }

    [Fact]
    public async Task A_menstrual_estimate_after_day_ten_is_not_sent()
    {
        // An overview that still says menstrual on day 12 must not be sent back: the server would open a cycle.
        var rig = await Rig.CreateAsync(12, menstrualLogDay: 9);
        using var vm = rig.Vm;
        Assert.Equal(CyclePhase.Menstrual, vm.CurrentPhase);
        vm.OpenQuickLogCommand.Execute(null);
        Tap(vm, FlowIntensityDto.Light);
        await vm.SaveQuickLogCommand.ExecuteAsync(null);

        Assert.Equal(CyclePhase.Follicular, Assert.Single(rig.Log.Saves).PhaseOverride);
    }

    [Fact]
    public async Task The_mark_sends_an_explicit_start()
    {
        var rig = await Rig.CreateAsync(24);
        using var vm = rig.Vm;
        vm.OpenQuickLogCommand.Execute(null);
        Tap(vm, FlowIntensityDto.Light);
        await vm.SaveQuickLogCommand.ExecuteAsync(null);

        var save = Assert.Single(rig.Log.Saves);
        Assert.True(save.IsPeriodStart);
        Assert.Null(save.PhaseOverride);
    }

    [Fact]
    public async Task Without_a_cycle_a_flow_without_the_mark_is_saved_with_no_phase()
    {
        var rig = await Rig.CreateAsync(null);
        using var vm = rig.Vm;
        vm.OpenQuickLogCommand.Execute(null);
        Tap(vm, FlowIntensityDto.Light);
        vm.TogglePeriodStartedCommand.Execute(null);
        vm.ToggleSymptomCommand.Execute(vm.SymptomOptions[0]);
        await vm.SaveQuickLogCommand.ExecuteAsync(null);

        var save = Assert.Single(rig.Log.Saves);
        Assert.False(save.IsPeriodStart);
        Assert.Null(save.PhaseOverride);
        Assert.Equal(FlowIntensityDto.Light, save.FlowIntensity);
        Assert.Single(save.Symptoms);
        Assert.False(vm.IsQuickLogSheetVisible);
    }

    [Theory]
    [InlineData(FlowIntensityDto.Light)]
    [InlineData(FlowIntensityDto.None)]
    public async Task Without_a_cycle_taking_back_a_stored_flow_can_be_saved(FlowIntensityDto tapped)
    {
        var rig = await Rig.CreateAsync(null);
        using var vm = rig.Vm;
        rig.Log.Stored = new CycleDailyLogSnapshot(Today, false, FlowIntensityDto.Light, []);
        vm.OpenQuickLogCommand.Execute(null);
        Assert.False(vm.SaveQuickLogCommand.CanExecute(null));

        Tap(vm, tapped);
        await vm.SaveQuickLogCommand.ExecuteAsync(null);

        Assert.Equal(FlowIntensityDto.None, Assert.Single(rig.Log.Saves).FlowIntensity);
    }

    [Fact]
    public async Task A_flow_with_no_phase_estimates_no_calendar_day()
    {
        var rig = await Rig.CreateAsync(null, phaseFreeFlow: true);
        using var vm = rig.Vm;

        Assert.All(vm.CalendarDays, day => Assert.True(day.IsNeutral));
        Assert.True(vm.CalendarDays.Single(day => day.Date == Today).HasFlowLog);
    }

    [Fact]
    public async Task Reopening_a_saved_flow_shows_it_and_never_turns_the_mark_on()
    {
        var rig = await Rig.CreateAsync(24);
        using var vm = rig.Vm;
        rig.Log.Stored = new CycleDailyLogSnapshot(Today, false, FlowIntensityDto.Light, []);
        vm.OpenQuickLogCommand.Execute(null);
        Assert.Equal(FlowIntensityDto.Light, vm.SelectedFlowIntensity);
        Assert.True(vm.ShowsPeriodStartRow);
        Assert.False(vm.IsPeriodStarted);

        Tap(vm, FlowIntensityDto.Heavy);
        Assert.False(vm.IsPeriodStarted);
    }

    [Fact]
    public async Task A_stored_start_that_closed_a_cycle_has_no_row_and_can_still_be_edited()
    {
        var rig = await Rig.CreateAsync(1, closedCycleBefore: true);
        using var vm = rig.Vm;
        vm.OpenQuickLogCommand.Execute(null);
        Assert.True(vm.IsPeriodStarted);

        Tap(vm, FlowIntensityDto.Heavy);
        Assert.False(vm.ShowsPeriodStartRow);
        await vm.SaveQuickLogCommand.ExecuteAsync(null);
        Assert.True(Assert.Single(rig.Log.Saves).IsPeriodStart);
    }

    [Fact]
    public async Task A_start_that_closed_the_cycle_before_it_is_read_as_a_start_only()
    {
        var day = DateOnly.FromDateTime(Today);
        var history = new CycleHistorySnapshot(
        [
            new CycleObservation(Guid.NewGuid(), day.AddDays(-Length), day, Length),
            new CycleObservation(Guid.NewGuid(), day, null, 0)
        ], []);

        var stored = await new CloudCycleDailyLogStore(new RecordingApi { History = history })
            .LoadAsync(Today, CancellationToken.None);

        Assert.True(stored!.IsPeriodStarted);
    }

    [Fact]
    public async Task A_day_on_which_an_earlier_cycle_ended_holds_no_entry_and_its_flow_closes_nothing()
    {
        var day = DateOnly.FromDateTime(Today);
        var api = new RecordingApi
        {
            History = new CycleHistorySnapshot(
            [
                new CycleObservation(Guid.NewGuid(), day.AddDays(-Length), day, Length),
                new CycleObservation(Guid.NewGuid(), day.AddDays(-4), null, 0)
            ], [])
        };
        var store = new CloudCycleDailyLogStore(api);

        Assert.Null(await store.LoadAsync(Today, CancellationToken.None));
        await store.SaveAsync(new CycleDailyLogRequest(Today, false, FlowIntensityDto.Medium, [],
            CyclePhase.Menstrual), CancellationToken.None);

        Assert.Equal("Menstrual", Assert.Single(api.Bodies).GetProperty("phase").GetString());
    }

    [Theory]
    [InlineData(true, null, "Menstrual", true)]
    [InlineData(false, CyclePhase.Ovulatory, "Ovulatory", false)]
    public async Task The_wire_says_whether_the_day_is_a_start(bool start, CyclePhase? phase, string sentPhase, bool sentStart)
    {
        var api = new RecordingApi();
        await new CloudCycleDailyLogStore(api).SaveAsync(
            new CycleDailyLogRequest(Today, start, FlowIntensityDto.Light, [], phase), CancellationToken.None);

        var body = Assert.Single(api.Bodies);
        Assert.Equal(sentPhase, body.GetProperty("phase").GetString());
        Assert.Equal(sentStart, body.GetProperty("isPeriodStart").GetBoolean());
    }

    [Fact]
    public async Task A_flow_with_neither_a_start_nor_a_phase_is_sent_without_a_phase()
    {
        var api = new RecordingApi();
        Assert.True(await new CloudCycleDailyLogStore(api).SaveAsync(
            new CycleDailyLogRequest(Today, false, FlowIntensityDto.Light, []), CancellationToken.None));

        var body = Assert.Single(api.Bodies);
        Assert.Equal(JsonValueKind.Null, body.GetProperty("phase").ValueKind);
        Assert.Equal("Light", body.GetProperty("flowIntensity").GetString());
    }

    [Fact]
    public async Task Symptoms_without_any_cycle_are_sent_without_one_and_without_a_phase()
    {
        var api = new RecordingApi();
        Assert.True(await new CloudCycleDailyLogStore(api).SaveAsync(
            new CycleDailyLogRequest(Today, false, null, [SymptomTypeDto.Headache]), CancellationToken.None));

        var body = Assert.Single(api.Bodies);
        Assert.Equal(JsonValueKind.Null, body.GetProperty("cycleId").ValueKind);
        Assert.Equal("Headache", body.GetProperty("type").GetString());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_phase_edit_tells_a_start_from_a_menstrual_correction(bool start)
    {
        var api = new RecordingApi();
        await new CloudCyclePhaseEditStore(api).SaveAsync(
            new CyclePhaseEditRequest(Today, CyclePhase.Menstrual, null, start), CancellationToken.None);
        Assert.Equal(start, Assert.Single(api.Bodies).GetProperty("isPeriodStart").GetBoolean());
    }

    [Theory]
    [InlineData(BackendApiStatus.Success, CyclePhaseEditOutcome.Saved)]
    [InlineData(BackendApiStatus.OfflineRejected, CyclePhaseEditOutcome.Unavailable)]
    public async Task Removing_a_start_names_its_day_on_the_wire(BackendApiStatus status, CyclePhaseEditOutcome outcome)
    {
        var api = new RecordingApi { DeleteStatus = status };
        var result = await new CloudCyclePhaseEditStore(api).RemoveStartAsync(Today, CancellationToken.None);
        Assert.Equal("/api/v1/cycle/history/starts/2026-12-18", Assert.Single(api.Deletes));
        Assert.Equal(outcome, result.Outcome);
    }

    [Fact]
    public async Task Every_period_start_action_is_an_explicit_start_and_a_phase_correction_is_not()
    {
        var rig = await Rig.CreateAsync(15);
        using var vm = rig.Vm;
        vm.StartPeriodTodayCommand.Execute(null);
        await vm.ConfirmAdvanceCommand.ExecuteAsync(null);

        vm.SelectCalendarDayCommand.Execute(vm.CalendarDays.Single(day => day.Date == Today));
        vm.SelectPeriodStartChoiceCommand.Execute(null);
        await vm.SaveDatePhaseCommand.ExecuteAsync(null);

        vm.SelectCalendarDayCommand.Execute(vm.CalendarDays.Single(day => day.Date == Today));
        vm.SelectPhaseOptionCommand.Execute(vm.PhaseEditOptions.Single(option => option.Phase == CyclePhase.Menstrual));
        await vm.SaveDatePhaseCommand.ExecuteAsync(null);

        var first = await Rig.CreateAsync(null);
        using var firstVm = first.Vm;
        firstVm.SelectCalendarDayCommand.Execute(firstVm.CalendarDays.Single(day => day.Date == Today));
        await firstVm.SaveFirstStartCommand.ExecuteAsync(null);

        Assert.Equal([true, true, false], rig.Edit.Saves.Select(save => save.IsPeriodStart));
        Assert.True(Assert.Single(first.Edit.Saves).IsPeriodStart);
    }

    [Fact]
    public void The_sheet_binds_the_row_under_the_flow_choices()
    {
        var root = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(TestFile())!, "..", ".."));
        var sheet = File.ReadAllText(Path.Combine(root, "src", "MuscleCuties.UI", "Controls", "Cycle",
            "CycleQuickLogBottomSheet.xaml"));
        var row = sheet.IndexOf("IsVisible=\"{Binding ShowsPeriodStartRow}\"", StringComparison.Ordinal);
        Assert.InRange(row, sheet.IndexOf("{Binding FlowOptions}", StringComparison.Ordinal),
            sheet.IndexOf("Cycle_QuickLog_SymptomsSection", StringComparison.Ordinal));
        foreach (var part in new[] { "{Binding IsPeriodStarted}", "{Binding TogglePeriodStartedCommand}",
                     "Cycle_Day_PeriodStartedThisDay", "Cycle_Day_PeriodStartedSupport" })
            Assert.Contains(part, sheet, StringComparison.Ordinal);
    }

    private static string TestFile([CallerFilePath] string thisFile = "") => thisFile;

    private static void Tap(CycleViewModel vm, FlowIntensityDto level) =>
        vm.SelectFlowCommand.Execute(vm.FlowOptions.Single(option => option.Intensity == level));

    private sealed record Rig(CycleViewModel Vm, DailyLog Log, PhaseEdit Edit)
    {
        /// <summary>A page whose open cycle has today as the given day; null means no cycle at all.</summary>
        public static async Task<Rig> CreateAsync(int? cycleDay, int? menstrualLogDay = null, bool closedCycleBefore = false,
            bool phaseFreeFlow = false)
        {
            var start = Today.AddDays(1 - (cycleDay ?? 1));
            var phase = menstrualLogDay is not null
                ? CyclePhase.Menstrual
                : CycleContractMapper.ToDto(CyclePhaseRule.CalculatePhase(cycleDay ?? 0, Length));
            List<CycleHistoryItem> history = cycleDay is null ? [] : [new CycleHistoryItem(3, start, null, 0)];
            if (closedCycleBefore) history.Insert(0, new CycleHistoryItem(2, start.AddDays(-Length), start, Length));
            IReadOnlyList<CyclePhaseEntry> logs = menstrualLogDay is { } logged
                ? [new CyclePhaseEntry(1, 3, CyclePhase.Menstrual, FlowIntensityDto.Light, start.AddDays(logged - 1), null, start)]
                : phaseFreeFlow
                    ? [new CyclePhaseEntry(1, null, CyclePhase.Unknown, FlowIntensityDto.Light, Today, null, Today)]
                    : [];
            var snapshot = new CycleOverviewSnapshot(new CyclePredictionSummary(cycleDay is not null,
                cycleDay is null ? null : start, cycleDay ?? 0, Length, phase, null, 0, null, null, null, "profile"),
                logs, [], history);
            var log = new DailyLog();
            // The answer from the server is still on its way, so the sheet shows what the page already knows.
            if (closedCycleBefore) log.Pending = new TaskCompletionSource<CycleDailyLogSnapshot?>();
            var edit = new PhaseEdit();
            var vm = new CycleViewModel(new Overview(snapshot), new CyclePhaseProjectionUseCase(), log, edit,
                new Refresh(), new Dashboard(), currentDateProvider: () => Today);
            await vm.LoadDataCommand.ExecuteAsync(null);
            return new Rig(vm, log, edit);
        }
    }

    private sealed class Overview(CycleOverviewSnapshot snapshot) : ICycleOverviewUseCase
    {
        public Task<CycleOverviewSnapshot?> LoadAsync(DateTime rangeStart, DateTime rangeEnd,
            CancellationToken cancellationToken = default) => Task.FromResult<CycleOverviewSnapshot?>(snapshot);
    }

    private sealed class DailyLog : ICycleDailyLogUseCase
    {
        public CycleDailyLogSnapshot? Stored { get; set; }
        public TaskCompletionSource<CycleDailyLogSnapshot?>? Pending { get; set; }
        public TaskCompletionSource<bool>? SaveResult { get; set; }
        public List<CycleDailyLogRequest> Saves { get; } = [];

        public Task<CycleDailyLogSnapshot?> LoadAsync(DateTime date, CancellationToken cancellationToken = default) =>
            Pending?.Task ?? Task.FromResult(Stored);

        public Task<bool> SaveAsync(CycleDailyLogRequest request, CancellationToken cancellationToken = default)
        {
            Saves.Add(request);
            return SaveResult?.Task ?? Task.FromResult(true);
        }
    }

    private sealed class PhaseEdit : ICyclePhaseEditUseCase
    {
        public Task<CyclePhaseEditResult> RemoveStartAsync(DateTime date, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public List<CyclePhaseEditRequest> Saves { get; } = [];

        public Task<CyclePhaseEditResult> SaveAsync(CyclePhaseEditRequest request,
            CancellationToken cancellationToken = default)
        {
            Saves.Add(request);
            return Task.FromResult(CyclePhaseEditResult.Saved);
        }
    }

    private sealed class Refresh : IProfileRefreshNotifier
    {
        public void InvalidateAll() { }
        public void InvalidateWorkoutAndDashboard() { }
        public void InvalidateDashboard() { }
    }

    private sealed class Dashboard : IDashboardOverviewUseCase
    {
        public Task<DashboardOverviewResponse> LoadAsync(DashboardOverviewRequest request,
            CancellationToken ct = default) => throw new NotSupportedException();
        public Task<DashboardCalendarResponse> LoadCalendarAsync(DashboardCalendarRequest request,
            CancellationToken ct = default) => throw new NotSupportedException();
    }

    /// <summary>Records every written body and answers each write as saved.</summary>
    private sealed class RecordingApi : IMuscleCutiesBackendApiClient
    {
        public List<JsonElement> Bodies { get; } = [];
        public CycleHistorySnapshot History { get; init; } = new([], []);

        public Task<BackendApiResponse<TResponse>> GetAsync<TResponse>(string relativePath,
            CancellationToken cancellationToken = default) => Task.FromResult(new BackendApiResponse<TResponse>(
            BackendApiStatus.Success, typeof(TResponse) == typeof(CycleHistorySnapshot)
                ? (TResponse)(object)History
                : (TResponse)(object)new ServerCycleOverview(null!, History, [], string.Empty, string.Empty)));

        public Task<BackendApiResponse<TResponse>> SendMutationAsync<TRequest, TResponse>(HttpMethod method,
            string relativePath, TRequest payload, string? idempotencyKey = null,
            CancellationToken cancellationToken = default)
        {
            Bodies.Add(JsonSerializer.SerializeToElement<object>(payload!));
            return Task.FromResult(new BackendApiResponse<TResponse>(BackendApiStatus.Success,
                JsonSerializer.Deserialize<TResponse>("{\"Outcome\":\"Saved\"}")));
        }

        public List<string> Deletes { get; } = [];
        public BackendApiStatus DeleteStatus { get; init; } = BackendApiStatus.Success;

        public Task<BackendApiResponse<bool>> DeleteAsync(string relativePath, string? idempotencyKey = null,
            CancellationToken cancellationToken = default)
        {
            Deletes.Add(relativePath);
            return Task.FromResult(new BackendApiResponse<bool>(DeleteStatus, DeleteStatus == BackendApiStatus.Success));
        }
    }
}
