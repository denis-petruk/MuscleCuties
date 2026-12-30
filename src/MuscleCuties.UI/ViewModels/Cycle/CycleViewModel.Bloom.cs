// Flat Bloom B13 half of CycleViewModel: the phase orbit, the phase key, the account-scoped Hide state and the
// logged flow/symptom list that stays readable while phase details are hidden.

using MuscleCuties.UI.Models.UI.Cycle;
using MuscleCuties.UI.Services.Dashboard;
using MuscleCuties.UI.Services.Localization;
using MuscleCuties.UseCases.Features.Cycle.Contracts;
using MuscleCuties.UseCases.Features.Cycle.Overview;
using CyclePhase = MuscleCuties.UseCases.Features.Cycle.Contracts.CyclePhaseDto;
using FlowIntensity = MuscleCuties.UseCases.Features.Cycle.Contracts.FlowIntensityDto;
using SymptomType = MuscleCuties.UseCases.Features.Cycle.Contracts.SymptomTypeDto;

namespace MuscleCuties.UI.ViewModels.Cycle;

/// <summary>The bloom half of the cycle page: the orbit and phase key, the Hide presentation and its one reveal
/// action, the logged flow/symptom list, and the entry points to the phase detail and past cycles.</summary>
public partial class CycleViewModel
{
    // The page loads a year of entries; the hidden list shows the latest month's worth.
    private const int LoggedEntriesShown = 31;

    private bool _isRefreshingOwnPhase;
    [ObservableProperty] private bool _isPhaseHidden;
    [ObservableProperty] private bool _hasOrbitDay;
    [ObservableProperty] private ObservableCollection<CycleOrbitDay> _orbitDays = new();
    [ObservableProperty] private string _orbitPhaseLabel = string.Empty;
    [ObservableProperty] private string _orbitDayText = string.Empty;
    [ObservableProperty] private string _orbitCaptionText = string.Empty;
    [ObservableProperty] private string _orbitAccessibilityText = string.Empty;
    [ObservableProperty] private string _nextPeriodText = string.Empty;
    [ObservableProperty] private ObservableCollection<CyclePhaseKeyItem> _phaseKeyItems = new();
    [ObservableProperty] private string _pastCyclesSupportText = string.Empty;
    [ObservableProperty] private string _aboutPhaseSupportText = string.Empty;
    [ObservableProperty] private bool _isPastCyclesSheetVisible;
    [ObservableProperty] private ObservableCollection<CycleLoggedEntryItem> _loggedEntries = new();
    [ObservableProperty] private bool _hasLoggedEntries;

    private static readonly CyclePhaseKeyItem EmptyKeyItem = new();

    /// <summary>The four key cells, in cycle order, for the four-column B13 phase key.</summary>
    public CyclePhaseKeyItem KeyMenstrual => PhaseKeyAt(0);
    /// <summary>The follicular key cell.</summary>
    public CyclePhaseKeyItem KeyFollicular => PhaseKeyAt(1);
    /// <summary>The ovulatory key cell.</summary>
    public CyclePhaseKeyItem KeyOvulatory => PhaseKeyAt(2);
    /// <summary>The luteal key cell.</summary>
    public CyclePhaseKeyItem KeyLuteal => PhaseKeyAt(3);

    private CyclePhaseKeyItem PhaseKeyAt(int index) =>
        index < PhaseKeyItems.Count ? PhaseKeyItems[index] : EmptyKeyItem;

    private void NotifyKeyItemsChanged()
    {
        OnPropertyChanged(nameof(KeyMenstrual));
        OnPropertyChanged(nameof(KeyFollicular));
        OnPropertyChanged(nameof(KeyOvulatory));
        OnPropertyChanged(nameof(KeyLuteal));
    }

    /// <summary>True when cycle phase details are shown; false while Hide is on or the context is unresolved.</summary>
    public bool IsPhaseVisible => !IsPhaseHidden;

    /// <summary>True once the page knows that no cycle is logged: it shows one sentence and one action, no phase.</summary>
    public bool IsCycleEmpty => HasCycleContent && !HasOrbitDay && !IsPhaseHidden;

    /// <summary>True when the orbit has a day to show or still waits for it. Without an answer the page says that it could
    /// not load, and draws no empty circle.</summary>
    public bool ShowsOrbit => !IsCycleEmpty && (HasCycleContent || !IsLoadError);

