using MuscleCuties.Infrastructure.Cloud;
using MuscleCuties.UI.ViewModels.Workout;
using MuscleCuties.UseCases.Features.Workout.Planning;
using MuscleCuties.UI.Models.UI.Cycle;
using MuscleCuties.UI.Services.Dashboard;
using MuscleCuties.UI.Services.Profile;
using MuscleCuties.UI.ViewModels.Cycle;
using MuscleCuties.UI.ViewModels.Dashboard;
using MuscleCuties.UI.ViewModels.Profile;
using MuscleCuties.UseCases.Features.Cycle.Contracts;
using MuscleCuties.UseCases.Features.Cycle.DailyLog;
using MuscleCuties.UseCases.Features.Cycle.Overview;
using MuscleCuties.UseCases.Features.Cycle.PhaseEdit;
using MuscleCuties.UseCases.Features.Dashboard.CheckIn.Contracts;
using MuscleCuties.UseCases.Features.Dashboard.Overview.Contracts;
using MuscleCuties.UseCases.Features.Profile.UnitsDisplay;
using MuscleCuties.UseCases.Features.Profile.UnitsDisplay.Contracts;
using MuscleCuties.UseCases.Features.Workout.Injury;
using Xunit;

namespace MuscleCuties.Mobile.Contracts.Tests;

public sealed class AdaptivePhaseContextTests
{
    private static readonly DateTime Today = new(2026, 12, 18);

    [Fact]
    public void Initial_state_is_neutral_and_private()
    {
        var ctx = CreateContext(out _);

        Assert.Equal(CyclePhaseDto.Unknown, ctx.CurrentPhase);
        Assert.True(ctx.IsHidden);
        Assert.False(ctx.HasKnownPhase);
        Assert.Equal(AdaptivePhaseOutcome.Unresolved, ctx.Outcome);
    }

    [Theory]
    [InlineData(CyclePhaseDto.Menstrual)]
    [InlineData(CyclePhaseDto.Follicular)]
    [InlineData(CyclePhaseDto.Ovulatory)]
    [InlineData(CyclePhaseDto.Luteal)]
    public async Task Resolves_each_known_phase_for_today(CyclePhaseDto phase)
    {
        var ctx = CreateContext(out var harness, snapshot: Snapshot(phase));

        await ctx.RefreshAsync();

        Assert.Equal(phase, ctx.CurrentPhase);
        Assert.False(ctx.IsHidden);
        Assert.True(ctx.HasKnownPhase);
        Assert.Equal(AdaptivePhaseOutcome.Resolved, ctx.Outcome);
        Assert.Equal((Today, Today), harness.RequestedRange);
    }

    [Theory]
    [InlineData(CyclePhaseDto.Unknown, true, 5, null, AdaptivePhaseOutcome.Unknown)]
    [InlineData(CyclePhaseDto.Follicular, false, 5, null, AdaptivePhaseOutcome.Ambiguous)]
    [InlineData(CyclePhaseDto.Follicular, true, 0, null, AdaptivePhaseOutcome.Ambiguous)]
    [InlineData(CyclePhaseDto.Follicular, true, 5, "2026-12-19", AdaptivePhaseOutcome.Ambiguous)]
    public async Task Unknown_or_invalid_prediction_stays_neutral(CyclePhaseDto phase, bool active, int day,
        string? futureStart, AdaptivePhaseOutcome expectedOutcome)
    {
        var start = new DateTime(2026, 12, 1);
        if (futureStart is not null)
            start = DateTime.Parse(futureStart);
        var snapshot = Snapshot(phase, active: active, day: day, cycleStart: start);
        var ctx = CreateContext(out _, snapshot: snapshot);

        await ctx.RefreshAsync();

        Assert.Equal(CyclePhaseDto.Unknown, ctx.CurrentPhase);
        Assert.False(ctx.HasKnownPhase);
        Assert.Equal(expectedOutcome, ctx.Outcome);
    }

    [Fact]
    public async Task Stale_cached_prediction_is_rejected()
    {
        var stale = Snapshot(CyclePhaseDto.Luteal, cachedAsOf: Today.AddDays(-1));
        var ctx = CreateContext(out _, snapshot: stale);
        await ctx.RefreshAsync();
        Assert.Equal(CyclePhaseDto.Unknown, ctx.CurrentPhase);
        Assert.Equal(AdaptivePhaseOutcome.Stale, ctx.Outcome);

        var freshCache = Snapshot(CyclePhaseDto.Luteal, cachedAsOf: Today);
        var freshCtx = CreateContext(out _, snapshot: freshCache);
        await freshCtx.RefreshAsync();
        Assert.Equal(CyclePhaseDto.Luteal, freshCtx.CurrentPhase);
    }

    [Fact]
    public async Task Overview_read_failure_stays_neutral()
    {
        var ctx = CreateContext(out var harness, snapshot: Snapshot(CyclePhaseDto.Luteal));
        harness.Throw = true;

        await ctx.RefreshAsync();

        Assert.Equal(CyclePhaseDto.Unknown, ctx.CurrentPhase);
        Assert.False(ctx.HasKnownPhase);
        Assert.Equal(AdaptivePhaseOutcome.ReadFailure, ctx.Outcome);
    }

    [Fact]
    public async Task A_saved_copy_gives_the_phase_before_the_server_and_keeps_it_through_the_refresh()
    {
        var ctx = CreateContext(out var harness, snapshot: Snapshot(CyclePhaseDto.Luteal));
        var saved = Snapshot(CyclePhaseDto.Luteal);
        await ctx.RestoreAsync(_ => Task.FromResult<CycleOverviewSnapshot?>(saved));
        Assert.Equal(CyclePhaseDto.Luteal, ctx.CurrentPhase);

        var seen = new List<CyclePhaseDto>();
        ctx.Changed += (_, _) => seen.Add(ctx.CurrentPhase);
        await ctx.RefreshAsync();
        Assert.DoesNotContain(CyclePhaseDto.Unknown, seen);
        Assert.Equal(CyclePhaseDto.Luteal, ctx.CurrentPhase);

        ctx.Invalidate();
        Assert.Equal(CyclePhaseDto.Unknown, ctx.CurrentPhase);
        await ctx.RestoreAsync(_ => Task.FromResult<CycleOverviewSnapshot?>(saved));
        harness.Throw = true;
        await ctx.RefreshAsync();
        Assert.Equal(CyclePhaseDto.Luteal, ctx.CurrentPhase);
    }

    [Fact]
    public async Task A_saved_copy_never_reveals_a_hidden_phase_or_another_day()
    {
        var hidden = CreateContext(out _, snapshot: null);
        await hidden.RefreshAsync();
        Assert.True(await hidden.SetHiddenAsync(true));
        await hidden.RestoreAsync(_ => Task.FromResult<CycleOverviewSnapshot?>(Snapshot(CyclePhaseDto.Luteal)));
        Assert.Equal(CyclePhaseDto.Unknown, hidden.CurrentPhase);

        var stale = CreateContext(out _, snapshot: null);
        await stale.RestoreAsync(_ => Task.FromResult<CycleOverviewSnapshot?>(
            Snapshot(CyclePhaseDto.Luteal, cachedAsOf: Today.AddDays(-1))));
        Assert.Equal(CyclePhaseDto.Unknown, stale.CurrentPhase);
    }

    [Fact]
    public async Task Null_overview_stays_neutral()
    {
        var ctx = CreateContext(out _, snapshot: null);

        await ctx.RefreshAsync();

        Assert.Equal(CyclePhaseDto.Unknown, ctx.CurrentPhase);
        Assert.Equal(AdaptivePhaseOutcome.Unavailable, ctx.Outcome);
    }

    [Fact]
    public async Task Hidden_account_stays_neutral_and_does_not_read_cycle()
    {
        var storage = new FakeStorage();
        storage.Values["privacy.phase.hidden.7"] = "1";
        var harness = new Harness { UserId = 7, Snapshot = Snapshot(CyclePhaseDto.Luteal) };
        var ctx = new AdaptivePhaseContext(harness, harness, new PhaseVisibilityStore(storage), () => Today);

        await ctx.RefreshAsync();

        Assert.True(ctx.IsHidden);
        Assert.Equal(CyclePhaseDto.Unknown, ctx.CurrentPhase);
        Assert.Equal(AdaptivePhaseOutcome.Hidden, ctx.Outcome);
        Assert.Equal(0, harness.LoadCount);
    }

    [Fact]
    public async Task New_account_defaults_visible()
    {
        var storage = new FakeStorage();
        var harness = new Harness { UserId = 7, Snapshot = Snapshot(CyclePhaseDto.Follicular) };
        var ctx = new AdaptivePhaseContext(harness, harness, new PhaseVisibilityStore(storage), () => Today);

        await ctx.RefreshAsync();

        Assert.False(ctx.IsHidden);
        Assert.Equal(CyclePhaseDto.Follicular, ctx.CurrentPhase);
    }

    [Fact]
    public async Task Storage_read_error_stays_private()
    {
        var storage = new FakeStorage { ReadThrows = true };
        var harness = new Harness { UserId = 7, Snapshot = Snapshot(CyclePhaseDto.Luteal) };
        var ctx = new AdaptivePhaseContext(harness, harness, new PhaseVisibilityStore(storage), () => Today);

        await ctx.RefreshAsync();

        Assert.True(ctx.IsHidden);
        Assert.Equal(CyclePhaseDto.Unknown, ctx.CurrentPhase);
        Assert.Equal(AdaptivePhaseOutcome.StorageError, ctx.Outcome);
        Assert.Equal(0, harness.LoadCount);
    }

    [Fact]
    public async Task Unresolved_identity_stays_private()
    {
        var harness = new Harness { UserId = 0, Snapshot = Snapshot(CyclePhaseDto.Luteal) };
        var ctx = new AdaptivePhaseContext(harness, harness, new PhaseVisibilityStore(new FakeStorage()),
            () => Today);
        await ctx.RefreshAsync();

        Assert.True(ctx.IsHidden);
        Assert.Equal(CyclePhaseDto.Unknown, ctx.CurrentPhase);

        harness.UserIdThrows = true;
        await ctx.RefreshAsync();
        Assert.True(ctx.IsHidden);
        Assert.Equal(CyclePhaseDto.Unknown, ctx.CurrentPhase);
    }

    [Fact]
    public async Task Hide_during_load_discards_pending_phase()
    {
        var storage = new FakeStorage();
        var harness = new Harness { UserId = 7, Pending = true };
        var ctx = new AdaptivePhaseContext(harness, harness, new PhaseVisibilityStore(storage), () => Today);

        var load = ctx.RefreshAsync();
        await harness.LoadStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(await ctx.SetHiddenAsync(true));
        harness.PendingResult.TrySetResult(Snapshot(CyclePhaseDto.Luteal));
        await load;

        Assert.True(ctx.IsHidden);
        Assert.Equal(CyclePhaseDto.Unknown, ctx.CurrentPhase);
        Assert.False(ctx.PreferenceWriteFailed);
        Assert.Equal("1", storage.Values["privacy.phase.hidden.7"]);
    }

