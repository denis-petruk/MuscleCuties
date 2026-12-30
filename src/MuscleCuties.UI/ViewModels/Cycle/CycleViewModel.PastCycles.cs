// The Past cycles sheet, the two corrections it offers, and what was logged on a day.
// Part of CycleViewModel; see its declaration for the full contract.

using MuscleCuties.UI.Models.UI.Cycle;
using MuscleCuties.UI.Services.Localization;
using MuscleCuties.UseCases.Features.Cycle.Contracts;
using MuscleCuties.UseCases.Features.Cycle.Overview;
using MuscleCuties.UseCases.Features.Cycle.PhaseEdit;
using CyclePhase = MuscleCuties.UseCases.Features.Cycle.Contracts.CyclePhaseDto;
using FlowIntensity = MuscleCuties.UseCases.Features.Cycle.Contracts.FlowIntensityDto;
using SymptomType = MuscleCuties.UseCases.Features.Cycle.Contracts.SymptomTypeDto;

namespace MuscleCuties.UI.ViewModels.Cycle;

/// <summary>Completed cycles, the "my period started" and "correct the phase" actions with their confirmation, and the
/// short feedback after a save.</summary>
public partial class CycleViewModel
{
    private const string PeriodStartedNote = "Period started";
    private const string PhaseCorrectionNote = "Manual phase advance";
    private static readonly TimeSpan SaveConfirmationDuration = TimeSpan.FromSeconds(4);