    /// <summary>The next-period line; blank until the first answer, so it keeps its place.</summary>
    public string NextPeriodLine => HasCycleContent ? NextPeriodText : BlankLine;

    /// <summary>True when there are past cycles to open, or the page still waits for the first answer.</summary>
    public bool ShowsPastCyclesRow => !IsCycleEmpty || HasCompletedCycles;

    /// <summary>True when the About row has a phase to open or waits for the first answer.</summary>
    public bool ShowsAboutPhaseRow => HasKnownVisiblePhase || !HasCycleContent;

    /// <summary>The past-cycles summary; blank until the first answer.</summary>
    public string PastCyclesRowText => HasCycleContent ? PastCyclesSupportText : BlankLine;

    private bool _hasEndedLoad;

    /// <summary>True when the rows have a second line, or still wait for it. After a load without an answer they keep only
    /// their titles.</summary>
    public bool ShowsRowDetails => HasCycleContent || !_hasEndedLoad;

    private void NoteLoadEnded()
    {
        if (_hasEndedLoad) return;
        _hasEndedLoad = true;
        OnPropertyChanged(nameof(ShowsRowDetails));
    }

    /// <summary>A value that has not arrived yet: a no-break space holds the line's height and says nothing.</summary>
    private const string BlankLine = "\u00A0";

    partial void OnHasCycleContentChanged(bool value) => NotifyFirstOpenValues();
    partial void OnNextPeriodTextChanged(string value) => NotifyFirstOpenValues();
    partial void OnPastCyclesSupportTextChanged(string value) => NotifyFirstOpenValues();
    partial void OnHasOrbitDayChanged(bool value) => NotifyFirstOpenValues();

    private void NotifyFirstOpenValues()
    {
        OnPropertyChanged(nameof(IsCycleEmpty));
        OnPropertyChanged(nameof(ShowsOrbit));
        OnPropertyChanged(nameof(NextPeriodLine));
        OnPropertyChanged(nameof(ShowsPastCyclesRow));
        OnPropertyChanged(nameof(ShowsAboutPhaseRow));
        OnPropertyChanged(nameof(PastCyclesRowText));
        OnPropertyChanged(nameof(LoggedTodayRowText));
        OnPropertyChanged(nameof(ShowsRowDetails));
    }

    /// <summary>True only when Hide is off and today resolves to one of the four phases.</summary>
    public bool HasKnownVisiblePhase =>
        !IsPhaseHidden && CurrentPhase is CyclePhase.Menstrual or CyclePhase.Follicular
            or CyclePhase.Ovulatory or CyclePhase.Luteal;

    /// <summary>Turns Hide on for the signed-in account; the presentation clears before the write completes.</summary>
    public AsyncRelayCommand HideCycleDetailsCommand { get; private set; } = null!;
    /// <summary>The single reveal action: turns Hide off for the signed-in account and reloads the page.</summary>
    public AsyncRelayCommand RevealCycleDetailsCommand { get; private set; } = null!;
    /// <summary>Opens the B14 phase detail for the phase shown today.</summary>
    public AsyncRelayCommand OpenAboutPhaseCommand { get; private set; } = null!;
    /// <summary>Opens the past cycles and calendar sheet.</summary>
    public RelayCommand OpenPastCyclesCommand { get; private set; } = null!;
    /// <summary>Closes the past cycles and calendar sheet.</summary>
    public RelayCommand ClosePastCyclesCommand { get; private set; } = null!;

    /// <summary>Wires the bloom commands and takes the initial Hide state from the resolved context.</summary>
    private void InitializeBloomCommands()
    {
        IsPhaseHidden = _adaptivePhaseContext?.IsHidden ?? false;
        OrbitAccessibilityText = UiTextCatalog.Get("Cycle_Bloom_OrbitUnknownAccessibility");
        PhaseKeyItems = BuildPhaseKeyItems([], CyclePhase.Unknown);
        PastCyclesSupportText = UiTextCatalog.Get("Cycle_Bloom_NoPastCycles");
        AboutPhaseSupportText = UiTextCatalog.Get("Cycle_Bloom_AboutPhaseSupport");
        HideCycleDetailsCommand = new AsyncRelayCommand(HideCycleDetailsAsync);
        RevealCycleDetailsCommand = new AsyncRelayCommand(RevealCycleDetailsAsync);
        OpenAboutPhaseCommand = new AsyncRelayCommand(OpenAboutPhaseAsync);
        OpenPastCyclesCommand = new RelayCommand(OpenPastCycles);
        ClosePastCyclesCommand = new RelayCommand(() => IsPastCyclesSheetVisible = false);
    }