    [Fact]
    public async Task Relaunch_keeps_hidden_flag_for_same_account()
    {
        var storage = new FakeStorage();
        var first = new Harness { UserId = 7, Snapshot = Snapshot(CyclePhaseDto.Ovulatory) };
        var firstCtx = new AdaptivePhaseContext(first, first, new PhaseVisibilityStore(storage), () => Today);
        await firstCtx.RefreshAsync();
        await firstCtx.SetHiddenAsync(true);

        var second = new Harness { UserId = 7, Snapshot = Snapshot(CyclePhaseDto.Ovulatory) };
        var relaunched = new AdaptivePhaseContext(second, second, new PhaseVisibilityStore(storage), () => Today);
        await relaunched.RefreshAsync();

        Assert.True(relaunched.IsHidden);
        Assert.Equal(CyclePhaseDto.Unknown, relaunched.CurrentPhase);
        Assert.Equal(0, second.LoadCount);
    }

    [Fact]
    public async Task Second_account_after_hide_starts_with_hide_off()
    {
        var storage = new FakeStorage();
        var first = new Harness { UserId = 7, Snapshot = Snapshot(CyclePhaseDto.Ovulatory) };
        var firstCtx = new AdaptivePhaseContext(first, first, new PhaseVisibilityStore(storage), () => Today);
        await firstCtx.RefreshAsync();
        await firstCtx.SetHiddenAsync(true);

        var second = new Harness { UserId = 9, Snapshot = Snapshot(CyclePhaseDto.Ovulatory) };
        var nextAccount = new AdaptivePhaseContext(second, second, new PhaseVisibilityStore(storage), () => Today);
        await nextAccount.RefreshAsync();

        Assert.False(nextAccount.IsHidden);
        Assert.Equal(CyclePhaseDto.Ovulatory, nextAccount.CurrentPhase);
        Assert.Equal(1, second.LoadCount);
    }

    [Fact]
    public async Task Distinct_accounts_keep_independent_preferences()
    {
        var storage = new FakeStorage();
        var harness = new Harness { UserId = 7, Snapshot = Snapshot(CyclePhaseDto.Luteal) };
        var ctx = new AdaptivePhaseContext(harness, harness, new PhaseVisibilityStore(storage), () => Today);
        await ctx.RefreshAsync();
        await ctx.SetHiddenAsync(true);

        harness.UserId = 9;
        await ctx.RefreshAsync();
        Assert.False(ctx.IsHidden);
        Assert.Equal(CyclePhaseDto.Luteal, ctx.CurrentPhase);

        harness.UserId = 7;
        await ctx.RefreshAsync();
        Assert.True(ctx.IsHidden);
        Assert.Equal(CyclePhaseDto.Unknown, ctx.CurrentPhase);
    }

    [Fact]
    public async Task Late_result_for_previous_account_is_ignored()
    {
        var storage = new FakeStorage();
        var harness = new Harness { UserId = 7, Pending = true };
        var ctx = new AdaptivePhaseContext(harness, harness, new PhaseVisibilityStore(storage), () => Today);

        var oldLoad = ctx.RefreshAsync();
        await harness.LoadStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        harness.UserId = 9;
        harness.Pending = false;
        harness.Snapshot = Snapshot(CyclePhaseDto.Follicular);
        await ctx.RefreshAsync();
        Assert.Equal(CyclePhaseDto.Follicular, ctx.CurrentPhase);

        harness.PendingResult.TrySetResult(Snapshot(CyclePhaseDto.Luteal));
        await oldLoad;

        Assert.Equal(CyclePhaseDto.Follicular, ctx.CurrentPhase);
        Assert.False(ctx.IsHidden);
    }

    [Fact]
    public async Task A_to_B_to_A_discards_old_A_result()
    {
        var storage = new FakeStorage();
        var harness = new Harness { UserId = 7, Pending = true };
        var ctx = new AdaptivePhaseContext(harness, harness, new PhaseVisibilityStore(storage), () => Today);

        var oldA = ctx.RefreshAsync();
        await harness.LoadStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var oldResponse = harness.PendingResult;

        harness.UserId = 9;
        harness.Pending = false;
        harness.Snapshot = Snapshot(CyclePhaseDto.Ovulatory);
        await ctx.RefreshAsync();
        Assert.Equal(CyclePhaseDto.Ovulatory, ctx.CurrentPhase);

        harness.UserId = 7;
        harness.Snapshot = Snapshot(CyclePhaseDto.Menstrual);
        await ctx.RefreshAsync();
        Assert.Equal(CyclePhaseDto.Menstrual, ctx.CurrentPhase);

        oldResponse.TrySetResult(Snapshot(CyclePhaseDto.Luteal));
        await oldA;

        Assert.Equal(CyclePhaseDto.Menstrual, ctx.CurrentPhase);
    }

    [Fact]
    public async Task Day_rollover_discards_late_result_and_next_refresh_uses_new_day()
    {
        var today = Today;
        var storage = new FakeStorage();
        var harness = new Harness { UserId = 7, Pending = true };
        var ctx = new AdaptivePhaseContext(harness, harness, new PhaseVisibilityStore(storage), () => today);

        var oldLoad = ctx.RefreshAsync();
        await harness.LoadStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        today = Today.AddDays(1);
        harness.PendingResult.TrySetResult(Snapshot(CyclePhaseDto.Luteal));
        await oldLoad;

        Assert.Equal(CyclePhaseDto.Unknown, ctx.CurrentPhase);
        Assert.True(ctx.IsHidden);

        harness.Pending = false;
        harness.Snapshot = Snapshot(CyclePhaseDto.Follicular, cycleStart: Today.AddDays(-2), day: 3);
        await ctx.RefreshAsync();

        Assert.Equal((Today.AddDays(1), Today.AddDays(1)), harness.RequestedRange);
        Assert.Equal(CyclePhaseDto.Follicular, ctx.CurrentPhase);
    }

    [Fact]
    public async Task Hide_after_resolution_clears_phase_immediately()
    {
        var storage = new FakeStorage();
        var harness = new Harness { UserId = 7, Snapshot = Snapshot(CyclePhaseDto.Luteal) };
        var ctx = new AdaptivePhaseContext(harness, harness, new PhaseVisibilityStore(storage), () => Today);
        await ctx.RefreshAsync();
        Assert.Equal(CyclePhaseDto.Luteal, ctx.CurrentPhase);

        storage.GateWrite = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var hide = ctx.SetHiddenAsync(true);

        Assert.True(ctx.IsHidden);
        Assert.Equal(CyclePhaseDto.Unknown, ctx.CurrentPhase);

        storage.GateWrite.TrySetResult();
        Assert.True(await hide);
    }

    [Fact]
    public async Task Hide_clears_before_identity_lookup_and_stays_private_across_refresh()
    {
        var storage = new FakeStorage { WriteThrows = true, GateWrite = new(TaskCreationOptions.RunContinuationsAsynchronously) };
        var harness = new Harness { UserId = 7, Snapshot = Snapshot(CyclePhaseDto.Luteal) };
        var ctx = new AdaptivePhaseContext(harness, harness, new PhaseVisibilityStore(storage), () => Today);
        await ctx.RefreshAsync();
        harness.PendingIdentity = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var hide = ctx.SetHiddenAsync(true);
        Assert.True(ctx.IsHidden);
        Assert.Equal(CyclePhaseDto.Unknown, ctx.CurrentPhase);
        harness.PendingIdentity.SetResult(7);
        await ctx.RefreshAsync();
        Assert.True(ctx.IsHidden);
        storage.GateWrite.SetResult();
        Assert.False(await hide);
        await ctx.RefreshAsync();
        Assert.True(ctx.PreferenceWriteFailed);
        Assert.True(ctx.IsHidden);
        Assert.False(ctx.HasKnownPhase);
    }

    [Fact]
    public async Task Failed_hide_cannot_report_an_error_on_a_replacement_account()
    {
        var storage = new FakeStorage { WriteThrows = true, GateWrite = new(TaskCreationOptions.RunContinuationsAsynchronously) };
        var harness = new Harness { UserId = 7, Snapshot = Snapshot(CyclePhaseDto.Luteal) };
        var ctx = new AdaptivePhaseContext(harness, harness, new PhaseVisibilityStore(storage), () => Today);
        await ctx.RefreshAsync();
        var hide = ctx.SetHiddenAsync(true);
        harness.UserId = 9;
        harness.Snapshot = Snapshot(CyclePhaseDto.Follicular);
        await ctx.RefreshAsync();
        storage.GateWrite.SetResult();
        Assert.False(await hide);
        Assert.False(ctx.PreferenceWriteFailed);
        Assert.Equal(CyclePhaseDto.Follicular, ctx.CurrentPhase);
    }

    [Fact]
    public async Task Earlier_show_never_publishes_a_phase_after_a_later_hide()
    {
        var storage = new FakeStorage { GateWrite = new(TaskCreationOptions.RunContinuationsAsynchronously) };
        storage.Values["privacy.phase.hidden.7"] = "1";
        var harness = new Harness { UserId = 7, Snapshot = Snapshot(CyclePhaseDto.Ovulatory) };
        var ctx = new AdaptivePhaseContext(harness, harness, new PhaseVisibilityStore(storage), () => Today);
        await ctx.RefreshAsync();
        var show = ctx.SetHiddenAsync(false);
        var hide = ctx.SetHiddenAsync(true);
        var exposed = false;
        ctx.Changed += (_, _) => exposed |= ctx.HasKnownPhase;
        storage.GateWrite.SetResult();
        Assert.True(await show);
        Assert.True(await hide);
        Assert.False(exposed);
        Assert.True(ctx.IsHidden);
        Assert.Equal(["removed", "1"], storage.Operations);
    }

    [Fact]
    public async Task Preference_write_failure_is_exposed_without_phase()
    {
        var storage = new FakeStorage();
        var harness = new Harness { UserId = 7, Snapshot = Snapshot(CyclePhaseDto.Luteal) };
        var ctx = new AdaptivePhaseContext(harness, harness, new PhaseVisibilityStore(storage), () => Today);
        await ctx.RefreshAsync();
        storage.WriteThrows = true;

        var result = await ctx.SetHiddenAsync(true);

        Assert.False(result);
        Assert.True(ctx.PreferenceWriteFailed);
        Assert.True(ctx.IsHidden);
        Assert.Equal(CyclePhaseDto.Unknown, ctx.CurrentPhase);
    }

