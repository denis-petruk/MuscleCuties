using System.Runtime.CompilerServices;
using MuscleCuties.UI.Models.UI.Cycle;
using MuscleCuties.UI.Services.Dashboard;
using MuscleCuties.UI.Services.Localization;
using MuscleCuties.UI.Services.Profile;
using MuscleCuties.UI.ViewModels.Cycle;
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

/// <summary>The Past cycles sheet: instant months, logged marks, completed cycles, the two corrections, the save feedback
/// and what privacy closes.</summary>
public sealed class CyclePastCyclesTests
{
    private static readonly DateTime Today = new(2026, 12, 18);
    private static readonly DateTime CycleStart = new(2026, 12, 11);

    [Fact]
    public async Task Turning_months_inside_the_loaded_year_is_instant_and_reads_nothing()
    {
        var rig = await Rig.CreateAsync();
        using var vm = rig.Vm;
        Assert.Equal(1, rig.Overview.Loads);

        for (var step = 1; step <= 6; step++)
        {
            vm.PreviousMonthCommand.Execute(null);
            Assert.Equal(new DateTime(2026, 12, 1).AddMonths(-step), vm.CalendarDays[0].Date);
        }

        vm.ReturnToTodayCommand.Execute(null);
        vm.NextMonthCommand.Execute(null);

        Assert.Equal(new DateTime(2027, 1, 1), vm.CalendarDays[0].Date);
        Assert.All(vm.CalendarDays, day => Assert.True(day.IsPredictedFuture));
        Assert.Equal(1, rig.Overview.Loads);
        Assert.Equal(new DateTime(2025, 12, 1), rig.Overview.Ranges[0].Start);
        Assert.Equal(new DateTime(2027, 2, 28), rig.Overview.Ranges[0].End);
    }

    [Fact]
    public async Task Browsing_past_the_loaded_year_keeps_the_month_on_screen_and_reads_one_more_year()
    {
        var rig = await Rig.CreateAsync();
        using var vm = rig.Vm;
        rig.Overview.Gate = new TaskCompletionSource();

        for (var step = 0; step < 12; step++)
            vm.PreviousMonthCommand.Execute(null);

        Assert.Equal(new DateTime(2025, 12, 1), vm.CalendarDays[0].Date);
        Assert.Equal(2, rig.Overview.Loads);
        rig.Overview.Gate.SetResult();
        await vm.EarlierMonthsTask;

        Assert.Equal(new DateTime(2025, 12, 1), vm.CalendarDays[0].Date);
        Assert.Equal(new DateTime(2024, 12, 1), rig.Overview.Ranges[1].Start);
        Assert.False(vm.HasCalendarNavigationStatus);

        // Today's summary is not touched by browsing.
        Assert.Equal(8, vm.CurrentDay);
    }

    [Fact]
    public async Task A_failed_read_of_earlier_months_says_so_and_turning_the_month_retries()
    {
        var rig = await Rig.CreateAsync();
        using var vm = rig.Vm;
        rig.Overview.Fail = true;
        for (var step = 0; step < 12; step++)
            vm.PreviousMonthCommand.Execute(null);
        await vm.EarlierMonthsTask;
        Assert.Equal(UiTextCatalog.Get("Cycle_Calendar_LoadFailed"), vm.CalendarNavigationStatusText);
        Assert.NotEmpty(vm.CalendarDays);

        rig.Overview.Fail = false;
        vm.PreviousMonthCommand.Execute(null);
        await vm.EarlierMonthsTask;
        Assert.False(vm.HasCalendarNavigationStatus);
        Assert.Equal(3, rig.Overview.Loads);
    }