    private async Task HideCycleDetailsAsync()
    {
        if (_adaptivePhaseContext is null)
            return;

        await _adaptivePhaseContext.SetHiddenAsync(true);
    }

    private async Task RevealCycleDetailsAsync()
    {
        if (_adaptivePhaseContext is null)
            return;

        await _adaptivePhaseContext.SetHiddenAsync(false);
        if (!_adaptivePhaseContext.IsHidden)
            await LoadDataCommand.ExecuteAsync(null);
    }

    private async Task OpenAboutPhaseAsync()
    {
        if (!HasKnownVisiblePhase)
            return;

        await _openPhaseDetailsAsync(CurrentPhase);
    }

    /// <summary>Copies the context's Hide state into the page so the swap happens before the next frame.</summary>
    internal void SyncHiddenFromContext()
    {
        // After a save on this page the context starts over from "unresolved". She did not hide anything, so the page
        // and its open sheet stay; a real hide has its own outcome and is applied at once.
        if (_isRefreshingOwnPhase && _adaptivePhaseContext?.Outcome == AdaptivePhaseOutcome.Unresolved)
            return;

        var hidden = _adaptivePhaseContext?.IsHidden ?? false;
        if (IsPhaseHidden != hidden)
            IsPhaseHidden = hidden;
    }

    partial void OnIsPhaseHiddenChanged(bool value)
    {
        if (value)
            CloseSensitiveSheets();
        OnPropertyChanged(nameof(IsPhaseVisible));
        OnPropertyChanged(nameof(IsCycleEmpty));
        OnPropertyChanged(nameof(ShowsOrbit));
        OnPropertyChanged(nameof(ShowsPastCyclesRow));
        OnPropertyChanged(nameof(HasKnownVisiblePhase));
        OnPropertyChanged(nameof(ShowsAboutPhaseRow));
    }

    /// <summary>Clears the bloom content when a load ends without a snapshot.</summary>
    private void ClearBloomContent()
    {
        HasOrbitDay = false;
        OrbitDays = new();
        OrbitPhaseLabel = string.Empty;
        OrbitDayText = string.Empty;
        OrbitCaptionText = string.Empty;
        OrbitAccessibilityText = UiTextCatalog.Get("Cycle_Bloom_OrbitUnknownAccessibility");
        NextPeriodText = string.Empty;
        PhaseKeyItems = BuildPhaseKeyItems([], CyclePhase.Unknown);
        NotifyKeyItemsChanged();
        LoggedEntries = new();
        HasLoggedEntries = false;
        ClearPastCycles();
        PastCyclesSupportText = UiTextCatalog.Get("Cycle_Bloom_NoPastCycles");
    }

    /// <summary>Drops the previous account's cycle content and returns to the neutral, private first frame.</summary>
    private void ResetBloomForAccountChange()
    {
        IsPastCyclesSheetVisible = false;
        ClearBloomContent();
        IsPhaseHidden = true;
        OnPropertyChanged(nameof(IsPhaseVisible));
        OnPropertyChanged(nameof(HasKnownVisiblePhase));
        OnPropertyChanged(nameof(ShowsAboutPhaseRow));
    }