    [Fact]
    public async Task Unhide_write_failure_stays_private()
    {
        var storage = new FakeStorage();
        storage.Values["privacy.phase.hidden.7"] = "1";
        var harness = new Harness { UserId = 7, Snapshot = Snapshot(CyclePhaseDto.Luteal) };
        var ctx = new AdaptivePhaseContext(harness, harness, new PhaseVisibilityStore(storage), () => Today);
        await ctx.RefreshAsync();
        storage.RemoveThrows = true;

        var result = await ctx.SetHiddenAsync(false);

        Assert.False(result);
        Assert.True(ctx.PreferenceWriteFailed);
        Assert.True(ctx.IsHidden);
        Assert.Equal(CyclePhaseDto.Unknown, ctx.CurrentPhase);
    }

    [Fact]
    public async Task Serialized_writes_preserve_final_toggle()
    {
        var storage = new FakeStorage();
        var harness = new Harness { UserId = 7, Snapshot = Snapshot(CyclePhaseDto.Follicular) };
        var ctx = new AdaptivePhaseContext(harness, harness, new PhaseVisibilityStore(storage), () => Today);
        await ctx.RefreshAsync();

        var hide = ctx.SetHiddenAsync(true);
        var show = ctx.SetHiddenAsync(false);

        Assert.True(await hide);
        Assert.True(await show);
        Assert.Equal(["1", "removed"], storage.Operations);
        Assert.False(ctx.IsHidden);
        Assert.Equal(CyclePhaseDto.Follicular, ctx.CurrentPhase);
    }

    [Fact]
    public async Task Invalidate_clears_phase_and_blocks_publication()
    {
        var storage = new FakeStorage();
        var harness = new Harness { UserId = 7, Pending = true };
        var ctx = new AdaptivePhaseContext(harness, harness, new PhaseVisibilityStore(storage), () => Today);

        var load = ctx.RefreshAsync();
        await harness.LoadStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        ctx.Invalidate();
        harness.PendingResult.TrySetResult(Snapshot(CyclePhaseDto.Luteal));
        await load;

        Assert.True(ctx.IsHidden);
        Assert.Equal(CyclePhaseDto.Unknown, ctx.CurrentPhase);
    }

    [Fact]
    public async Task Dashboard_gates_phase_presentation_on_context_visibility()
    {
        var storage = new FakeStorage();
        var harness = new Harness { UserId = 7, Snapshot = Snapshot(CyclePhaseDto.Luteal) };
        var ctx = new AdaptivePhaseContext(harness, harness, new PhaseVisibilityStore(storage), () => Today);
        var overview = new QueueDashboardOverview();
        var pending = overview.Enqueue();
        using var vm = CreateDashboard(ctx, overview);

        Assert.False(vm.IsPhasePresentationVisible);
        Assert.Equal("Dashboard_Phase_MissingHeader", vm.DashboardPhaseHeaderText);
        Assert.Equal(string.Empty, vm.PhaseShortAdvice);
        Assert.Equal(CyclePhaseAssets.Unknown, vm.PhaseIconSource);
        Assert.False(vm.HasKnownPhase);
        Assert.Equal(0, vm.CycleCount);

        var load = vm.LoadDataCommand.ExecuteAsync(null);
        await pending.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        pending.Result.SetResult(DashboardSummary("Luteal", cycleCount: 3, insight: string.Empty));
        await load;

        Assert.True(vm.HasDashboardContent);
        Assert.False(vm.IsPhasePresentationVisible);
        Assert.Equal(CyclePhaseDto.Unknown, vm.CurrentPhase);
        Assert.Equal("Dashboard_Phase_MissingHeader", vm.DashboardPhaseHeaderText);
        Assert.Equal(0, vm.CycleCount);
        Assert.Equal(string.Empty, vm.PhaseShortAdvice);
        Assert.Equal(CyclePhaseAssets.Unknown, vm.PhaseIconSource);
        Assert.False(vm.HasKnownPhase);

        await ctx.RefreshAsync();

        Assert.True(vm.IsPhasePresentationVisible);
        Assert.Equal(CyclePhaseDto.Luteal, vm.CurrentPhase);
        Assert.True(vm.HasKnownPhase);
        Assert.Equal("Dashboard_Phase_HeaderFormat:Dashboard_Phase_Luteal", vm.DashboardPhaseHeaderText);
        Assert.Equal(vm.DashboardPhaseHeaderText, vm.DashboardSubtitle);
        Assert.Equal(3, vm.CycleCount);
        Assert.Equal("Dashboard_Phase_AdviceLuteal", vm.PhaseShortAdvice);
        Assert.Equal(CyclePhaseAssets.Luteal, vm.PhaseIconSource);
        Assert.Equal(3, vm.CurrentPhaseColumn);

        await ctx.SetHiddenAsync(true);

        Assert.False(vm.IsPhasePresentationVisible);
        Assert.Empty(vm.DashboardSubtitle);
        Assert.Equal(CyclePhaseDto.Unknown, vm.CurrentPhase);
        Assert.Equal("Dashboard_Phase_MissingHeader", vm.DashboardPhaseHeaderText);
        Assert.Equal(0, vm.CycleCount);
        Assert.Equal(string.Empty, vm.PhaseShortAdvice);
        Assert.Equal(CyclePhaseAssets.Unknown, vm.PhaseIconSource);
        Assert.False(vm.HasKnownPhase);
        Assert.Equal(0, vm.CurrentPhaseColumn);
    }