    [Fact]
    public async Task Calendar_marks_flow_and_symptoms_and_separates_estimates_ahead()
    {
        var rig = await Rig.CreateAsync(Snapshot(
            logs: [Log(CycleStart, FlowIntensityDto.Medium), Log(CycleStart.AddDays(1), FlowIntensityDto.None)],
            symptoms: [Symptom(CycleStart, SymptomTypeDto.Cramps)]));
        using var vm = rig.Vm;

        var start = Day(vm, CycleStart);
        Assert.True(start.HasFlowLog);
        Assert.True(start.HasSymptomLog);
        Assert.False(Day(vm, CycleStart.AddDays(1)).HasFlowLog);
        Assert.False(Day(vm, Today).IsPredictedFuture);
        Assert.True(Day(vm, Today.AddDays(1)).IsPredictedFuture);
        Assert.True(Day(vm, CycleStart.AddDays(-1)).IsNeutral);
        Assert.DoesNotContain(vm.CalendarDays, day => day.DisplayDayLabel.Contains('*'));
        Assert.Contains(UiTextCatalog.Get("Cycle_Day_FlowLogged"), start.AccessibilityDescription, StringComparison.Ordinal);
        Assert.Contains("Cycle_Day_EstimateFormat", Day(vm, Today.AddDays(1)).AccessibilityDescription, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Tapping_a_day_opens_its_detail_with_what_was_logged_and_can_log_that_day()
    {
        var rig = await Rig.CreateAsync(Snapshot(symptoms: [Symptom(CycleStart, SymptomTypeDto.Cramps)]));
        using var vm = rig.Vm;
        vm.OpenPastCyclesCommand.Execute(null);

        vm.SelectCalendarDayCommand.Execute(Day(vm, CycleStart));
        Assert.True(vm.IsDatePhaseModalVisible);
        Assert.Contains(UiTextCatalog.Get("Cycle_QuickLog_SymptomCramps"), vm.SelectedDayLoggedText, StringComparison.Ordinal);
        Assert.True(vm.CanLogSelectedDay);

        rig.DailyLog.Pending = new TaskCompletionSource<CycleDailyLogSnapshot?>();
        vm.LogSelectedDayCommand.Execute(null);
        Assert.False(vm.IsDatePhaseModalVisible);
        Assert.True(vm.IsQuickLogSheetVisible);
        Assert.True(vm.SymptomOptions.Single(option => option.Type == SymptomTypeDto.Cramps).IsSelected);

        vm.CloseQuickLogSheetCommand.Execute(null);
        vm.SelectCalendarDayCommand.Execute(Day(vm, Today.AddDays(3)));
        Assert.False(vm.CanLogSelectedDay);
        Assert.False(vm.SaveDatePhaseCommand.CanExecute(null));
    }

    [Fact]
    public async Task Completed_cycles_are_listed_newest_first_and_an_open_cycle_is_not_one()
    {
        var rig = await Rig.CreateAsync(Snapshot(history:
        [
            new CycleHistoryItem(1, new DateTime(2026, 10, 14), new DateTime(2026, 11, 12), 29),
            new CycleHistoryItem(2, new DateTime(2026, 11, 12), CycleStart, 29),
            new CycleHistoryItem(3, CycleStart, null, 28)
        ]));
        using var vm = rig.Vm;

        Assert.True(vm.HasCompletedCycles);
        Assert.Equal(2, vm.CompletedCycles.Count);
        Assert.Contains(DisplayFormat.Date(new DateTime(2026, 11, 12)), vm.CompletedCycles[0].StartText, StringComparison.Ordinal);
        Assert.Equal(UiTextCatalog.FormatPlural("Cycle_Past_Length", 29), vm.CompletedCycles[0].LengthText);
        Assert.Equal(UiTextCatalog.Format("Cycle_Bloom_PastCyclesFormat", 29, 2), vm.PastCyclesSupportText);
    }

    [Theory]
    [InlineData(true, "Cycle_Past_EmptyFirstCycle")]
    [InlineData(false, "Cycle_Past_EmptyNoHistory")]
    public async Task Without_completed_cycles_one_line_says_what_will_appear(bool hasOpenCycle, string key)
    {
        var rig = await Rig.CreateAsync(hasOpenCycle ? Snapshot() : Snapshot(active: false, history: []));
        using var vm = rig.Vm;
        Assert.False(vm.HasCompletedCycles);
        Assert.Equal(UiTextCatalog.Get(key), vm.CompletedCyclesEmptyText);
    }

    [Fact]
    public async Task My_period_started_and_correct_the_phase_ask_first_and_save_what_they_name()
    {
        var rig = await Rig.CreateAsync();
        using var vm = rig.Vm;

        vm.StartPeriodTodayCommand.Execute(null);
        Assert.True(vm.IsAdvanceConfirmPopupVisible);
        Assert.Equal(UiTextCatalog.Get("Cycle_Advance_StartTitle"), vm.AdvanceConfirmTitle);
        vm.CloseAdvanceConfirmCommand.Execute(null);
        Assert.Empty(rig.PhaseEdit.Saves);

        Assert.True(vm.CanCorrectPhase);
        vm.AdvancePhaseCommand.Execute(null);
        Assert.Contains(UiTextCatalog.Get("Cycle_Phase_Ovulatory_Name"), vm.AdvanceConfirmTitle, StringComparison.Ordinal);
        await vm.ConfirmAdvanceCommand.ExecuteAsync(null);
        Assert.Equal(CyclePhase.Ovulatory, Assert.Single(rig.PhaseEdit.Saves).Phase);
        Assert.True(vm.HasSaveConfirmation);

        vm.StartPeriodTodayCommand.Execute(null);
        await vm.ConfirmAdvanceCommand.ExecuteAsync(null);
        Assert.Equal(CyclePhase.Menstrual, rig.PhaseEdit.Saves[1].Phase);
        Assert.Equal(Today, rig.PhaseEdit.Saves[1].Date);
    }

    [Fact]
    public async Task A_save_for_today_never_flashes_the_hidden_page_or_closes_the_calendar()
    {
        var rig = await Rig.CreateAsync();
        using var vm = rig.Vm;
        vm.OpenPastCyclesCommand.Execute(null);
        var hidden = 0;
        vm.PropertyChanged += (_, args) => hidden += args.PropertyName == nameof(vm.IsPhaseHidden) ? 1 : 0;

        vm.StartPeriodTodayCommand.Execute(null);
        await vm.ConfirmAdvanceCommand.ExecuteAsync(null);

        Assert.Equal(0, hidden);
        Assert.True(vm.IsPastCyclesSheetVisible);
    }

    [Fact]
    public async Task After_the_last_phase_only_a_period_start_is_offered_and_not_twice_a_day()
    {
        var rig = await Rig.CreateAsync(Snapshot(phase: CyclePhase.Luteal));
        using var vm = rig.Vm;
        Assert.False(vm.CanCorrectPhase);
        Assert.True(vm.CanStartPeriodToday);

        var started = await Rig.CreateAsync(Snapshot(phase: CyclePhase.Menstrual,
            history: [new CycleHistoryItem(3, Today, null, 0)]));
        using var startedVm = started.Vm;
        Assert.False(startedVm.CanStartPeriodToday);
        Assert.Contains(UiTextCatalog.Get("Cycle_Today_PeriodStarted"), startedVm.LoggedTodayRowText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Saving_symptoms_confirms_shows_them_on_the_page_and_reopens_filled_at_once()
    {
        var rig = await Rig.CreateAsync();
        using var vm = rig.Vm;
        Assert.Equal(UiTextCatalog.Get("Cycle_Today_NothingLogged"), vm.LoggedTodayRowText);
        rig.DailyLog.OnSave = request => rig.Overview.Snapshot = Snapshot(symptoms:
            [.. request.Symptoms.Select(symptom => Symptom(request.Date, symptom))]);

        vm.OpenQuickLogCommand.Execute(null);
        Assert.False(vm.IsQuickLogLoading);
        vm.ToggleSymptomCommand.Execute(vm.SymptomOptions.Single(option => option.Type == SymptomTypeDto.Cramps));
        await vm.SaveQuickLogCommand.ExecuteAsync(null);

        var cramps = UiTextCatalog.Get("Cycle_QuickLog_SymptomCramps");
        Assert.False(vm.IsQuickLogSheetVisible);
        Assert.Equal(UiTextCatalog.Get("Cycle_Saved"), vm.SaveConfirmationText);
        Assert.Equal(cramps, vm.LoggedTodayRowText);
        Assert.Equal(Today, vm.DayAnswer?.Date);
        Assert.False(vm.DayAnswer?.IsRemoved);

        // The stored entry is still on its way, and the sheet already shows it.
        rig.DailyLog.Pending = new TaskCompletionSource<CycleDailyLogSnapshot?>();
        vm.OpenQuickLogCommand.Execute(null);
        Assert.False(vm.IsQuickLogLoading);
        Assert.True(vm.SymptomOptions.Single(option => option.Type == SymptomTypeDto.Cramps).IsSelected);
    }

    [Fact]
    public async Task A_saved_entry_stays_on_the_page_when_the_refresh_fails()
    {
        var rig = await Rig.CreateAsync();
        using var vm = rig.Vm;
        rig.Overview.Fail = true;
        rig.DailyLog.Pending = new TaskCompletionSource<CycleDailyLogSnapshot?>();

        vm.OpenQuickLogCommand.Execute(null);
        vm.ToggleSymptomCommand.Execute(vm.SymptomOptions.Single(option => option.Type == SymptomTypeDto.Acne));
        await vm.SaveQuickLogCommand.ExecuteAsync(null);

        Assert.Equal(UiTextCatalog.Get("Cycle_QuickLog_SymptomAcne"), vm.LoggedTodayRowText);
        Assert.Equal(string.Empty, vm.QuickLogStatusText);
        vm.OpenQuickLogCommand.Execute(null);
        Assert.True(vm.SymptomOptions.Single(option => option.Type == SymptomTypeDto.Acne).IsSelected);
    }

    [Fact]
    public async Task A_late_stored_answer_does_not_undo_her_taps()
    {
        var rig = await Rig.CreateAsync();
        using var vm = rig.Vm;
        rig.DailyLog.Pending = new TaskCompletionSource<CycleDailyLogSnapshot?>();
        vm.OpenQuickLogCommand.Execute(null);
        vm.ToggleSymptomCommand.Execute(vm.SymptomOptions.Single(option => option.Type == SymptomTypeDto.Nausea));

        rig.DailyLog.Pending.SetResult(null);
        await Task.Yield();

        Assert.True(vm.SymptomOptions.Single(option => option.Type == SymptomTypeDto.Nausea).IsSelected);
    }

    [Fact]
    public async Task The_page_action_logs_today_whatever_day_the_calendar_was_on()
    {
        var rig = await Rig.CreateAsync();
        using var vm = rig.Vm;
        vm.SelectCalendarDayCommand.Execute(Day(vm, CycleStart));
        vm.OpenQuickLogCommand.Execute(null);
        Assert.Equal(Today, vm.SelectedDate);
    }

    [Fact]
    public async Task Hiding_the_details_closes_the_calendar_and_blocks_it()
    {
        var rig = await Rig.CreateAsync();
        using var vm = rig.Vm;
        vm.OpenPastCyclesCommand.Execute(null);
        vm.SelectCalendarDayCommand.Execute(Day(vm, Today));
        vm.StartPeriodTodayCommand.Execute(null);

        await vm.HideCycleDetailsCommand.ExecuteAsync(null);

        Assert.True(vm.IsPhaseHidden);
        Assert.False(vm.IsPastCyclesSheetVisible);
        Assert.False(vm.IsDatePhaseModalVisible);
        Assert.False(vm.IsAdvanceConfirmPopupVisible);

        vm.OpenPastCyclesCommand.Execute(null);
        vm.SelectCalendarDayCommand.Execute(Day(vm, Today));
        vm.AdvancePhaseCommand.Execute(null);
        vm.StartPeriodTodayCommand.Execute(null);
        Assert.False(vm.IsPastCyclesSheetVisible);
        Assert.False(vm.IsDatePhaseModalVisible);
        Assert.False(vm.IsAdvanceConfirmPopupVisible);
    }

    [Fact]
    public void The_sheet_shows_the_month_calendar_first_and_is_anchored_like_the_symptoms_sheet()
    {
        var sheet = ReadSource("Controls", "Cycle", "CyclePastCyclesSheet.xaml");
        Assert.Contains("Style=\"{StaticResource ModalSurface}\" VerticalOptions=\"End\"", sheet, StringComparison.Ordinal);
        Assert.Contains("<sharedControls:ModalSheetHeader", sheet, StringComparison.Ordinal);
        Assert.Contains("<cycleControls:CycleMonthGrid", sheet, StringComparison.Ordinal);
        Assert.True(sheet.IndexOf("CycleMonthGrid", StringComparison.Ordinal) <
                    sheet.IndexOf("ItemsSource=\"{Binding CompletedCycles}\"", StringComparison.Ordinal));
        foreach (var command in new[]
                 {
                     "PreviousMonthCommand", "NextMonthCommand", "ReturnToTodayCommand", "SelectCalendarDayCommand",
                     "StartPeriodTodayCommand", "AdvancePhaseCommand", "ClosePastCyclesCommand"
                 })
            Assert.Contains($"{{Binding {command}}}", sheet, StringComparison.Ordinal);
        Assert.DoesNotContain("Cycle_Bloom_Close", sheet, StringComparison.Ordinal);

        var page = ReadSource("Pages", "Cycle", "CyclePage.xaml");
        // A sheet built hidden with the page never draws its backdrop, so each one is built when it first opens.
        Assert.DoesNotMatch(@"<cycleControls:\w*(Sheet|Popup|Modal)\b", page);
        var pageCode = ReadSource("Pages", "Cycle", "CyclePage.xaml.cs");
        foreach (var (name, type, state) in new[]
                 {
                     ("PastCyclesSheet", "CyclePastCyclesSheet", "IsPastCyclesSheetVisible"),
                     ("AdvanceConfirmPopup", "CycleAdvanceConfirmPopup", "IsAdvanceConfirmPopupVisible")
                 })
        {
            Assert.Contains($"x:TypeArguments=\"cycleControls:{type}\"", page, StringComparison.Ordinal);
            Assert.Contains($"nameof(CycleViewModel.{state})", pageCode, StringComparison.Ordinal);
            Assert.Contains($"{name}.LoadIfNeededAsync(_viewModel.{state})", pageCode, StringComparison.Ordinal);
        }
        Assert.Contains("{Binding LoggedTodayRowText}", page, StringComparison.Ordinal);
        Assert.Contains("{Binding SaveConfirmationText}", page, StringComparison.Ordinal);
        Assert.Contains("{Binding SaveConfirmationText}", sheet, StringComparison.Ordinal);
        Assert.DoesNotContain("IsQuickLogLoading", ReadSource("Controls", "Cycle", "CycleQuickLogBottomSheet.xaml"),
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_day_whose_entry_cannot_be_read_offers_retry_and_is_never_saved_over()
    {
        var rig = await Rig.CreateAsync();
        using var vm = rig.Vm;
        var saves = 0;
        rig.DailyLog.OnSave = _ => saves++;
        rig.DailyLog.Pending = new TaskCompletionSource<CycleDailyLogSnapshot?>();
        rig.DailyLog.Pending.SetException(new HttpRequestException("offline"));
        var date = DateTime.Today.AddYears(-3);

        vm.OpenQuickLog(new CycleDayItem { Date = date, Day = 1 });
        var cramps = vm.SymptomOptions.Single(option => option.Type == SymptomTypeDto.Cramps);
        vm.ToggleSymptomCommand.Execute(cramps);
        Assert.True(vm.IsQuickLogLoadError);
        Assert.False(vm.SaveQuickLogCommand.CanExecute(null));
        await vm.SaveQuickLogCommand.ExecuteAsync(null);
        Assert.Equal(0, saves);

        rig.DailyLog.Pending = new TaskCompletionSource<CycleDailyLogSnapshot?>();
        rig.DailyLog.Pending.SetResult(new CycleDailyLogSnapshot(date, false, null, [SymptomTypeDto.Headache]));
        await vm.RetryQuickLogLoadCommand.ExecuteAsync(null);

        Assert.False(vm.IsQuickLogLoadError);
        Assert.True(vm.SymptomOptions.Single(option => option.Type == SymptomTypeDto.Headache).IsSelected);
        Assert.False(vm.SaveQuickLogCommand.CanExecute(null));
        vm.ToggleSymptomCommand.Execute(vm.SymptomOptions.Single(option => option.Type == SymptomTypeDto.Cramps));
        Assert.True(vm.SaveQuickLogCommand.CanExecute(null));
    }

    [Fact]
    public async Task Save_is_active_only_while_the_sheet_differs_from_what_is_stored()
    {
        var rig = await Rig.CreateAsync(Snapshot(logs: [Log(Today, FlowIntensityDto.Light)],
            symptoms: [Symptom(Today, SymptomTypeDto.Cramps)]));
        using var vm = rig.Vm;
        rig.DailyLog.Pending = new TaskCompletionSource<CycleDailyLogSnapshot?>();
        rig.DailyLog.Pending.SetResult(
            new CycleDailyLogSnapshot(Today, false, FlowIntensityDto.Light, [SymptomTypeDto.Cramps]));

        vm.OpenQuickLogCommand.Execute(null);
        Assert.True(vm.HasQuickLogInput);
        Assert.False(vm.SaveQuickLogCommand.CanExecute(null));
        Assert.NotEmpty(vm.SaveQuickLogHint);

        Tap(SymptomTypeDto.Acne);
        Assert.True(vm.SaveQuickLogCommand.CanExecute(null));
        Assert.Empty(vm.SaveQuickLogHint);
        Tap(SymptomTypeDto.Acne);
        Assert.False(vm.SaveQuickLogCommand.CanExecute(null));

        // Removing the last stored symptom is a change to save.
        Tap(SymptomTypeDto.Cramps);
        Assert.True(vm.SaveQuickLogCommand.CanExecute(null));

        void Tap(SymptomTypeDto type) =>
            vm.ToggleSymptomCommand.Execute(vm.SymptomOptions.Single(option => option.Type == type));
    }

    [Fact]
    public async Task A_flow_taken_back_leaves_nothing_to_save()
    {
        var rig = await Rig.CreateAsync();
        using var vm = rig.Vm;
        vm.OpenQuickLogCommand.Execute(null);
        Assert.False(vm.SaveQuickLogCommand.CanExecute(null));

        // Day 8 of a running cycle: a flow does not mark a period start by itself.
        Tap(FlowIntensityDto.Light);
        Assert.False(vm.IsPeriodStarted);
        Assert.True(vm.SaveQuickLogCommand.CanExecute(null));
        Tap(FlowIntensityDto.Light);
        Assert.False(vm.IsPeriodStarted);
        Assert.False(vm.SaveQuickLogCommand.CanExecute(null));

        Tap(FlowIntensityDto.Heavy);
        Tap(FlowIntensityDto.None);
        Assert.False(vm.IsPeriodStarted);
        Assert.False(vm.SaveQuickLogCommand.CanExecute(null));

        void Tap(FlowIntensityDto level) =>
            vm.SelectFlowCommand.Execute(vm.FlowOptions.Single(option => option.Intensity == level));
    }

    [Fact]
    public async Task A_day_ahead_only_explains_itself_and_a_past_day_saves_a_phase_once_it_is_news()
    {
        var rig = await Rig.CreateAsync(Snapshot(logs: [Log(CycleStart, FlowIntensityDto.Medium)]));
        using var vm = rig.Vm;

        // Ahead: the hint is a fixed line on the sheet, not an error, and nothing there can be saved.
        vm.SelectCalendarDayCommand.Execute(Day(vm, Today.AddDays(3)));
        Assert.False(vm.CanLogSelectedDay);
        Assert.False(vm.HasPhaseEditStatus);
        Assert.False(vm.SaveDatePhaseCommand.CanExecute(null));
        vm.CloseDatePhaseModalCommand.Execute(null);

        // Without an estimate there is no phase to save until she picks one.
        vm.SelectCalendarDayCommand.Execute(Day(vm, CycleStart.AddDays(-2)));
        Assert.False(vm.SaveDatePhaseCommand.CanExecute(null));
        vm.SelectPhaseOptionCommand.Execute(vm.PhaseEditOptions.Single(option => option.Phase == CyclePhase.Luteal));
        Assert.True(vm.SaveDatePhaseCommand.CanExecute(null));
        vm.CloseDatePhaseModalCommand.Execute(null);

        // A logged phase is already saved; an estimate can still be confirmed as it is.
        vm.SelectCalendarDayCommand.Execute(Day(vm, CycleStart));
        Assert.True(Day(vm, CycleStart).HasPhaseShiftLog);
        Assert.False(vm.SaveDatePhaseCommand.CanExecute(null));
        vm.SelectPhaseOptionCommand.Execute(vm.PhaseEditOptions.Single(option => option.Phase == CyclePhase.Follicular));
        Assert.True(vm.SaveDatePhaseCommand.CanExecute(null));
        vm.CloseDatePhaseModalCommand.Execute(null);
        vm.SelectCalendarDayCommand.Execute(Day(vm, CycleStart.AddDays(2)));
        Assert.True(vm.SaveDatePhaseCommand.CanExecute(null));
    }

    [Theory]
    [InlineData("Cycle", "CycleDatePhaseModal.xaml", "CloseDatePhaseModalCommand")]
    [InlineData("Cycle", "CycleAdvanceConfirmPopup.xaml", "CloseAdvanceConfirmCommand")]
    [InlineData("Cycle", "CycleWarningPopup.xaml", "CloseCycleWarningPopupCommand")]
    [InlineData("Dashboard", "DailyCheckInModal.xaml", "CloseCommand,")]
    public void A_sheet_closes_from_its_backdrop_and_from_one_control(string folder, string file, string command)
    {
        var sheet = ReadSource("Controls", folder, file);
        Assert.Equal(2, sheet.Split($"{{Binding {command}").Length - 1);
    }

    [Fact]
    public async Task The_legend_names_only_what_the_visible_month_shows()
    {
        var rig = await Rig.CreateAsync(Snapshot(logs: [Log(CycleStart, FlowIntensityDto.Medium)]));
        using var vm = rig.Vm;

        // The cycle began on the 11th: earlier days have no phase, later ones are still ahead.
        var legend = vm.CalendarLegend;
        var shown = vm.CalendarDays.Where(day => !day.IsNeutral && !day.IsToday).Select(day => day.Phase).ToHashSet();
        Assert.Equal(shown.Contains(CyclePhase.Menstrual), legend.HasMenstrual);
        Assert.Equal(shown.Contains(CyclePhase.Follicular), legend.HasFollicular);
        Assert.Equal(shown.Contains(CyclePhase.Ovulatory), legend.HasOvulatory);
        Assert.Equal(shown.Contains(CyclePhase.Luteal), legend.HasLuteal);
        Assert.True(legend.HasMenstrual);
        Assert.True(legend.HasFlow);
        Assert.False(legend.HasSymptoms);
        Assert.Equal(UiTextCatalog.Get("Cycle_Past_LegendNote"), legend.Note);

        // A month without estimates or marks has no legend at all.
        vm.PreviousMonthCommand.Execute(null);
        Assert.False(vm.CalendarLegend.IsVisible);
        Assert.Equal(string.Empty, vm.CalendarLegend.Note);
    }

    [Fact]
    public void The_sheets_have_one_way_back_and_no_pinned_row_that_holds_nothing_else()
    {
        foreach (var name in new[] { "CyclePastCyclesSheet.xaml", "CycleQuickLogBottomSheet.xaml" })
        {
            var sheet = ReadSource("Controls", "Cycle", name);
            var close = name.StartsWith("CyclePast", StringComparison.Ordinal)
                ? "{Binding ClosePastCyclesCommand}"
                : "{Binding CloseQuickLogSheetCommand}";
            // The dimmed area and the back row; no second button for the same thing. A first entry adds one quiet
            // "I don't remember" link, which closes without saving, so the past-cycles sheet has three.
            Assert.Equal(name.StartsWith("CyclePast", StringComparison.Ordinal) ? 3 : 2, sheet.Split(close).Length - 1);
            Assert.Contains("<sharedControls:ScrollEdgeFade Grid.Row=\"1\" />", sheet, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task A_first_entry_asks_one_question_with_no_completed_cycles_or_corrections()
    {
        var rig = await Rig.CreateAsync(Snapshot(active: false, history: []));
        using var vm = rig.Vm;
        vm.OpenPastCyclesCommand.Execute(null);

        Assert.True(vm.IsFirstPeriodEntry);
        Assert.False(vm.HasCompletedCycles);
        Assert.False(vm.HasFirstStartSelection);

        var sheet = ReadSource("Controls", "Cycle", "CyclePastCyclesSheet.xaml");
        Assert.Contains("IsVisible=\"{Binding IsFirstPeriodEntry, Converter={StaticResource InvertedBoolConverter}}\"", sheet, StringComparison.Ordinal);
        Assert.Contains("Property=\"Title\" Value=\"{loc:LocalizedText Cycle_FirstStart_Title}\"", sheet, StringComparison.Ordinal);
        Assert.Contains("Text=\"{loc:LocalizedText Cycle_FirstStart_Hint}\"", sheet, StringComparison.Ordinal);
        Assert.Contains("SelectedDate=\"{Binding SelectedDate}\"", sheet, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_first_entry_cannot_choose_a_day_ahead()
    {
        var rig = await Rig.CreateAsync(Snapshot(active: false, history: []));
        using var vm = rig.Vm;
        vm.OpenPastCyclesCommand.Execute(null);

        vm.SelectCalendarDayCommand.Execute(Day(vm, Today.AddDays(3)));

        Assert.False(vm.HasFirstStartSelection);
        Assert.False(vm.IsDatePhaseModalVisible);
        Assert.False(vm.SaveFirstStartCommand.CanExecute(null));
    }

    [Fact]
    public async Task Saving_a_past_day_on_a_first_entry_sends_that_date_and_closes_the_sheet()
    {
        var rig = await Rig.CreateAsync(Snapshot(active: false, history: []));
        using var vm = rig.Vm;
        vm.OpenPastCyclesCommand.Execute(null);
        var date = new DateTime(2026, 12, 8);

        vm.SelectCalendarDayCommand.Execute(Day(vm, date));
        Assert.True(vm.HasFirstStartSelection);
        Assert.Equal(UiTextCatalog.Format("Cycle_FirstStart_SaveFormat", DisplayFormat.ShortWeekdayDayMonthLong(date)),
            vm.FirstStartSaveText);
        Assert.Empty(rig.PhaseEdit.Saves);

        await vm.SaveFirstStartCommand.ExecuteAsync(null);

        var saved = Assert.Single(rig.PhaseEdit.Saves);
        Assert.Equal(date, saved.Date);
        Assert.Equal(CyclePhase.Menstrual, saved.Phase);
        Assert.Equal("Period started", saved.Note);
        Assert.False(vm.IsPastCyclesSheetVisible);
        Assert.False(vm.HasFirstStartSelection);
    }

    [Fact]
    public async Task A_failed_first_save_keeps_the_chosen_day_and_says_so()
    {
        var rig = await Rig.CreateAsync(Snapshot(active: false, history: []));
        using var vm = rig.Vm;
        vm.OpenPastCyclesCommand.Execute(null);
        vm.SelectCalendarDayCommand.Execute(Day(vm, new DateTime(2026, 12, 8)));
        rig.PhaseEdit.Result = CyclePhaseEditResult.Unavailable;

        await vm.SaveFirstStartCommand.ExecuteAsync(null);

        Assert.True(vm.IsPastCyclesSheetVisible);
        Assert.True(vm.HasFirstStartSelection);
        Assert.Equal(UiTextCatalog.Get("Cycle_FirstStart_SaveFailed"), vm.FirstStartStatusText);

        rig.PhaseEdit.Result = CyclePhaseEditResult.Saved;
        await vm.SaveFirstStartCommand.ExecuteAsync(null);
        Assert.False(vm.IsPastCyclesSheetVisible);
        Assert.Equal(string.Empty, vm.FirstStartStatusText);
    }

    [Fact]
    public async Task With_cycle_data_the_day_offers_the_period_start_above_the_phase_correction()
    {
        var rig = await Rig.CreateAsync();
        using var vm = rig.Vm;
        vm.OpenPastCyclesCommand.Execute(null);
        Assert.False(vm.IsFirstPeriodEntry);

        vm.SelectCalendarDayCommand.Execute(Day(vm, Today));
        Assert.True(vm.CanMarkPeriodStartOnSelectedDay);
        Assert.True(vm.ShowsPhaseCorrection);
        vm.SelectPeriodStartChoiceCommand.Execute(null);
        Assert.True(vm.IsPeriodStartChoiceSelected);
        Assert.True(vm.SaveDatePhaseCommand.CanExecute(null));
        Assert.False(vm.ShowsPhaseSave);

        await vm.SaveDatePhaseCommand.ExecuteAsync(null);
        var saved = Assert.Single(rig.PhaseEdit.Saves);
        Assert.Equal(Today, saved.Date);
        Assert.Equal(CyclePhase.Menstrual, saved.Phase);
        Assert.Equal("Period started", saved.Note);
        Assert.False(vm.IsDatePhaseModalVisible);
    }

    [Fact]
    public async Task A_day_without_an_estimate_offers_no_phase_list_and_a_started_day_offers_no_period_start()
    {
        var rig = await Rig.CreateAsync();
        using var vm = rig.Vm;
        vm.OpenPastCyclesCommand.Execute(null);

        vm.SelectCalendarDayCommand.Execute(Day(vm, CycleStart.AddDays(-2)));
        Assert.False(vm.ShowsPhaseCorrection);
        Assert.True(vm.CanMarkPeriodStartOnSelectedDay);
        Assert.False(vm.ShowsPhaseSave);
        vm.CloseDatePhaseModalCommand.Execute(null);

        vm.SelectCalendarDayCommand.Execute(Day(vm, CycleStart));
        Assert.False(vm.CanMarkPeriodStartOnSelectedDay);
        vm.CloseDatePhaseModalCommand.Execute(null);

        vm.SelectCalendarDayCommand.Execute(Day(vm, Today.AddDays(3)));
        Assert.False(vm.ShowsDayFooter);
    }

    [Fact]
    public async Task Only_a_stored_start_can_be_removed()
    {
        var rig = await Rig.CreateAsync();
        using var vm = rig.Vm;
        foreach (var day in new[] { CycleStart, CycleStart.AddDays(1), Today, Today.AddDays(1), CycleStart.AddDays(-1) })
        {
            vm.SelectCalendarDayCommand.Execute(Day(vm, day));
            Assert.Equal(day == CycleStart, vm.CanRemoveSelectedDayStart);
            vm.CloseDatePhaseModalCommand.Execute(null);
        }
    }

    [Fact]
    public async Task Removing_a_start_asks_first_then_reloads_and_confirms()
    {
        var rig = await Rig.CreateAsync();
        using var vm = rig.Vm;
        vm.OpenPastCyclesCommand.Execute(null);
        vm.SelectCalendarDayCommand.Execute(Day(vm, CycleStart));
        vm.RemovePeriodStartCommand.Execute(null);
        Assert.True(vm.IsAdvanceConfirmPopupVisible);
        Assert.Equal(UiTextCatalog.Get("Cycle_RemoveStart_Title"), vm.AdvanceConfirmTitle);
        Assert.Equal(UiTextCatalog.Get("Cycle_RemoveStart_Message"), vm.AdvanceConfirmMessage);
        Assert.Equal(UiTextCatalog.Get("Cycle_RemoveStart_Confirm"), vm.AdvanceConfirmAction);

        vm.CloseAdvanceConfirmCommand.Execute(null);
        Assert.Empty(rig.PhaseEdit.Removed);

        var loads = rig.Overview.Loads;
        rig.Overview.Snapshot = Snapshot(active: false, history: [],
            logs: [Log(CycleStart, FlowIntensityDto.Medium)], symptoms: [Symptom(CycleStart, SymptomTypeDto.Cramps)]);
        vm.RemovePeriodStartCommand.Execute(null);
        await vm.ConfirmAdvanceCommand.ExecuteAsync(null);

        Assert.Equal(CycleStart, Assert.Single(rig.PhaseEdit.Removed));
        Assert.Empty(rig.PhaseEdit.Saves);
        Assert.False(vm.IsDatePhaseModalVisible);
        Assert.Equal(UiTextCatalog.Get("Cycle_Saved"), vm.SaveConfirmationText);
        Assert.Equal(loads + 1, rig.Overview.Loads);
        // No cycle is left: her entries stay on their day and estimate no other.
        Assert.True(vm.IsFirstPeriodEntry);
        Assert.True(Day(vm, CycleStart).HasFlowLog);
        Assert.True(Day(vm, CycleStart).HasSymptomLog);
        Assert.All(vm.CalendarDays.Where(day => day.Date != CycleStart), day => Assert.True(day.IsNeutral));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_failed_removal_stays_in_the_day_with_its_reason(bool offline)
    {
        var rig = await Rig.CreateAsync();
        using var vm = rig.Vm;
        rig.PhaseEdit.Offline = offline;
        rig.PhaseEdit.Result = CyclePhaseEditResult.Unavailable;
        vm.SelectCalendarDayCommand.Execute(Day(vm, CycleStart));
        vm.RemovePeriodStartCommand.Execute(null);
        await vm.ConfirmAdvanceCommand.ExecuteAsync(null);

        Assert.True(vm.IsDatePhaseModalVisible);
        Assert.Equal("Cycle_PhaseEdit_UnavailableBody", vm.PhaseEditStatusText);
        Assert.False(vm.HasSaveConfirmation);
        Assert.False(vm.IsBusy);
    }

    [Fact]
    public async Task A_dismissed_removal_does_not_turn_a_later_start_into_a_removal()
    {
        var rig = await Rig.CreateAsync();
        using var vm = rig.Vm;
        vm.SelectCalendarDayCommand.Execute(Day(vm, CycleStart));
        vm.RemovePeriodStartCommand.Execute(null);
        vm.StartPeriodTodayCommand.Execute(null);
        await vm.ConfirmAdvanceCommand.ExecuteAsync(null);
        Assert.Empty(rig.PhaseEdit.Removed);
        Assert.Single(rig.PhaseEdit.Saves);
    }

    [Fact]
    public void The_day_editor_leaves_a_gap_under_the_divider_and_offers_the_removal()
    {
        var editor = ReadSource("Controls", "Cycle", "CycleDatePhaseModal.xaml");
        Assert.Contains("Padding=\"{DynamicResource PresentationModalBodyPadding}\"", editor, StringComparison.Ordinal);
        Assert.Contains("Command=\"{Binding RemovePeriodStartCommand}\"", editor, StringComparison.Ordinal);
        Assert.Contains("IsVisible=\"{Binding CanRemoveSelectedDayStart}\"", editor, StringComparison.Ordinal);
    }

    [Fact]
    public void The_day_editor_rule_runs_the_full_width_and_the_privacy_pill_sits_on_the_content_edge()
    {
        var editor = ReadSource("Controls", "Cycle", "CycleDatePhaseModal.xaml");
        Assert.Contains("<BoxView Grid.Row=\"1\" Style=\"{StaticResource ModalDivider}\" />", editor, StringComparison.Ordinal);
        Assert.DoesNotContain("Grid.ColumnSpan=\"2\"", editor, StringComparison.Ordinal);

        var page = ReadSource("Pages", "Cycle", "CyclePage.xaml");
        Assert.Contains("<HorizontalStackLayout Grid.Column=\"1\"", page, StringComparison.Ordinal);
        Assert.DoesNotContain("ColumnDefinitions=\"*, Auto, Auto\"", page, StringComparison.Ordinal);
    }

    [Fact]
    public void The_confirm_and_warning_sheets_leave_a_gap_under_the_divider_and_match_the_header_inset()
    {
        foreach (var name in new[] { "CycleAdvanceConfirmPopup.xaml", "CycleWarningPopup.xaml" })
            Assert.Contains("Padding=\"{DynamicResource PresentationModalBodyPadding}\"", ReadSource("Controls", "Cycle", name),
                StringComparison.Ordinal);
    }

    private static CycleDayItem Day(CycleViewModel vm, DateTime date) => vm.CalendarDays.Single(day => day.Date == date);

    private static CyclePhaseEntry Log(DateTime date, FlowIntensityDto? flow) =>
        new(1, 3, CyclePhase.Menstrual, flow, date, null, date);

    private static CycleSymptomEntry Symptom(DateTime date, SymptomTypeDto type) => new(1, 3, date, type, 2, null);

    private static CycleOverviewSnapshot Snapshot(
        CyclePhase phase = CyclePhase.Follicular,
        bool active = true,
        IReadOnlyList<CycleHistoryItem>? history = null,
        IReadOnlyList<CyclePhaseEntry>? logs = null,
        IReadOnlyList<CycleSymptomEntry>? symptoms = null) =>
        new(new CyclePredictionSummary(active, active ? CycleStart : null, active ? 8 : 0, 28,
                active ? phase : CyclePhase.Unknown, active ? CycleStart.AddDays(28) : null, 21, null, null, null,
                "personal"),
            logs ?? [], symptoms ?? [], history ?? [new CycleHistoryItem(3, CycleStart, null, 0)]);

    private static string ReadSource(params string[] relative)
    {
        var root = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(TestFile())!, "..", ".."));
        return File.ReadAllText(Path.Combine([root, "src", "MuscleCuties.UI", .. relative]));
    }

    private static string TestFile([CallerFilePath] string thisFile = "") => thisFile;

    private sealed record Rig(CycleViewModel Vm, Overview Overview, DailyLog DailyLog, PhaseEdit PhaseEdit)
    {
        public static async Task<Rig> CreateAsync(CycleOverviewSnapshot? snapshot = null)
        {
            var overview = new Overview { Snapshot = snapshot ?? Snapshot() };
            // The phase context reads through its own source, so the counts below are the calendar's alone.
            var contextSource = new Overview { Snapshot = overview.Snapshot };
            var context = new AdaptivePhaseContext(contextSource, contextSource,
                new PhaseVisibilityStore(new Storage()), () => Today);
            await context.RefreshAsync();
            var dailyLog = new DailyLog();
            var phaseEdit = new PhaseEdit();
            var vm = new CycleViewModel(overview, new CyclePhaseProjectionUseCase(), dailyLog, phaseEdit, new Refresh(),
                new Dashboard(), currentDateProvider: () => Today, adaptivePhaseContext: context);
            await vm.LoadDataCommand.ExecuteAsync(null);
            return new Rig(vm, overview, dailyLog, phaseEdit);
        }
    }

    private sealed class Overview : ICycleOverviewUseCase, ICurrentProfileUserIdProvider
    {
        public CycleOverviewSnapshot? Snapshot { get; set; }
        public TaskCompletionSource? Gate { get; set; }
        public bool Fail { get; set; }
        public int Loads => Ranges.Count;
        public List<(DateTime Start, DateTime End)> Ranges { get; } = [];
        public Task<int> GetCurrentUserIdAsync(CancellationToken cancellationToken = default) => Task.FromResult(7);

        public async Task<CycleOverviewSnapshot?> LoadAsync(DateTime rangeStart, DateTime rangeEnd,
            CancellationToken cancellationToken = default)
        {
            Ranges.Add((rangeStart, rangeEnd));
            if (Gate is not null) await Gate.Task;
            return Fail ? throw new HttpRequestException("offline") : Snapshot;
        }
    }

    private sealed class DailyLog : ICycleDailyLogUseCase
    {
        public Action<CycleDailyLogRequest>? OnSave { get; set; }
        public TaskCompletionSource<CycleDailyLogSnapshot?>? Pending { get; set; }

        public Task<CycleDailyLogSnapshot?> LoadAsync(DateTime date, CancellationToken cancellationToken = default) =>
            Pending?.Task ?? Task.FromResult<CycleDailyLogSnapshot?>(null);

        public Task<bool> SaveAsync(CycleDailyLogRequest request, CancellationToken cancellationToken = default)
        {
            OnSave?.Invoke(request);
            return Task.FromResult(true);
        }
    }

    private sealed class PhaseEdit : ICyclePhaseEditUseCase
    {
        public List<CyclePhaseEditRequest> Saves { get; } = [];
        public CyclePhaseEditResult Result { get; set; } = CyclePhaseEditResult.Saved;
        public List<DateTime> Removed { get; } = [];
        public bool Offline { get; set; }
        public Task<CyclePhaseEditResult> RemoveStartAsync(DateTime date, CancellationToken cancellationToken = default)
        {
            if (Offline) throw new HttpRequestException("offline");
            Removed.Add(date);
            return Task.FromResult(Result);
        }
        public Task<CyclePhaseEditResult> SaveAsync(CyclePhaseEditRequest request,
            CancellationToken cancellationToken = default)
        {
            Saves.Add(request);
            return Task.FromResult(Result);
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

    private sealed class Storage : IProtectedPhaseVisibilityStorage
    {
        private readonly Dictionary<string, string> _values = new();
        public Task<string?> GetAsync(string key, CancellationToken cancellationToken = default) =>
            Task.FromResult(_values.GetValueOrDefault(key));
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
}
