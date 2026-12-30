using MuscleCuties.UI.Models.UI.Cycle;
using MuscleCuties.UI.Services.Localization;
using MuscleCuties.UseCases.Features.Caching;
using MuscleCuties.UseCases.Features.Cycle.Overview;
using CyclePhase = MuscleCuties.UseCases.Features.Cycle.Contracts.CyclePhaseDto;

namespace MuscleCuties.UI.ViewModels.Cycle;

/// <summary>The page about a cycle phase: what happens in it, and what that means for training, food and recovery.
/// The texts come from the catalog, so the page opens at once; only the estimated days need her cycle. The other
/// phases open in place.</summary>
public partial class CyclePhaseDetailViewModel : ObservableObject
{
    private readonly Func<Task> _navigateBackAsync;
    private readonly Func<Task>? _logHowIFeelAsync;
    private readonly ICycleOverviewUseCase? _overview;
    private readonly ICyclePhaseProjectionUseCase? _phaseProjection;
    private readonly Func<DateTime> _currentDateProvider;
    private readonly CachedScreen<CycleTabSnapshot>? _tabScreen;
    private List<CycleOrbitDay> _days = [];
    private CyclePhase _phaseNow = CyclePhase.Unknown;
    private CyclePhase _shownPhase = CyclePhase.Unknown;

    [ObservableProperty] private string _heading = string.Empty;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasWindow))]
    private string _windowText = string.Empty;
    [ObservableProperty] private string _iconSource = string.Empty;
    [ObservableProperty] private string _overviewText = string.Empty;
    [ObservableProperty] private string _trainingText = string.Empty;
    [ObservableProperty] private string _foodText = string.Empty;
    [ObservableProperty] private string _recoveryText = string.Empty;
    [ObservableProperty] private string _quickRuleText = string.Empty;

    /// <summary>Takes the way back, the way to start the quick log, and the reads that give the estimated days.</summary>
    public CyclePhaseDetailViewModel(
        Func<Task> navigateBackAsync,
        Func<Task>? logHowIFeelAsync = null,
        ICycleOverviewUseCase? overview = null,
        ICyclePhaseProjectionUseCase? phaseProjection = null,
        Func<DateTime>? currentDateProvider = null,
        CachedScreen<CycleTabSnapshot>? tabScreen = null)
    {
        _navigateBackAsync = navigateBackAsync;
        _logHowIFeelAsync = logHowIFeelAsync;
        _overview = overview;
        _phaseProjection = phaseProjection;
        _currentDateProvider = currentDateProvider ?? (() => DateTime.Today);
        _tabScreen = tabScreen;
        BackCommand = new AsyncRelayCommand(_navigateBackAsync);
        LogHowIFeelCommand = new AsyncRelayCommand(LogHowIFeelAsync);
        PhaseChoices = CycleOrbitBuilder.PhaseOrder.Select(phase => new CyclePhaseChoiceItem(phase,
            UiTextCatalog.Get($"Cycle_Bloom_Key{phase}"), CyclePhaseAssets.GetIconSource(phase), Show)).ToList();
        Show(CyclePhase.Menstrual);
    }

    /// <summary>Returns to the cycle page.</summary>
    public AsyncRelayCommand BackCommand { get; }
    /// <summary>Returns to the cycle page and opens the quick log for today.</summary>
    public AsyncRelayCommand LogHowIFeelCommand { get; }
    /// <summary>The four phases in cycle order; the one on screen is selected.</summary>
    public IReadOnlyList<CyclePhaseChoiceItem> PhaseChoices { get; }
    /// <summary>True when the estimated days of the shown phase are known.</summary>
    public bool HasWindow => WindowText.Length > 0;

    /// <summary>Shows one phase. An unknown phase leaves the page on the phase it already shows.</summary>
    public void Show(CyclePhase phase)
    {
        if (!CycleOrbitBuilder.IsKnownPhase(phase))
            return;

        _shownPhase = phase;
        foreach (var choice in PhaseChoices)
            choice.IsSelected = choice.Phase == phase;
        Heading = UiTextCatalog.Format("Cycle_Bloom_GuideHeadingFormat", UiTextCatalog.Get($"Cycle_Phase_{phase}_Name"));
        IconSource = CyclePhaseAssets.GetIconSource(phase);
        OverviewText = UiTextCatalog.Get($"Cycle_Phase_{phase}_Hormonal");
        TrainingText = UiTextCatalog.Get($"Cycle_Phase_{phase}_Training");
        FoodText = UiTextCatalog.Get($"Cycle_Phase_{phase}_Nutrition");
        RecoveryText = UiTextCatalog.Get($"Cycle_Phase_{phase}_Recovery");
        QuickRuleText = UiTextCatalog.Get($"Cycle_Phase_{phase}_QuickRule");
        ShowWindow();
    }

    /// <summary>Shows the phase and then its estimated days: from the Cycle tab's last copy at once, and from the
    /// overview when it answers. Unknown timing shows no days instead of inventing them.</summary>
    public async Task LoadAsync(CyclePhase phase)
    {
        Show(phase);
        var today = _currentDateProvider().Date;
        if (_tabScreen?.Current is { } tab && _tabScreen.Scope?.LocalDate == DateOnly.FromDateTime(today))
            ApplyTiming(tab.Overview, today);
        if (_overview is null)
            return;

        try
        {
            ApplyTiming(await _overview.LoadAsync(today, today), today);
        }
        catch (Exception ex)
        {
            // The days of the tab's last copy stay; without one the page simply names no days.
            Trace.WriteLine($"[Cycle] Phase detail load failed ({ex.GetType().Name}).");
        }
    }

    /// <summary>Leaves the page for the cycle tab's quick log without saving anything here.</summary>
    private Task LogHowIFeelAsync() => (_logHowIFeelAsync ?? _navigateBackAsync)();

    private void ApplyTiming(CycleOverviewSnapshot? snapshot, DateTime today)
    {
        _days = snapshot is null || _phaseProjection is null
            ? []
            : CycleOrbitBuilder.BuildDays(_phaseProjection, snapshot.Prediction, today);
        _phaseNow = _days.Count == 0
            ? CyclePhase.Unknown
            : CycleOrbitBuilder.IsKnownPhase(snapshot!.Prediction.CurrentPhase)
                ? snapshot.Prediction.CurrentPhase
                : _days.FirstOrDefault(day => day.IsCurrent)?.Phase ?? CyclePhase.Unknown;
        ShowWindow();
    }

    private void ShowWindow()
    {
        var window = CycleOrbitBuilder.DescribeDays(_days.Where(day => day.Phase == _shownPhase)
            .Select(day => day.Day).ToList());
        WindowText = window.Length > 0 && _shownPhase == _phaseNow
            ? UiTextCatalog.Format("Cycle_Phase_WindowNowFormat", window)
            : window;
    }
}
