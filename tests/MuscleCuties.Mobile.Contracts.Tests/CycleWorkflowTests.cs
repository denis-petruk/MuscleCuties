using MuscleCuties.UI.Models.UI.Cycle;
using MuscleCuties.UI.Services.Dashboard;
using MuscleCuties.UI.Services.Localization;
using MuscleCuties.UI.Services.Profile;
using MuscleCuties.UI.ViewModels.Cycle;
using MuscleCuties.UseCases.Features.Caching;
using MuscleCuties.UseCases.Features.Cycle.Contracts;
using MuscleCuties.UseCases.Features.Cycle.DailyLog;
using MuscleCuties.UseCases.Features.Cycle.Overview;
using MuscleCuties.UseCases.Features.Cycle.PhaseEdit;
using MuscleCuties.UseCases.Features.Dashboard.Overview;
using MuscleCuties.UseCases.Features.Dashboard.Overview.Contracts;
using MuscleCuties.UseCases.Features.Profile.UnitsDisplay;
using Xunit;
using CyclePhase = MuscleCuties.UseCases.Features.Cycle.Contracts.CyclePhaseDto;

namespace MuscleCuties.Mobile.Contracts.Tests;

/// <summary>P5 Cycle workflow class: the B13 orbit and phase key, unknown timing, the hidden-state list and the page
/// about each phase, all read from real view-model data with no writes.</summary>
public sealed class CycleWorkflowTests
{
    private static readonly DateTime Today = new(2026, 12, 18);