    /// <summary>Publishes the orbit, phase key, next-period line, past-cycle summary and the hidden-mode logged list
    /// from one snapshot. A missing or inactive cycle shows no day and no phase colour.</summary>
    private void PublishBloomContent(CycleOverviewSnapshot overview)
    {
        var today = CurrentDate;
        var prediction = overview.Prediction;
        var days = CycleOrbitBuilder.BuildDays(_phaseProjection, prediction, today);

        LoggedEntries = BuildLoggedEntries(overview, today);
        HasLoggedEntries = LoggedEntries.Count > 0;
        PastCyclesSupportText = BuildPastCyclesSupport(overview.History);
        PublishPastCycles(overview);

        if (days.Count == 0)
        {
            HasOrbitDay = false;
            OrbitDays = new();
            OrbitPhaseLabel = string.Empty;
            OrbitDayText = string.Empty;
            OrbitCaptionText = string.Empty;
            OrbitAccessibilityText = UiTextCatalog.Get("Cycle_Bloom_OrbitUnknownAccessibility");
            NextPeriodText = string.Empty;
            PhaseKeyItems = BuildPhaseKeyItems([], CyclePhase.Unknown);
            NotifyKeyItemsChanged();
            OnPropertyChanged(nameof(HasKnownVisiblePhase));
            OnPropertyChanged(nameof(ShowsAboutPhaseRow));
            return;
        }

        var currentDay = days.FirstOrDefault(day => day.IsCurrent)?.Day ?? 0;
        var projectedDayPhase = days.FirstOrDefault(day => day.IsCurrent)?.Phase ?? CyclePhase.Unknown;
        var currentPhase = CycleOrbitBuilder.IsKnownPhase(CurrentPhase) ? CurrentPhase : projectedDayPhase;
        if (!CycleOrbitBuilder.IsKnownPhase(currentPhase))
        {
            HasOrbitDay = false;
            OrbitDays = new();
            OrbitPhaseLabel = string.Empty;
            OrbitDayText = string.Empty;
            OrbitCaptionText = string.Empty;
            OrbitAccessibilityText = UiTextCatalog.Get("Cycle_Bloom_OrbitUnknownAccessibility");
            NextPeriodText = string.Empty;
            PhaseKeyItems = BuildPhaseKeyItems([], CyclePhase.Unknown);
            NotifyKeyItemsChanged();
            return;
        }
        var phaseName = FormatPhaseName(currentPhase);
        HasOrbitDay = true;
        OrbitDays = new ObservableCollection<CycleOrbitDay>(days);
        OrbitPhaseLabel = phaseName;
        OrbitDayText = UiTextCatalog.Format("Cycle_Bloom_OrbitDayFormat", currentDay);
        OrbitCaptionText = UiTextCatalog.Format("Cycle_Bloom_OrbitOfFormat", days.Count);
        OrbitAccessibilityText = UiTextCatalog.Format("Cycle_Bloom_OrbitAccessibilityFormat", currentDay, days.Count,
            phaseName);
        NextPeriodText = prediction.DaysUntilPeriod <= 0
            ? UiTextCatalog.Get("Cycle_Bloom_NextPeriodDueToday")
            : UiTextCatalog.Format("Cycle_Bloom_NextPeriodFormat", prediction.DaysUntilPeriod);
        PhaseKeyItems = BuildPhaseKeyItems(days, currentPhase);
        NotifyKeyItemsChanged();
        OnPropertyChanged(nameof(HasKnownVisiblePhase));
        OnPropertyChanged(nameof(ShowsAboutPhaseRow));
    }

    /// <summary>Four labelled key entries in cycle order. The current phase reads "Today"; other phases show the day
    /// window the orbit projects for them.</summary>
    private static ObservableCollection<CyclePhaseKeyItem> BuildPhaseKeyItems(
        List<CycleOrbitDay> days,
        CyclePhase currentPhase)
    {
        var items = new ObservableCollection<CyclePhaseKeyItem>();
        foreach (var phase in CycleOrbitBuilder.PhaseOrder)
        {
            var name = UiTextCatalog.Get($"Cycle_Bloom_Key{phase}");
            var phaseDays = days.Where(day => day.Phase == phase).Select(day => day.Day).ToList();
            string window;
            if (days.Count == 0)
                window = string.Empty;
            else if (phase == currentPhase)
                window = UiTextCatalog.Get("Cycle_Bloom_Today");
            else
                window = CycleOrbitBuilder.DescribeDays(phaseDays);

            var isCurrent = days.Count > 0 && phase == currentPhase;
            var accessibility = string.IsNullOrEmpty(window)
                ? name
                : UiTextCatalog.Format("Cycle_Bloom_KeyAccessibilityFormat", name, window);
            items.Add(new CyclePhaseKeyItem
            {
                Phase = phase,
                Name = name,
                Window = window,
                IsCurrent = isCurrent,
                IconSource = CyclePhaseAssets.GetIconSource(phase),
                AccessibilityText = accessibility
            });
        }

        return items;
    }