    [Fact]
    public async Task Delayed_dashboard_load_after_account_change_does_not_publish_old_content()
    {
        var storage = new FakeStorage();
        var harness = new Harness { UserId = 7, Snapshot = Snapshot(CyclePhaseDto.Luteal) };
        var ctx = new AdaptivePhaseContext(harness, harness, new PhaseVisibilityStore(storage), () => Today);
        await ctx.RefreshAsync();
        var overview = new QueueDashboardOverview();
        var first = overview.Enqueue();
        using var vm = CreateDashboard(ctx, overview);

        var oldLoad = vm.LoadDataCommand.ExecuteAsync(null);
        await first.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));

        vm.ResetCheckInForAccountChange();
        ctx.Invalidate();
        Assert.False(vm.HasDashboardContent);
        Assert.False(vm.IsPhasePresentationVisible);
        Assert.Equal(CyclePhaseDto.Unknown, vm.CurrentPhase);

        first.Result.SetResult(DashboardSummary("Luteal", cycleCount: 3, displayName: "Old Account"));
        await oldLoad;

        Assert.False(vm.HasDashboardContent);
        Assert.Equal(string.Empty, vm.DisplayName);
        Assert.False(vm.IsPhasePresentationVisible);
        Assert.Equal(CyclePhaseDto.Unknown, vm.CurrentPhase);
        Assert.Equal("Dashboard_Phase_MissingHeader", vm.DashboardPhaseHeaderText);
        Assert.Equal(0, vm.CycleCount);
        Assert.Equal(string.Empty, vm.PhaseShortAdvice);
        Assert.False(vm.IsLoadError);

        harness.UserId = 9;
        harness.Snapshot = Snapshot(CyclePhaseDto.Follicular);
        await ctx.RefreshAsync();
        var second = overview.Enqueue();
        var newLoad = vm.LoadDataCommand.ExecuteAsync(null);
        await second.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        second.Result.SetResult(DashboardSummary("Follicular", cycleCount: 1, displayName: "New Account"));
        await newLoad;

        Assert.True(vm.HasDashboardContent);
        Assert.Equal("New Account", vm.DisplayName);
        Assert.True(vm.IsPhasePresentationVisible);
        Assert.Equal(CyclePhaseDto.Follicular, vm.CurrentPhase);
        Assert.Equal(1, vm.CycleCount);
        Assert.Equal("Dashboard_Phase_HeaderFormat:Dashboard_Phase_Follicular", vm.DashboardPhaseHeaderText);
    }

    [Fact]
    public async Task Same_day_correction_race_keeps_new_phase_over_stale_dashboard_summary()
    {
        var storage = new FakeStorage();
        var harness = new Harness { UserId = 7, Snapshot = Snapshot(CyclePhaseDto.Luteal) };
        var ctx = new AdaptivePhaseContext(harness, harness, new PhaseVisibilityStore(storage), () => Today);
        await ctx.RefreshAsync();
        var overview = new QueueDashboardOverview();
        var pending = overview.Enqueue();
        using var vm = CreateDashboard(ctx, overview);

        var load = vm.LoadDataCommand.ExecuteAsync(null);
        await pending.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));

        harness.Snapshot = Snapshot(CyclePhaseDto.Menstrual);
        await ctx.RefreshAsync();
        Assert.Equal(CyclePhaseDto.Menstrual, vm.CurrentPhase);

        pending.Result.SetResult(DashboardSummary("Luteal", cycleCount: 3, insight: string.Empty));
        await load;

        Assert.True(vm.IsPhasePresentationVisible);
        Assert.Equal(CyclePhaseDto.Menstrual, vm.CurrentPhase);
        Assert.True(vm.HasKnownPhase);
        Assert.Equal("Dashboard_Phase_HeaderFormat:Dashboard_Phase_Menstrual", vm.DashboardPhaseHeaderText);
        Assert.Equal("Dashboard_Phase_AdviceMenstrual", vm.PhaseShortAdvice);
        Assert.Equal(CyclePhaseAssets.Menstrual, vm.PhaseIconSource);
        Assert.Equal(0, vm.CurrentPhaseColumn);
        Assert.Equal(3, vm.CycleCount);
    }

    [Fact]
    public async Task Sign_out_clears_phase_and_today_presentation_immediately()
    {
        var storage = new FakeStorage();
        var harness = new Harness { UserId = 7, Snapshot = Snapshot(CyclePhaseDto.Ovulatory) };
        var ctx = new AdaptivePhaseContext(harness, harness, new PhaseVisibilityStore(storage), () => Today);
        await ctx.RefreshAsync();
        var overview = new QueueDashboardOverview();
        var pending = overview.Enqueue();
        using var vm = CreateDashboard(ctx, overview);
        var load = vm.LoadDataCommand.ExecuteAsync(null);
        await pending.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        pending.Result.SetResult(DashboardSummary("Ovulatory", cycleCount: 2));
        await load;
        Assert.True(vm.IsPhasePresentationVisible);
        Assert.Equal(CyclePhaseDto.Ovulatory, vm.CurrentPhase);

        ctx.Invalidate();
        vm.ResetCheckInForAccountChange();

        Assert.True(ctx.IsHidden);
        Assert.Equal(CyclePhaseDto.Unknown, ctx.CurrentPhase);
        Assert.False(vm.IsPhasePresentationVisible);
        Assert.False(vm.HasDashboardContent);
        Assert.Equal(CyclePhaseDto.Unknown, vm.CurrentPhase);
        Assert.Equal("Dashboard_Phase_MissingHeader", vm.DashboardPhaseHeaderText);
        Assert.Equal(0, vm.CycleCount);
        Assert.Equal(string.Empty, vm.PhaseShortAdvice);
        Assert.Equal(CyclePhaseAssets.Unknown, vm.PhaseIconSource);
        Assert.False(vm.HasKnownPhase);
    }

    [Fact]
    public async Task Resumption_after_midnight_refreshes_to_new_day_phase()
    {
        var today = Today;
        var storage = new FakeStorage();
        var harness = new Harness { UserId = 7, Snapshot = Snapshot(CyclePhaseDto.Luteal) };
        var ctx = new AdaptivePhaseContext(harness, harness, new PhaseVisibilityStore(storage), () => today);
        await ctx.RefreshAsync();
        var overview = new QueueDashboardOverview();
        var pending = overview.Enqueue();
        using var vm = CreateDashboard(ctx, overview);
        var load = vm.LoadDataCommand.ExecuteAsync(null);
        await pending.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        pending.Result.SetResult(DashboardSummary("Luteal", cycleCount: 3, insight: string.Empty));
        await load;
        Assert.Equal(CyclePhaseDto.Luteal, vm.CurrentPhase);

        today = Today.AddDays(1);
        harness.Snapshot = Snapshot(CyclePhaseDto.Follicular, cycleStart: Today.AddDays(-5), day: 6);
        await ctx.RefreshAsync();

        Assert.Equal(CyclePhaseDto.Follicular, ctx.CurrentPhase);
        Assert.Equal(CyclePhaseDto.Follicular, vm.CurrentPhase);
        Assert.Equal("Dashboard_Phase_HeaderFormat:Dashboard_Phase_Follicular", vm.DashboardPhaseHeaderText);
        Assert.Equal(CyclePhaseAssets.Follicular, vm.PhaseIconSource);
        Assert.Equal(1, vm.CurrentPhaseColumn);
    }

    [Fact]
    public async Task Current_day_phase_correction_refreshes_phase_context()
    {
        var storage = new FakeStorage();
        var harness = new Harness { UserId = 7, Snapshot = Snapshot(CyclePhaseDto.Luteal) };
        var ctx = new AdaptivePhaseContext(harness, harness, new PhaseVisibilityStore(storage), () => Today);
        await ctx.RefreshAsync();
        var overview = new MutableCycleOverview(Snapshot(CyclePhaseDto.Luteal));
        var refresh = new CountingRefreshNotifier();
        var phaseEdit = new FakePhaseEdit(request =>
        {
            overview.Snapshot = Snapshot(request.Phase);
            harness.Snapshot = Snapshot(request.Phase);
        });
        using var vm = new CycleViewModel(overview, new CyclePhaseProjectionUseCase(), new FakeDailyLog(),
            phaseEdit, refresh, new UnusedDashboard(), currentDateProvider: () => Today, adaptivePhaseContext: ctx);
        await vm.LoadDataCommand.ExecuteAsync(null);
        Assert.Equal(CyclePhaseDto.Luteal, vm.CurrentPhase);

        await vm.ConfirmAdvanceCommand.ExecuteAsync(null);

        Assert.Equal(CyclePhaseDto.Menstrual, phaseEdit.LastRequest!.Phase);
        Assert.Equal(Today, phaseEdit.LastRequest.Date);
        Assert.Equal(CyclePhaseDto.Menstrual, ctx.CurrentPhase);
        Assert.Equal(1, refresh.InvalidateWorkoutAndDashboardCount);
    }

    [Fact]
    public async Task Quick_log_publishes_phase_only_for_today()
    {
        var storage = new FakeStorage();
        var harness = new Harness { UserId = 7, Snapshot = Snapshot(CyclePhaseDto.Luteal) };
        var ctx = new AdaptivePhaseContext(harness, harness, new PhaseVisibilityStore(storage), () => Today);
        await ctx.RefreshAsync();
        var loadsBefore = harness.LoadCount;
        var overview = new MutableCycleOverview(Snapshot(CyclePhaseDto.Luteal));
        var dailyLog = new FakeDailyLog(_ =>
        {
            overview.Snapshot = Snapshot(CyclePhaseDto.Menstrual);
            harness.Snapshot = Snapshot(CyclePhaseDto.Menstrual);
        });
        using var vm = new CycleViewModel(overview, new CyclePhaseProjectionUseCase(), dailyLog,
            new FakePhaseEdit(), new CountingRefreshNotifier(), new UnusedDashboard(),
            currentDateProvider: () => Today, adaptivePhaseContext: ctx);

        vm.OpenQuickLog(new CycleDayItem { Date = Today.AddDays(-2), Day = 16 });
        vm.TogglePeriodStartedCommand.Execute(null);
        await vm.SaveQuickLogCommand.ExecuteAsync(null);

        Assert.Equal(loadsBefore, harness.LoadCount);
        Assert.Equal(CyclePhaseDto.Luteal, ctx.CurrentPhase);

        vm.OpenQuickLog(new CycleDayItem { Date = Today, Day = 18 });
        vm.TogglePeriodStartedCommand.Execute(null);
        await vm.SaveQuickLogCommand.ExecuteAsync(null);

        Assert.True(harness.LoadCount > loadsBefore);
        Assert.Equal(CyclePhaseDto.Menstrual, ctx.CurrentPhase);
    }

    [Fact]
    public async Task No_active_cycle_cannot_borrow_a_phase_from_the_dashboard()
    {
        var snapshot = Snapshot(CyclePhaseDto.Unknown, active: false, day: 0);
        var ctx = CreateContext(out var source, snapshot);
        await ctx.RefreshAsync();
        var dashboard = new QueueDashboardOverview();
        var fallback = dashboard.Enqueue();
        fallback.Result.SetResult(DashboardSummary("Follicular", cycleCount: 0));
        using var vm = new CycleViewModel(source, new CyclePhaseProjectionUseCase(), new FakeDailyLog(),
            new FakePhaseEdit(), new CountingRefreshNotifier(), dashboard,
            currentDateProvider: () => Today, adaptivePhaseContext: ctx);

        await vm.LoadDataCommand.ExecuteAsync(null);

        Assert.True(vm.HasCycleContent);
        Assert.Equal(CyclePhaseDto.Unknown, vm.CurrentPhase);
        Assert.Equal(CyclePhaseAssets.Unknown, vm.CurrentPhaseVisualSource);
        Assert.False(fallback.Started.Task.IsCompleted);
    }

    [Fact]
    public async Task Browsing_dates_never_publishes_a_phase()
    {
        var storage = new FakeStorage();
        var harness = new Harness { UserId = 7, Snapshot = Snapshot(CyclePhaseDto.Luteal) };
        var ctx = new AdaptivePhaseContext(harness, harness, new PhaseVisibilityStore(storage), () => Today);
        await ctx.RefreshAsync();
        var loadsBefore = harness.LoadCount;
        var overview = new MutableCycleOverview(Snapshot(CyclePhaseDto.Luteal));
        using var vm = new CycleViewModel(overview, new CyclePhaseProjectionUseCase(), new FakeDailyLog(),
            new FakePhaseEdit(), new CountingRefreshNotifier(), new UnusedDashboard(),
            currentDateProvider: () => Today, adaptivePhaseContext: ctx);
        await vm.LoadDataCommand.ExecuteAsync(null);

        vm.NextMonthCommand.Execute(null);
        vm.PreviousMonthCommand.Execute(null);
        var otherDay = vm.CalendarDays.FirstOrDefault(day => day.Date is { } date && date.Date != Today);
        if (otherDay is not null)
            vm.SelectCalendarDayCommand.Execute(otherDay);
        vm.ReturnToTodayCommand.Execute(null);

        Assert.Equal(loadsBefore, harness.LoadCount);
        Assert.Equal(CyclePhaseDto.Luteal, ctx.CurrentPhase);
        Assert.False(ctx.IsHidden);
    }

    [Fact]
    public async Task Correction_after_account_change_does_not_refresh_new_account()
    {
        var storage = new FakeStorage();
        var harness = new Harness { UserId = 7, Snapshot = Snapshot(CyclePhaseDto.Luteal) };
        var ctx = new AdaptivePhaseContext(harness, harness, new PhaseVisibilityStore(storage), () => Today);
        await ctx.RefreshAsync();
        var overview = new MutableCycleOverview(Snapshot(CyclePhaseDto.Luteal));
        var phaseEdit = new PendingPhaseEdit();
        using var vm = new CycleViewModel(overview, new CyclePhaseProjectionUseCase(), new FakeDailyLog(),
            phaseEdit, new CountingRefreshNotifier(), new UnusedDashboard(), currentDateProvider: () => Today,
            adaptivePhaseContext: ctx);
        await vm.LoadDataCommand.ExecuteAsync(null);

        var save = vm.ConfirmAdvanceCommand.ExecuteAsync(null);
        await phaseEdit.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var loadsBefore = harness.LoadCount;
        harness.UserId = 9;
        harness.Snapshot = Snapshot(CyclePhaseDto.Follicular);
        vm.ResetForAccountChange();
        ctx.Invalidate();
        phaseEdit.Result.SetResult(CyclePhaseEditResult.Saved);
        await save;

        Assert.Equal(loadsBefore, harness.LoadCount);
        Assert.True(ctx.IsHidden);
        Assert.Equal(CyclePhaseDto.Unknown, ctx.CurrentPhase);
    }

    [Fact]
    public async Task Privacy_view_model_preview_is_neutral_when_hidden_and_shows_phase_when_visible()
    {
        var storage = new FakeStorage();
        var harness = new Harness { UserId = 7, Snapshot = Snapshot(CyclePhaseDto.Luteal) };
        var ctx = new AdaptivePhaseContext(harness, harness, new PhaseVisibilityStore(storage), () => Today);
        using var vm = new ProfilePhaseVisibilityViewModel(ctx);
        vm.Attach();

        Assert.False(vm.IsVisible);
        Assert.False(vm.HasKnownVisiblePhase);
        Assert.Equal(CyclePhaseAssets.NeutralAssetKey, vm.PreviewAssetKey);
        Assert.Equal(CyclePhaseAssets.Unknown, vm.PreviewImageSource);
        Assert.Equal("Profile_Privacy_PhaseVisibilityPreviewHidden", vm.PreviewText);
        Assert.Equal(vm.PreviewText, vm.PreviewAccessibilityText);

        await ctx.RefreshAsync();
        Assert.True(vm.IsVisible);
        Assert.True(vm.HasKnownVisiblePhase);
        Assert.Equal(CyclePhaseAssets.PlumAssetKey, vm.PreviewAssetKey);
        Assert.Equal(CyclePhaseAssets.Luteal, vm.PreviewImageSource);
        Assert.Equal("Profile_Privacy_PhaseVisibilityPreviewFormat:Dashboard_Phase_Luteal", vm.PreviewText);

        await vm.SetVisibleAsync(false);
        Assert.False(vm.IsVisible);
        Assert.False(vm.HasKnownVisiblePhase);
        Assert.Equal(CyclePhaseAssets.NeutralAssetKey, vm.PreviewAssetKey);
        Assert.Equal(CyclePhaseAssets.Unknown, vm.PreviewImageSource);
        Assert.Equal("Profile_Privacy_PhaseVisibilityPreviewHidden", vm.PreviewText);
    }

    [Fact]
    public async Task Privacy_view_model_hide_write_failure_stays_hidden_and_exposes_error()
    {
        var storage = new FakeStorage();
        var harness = new Harness { UserId = 7, Snapshot = Snapshot(CyclePhaseDto.Luteal) };
        var ctx = new AdaptivePhaseContext(harness, harness, new PhaseVisibilityStore(storage), () => Today);
        using var vm = new ProfilePhaseVisibilityViewModel(ctx);
        vm.Attach();
        await ctx.RefreshAsync();
        storage.WriteThrows = true;

        var saved = await vm.SetVisibleAsync(false);

        Assert.False(saved);
        Assert.False(vm.IsVisible);
        Assert.True(vm.HasError);
        Assert.Equal("Profile_Privacy_PhaseVisibilityError", vm.ErrorText);
        Assert.Equal(CyclePhaseAssets.NeutralAssetKey, vm.PreviewAssetKey);
        Assert.Equal("Profile_Privacy_PhaseVisibilityPreviewHidden", vm.PreviewText);
    }

    [Fact]
    public async Task Privacy_view_model_unhide_write_failure_stays_private()
    {
        var storage = new FakeStorage();
        storage.Values["privacy.phase.hidden.7"] = "1";
        var harness = new Harness { UserId = 7, Snapshot = Snapshot(CyclePhaseDto.Luteal) };
        var ctx = new AdaptivePhaseContext(harness, harness, new PhaseVisibilityStore(storage), () => Today);
        using var vm = new ProfilePhaseVisibilityViewModel(ctx);
        vm.Attach();
        await ctx.RefreshAsync();
        storage.RemoveThrows = true;

        var saved = await vm.SetVisibleAsync(true);

        Assert.False(saved);
        Assert.False(vm.IsVisible);
        Assert.True(vm.HasError);
        Assert.Equal("Profile_Privacy_PhaseVisibilityPreviewHidden", vm.PreviewText);
    }

    [Fact]
    public async Task Privacy_view_model_unhide_restores_only_after_fresh_resolution()
    {
        var storage = new FakeStorage();
        storage.Values["privacy.phase.hidden.7"] = "1";
        var harness = new Harness { UserId = 7, Snapshot = Snapshot(CyclePhaseDto.Follicular) };
        var ctx = new AdaptivePhaseContext(harness, harness, new PhaseVisibilityStore(storage), () => Today);
        using var vm = new ProfilePhaseVisibilityViewModel(ctx);
        vm.Attach();
        await ctx.RefreshAsync();
        Assert.False(vm.IsVisible);

        harness.Pending = true;
        var show = vm.SetVisibleAsync(true);
        await harness.LoadStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.False(vm.IsVisible);
        Assert.False(vm.HasKnownVisiblePhase);
        Assert.Equal("Profile_Privacy_PhaseVisibilityPreviewHidden", vm.PreviewText);

        harness.PendingResult.TrySetResult(Snapshot(CyclePhaseDto.Follicular));
        Assert.True(await show);
        Assert.True(vm.IsVisible);
        Assert.True(vm.HasKnownVisiblePhase);
        Assert.Equal(CyclePhaseAssets.SageAssetKey, vm.PreviewAssetKey);
    }

    [Fact]
    public async Task Privacy_view_model_rapid_toggles_keep_final_state()
    {
        var storage = new FakeStorage();
        var harness = new Harness { UserId = 7, Snapshot = Snapshot(CyclePhaseDto.Ovulatory) };
        var ctx = new AdaptivePhaseContext(harness, harness, new PhaseVisibilityStore(storage), () => Today);
        using var vm = new ProfilePhaseVisibilityViewModel(ctx);
        vm.Attach();
        await ctx.RefreshAsync();
        Assert.True(vm.IsVisible);

        storage.GateWrite = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var hide = vm.SetVisibleAsync(false);
        var show = vm.SetVisibleAsync(true);

        Assert.True(vm.IsVisible);
        storage.GateWrite.TrySetResult();
        Assert.True(await hide);
        Assert.True(await show);

        Assert.True(vm.IsVisible);
        Assert.True(vm.HasKnownVisiblePhase);
        Assert.Equal(CyclePhaseAssets.HoneyAssetKey, vm.PreviewAssetKey);
        Assert.Equal(["1", "removed"], storage.Operations);
    }

    [Fact]
    public async Task Privacy_view_model_account_replacement_during_persistence_stays_private()
    {
        var storage = new FakeStorage();
        storage.Values["privacy.phase.hidden.7"] = "1";
        var harness = new Harness { UserId = 7, Snapshot = Snapshot(CyclePhaseDto.Luteal) };
        var ctx = new AdaptivePhaseContext(harness, harness, new PhaseVisibilityStore(storage), () => Today);
        using var vm = new ProfilePhaseVisibilityViewModel(ctx);
        vm.Attach();
        await ctx.RefreshAsync();
        Assert.False(vm.IsVisible);

        storage.GateWrite = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var show = vm.SetVisibleAsync(true);
        Assert.True(vm.IsVisible);

        harness.UserId = 9;
        harness.Snapshot = Snapshot(CyclePhaseDto.Follicular);
        ctx.Invalidate();

        Assert.False(vm.IsVisible);
        Assert.False(vm.HasKnownVisiblePhase);
        Assert.Equal("Profile_Privacy_PhaseVisibilityPreviewHidden", vm.PreviewText);

        storage.GateWrite.TrySetResult();
        Assert.True(await show);

        Assert.False(vm.IsVisible);
        Assert.False(vm.HasKnownVisiblePhase);
        Assert.Equal(CyclePhaseAssets.NeutralAssetKey, vm.PreviewAssetKey);
        Assert.Equal("Profile_Privacy_PhaseVisibilityPreviewHidden", vm.PreviewText);
    }

    [Theory]
    [InlineData(CyclePhaseDto.Menstrual, "rose", CyclePhaseAssets.Menstrual)]
    [InlineData(CyclePhaseDto.Follicular, "sage", CyclePhaseAssets.Follicular)]
    [InlineData(CyclePhaseDto.Ovulatory, "honey", CyclePhaseAssets.Ovulatory)]
    [InlineData(CyclePhaseDto.Luteal, "plum", CyclePhaseAssets.Luteal)]
    [InlineData(CyclePhaseDto.Unknown, "neutral", CyclePhaseAssets.Unknown)]
    public void Shared_asset_key_maps_phases_and_neutral_fallback(CyclePhaseDto phase, string key, string icon)
    {
        Assert.Equal(key, CyclePhaseAssets.GetAssetKey(phase));
        Assert.Equal(icon, CyclePhaseAssets.GetIconSource(phase));
        Assert.Equal(icon, CyclePhaseAssets.GetIconSourceForKey(key));
        Assert.Equal(CyclePhaseAssets.Unknown, CyclePhaseAssets.GetVisibleIconSource(false, phase));
        Assert.Equal(CyclePhaseAssets.NeutralAssetKey, CyclePhaseAssets.ResolveAssetKey(false, phase));
    }

    [Theory]
    [InlineData(KittenArtPose.Calendar, "bloom_calendar_")]
    public void Kitten_art_maps_both_poses_for_all_palettes_and_neutral_fallback(KittenArtPose pose, string prefix)
    {
        Assert.Equal(prefix + "rose.png", KittenArtAssets.GetAssetFile(pose, CyclePhaseAssets.RoseAssetKey));
        Assert.Equal(prefix + "sage.png", KittenArtAssets.GetAssetFile(pose, CyclePhaseAssets.SageAssetKey));
        Assert.Equal(prefix + "honey.png", KittenArtAssets.GetAssetFile(pose, CyclePhaseAssets.HoneyAssetKey));
        Assert.Equal(prefix + "plum.png", KittenArtAssets.GetAssetFile(pose, CyclePhaseAssets.PlumAssetKey));
        Assert.Equal(prefix + "neutral.png", KittenArtAssets.GetAssetFile(pose, CyclePhaseAssets.NeutralAssetKey));
        Assert.Equal(prefix + "neutral.png", KittenArtAssets.GetAssetFile(pose, null));
        Assert.Equal(prefix + "neutral.png", KittenArtAssets.GetAssetFile(pose, "unreviewed"));
    }

    [Theory]
    [InlineData(KittenArtPose.Calendar)]
    public void Kitten_art_uses_neutral_when_hidden_or_unknown(KittenArtPose pose)
    {
        var prefix = "bloom_calendar_";
        Assert.Equal(prefix + "rose.png", KittenArtAssets.GetVisibleAssetFile(pose, true, CyclePhaseDto.Menstrual));
        Assert.Equal(prefix + "sage.png", KittenArtAssets.GetVisibleAssetFile(pose, true, CyclePhaseDto.Follicular));
        Assert.Equal(prefix + "honey.png", KittenArtAssets.GetVisibleAssetFile(pose, true, CyclePhaseDto.Ovulatory));
        Assert.Equal(prefix + "plum.png", KittenArtAssets.GetVisibleAssetFile(pose, true, CyclePhaseDto.Luteal));
        Assert.Equal(prefix + "neutral.png", KittenArtAssets.GetVisibleAssetFile(pose, true, CyclePhaseDto.Unknown));
        Assert.Equal(prefix + "neutral.png", KittenArtAssets.GetVisibleAssetFile(pose, false, CyclePhaseDto.Luteal));
    }

    [Fact]
    public void Every_approved_pose_maps_all_palettes_and_neutral_fallback()
    {
        foreach (var pose in Enum.GetValues<KittenArtPose>())
        {
            foreach (var (key, suffix) in new[]
                     {
                         (CyclePhaseAssets.RoseAssetKey, "rose"), (CyclePhaseAssets.SageAssetKey, "sage"),
                         (CyclePhaseAssets.HoneyAssetKey, "honey"), (CyclePhaseAssets.PlumAssetKey, "plum"),
                         (CyclePhaseAssets.NeutralAssetKey, "neutral")
                     })
            {
                var file = KittenArtAssets.GetAssetFile(pose, key);
                Assert.EndsWith($"_{suffix}.png", file);
                Assert.Equal(file, KittenArtAssets.GetAssetFile(pose, key));
            }

            Assert.EndsWith("_neutral.png", KittenArtAssets.GetAssetFile(pose, null));
            Assert.EndsWith("_neutral.png", KittenArtAssets.GetAssetFile(pose, "unreviewed"));
        }

        Assert.Equal("bloom_comfort_sage.png", KittenArtAssets.GetAssetFile(KittenArtPose.Comfort, "sage"));
        Assert.Equal("bloom_lock_honey.png", KittenArtAssets.GetAssetFile(KittenArtPose.Lock, "honey"));
    }

    [Fact]
    public void Approved_maps_use_day_suffix_and_unapproved_regions_leave_text_and_media()
    {
        foreach (var region in Enum.GetValues<KittenMapRegion>())
        {
            var day = KittenArtAssets.GetMapFiles(region, true);
            var dusk = KittenArtAssets.GetMapFiles(region, false);
            Assert.NotNull(day);
            Assert.NotNull(dusk);
            Assert.Matches("^map_base_(front|back)_day[.]png$", day.BaseFile);
            Assert.Matches("^map_[a-z_]+_day[.]png$", day.OverlayFile);
            Assert.Equal(day.BaseFile.Replace("_day.png", "_dusk.png", StringComparison.Ordinal), dusk.BaseFile);
            Assert.Equal(day.OverlayFile.Replace("_day.png", "_dusk.png", StringComparison.Ordinal), dusk.OverlayFile);
            Assert.DoesNotContain("base", day.OverlayFile, StringComparison.Ordinal);

            // A map follows the appearance only; no phase palette reaches its name.
            foreach (var key in new[] { "rose", "sage", "honey", "plum", "neutral" })
                Assert.DoesNotContain(key, day.BaseFile + day.OverlayFile + dusk.BaseFile + dusk.OverlayFile,
                    StringComparison.Ordinal);
        }

        Assert.Null(KittenArtAssets.GetMapFiles((KittenMapRegion)(-1), true));
        Assert.Null(KittenArtAssets.GetMapFiles((KittenMapRegion)(-1), false));
    }

    [Fact]
    public void Exercise_lookup_uses_exact_identity_and_marks_unapproved_fallbacks()
    {
        var hackSquat = KittenArtAssets.GetExerciseArt("Hack squat", "Machine");
        Assert.NotNull(hackSquat);
        Assert.Null(hackSquat.Pose);
        Assert.Equal(KittenMapRegion.Quads, hackSquat.PrimaryMap);
        Assert.False(hackSquat.UsesTextAndMediaFallback);

        var legCurl = KittenArtAssets.GetExerciseArt("Leg curl", "Machine");
        Assert.Null(legCurl!.Pose);
        Assert.Equal(KittenMapRegion.Hamstrings, legCurl.PrimaryMap);
        var gluteBridge = KittenArtAssets.GetExerciseArt("Glute bridge", "Bodyweight");
        Assert.Null(gluteBridge!.Pose);
        var calfRaise = KittenArtAssets.GetExerciseArt("Calf raise", "Standing");
        Assert.Null(calfRaise!.Pose);

        var legPress = KittenArtAssets.GetExerciseArt("Leg press", "Machine");
        Assert.Null(legPress!.Pose);
        Assert.True(legPress.UsesTextAndMediaFallback);
        Assert.Equal(KittenMapRegion.Quads, legPress.PrimaryMap);
        Assert.Equal(KittenMapRegion.Glutes, legPress.SecondaryMap);
        Assert.Equal(new MuscleMapFiles("map_base_back_day.png", "map_glutes_day.png"),
            KittenArtAssets.GetExerciseMapFiles("Leg press", "Machine", true, secondary: true));

        var seatedRow = KittenArtAssets.GetExerciseArt("Seated row", "Cable");
        Assert.NotNull(seatedRow);
        Assert.True(seatedRow.UsesTextAndMediaFallback);
        Assert.Null(seatedRow.PrimaryMap);
        Assert.Null(KittenArtAssets.GetExerciseMapFiles("Seated row", "Cable", false));
        Assert.Null(KittenArtAssets.GetExercisePoseFile("Seated row", "Cable", "rose"));

        Assert.Null(KittenArtAssets.GetExerciseArt("Seated row", "Machine"));
        Assert.Null(KittenArtAssets.GetExerciseArt("row", "Cable"));
        Assert.Null(KittenArtAssets.GetExerciseArt(null, "Cable"));
    }

    [Fact]
    public void Mounted_art_state_changes_phase_immediately_and_clears_on_privacy_withdrawal()
    {
        var state = new AdaptiveKittenArtState();
        Assert.Equal("bloom_calendar_neutral.png", state.CurrentFile);
        Assert.True(state.IsNeutral);
        Assert.Equal("bloom_calendar_rose.png", state.Update(KittenArtPose.Calendar, "rose"));
        Assert.Equal("bloom_calendar_sage.png", state.Update(KittenArtPose.Calendar, "sage"));
        Assert.Equal("bloom_calendar_honey.png", state.Update(KittenArtPose.Calendar, "honey"));
        Assert.Equal("bloom_calendar_plum.png", state.Update(KittenArtPose.Calendar, "plum"));
        Assert.Equal("bloom_calendar_neutral.png", state.WithdrawPrivacy());
        Assert.True(state.IsNeutral);
        Assert.Equal("bloom_calendar_neutral.png", state.Update(KittenArtPose.Calendar, "unreviewed"));
        Assert.Equal("bloom_calendar_neutral.png", state.Update(KittenArtPose.Calendar, null));
        Assert.Throws<ArgumentOutOfRangeException>(() => state.Update((KittenArtPose)999, "rose"));
    }

    [Fact]
    public async Task Hidden_context_clears_art_to_neutral_immediately()
    {
        var storage = new FakeStorage { GateWrite = new(TaskCreationOptions.RunContinuationsAsynchronously) };
        var harness = new Harness { UserId = 7, Snapshot = Snapshot(CyclePhaseDto.Luteal) };
        var ctx = new AdaptivePhaseContext(harness, harness, new PhaseVisibilityStore(storage), () => Today);
        var state = new AdaptiveKittenArtState();
        await ctx.RefreshAsync();
        state.Update(KittenArtPose.Calendar, CyclePhaseAssets.ResolveAssetKey(ctx.HasKnownPhase, ctx.CurrentPhase));
        Assert.Equal("bloom_calendar_plum.png", state.CurrentFile);

        var hide = ctx.SetHiddenAsync(true);
        state.Update(KittenArtPose.Calendar, CyclePhaseAssets.ResolveAssetKey(ctx.HasKnownPhase, ctx.CurrentPhase));
        Assert.Equal("bloom_calendar_neutral.png", state.CurrentFile);
        storage.GateWrite.TrySetResult();
        Assert.True(await hide);
    }

    [Fact]
    public async Task Cycle_hide_toggle_writes_nothing_and_keeps_logged_flow_and_symptoms_listed()
    {
        var prediction = new CyclePredictionSummary(true, Today.AddDays(-2), 3, 28, CyclePhaseDto.Menstrual,
            Today.AddDays(26), 26, null, null, null, "personal");
        var snapshot = new CycleOverviewSnapshot(prediction,
        [
            new CyclePhaseEntry(1, 1, CyclePhaseDto.Menstrual, FlowIntensityDto.Heavy, Today.AddDays(-1), null,
                Today.AddDays(-1))
        ],
        [
            new CycleSymptomEntry(1, 1, Today.AddDays(-1), SymptomTypeDto.Cramps, 2, null),
            new CycleSymptomEntry(2, 1, Today.AddDays(-2), SymptomTypeDto.Headache, 1, null)
        ], []);
        var storage = new FakeStorage();
        var harness = new Harness { UserId = 7, Snapshot = snapshot };
        var ctx = new AdaptivePhaseContext(harness, harness, new PhaseVisibilityStore(storage), () => Today);
        await ctx.RefreshAsync();
        var dailyLogSaves = 0;
        var phaseEditSaves = 0;
        var refresh = new CountingRefreshNotifier();
        using var vm = new CycleViewModel(new MutableCycleOverview(snapshot), new CyclePhaseProjectionUseCase(),
            new FakeDailyLog(_ => dailyLogSaves++), new FakePhaseEdit(_ => phaseEditSaves++), refresh,
            new UnusedDashboard(), currentDateProvider: () => Today, adaptivePhaseContext: ctx);
        await vm.LoadDataCommand.ExecuteAsync(null);
        Assert.True(vm.IsPhaseVisible);
        Assert.Equal(MuscleCuties.UI.Services.Localization.UiTextCatalog.Format("Cycle_Bloom_OrbitDayFormat", 3),
            vm.OrbitDayText);
        Assert.Equal(28, vm.OrbitDays.Count);

        await vm.HideCycleDetailsCommand.ExecuteAsync(null);

        Assert.True(vm.IsPhaseHidden);
        Assert.False(vm.IsPhaseVisible);
        Assert.False(vm.HasKnownVisiblePhase);
        Assert.Equal(["1"], storage.Operations);
        Assert.Equal(0, dailyLogSaves);
        Assert.Equal(0, phaseEditSaves);
        Assert.Equal(2, vm.LoggedEntries.Count);
        var listed = string.Join(" | ", vm.LoggedEntries.Select(entry => entry.DetailText));
        Assert.Contains(MuscleCuties.UI.Services.Localization.UiTextCatalog.Get("Cycle_QuickLog_FlowHeavy"), listed,
            StringComparison.Ordinal);
        Assert.Contains(MuscleCuties.UI.Services.Localization.UiTextCatalog.Get("Cycle_QuickLog_SymptomCramps"), listed,
            StringComparison.Ordinal);
        Assert.Contains(MuscleCuties.UI.Services.Localization.UiTextCatalog.Get("Cycle_QuickLog_SymptomHeadache"), listed,
            StringComparison.Ordinal);
        Assert.DoesNotContain(MuscleCuties.UI.Services.Localization.UiTextCatalog.Get("Cycle_Phase_Menstrual_Name"),
            listed, StringComparison.Ordinal);

        await vm.RevealCycleDetailsCommand.ExecuteAsync(null);

        Assert.False(vm.IsPhaseHidden);
        Assert.True(vm.HasKnownVisiblePhase);
        Assert.Equal(["1", "removed"], storage.Operations);
        Assert.Equal(0, dailyLogSaves);
        Assert.Equal(0, phaseEditSaves);
        Assert.Equal(CyclePhaseDto.Menstrual, ctx.CurrentPhase);
        Assert.Equal(2, vm.LoggedEntries.Count);
    }

    [Fact]
    public async Task Cycle_first_frame_after_account_switch_is_neutral_even_when_next_account_is_visible()
    {
        var storage = new FakeStorage();
        var harness = new Harness { UserId = 7, Snapshot = Snapshot(CyclePhaseDto.Luteal) };
        var ctx = new AdaptivePhaseContext(harness, harness, new PhaseVisibilityStore(storage), () => Today);
        await ctx.RefreshAsync();
        var overview = new MutableCycleOverview(Snapshot(CyclePhaseDto.Luteal));
        using var vm = new CycleViewModel(overview, new CyclePhaseProjectionUseCase(), new FakeDailyLog(),
            new FakePhaseEdit(), new CountingRefreshNotifier(), new UnusedDashboard(),
            currentDateProvider: () => Today, adaptivePhaseContext: ctx);
        await vm.LoadDataCommand.ExecuteAsync(null);
        Assert.True(vm.IsPhaseVisible);
        Assert.NotEmpty(vm.OrbitDays);

        harness.UserId = 9;
        harness.Snapshot = Snapshot(CyclePhaseDto.Follicular);
        overview.Snapshot = Snapshot(CyclePhaseDto.Follicular);
        ctx.Invalidate();
        vm.ResetForAccountChange();

        Assert.True(vm.IsPhaseHidden);
        Assert.False(vm.IsPhaseVisible);
        Assert.False(vm.HasKnownVisiblePhase);
        Assert.Empty(vm.OrbitDays);
        Assert.Empty(vm.LoggedEntries);
        Assert.Equal(string.Empty, vm.OrbitDayText);
        Assert.All(vm.PhaseKeyItems, item => Assert.False(item.IsCurrent));

        await ctx.RefreshAsync();
        await vm.LoadDataCommand.ExecuteAsync(null);

        Assert.False(vm.IsPhaseHidden);
        Assert.True(vm.HasKnownVisiblePhase);
        Assert.Equal(CyclePhaseDto.Follicular, ctx.CurrentPhase);
        Assert.Equal(28, vm.OrbitDays.Count);
        Assert.True(vm.OrbitDays[4].IsCurrent);
        Assert.Equal(MuscleCuties.UI.Services.Localization.UiTextCatalog.Get("Cycle_Phase_Follicular_Name"),
            vm.OrbitPhaseLabel);
    }

    [Fact]
    public async Task Cycle_date_browsing_writes_nothing_and_leaves_phase_and_workload_unchanged()
    {
        var storage = new FakeStorage();
        var harness = new Harness { UserId = 7, Snapshot = Snapshot(CyclePhaseDto.Luteal) };
        var ctx = new AdaptivePhaseContext(harness, harness, new PhaseVisibilityStore(storage), () => Today);
        await ctx.RefreshAsync();
        var dailyLogSaves = 0;
        var phaseEditSaves = 0;
        var refresh = new CountingRefreshNotifier();
        var overview = new MutableCycleOverview(Snapshot(CyclePhaseDto.Luteal));
        using var vm = new CycleViewModel(overview, new CyclePhaseProjectionUseCase(),
            new FakeDailyLog(_ => dailyLogSaves++), new FakePhaseEdit(_ => phaseEditSaves++), refresh,
            new UnusedDashboard(), currentDateProvider: () => Today, adaptivePhaseContext: ctx);
        await vm.LoadDataCommand.ExecuteAsync(null);
        Assert.Equal(CyclePhaseDto.Luteal, ctx.CurrentPhase);

        vm.NextMonthCommand.Execute(null);
        vm.PreviousMonthCommand.Execute(null);
        var otherDay = vm.CalendarDays.FirstOrDefault(day => day.Date is { } date && date.Date != Today);
        if (otherDay is not null)
            vm.SelectCalendarDayCommand.Execute(otherDay);
        vm.ReturnToTodayCommand.Execute(null);

        Assert.Equal(0, dailyLogSaves);
        Assert.Equal(0, phaseEditSaves);
        Assert.Equal(0, refresh.InvalidateWorkoutAndDashboardCount);
        Assert.Equal(CyclePhaseDto.Luteal, ctx.CurrentPhase);
        Assert.False(ctx.IsHidden);
        Assert.Equal(MuscleCuties.UI.Services.Localization.UiTextCatalog.Format("Cycle_Bloom_OrbitDayFormat", 5),
            vm.OrbitDayText);
    }

    [Fact]
    public async Task Date_browsing_keeps_current_workout_decision_and_writes_nothing_to_any_store()
    {
        var storage = new FakeStorage();
        var harness = new Harness { UserId = 7, Snapshot = Snapshot(CyclePhaseDto.Luteal) };
        var ctx = new AdaptivePhaseContext(harness, harness, new PhaseVisibilityStore(storage), () => Today);
        await ctx.RefreshAsync();
        var dashboardOverview = new QueueDashboardOverview();
        var pending = dashboardOverview.Enqueue();
        var occurrence = Guid.NewGuid();
        var readyGateway = new FlatBloomStateContractTests.SwitchGateway(_ =>
            Task.FromResult(FlatBloomStateContractTests.Resolution(Guid.NewGuid(), occurrence)));
        using var dashboard = CreateDashboard(ctx, dashboardOverview, readyGateway);
        var dashboardLoad = dashboard.LoadDataCommand.ExecuteAsync(null);
        await pending.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        pending.Result.SetResult(DashboardSummary("Luteal", cycleCount: 3, insight: string.Empty,
            workoutDayId: MuscleCuties.Core.Domain.Workout.WorkoutSessionActionRule.ToLegacyIdentifier(occurrence)));
        await dashboardLoad;
        Assert.Equal(ReadyWorkoutKind.Verified, dashboard.ReadyWorkout.Kind);
        Assert.Equal(occurrence, dashboard.ReadyWorkout.OccurrenceId);
        var decisionBefore = dashboard.ReadyWorkout;
        var statusBefore = dashboard.ReadyStatusText;

        var dailyLogSaves = 0;
        var phaseEditSaves = 0;
        var refresh = new CountingRefreshNotifier();
        var overview = new MutableCycleOverview(Snapshot(CyclePhaseDto.Luteal));
        using var vm = new CycleViewModel(overview, new CyclePhaseProjectionUseCase(),
            new FakeDailyLog(_ => dailyLogSaves++), new FakePhaseEdit(_ => phaseEditSaves++), refresh,
            new UnusedDashboard(), currentDateProvider: () => Today, adaptivePhaseContext: ctx);
        await vm.LoadDataCommand.ExecuteAsync(null);
        var loadsBefore = harness.LoadCount;

        vm.NextMonthCommand.Execute(null);
        vm.PreviousMonthCommand.Execute(null);
        var otherDay = vm.CalendarDays.FirstOrDefault(day => day.Date is { } date && date.Date != Today);
        if (otherDay is not null)
            vm.SelectCalendarDayCommand.Execute(otherDay);
        vm.ReturnToTodayCommand.Execute(null);

        Assert.Empty(storage.Operations);
        Assert.Equal(0, dailyLogSaves);
        Assert.Equal(0, phaseEditSaves);
        Assert.Equal(0, refresh.InvalidateWorkoutAndDashboardCount);
        Assert.Equal(loadsBefore, harness.LoadCount);
        Assert.Equal(ReadyWorkoutKind.Verified, dashboard.ReadyWorkout.Kind);
        Assert.Equal(decisionBefore.OccurrenceId, dashboard.ReadyWorkout.OccurrenceId);
        Assert.Equal(decisionBefore.StatusText, dashboard.ReadyWorkout.StatusText);
        Assert.False(string.IsNullOrWhiteSpace(statusBefore));
        Assert.Equal(statusBefore, dashboard.ReadyStatusText);
    }

    internal static DashboardViewModel CreateDashboard(AdaptivePhaseContext context, IDashboardOverviewUseCase overview,
        IRollingPlanGateway? readyGateway = null) =>
        new(overview,
            new NoopInjuryUseCase(),
            new NoopDailyCheckInUseCase(),
            new CyclePhaseProjectionUseCase(),
            new NoopProfileUnitsUseCase(),
            () => Task.CompletedTask,
            () => Task.CompletedTask,
            _ => Task.CompletedTask,
            () => Task.CompletedTask,
            () => { },
            phaseContext: context, rollingGateway: readyGateway,
            rollingAccountIdProvider: readyGateway is null ? null : _ => Task.FromResult<Guid?>(Guid.Parse("00000000-0000-0000-0000-000000000007")),
            rollingContextProvider: readyGateway is null ? null : () => FlatBloomStateContractTests.Context());

    internal static DashboardOverviewResponse DashboardSummary(
        string phase,
        int cycleCount = 3,
        int cycleDay = 5,
        int daysUntilPeriod = 24,
        bool hasActiveCycle = true,
        string insight = "insight",
        string displayName = "Test User",
        int workoutDayId = 0) =>
        new(
            DisplayName: displayName,
            CurrentPhase: phase,
            PredictionSource: "personal",
            HasActiveCycle: hasActiveCycle,
            CurrentCycleStartDate: new DateOnly(2026, 12, 14),
            CurrentCycleDay: cycleDay,
            PredictedCycleLength: 28,
            DaysUntilPeriod: daysUntilPeriod,
            CycleCount: cycleCount,
            NeedsDailyCheckIn: false,
            HasActiveInjuries: false,
            ConsumedCalories: 0,
            ConsumedCarbs: 0,
            ConsumedFats: 0,
            ConsumedProtein: 0,
            TargetCalories: 2000,
            TargetCarbs: 200,
            TargetFats: 60,
            TargetProtein: 120,
            WorkoutStreakDays: 0,
            NutritionStreakDays: 0,
            HasTodayPhoto: false,
            CycleInsightText: insight,
            HydrationConsumed: "0 L",
            HydrationGoal: "2 L",
            SleepGoal: "8h",
            ReadinessScore: 0,
            ReadinessLabel: string.Empty,
            RecoveryScore: 0,
            RecoveryLabel: string.Empty,
            WorkoutTitle: "Rest",
            WorkoutSubtitle: string.Empty,
            WorkoutDurationText: string.Empty,
            WorkoutExercisesCount: "0",
            WorkoutIntensity: "Low",
            SessionProgressText: "Upcoming",
            WorkoutActivityTag: "REST",
            WorkoutDayId: workoutDayId,
            WorkoutActivitySections: [],
            TrendPoints: []);

    internal static AdaptivePhaseContext CreateContext(out Harness harness, CycleOverviewSnapshot? snapshot = null)
    {
        harness = new Harness { UserId = 7, Snapshot = snapshot };
        return new AdaptivePhaseContext(harness, harness, new PhaseVisibilityStore(new FakeStorage()), () => Today);
    }

    private static CycleOverviewSnapshot Snapshot(
        CyclePhaseDto phase,
        bool active = true,
        int day = 5,
        DateTime? cycleStart = null,
        DateTime? cachedAsOf = null) =>
        new(new CyclePredictionSummary(
            active,
            cycleStart ?? Today.AddDays(-4),
            day,
            28,
            phase,
            Today.AddDays(24),
            24,
            null,
            null,
            null,
            "personal",
            cachedAsOf), [], [], []);

    internal sealed class Harness : ICurrentProfileUserIdProvider, ICycleOverviewUseCase
    {
        public int UserId { get; set; }
        public bool UserIdThrows { get; set; }
        public TaskCompletionSource<int>? PendingIdentity { get; set; }
        public CycleOverviewSnapshot? Snapshot { get; set; }
        public bool Throw { get; set; }
        public bool Pending { get; set; }
        public int LoadCount { get; private set; }
        public (DateTime, DateTime) RequestedRange { get; private set; }
        public TaskCompletionSource LoadStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<CycleOverviewSnapshot?> PendingResult { get; private set; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<int> GetCurrentUserIdAsync(CancellationToken cancellationToken = default) =>
            UserIdThrows
                ? Task.FromException<int>(new InvalidOperationException("unresolved"))
                : PendingIdentity?.Task ?? Task.FromResult(UserId);

        public async Task<CycleOverviewSnapshot?> LoadAsync(DateTime rangeStart, DateTime rangeEnd,
            CancellationToken cancellationToken = default)
        {
            LoadCount++;
            RequestedRange = (rangeStart, rangeEnd);
            if (Pending)
            {
                PendingResult = new TaskCompletionSource<CycleOverviewSnapshot?>(
                    TaskCreationOptions.RunContinuationsAsynchronously);
                LoadStarted.TrySetResult();
                return await PendingResult.Task;
            }

            if (Throw)
                throw new InvalidOperationException("read failed");

            return Snapshot;
        }
    }

    private sealed class QueueDashboardOverview : IDashboardOverviewUseCase
    {
        private readonly Queue<PendingDashboardResponse> _pending = new();

        public PendingDashboardResponse Enqueue()
        {
            var pending = new PendingDashboardResponse();
            _pending.Enqueue(pending);
            return pending;
        }

        public Task<DashboardOverviewResponse> LoadAsync(DashboardOverviewRequest request, CancellationToken ct = default)
        {
            var pending = _pending.Dequeue();
            pending.Started.TrySetResult();
            return pending.Result.Task;
        }

        public Task<DashboardCalendarResponse> LoadCalendarAsync(DashboardCalendarRequest request,
            CancellationToken ct = default) => throw new NotSupportedException();
    }

    private sealed class PendingDashboardResponse
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<DashboardOverviewResponse> Result { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    internal sealed class NoopInjuryUseCase : IWorkoutInjuryUseCase
    {
        public Task<WorkoutInjuryImpactDto> GetImpactAsync(CancellationToken ct = default) =>
            throw new NotSupportedException();
        public Task<IReadOnlyList<WorkoutInjuryLogDto>> GetAllInjuriesAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<WorkoutInjuryLogDto>>([]);
        public Task SaveInjuryAsync(SaveWorkoutInjuryInput input, CancellationToken ct = default) => Task.CompletedTask;
        public Task ClearInjuryAsync(int injuryId, CancellationToken ct = default) => Task.CompletedTask;
        public Task DeleteInjuryAsync(int injuryId, CancellationToken ct = default) => Task.CompletedTask;
        public Task RefreshPlanAfterInjuryChangeAsync(CancellationToken ct = default) => Task.CompletedTask;
    }

    internal sealed class NoopDailyCheckInUseCase : IDailyCheckInUseCase
    {
        public DailyCheckInPresentationSettings PresentationSettings { get; } = new(true, true);
        public Task<DailyCheckInStatusResponse> GetStatusAsync(DailyCheckInStatusRequest request,
            CancellationToken ct = default) => throw new NotSupportedException();
        public Task<SubmitDailyCheckInResponse> SubmitAsync(SubmitDailyCheckInRequest request,
            CancellationToken ct = default) => throw new NotSupportedException();
    }

    internal sealed class NoopProfileUnitsUseCase : IProfileUnitsUseCase
    {
        public Task<LoadProfileUnitsResult> LoadAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new LoadProfileUnitsResult(null, ProfileUnitsError.None));
        public Task<SaveProfileUnitsResult> SaveAsync(SaveProfileUnitsRequest request,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private sealed class MutableCycleOverview(CycleOverviewSnapshot snapshot) : ICycleOverviewUseCase
    {
        public CycleOverviewSnapshot Snapshot { get; set; } = snapshot;
        public Task<CycleOverviewSnapshot?> LoadAsync(DateTime rangeStart, DateTime rangeEnd,
            CancellationToken cancellationToken = default) => Task.FromResult<CycleOverviewSnapshot?>(Snapshot);
    }

    private sealed class FakePhaseEdit(Action<CyclePhaseEditRequest>? onSave = null) : ICyclePhaseEditUseCase
    {
        public Task<CyclePhaseEditResult> RemoveStartAsync(DateTime date, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public CyclePhaseEditRequest? LastRequest { get; private set; }
        public Task<CyclePhaseEditResult> SaveAsync(CyclePhaseEditRequest request,
            CancellationToken cancellationToken = default)
        {
            LastRequest = request;
            onSave?.Invoke(request);
            return Task.FromResult(CyclePhaseEditResult.Saved);
        }
    }

    private sealed class PendingPhaseEdit : ICyclePhaseEditUseCase
    {
        public Task<CyclePhaseEditResult> RemoveStartAsync(DateTime date, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<CyclePhaseEditResult> Result { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<CyclePhaseEditResult> SaveAsync(CyclePhaseEditRequest request,
            CancellationToken cancellationToken = default)
        {
            Started.TrySetResult();
            return Result.Task;
        }
    }

    private sealed class FakeDailyLog(Action<CycleDailyLogRequest>? onSave = null) : ICycleDailyLogUseCase
    {
        public Task<CycleDailyLogSnapshot?> LoadAsync(DateTime date, CancellationToken cancellationToken = default) =>
            Task.FromResult<CycleDailyLogSnapshot?>(null);
        public Task<bool> SaveAsync(CycleDailyLogRequest request, CancellationToken cancellationToken = default)
        {
            onSave?.Invoke(request);
            return Task.FromResult(true);
        }
    }

    private sealed class CountingRefreshNotifier : IProfileRefreshNotifier
    {
        public int InvalidateWorkoutAndDashboardCount { get; private set; }
        public void InvalidateAll() { }
        public void InvalidateWorkoutAndDashboard() => InvalidateWorkoutAndDashboardCount++;
        public void InvalidateDashboard() { }
    }

    private sealed class UnusedDashboard : IDashboardOverviewUseCase
    {
        public Task<DashboardOverviewResponse> LoadAsync(DashboardOverviewRequest request,
            CancellationToken ct = default) => throw new NotSupportedException();
        public Task<DashboardCalendarResponse> LoadCalendarAsync(DashboardCalendarRequest request,
            CancellationToken ct = default) => throw new NotSupportedException();
    }

    [Fact]
    public async Task Privacy_switch_off_hides_at_once_without_saving_choices()
    {
        var storage = new FakeStorage();
        var harness = new Harness { UserId = 7, Snapshot = Snapshot(CyclePhaseDto.Luteal) };
        var ctx = new AdaptivePhaseContext(harness, harness, new PhaseVisibilityStore(storage), () => Today);
        using var vm = new ProfilePhaseVisibilityViewModel(ctx);
        vm.Attach();
        await ctx.RefreshAsync();

        vm.SwitchValue = false;

        Assert.True(ctx.IsHidden);
        Assert.False(vm.HasPendingChoice);
        Assert.Equal("1", storage.Values["privacy.phase.hidden.7"]);
        Assert.Equal(string.Empty, vm.CycleDayText);
    }

    [Fact]
    public async Task Privacy_switch_on_waits_for_save_choices_and_survives_reload()
    {
        var storage = new FakeStorage();
        storage.Values["privacy.phase.hidden.7"] = "1";
        var harness = new Harness { UserId = 7, Snapshot = Snapshot(CyclePhaseDto.Luteal) };
        var ctx = new AdaptivePhaseContext(harness, harness, new PhaseVisibilityStore(storage), () => Today);
        using var vm = new ProfilePhaseVisibilityViewModel(ctx);
        vm.Attach();
        await ctx.RefreshAsync();

        vm.SwitchValue = true;

        Assert.True(vm.SwitchValue);
        Assert.True(vm.HasPendingChoice);
        Assert.True(ctx.IsHidden);
        Assert.Empty(storage.Operations);
        Assert.Equal(string.Empty, vm.CycleDayText);

        await vm.SaveChoicesCommand.ExecuteAsync(null);

        Assert.False(vm.HasPendingChoice);
        Assert.True(vm.IsVisible);
        Assert.NotEqual(string.Empty, vm.CycleDayText);
        var reloaded = new AdaptivePhaseContext(harness, harness, new PhaseVisibilityStore(storage), () => Today);
        await reloaded.RefreshAsync();
        Assert.False(reloaded.IsHidden);
    }

    [Fact]
    public async Task Privacy_unsaved_choice_is_dropped_on_leave_and_on_account_change()
    {
        var storage = new FakeStorage();
        storage.Values["privacy.phase.hidden.7"] = "1";
        var harness = new Harness { UserId = 7, Snapshot = Snapshot(CyclePhaseDto.Luteal) };
        var ctx = new AdaptivePhaseContext(harness, harness, new PhaseVisibilityStore(storage), () => Today);
        using var vm = new ProfilePhaseVisibilityViewModel(ctx);
        vm.Attach();
        await ctx.RefreshAsync();

        vm.SwitchValue = true;
        vm.Detach();
        Assert.False(vm.HasPendingChoice);

        vm.Attach();
        vm.SwitchValue = true;
        ctx.Invalidate();

        Assert.False(vm.HasPendingChoice);
        Assert.False(vm.SwitchValue);
        Assert.Empty(storage.Operations);
    }

    internal sealed class FakeStorage : IProtectedPhaseVisibilityStorage
    {
        public Dictionary<string, string> Values { get; } = new();
        public List<string> Operations { get; } = new();
        public bool ReadThrows { get; set; }
        public bool WriteThrows { get; set; }
        public bool RemoveThrows { get; set; }
        public TaskCompletionSource? GateWrite { get; set; }

        public Task<string?> GetAsync(string key, CancellationToken cancellationToken = default) =>
            ReadThrows
                ? Task.FromException<string?>(new InvalidOperationException("keychain unavailable"))
                : Task.FromResult(Values.TryGetValue(key, out var value) ? value : null);

        public async Task SetAsync(string key, string value, CancellationToken cancellationToken = default)
        {
            if (GateWrite is { } gate)
                await gate.Task;
            if (WriteThrows)
                throw new InvalidOperationException("keychain unavailable");
            Operations.Add(value);
            Values[key] = value;
        }

        public async Task RemoveAsync(string key, CancellationToken cancellationToken = default)
        {
            if (GateWrite is { } gate)
                await gate.Task;
            if (RemoveThrows)
                throw new InvalidOperationException("keychain unavailable");
            Operations.Add("removed");
            Values.Remove(key);
        }
    }
}