    [Fact]
    public async Task Orbit_and_phase_key_show_labelled_phases_for_today()
    {
        var (vm, _, dailyLog, phaseEdit) = await CreateAsync(Snapshot());
        using (vm)
        {
            Assert.True(vm.HasOrbitDay);
            Assert.False(vm.IsCycleEmpty);
            Assert.True(vm.ShowsOrbit);
            Assert.True(vm.ShowsPastCyclesRow);
            Assert.Equal(28, vm.OrbitDays.Count);
            Assert.Single(vm.OrbitDays, day => day.IsCurrent);
            Assert.Equal(3, vm.OrbitDays.Single(day => day.IsCurrent).Day);
            Assert.Equal(UiTextCatalog.Format("Cycle_Bloom_OrbitDayFormat", 3), vm.OrbitDayText);
            Assert.Equal(UiTextCatalog.Format("Cycle_Bloom_OrbitOfFormat", 28), vm.OrbitCaptionText);
            Assert.Equal(UiTextCatalog.Format("Cycle_Bloom_NextPeriodFormat", 26), vm.NextPeriodText);
            Assert.Equal(UiTextCatalog.Get("Cycle_Phase_Menstrual_Name"), vm.OrbitPhaseLabel);
            Assert.Equal(CyclePhase.Menstrual, vm.OrbitDays[0].Phase);
            Assert.Equal(CyclePhase.Menstrual, vm.OrbitDays[4].Phase);
            Assert.Equal(CyclePhase.Luteal, vm.OrbitDays[27].Phase);
            Assert.All(vm.OrbitDays, day => Assert.NotEqual(CyclePhase.Unknown, day.Phase));

            var key = vm.PhaseKeyItems;
            Assert.Equal(
            [
                UiTextCatalog.Get("Cycle_Bloom_KeyMenstrual"), UiTextCatalog.Get("Cycle_Bloom_KeyFollicular"),
                UiTextCatalog.Get("Cycle_Bloom_KeyOvulatory"), UiTextCatalog.Get("Cycle_Bloom_KeyLuteal")
            ], key.Select(item => item.Name).ToArray());
            Assert.Equal(UiTextCatalog.Get("Cycle_Bloom_Today"), key[0].Window);
            Assert.True(key[0].IsCurrent);
            Assert.All(key.Skip(1), item => Assert.False(item.IsCurrent));
            foreach (var item in key.Skip(1))
            {
                var phaseDays = vm.OrbitDays.Where(day => day.Phase == item.Phase).Select(day => day.Day).ToList();
                var expected = phaseDays[0] == phaseDays[^1]
                    ? UiTextCatalog.Format("Cycle_Bloom_DaySingleFormat", phaseDays[0])
                    : UiTextCatalog.Format("Cycle_Bloom_DayRangeFormat", phaseDays[0], phaseDays[^1]);
                Assert.Equal(expected, item.Window);
                Assert.NotEmpty(item.Window);
            }

            Assert.All(key, item => Assert.False(string.IsNullOrWhiteSpace(item.IconSource)));
            Assert.All(key, item => Assert.Contains(item.Name, item.AccessibilityText, StringComparison.Ordinal));
            Assert.Equal(0, dailyLog.SaveCount);
            Assert.Equal(0, phaseEdit.SaveCount);
        }
    }

    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 0)]
    public async Task Unknown_timing_marks_no_day_and_invents_no_phase(bool active, int day)
    {
        var snapshot = Snapshot(active: active, day: day, phase: active ? CyclePhase.Luteal : CyclePhase.Unknown);
        var (vm, _, _, _) = await CreateAsync(snapshot);
        using (vm)
        {
            Assert.False(vm.HasOrbitDay);
            Assert.Empty(vm.OrbitDays);
            Assert.Equal(string.Empty, vm.OrbitDayText);
            Assert.Equal(string.Empty, vm.OrbitCaptionText);
            Assert.Equal(string.Empty, vm.OrbitPhaseLabel);
            Assert.Equal(string.Empty, vm.NextPeriodText);
            Assert.Equal(4, vm.PhaseKeyItems.Count);
            Assert.All(vm.PhaseKeyItems, item => Assert.Equal(string.Empty, item.Window));
            Assert.All(vm.PhaseKeyItems, item => Assert.False(item.IsCurrent));
            Assert.DoesNotContain(UiTextCatalog.Format("Cycle_Bloom_OrbitDayFormat", 0), vm.OrbitAccessibilityText,
                StringComparison.Ordinal);
            Assert.Equal(UiTextCatalog.Get("Cycle_Bloom_OrbitUnknownAccessibility"), vm.OrbitAccessibilityText);
            // The page then shows one sentence and one action, not an orbit without a day.
            Assert.True(vm.IsCycleEmpty);
            Assert.False(vm.ShowsOrbit);
            Assert.Equal(vm.HasCompletedCycles, vm.ShowsPastCyclesRow);
        }
    }

    [Fact]
    public async Task Past_cycles_ignore_an_incomplete_cycle_with_no_length()
    {
        var snapshot = Snapshot(history: [new CycleHistoryItem(1, Today, null, 0)]);
        var (vm, _, _, _) = await CreateAsync(snapshot);
        using (vm)
        {
            Assert.Equal(UiTextCatalog.Get("Cycle_Bloom_NoCompletedCycles"), vm.PastCyclesSupportText);
        }
    }

    [Fact]
    public async Task Hidden_state_lists_logged_flow_and_symptoms_without_phase_detail()
    {
        var snapshot = Snapshot(logs:
        [
            new CyclePhaseEntry(1, 1, CyclePhase.Menstrual, FlowIntensityDto.Heavy, Today.AddDays(-1), null,
                Today.AddDays(-1))
        ], symptoms:
        [
            new CycleSymptomEntry(1, 1, Today.AddDays(-1), SymptomTypeDto.Cramps, 2, null),
            new CycleSymptomEntry(2, 1, Today.AddDays(-2), SymptomTypeDto.Headache, 1, null)
        ]);
        var (vm, ctx, dailyLog, phaseEdit) = await CreateAsync(snapshot, visible: false);
        using (vm)
        {
            Assert.True(ctx.IsHidden);
            Assert.True(vm.IsPhaseHidden);
            Assert.False(vm.IsPhaseVisible);
            Assert.False(vm.HasKnownVisiblePhase);
            Assert.Equal(2, vm.LoggedEntries.Count);
            Assert.True(vm.HasLoggedEntries);
            var combined = string.Join(" | ", vm.LoggedEntries.Select(entry => $"{entry.DateText} {entry.DetailText}"));
            Assert.Contains(UiTextCatalog.Get("Cycle_QuickLog_FlowHeavy"), combined, StringComparison.Ordinal);
            Assert.Contains(UiTextCatalog.Get("Cycle_QuickLog_SymptomCramps"), combined, StringComparison.Ordinal);
            Assert.Contains(UiTextCatalog.Get("Cycle_QuickLog_SymptomHeadache"), combined, StringComparison.Ordinal);
            Assert.DoesNotContain(UiTextCatalog.Get("Cycle_Phase_Menstrual_Name"), combined, StringComparison.Ordinal);
            Assert.DoesNotContain(vm.OrbitDayText.Length > 0 ? vm.OrbitDayText : "\u0000", combined, StringComparison.Ordinal);
            Assert.Equal(0, dailyLog.SaveCount);
            Assert.Equal(0, phaseEdit.SaveCount);
        }
    }

    [Fact]
    public async Task Phase_page_tells_about_the_phase_and_its_estimated_days()
    {
        var vm = new CyclePhaseDetailViewModel(() => Task.CompletedTask, null, new StubOverview(Snapshot()),
            new CyclePhaseProjectionUseCase(), () => Today);

        await vm.LoadAsync(CyclePhase.Menstrual);

        AssertTellsAbout(vm, CyclePhase.Menstrual);
        Assert.True(vm.HasWindow);
        Assert.Equal(UiTextCatalog.Format("Cycle_Phase_WindowNowFormat",
            UiTextCatalog.Format("Cycle_Bloom_DayRangeFormat", 1, 5)), vm.WindowText);
    }

    [Theory]
    [InlineData(CyclePhase.Follicular)]
    [InlineData(CyclePhase.Ovulatory)]
    [InlineData(CyclePhase.Luteal)]
    public async Task Phase_page_opens_the_other_phases_in_place(CyclePhase other)
    {
        var vm = new CyclePhaseDetailViewModel(() => Task.CompletedTask, null, new StubOverview(Snapshot()),
            new CyclePhaseProjectionUseCase(), () => Today);
        await vm.LoadAsync(CyclePhase.Menstrual);
        Assert.Equal(4, vm.PhaseChoices.Count);

        var choice = vm.PhaseChoices.Single(item => item.Phase == other);
        Assert.False(choice.IsSelected);
        choice.SelectCommand.Execute(null);

        AssertTellsAbout(vm, other);
        // The days are those of the cycle key on the tab, and only the phase she is in is marked as now.
        var days = CycleOrbitBuilder.BuildDays(new CyclePhaseProjectionUseCase(), Snapshot().Prediction, Today)
            .Where(day => day.Phase == other).Select(day => day.Day).ToList();
        Assert.Equal(CycleOrbitBuilder.DescribeDays(days), vm.WindowText);
        Assert.NotEmpty(vm.WindowText);

        vm.PhaseChoices[0].SelectCommand.Execute(null);
        AssertTellsAbout(vm, CyclePhase.Menstrual);
    }

    [Fact]
    public async Task Phase_page_without_cycle_timing_invents_no_days_and_still_opens_the_log()
    {
        var overview = new StubOverview(Snapshot(active: false, day: 0, phase: CyclePhase.Unknown));
        var opened = false;
        var vm = new CyclePhaseDetailViewModel(
            () => Task.CompletedTask,
            () =>
            {
                opened = true;
                return Task.CompletedTask;
            },
            overview,
            new CyclePhaseProjectionUseCase(),
            () => Today);

        await vm.LoadAsync(CyclePhase.Luteal);

        AssertTellsAbout(vm, CyclePhase.Luteal);
        Assert.False(vm.HasWindow);
        Assert.Equal(string.Empty, vm.WindowText);

        await vm.LogHowIFeelCommand.ExecuteAsync(null);
        Assert.True(opened);
    }

    [Fact]
    public async Task A_phase_chosen_while_the_days_load_stays_on_screen()
    {
        var answer = new TaskCompletionSource<CycleOverviewSnapshot?>();
        var vm = new CyclePhaseDetailViewModel(() => Task.CompletedTask, null, new PendingOverview(answer.Task),
            new CyclePhaseProjectionUseCase(), () => Today);
        var load = vm.LoadAsync(CyclePhase.Menstrual);
        AssertTellsAbout(vm, CyclePhase.Menstrual);

        vm.PhaseChoices[3].SelectCommand.Execute(null);
        answer.SetResult(Snapshot());
        await load;

        AssertTellsAbout(vm, CyclePhase.Luteal);
        Assert.True(vm.HasWindow);
    }

    private static void AssertTellsAbout(CyclePhaseDetailViewModel vm, CyclePhase phase)
    {
        Assert.Equal(UiTextCatalog.Format("Cycle_Bloom_GuideHeadingFormat",
            UiTextCatalog.Get($"Cycle_Phase_{phase}_Name")), vm.Heading);
        Assert.Equal(CyclePhaseAssets.GetIconSource(phase), vm.IconSource);
        Assert.Equal(UiTextCatalog.Get($"Cycle_Phase_{phase}_Hormonal"), vm.OverviewText);
        Assert.Equal(UiTextCatalog.Get($"Cycle_Phase_{phase}_Training"), vm.TrainingText);
        Assert.Equal(UiTextCatalog.Get($"Cycle_Phase_{phase}_Nutrition"), vm.FoodText);
        Assert.Equal(UiTextCatalog.Get($"Cycle_Phase_{phase}_Recovery"), vm.RecoveryText);
        Assert.Equal(UiTextCatalog.Get($"Cycle_Phase_{phase}_QuickRule"), vm.QuickRuleText);
        Assert.Equal(phase, Assert.Single(vm.PhaseChoices, choice => choice.IsSelected).Phase);
    }

    private static async Task<(CycleViewModel Vm, AdaptivePhaseContext Ctx, CountingDailyLog DailyLog,
        CountingPhaseEdit PhaseEdit)> CreateAsync(CycleOverviewSnapshot snapshot, bool visible = true)
    {
        var storage = new FakeStorage();
        if (!visible)
            storage.Values["privacy.phase.hidden.7"] = "1";
        var harness = new StubOverview(snapshot) { UserId = 7 };
        var ctx = new AdaptivePhaseContext(harness, harness, new PhaseVisibilityStore(storage), () => Today);
        await ctx.RefreshAsync();
        var dailyLog = new CountingDailyLog();
        var phaseEdit = new CountingPhaseEdit();
        var vm = new CycleViewModel(harness, new CyclePhaseProjectionUseCase(), dailyLog, phaseEdit,
            new CountingRefresh(), new UnusedDashboard(), currentDateProvider: () => Today,
            adaptivePhaseContext: ctx);
        await vm.LoadDataCommand.ExecuteAsync(null);
        return (vm, ctx, dailyLog, phaseEdit);
    }

    private static readonly Guid CycleAccount = Guid.Parse("33333333-3333-3333-3333-333333333333");

    // The snapshot cache keeps only days near its clock, and the cache rig's clock is this day.
    private static readonly DateTime CacheDay = new(2026, 12, 22);

    private static CycleTabSnapshot TabFor(CycleOverviewSnapshot overview, DateTime day)
    {
        var rangeStart = new DateOnly(day.Year, day.Month, 1);
        var rangeEnd = new DateOnly(day.Year, day.Month, DateTime.DaysInMonth(day.Year, day.Month));
        return new CycleTabSnapshot(rangeStart, rangeEnd, overview, overview.Prediction.CurrentPhase);
    }

    private static CachedScreen<CycleTabSnapshot> TabScreen(CacheRig rig) =>
        new(rig.Cache, rig.Clock, "cycle-tab", 1, dateBound: true,
            comparer: JsonValueEqualityComparer<CycleTabSnapshot>.Instance);

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        for (var attempt = 0; attempt < 400 && !condition(); attempt++)
            await Task.Delay(5);
        Assert.True(condition(), "The condition was not reached in time.");
    }

    [Fact]
    public async Task Cached_cycle_tab_paints_before_the_live_overview_answers_and_shows_no_cover()
    {
        using var rig = new CacheRig();
        await rig.Cache.ActivateAccountAsync(CycleAccount);
        var scope = new ScreenScope(CycleAccount, DateOnly.FromDateTime(CacheDay));
        // An earlier session saved this copy.
        Assert.Equal(ScreenRefreshResult.Applied, await TabScreen(rig).RefreshAsync(scope,
            _ => Task.FromResult(TabFor(Snapshot(day: 3, phase: CyclePhase.Menstrual), CacheDay))));

        // A restart: a new screen object and a live answer that is still on the way.
        var gate = new TaskCompletionSource<CycleOverviewSnapshot?>();
        var vm = new CycleViewModel(new GatedOverview(gate), new CyclePhaseProjectionUseCase(), new CountingDailyLog(),
            new CountingPhaseEdit(), new CountingRefresh(), new UnusedDashboard(), currentDateProvider: () => CacheDay,
            tabScreen: TabScreen(rig), accountIdProvider: _ => Task.FromResult<Guid?>(CycleAccount));

        var load = vm.LoadDataCommand.ExecuteAsync(null);
        await WaitUntilAsync(() => vm.HasCycleContent);

        Assert.Equal(3, vm.CurrentDay);
        Assert.False(vm.IsPageLoading);
        Assert.False(load.IsCompleted);

        gate.SetResult(Snapshot(day: 4, phase: CyclePhase.Follicular));
        await load;
        Assert.Equal(4, vm.CurrentDay);
        Assert.False(vm.IsPageLoading);
    }

    [Fact]
    public async Task After_an_invalidation_the_saved_phase_is_not_painted_as_today()
    {
        using var rig = new CacheRig();
        await rig.Cache.ActivateAccountAsync(CycleAccount);
        var scope = new ScreenScope(CycleAccount, DateOnly.FromDateTime(CacheDay));
        await TabScreen(rig).RefreshAsync(scope,
            _ => Task.FromResult(TabFor(Snapshot(day: 3, phase: CyclePhase.Menstrual), CacheDay)));

        var gate = new TaskCompletionSource<CycleOverviewSnapshot?>();
        var vm = new CycleViewModel(new GatedOverview(gate), new CyclePhaseProjectionUseCase(), new CountingDailyLog(),
            new CountingPhaseEdit(), new CountingRefresh(), new UnusedDashboard(), currentDateProvider: () => CacheDay,
            tabScreen: TabScreen(rig), accountIdProvider: _ => Task.FromResult<Guid?>(CycleAccount));

        vm.Invalidate();
        var load = vm.LoadDataCommand.ExecuteAsync(null);
        await Task.Delay(50);

        // The copy is skipped after an invalidation, and with no copy the page still waits for its first answer.
        Assert.False(vm.HasCycleContent);
        Assert.True(vm.IsPageLoading);

        gate.SetResult(Snapshot(day: 4, phase: CyclePhase.Follicular));
        await load;
        Assert.Equal(4, vm.CurrentDay);
    }

    [Fact]
    public async Task The_page_shows_the_logged_day_when_the_app_start_has_already_read_the_same_answer()
    {
        using var rig = new CacheRig();
        await rig.Cache.ActivateAccountAsync(CycleAccount);
        var scope = new ScreenScope(CycleAccount, DateOnly.FromDateTime(CacheDay));
        var overview = Snapshot(day: 1, phase: CyclePhase.Menstrual);
        await TabScreen(rig).RefreshAsync(scope, _ => Task.FromResult(TabFor(overview, CacheDay)));
        var gate = new TaskCompletionSource<CycleOverviewSnapshot?>();
        gate.SetResult(overview);
        var vm = new CycleViewModel(new GatedOverview(gate), new CyclePhaseProjectionUseCase(), new CountingDailyLog(),
            new CountingPhaseEdit(), new CountingRefresh(), new UnusedDashboard(), currentDateProvider: () => CacheDay,
            tabScreen: TabScreen(rig), accountIdProvider: _ => Task.FromResult<Guid?>(CycleAccount));

        // The start restores the phase from the saved copy, and the restored phase marks this page stale.
        Assert.NotNull(await vm.ReadSavedOverviewAsync(CancellationToken.None));
        vm.Invalidate();
        await vm.LoadDataCommand.ExecuteAsync(null);

        Assert.True(vm.HasCycleContent);
        Assert.True(vm.HasOrbitDay);
        Assert.Equal(1, vm.CurrentDay);
        Assert.False(vm.IsCycleEmpty);
        Assert.NotEqual("\u00A0", vm.LoggedTodayRowText);
    }

    [Fact]
    public async Task A_failed_refresh_after_a_cycle_edit_leaves_no_old_copy_for_the_next_start()
    {
        using var rig = new CacheRig();
        await rig.Cache.ActivateAccountAsync(CycleAccount);
        var scope = new ScreenScope(CycleAccount, DateOnly.FromDateTime(CacheDay));
        await TabScreen(rig).RefreshAsync(scope,
            _ => Task.FromResult(TabFor(Snapshot(day: 3, phase: CyclePhase.Menstrual), CacheDay)));

        // The owner logs a change, the refresh goes offline.
        var vm = new CycleViewModel(new FailingOverview(), new CyclePhaseProjectionUseCase(), new CountingDailyLog(),
            new CountingPhaseEdit(), new CountingRefresh(), new UnusedDashboard(), currentDateProvider: () => CacheDay,
            tabScreen: TabScreen(rig), accountIdProvider: _ => Task.FromResult<Guid?>(CycleAccount));
        vm.Invalidate();
        await vm.LoadDataCommand.ExecuteAsync(null);

        // The next start must not paint the pre-edit copy.
        var restarted = await TabScreen(rig).HydrateAsync(scope);
        Assert.Null(restarted);
    }

    private sealed class FailingOverview : ICycleOverviewUseCase
    {
        public Task<CycleOverviewSnapshot?> LoadAsync(DateTime rangeStart, DateTime rangeEnd,
            CancellationToken cancellationToken = default) =>
            throw new HttpRequestException("offline");
    }

    [Fact]
    public void Cycle_tab_comparer_treats_equal_content_as_unchanged_and_a_new_phase_as_changed()
    {
        var comparer = JsonValueEqualityComparer<CycleTabSnapshot>.Instance;
        var history = new List<CycleHistoryItem> { new(1, Today.AddDays(-30), Today.AddDays(-28), 28) };
        var first = TabFor(Snapshot(day: 3, phase: CyclePhase.Menstrual, history: history), CacheDay);
        var sameContent = TabFor(Snapshot(day: 3, phase: CyclePhase.Menstrual, history: [new(1, Today.AddDays(-30), Today.AddDays(-28), 28)]), CacheDay);
        var otherPhase = TabFor(Snapshot(day: 3, phase: CyclePhase.Follicular, history: history), CacheDay);

        Assert.True(comparer.Equals(first, sameContent));
        Assert.Equal(comparer.GetHashCode(first), comparer.GetHashCode(sameContent));
        Assert.False(comparer.Equals(first, otherPhase));
    }

    private sealed class GatedOverview(TaskCompletionSource<CycleOverviewSnapshot?> gate) : ICycleOverviewUseCase
    {
        public async Task<CycleOverviewSnapshot?> LoadAsync(DateTime rangeStart, DateTime rangeEnd,
            CancellationToken cancellationToken = default) => await gate.Task;
    }

    private static CycleOverviewSnapshot Snapshot(
        CyclePhase phase = CyclePhase.Menstrual,
        bool active = true,
        int day = 3,
        int length = 28,
        int daysUntilPeriod = 26,
        IReadOnlyList<CycleHistoryItem>? history = null,
        IReadOnlyList<CyclePhaseEntry>? logs = null,
        IReadOnlyList<CycleSymptomEntry>? symptoms = null) =>
        new(new CyclePredictionSummary(
                active,
                active ? Today.AddDays(-(day - 1)) : null,
                day,
                length,
                phase,
                active ? Today.AddDays(daysUntilPeriod) : null,
                daysUntilPeriod,
                null,
                null,
                null,
                "personal"),
            logs ?? [],
            symptoms ?? [],
            history ?? []);

    private sealed class StubOverview(CycleOverviewSnapshot snapshot) : ICurrentProfileUserIdProvider, ICycleOverviewUseCase
    {
        public int UserId { get; set; } = 7;
        public Task<int> GetCurrentUserIdAsync(CancellationToken cancellationToken = default) => Task.FromResult(UserId);
        public Task<CycleOverviewSnapshot?> LoadAsync(DateTime rangeStart, DateTime rangeEnd,
            CancellationToken cancellationToken = default) => Task.FromResult<CycleOverviewSnapshot?>(snapshot);
    }

    private sealed class PendingOverview(Task<CycleOverviewSnapshot?> answer) : ICycleOverviewUseCase
    {
        public Task<CycleOverviewSnapshot?> LoadAsync(DateTime rangeStart, DateTime rangeEnd,
            CancellationToken cancellationToken = default) => answer;
    }

    private sealed class CountingDailyLog : ICycleDailyLogUseCase
    {
        public int SaveCount { get; private set; }
        public Task<CycleDailyLogSnapshot?> LoadAsync(DateTime date, CancellationToken cancellationToken = default) =>
            Task.FromResult<CycleDailyLogSnapshot?>(null);
        public Task<bool> SaveAsync(CycleDailyLogRequest request, CancellationToken cancellationToken = default)
        {
            SaveCount++;
            return Task.FromResult(true);
        }
    }

    private sealed class CountingPhaseEdit : ICyclePhaseEditUseCase
    {
        public Task<CyclePhaseEditResult> RemoveStartAsync(DateTime date, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public int SaveCount { get; private set; }
        public Task<CyclePhaseEditResult> SaveAsync(CyclePhaseEditRequest request,
            CancellationToken cancellationToken = default)
        {
            SaveCount++;
            return Task.FromResult(CyclePhaseEditResult.Saved);
        }
    }

    private sealed class CountingRefresh : IProfileRefreshNotifier
    {
        public void InvalidateAll() { }
        public void InvalidateWorkoutAndDashboard() { }
        public void InvalidateDashboard() { }
    }

    private sealed class UnusedDashboard : IDashboardOverviewUseCase
    {
        public Task<DashboardOverviewResponse> LoadAsync(DashboardOverviewRequest request,
            CancellationToken ct = default) => throw new NotSupportedException();
        public Task<DashboardCalendarResponse> LoadCalendarAsync(DashboardCalendarRequest request,
            CancellationToken ct = default) => throw new NotSupportedException();
    }

    private sealed class FakeStorage : IProtectedPhaseVisibilityStorage
    {
        public Dictionary<string, string> Values { get; } = new();
        public Task<string?> GetAsync(string key, CancellationToken cancellationToken = default) =>
            Task.FromResult(Values.TryGetValue(key, out var value) ? value : null);
        public Task SetAsync(string key, string value, CancellationToken cancellationToken = default)
        {
            Values[key] = value;
            return Task.CompletedTask;
        }
        public Task RemoveAsync(string key, CancellationToken cancellationToken = default)
        {
            Values.Remove(key);
            return Task.CompletedTask;
        }
    }
}