    /// <summary>Groups logged flow and symptoms by day, newest first. No phase, cycle day or prediction is included.</summary>
    private static ObservableCollection<CycleLoggedEntryItem> BuildLoggedEntries(CycleOverviewSnapshot overview,
        DateTime today)
    {
        var grouped = new SortedDictionary<DateTime, (List<string> Flows, List<string> Symptoms)>();
        foreach (var log in overview.PhaseLogs)
        {
            if (log.FlowIntensity is not { } flow || flow == FlowIntensity.None)
                continue;
            var date = log.LoggedAt.Date;
            if (!grouped.TryGetValue(date, out var parts))
            {
                parts = ([], []);
                grouped[date] = parts;
            }

            var flowName = FlowName(flow);
            if (!parts.Flows.Contains(flowName))
                parts.Flows.Add(flowName);
        }

        foreach (var symptom in overview.Symptoms)
        {
            var date = symptom.Date.Date;
            if (!grouped.TryGetValue(date, out var parts))
            {
                parts = ([], []);
                grouped[date] = parts;
            }

            var name = SymptomName(symptom.SymptomType);
            if (!parts.Symptoms.Contains(name))
                parts.Symptoms.Add(name);
        }

        var entries = new ObservableCollection<CycleLoggedEntryItem>();
        foreach (var (date, parts) in grouped.OrderByDescending(pair => pair.Key))
        {
            if (date > today.Date)
                continue;
            if (entries.Count == LoggedEntriesShown)
                break;
            var segments = new List<string>();
            if (parts.Flows.Count > 0)
            {
                segments.Add(UiTextCatalog.Format("Cycle_Bloom_LoggedFlowFormat",
                    string.Join(", ", parts.Flows)));
            }

            if (parts.Symptoms.Count > 0)
            {
                segments.Add(UiTextCatalog.Format("Cycle_Bloom_LoggedSymptomsFormat",
                    string.Join(", ", parts.Symptoms)));
            }

            if (segments.Count == 0)
                continue;
            entries.Add(new CycleLoggedEntryItem(date, DisplayFormat.DayMonthLongWithWeekday(date),
                string.Join(" · ", segments)));
        }

        return entries;
    }

    private static string BuildPastCyclesSupport(IReadOnlyList<CycleHistoryItem> history)
    {
        var completed = CompletedHistory(history).ToList();
        if (completed.Count == 0)
        {
            return history.Count == 0
                ? UiTextCatalog.Get("Cycle_Bloom_NoPastCycles")
                : UiTextCatalog.Get("Cycle_Bloom_NoCompletedCycles");
        }

        var average = (int)Math.Round(completed.Average(item => item.CycleLength));
        return UiTextCatalog.Format("Cycle_Bloom_PastCyclesFormat", average, completed.Count);
    }

    private static string FlowName(FlowIntensity flow) =>
        UiTextCatalog.Get(flow switch
        {
            FlowIntensity.Spotting => "Cycle_QuickLog_FlowSpotting",
            FlowIntensity.Light => "Cycle_QuickLog_FlowLight",
            FlowIntensity.Medium => "Cycle_QuickLog_FlowMedium",
            FlowIntensity.Heavy => "Cycle_QuickLog_FlowHeavy",
            _ => "Cycle_QuickLog_FlowNone"
        });

    private static string SymptomName(SymptomType symptom) =>
        UiTextCatalog.Get(symptom switch
        {
            SymptomType.Cramps => "Cycle_QuickLog_SymptomCramps",
            SymptomType.Fatigue => "Cycle_QuickLog_SymptomFatigue",
            SymptomType.Headache => "Cycle_QuickLog_SymptomHeadache",
            SymptomType.Bloating => "Cycle_QuickLog_SymptomBloating",
            SymptomType.BreastTenderness => "Cycle_QuickLog_SymptomTender",
            SymptomType.Acne => "Cycle_QuickLog_SymptomAcne",
            SymptomType.LowerBackPain => "Cycle_QuickLog_SymptomBackPain",
            SymptomType.Nausea => "Cycle_QuickLog_SymptomNausea",
            SymptomType.Cravings => "Cycle_QuickLog_SymptomCravings",
            SymptomType.MoodSwings => "Cycle_Bloom_SymptomMoodSwings",
            SymptomType.Spotting => "Cycle_Bloom_SymptomSpotting",
            _ => "Cycle_Bloom_SymptomOther"
        });
}