    [ObservableProperty] private ObservableCollection<CycleHistoryRowItem> _completedCycles = new();
    [ObservableProperty] private string _completedCyclesEmptyText = string.Empty;
    [ObservableProperty] private bool _canStartPeriodToday = true;
    [ObservableProperty] private string _advanceConfirmTitle = string.Empty;
    [ObservableProperty] private string _advanceConfirmMessage = string.Empty;
    [ObservableProperty] private string _advanceConfirmAction = string.Empty;
    [ObservableProperty] private string _loggedTodayText = string.Empty;
    [ObservableProperty] private string _selectedDayLoggedText = string.Empty;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsPhaseCorrection), nameof(ShowsDayFooter), nameof(ShowsPhaseSave))]
    private bool _canLogSelectedDay;
    [ObservableProperty] private string _saveConfirmationText = string.Empty;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasFirstStartSelection))] private string _firstStartSaveText = string.Empty;
    [ObservableProperty] private string _firstStartStatusText = string.Empty;
    [ObservableProperty] private DateTime? _firstStartDate;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsPhaseSave))]
    private bool _isPeriodStartChoiceSelected;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsDayFooter))]
    private bool _canMarkPeriodStartOnSelectedDay;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsPhaseCorrection), nameof(ShowsDayFooter), nameof(ShowsPhaseSave))]
    private bool _hasSelectedDayEstimate;
    [ObservableProperty] private bool _canRemoveSelectedDayStart;
    private CyclePhase? _phaseChangeTarget;
    private DateTime? _startRemovalDate;
    private bool _hasPeriodHistory;
    private int _saveConfirmationVersion;

    /// <summary>Asks whether the period started today.</summary>
    public RelayCommand StartPeriodTodayCommand { get; private set; } = null!;
    /// <summary>Opens the flow and symptom sheet for the day in the detail.</summary>
    public RelayCommand LogSelectedDayCommand { get; private set; } = null!;
    /// <summary>Saves the chosen day as the start of the first period, on a first entry.</summary>
    public AsyncRelayCommand SaveFirstStartCommand { get; private set; } = null!;
    /// <summary>Chooses "my period started this day" in the day detail, in place of a phase.</summary>
    public RelayCommand SelectPeriodStartChoiceCommand { get; private set; } = null!;

    /// <summary>Asks before taking back the period start recorded on the day in the detail.</summary>
    public RelayCommand RemovePeriodStartCommand { get; private set; } = null!;

    /// <summary>True when no period start is known yet. The sheet then asks only for the start of the last period.</summary>
    public bool IsFirstPeriodEntry => !HasActiveCycle && !_hasPeriodHistory;

    /// <summary>True when the day detail has a phase to correct: the day has an estimate and can be logged.</summary>
    public bool ShowsPhaseCorrection => CanLogSelectedDay && HasSelectedDayEstimate;

    /// <summary>True when the phase correction has a phase to save: an estimate, no period start choice, and no order warning.</summary>
    public bool ShowsPhaseSave => ShowsPhaseCorrection && !IsPeriodStartChoiceSelected && !HasPhaseJumpWarning;

    /// <summary>True when the day detail has something to save: a phase, or the period start choice.</summary>
    public bool ShowsDayFooter => CanLogSelectedDay && (HasSelectedDayEstimate || CanMarkPeriodStartOnSelectedDay);

    /// <summary>True while a first-entry day is chosen and can be saved.</summary>
    public bool HasFirstStartSelection => !string.IsNullOrEmpty(FirstStartSaveText);

    /// <summary>True when at least one cycle is completed.</summary>
    public bool HasCompletedCycles => CompletedCycles.Count > 0;

    /// <summary>True while the short save confirmation is on screen.</summary>
    public bool HasSaveConfirmation => !string.IsNullOrEmpty(SaveConfirmationText);

    /// <summary>What is logged for today, a prompt when nothing is, or a dash until the first answer.</summary>
    public string LoggedTodayRowText => !HasCycleContent
        ? BlankLine
        : LoggedTodayText.Length > 0
            ? LoggedTodayText
            : UiTextCatalog.Get("Cycle_Today_NothingLogged");

    /// <summary>True when today has a phase that can be moved on. After the last phase comes a period, which has its own
    /// action.</summary>
    public bool CanCorrectPhase =>
        HasActiveCycle && CycleOrbitBuilder.IsKnownPhase(CurrentPhase) && NextPhase() != CyclePhase.Menstrual;

    /// <summary>Names the phase shown today and the one the correction moves to.</summary>
    public string CorrectPhaseSupportText => CanCorrectPhase
        ? UiTextCatalog.Format("Cycle_Correct_PhaseSupportFormat", FormatPhaseName(CurrentPhase),
            FormatPhaseName(NextPhase()))
        : string.Empty;

    /// <summary>Wires the sheet's actions.</summary>
    private void InitializePastCyclesCommands()
    {
        CompletedCyclesEmptyText = UiTextCatalog.Get("Cycle_Past_EmptyNoHistory");
        StartPeriodTodayCommand = new RelayCommand(RequestPeriodStart, () => !IsBusy);
        LogSelectedDayCommand = new RelayCommand(LogSelectedDay);
        SaveFirstStartCommand = new AsyncRelayCommand(SaveFirstPeriodStartAsync, () => FirstStartDate is not null && !IsBusy);
        SelectPeriodStartChoiceCommand = new RelayCommand(SelectPeriodStartChoice);
        RemovePeriodStartCommand = new RelayCommand(RequestStartRemoval);
    }

    /// <summary>Opens the sheet on the month that holds today; nothing opens while the details are hidden.</summary>
    private void OpenPastCycles()
    {
        if (IsPhaseHidden)
            return;

        CalendarEditHintText = string.Empty;
        ReturnToToday();
        IsPastCyclesSheetVisible = true;
    }

    /// <summary>The phase that follows the one shown today.</summary>
    private CyclePhase NextPhase() => HasActiveCycle
        ? _phaseProjection.GetNextPhase(new NextCyclePhaseInputDto(CurrentPhase)).NextPhase
        : CyclePhase.Menstrual;

    /// <summary>Asks before recording today as the first day of a period.</summary>
    private void RequestPeriodStart()
    {
        if (IsBusy || IsPhaseHidden)
            return;

        _startRemovalDate = null;
        _phaseChangeTarget = CyclePhase.Menstrual;
        AdvanceConfirmTitle = UiTextCatalog.Get("Cycle_Advance_StartTitle");
        AdvanceConfirmMessage = UiTextCatalog.Get("Cycle_Advance_StartMessage");
        AdvanceConfirmAction = UiTextCatalog.Get("Cycle_Advance_StartAction");
        IsAdvanceConfirmPopupVisible = true;
    }

    /// <summary>Asks before moving today to the next phase, naming both phases.</summary>
    private void RequestAdvancePhase()
    {
        if (IsBusy || IsPhaseHidden)
            return;

        var next = NextPhase();
        if (next == CyclePhase.Menstrual)
        {
            RequestPeriodStart();
            return;
        }

        _startRemovalDate = null;
        _phaseChangeTarget = next;
        AdvanceConfirmTitle = UiTextCatalog.Format("Cycle_Advance_ConfirmTitleFormat", FormatPhaseName(next));
        AdvanceConfirmMessage = UiTextCatalog.Format("Cycle_Advance_ConfirmMessageFormat",
            FormatPhaseName(CurrentPhase), FormatPhaseName(next));
        AdvanceConfirmAction = UiTextCatalog.Get("Cycle_Advance_ConfirmAction");
        IsAdvanceConfirmPopupVisible = true;
    }

    /// <summary>Asks before the day in the detail stops being the first day of a cycle.</summary>
    private void RequestStartRemoval()
    {
        if (IsBusy || !CanRemoveSelectedDayStart || _selectedCalendarDay?.Date is not { } date)
            return;

        _startRemovalDate = date.Date;
        AdvanceConfirmTitle = UiTextCatalog.Get("Cycle_RemoveStart_Title");
        AdvanceConfirmMessage = UiTextCatalog.Get("Cycle_RemoveStart_Message");
        AdvanceConfirmAction = UiTextCatalog.Get("Cycle_RemoveStart_Confirm");
        IsAdvanceConfirmPopupVisible = true;
    }

    /// <summary>Removes the confirmed start and reloads. A failure stays in the day detail with its reason, so she can try
    /// again.</summary>
    private async Task RemoveStartAsync(DateTime date)
    {
        var accountRevision = Volatile.Read(ref _accountRevision);
        IsBusy = true;
        try
        {
            var result = await _phaseEdit.RemoveStartAsync(date);
            if (accountRevision != Volatile.Read(ref _accountRevision)) return;

            if (TryGetPhaseEditFailureCopy(result, out _, out var bodyKey))
            {
                PhaseEditStatusText = bodyKey;
                return;
            }

            CloseDatePhaseModal(restoreSelection: false);
            await RefreshAfterSaveAsync();
            if (accountRevision != Volatile.Read(ref _accountRevision)) return;
            ShowSaveConfirmation(UiTextCatalog.Get("Cycle_Saved"));
            DayAnswer = new CycleDayAnswer(date, isRemoved: true);
            // Whatever day the start was on, today's estimate counts from another day now.
            await NotifyCycleMutatedAsync(CurrentDate);
        }
        catch (Exception ex)
        {
            if (accountRevision != Volatile.Read(ref _accountRevision)) return;
            Trace.WriteLine($"[Cycle] Period start removal failed ({ex.GetType().Name}).");
            PhaseEditStatusText = PhaseEditUnavailableBodyKey;
        }
        finally
        {
            if (accountRevision == Volatile.Read(ref _accountRevision)) IsBusy = false;
        }
    }

    /// <summary>Goes from the day detail to that day's flow and symptoms.</summary>
    private void LogSelectedDay()
    {
        var day = _selectedCalendarDay;
        if (day?.Date is not { } date || date.Date > CurrentDate.Date)
            return;

        CloseDatePhaseModal(restoreSelection: false);
        OpenQuickLog(day);
    }

    /// <summary>Publishes the completed cycles, newest first, and what is logged for today.</summary>
    private void PublishPastCycles(CycleOverviewSnapshot overview)
    {
        CompletedCycles = new ObservableCollection<CycleHistoryRowItem>(CompletedHistory(overview.History)
            .OrderByDescending(item => item.StartDate)
            .Select(item => new CycleHistoryRowItem(
                UiTextCatalog.Format("Cycle_Past_StartedFormat", DisplayFormat.Date(item.StartDate)),
                UiTextCatalog.FormatPlural("Cycle_Past_Length", item.CycleLength))));
        CompletedCyclesEmptyText = UiTextCatalog.Get(overview.History.Count == 0
            ? "Cycle_Past_EmptyNoHistory"
            : "Cycle_Past_EmptyFirstCycle");
        CanStartPeriodToday = overview.History.All(item => item.StartDate.Date != CurrentDate.Date);
        LoggedTodayText = DescribeDay(overview, CurrentDate);
        _hasPeriodHistory = overview.History.Count > 0;
        NotifyPhaseCorrection();
    }

    /// <summary>Clears the sheet's content and any feedback still on screen.</summary>
    private void ClearPastCycles()
    {
        CompletedCycles = new();
        CompletedCyclesEmptyText = UiTextCatalog.Get("Cycle_Past_EmptyNoHistory");
        CanStartPeriodToday = true;
        LoggedTodayText = string.Empty;
        SelectedDayLoggedText = string.Empty;
        _hasPeriodHistory = false;
        ClearFirstStart();
        NotifyPhaseCorrection();
    }

    private void NotifyPhaseCorrection()
    {
        OnPropertyChanged(nameof(CanCorrectPhase));
        OnPropertyChanged(nameof(CorrectPhaseSupportText));
        OnPropertyChanged(nameof(IsFirstPeriodEntry));
    }

    /// <summary>Forgets a chosen first-entry day and any error about it.</summary>
    private void ClearFirstStart()
    {
        FirstStartDate = null;
        FirstStartSaveText = string.Empty;
        FirstStartStatusText = string.Empty;
        SaveFirstStartCommand?.NotifyCanExecuteChanged();
    }

    /// <summary>On a first entry a tapped day is the start to save: a past day or today only, nothing ahead.</summary>
    private void SelectFirstPeriodStartDay(DateTime date)
    {
        if (date.Date > CurrentDate)
            return;

        SelectedDate = date.Date;
        SyncCalendarSelection();
        FirstStartDate = date.Date;
        FirstStartStatusText = string.Empty;
        FirstStartSaveText = UiTextCatalog.Format("Cycle_FirstStart_SaveFormat",
            DisplayFormat.ShortWeekdayDayMonthLong(date.Date));
        SaveFirstStartCommand.NotifyCanExecuteChanged();
    }

    /// <summary>Records the chosen day as a period start. Success closes the sheet and reloads the cycle; a failure keeps
    /// the choice on screen with its reason.</summary>
    private async Task SaveFirstPeriodStartAsync()
    {
        if (FirstStartDate is not { } date || IsBusy)
            return;

        var accountRevision = Volatile.Read(ref _accountRevision);
        IsBusy = true;
        try
        {
            var result = await _phaseEdit.SaveAsync(new CyclePhaseEditRequest(date, CyclePhase.Menstrual,
                PeriodStartedNote, IsPeriodStart: true));
            if (accountRevision != Volatile.Read(ref _accountRevision)) return;

            if (result.Outcome != CyclePhaseEditOutcome.Saved)
            {
                FirstStartStatusText = UiTextCatalog.Get("Cycle_FirstStart_SaveFailed");
                return;
            }

            ClearFirstStart();
            IsPastCyclesSheetVisible = false;
            await RefreshAfterSaveAsync();
            if (accountRevision != Volatile.Read(ref _accountRevision)) return;
            ShowSaveConfirmation(UiTextCatalog.Get(IsPhaseHidden ? "Cycle_Saved" : "Cycle_Saved_EstimatesUpdated"));
            DayAnswer = new CycleDayAnswer(date);
            await NotifyCycleMutatedAsync(date);
        }
        catch (Exception ex)
        {
            if (accountRevision != Volatile.Read(ref _accountRevision)) return;
            Trace.WriteLine($"[Cycle] First period start failed ({ex.GetType().Name}).");
            FirstStartStatusText = UiTextCatalog.Get("Cycle_FirstStart_SaveFailed");
        }
        finally
        {
            if (accountRevision == Volatile.Read(ref _accountRevision)) IsBusy = false;
        }
    }

    /// <summary>Picks the period start for the day in the detail. It replaces the phase choice until a phase is picked.</summary>
    private void SelectPeriodStartChoice()
    {
        foreach (var phaseOption in PhaseEditOptions)
            phaseOption.IsSelected = false;

        IsPeriodStartChoiceSelected = true;
        _suggestedPhase = null;
        OnPropertyChanged(nameof(HasSuggestedPhase));
        HasPhaseJumpWarning = false;
        PhaseEditStatusText = string.Empty;
        SaveDatePhaseCommand.NotifyCanExecuteChanged();
    }

    /// <summary>True when the day is already a period start: logged as one, or the first day of a cycle.</summary>
    private static bool IsPeriodStartDay(CycleOverviewSnapshot overview, DateTime date)
    {
        var log = overview.PhaseLogs.Where(item => item.LoggedAt.Date == date.Date)
            .OrderBy(item => item.CreatedAt).LastOrDefault();
        return string.Equals(log?.Note, PeriodStartedNote, StringComparison.OrdinalIgnoreCase) ||
               overview.History.Any(item => item.StartDate.Date == date.Date);
    }

    /// <summary>Cycles with a known end. An open cycle is still running, whatever length it carries.</summary>
    private static IEnumerable<CycleHistoryItem> CompletedHistory(IEnumerable<CycleHistoryItem> history) =>
        history.Where(item => item is { CycleLength: > 0, EndDate: not null });

    /// <summary>The flow, period mark and symptoms logged on one day, as one short line; empty when nothing is.</summary>
    private static string DescribeDay(CycleOverviewSnapshot overview, DateTime date)
    {
        var log = overview.PhaseLogs.Where(item => item.LoggedAt.Date == date.Date)
            .OrderBy(item => item.CreatedAt).LastOrDefault();
        var symptoms = overview.Symptoms.Where(item => item.Date.Date == date.Date)
            .Select(item => item.SymptomType).Distinct().ToList();
        return DescribeEntries(log?.FlowIntensity, symptoms, IsPeriodStartDay(overview, date));
    }

    private static string DescribeEntries(FlowIntensity? flow, IEnumerable<SymptomType> symptoms, bool isPeriodStart)
    {
        var parts = new List<string>();
        if (isPeriodStart)
            parts.Add(UiTextCatalog.Get("Cycle_Today_PeriodStarted"));
        if (flow is { } level && level != FlowIntensity.None)
            parts.Add(UiTextCatalog.Format("Cycle_Bloom_LoggedFlowFormat", FlowName(level)));
        var names = string.Join(", ", symptoms.Select(SymptomName));
        if (names.Length > 0)
            parts.Add(names);
        return string.Join(" · ", parts);
    }

    /// <summary>The day the last confirmed save belongs to, so the calendar and the orbit can answer on it.</summary>
    [ObservableProperty] private CycleDayAnswer? _dayAnswer;

    /// <summary>Shows a short confirmation under the page for a few seconds; it covers no row.</summary>
    private void ShowSaveConfirmation(string text)
    {
        SaveConfirmationText = text;
        _ = ClearSaveConfirmationAsync(Interlocked.Increment(ref _saveConfirmationVersion));
    }

    private async Task ClearSaveConfirmationAsync(int version)
    {
        await Task.Delay(SaveConfirmationDuration);
        if (version == Volatile.Read(ref _saveConfirmationVersion))
            SaveConfirmationText = string.Empty;
    }

    /// <summary>Closes everything that shows or hints at the phase. The flow and symptom sheet stays, because what she
    /// logs is still listed while the details are hidden.</summary>
    private void CloseSensitiveSheets()
    {
        IsPastCyclesSheetVisible = false;
        IsDatePhaseModalVisible = false;
        IsAdvanceConfirmPopupVisible = false;
        IsCycleWarningPopupVisible = false;
        CalendarEditHintText = string.Empty;
        SaveConfirmationText = string.Empty;
    }

    partial void OnCompletedCyclesChanged(ObservableCollection<CycleHistoryRowItem> value)
    {
        OnPropertyChanged(nameof(HasCompletedCycles));
        OnPropertyChanged(nameof(ShowsPastCyclesRow));
    }

    partial void OnSaveConfirmationTextChanged(string value) => OnPropertyChanged(nameof(HasSaveConfirmation));

    partial void OnLoggedTodayTextChanged(string value) => OnPropertyChanged(nameof(LoggedTodayRowText));
}
