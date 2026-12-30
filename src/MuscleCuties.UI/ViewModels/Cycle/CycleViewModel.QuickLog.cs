using MuscleCuties.Core.Domain.Cycle;
using MuscleCuties.UI.Models.UI.Cycle;
using MuscleCuties.UseCases.Features.Cycle;
using MuscleCuties.UseCases.Features.Cycle.DailyLog;
using MuscleCuties.UseCases.Features.Cycle.Overview;
using CyclePhase = MuscleCuties.UseCases.Features.Cycle.Contracts.CyclePhaseDto;
using FlowIntensity = MuscleCuties.UseCases.Features.Cycle.Contracts.FlowIntensityDto;
using SymptomType = MuscleCuties.UseCases.Features.Cycle.Contracts.SymptomTypeDto;

namespace MuscleCuties.UI.ViewModels.Cycle;

/// <summary>The quick log sheet: flow, symptoms and whether the period started or ended on the logged day.</summary>
public partial class CycleViewModel
{
    [ObservableProperty] private ObservableCollection<FlowOptionItem> _flowOptions = new();
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(ShowsPeriodStartRow))] private bool _isPeriodStarted;
    [ObservableProperty] private bool _isQuickLogLoading;
    /// <summary>True when the day's entry could not be read: the sheet offers Retry and saves nothing over it.</summary>
    [ObservableProperty] private bool _isQuickLogLoadError;
    [ObservableProperty] private bool _isQuickLogSheetVisible;
    [ObservableProperty] private string _quickLogDateText = string.Empty;
    private int _quickLogLoadVersion;
    // Clearing the last saved symptom is itself something to save.
    private bool _quickLogHadSymptoms;
    private bool _isQuickLogTouched;
    // A flow may preset the period start mark; taking that flow back takes the preset back with it.
    private bool _isPeriodStartFromFlow;
    // Her own choice about the mark, or a stored flow, is never overwritten by a preset.
    private bool _isPeriodStartChosen;
    // The stored entry the sheet was filled from; saving is offered once the sheet differs from it.
    private CycleDailyLogSnapshot? _quickLogStored;
    // The entry just saved, shown until the refreshed tab carries it.
    private CycleDailyLogSnapshot? _lastSavedLog;
    [ObservableProperty] private string _quickLogStatusText = string.Empty;

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(ShowsPeriodStartRow))] private FlowIntensity? _selectedFlowIntensity;
    [ObservableProperty] private ObservableCollection<SymptomOptionItem> _symptomOptions = new();
    // Saved symptoms outside the compact grid stay stored and are sent back on the next save.
    private readonly HashSet<SymptomType> _quickLogHiddenSymptoms = [];
    private static readonly SymptomType[] VisibleSymptomTypes =
    [
        SymptomType.Cramps, SymptomType.Fatigue, SymptomType.Headache, SymptomType.Bloating,
        SymptomType.BreastTenderness, SymptomType.Acne, SymptomType.LowerBackPain, SymptomType.Nausea,
        SymptomType.Cravings
    ];

    /// <summary>Opens the quick log sheet for today.</summary>
    public RelayCommand OpenQuickLogCommand { get; private set; } = null!;
    /// <summary>Closes the sheet without saving what was entered.</summary>
    public RelayCommand CloseQuickLogSheetCommand { get; private set; } = null!;
    /// <summary>Marks, or unmarks, that the period started on the logged day.</summary>
    public RelayCommand TogglePeriodStartedCommand { get; private set; } = null!;
    /// <summary>Chooses one flow level.</summary>
    public RelayCommand<FlowOptionItem> SelectFlowCommand { get; private set; } = null!;
    /// <summary>Adds or removes one symptom from the day's log.</summary>
    public RelayCommand<SymptomOptionItem> ToggleSymptomCommand { get; private set; } = null!;
    /// <summary>Reads the day's entry again after a failed read.</summary>
    public AsyncRelayCommand RetryQuickLogLoadCommand { get; private set; } = null!;
    /// <summary>Saves the sheet's entries for the selected day.</summary>
    public AsyncRelayCommand SaveQuickLogCommand { get; private set; } = null!;

    /// <summary>
    ///     A save needs something to save: a period mark, a flow, or a symptom. Without any of them the
    ///     button is disabled and states the prerequisite through its semantics hint (D32).
    /// </summary>
    public bool HasQuickLogInput =>
        IsPeriodStarted ||
        (SelectedFlowIntensity is FlowIntensity intensity && intensity != FlowIntensity.None) ||
        SymptomOptions.Any(symptom => symptom.IsSelected) ||
        _quickLogHiddenSymptoms.Count > 0 ||
        _quickLogHadSymptoms ||
        ClearsStoredFlow;

    /// <summary>True when she takes back a flow on a day that has no phase, which is itself something to save.</summary>
    private bool ClearsStoredFlow => !HasChosenFlow && !IsPeriodStarted &&
        _quickLogStored?.FlowIntensity is { } stored && stored != FlowIntensity.None &&
        (EstimateSelectedDay() is null || _calendarOverview!.PhaseLogs.Any(log =>
            log.LoggedAt.Date == SelectedDate.Date && log.Phase == CyclePhase.Unknown));

    /// <summary>True when the sheet asks whether the period started this day: a flow is chosen, or the mark is on, and
    /// the day is not already a stored start.</summary>
    public bool ShowsPeriodStartRow => _quickLogStored?.IsPeriodStarted != true && (HasChosenFlow || IsPeriodStarted);

    private bool HasChosenFlow => SelectedFlowIntensity is { } flow && flow != FlowIntensity.None;

    /// <summary>True when the sheet holds an entry that differs from the stored one.</summary>
    private bool HasUnsavedQuickLog => HasQuickLogInput && !SameEntry(_quickLogStored, new CycleDailyLogSnapshot(
        SelectedDate.Date, IsPeriodStarted, SelectedFlowIntensity,
        [.. SymptomOptions.Where(symptom => symptom.IsSelected).Select(symptom => symptom.Type), .. _quickLogHiddenSymptoms]));

    /// <summary>What the save still waits for; empty when there is something to save, the same fact its enabled state
    /// uses.</summary>
    public string SaveQuickLogHint => HasUnsavedQuickLog
        ? string.Empty
        : MuscleCuties.UI.Services.Localization.UiTextCatalog.Get("Cycle_QuickLog_SaveRequiresInputHint");

    /// <summary>Republishes what depends on the entered values after any of them changed.</summary>
    private void NotifyQuickLogInputChanged()
    {
        OnPropertyChanged(nameof(HasQuickLogInput));
        OnPropertyChanged(nameof(SaveQuickLogHint));
        OnPropertyChanged(nameof(ShowsPeriodStartRow));
        SaveQuickLogCommand?.NotifyCanExecuteChanged();
    }

    /// <summary>Wires the sheet's commands to their handlers.</summary>
    private void InitializeQuickLogCommands()
    {
        OpenQuickLogCommand = new RelayCommand(OpenTodayQuickLog);
        CloseQuickLogSheetCommand = new RelayCommand(CloseQuickLogSheet);
        TogglePeriodStartedCommand = new RelayCommand(TogglePeriodStarted);
        SelectFlowCommand = new RelayCommand<FlowOptionItem>(SelectFlow);
        ToggleSymptomCommand = new RelayCommand<SymptomOptionItem>(ToggleSymptom);
        SaveQuickLogCommand = new AsyncRelayCommand(
            SaveQuickLogCoreAsync,
            () => !IsQuickLogUnread && !IsBusy && HasUnsavedQuickLog);
        RetryQuickLogLoadCommand = new AsyncRelayCommand(RetryQuickLogLoadAsync);

        FlowOptions = BuildFlowOptions(null);
        SymptomOptions = BuildSymptomOptions(null);
    }

    /// <summary>Opens the sheet for today, whatever day was last selected. Used by "Log symptoms" links.</summary>
    public void OpenTodayQuickLog()
    {
        SelectedDate = CurrentDate;
        OpenQuickLog();
    }

    /// <summary>Opens the sheet for a day — today when none was given — and starts filling it from that day's stored entry.</summary>
    public void OpenQuickLog(CycleDayItem? day = null)
    {
        var targetDate = day?.Date ?? SelectedDate;
        SelectedDate = targetDate;
        QuickLogDateText = DisplayFormat.DayMonthLongWithWeekday(targetDate);
        QuickLogStatusText = string.Empty;

        // The tab already holds the day's entry, so the sheet opens filled and usable; the read below only confirms it.
        // An estimated menstrual phase is not evidence that a period started.
        var known = TryGetKnownLog(targetDate, out var saved);
        ApplySavedQuickLog(saved);
        _isQuickLogTouched = false;
        IsQuickLogSheetVisible = true;
        IsQuickLogLoading = !known;
        IsQuickLogLoadError = false;
        SaveQuickLogCommand.NotifyCanExecuteChanged();

        var loadVersion = Interlocked.Increment(ref _quickLogLoadVersion);
        _ = LoadExistingQuickLogForDateAsync(targetDate, loadVersion);
    }

    /// <summary>True until an unknown day's entry has been read; taps and the save wait for it.</summary>
    private bool IsQuickLogUnread => IsQuickLogLoading || IsQuickLogLoadError;

    private Task RetryQuickLogLoadAsync()
    {
        IsQuickLogLoading = true;
        IsQuickLogLoadError = false;
        return LoadExistingQuickLogForDateAsync(SelectedDate, Interlocked.Increment(ref _quickLogLoadVersion));
    }

    /// <summary>Fills the sheet from the day's existing entry, ignoring an answer that arrives after another day was opened</summary>
    /// so a fast tap cannot load one day's log into another.</summary>
    private async Task LoadExistingQuickLogForDateAsync(DateTime targetDate, int loadVersion)
    {
        try
        {
            var saved = await _dailyLog.LoadAsync(targetDate);

            if (loadVersion != Volatile.Read(ref _quickLogLoadVersion) ||
                !IsQuickLogSheetVisible || SelectedDate.Date != targetDate.Date)
                return;

            // Her own taps win over a late answer, and an unchanged entry is not drawn twice.
            if (_isQuickLogTouched || (!IsQuickLogLoading && SameEntry(saved, _quickLogStored)))
            {
                _quickLogStored = saved;
                NotifyQuickLogInputChanged();
                return;
            }

            ApplySavedQuickLog(saved);
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"[Cycle] Could not load symptoms for date ({ex.GetType().Name})");
            if (loadVersion == Volatile.Read(ref _quickLogLoadVersion) && IsQuickLogLoading)
                IsQuickLogLoadError = true;
        }
        finally
        {
            if (loadVersion == Volatile.Read(ref _quickLogLoadVersion))
            {
                IsQuickLogLoading = false;
                SaveQuickLogCommand.NotifyCanExecuteChanged();
            }
        }
    }

    /// <summary>Fills the sheet's fields from one stored entry, or clears them when the day has none.</summary>
    private void ApplySavedQuickLog(CycleDailyLogSnapshot? saved)
    {
        _quickLogStored = saved;
        _isPeriodStartFromFlow = false;
        _isPeriodStartChosen = saved?.FlowIntensity is { } storedFlow && storedFlow != FlowIntensity.None;
        IsPeriodStarted = saved?.IsPeriodStarted == true;
        SelectedFlowIntensity = saved?.FlowIntensity;
        _quickLogHadSymptoms = saved?.Symptoms is { Count: > 0 };

        _quickLogHiddenSymptoms.Clear();
        foreach (var symptom in saved?.Symptoms ?? [])
        {
            if (!VisibleSymptomTypes.Contains(symptom))
                _quickLogHiddenSymptoms.Add(symptom);
        }

        FlowOptions = BuildFlowOptions(SelectedFlowIntensity);
        SymptomOptions = BuildSymptomOptions(saved?.Symptoms);
        NotifyQuickLogInputChanged();
    }

    /// <summary>The day's entry from the last save or the loaded tab; false when the tab does not cover the day.</summary>
    private bool TryGetKnownLog(DateTime date, out CycleDailyLogSnapshot? saved)
    {
        saved = null;
        if (_lastSavedLog is { } last && last.Date.Date == date.Date)
        {
            saved = last;
            return true;
        }

        if (_calendarOverview is not { } overview || date.Date < _calendarStart || date.Date > CurrentDate.Date)
            return false;

        var log = overview.PhaseLogs.Where(item => item.LoggedAt.Date == date.Date)
            .OrderBy(item => item.CreatedAt).LastOrDefault();
        var symptoms = overview.Symptoms.Where(item => item.Date.Date == date.Date)
            .Select(item => item.SymptomType).Distinct().ToArray();
        var started = string.Equals(log?.Note, PeriodStartedNote, StringComparison.OrdinalIgnoreCase) ||
                      overview.History.Any(item => item.StartDate.Date == date.Date);
        if (log is not null || symptoms.Length > 0 || started)
            saved = new CycleDailyLogSnapshot(date.Date, started, log?.FlowIntensity, symptoms);
        return true;
    }

    /// <summary>True when two entries hold the same marks, flow and symptoms.</summary>
    private static bool SameEntry(CycleDailyLogSnapshot? left, CycleDailyLogSnapshot? right) =>
        (left?.IsPeriodStarted ?? false) == (right?.IsPeriodStarted ?? false) &&
        left?.FlowIntensity == right?.FlowIntensity &&
        new HashSet<SymptomType>(left?.Symptoms ?? []).SetEquals(right?.Symptoms ?? []);

    /// <summary>Closes the sheet and drops the draft, so reopening it starts from the stored values.</summary>
    private void CloseQuickLogSheet()
    {
        IsQuickLogSheetVisible = false;
        Interlocked.Increment(ref _quickLogLoadVersion);
        IsQuickLogLoading = false;
        IsQuickLogLoadError = false;
    }

    /// <summary>Flips the period-started flag for the logged day.</summary>
    private void TogglePeriodStarted()
    {
        if (IsQuickLogUnread) return;
        _isQuickLogTouched = true;
        _isPeriodStartChosen = true;
        _isPeriodStartFromFlow = false;
        IsPeriodStarted = !IsPeriodStarted;
        if (IsPeriodStarted)
        {
            QuickLogStatusText = string.Empty;
            if (SelectedFlowIntensity is null or FlowIntensity.None)
                SelectFlow(FlowOptions.FirstOrDefault(f => f.Intensity == FlowIntensity.Medium));
        }

        NotifyQuickLogInputChanged();
    }

    /// <summary>Selects one flow option, replacing any previous choice.</summary>
    private void SelectFlow(FlowOptionItem? option)
    {
        if (option is null || IsQuickLogUnread) return;
        _isQuickLogTouched = true;

        var wasSelected = FlowOptions.Any(flow => flow.Intensity == option.Intensity && flow.IsSelected);

        SelectedFlowIntensity = wasSelected ? null : option.Intensity;
        if (!HasChosenFlow)
        {
            if (_isPeriodStartFromFlow) IsPeriodStarted = false;
            _isPeriodStartFromFlow = false;
        }
        else if (!IsPeriodStarted && !_isPeriodStartChosen)
        {
            IsPeriodStarted = _isPeriodStartFromFlow = SuggestsPeriodStart(EstimateSelectedDay());
        }

        FlowOptions = BuildFlowOptions(SelectedFlowIntensity);
        NotifyQuickLogInputChanged();
    }

    /// <summary>Where the logged day falls in its recorded cycle, and the phase estimated for it.</summary>
    private sealed record LoggedDayEstimate(int CycleDay, int CycleLength, CyclePhase Phase, bool HasNextStart);

    /// <summary>The preset of the period start mark. A cycle with a recorded next start has no estimated period ahead.</summary>
    private static bool SuggestsPeriodStart(LoggedDayEstimate? day) =>
        day is not { HasNextStart: true } && CyclePeriodStartRule.SuggestsStart(day?.CycleDay, day?.CycleLength ?? 0);

    /// <summary>The selected day's estimate, or null when no recorded cycle covers it. Its phase is safe to save with a
    /// flow: bleeding on days 2 to 10 is the running period, and a menstrual estimate outside it (the calendar starts
    /// over once a period is late) would open a cycle, so the phase then comes from the real cycle day.</summary>
    private LoggedDayEstimate? EstimateSelectedDay()
    {
        if (_calendarOverview is not { } overview) return null;

        var date = SelectedDate.Date;
        var cycles = overview.History.OrderBy(item => item.StartDate).ToList();
        var cycle = cycles.LastOrDefault(item => item.StartDate.Date <= date &&
                                                 (item.EndDate is null || date < item.EndDate.Value.Date));
        var day = CreateCalendarDayItem(date, overview.Prediction,
            [.. overview.PhaseLogs.OrderBy(log => log.LoggedAt).ThenBy(log => log.CreatedAt)], cycles, null,
            CurrentDate, date, UseDarkTheme);
        if (cycle is null || day.IsNeutral) return null;

        var cycleDay = (date - cycle.StartDate.Date).Days + 1;
        var length = cycle.CycleLength > 0 ? cycle.CycleLength : overview.Prediction.PredictedCycleLength;
        var phase = day.Phase;
        if (CyclePeriodStartRule.ContinuesCycle(DateOnly.FromDateTime(cycle.StartDate),
                cycle.EndDate is { } end ? DateOnly.FromDateTime(end) : null,
                DateOnly.FromDateTime(date), isExplicitStart: false))
            phase = CyclePhase.Menstrual;
        else if (phase == CyclePhase.Menstrual)
            phase = _phaseProjection.Project(new CyclePhaseProjectionInputDto(date, CurrentDate, length,
                CycleDayOverride: Math.Min(cycleDay, length))).Phase;

        return phase == CyclePhase.Unknown
            ? null
            : new LoggedDayEstimate(cycleDay, length, phase, cycle.EndDate is not null);
    }

    /// <summary>Adds or removes a symptom, keeping the list free of duplicates.</summary>
    private void ToggleSymptom(SymptomOptionItem? symptom)
    {
        if (symptom is null || IsQuickLogUnread) return;
        _isQuickLogTouched = true;
        var selected = SymptomOptions
            .Where(option => option.IsSelected)
            .Select(option => option.Type)
            .ToHashSet();
        selected.UnionWith(_quickLogHiddenSymptoms);

        if (!selected.Add(symptom.Type))
            selected.Remove(symptom.Type);

        SymptomOptions = BuildSymptomOptions(selected.ToList());
        NotifyQuickLogInputChanged();
    }

    /// <summary>The single save path for the sheet: writes once, reloads the calendar afterwards and reports a refusal</summary>
    /// without closing on a write that did not happen.</summary>
    private async Task SaveQuickLogCoreAsync()
    {
        if (IsBusy || IsQuickLogUnread) return;
        var accountRevision = Volatile.Read(ref _accountRevision);

        if (!HasQuickLogInput)
        {
            QuickLogStatusText = MuscleCuties.UI.Services.Localization.UiTextCatalog.Get("Cycle_QuickLog_ChooseEntry");
            return;
        }

        // A flow without the start mark takes the day's own phase; without an estimate it is saved with none.
        var flowPhase = HasChosenFlow && !IsPeriodStarted ? EstimateSelectedDay()?.Phase : null;
        var clearsFlow = ClearsStoredFlow;
        // A stored flow she did not change needs no new write.
        var keepsStoredFlow = HasChosenFlow && !IsPeriodStarted && flowPhase is null &&
                              _quickLogStored?.FlowIntensity == SelectedFlowIntensity;

        var (stored, lastSaved, loggedToday) = (_quickLogStored, _lastSavedLog, LoggedTodayText);
        CycleDailyLogSnapshot? entry = null;
        var isSaved = false;

        // Takes the unsaved entry off the page and gives her what she entered back, with the reason.
        void ReopenQuickLog(string reason)
        {
            if (entry is null) return;
            _lastSavedLog = lastSaved;
            LoggedTodayText = loggedToday;
            Interlocked.Increment(ref _quickLogLoadVersion);
            SelectedDate = entry.Date;
            QuickLogDateText = DisplayFormat.DayMonthLongWithWeekday(entry.Date);
            ApplySavedQuickLog(entry);
            _quickLogStored = stored;
            _quickLogHadSymptoms = stored?.Symptoms is { Count: > 0 };
            _isQuickLogTouched = _isPeriodStartChosen = true;
            IsQuickLogLoading = IsQuickLogLoadError = false;
            QuickLogStatusText = reason;
            IsQuickLogSheetVisible = true;
            NotifyQuickLogInputChanged();
        }

        IsBusy = true;
        try
        {
            var selectedSymptoms = SymptomOptions
                .Where(s => s.IsSelected)
                .Select(s => s.Type)
                .Concat(_quickLogHiddenSymptoms)
                .Distinct()
                .ToList();

            var flow = FlowOptions.FirstOrDefault(f => f.IsSelected)?.Intensity ?? SelectedFlowIntensity;

            // The sheet closes at once and the entry shows on the page; a save that fails brings the sheet back with it.
            entry = new CycleDailyLogSnapshot(SelectedDate.Date, IsPeriodStarted, clearsFlow ? null : flow,
                selectedSymptoms);
            _lastSavedLog = entry;
            if (entry.Date == CurrentDate.Date) LoggedTodayText = DescribeEntries(entry.FlowIntensity, entry.Symptoms, entry.IsPeriodStarted);
            CloseQuickLogSheet();

            var savedDate = entry.Date;
            var saved = await _dailyLog.SaveAsync(new CycleDailyLogRequest(
                    savedDate, entry.IsPeriodStarted,
                    // With no flow and no start there is nothing to write about the flow, unless she took one back.
                    clearsFlow ? FlowIntensity.None :
                    keepsStoredFlow || (!HasChosenFlow && !entry.IsPeriodStarted) ? null : flow,
                    selectedSymptoms, flowPhase));
            if (accountRevision != Volatile.Read(ref _accountRevision)) return;
            if (!saved)
            {
                ReopenQuickLog(MuscleCuties.UI.Services.Localization.UiTextCatalog.Get("Cycle_QuickLog_AccountUnavailable"));
                return;
            }

            isSaved = true;
            ConfirmQuickLogSaved(entry);
            DayAnswer = new CycleDayAnswer(savedDate);
            await RefreshAfterSaveAsync();
            if (accountRevision != Volatile.Read(ref _accountRevision)) return;
            await NotifyCycleMutatedAsync(savedDate);
        }
        catch (CyclePhaseOrderIssue ex)
        {
            if (accountRevision != Volatile.Read(ref _accountRevision)) return;
            ReopenQuickLog(MuscleCuties.UI.Services.Localization.UiTextCatalog.Format(
                "Cycle_QuickLog_PhaseOrderFormat",
                FormatPhaseName(ex.SuggestedPhase)));
        }
        catch (Exception ex)
        {
            if (accountRevision != Volatile.Read(ref _accountRevision)) return;
            Trace.WriteLine($"[Cycle] Quick log save failed ({ex.GetType().Name}).");
            // After the write only the refresh can fail, and the entry is stored.
            if (!isSaved) ReopenQuickLog(MuscleCuties.UI.Services.Localization.UiTextCatalog.Get("Cycle_QuickLog_SaveFailed"));
        }
        finally
        {
            if (accountRevision == Volatile.Read(ref _accountRevision)) IsBusy = false;
        }
    }

    /// <summary>Says what was saved and shows it on the page at once, before the tab is read again.</summary>
    private void ConfirmQuickLogSaved(CycleDailyLogSnapshot saved)
    {
        var entry = DescribeEntries(saved.FlowIntensity, saved.Symptoms, saved.IsPeriodStarted);
        var isToday = saved.Date.Date == CurrentDate.Date;
        if (isToday)
            LoggedTodayText = entry;

        // Today's row on the page already spells the entry out; another day has no row, so the note names it.
        if (isToday)
        {
            ShowSaveConfirmation(MuscleCuties.UI.Services.Localization.UiTextCatalog.Get("Cycle_Saved"));
            return;
        }

        var day = MuscleCuties.UI.Services.Localization.UiTextCatalog.Format("Cycle_Saved_ForDayFormat",
            DisplayFormat.DayMonth(saved.Date));
        ShowSaveConfirmation(entry.Length == 0 || IsPhaseHidden ? day : $"{day}: {entry}");
    }

    /// <summary>Refreshes the quick log state when loading changes.</summary>
    partial void OnIsQuickLogLoadingChanged(bool value)
    {
        SaveQuickLogCommand?.NotifyCanExecuteChanged();
    }

    /// <summary>The B27 flow choices with the stored one marked, so the sheet opens on what was logged.</summary>
    private static ObservableCollection<FlowOptionItem> BuildFlowOptions(FlowIntensity? selected)
    {
        return new ObservableCollection<FlowOptionItem>
        {
            FlowOption(FlowIntensity.None, "Cycle_QuickLog_FlowNone", selected == FlowIntensity.None),
            FlowOption(FlowIntensity.Light, "Cycle_QuickLog_FlowLight", selected == FlowIntensity.Light),
            FlowOption(FlowIntensity.Medium, "Cycle_QuickLog_FlowMedium", selected == FlowIntensity.Medium),
            FlowOption(FlowIntensity.Heavy, "Cycle_QuickLog_FlowHeavy", selected == FlowIntensity.Heavy)
        };
    }

    /// <summary>The B27 compact-grid symptom options with the given ones selected.</summary>
    private static ObservableCollection<SymptomOptionItem> BuildSymptomOptions(
        IReadOnlyList<SymptomType>? selectedSymptoms)
    {
        var set = selectedSymptoms is not null
            ? new HashSet<SymptomType>(selectedSymptoms)
            : new HashSet<SymptomType>();

        return new ObservableCollection<SymptomOptionItem>
        {
            SymptomOption(SymptomType.Cramps, "Cycle_QuickLog_SymptomCramps", set.Contains(SymptomType.Cramps)),
            SymptomOption(SymptomType.Fatigue, "Cycle_QuickLog_SymptomFatigue", set.Contains(SymptomType.Fatigue)),
            SymptomOption(SymptomType.Headache, "Cycle_QuickLog_SymptomHeadache", set.Contains(SymptomType.Headache)),
            SymptomOption(SymptomType.Bloating, "Cycle_QuickLog_SymptomBloating", set.Contains(SymptomType.Bloating)),
            SymptomOption(SymptomType.BreastTenderness, "Cycle_QuickLog_SymptomTender", set.Contains(SymptomType.BreastTenderness)),
            SymptomOption(SymptomType.Acne, "Cycle_QuickLog_SymptomAcne", set.Contains(SymptomType.Acne)),
            SymptomOption(SymptomType.LowerBackPain, "Cycle_QuickLog_SymptomBackPain", set.Contains(SymptomType.LowerBackPain)),
            SymptomOption(SymptomType.Nausea, "Cycle_QuickLog_SymptomNausea", set.Contains(SymptomType.Nausea)),
            SymptomOption(SymptomType.Cravings, "Cycle_QuickLog_SymptomCravings", set.Contains(SymptomType.Cravings))
        };
    }

    /// <summary>Builds one flow chip with its name key and localized VoiceOver description.</summary>
    private static FlowOptionItem FlowOption(FlowIntensity intensity, string nameKey, bool isSelected) => new()
    {
        Intensity = intensity,
        Name = nameKey,
        AccessibilityText = QuickLogAccessibilityText("Cycle_QuickLog_FlowIntensityFormat", nameKey),
        IsSelected = isSelected
    };

    /// <summary>Builds one symptom chip with its name key and localized VoiceOver description.</summary>
    private static SymptomOptionItem SymptomOption(SymptomType type, string nameKey, bool isSelected) => new()
    {
        Type = type,
        Name = nameKey,
        AccessibilityText = QuickLogAccessibilityText("Cycle_QuickLog_SymptomFormat", nameKey),
        IsSelected = isSelected
    };

    /// <summary>Localized VoiceOver text for a quick-log chip, translating the chip's own name inside the format.</summary>
    private static string QuickLogAccessibilityText(string formatKey, string nameKey) =>
        MuscleCuties.UI.Services.Localization.UiTextCatalog.Format(formatKey,
            MuscleCuties.UI.Services.Localization.UiTextCatalog.Get(nameKey));
}
