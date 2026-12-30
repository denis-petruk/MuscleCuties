using System.Text.Json;
using MuscleCuties.UseCases.Features.Caching;
using MuscleCuties.UI.Services.Units;
using System.Diagnostics.CodeAnalysis;
using Microsoft.Maui.Graphics;
using MuscleCuties.Infrastructure.Cloud;
using MuscleCuties.UI.Models.UI.Cycle;
using MuscleCuties.UI.Models.UI.Dashboard;
using MuscleCuties.UI.Models.UI.Workout;
using MuscleCuties.UI.Services.Dashboard;
using MuscleCuties.UI.ViewModels.Nutrition;
using MuscleCuties.UI.Services.Formatting;
using MuscleCuties.UI.Services.Workout;
using MuscleCuties.UI.ViewModels.Workout;
using MuscleCuties.UseCases.Features.Cycle.Overview;
using MuscleCuties.UseCases.Features.Dashboard.CheckIn.Contracts;
using MuscleCuties.UseCases.Features.Dashboard.Overview.Contracts;
using MuscleCuties.UseCases.Features.Nutrition.DailyLog;
using MuscleCuties.UseCases.Features.Profile.PersonalInfo.Contracts;
using MuscleCuties.UseCases.Features.Profile.UnitsDisplay;
using MuscleCuties.UseCases.Features.Profile.UnitsDisplay.Contracts;
using MuscleCuties.UseCases.Features.Workout.Injury;
using MuscleCuties.UseCases.Features.Workout.Overview;
using MuscleCuties.UseCases.Features.Workout.Overview.Contracts;
using MuscleCuties.UseCases.Features.Workout.Planning.Contracts;
using CyclePhase = MuscleCuties.UseCases.Features.Cycle.Contracts.CyclePhaseDto;
using IHealthSyncService = MuscleCuties.Core.Services.Health.IHealthSyncService;
using IPageLoadAware = MuscleCuties.UI.ViewModels.Common.IPageLoadAware;

namespace MuscleCuties.UI.ViewModels.Dashboard;

[SuppressMessage("ReSharper", "UnusedAutoPropertyAccessor.Global",
    Justification = "Bound in XAML / view model contract.")]
/// <summary>The dashboard: today's readiness, the workout and cycle summaries, and the two sheets it hosts — the daily</summary>
/// check-in and the injury log.</summary>
public partial class DashboardViewModel : ObservableObject, IPageLoadAware, IDisposable
{
    private readonly IDailyCheckInUseCase _dailyCheckIn;
    private readonly IWorkoutInjuryUseCase _injuries;
    private readonly AppPageLoadGate _loadGate = new(AppPageLoadGate.PageFreshnessWindow);
    private readonly CachedScreen<DashboardSnapshot>? _snapshot;
    private bool _isOfflineNoteVisible;
    private readonly Func<Task> _openCycleAsync;
    private readonly Func<Task> _openNutritionAsync;
    private readonly Func<Task>? _openPhotoVaultAsync;
    private readonly Func<Task> _openWorkoutAsync;
    private readonly Func<int, Task> _openWorkoutSessionAsync;
    private readonly Func<Task>? _openWorkoutHistoryAsync;
    private readonly Func<Task>? _openQuickAddMealAsync;
    private readonly Func<Task>? _openTrainingSetupAsync;
    private readonly Func<Task>? _signInAgainAsync;

    private readonly IDashboardOverviewUseCase _overview;
    private readonly ICyclePhaseProjectionUseCase _cyclePhaseProjection;
    private readonly IProfileUnitsUseCase _profileUnits;
    private readonly IHealthSyncService? _healthSync;
    private readonly ICurrentProfileUserIdProvider? _userIdProvider;
    private readonly INutritionChangeNotifier? _changeNotifier;
    private readonly IRollingPlanGateway? _rollingGateway;
    private readonly Func<CancellationToken, Task<WorkoutOverviewResponse?>>? _readSavedWeekAsync;
    private readonly WorkoutSessionCopies? _sessionCopies;
    private readonly Func<CancellationToken, Task<Guid?>>? _rollingAccountIdProvider;
    private readonly Func<RollingPlanGatewayContext>? _rollingContextProvider;
    private readonly ReadyWorkoutStateTracker? _readyWorkoutTracker;
    private readonly WorkoutStartIntent _startIntent;
    private readonly bool _ownsReadyWorkoutTracker;
    private int? _rollingPlanVersion;
    private string? _rollingEvidenceFingerprint;
    [ObservableProperty] private ReadyWorkoutState _readyWorkout = ReadyWorkoutState.Preparing();
    [ObservableProperty] private string _rollingOutcome = string.Empty;
    [ObservableProperty] private string _rollingNextAction = string.Empty;
    [ObservableProperty] private string _rollingStatusText = string.Empty;
    [ObservableProperty] private Guid? _rollingPlanId;
    [ObservableProperty] private Guid? _rollingPendingWriteId;

    // F06: the dashboard renders weights and distances in the saved measurement system.
    private bool _useMetricWeight = true;
    private bool _useMetricDistance = true;
    private readonly DailyCheckInPresentationSettings _readinessPresentationSettings;
    [ObservableProperty] private float _consumedCalories;
    [ObservableProperty] private float _consumedCarbs;
    [ObservableProperty] private float _consumedFats;
    [ObservableProperty] private float _consumedProtein;
    [ObservableProperty] private int _currentCycleDay;

    [ObservableProperty] private CyclePhase _currentPhase = CyclePhase.Unknown;
    [ObservableProperty] private int _cycleCount;
    [ObservableProperty] private string _cycleInsightText = string.Empty;
    [ObservableProperty] private int _daysUntilPeriod;
    [ObservableProperty] private string _displayName = string.Empty;
    [ObservableProperty] private bool _hasActiveCycle;
    [ObservableProperty] private bool _hasActiveInjuries;
    [ObservableProperty] private bool _hasMultipleActivities;
    [ObservableProperty] private bool _hasReadinessTrend;
    [ObservableProperty] private bool _hasTodayPhoto;
    [ObservableProperty] private bool _hasWeightTrend;
    [ObservableProperty] private string _hydrationConsumed = "2.5 L";
    [ObservableProperty] private string _hydrationGoal = "target";

    private DailyCheckInViewModel? _checkInVm;
    private InjuryLogViewModel? _injuryLogVm;
    // The tag the activity colours were resolved from, kept so a theme change can repaint them
    // without another load.
    private string _workoutActivityTag = "REST";
    private int _accountRevision;
    private readonly AdaptivePhaseContext? _phaseContext;
    private bool _disposed;
    private CyclePhase _summaryPhase = CyclePhase.Unknown;
    private bool _summaryHasActiveCycle;
    private int _summaryCurrentCycleDay;
    private int _summaryPredictedCycleLength = 28;
    private int _summaryDaysUntilPeriod;
    private int _summaryCycleCount;
    private string _summaryCycleInsightText = string.Empty;
    private bool _summaryUsePhaseCardColor;

    // Suppresses per-field partial On*Changed notifications during a bulk load so that
    // computed properties are only invalidated once at the end via the Notify* helpers.
    private bool _isBulkLoading;
    private MuscleCuties.UI.Services.Api.ApiFailureNotice? _lastFailure;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasRefreshError), nameof(IsInitialLoadPending), nameof(IsPageLoading))]
    private bool _hasDashboardContent;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsPageLoading))]
    private bool _isBusy;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAnyModalVisible))]
    private bool _isCheckInModalVisible;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAnyModalVisible))]
    private bool _isInjuryModalVisible;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAnyModalVisible))]
    private bool _isRestDayModalVisible;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasRefreshError), nameof(IsInitialLoadPending))]
    private bool _isLoadError;
    [ObservableProperty] private bool _isRefreshing;
    [ObservableProperty] private bool _isWorkoutRefreshPending;
    [ObservableProperty] private bool _isRestDay = true;
    [ObservableProperty] private bool _needsDailyCheckIn;
    [ObservableProperty] private int _nutritionStreakDays;
    [ObservableProperty] private Color _phaseCardBackgroundColor = AppThemeResources.GetColor("AccentSurface", default);
    [ObservableProperty] private Color _phaseCardDividerColor = AppThemeResources.GetColor("InputStroke", default);
    [ObservableProperty] private Color _phaseCardTextColor = AppThemeResources.GetColor("DashboardPhaseCardTextLight", default);
    [ObservableProperty]
    private string _photoButtonText =
        MuscleCuties.UI.Services.Localization.UiTextCatalog.Get("Dashboard_Photo_CheckInAction");
    [ObservableProperty]
    private string _photoCheckInText =
        MuscleCuties.UI.Services.Localization.UiTextCatalog.Get("Dashboard_Photo_AddToday");
    private bool _isCycleLengthEstimated;
    [ObservableProperty] private int _predictedCycleLength = 28;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ReadinessProgress), nameof(CompositeScore))]
    private int _readinessScore;
    [ObservableProperty]
    private string _readinessTrendSummary =
        MuscleCuties.UI.Services.Localization.UiTextCatalog.Get("Dashboard_Readiness_TrendEmpty");
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTodayReadinessGuidance))]
    private bool _hasTodayReadinessScore;
    [ObservableProperty] private bool _hasTodayReadinessRecord;
    [ObservableProperty] private bool _todayReadinessReviewPending;
    [ObservableProperty] private bool _todayReadinessIncomplete;
    [ObservableProperty] private string _todayReadinessScoreText = string.Empty;
    [ObservableProperty] private string _todayReadinessBandText = string.Empty;
    [ObservableProperty] private string _todayReadinessGuidanceText = string.Empty;
    [ObservableProperty] private string _todayReadinessSleepQualityText = "—";
    [ObservableProperty] private string _todayReadinessEnergyText = "—";
    [ObservableProperty] private string _todayReadinessFatigueText = "—";
    [ObservableProperty] private string _todayReadinessStressText = "—";
    [ObservableProperty] private string _recoveryLabel = string.Empty;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RecoveryProgress), nameof(CompositeScore))]
    private int _recoveryScore;
    [ObservableProperty]
    private string _sessionProgressText =
        MuscleCuties.UI.Services.Localization.UiTextCatalog.Get("Workout_Overview_Status_Upcoming");
    [ObservableProperty] private string _sleepGoal = "8h";
    [ObservableProperty] private float _targetCalories;
    [ObservableProperty] private float _targetCarbs;
    [ObservableProperty] private float _targetFats;
    [ObservableProperty] private float _targetProtein;
    private int _todaysWorkoutDayId;
    [ObservableProperty] private IReadOnlyList<DashboardTrendPoint> _trendPoints = [];
    [ObservableProperty] private bool _useDarkTheme;
    [ObservableProperty] private bool _usePhaseCardColor;
    [ObservableProperty]
    private string _weightTrendSummary =
        MuscleCuties.UI.Services.Localization.UiTextCatalog.Get("Dashboard_Weight_TrendEmpty");

    [ObservableProperty]
    private Color _workoutActivityBackground =
        WorkoutPresentationPalette.Background("REST");

    [ObservableProperty] private ObservableCollection<WorkoutActivitySection> _workoutActivitySections = [];

    [ObservableProperty]
    private Color _workoutActivityTextColor =
        WorkoutPresentationPalette.Text("REST");

    [ObservableProperty]
    private string _workoutDurationText =
        MuscleCuties.UI.Services.Localization.UiTextCatalog.Get("Dashboard_Workout_RestDay");
    [ObservableProperty] private string _workoutExercisesCount = "0";
    [ObservableProperty] private string _workoutIntensity = "Low";
    [ObservableProperty] private int _workoutStreakDays;
    [ObservableProperty]
    private string _workoutSubtitle =
        MuscleCuties.UI.Services.Localization.UiTextCatalog.Get("Dashboard_Workout_RecoverySubtitle");
    [ObservableProperty]
    private string _workoutTitle =
        MuscleCuties.UI.Services.Localization.UiTextCatalog.Get("Workout_Page_PlaceholderTitle");

    /// <summary>Takes the use cases and the callbacks the dashboard reports to.</summary>
    public DashboardViewModel(
        IDashboardOverviewUseCase overview,
        IWorkoutInjuryUseCase injuries,
        IDailyCheckInUseCase dailyCheckIn,
        ICyclePhaseProjectionUseCase cyclePhaseProjection,
        IProfileUnitsUseCase profileUnits,
        Func<Task> openCycleAsync,
        Func<Task> openWorkoutAsync,
        Func<int, Task> openWorkoutSessionAsync,
        Func<Task> openNutritionAsync,
        Action invalidateDashboard,
        INutritionChangeNotifier? changeNotifier = null,
        Func<Task>? openPhotoVaultAsync = null,
        IHealthSyncService? healthSync = null,
        ICurrentProfileUserIdProvider? userIdProvider = null,
        IProfilePersonalInfoUseCase? personalInfo = null,
        AdaptivePhaseContext? phaseContext = null,
        IRollingPlanGateway? rollingGateway = null,
        Func<CancellationToken, Task<Guid?>>? rollingAccountIdProvider = null,
        Func<RollingPlanGatewayContext>? rollingContextProvider = null,
        ReadyWorkoutStateTracker? readyWorkoutTracker = null,
        WorkoutStartIntent? startIntent = null,
        Func<Task>? openWorkoutHistoryAsync = null,
        Func<Task>? openQuickAddMealAsync = null,
        Func<Task>? openTrainingSetupAsync = null,
        Func<Task>? signInAgainAsync = null,
        ILocalCacheService? snapshotCache = null,
        TimeProvider? timeProvider = null,
        FirstEntryOffer? firstEntryOffer = null,
        Func<CancellationToken, Task<WorkoutOverviewResponse?>>? readSavedWeekAsync = null,
        WorkoutSessionCopies? sessionCopies = null,
        NutritionViewModel? nutrition = null)
    {
        _readSavedWeekAsync = readSavedWeekAsync;
        AttachNextMeal(nutrition);
        _sessionCopies = sessionCopies;
        if (sessionCopies is not null) sessionCopies.ActiveChanged += NotifyTodayPresentation;
        _firstEntryOffer = firstEntryOffer;
        _snapshot = snapshotCache is null
            ? null
            : new CachedScreen<DashboardSnapshot>(snapshotCache, timeProvider ?? TimeProvider.System, "dashboard",
                schemaVersion: 1, dateBound: true, cultureBound: true, comparer: new DashboardSnapshotComparer());
        _openTrainingSetupAsync = openTrainingSetupAsync;
        _signInAgainAsync = signInAgainAsync;
        _startIntent = startIntent ?? new WorkoutStartIntent();
        _openWorkoutHistoryAsync = openWorkoutHistoryAsync;
        _openQuickAddMealAsync = openQuickAddMealAsync;
        _rollingGateway = rollingGateway;
        _rollingAccountIdProvider = rollingAccountIdProvider;
        _rollingContextProvider = rollingContextProvider;
        _readyWorkoutTracker = readyWorkoutTracker ??
            (rollingGateway is not null && rollingAccountIdProvider is not null
                ? new ReadyWorkoutStateTracker(rollingGateway, rollingAccountIdProvider, rollingContextProvider)
                : null);
        _ownsReadyWorkoutTracker = readyWorkoutTracker is null && _readyWorkoutTracker is not null;
        _personalInfo = personalInfo;
        _phaseContext = phaseContext;
        if (_phaseContext is not null)
            _phaseContext.Changed += OnAdaptivePhaseChanged;
        _overview = overview;
        _cyclePhaseProjection = cyclePhaseProjection;
        _profileUnits = profileUnits;
        _readinessPresentationSettings = dailyCheckIn.PresentationSettings;
        _dailyCheckIn = dailyCheckIn;
        _injuries = injuries;
        _openCycleAsync = openCycleAsync;
        _openWorkoutAsync = openWorkoutAsync;
        _openWorkoutSessionAsync = openWorkoutSessionAsync;
        _openNutritionAsync = openNutritionAsync;
        _openPhotoVaultAsync = openPhotoVaultAsync;
        _healthSync = healthSync;
        _userIdProvider = userIdProvider;
        _changeNotifier = changeNotifier;
        if (_changeNotifier is not null)
            _changeNotifier.NutritionChanged += OnNutritionChanged;
        LoadDataCommand = new AsyncRelayCommand(() => _loadGate.RunAsync(LoadDataCoreAsync, this));
        RefreshCommand = new AsyncRelayCommand(RefreshAsync);
        OpenCycleCommand = new AsyncRelayCommand(_openCycleAsync);
        OpenWorkoutCommand = new AsyncRelayCommand(_openWorkoutAsync);
        StartWorkoutCommand = new AsyncRelayCommand(StartWorkoutAsync);
        ReadyPrimaryCommand = new AsyncRelayCommand(ExecuteReadyPrimaryAsync);
        PreviewWorkoutCommand = new AsyncRelayCommand(PreviewWorkoutAsync);
        OpenNutritionCommand = new AsyncRelayCommand(_openNutritionAsync);
        OpenQuickAddMealCommand = new AsyncRelayCommand(OpenQuickAddMealAsync);
        OpenPhotoVaultCommand = new AsyncRelayCommand(OpenPhotoVaultAsync);
        OpenWorkoutHistoryCommand = new AsyncRelayCommand(OpenWorkoutHistoryAsync);
        RetryTodayCommand = new AsyncRelayCommand(RetryTodayAsync);
    }

    /// <summary>Opens the photo vault.</summary>
    public AsyncRelayCommand OpenPhotoVaultCommand { get; }

    /// <summary>True when any dashboard modal is open.</summary>
    public bool IsAnyModalVisible => IsInjuryModalVisible || IsCheckInModalVisible || IsRestDayModalVisible;

    /// <summary>True when readiness guidance is shown today.</summary>
    public bool HasTodayReadinessGuidance => HasTodayReadinessScore &&
                                             _readinessPresentationSettings.AreReadinessSuggestionsEnabled;

    /// <summary>The check-in sheet's model, built on first use so the dashboard does not construct a form nobody opened.</summary>
    public DailyCheckInViewModel CheckInVm => _checkInVm ??= new DailyCheckInViewModel(
        _dailyCheckIn, CloseCheckInAfterCompletionAsync, _healthSync, _userIdProvider);

    /// <summary>The injury sheet's model, likewise built on first use; its back action is deliberately empty because the sheet</summary>
    /// closes itself.</summary>
    public InjuryLogViewModel InjuryLogVm
    {
        get
        {
            var revision = _accountRevision;
            return _injuryLogVm ??= new InjuryLogViewModel(_injuries, () => Task.CompletedTask,
                () => revision == _accountRevision ? RefreshAfterInjuryChangeAsync() : Task.CompletedTask);
        }
    }

    /// <summary>True when the account preference, unresolved identity or a storage error keeps phase styling private.</summary>
    public bool IsPhasePrivate => _phaseContext?.IsHidden ?? false;

    /// <summary>True when Today may show the phase card, cycle count and phase wording.</summary>
    public bool IsPhasePresentationVisible => !IsPhasePrivate;

    /// <summary>Keep the setup prompt out of the page header when the user chose to hide cycle details.</summary>
    public string DashboardSubtitle => IsPhasePrivate ? string.Empty : DashboardPhaseHeaderText;

    /// <summary>The phase card's heading, which says the phase is missing instead of leaving the row blank when there is</summary>
    /// none or when the phase is private.</summary>
    public string DashboardPhaseHeaderText => !HasKnownPhase
        ? MuscleCuties.UI.Services.Localization.UiTextCatalog.Get("Dashboard_Phase_MissingHeader")
        : MuscleCuties.UI.Services.Localization.UiTextCatalog.Format(
            "Dashboard_Phase_HeaderFormat", LocalizedCurrentPhaseName);

    /// <summary>Typical hormone patterns for the phase, worded as typical and replaced by a prompt to log a cycle when there</summary>
    /// is none: it is education, not a measurement of her hormones.</summary>
    public string HormonalSummary => IsPhasePrivate
        ? string.Empty
        : !HasActiveCycle
            ? "Log your cycle to see typical hormone patterns for each phase."
            : CurrentPhase switch
            {
                CyclePhase.Menstrual => "Estrogen and progesterone are typically low. Your own symptoms matter most.",
                CyclePhase.Follicular => "Estrogen typically rises during this phase; energy can vary day to day.",
                CyclePhase.Ovulatory => "Estrogen typically peaks around ovulation; timing varies by person.",
                CyclePhase.Luteal => "Progesterone typically rises, then falls before a period. Rest needs can vary.",
                _ => "Hormone patterns vary; a phase estimate cannot measure your hormone levels."
            };

    /// <summary>Which day of the cycle this is when it can be counted, otherwise the phase's name.</summary>
    public string PhaseStatusText => !HasKnownPhase
        ? MuscleCuties.UI.Services.Localization.UiTextCatalog.Get("Dashboard_Phase_MissingStatus")
        : CurrentCycleDay > 0
            ? MuscleCuties.UI.Services.Localization.UiTextCatalog.Format(
                _isCycleLengthEstimated
                    ? "Dashboard_Phase_StatusDayEstimateFormat"
                    : "Dashboard_Phase_StatusDayFormat",
                LocalizedCurrentPhaseName,
                CurrentCycleDay.ToString(CultureInfo.CurrentCulture),
                PredictedCycleLength.ToString(CultureInfo.CurrentCulture))
            : MuscleCuties.UI.Services.Localization.UiTextCatalog.Format(
                "Dashboard_Phase_StatusSelectedFormat", LocalizedCurrentPhaseName);

    /// <summary>The label above the workout figure names the unit the plan's summary line is counted in, because that</summary>
    /// wording comes from the plan itself.</summary>
    public string WorkoutCountLabel => IsRestDay
        ? MuscleCuties.UI.Services.Localization.UiTextCatalog.Get("Dashboard_Workout_CountActivity")
        : WorkoutExercisesCount.Contains("sets", StringComparison.OrdinalIgnoreCase)
            ? MuscleCuties.UI.Services.Localization.UiTextCatalog.Get("Dashboard_Workout_CountSets")
            : MuscleCuties.UI.Services.Localization.UiTextCatalog.Get("Dashboard_Workout_CountExercises");

    /// <summary>The workout figure: the recovery wording on a rest day, otherwise the leading number of the plan's summary</summary>
    /// line.</summary>
    public string WorkoutCountValue => IsRestDay
        ? MuscleCuties.UI.Services.Localization.UiTextCatalog.Get("Dashboard_Workout_CountRecovery")
        : int.TryParse(WorkoutExercisesCount.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault(),
            out var count)
            ? count.ToString(CultureInfo.CurrentCulture)
            : WorkoutExercisesCount;

    public string Greetings
    {
        get
        {
            var hour = DateTime.Now.Hour;
            var greeting = hour switch
            {
                < 12 => "Good morning",
                < 18 => "Good afternoon",
                _ => "Good evening"
            };

            return string.IsNullOrWhiteSpace(DisplayName)
                ? greeting
                : $"{greeting}, {DisplayName}";
        }
    }

    /// <summary>The phase card's title for the phase she is in.</summary>
    public string PhaseCardTitle => MuscleCuties.UI.Services.Localization.UiTextCatalog.Get(HasKnownPhase
        ? CurrentPhase switch
        {
            CyclePhase.Menstrual => "Dashboard_Phase_TitleRecovery",
            CyclePhase.Follicular => "Dashboard_Phase_TitleBuild",
            CyclePhase.Ovulatory => "Dashboard_Phase_TitlePower",
            CyclePhase.Luteal => "Dashboard_Phase_TitleSteady",
            _ => "Dashboard_Phase_TitleCycle"
        }
        : "Dashboard_Phase_TitleCycle");

    /// <summary>The short advice for the phase, preferring this cycle's own insight and falling back to the generic text.</summary>
    public string PhaseShortAdvice => !HasKnownPhase
        ? string.Empty
        : CurrentPhase switch
        {
            CyclePhase.Menstrual => FirstPresent(HasActiveCycle ? CycleInsightText : string.Empty,
                MuscleCuties.UI.Services.Localization.UiTextCatalog.Get("Dashboard_Phase_AdviceMenstrual")),
            CyclePhase.Follicular => FirstPresent(HasActiveCycle ? CycleInsightText : string.Empty,
                MuscleCuties.UI.Services.Localization.UiTextCatalog.Get("Dashboard_Phase_AdviceFollicular")),
            CyclePhase.Ovulatory => FirstPresent(HasActiveCycle ? CycleInsightText : string.Empty,
                MuscleCuties.UI.Services.Localization.UiTextCatalog.Get("Dashboard_Phase_AdviceOvulatory")),
            CyclePhase.Luteal => FirstPresent(HasActiveCycle ? CycleInsightText : string.Empty,
                MuscleCuties.UI.Services.Localization.UiTextCatalog.Get("Dashboard_Phase_AdviceLuteal")),
            _ => string.Empty
        };

    /// <summary>The phase's localized name.</summary>
    private string LocalizedCurrentPhaseName => HasKnownPhase
        ? MuscleCuties.UI.Services.Localization.UiTextCatalog.Get($"Dashboard_Phase_{CurrentPhase}")
        : string.Empty;

    /// <summary>The icon for the current phase.</summary>
    public string PhaseIconSource => CyclePhaseAssets.GetIconSource(HasKnownPhase ? CurrentPhase : CyclePhase.Unknown);
    /// <summary>True when the current phase is known and may be shown.</summary>
    public bool HasKnownPhase => !IsPhasePrivate && CurrentPhase != CyclePhase.Unknown;

    /// <summary>Which column of the phase strip stands for the phase she is in.</summary>
    public int CurrentPhaseColumn => !HasKnownPhase ? 0 : CurrentPhase switch
    {
        CyclePhase.Menstrual => 0,
        CyclePhase.Follicular => 1,
        CyclePhase.Ovulatory => 2,
        CyclePhase.Luteal => 3,
        _ => 0
    };

    /// <summary>Days left in the current phase, or a placeholder while the cycle day is not known.</summary>
    public string PhaseTimeLeftValue => !HasKnownPhase || CurrentCycleDay <= 0
        ? "--"
        : $"{CalculateDaysLeftInCurrentPhase()}d";
    /// <summary>Ovulation is framed as peak time rather than a phase boundary, so its label differs from the other</summary>
    /// phases.</summary>
    public string PhaseTimeLeftLabel => HasKnownPhase && CurrentPhase is CyclePhase.Ovulatory ? "Peak left" : "Phase left";
    /// <summary>Days until the next period, or the prompt to log period dates when there is no cycle to predict from.</summary>
    public string NextPeriodValue => !HasKnownPhase || (!HasActiveCycle && CurrentCycleDay <= 0)
        ? "--"
        : DaysUntilPeriod <= 0 ? "Today" : $"{DaysUntilPeriod}d";

    /// <summary>The phase's training-load note.</summary>
    public string LoadAdjustmentText => !HasKnownPhase ? "0%" : CurrentPhase switch
    {
        CyclePhase.Menstrual => "-10%",
        CyclePhase.Follicular => "+3%",
        CyclePhase.Ovulatory => "+5%",
        CyclePhase.Luteal => "-5%",
        _ => "0%"
    };

    /// <summary>The workout badge names the session's state, so the card is not read as untouched once it has been started or</summary>
    /// finished.</summary>
    public string WorkoutBadgeText => IsTodaysWorkoutCompleted
        ? "Workout completed"
        : IsWorkoutInProgress
            ? "Today · In Progress"
            : string.Equals(SessionProgressText, "Scheduled for today", StringComparison.OrdinalIgnoreCase)
                ? "Scheduled for today"
                : $"Today · {SessionProgressText}";

    // The store reports "Completed (<volume> kg volume)" for a finished session, so match the prefix.
    /// <summary>True once today's session is logged, which decides both the badge and what the action offers.</summary>
    public bool IsTodaysWorkoutCompleted =>
        SessionProgressText.StartsWith("Completed", StringComparison.OrdinalIgnoreCase);

    // The store reports "Active Session" for a session that has started but not finished.
    /// <summary>True when a session has been started but not yet finished.</summary>
    public bool IsWorkoutInProgress =>
        string.Equals(SessionProgressText, "Active Session", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(SessionProgressText, "In Progress", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(WorkoutSubtitle, "In Progress", StringComparison.OrdinalIgnoreCase);

    // Suppress redundant status-only subtitles already announced by WorkoutBadgeText ("Today · In Progress" / "Workout completed").
    /// <summary>The workout subtitle appears only when there is a session to describe.</summary>
    public bool ShowWorkoutSubtitle =>
        !string.IsNullOrWhiteSpace(WorkoutSubtitle) &&
        !(IsWorkoutInProgress && string.Equals(WorkoutSubtitle.Trim(), "In Progress", StringComparison.OrdinalIgnoreCase)) &&
        !(IsTodaysWorkoutCompleted && string.Equals(WorkoutSubtitle.Trim(), "Completed Today", StringComparison.OrdinalIgnoreCase)) &&
        // The ready status line already gives this reason; the card states it once.
        !(HasReadyWorkout && string.Equals(WorkoutSubtitle, ReadyWorkout.StatusText, StringComparison.Ordinal));

    // One label for the Today primary action, so a finished or running session is never offered as "Start".
    /// <summary>The action reads as starting, resuming or resting, following the session's state.</summary>
    public string WorkoutActionText => IsRestDay
        ? UiTextCatalog.Get("Dashboard_Workout_ViewRestDay")
        : IsTodaysWorkoutCompleted
            ? UiTextCatalog.Get("Dashboard_Workout_ViewCompleted")
            : IsWorkoutInProgress
                ? UiTextCatalog.Get("Workout_Overview_ResumeWorkout")
                : UiTextCatalog.Get("Dashboard_Workout_StartWorkout");
    /// <summary>True once the shared ready state has a decision to present.</summary>
    public bool HasReadyWorkout => ReadyWorkout.Kind != ReadyWorkoutKind.Preparing;
    /// <summary>The localized status line for the ready state.</summary>
    public string ReadyStatusText => ReadyWorkout.CanResume && !ReadyWorkout.IsOffline
        ? WorkoutSessionCopies.ProgressText(ActiveProgress)
        : string.IsNullOrWhiteSpace(ReadyWorkout.StatusText)
        ? UiTextCatalog.Get("Workout_Ready_Preparing")
        : ReadyWorkout.StatusText;
    private RollingPlanOccurrenceDto? ReadyOccurrence
    {
        get
        {
            var state = ReadyWorkout;
            if (state.Occurrences.Count == 0) return null;
            var today = DateOnly.FromDateTime(DateTime.Today);
            return (state.OccurrenceId is { } id
                       ? state.Occurrences.FirstOrDefault(item => item.OccurrenceId == id)
                       : null)
                   ?? state.Occurrences.FirstOrDefault(item => !item.IsRest && item.LocalDate == today)
                   ?? state.Occurrences.FirstOrDefault(item => !item.IsRest && item.LocalDate >= today)
                   ?? state.Occurrences.FirstOrDefault(item => !item.IsRest)
                   ?? state.Occurrences.FirstOrDefault(item => item.LocalDate == today)
                   ?? (state.Occurrences.Count > 0 ? state.Occurrences[0] : null);
        }
    }
    /// <summary>The session title for the active ready decision.</summary>
    public string ReadySessionTitle
    {
        get
        {
            if (ReadyWorkout.Kind == ReadyWorkoutKind.FirstSetup)
                return UiTextCatalog.Get(FirstSetupCopy.TitleKey(ReadyWorkout.Setup));
            if (ReadyWorkout.Kind == ReadyWorkoutKind.Rest)
                return string.IsNullOrWhiteSpace(WorkoutTitle) || WorkoutTitle == UiTextCatalog.Get("Workout_Page_PlaceholderTitle")
                    ? UiTextCatalog.Get("Dashboard_Workout_RestDay")
                    : WorkoutTitle;
            if (ReadyWorkout.Kind is ReadyWorkoutKind.NoFit or ReadyWorkoutKind.SafetyBlocked or
                ReadyWorkoutKind.ServiceFailure or ReadyWorkoutKind.UnverifiedOffline or
                ReadyWorkoutKind.Unscheduled)
                // A blocked state is not a rest day, so it never borrows the rest day's name.
                return IsRestTag(_workoutActivityTag) || string.IsNullOrWhiteSpace(WorkoutTitle) || WorkoutTitle == UiTextCatalog.Get("Workout_Page_PlaceholderTitle")
                    ? string.Empty
                    : WorkoutTitle;
            return string.IsNullOrWhiteSpace(WorkoutTitle)
                ? UiTextCatalog.Get("Workout_Page_PlaceholderTitle")
                : WorkoutTitle;
        }
    }
    /// <summary>The session emphasis, from the overview subtitle or activity label.</summary>
    public string ReadyEmphasisText => string.IsNullOrWhiteSpace(WorkoutSubtitle) || WorkoutSubtitle == ReadyWorkout.StatusText
        ? _workoutActivityTag
        : WorkoutSubtitle;
    /// <summary>The engine's duration estimate.</summary>
    public string ReadyEstimateText => WorkoutDurationText;
    /// <summary>The movement total formatted with its label.</summary>
    public string ReadyMovementsText
    {
        get
        {
            var count = WorkoutActivitySections.Sum(section => section.ExerciseCount);
            return count > 0
                ? $"{UiTextCatalog.Get("Dashboard_Workout_CountExercises")}: {count.ToString(CultureInfo.CurrentCulture)}"
                : string.Empty;
        }
    }
    /// <summary>The working-set total formatted with its label.</summary>
    public string ReadyWorkingSetsText
    {
        get
        {
            var count = ReadyOccurrence?.SetCount;
            if (count is null)
            {
                var total = ReadyWorkout.Occurrences
                    .Where(item => !item.IsRest && item.LocalDate == DateOnly.FromDateTime(DateTime.Today))
                    .Sum(item => item.SetCount ?? 0);
                if (total > 0) count = total;
            }
            return count is > 0
                ? $"{UiTextCatalog.Get("Dashboard_Workout_CountSets")}: {count.Value.ToString(CultureInfo.CurrentCulture)}"
                : string.Empty;
        }
    }
    /// <summary>The equipment wording shown for the ready session.</summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1822", Justification = "Bound view-model property.")]
    /// <summary>The first movement or activity focus in the ready session.</summary>
    public string ReadyFirstMovementText => WorkoutActivitySections.FirstOrDefault()?.Title ?? string.Empty;
    /// <summary>True when there is a first movement to show.</summary>
    public bool HasReadyFirstMovement => !string.IsNullOrWhiteSpace(ReadyFirstMovementText);
    /// <summary>The label for the ready card's primary action.</summary>
    public string ReadyPrimaryActionText
    {
        get
        {
            if (!KnowsToday) return TodayUnknownValue;
            var state = ReadyWorkout;
            if (state.Kind == ReadyWorkoutKind.Preparing) return WorkoutActionText;
            if (state.Kind == ReadyWorkoutKind.Rest) return string.Empty;
            if (state.Kind == ReadyWorkoutKind.Completed ||
                string.Equals(state.PrimaryAction, "ViewHistory", StringComparison.OrdinalIgnoreCase))
                return UiTextCatalog.Get("Workout_Featured_ViewHistory");
            if (state.CanResume || string.Equals(state.PrimaryAction, "ResumeSession", StringComparison.OrdinalIgnoreCase))
                return WorkoutSessionCopies.ResumeText(ActiveProgress);
            if (string.Equals(state.PrimaryAction, "Retry", StringComparison.OrdinalIgnoreCase)
                || state.Retryable || state.Kind == ReadyWorkoutKind.ServiceFailure)
                return UiTextCatalog.Get("Dashboard_Shared_Retry");
            if (string.Equals(state.PrimaryAction, "ReviewSafety", StringComparison.OrdinalIgnoreCase))
                return UiTextCatalog.Get("Workout_Ready_ReviewSafetyAction");
            if (state.Kind == ReadyWorkoutKind.FirstSetup)
                return UiTextCatalog.Get(FirstSetupCopy.ActionKey(state.Setup));
            if (string.Equals(state.PrimaryAction, "ReviewConstraints", StringComparison.OrdinalIgnoreCase))
                return UiTextCatalog.Get("Workout_StyleOffer_Review");
            if (state.CanStart || string.Equals(state.PrimaryAction, "StartSession", StringComparison.OrdinalIgnoreCase)
                || string.Equals(state.PrimaryAction, "Start", StringComparison.OrdinalIgnoreCase))
                return UiTextCatalog.Get("Dashboard_Workout_StartWorkout");
            return string.Empty;
        }
    }
    /// <summary>True when the ready card offers a primary action.</summary>
    public bool ReadyHasAction => !string.IsNullOrWhiteSpace(ReadyPrimaryActionText);
    /// <summary>True when Today's one filled button shows: it starts, resumes or repairs something. Before the first answer
    /// it keeps its place, empty and disabled.</summary>
    public bool ShowTodayPrimaryAction => !KnowsToday || ReadyHasAction && !ShowTodayHoldAction;
    /// <summary>True when a safety hold offers a quiet way to what caused it.</summary>
    public bool ShowTodayHoldAction => KnowsToday && ReadyHasAction && ReadyWorkout.Kind == ReadyWorkoutKind.SafetyBlocked;
    /// <summary>True once Today has an answer to act on.</summary>
    public bool IsTodayKnown => KnowsToday;
    /// <summary>True when the ready state is a warning or blocked state.</summary>
    public bool ReadyIsCaution => ReadyWorkout.Kind is ReadyWorkoutKind.NoFit or ReadyWorkoutKind.SafetyBlocked
        or ReadyWorkoutKind.ServiceFailure or ReadyWorkoutKind.UnverifiedOffline or ReadyWorkoutKind.PendingSync;

    /// <summary>True when Today shows the plan-unavailable state (S43).</summary>
    public bool IsPlanUnavailable => (IsLoadError && !HasDashboardContent) ||
                                     ReadyWorkout.Kind is ReadyWorkoutKind.ServiceFailure or ReadyWorkoutKind.UnverifiedOffline;
    /// <summary>True when a saved pause holds the active session (S39).</summary>
    public bool IsWorkoutOnHold => ReadyWorkout.Kind == ReadyWorkoutKind.Returning && ReadyWorkout.IsPaused;
    /// <summary>True when the rest-day screen (B31) owns Today.</summary>
    public bool ShowTodayRestScreen => HasDashboardContent && (IsRestDay || IsDoneForToday) && !IsPlanUnavailable && !IsWorkoutOnHold;
    /// <summary>True when a session was finished today and the plan offers nothing more to start today, also when that
    /// session was planned for a later day. A hold that starts afterwards does not take the finished day back.</summary>
    public bool IsDoneForToday => IsTodaysWorkoutCompleted &&
        ReadyWorkout.Kind is ReadyWorkoutKind.Rest or ReadyWorkoutKind.Completed or ReadyWorkoutKind.SafetyBlocked;
    /// <summary>True when the rest-day ideas show; after a session there is nothing more to suggest.</summary>
    public bool ShowTodayRestIdeas => !IsDoneForToday;
    /// <summary>True when the check-in, insights and history show, on every kind of day.</summary>
    public bool ShowTodayDailyCards => ShowTodayPrimaryScreen || ShowTodayRestScreen;
    /// <summary>True when the main Today screen (B08) owns Today. It is also the static layout before the first answer.</summary>
    public bool ShowTodayPrimaryScreen => !ShowTodayRestScreen && !IsPlanUnavailable && !IsWorkoutOnHold;
    /// <summary>False until the first content, and while the overview names a rest day that the plan has not confirmed:
    /// Today then shows its neutral layout with dashes instead of claiming a rest day.</summary>
    private bool KnowsToday => HasDashboardContent &&
        !(_readyWorkoutTracker is not null && ReadyWorkout.Kind == ReadyWorkoutKind.Preparing && IsRestTag(_workoutActivityTag));
    /// <summary>The loaded or recovering Today page opens at its greeting. First load uses a neutral skeleton,
    /// and first entry owns its own screen.</summary>
    public bool ShowTodayGreetingHeader => !ShowFirstEntry && !IsInitialLoadPending;
    /// <summary>True when the failed plan load may be retried.</summary>
    public bool HasTodayRetryAction => IsPlanUnavailable;
    /// <summary>True when the failed load can only be repaired by signing in again.</summary>
    private bool NeedsSignInAgain => IsLoadError && _signInAgainAsync is not null &&
        _lastFailure?.Action == MuscleCuties.UI.Services.Api.ApiFailureAction.SignInAgain;
    /// <summary>The label of the plan-unavailable card's one action.</summary>
    public string TodayRecoveryActionText => UiTextCatalog.Get(
        NeedsSignInAgain ? "Dashboard_Today_SignInAgain" : "Dashboard_Today_TryAgain");
    /// <summary>The plan-unavailable card's explanation: an ended session is not a connection problem.</summary>
    public string TodayLoadFailedBodyText => UiTextCatalog.Get(
        NeedsSignInAgain ? "Ui_Common_Error_SessionExpired" : "Dashboard_Today_LoadFailedBody");
    /// <summary>The eyebrow above the Today session title.</summary>
    public string TodaySessionEyebrow => ReadyWorkout.Kind is ReadyWorkoutKind.Verified or ReadyWorkoutKind.Adapted
        or ReadyWorkoutKind.Returning or ReadyWorkoutKind.Preparing
        ? UiTextCatalog.Get("Dashboard_Today_SessionEyebrow")
        : ReadyStatusText;
    /// <summary>A blocked or cautious state explains itself in a sentence, which reads as body text, not as an eyebrow.</summary>
    public bool ShowTodayStatusBody => ReadyIsCaution || ReadyWorkout.SymptomNotice || ReadyWorkout.Kind == ReadyWorkoutKind.FirstSetup;
    /// <summary>The full status sentence for a blocked or cautious state.</summary>
    public string TodayStatusBodyText => ShowTodayStatusBody ? ReadyStatusText : string.Empty;
    /// <summary>True when the short eyebrow sits above the session title.</summary>
    /// <remarks>A state that already explains itself in the body does not repeat that sentence above the title.</remarks>
    public bool ShowTodaySessionEyebrow => !ReadyIsCaution && TodaySessionEyebrow != TodayStatusBodyText;
    /// <summary>True when the primary action starts or resumes a session, so it carries the play glyph.</summary>
    public bool ShowTodayPlayGlyph =>
        ReadyPrimaryActionText == UiTextCatalog.Get("Dashboard_Workout_StartWorkout") ||
        ReadyPrimaryActionText == WorkoutSessionCopies.ResumeText(ActiveProgress);
    /// <summary>The session title, with a truthful fallback when the plan has none.</summary>
    public string TodaySessionTitle => !KnowsToday ? TodayUnknownValue : string.IsNullOrWhiteSpace(ReadySessionTitle)
        ? UiTextCatalog.Get("Dashboard_Today_NoSessionTitle")
        : ReadySessionTitle;
    /// <summary>A value that is not known: a no-break space keeps the line's height and claims nothing.</summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1822", Justification = "Bound view-model property.")]
    public string TodayUnknownValue => "\u00A0";
    /// <summary>The session duration or the unknown marker.</summary>
    public string TodayDurationText => !KnowsToday ? TodayUnknownValue
        : ReadyWorkout.CanResume
            // The summary counts the minutes trained so far; the card names what the workout was planned to take.
            ? ActiveProgress?.Minutes is > 0 and var minutes
                ? DisplayFormat.Minutes((double)decimal.Ceiling(minutes)) : TodayUnknownValue
        : string.IsNullOrWhiteSpace(WorkoutDurationText) ? TodayUnknownValue : WorkoutDurationText;
    private (int Done, int Total, decimal? Minutes)? ActiveProgress =>
        ReadyWorkout.CanResume ? _sessionCopies?.Progress(ReadyWorkout.ActiveSessionId) : null;
    /// <summary>The exercise total or the unknown marker.</summary>
    public string TodayExercisesText
    {
        get
        {
            if (ReadyWorkout.CanResume)
                return ActiveProgress is { } progress
                    ? UiTextCatalog.Format("Dashboard_Today_ExercisesOfFormat", progress.Done, progress.Total)
                    : TodayUnknownValue;
            var count = WorkoutActivitySections.Sum(section => section.ExerciseCount);
            return count > 0 ? count.ToString(CultureInfo.CurrentCulture) : TodayUnknownValue;
        }
    }
    /// <summary>The session intensity or the unknown marker.</summary>
    public string TodayIntensityText => !KnowsToday || string.IsNullOrWhiteSpace(WorkoutIntensity) ? TodayUnknownValue : WorkoutIntensity;
    /// <summary>True when the session card shows its duration, exercises and intensity row: while the day is read, and then
    /// only with all three known, so no column stands empty.</summary>
    public bool ShowTodaySessionStats => HasSessionStats && (!KnowsToday || KnownSessionStats.Length == 3);
    /// <summary>What is known of the session when a figure is missing, as one line.</summary>
    public string TodaySessionStatsLine => HasSessionStats && KnowsToday && KnownSessionStats.Length < 3
        ? JoinDetails(KnownSessionStats) : string.Empty;
    /// <summary>True when that line has something to say.</summary>
    public bool HasTodaySessionStatsLine => TodaySessionStatsLine.Length > 0;
    private string[] KnownSessionStats => new[]
    {
        TodayDurationText,
        string.IsNullOrWhiteSpace(TodayExercisesText) ? string.Empty
            : $"{TodayExercisesText} {UiTextCatalog.Get("Dashboard_Workout_CountExercises").ToLower(CultureInfo.CurrentCulture)}",
        TodayIntensityText
    }.Where(value => !string.IsNullOrWhiteSpace(value)).ToArray();
    private bool HasSessionStats => ReadyWorkout.Kind is ReadyWorkoutKind.Verified or ReadyWorkoutKind.Adapted
        or ReadyWorkoutKind.Returning or ReadyWorkoutKind.Missed or ReadyWorkoutKind.Completed
        or ReadyWorkoutKind.PendingSync or ReadyWorkoutKind.Preparing;
    /// <summary>True when the optional Preview exercises link has a plan to open.</summary>
    public bool ShowTodayPreviewLink => ReadyWorkout.Kind is ReadyWorkoutKind.Verified or ReadyWorkoutKind.Adapted
        or ReadyWorkoutKind.Returning or ReadyWorkoutKind.Missed;
    /// <summary>The current week's seven days, with today selected and planned days marked.</summary>
    public IReadOnlyList<BloomWeekDay> TodayWeekDays
    {
        get
        {
            var today = DateTime.Today;
            var monday = today.AddDays(-(((int)today.DayOfWeek + 6) % 7));
            var todayDate = DateOnly.FromDateTime(today);
            var planned = TodayWeekSessions;
            return Enumerable.Range(0, 7).Select(offset =>
            {
                var date = monday.AddDays(offset);
                var day = DateOnly.FromDateTime(date);
                var sessions = planned.Where(item => item.Date == day && !(item.IsDone && day > todayDate)).ToArray();
                var spoken = new List<string> { DisplayFormat.DayMonthLongWithWeekday(date) };
                if (day == todayDate)
                    spoken.Add(UiTextCatalog.Get("Dashboard_Today_WeekDayTodayA11y"));
                if (sessions.Length > 0)
                    spoken.Add(UiTextCatalog.Get(sessions.All(item => item.IsDone)
                        ? "Dashboard_Today_WeekDayDoneA11y"
                        : "Dashboard_Today_WeekDayPlannedA11y"));
                return new BloomWeekDay(
                    DisplayFormat.DayOfWeekInitial(date),
                    DisplayFormat.DayNumber(date),
                    day == todayDate,
                    sessions.Length > 0,
                    string.Join(", ", spoken));
            }).ToArray();
        }
    }
    /// <summary>This week's sessions and which of them are done. When the plan names none of this week, the week that
    /// Train keeps on this phone answers.</summary>
    private (DateOnly Date, bool IsDone)[] TodayWeekSessions
    {
        get
        {
            var today = DateOnly.FromDateTime(DateTime.Today);
            var monday = today.AddDays(-(((int)today.DayOfWeek + 6) % 7));
            var sunday = monday.AddDays(6);
            // The plan marks a finished session as started; the one still in progress is not done yet.
            var sessions = ReadyWorkout.Occurrences.Where(item => !item.IsRest &&
                    item.LocalDate >= monday && item.LocalDate <= sunday).Select(item => (Date: item.LocalDate,
                IsDone: !(ReadyWorkout.ActiveSessionId.HasValue && item.OccurrenceId == ReadyWorkout.OccurrenceId) &&
                        (item.IsStarted ||
                         string.Equals(item.Relationship, "Started", StringComparison.OrdinalIgnoreCase) ||
                         string.Equals(item.Relationship, "Completed", StringComparison.OrdinalIgnoreCase)))).ToArray();
            // On hold, or with the week's last session already done, the plan lists none of this week.
            if (sessions.Length == 0)
                // A later session that is already done was done early, so it belongs to this week.
                return _savedSchedule.Where(item => !item.IsRestDay && item.Date >= monday &&
                                                    (item.Date <= sunday || item.IsCompleted))
                    .Select(item => (item.Date, IsDone: item.IsCompleted)).ToArray();
            return sessions;
        }
    }
    private int TodayTrainingPlannedCount => TodayWeekSessions.Length;
    private int TodayTrainingDoneCount => TodayWeekSessions.Count(item => item.IsDone);
    /// <summary>The line under the training ring: the week, or why it has no figure.</summary>
    public string TodayTrainingRingCaption => UiTextCatalog.Get(
        ReadyWorkout.Kind == ReadyWorkoutKind.SafetyBlocked ? "Dashboard_Today_PlanOnHold"
        : TodayTrainingPlannedCount > 0 || !KnowsToday || ReadyWorkout.Kind == ReadyWorkoutKind.Preparing ? "Dashboard_Today_ThisWeek"
        : ReadyWorkout.Occurrences.Count > 0 || _savedSchedule.Count > 0 ? "Dashboard_Today_NoSessionsThisWeek"
        : "Dashboard_Today_NoPlanYet");
    /// <summary>The line under the cycle ring: what the figure is, or that no day is logged.</summary>
    public string TodayCycleRingCaption => UiTextCatalog.Get(
        !KnowsToday || IsPhasePrivate || HasKnownPhase && CurrentCycleDay > 0
            ? "Dashboard_Today_DayOfCycle" : "Dashboard_Today_CycleNotLogged");
    /// <summary>Completed against planned sessions this week, or unknown.</summary>
    public string TodayTrainingRingValueText => TodayTrainingPlannedCount > 0
        ? $"{TodayTrainingDoneCount.ToString(CultureInfo.CurrentCulture)}/{TodayTrainingPlannedCount.ToString(CultureInfo.CurrentCulture)}"
        : TodayUnknownValue;
    /// <summary>The training ring's filled fraction.</summary>
    public float TodayTrainingRingProgress => TodayTrainingPlannedCount > 0
        ? Math.Clamp(TodayTrainingDoneCount / (float)TodayTrainingPlannedCount, 0f, 1f) : 0f;
    /// <summary>The training ring's spoken summary.</summary>
    public string TodayTrainingRingAccessibilityText => (TodayTrainingPlannedCount > 0
        ? UiTextCatalog.Format("Dashboard_Today_TrainingA11yFormat", TodayTrainingDoneCount, TodayTrainingPlannedCount)
        : UiTextCatalog.Get("Dashboard_Today_TrainingUnknownA11y")) +
        (ReadyWorkout.Kind == ReadyWorkoutKind.SafetyBlocked ? ". " + UiTextCatalog.Get("Dashboard_Today_PlanOnHold") : string.Empty);
    /// <summary>Protein eaten, or unknown when there is no real target.</summary>
    public string TodayProteinRingValueText => TargetProtein > 0f
        ? DisplayFormat.GramsWholeShort(Math.Round(ConsumedProtein, MidpointRounding.AwayFromZero))
        : TodayUnknownValue;
    /// <summary>The protein ring's filled fraction, zero when the target is unknown.</summary>
    public float TodayProteinRingProgress => TargetProtein > 0f
        ? MacroProgressFormatter.CalculateProgress(ConsumedProtein, TargetProtein) : 0f;
    /// <summary>The protein ring's spoken summary.</summary>
    public string TodayProteinRingAccessibilityText => TargetProtein > 0f
        ? UiTextCatalog.Format("Dashboard_Today_ProteinA11yFormat",
            DisplayFormat.WholeNumber(ConsumedProtein), DisplayFormat.WholeNumber(TargetProtein))
        : UiTextCatalog.Get("Dashboard_Today_ProteinUnknownA11y");
    /// <summary>Cycle day, or unknown when the phase is hidden or not known.</summary>
    public string TodayCycleRingValueText => IsPhasePrivate
        ? UiTextCatalog.Get("Dashboard_Today_CycleHidden")
        : HasKnownPhase && CurrentCycleDay > 0
            ? CurrentCycleDay.ToString(CultureInfo.CurrentCulture) : TodayUnknownValue;
    /// <summary>The cycle ring's filled fraction of the predicted cycle length.</summary>
    public float TodayCycleRingProgress => HasKnownPhase && CurrentCycleDay > 0 && PredictedCycleLength > 0
        ? Math.Clamp(CurrentCycleDay / (float)PredictedCycleLength, 0f, 1f) : 0f;
    /// <summary>The cycle ring's spoken summary.</summary>
    public string TodayCycleRingAccessibilityText => IsPhasePrivate
        ? UiTextCatalog.Get("Dashboard_Today_CycleHiddenA11y")
        : HasKnownPhase && CurrentCycleDay > 0 && PredictedCycleLength > 0
            ? UiTextCatalog.Format("Dashboard_Today_CycleA11yFormat", CurrentCycleDay, PredictedCycleLength)
            : UiTextCatalog.Get("Dashboard_Today_CycleUnknownA11y");
    /// <summary>S45: true only once, right after sign-up, while there is no check-in today and none in the trend; never on a failed or loading Today.</summary>
    public bool ShowFirstEntry => _isFirstEntryOpen && HasDashboardContent && !IsLoadError && HasNoCheckInYet;
    private readonly FirstEntryOffer? _firstEntryOffer;
    private bool _isFirstEntryOpen;
    /// <summary>False under S45, so a screen reader cannot reach the covered Today.</summary>
    public bool ShowTodayBody => !ShowFirstEntry && !IsInitialLoadPending;
    private bool HasNoCheckInYet => NeedsDailyCheckIn && !HasTodayReadinessRecord && !HasReadinessTrend;

    /// <summary>Opens S45 for the first dashboard after sign-up. The one showing is spent here, not at dismissal.</summary>
    private void OfferFirstEntry()
    {
        if (_firstEntryOffer is null)
            return;
        if (!HasNoCheckInYet)
            _firstEntryOffer.Disarm();
        else if (_firstEntryOffer.TryTake())
            _isFirstEntryOpen = true;
        else
            return;
        NotifyFirstEntry();
    }

    /// <summary>S45 Go to Today, Back or a tab tap: leaves the first-entry screen for good.</summary>
    [RelayCommand]
    private void DismissFirstEntry()
    {
        _isFirstEntryOpen = false;
        NotifyFirstEntry();
    }

    private void NotifyFirstEntry()
    {
        OnPropertyChanged(nameof(ShowFirstEntry));
        OnPropertyChanged(nameof(ShowTodayBody));
        OnPropertyChanged(nameof(ShowTodayGreetingHeader));
    }
    /// <summary>S45 Check in: opens the daily check-in over Today.</summary>
    [RelayCommand]
    private async Task StartFirstEntryCheckInAsync()
    {
        DismissFirstEntry();
        await OpenDailyCheckInAsync();
    }
    /// <summary>The check-in status on the on-hold tile.</summary>
    public string TodayCheckInStatusText => NeedsDailyCheckIn
        ? UiTextCatalog.Get("Dashboard_Today_CheckInNotDone")
        : UiTextCatalog.Get("Dashboard_Today_CheckInDone");
    /// <summary>The check-in card's title: a question until today's answers are saved.</summary>
    public string TodayCheckInCardTitle => UiTextCatalog.Get(NeedsDailyCheckIn
        ? "Dashboard_Today_HowAreYou" : "Dashboard_Today_CheckInSaved");
    /// <summary>The check-in tile's spoken summary.</summary>
    public string TodayCheckInTileAccessibilityText =>
        UiTextCatalog.Format("Dashboard_Today_CheckInTileA11y", TodayCheckInStatusText);
    /// <summary>Calories eaten against the target, or zero when the target is unknown.</summary>
    public float TodayCaloriesRingProgress => TargetCalories > 0f
        ? MacroProgressFormatter.CalculateProgress(ConsumedCalories, TargetCalories) : 0f;
    /// <summary>Calories eaten on the on-hold tile, or unknown.</summary>
    public string TodayCaloriesValueText => TargetCalories > 0f
        ? DisplayFormat.WholeNumber(ConsumedCalories) : TodayUnknownValue;
    /// <summary>The calorie target line on the on-hold tile.</summary>
    public string TodayCaloriesOfText => TargetCalories > 0f
        ? UiTextCatalog.Format("Dashboard_Today_CaloriesOfFormat", DisplayFormat.WholeNumber(TargetCalories))
        : UiTextCatalog.Get("Dashboard_Today_CaloriesUnknown");
    /// <summary>Calories left or over today, empty when the target is unknown.</summary>
    public string TodayCaloriesRemainingText
    {
        get
        {
            if (TargetCalories <= 0f) return string.Empty;
            var remaining = TargetCalories - ConsumedCalories;
            return remaining >= 0f
                ? UiTextCatalog.Format("Dashboard_Today_KcalLeftFormat", DisplayFormat.WholeNumber(remaining))
                : UiTextCatalog.Format("Dashboard_Today_KcalOverFormat", DisplayFormat.WholeNumber(-remaining));
        }
    }
    /// <summary>The nutrition tile's spoken summary.</summary>
    public string TodayCaloriesTileAccessibilityText => TargetCalories > 0f
        ? UiTextCatalog.Format("Dashboard_Today_CaloriesA11yFormat",
            DisplayFormat.WholeNumber(ConsumedCalories), DisplayFormat.WholeNumber(TargetCalories))
        : UiTextCatalog.Get("Dashboard_Today_CaloriesUnknown");
    // A later session that is already started or finished was done early, so it is not next.
    private RollingPlanOccurrenceDto? TodayNextSession => ReadyWorkout.Occurrences
        .Where(item => !item.IsRest && !item.IsStarted && item.LocalDate > DateOnly.FromDateTime(DateTime.Today))
        .OrderBy(item => item.LocalDate)
        .FirstOrDefault();
    private DateOnly? TodayNextSessionDate => TodayNextSession?.LocalDate ?? HeldNextSession?.Date;
    // During a hold the plan names no session; the saved week still knows which one comes next.
    private WorkoutScheduleEntry? HeldNextSession => ReadyWorkout.Kind != ReadyWorkoutKind.SafetyBlocked ? null : _savedSchedule
        .Where(item => !item.IsRestDay && !item.IsCompleted && item.Date > DateOnly.FromDateTime(DateTime.Today))
        .MinBy(item => item.Date);
    private IReadOnlyList<WorkoutListEntry> _weekSessions = [];
    private IReadOnlyList<WorkoutScheduleEntry> _savedSchedule = [];

    /// <summary>The next session's name and length from this phone's saved week, or empty until the week is known.</summary>
    public string TodayNextSessionDetail
    {
        get
        {
            var dayId = TodayNextSession?.OccurrenceId is { } id
                ? MuscleCuties.Core.Domain.Workout.WorkoutSessionActionRule.ToLegacyIdentifier(id)
                : HeldNextSession?.WorkoutDayId;
            if (dayId is null) return string.Empty;
            return _weekSessions.FirstOrDefault(item => item.WorkoutDayId == dayId) is { } session
                ? JoinDetails(session.Title, session.Duration)
                : string.Empty;
        }
    }

    // "2 sets completed" is translated as it arrives, then its number is tied to the word it counts.
    private static string Unbroken(string text) => NumberAndWord()
        .Replace(UiTextCatalog.TranslateRuntimeText(text), "\u00A0");

    [System.Text.RegularExpressions.GeneratedRegex(@"(?<=\d) (?=\p{L})|(?<=\p{L}:) (?=\d)")]
    private static partial System.Text.RegularExpressions.Regex NumberAndWord();

    private static string JoinDetails(params string?[] parts) => string.Join(" · ", parts
        .Where(part => !string.IsNullOrWhiteSpace(part))
        .Select(part => UiTextCatalog.TranslateRuntimeText(part!)));

    /// <summary>Reads the names of this week's sessions from the copy that Train keeps.</summary>
    public async Task RefreshWeekSessionsAsync()
    {
        if (_readSavedWeekAsync is null) return;
        var accountRevision = _accountRevision;
        var week = await _readSavedWeekAsync(CancellationToken.None).ConfigureAwait(true);
        if (week is null || accountRevision != _accountRevision) return;
        _weekSessions = week.Workouts;
        _savedSchedule = week.Schedule;
        NotifyTodayPresentation();
    }

    private string TodayNextSessionDayName => TodayNextSessionDate is { } date
        ? date.ToDateTime(TimeOnly.MinValue).ToString("dddd", CultureInfo.CurrentCulture)
        : string.Empty;
    /// <summary>True when a later planned session gives the rest screen a next session.</summary>
    public bool HasTodayRestNextSession => TodayNextSessionDate is not null;
    /// <summary>The rest-day recovery line (B31 is the only recovery copy).</summary>
    public string TodayRestBodyText => IsDoneForToday
        ? string.Join("\n", new[] { JoinDetails(WorkoutTitle, Unbroken(WorkoutDurationText)), Unbroken(WorkoutExercisesCount) }
            .Where(line => !string.IsNullOrWhiteSpace(line)))
        : UiTextCatalog.Get("Dashboard_Today_RestBody");
    /// <summary>The rest screen's title: a finished session is never called a rest day.</summary>
    public string TodayRestTitle => UiTextCatalog.Get(
        IsDoneForToday ? "Dashboard_Today_DoneTitle" : "Dashboard_Workout_RestDay");
    /// <summary>The next-session row title on the rest screen.</summary>
    public string TodayRestNextSessionTitle => HasTodayRestNextSession
        ? UiTextCatalog.Format("Dashboard_Today_NextSessionTitleFormat", TodayNextSessionDayName)
        : string.Empty;
    /// <summary>The greeting header's date line on S39 and S43.</summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1822", Justification = "Bound view-model property.")]
    public string TodayDateText => DisplayFormat.DayMonthLongWithWeekday(DateTime.Today);
    /// <summary>The first character of the display name for the S39/S43 avatar.</summary>
    public string DisplayNameInitial
    {
        get
        {
            var trimmed = DisplayName?.Trim();
            return string.IsNullOrEmpty(trimmed) ? string.Empty : trimmed[..1].ToUpper(CultureInfo.CurrentCulture);
        }
    }
    /// <summary>True when the avatar has an initial to show.</summary>
    public bool HasDisplayNameInitial => DisplayNameInitial.Length > 0;

    /// <summary>The injury button's spoken label names what it opens.</summary>
    public string InjuryButtonAccessibilityText => UiTextCatalog.Get(
        HasActiveInjuries ? "Dashboard_Page_OpenInjuryLogActiveA11y" : "Dashboard_Page_OpenInjuryLogA11y");

    /// <summary>The nutrition card's spoken summary, carrying the day's totals so the card is not read as bare labels.</summary>
    public string NutritionCardAccessibilityText => UiTextCatalog.Format(
        "Dashboard_Nutrition_SummaryA11yFormat",
        CaloriesConsumed,
        CaloriesGoal,
        ProteinText,
        CarbsText,
        FatsText);

    /// <summary>The session streak, worded for one day or many.</summary>
    public string WorkoutStreakText => WorkoutStreakDays == 1
        ? "1 day session streak"
        : $"{WorkoutStreakDays} day session streak";

    /// <summary>The logging streak, worded the same way.</summary>
    public string NutritionStreakText => NutritionStreakDays == 1
        ? "1 day log streak"
        : $"{NutritionStreakDays} day log streak";

    private const float MaximumScoreProgressDivisor = 100f;
    private const int MinimumScoreValue = 0;
    private const int MaximumScoreValue = 100;
    private const int MinimumRatingScale = 1;
    // Sleep quality is the only check-in rating in this component.
    private const double CheckInRecoveryScaleRange = 4.0;
    private const double CheckInRecoveryWeight = 0.7;
    private const double BaselineRecoveryWeight = 0.3;

    /// <summary>The single figure the ring shows: her self-reported readiness averaged with the computed recovery, so neither</summary>
    /// one alone can carry the score.</summary>
    public int CompositeScore => (ReadinessScore + RecoveryScore) / 2;

    /// <summary>The subtitle marks the score as self-reported, and only when there is a check-in to report.</summary>
    public string ReadinessSubtitleText => HasTodayReadinessRecord
        ? "Dashboard_Readiness_SelfReportedSubtitle"
        : string.Empty;

    /// <summary>Readiness as a capped 0–1 fraction for the ring.</summary>
    public float ReadinessProgress =>
        Math.Clamp(ReadinessScore / MaximumScoreProgressDivisor, 0f, 1f);

    /// <summary>Recovery as the same capped fraction.</summary>
    public float RecoveryProgress =>
        Math.Clamp(RecoveryScore / MaximumScoreProgressDivisor, 0f, 1f);

    /// <summary>True when at least one trend has data.</summary>
    public bool HasAnyTrend => HasWeightTrend;

    /// <summary>Calories as a capped fraction of the target, so an overshoot does not draw past the bar's end.</summary>
    public float CaloriesProgress =>
        MacroProgressFormatter.CalculateProgress(ConsumedCalories, TargetCalories);

    /// <summary>The day's calories in the card's own number formatting.</summary>
    public string CaloriesConsumed => MacroProgressFormatter.FormatCaloriesConsumed(ConsumedCalories);
    /// <summary>The calorie target in the same formatting, so consumed and goal read as a pair.</summary>
    public string CaloriesGoal => MacroProgressFormatter.FormatCaloriesGoal(TargetCalories);

    /// <summary>Protein consumed against its target, as the macro row shows it.</summary>
    public string ProteinText => MacroProgressFormatter.FormatGramsText(ConsumedProtein, TargetProtein);
    /// <summary>Protein as a capped fraction of its target.</summary>
    public float ProteinProgress => MacroProgressFormatter.CalculateProgress(ConsumedProtein, TargetProtein);

    /// <summary>Carbohydrate consumed against its target.</summary>
    public string CarbsText => MacroProgressFormatter.FormatGramsText(ConsumedCarbs, TargetCarbs);
    /// <summary>Carbohydrate as a capped fraction of its target.</summary>
    public float CarbsProgress => MacroProgressFormatter.CalculateProgress(ConsumedCarbs, TargetCarbs);

    /// <summary>Fat consumed against its target.</summary>
    public string FatsText => MacroProgressFormatter.FormatGramsText(ConsumedFats, TargetFats);
    /// <summary>Fat as a capped fraction of its target.</summary>
    public float FatsProgress => MacroProgressFormatter.CalculateProgress(ConsumedFats, TargetFats);
    /// <summary>Refreshes the dashboard.</summary>
    public AsyncRelayCommand RefreshCommand { get; }
    /// <summary>Opens the cycle page.</summary>
    public AsyncRelayCommand OpenCycleCommand { get; }
    /// <summary>Opens the workout page.</summary>
    public AsyncRelayCommand OpenWorkoutCommand { get; }

    /// <summary>Opens today's session intro to inspect it; only its own Start creates the session.</summary>
    public AsyncRelayCommand PreviewWorkoutCommand { get; }
    /// <summary>Starts the planned workout.</summary>
    public AsyncRelayCommand StartWorkoutCommand { get; }
    /// <summary>Runs the active ready state's primary action.</summary>
    public AsyncRelayCommand ReadyPrimaryCommand { get; }
    /// <summary>Opens the workout history, falling back to Train with no history route.</summary>
    public AsyncRelayCommand OpenWorkoutHistoryCommand { get; }
    /// <summary>Retries the failed Today load or plan resolution when the failure allows it.</summary>
    public AsyncRelayCommand RetryTodayCommand { get; }

    private readonly IProfilePersonalInfoUseCase? _personalInfo;

    /// <summary>The calorie target adjusted for today's active energy from the health store, or the base target unchanged when</summary>
    /// that data cannot be read — an unavailable value never moves the budget.</summary>
    private async Task<float> ApplyHealthCalorieAdjustmentAsync(float baseTarget, CyclePhase phase)
    {
        if (_healthSync is null || _userIdProvider is null || _personalInfo is null)
            return baseTarget;
        try
        {
            var userId = await _userIdProvider.GetCurrentUserIdAsync();
            if (userId <= 0) return baseTarget;
            var healthSummary = await _healthSync.GetCachedWeeklySummaryAsync(userId);
            if (healthSummary is null || !healthSummary.HasMovementData) return baseTarget;

            var info = await _personalInfo.LoadAsync();
            var weightKg = info.Profile is { Weight: > 0 } profile ? profile.Weight : 0f;
            var age = 0;
            if (info.Profile is { } p && p.DateOfBirth != default)
            {
                age = DateTime.Today.Year - p.DateOfBirth.Year;
                if (p.DateOfBirth.Date > DateTime.Today.AddYears(-age)) age--;
            }
            // No invented defaults: unknown weight or age means no activity adjustment.
            if (weightKg <= 0f || age <= 0) return baseTarget;

            return baseTarget + MuscleCuties.Core.Services.Health.HealthEnergyAdjustment.CalculateDailyCalories(
                healthSummary, weightKg, age, 3,
                Enum.TryParse<MuscleCuties.Core.Models.Enums.Cycle.CyclePhase>(phase.ToString(), out var corePhase)
                    ? corePhase : MuscleCuties.Core.Models.Enums.Cycle.CyclePhase.Unknown);
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"[DashboardViewModel] Calorie adjustment skipped ({ex.GetType().Name}).");
            return baseTarget;
        }
    }
    /// <summary>Opens the nutrition page.</summary>
    public AsyncRelayCommand OpenNutritionCommand { get; }
    /// <summary>Opens Add meal directly from Today, so Quick Add starts on the food cards.</summary>
    public AsyncRelayCommand OpenQuickAddMealCommand { get; }
    /// <summary>Releases the view model's subscriptions.</summary>
    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        if (_changeNotifier is not null)
            _changeNotifier.NutritionChanged -= OnNutritionChanged;
        if (_phaseContext is not null)
            _phaseContext.Changed -= OnAdaptivePhaseChanged;
        if (_ownsReadyWorkoutTracker) _readyWorkoutTracker?.Dispose();
        _loadGate.Dispose();
        GC.SuppressFinalize(this);
    }

    /// <summary>Loads the dashboard.</summary>
    public AsyncRelayCommand LoadDataCommand { get; }
    /// <summary>The first-load indicator, so a refresh does not blank a dashboard already on screen.</summary>
    public bool IsPageLoading => IsInitialLoadPending && IsBusy;

    /// <summary>The longest the app keeps the launch screen up waiting for the first dashboard content.</summary>
    public static readonly TimeSpan FirstContentLimit = TimeSpan.FromMilliseconds(1500);

    /// <summary>True until the first load yields real saved/live content or a classified error. The launch hold limit
    /// controls navigation only; it never makes an unresolved dashboard look loaded.</summary>
    public bool IsInitialLoadPending => !HasDashboardContent && !IsLoadError;

    /// <summary>True when a refresh failed while saved content is on screen: the page shows the one-line offline note.</summary>
    public bool IsOfflineNoteVisible
    {
        get => _isOfflineNoteVisible;
        private set => SetProperty(ref _isOfflineNoteVisible, value);
    }

    /// <summary>Holds the launch screen until the first dashboard content or error arrives, or until the limit passes.
    /// The load keeps running in the background. When the limit wins, Today opens in its truthful pending state.</summary>
    public async Task HoldForFirstContentAsync(TimeSpan limit)
    {
        if (HasDashboardContent || IsLoadError)
            return;

        // The saved copy ends the hold; the live answer then arrives behind it.
        var content = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnContent(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
        {
            if (args.PropertyName == nameof(HasDashboardContent) && HasDashboardContent)
                content.TrySetResult();
        }

        PropertyChanged += OnContent;
        try
        {
            var load = _loadGate.RunAsync(LoadDataCoreAsync, this);
            await Task.WhenAny(load, content.Task, Task.Delay(limit)).ConfigureAwait(true);
        }
        finally
        {
            PropertyChanged -= OnContent;
        }

        NotifyTodayPresentation();
        OnPropertyChanged(nameof(IsInitialLoadPending));
        OnPropertyChanged(nameof(IsPageLoading));
    }

    /// <summary>
    /// The classified copy for the last failed load, or null before a failure. The shared overlay
    /// renders it instead of its generic line, so a rejected session, a rate limit and a server fault
    /// no longer all read as one connection problem.
    /// </summary>
    public string? LoadErrorMessage => _lastFailure?.MessageText;

    /// <summary>The retry the last failure permits, or null when repeating it cannot succeed.</summary>
    public AsyncRelayCommand? RetryLoadCommand =>
        _lastFailure is null || _lastFailure.IsRetryable ? LoadDataCommand : null;

    public bool HasRefreshError => HasDashboardContent && IsLoadError;
    public bool HasRetryLoadCommand => RetryLoadCommand is not null;

    /// <summary>Opens the photo vault, and does nothing when the page was given no way to.</summary>
    private Task OpenPhotoVaultAsync()
    {
        return _openPhotoVaultAsync?.Invoke() ?? Task.CompletedTask;
    }

    /// <summary>Refreshes the nutrition figures when the diary changes.</summary>
    private void OnNutritionChanged(object? sender, NutritionChangedEventArgs e)
    {
        _loadGate.InvalidateAndReloadIfToday(e.Date, LoadDataCoreAsync, this, discardLoadedState: false);
    }

    /// <summary>Marks the dashboard stale so the next appearance reloads it after a change made elsewhere.</summary>
    public void Invalidate()
    {
        _loadGate.MarkStale(discardLoadedState: false);
    }

    /// <summary>Keep the finished session's stale Resume action off screen until the next
    /// appearance reads Today's actual selection, which can differ across midnight.</summary>
    internal void InvalidateFinishedWorkout(int workoutDayId)
    {
        Invalidate();
        if (_todaysWorkoutDayId == workoutDayId)
            IsWorkoutRefreshPending = true;
    }

    /// <summary>Reloads after the profile changed, because the greeting and the targets both come from it.</summary>
    public Task OnProfileChangedAsync()
    {
        Invalidate();
        return _loadGate.RunAsync(LoadDataCoreAsync, this, true);
    }

    /// <summary>Refreshes the profile figures when the profile changes.</summary>
    public void OnProfileChanged()
    {
        _ = OnProfileChangedAsync();
    }

    /// <summary>Reloads after the cycle changed, because the phase card is built from it.</summary>
    public Task OnCycleChangedAsync()
    {
        Invalidate();
        return _loadGate.RunAsync(LoadDataCoreAsync, this, true);
    }

    /// <summary>Refreshes the cycle figures when the cycle changes.</summary>
    public void OnCycleChanged()
    {
        _ = OnCycleChangedAsync();
    }

    /// <summary>Opens the injury modal.</summary>
    [RelayCommand]
    private async Task OpenInjuryModalAsync()
    {
        var revision = _accountRevision;
        await InjuryLogVm.OpenModalAsync(() =>
        {
            if (revision == _accountRevision) IsInjuryModalVisible = true;
        });
    }

    /// <summary>Closes the injury modal.</summary>
    [RelayCommand]
    private void CloseInjuryModal()
    {
        _injuryLogVm?.ResetForm();
        IsInjuryModalVisible = false;
    }

    /// <summary>Opens the daily check-in.</summary>
    [RelayCommand]
    private async Task OpenDailyCheckInAsync()
    {
        IsCheckInModalVisible = true;
        await CheckInVm.CheckIfAlreadyCompletedAsync();
    }

    /// <summary>Closes the daily check-in.</summary>
    [RelayCommand]
    private void CloseCheckInModal() => IsCheckInModalVisible = false;

    /// <summary>Closes the rest-day details sheet.</summary>
    [RelayCommand]
    private void CloseRestDayModal() => IsRestDayModalVisible = false;

    /// <summary>Drops the check-in draft when the signed-in account changes, so one account's answers can never be saved into</summary>
    /// another's day.</summary>
    internal void ResetCheckInForAccountChange()
    {
        _accountRevision++;
        _snapshot?.Reset();
        _isFirstEntryOpen = false;
        HasDashboardContent = false;
        IsOfflineNoteVisible = false;
        IsWorkoutRefreshPending = false;
        _useMetricWeight = _useMetricDistance = true;
        IsCheckInModalVisible = false;
        IsInjuryModalVisible = false;
        IsRestDayModalVisible = false;
        _checkInVm?.ResetForAccountChange();
        _injuryLogVm?.InvalidateForAccountChange();
        _injuryLogVm = null;
        _lastFailure = null;
        IsLoadError = false;
        IsBusy = false;
        _isBulkLoading = false;
        _readyWorkoutTracker?.ResetForAccountChange();
        _rollingPlanVersion = null;
        _rollingEvidenceFingerprint = null;
        ReadyWorkout = ReadyWorkoutState.Preparing();
        _weekSessions = [];
        _savedSchedule = [];
        RollingOutcome = string.Empty;
        RollingNextAction = string.Empty;
        RollingStatusText = string.Empty;
        RollingPlanId = null;
        RollingPendingWriteId = null;
        OnPropertyChanged(nameof(LoadErrorMessage));
        OnPropertyChanged(nameof(RetryLoadCommand));
        OnPropertyChanged(nameof(HasRetryLoadCommand));
        _loadGate.MarkStale();
        ClearPhasePresentationForAccountChange();
    }

    /// <summary>
    /// Submitting closes the sheet and refreshes the dashboard in place. This replaces
    /// the navigation to the dashboard route the check-in page performed when it was a page.
    /// </summary>
    private async Task CloseCheckInAfterCompletionAsync()
    {
        IsCheckInModalVisible = false;
        Invalidate();
        await _loadGate.RunAsync(LoadDataCoreAsync, this, true);
    }

    /// <summary>Refreshes the dashboard after an injury change.</summary>
    private Task RefreshAfterInjuryChangeAsync() =>
        _loadGate.RefreshAfterInjuryChangeAsync(
            InjuryLogVm.HasActiveInjuries,
            hasActiveInjuries => HasActiveInjuries = hasActiveInjuries,
            LoadDataCoreAsync,
            this,
            discardLoadedState: false);

    /// <summary>Repaints the phase card only when the theme really changed, so a redundant call does not rebuild its
    /// colours.</summary>
    public void RefreshThemeColors(bool useDarkTheme)
    {
        if (UseDarkTheme == useDarkTheme)
            return;

        UseDarkTheme = useDarkTheme;
        // The activity colours are resolved from the palette, not from an AppThemeBinding, so they
        // keep the old theme's tone until they are resolved again here.
        WorkoutActivityBackground = WorkoutPresentationPalette.Background(_workoutActivityTag);
        WorkoutActivityTextColor = WorkoutPresentationPalette.Text(_workoutActivityTag);
        if (WorkoutActivitySections.Count > 0)
            WorkoutActivitySections = new ObservableCollection<WorkoutActivitySection>(
                WorkoutActivitySections.Select(section => new WorkoutActivitySection(
                    section.Tag, section.Title, section.ExerciseCount,
                    WorkoutPresentationPalette.Background(section.Tag),
                    WorkoutPresentationPalette.Text(section.Tag))));
        OnPropertyChanged(nameof(CurrentPhase));
        OnPropertyChanged(nameof(ReadinessScore));
        OnPropertyChanged(nameof(RecoveryScore));
    }

    // A units-preference failure keeps the last known system instead of hiding the dashboard.
    /// <summary>Reads the unit preference the trend card formats its figures with.</summary>
    private async Task<(bool Weight, bool Distance)?> LoadDisplayUnitsAsync()
    {
        try
        {
            var units = await _profileUnits.LoadAsync();
            return units.Settings is { } settings
                ? (UnitsFormatter.IsMetric(settings.BodyWeightUnit, settings.UseMetricSystem),
                    UnitsFormatter.IsMetric(settings.DistanceUnit, settings.UseMetricSystem))
                : null;
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"[Dashboard] Units preference load failed ({ex.GetType().Name}).");
            return null;
        }
    }

    /// <summary>Pull-to-refresh, which skips a load already running instead of queueing a second one.</summary>
    private async Task RefreshAsync()
    {
        IsRefreshing = true;
        try
        {
            await _loadGate.RunAsync(LoadDataCoreAsync, this, true);
        }
        finally
        {
            IsRefreshing = false;
        }
    }

    /// <summary>Runs the active ready state's primary action.</summary>
    private async Task ExecuteReadyPrimaryAsync()
    {
        var state = ReadyWorkout;
        if (state.Kind == ReadyWorkoutKind.Preparing)
        {
            await StartWorkoutAsync();
            return;
        }
        if (state.Kind == ReadyWorkoutKind.Rest)
        {
            IsRestDayModalVisible = true;
            return;
        }
        if (state.Kind == ReadyWorkoutKind.Completed ||
            string.Equals(state.PrimaryAction, "ViewHistory", StringComparison.OrdinalIgnoreCase))
        {
            await OpenWorkoutHistoryAsync();
            return;
        }
        if (string.Equals(state.PrimaryAction, "Retry", StringComparison.OrdinalIgnoreCase)
            || state.Retryable || state.Kind is ReadyWorkoutKind.ServiceFailure
                or ReadyWorkoutKind.UnverifiedOffline or ReadyWorkoutKind.PendingSync)
        {
            await RefreshAsync();
            return;
        }
        if (string.Equals(state.PrimaryAction, "ReviewSafety", StringComparison.OrdinalIgnoreCase))
        {
            await OpenInjuryModalAsync();
            return;
        }
        if (state.Kind == ReadyWorkoutKind.FirstSetup)
        {
            await (_openTrainingSetupAsync ?? _openWorkoutAsync)();
            return;
        }
        if (string.Equals(state.PrimaryAction, "ReviewConstraints", StringComparison.OrdinalIgnoreCase))
        {
            await _openWorkoutAsync();
            return;
        }
        if (_readyWorkoutTracker is not null && state.CanResume)
        {
            if (state.LockedSessionDayId is int locked) await OpenSessionOnceAsync(locked);
            else if (ReferenceEquals(ReadyWorkout, state)) ReadyWorkout = ReadyWorkoutState.TemporaryFailure(state);
            return;
        }
        var openSession = state.CanResume || string.Equals(state.PrimaryAction, "ResumeSession",
            StringComparison.OrdinalIgnoreCase) || state.CanStart ||
            string.Equals(state.PrimaryAction, "StartSession", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(state.PrimaryAction, "Start", StringComparison.OrdinalIgnoreCase);
        if (!openSession) return;
        if (state is { CanStart: true, SymptomNotice: true } && await SymptomStartPrompt.AskAsync() is var choice &&
            choice != SymptomStartChoice.Start)
        {
            if (choice == SymptomStartChoice.Rest) await RestReadyWorkoutAsync(state);
            return;
        }
        if (_todaysWorkoutDayId <= 0)
        {
            await _openWorkoutAsync();
            return;
        }
        await OpenSessionOnceAsync(_todaysWorkoutDayId);
    }

    /// <summary>Marks today's session as rest after the person chose it on the symptom notice.</summary>
    private async Task RestReadyWorkoutAsync(ReadyWorkoutState state)
    {
        if (_rollingGateway is null || _rollingAccountIdProvider is null || _readyWorkoutTracker is null ||
            state.OccurrenceId is not { } occurrenceId) return;
        try
        {
            var account = await _rollingAccountIdProvider(CancellationToken.None).ConfigureAwait(true) ?? Guid.Empty;
            if (account == Guid.Empty) return;
            var response = await _rollingGateway.AdjustOccurrenceAsync(account, RollingPlanUiCopy.Request(
                Guid.NewGuid().ToString("N"), DateOnly.FromDateTime(DateTime.Today), TimeZoneInfo.Local.Id,
                state.PlanVersion, restOccurrenceId: occurrenceId,
                evidenceFingerprint: _readyWorkoutTracker.EvidenceFingerprint)).ConfigureAwait(true);
            if (!ReferenceEquals(ReadyWorkout, state)) return;
            _readyWorkoutTracker.ApplyResponse(response);
            ApplyReadyWorkout(_readyWorkoutTracker.State);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Trace.WriteLine($"[Dashboard] Rest failed ({exception.GetType().Name}).");
            if (ReferenceEquals(ReadyWorkout, state)) ApplyReadyWorkout(ReadyWorkoutState.TemporaryFailure(state));
        }
    }

    private async Task PreviewWorkoutAsync()
    {
        // A running session is resumed by its own action, never through a preview link.
        if (ReadyWorkout is { CanResume: false, BoundDayId: int day })
            await _startIntent.RunAsync(WorkoutStartIntent.KeyFor(null, day), () => _openWorkoutSessionAsync(day));
        else
            await _openWorkoutAsync();
    }

    /// <summary>Opens the session through the start intent shared with Workout, keyed to the verified occurrence, so a
    /// repeated tap on either tab opens nothing more.</summary>
    private async Task OpenSessionOnceAsync(int workoutDayId)
    {
        var state = ReadyWorkout;
        if (_readyWorkoutTracker is null)
        {
            await _startIntent.RunAsync(WorkoutStartIntent.KeyFor(null, workoutDayId),
                () => _openWorkoutSessionAsync(workoutDayId));
            return;
        }
        try
        {
            if (await _startIntent.OpenReadyAsync(state, workoutDayId, _rollingAccountIdProvider,
                    () => ReferenceEquals(ReadyWorkout, state))) return;
        }
        catch (Exception error) when (error is HttpRequestException or InvalidOperationException or TaskCanceledException or
                MuscleCuties.UseCases.Features.Workout.ActiveSession.WorkoutActivityNoLongerSafeException or
                MuscleCuties.UseCases.Features.Workout.ActiveSession.WorkoutHiitHistoryConfirmationRequiredException)
        {
            Trace.WriteLine($"[Dashboard] Ready start unavailable ({error.GetType().Name}).");
        }
        if (ReferenceEquals(ReadyWorkout, state)) ReadyWorkout = ReadyWorkoutState.TemporaryFailure(state);
    }

    private void NotifyReadyPresentation()
    {
        OnPropertyChanged(nameof(HasReadyWorkout));
        OnPropertyChanged(nameof(ReadyStatusText));
        OnPropertyChanged(nameof(ReadySessionTitle));
        OnPropertyChanged(nameof(ReadyEmphasisText));
        OnPropertyChanged(nameof(ReadyEstimateText));
        OnPropertyChanged(nameof(ReadyMovementsText));
        OnPropertyChanged(nameof(ReadyWorkingSetsText));
        OnPropertyChanged(nameof(ReadyFirstMovementText));
        OnPropertyChanged(nameof(HasReadyFirstMovement));
        OnPropertyChanged(nameof(ReadyPrimaryActionText));
        OnPropertyChanged(nameof(ReadyHasAction));
        OnPropertyChanged(nameof(ReadyIsCaution));
        OnPropertyChanged(nameof(ShowWorkoutSubtitle));
        NotifyTodayPresentation();
    }

    partial void OnReadyWorkoutChanged(ReadyWorkoutState value) => NotifyReadyPresentation();

    private Task OpenWorkoutHistoryAsync() =>
        _openWorkoutHistoryAsync is not null ? _openWorkoutHistoryAsync() : _openWorkoutAsync();

    /// <summary>Opens Add meal on the Nutrition tab; falls back to the Nutrition page when no quick-add route was wired.</summary>
    private Task OpenQuickAddMealAsync() =>
        _openQuickAddMealAsync is not null ? _openQuickAddMealAsync() : _openNutritionAsync();

    private async Task RetryTodayAsync()
    {
        if (NeedsSignInAgain)
            await _signInAgainAsync!();
        else if (HasTodayRetryAction)
            await RefreshAsync();
    }

    /// <summary>Raises every property the Today page binds, so a state change repaints the whole screen.</summary>
    private void NotifyTodayPresentation()
    {
        NotifyNextMeal();
        foreach (var property in new[]
                 {
                     nameof(IsPlanUnavailable), nameof(IsWorkoutOnHold), nameof(ShowTodayRestScreen),
                     nameof(ShowTodayPrimaryScreen), nameof(ShowTodayGreetingHeader), nameof(ReadyPrimaryActionText),
                     nameof(HasTodayRetryAction), nameof(TodayRecoveryActionText), nameof(TodayLoadFailedBodyText),
                     nameof(TodaySessionEyebrow), nameof(TodaySessionTitle),
                     nameof(TodayUnknownValue), nameof(TodayDurationText), nameof(TodayExercisesText),
                     nameof(TodayIntensityText), nameof(ShowTodaySessionStats), nameof(ShowTodayPreviewLink),
                     nameof(TodayWeekDays), nameof(TodayTrainingRingValueText), nameof(TodayTrainingRingProgress),
                     nameof(TodayTrainingRingAccessibilityText), nameof(TodayTrainingRingCaption), nameof(TodayCycleRingCaption),
                     nameof(IsTodayKnown), nameof(ShowTodayPrimaryAction), nameof(ShowTodayHoldAction),
                     nameof(TodaySessionStatsLine), nameof(HasTodaySessionStatsLine), nameof(ShowTodayStatusBody),
                     nameof(TodayStatusBodyText), nameof(ShowTodaySessionEyebrow), nameof(ShowTodayPlayGlyph), nameof(TodayProteinRingValueText),
                     nameof(TodayProteinRingProgress), nameof(TodayProteinRingAccessibilityText),
                     nameof(TodayCycleRingValueText), nameof(TodayCycleRingProgress),
                     nameof(TodayCycleRingAccessibilityText), nameof(TodayCheckInStatusText),
                     nameof(TodayCheckInTileAccessibilityText), nameof(TodayCheckInCardTitle),
                     nameof(TodayCaloriesRingProgress),
                     nameof(TodayCaloriesValueText), nameof(TodayCaloriesOfText), nameof(TodayCaloriesRemainingText),
                     nameof(TodayCaloriesTileAccessibilityText), nameof(HasTodayRestNextSession),
                     nameof(TodayRestBodyText), nameof(TodayRestNextSessionTitle), nameof(TodayRestTitle),
                     nameof(IsDoneForToday), nameof(ShowTodayRestIdeas), nameof(ShowTodayDailyCards), nameof(TodayNextSessionDetail), nameof(TodayDateText),
                     nameof(DisplayNameInitial), nameof(HasDisplayNameInitial), nameof(IsRestDay),
                     nameof(HasDashboardContent), nameof(IsLoadError), nameof(HasRefreshError), nameof(ShowFirstEntry), nameof(ShowTodayBody)
                 })
            OnPropertyChanged(property);
    }

    partial void OnHasDashboardContentChanged(bool value) => NotifyTodayPresentation();

    partial void OnIsLoadErrorChanged(bool value) => NotifyTodayPresentation();

    partial void OnIsRestDayChanged(bool value) => NotifyTodayPresentation();

    /// <summary>Opens the workout, and does nothing when the page was given no way to.</summary>
    private Task StartWorkoutAsync()
    {
        if (!HasDashboardContent || IsWorkoutRefreshPending) return Task.CompletedTask;
        if (IsRestDay)
        {
            IsRestDayModalVisible = true;
            return Task.CompletedTask;
        }

        return _todaysWorkoutDayId <= 0
            ? _openWorkoutAsync()
            : OpenSessionOnceAsync(_todaysWorkoutDayId);
    }

    /// <summary>The dashboard's one load: profile, cycle, plan, nutrition, readiness and trends together, with a failure kept</summary>
    /// for the retry surface instead of leaving half a dashboard on screen.</summary>
    private async Task LoadDataCoreAsync()
    {
        var revision = _loadGate.Revision;
        var accountRevision = _accountRevision;
        IsBusy = true;
        IsLoadError = false;
        _lastFailure = null;
        OnPropertyChanged(nameof(LoadErrorMessage));
        OnPropertyChanged(nameof(RetryLoadCommand));
        OnPropertyChanged(nameof(HasRetryLoadCommand));
        try
        {
            var today = DateOnly.FromDateTime(DateTime.Today);
            var timeZoneId = TimeZoneInfo.Local.Id;
            Exception? failure = null;
            ReadyWorkoutState? resolved = null;
            async Task<DashboardSnapshot> Fetch(CancellationToken _)
            {
                try
                {
                    var fetched = await FetchDashboardAsync(today, timeZoneId).ConfigureAwait(true);
                    resolved = fetched.Ready;
                    return fetched;
                }
                catch (Exception exception)
                {
                    failure = exception;
                    throw;
                }
            }

            var scope = await ScopeForAsync(today).ConfigureAwait(true);
            if (_snapshot is null || scope is null)
            {
                var live = await Fetch(CancellationToken.None).ConfigureAwait(true);
                if (revision != _loadGate.Revision || accountRevision != _accountRevision) return;
                ApplyDashboardSnapshot(live);
                IsOfflineNoteVisible = false;
            }
            else
            {
                // Saved copy first, so the screen paints at once; then the live answer, applied only when it differs.
                var saved = await _snapshot.HydrateAsync(scope).ConfigureAwait(true);
                if (saved is not null && revision == _loadGate.Revision && accountRevision == _accountRevision)
                {
                    await RefreshWeekSessionsAsync().ConfigureAwait(true);
                    if (revision != _loadGate.Revision || accountRevision != _accountRevision) return;
                    ApplyDashboardSnapshot(saved with { Ready = Restorable(saved.Ready) });
                }

                var result = await _snapshot.RefreshAsync(scope, Fetch, snapshot =>
                {
                    if (revision == _loadGate.Revision && accountRevision == _accountRevision)
                        ApplyDashboardSnapshot(snapshot);
                }).ConfigureAwait(true);

                if (revision != _loadGate.Revision || accountRevision != _accountRevision) return;
                // Offline or failed with content on screen: the content stays and the one-line note shows.
                IsOfflineNoteVisible = (result is ScreenRefreshResult.Offline or ScreenRefreshResult.Failed)
                    && HasDashboardContent;
                if (result is not (ScreenRefreshResult.Applied or ScreenRefreshResult.Unchanged))
                {
                    // Nothing on screen: the existing error state with Retry. With content the next visit asks again.
                    if (!HasDashboardContent)
                        throw failure ?? new InvalidOperationException("The dashboard has no copy and no answer.");
                    _loadGate.KeepStale();
                }
            }

            if (revision != _loadGate.Revision || accountRevision != _accountRevision) return;
            IsWorkoutRefreshPending = false;
            HasDashboardContent = true;
            OfferFirstEntry();
            NotifyReadyPresentation();
            if (resolved is not null)
            {
                // The content was unchanged, but the state on screen may still be the neutral one.
                if (!ReadyWorkout.Equals(resolved))
                    ApplyReadyWorkout(resolved);
            }
            else if (_rollingGateway is not null)
            {
                await LoadRollingResolutionAsync(revision, accountRevision).ConfigureAwait(true);
                if (scope is not null && _snapshot?.Current is not null && Restorable(ReadyWorkout) is { } late &&
                    revision == _loadGate.Revision && accountRevision == _accountRevision)
                    await _snapshot.ApplyLocalWriteAsync(scope, current => current! with { Ready = late }).ConfigureAwait(true);
            }
        }
        catch (Exception ex)
        {
            _isBulkLoading = false;
            if (revision != _loadGate.Revision || accountRevision != _accountRevision) return;
            _lastFailure = MuscleCuties.UI.Services.Api.ApiFailurePresenter.FromException(
                ex, "Dashboard_Shared_CouldNotLoadData");
            IsLoadError = true;
            OnPropertyChanged(nameof(LoadErrorMessage));
            OnPropertyChanged(nameof(RetryLoadCommand));
            OnPropertyChanged(nameof(HasRetryLoadCommand));
            NotifyTodayPresentation();
            Trace.WriteLine(
                $"[Dashboard] Load failed ({ex.GetType().Name}) as {_lastFailure.MessageKey}.");
        }
        finally
        {
            if (accountRevision == _accountRevision)
                IsBusy = false;
        }
    }

    /// <summary>The units, the overview and the plan state are independent, so they are asked for together and shown in
    /// one update. The health adjustment needs the overview's phase, so it runs after. The result is what the snapshot
    /// stores.</summary>
    private async Task<DashboardSnapshot> FetchDashboardAsync(DateOnly today, string timeZoneId)
    {
        var request = new DashboardOverviewRequest(today, timeZoneId);
        var readyTask = _rollingGateway is null || _readyWorkoutTracker is null ? null : _readyWorkoutTracker.LoadAsync();
        var unitsTask = LoadDisplayUnitsAsync();
        var summaryTask = _overview.LoadAsync(request);
        await Task.WhenAll(unitsTask, summaryTask).ConfigureAwait(true);
        var units = await unitsTask.ConfigureAwait(true);
        var summary = await summaryTask.ConfigureAwait(true);
        var ready = await SettledReadyAsync(readyTask).ConfigureAwait(true);
        if (ready is { CanStart: true, BoundDayId: int selected } && summary.WorkoutDayId != selected)
        {
            // On first open the overview may have been read just before the rolling plan was materialized.
            summary = await _overview.LoadAsync(request).ConfigureAwait(true);
            if (summary.WorkoutDayId != selected)
                ready = ReadyWorkoutState.TemporaryFailure(ready);
        }
        var targetCalories = await ApplyHealthCalorieAdjustmentAsync(summary.TargetCalories, ParsePhase(summary.CurrentPhase))
            .ConfigureAwait(true);
        return new DashboardSnapshot(summary with { TargetCalories = targetCalories },
            units?.Weight, units?.Distance, ready);
    }

    /// <summary>How much longer than the overview the plan state may take before Today shows without it.</summary>
    internal static readonly TimeSpan ReadyStateGrace = TimeSpan.FromSeconds(2);

    /// <summary>The plan state, or null when it is late; the load then waits for it after Today is on screen.</summary>
    private static async Task<ReadyWorkoutState?> SettledReadyAsync(Task<ReadyWorkoutState>? readyTask)
    {
        if (readyTask is null)
            return null;
        await Task.WhenAny(readyTask, Task.Delay(ReadyStateGrace)).ConfigureAwait(true);
        return readyTask is { IsCompletedSuccessfully: true, Result: { Kind: not ReadyWorkoutKind.Preparing } state } ? state : null;
    }

    /// <summary>A saved plan state worth painting again. A past outage says nothing about now.</summary>
    private static ReadyWorkoutState? Restorable(ReadyWorkoutState? state) =>
        state is null or { Kind: ReadyWorkoutKind.Preparing or ReadyWorkoutKind.ServiceFailure or
            ReadyWorkoutKind.UnverifiedOffline or ReadyWorkoutKind.PendingSync } ? null : state;

    private static CyclePhase ParsePhase(string currentPhase) =>
        Enum.TryParse<CyclePhase>(currentPhase, true, out var parsedPhase) && Enum.IsDefined(parsedPhase)
            ? parsedPhase
            : CyclePhase.Unknown;

    /// <summary>The snapshot scope for today, or null when no account is signed in.</summary>
    private async Task<ScreenScope?> ScopeForAsync(DateOnly today)
    {
        if (_rollingAccountIdProvider is null)
            return null;
        var accountId = await _rollingAccountIdProvider(CancellationToken.None).ConfigureAwait(true);
        return accountId is { } id && id != Guid.Empty
            ? new ScreenScope(id, today, CultureInfo.CurrentUICulture.Name)
            : null;
    }

    /// <summary>Shows one dashboard snapshot: the live answer or the saved copy. Runs on the UI thread.</summary>
    private void ApplyDashboardSnapshot(DashboardSnapshot snapshot)
    {
        var summary = snapshot.Summary;
        try
        {
            var phase = ParsePhase(summary.CurrentPhase);
            if (snapshot.UseMetricWeight is { } useMetricWeight && snapshot.UseMetricDistance is { } useMetricDistance)
                (_useMetricWeight, _useMetricDistance) = (useMetricWeight, useMetricDistance);
            _isBulkLoading = true;
            DisplayName = summary.DisplayName;
            HasActiveInjuries = summary.HasActiveInjuries;
            // A baseline prediction is an estimate, not a measured cycle length.
            _isCycleLengthEstimated =
                !string.Equals(summary.PredictionSource, "manual phase log", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(summary.PredictionSource, "profile phase", StringComparison.OrdinalIgnoreCase);
            _summaryPhase = phase;
            _summaryHasActiveCycle = summary.HasActiveCycle;
            _summaryCurrentCycleDay = summary.CurrentCycleDay;
            _summaryPredictedCycleLength = summary.PredictedCycleLength;
            _summaryDaysUntilPeriod = summary.DaysUntilPeriod;
            _summaryCycleCount = summary.CycleCount;
            _summaryCycleInsightText = summary.CycleInsightText;
            _summaryUsePhaseCardColor = summary.HasActiveCycle ||
                                        string.Equals(summary.PredictionSource, "manual phase log",
                                            StringComparison.OrdinalIgnoreCase) ||
                                        string.Equals(summary.PredictionSource, "profile phase",
                                            StringComparison.OrdinalIgnoreCase);
            ConsumedCalories = summary.ConsumedCalories;
            ConsumedProtein = summary.ConsumedProtein;
            ConsumedCarbs = summary.ConsumedCarbs;
            ConsumedFats = summary.ConsumedFats;
            // Same calorie target as the Nutrition tab: server target plus the on-device Health adjustment.
            TargetCalories = summary.TargetCalories;
            TargetProtein = summary.TargetProtein;
            TargetCarbs = summary.TargetCarbs;
            TargetFats = summary.TargetFats;
            WorkoutStreakDays = Math.Max(summary.WorkoutStreakDays, 0);
            NutritionStreakDays = Math.Max(summary.NutritionStreakDays, 0);
            HasTodayPhoto = summary.HasTodayPhoto;
            PhotoCheckInText = HasTodayPhoto ? "Progress photo logged for today" : "Add today's progress photo";
            PhotoButtonText = HasTodayPhoto ? "View vault" : "Check in";
            HydrationConsumed = FormatHydration(summary.HydrationConsumed);
            HydrationGoal = FormatHydration(summary.HydrationGoal);
            SleepGoal = summary.SleepGoal;
            if (summary.TodayReadiness is not null)
            {
                ReadinessScore = summary.ReadinessScore;
                RecoveryScore = summary.RecoveryScore;
                RecoveryLabel = summary.RecoveryLabel;
            }
            else
            {
                ReadinessScore = 0;
                RecoveryScore = 0;
                RecoveryLabel = string.Empty;
            }
            ApplyTodayReadiness(summary.TodayReadiness);
            NeedsDailyCheckIn = summary.TodayReadiness is not { Status: "Available" };
            TrendPoints = (summary.TrendPoints ?? []).Select(point =>
                new DashboardTrendPoint(point.Date, point.WeightKg, point.ReadinessScore)).ToArray();
            HasWeightTrend = TrendPoints.Any(point => point.WeightKg.HasValue);
            HasReadinessTrend = TrendPoints.Any(point => point.ReadinessScore.HasValue);
            var lastWeight = TrendPoints.LastOrDefault(point => point.WeightKg.HasValue)?.WeightKg;
            WeightTrendSummary = lastWeight is null
                ? MuscleCuties.UI.Services.Localization.UiTextCatalog.Get("Dashboard_Weight_TrendEmpty")
                : string.Format(CultureInfo.CurrentCulture,
                    System.Text.CompositeFormat.Parse(
                        MuscleCuties.UI.Services.Localization.UiTextCatalog.Get(
                            "Dashboard_Weight_TrendMedianFormat")),
                    FormatWeight(lastWeight));
            ReadinessTrendSummary = HasReadinessTrend
                ? $"{TrendPoints.Count(point => point.ReadinessScore.HasValue)} of 7 days checked in"
                : "Complete a check-in to see readiness history";
            OnPropertyChanged(nameof(HasAnyTrend));
            ApplyTrendSummaries(summary);
            ApplyDisplayedWorkout(summary);
            if (snapshot.Ready is { } ready)
                ApplyReadyWorkout(ready);
            _isBulkLoading = false;
            ApplyPhasePresentation();
            NotifyUserLinkedProperties();
            NotifyMacroProperties();
            OnPropertyChanged(nameof(ReadinessProgress));
            OnPropertyChanged(nameof(RecoveryProgress));
            OnPropertyChanged(nameof(CompositeScore));
            IsWorkoutRefreshPending = false;
            HasDashboardContent = true;
            NotifyReadyPresentation();
        }
        finally
        {
            _isBulkLoading = false;
        }
    }

    private async Task LoadRollingResolutionAsync(int revision, int accountRevision)
    {
        if (_readyWorkoutTracker is null) return;
        try
        {
            var state = await _readyWorkoutTracker.LoadAsync().ConfigureAwait(false);
            if (revision != _loadGate.Revision || accountRevision != _accountRevision) return;
            if (state.CanStart && state.BoundDayId is int selected && _todaysWorkoutDayId != selected)
            {
                // On first open the overview may have been read just before the rolling plan was materialized.
                var fresh = await _overview.LoadAsync(new DashboardOverviewRequest(DateOnly.FromDateTime(DateTime.Today), TimeZoneInfo.Local.Id));
                if (revision != _loadGate.Revision || accountRevision != _accountRevision) return;
                if (fresh.WorkoutDayId == selected) ApplyDisplayedWorkout(fresh);
                else { ApplyReadyWorkout(ReadyWorkoutState.TemporaryFailure(state)); return; }
            }
            ApplyReadyWorkout(state);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Trace.WriteLine($"[Dashboard] Ready workout unavailable ({exception.GetType().Name}).");
        }
    }

    private static bool IsRestTag(string? tag) =>
        string.Equals(tag, "REST", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(tag, "Recovery", StringComparison.OrdinalIgnoreCase);

    private void ApplyDisplayedWorkout(DashboardOverviewResponse summary)
    {
        _todaysWorkoutDayId = summary.WorkoutDayId;
        WorkoutTitle = summary.WorkoutTitle;
        WorkoutSubtitle = summary.WorkoutSubtitle;
        WorkoutDurationText = summary.WorkoutDurationText;
        WorkoutExercisesCount = summary.WorkoutExercisesCount;
        WorkoutIntensity = summary.WorkoutIntensity;
        SessionProgressText = summary.SessionProgressText;
        _workoutActivityTag = summary.WorkoutActivityTag;
        WorkoutActivityBackground = WorkoutPresentationPalette.Background(_workoutActivityTag);
        WorkoutActivityTextColor = WorkoutPresentationPalette.Text(_workoutActivityTag);
        // Only the resolved plan may call today a rest day; the overview's tag is not enough.
        IsRestDay = _readyWorkoutTracker is null
            ? IsRestTag(summary.WorkoutActivityTag)
            : ReadyWorkout.Kind == ReadyWorkoutKind.Rest;
        OnPropertyChanged(nameof(WorkoutCountLabel));
        OnPropertyChanged(nameof(WorkoutCountValue));
        OnPropertyChanged(nameof(WorkoutActionText));
        WorkoutActivitySections = new ObservableCollection<WorkoutActivitySection>(
            (summary.WorkoutActivitySections ?? []).Select(section => new WorkoutActivitySection(
                section.Tag, section.Title, section.ExerciseCount,
                WorkoutPresentationPalette.Background(section.Tag), WorkoutPresentationPalette.Text(section.Tag))));
        HasMultipleActivities = WorkoutActivitySections.Count > 1;
    }

    private void ApplyReadyWorkout(ReadyWorkoutState state)
    {
        ReadyWorkout = state;
        NotifyReadyPresentation();
        RollingOutcome = state.Outcome;
        RollingNextAction = state.NextAction;
        RollingStatusText = state.StatusText;
        RollingPlanId = state.PlanId;
        _rollingPlanVersion = state.PlanVersion;
        _rollingEvidenceFingerprint = _readyWorkoutTracker?.EvidenceFingerprint;
        RollingPendingWriteId = state.PendingWriteId;
        IsRestDay = state.Kind == ReadyWorkoutKind.Rest;
        if (state.Kind is ReadyWorkoutKind.Rest or ReadyWorkoutKind.NoFit or
            ReadyWorkoutKind.OneSafeChoice or ReadyWorkoutKind.UnverifiedOffline or ReadyWorkoutKind.ServiceFailure or
            ReadyWorkoutKind.PendingSync or ReadyWorkoutKind.SafetyBlocked or ReadyWorkoutKind.Preparing or
            ReadyWorkoutKind.FirstSetup)
        {
            WorkoutSubtitle = state.StatusText;
            _todaysWorkoutDayId = 0;
            OnPropertyChanged(nameof(WorkoutActionText));
        }
    }

    /// <summary>Applies today's check-in to the readiness cards, or clears them when there is none.</summary>
    private void ApplyTodayReadiness(TodayReadinessCheckInDto? readiness)
    {
        HasTodayReadinessRecord = readiness is not null;
        HasTodayReadinessScore = _readinessPresentationSettings.IsReadinessScoreDisplayEnabled &&
                                 readiness is { Status: "Available", RawScore: { } };
        TodayReadinessReviewPending = readiness is { Status: "Available" } &&
                                     !_readinessPresentationSettings.IsReadinessScoreDisplayEnabled;
        TodayReadinessIncomplete = readiness?.Status == "Incomplete";
        if (readiness is { Status: "Available" })
        {
            if (readiness.RawScore is { } rawScore)
            {
                ReadinessScore = (int)Math.Round(
                    Math.Clamp((double)rawScore, MinimumScoreValue, MaximumScoreValue),
                    MidpointRounding.AwayFromZero);
            }

            if (readiness.SleepQuality is { } sq)
            {
                var checkInRecovery = (sq - MinimumRatingScale) *
                                      MaximumScoreValue / CheckInRecoveryScaleRange;
                RecoveryScore = (int)Math.Round(
                    Math.Clamp(checkInRecovery * CheckInRecoveryWeight + RecoveryScore * BaselineRecoveryWeight,
                        MinimumScoreValue, MaximumScoreValue),
                    MidpointRounding.AwayFromZero);
            }
        }
        else if (!HasTodayReadinessRecord)
        {
            ReadinessScore = 0;
            RecoveryScore = 0;
            RecoveryLabel = string.Empty;
        }

        TodayReadinessScoreText = HasTodayReadinessScore
            ? readiness!.RawScore!.Value.ToString("0.##", CultureInfo.CurrentCulture)
            : string.Empty;
        TodayReadinessBandText = ReadinessBandText.Key(readiness?.Band);
        TodayReadinessGuidanceText = readiness?.Band switch
        {
            "FeelingReady" => "Dashboard_Readiness_Guidance_FeelingReady",
            "ConsiderLighterSession" => "Dashboard_Readiness_Guidance_LighterSession",
            "ConsiderEasierDay" => "Dashboard_Readiness_Guidance_EasierDay",
            _ => string.Empty
        };
        TodayReadinessSleepQualityText = FormatRating(readiness?.SleepQuality);
        TodayReadinessEnergyText = FormatRating(readiness?.Energy);
        TodayReadinessFatigueText = FormatRating(readiness?.Fatigue);
        TodayReadinessStressText = FormatRating(readiness?.Stress);
        OnPropertyChanged(nameof(ReadinessSubtitleText));
    }

    /// <summary>The rating shown for a check-in answer.</summary>
    private static string FormatRating(int? rating) => rating?.ToString(CultureInfo.CurrentCulture) ?? "—";

    /// <summary>Raises the phase properties the page binds.</summary>
    private void NotifyPhaseProperties()
    {
        OnPropertyChanged(nameof(IsPhasePrivate));
        OnPropertyChanged(nameof(IsPhasePresentationVisible));
        OnPropertyChanged(nameof(DashboardPhaseHeaderText));
        OnPropertyChanged(nameof(DashboardSubtitle));
        OnPropertyChanged(nameof(PhaseStatusText));
        OnPropertyChanged(nameof(PhaseCardTitle));
        OnPropertyChanged(nameof(HormonalSummary));
        OnPropertyChanged(nameof(PhaseShortAdvice));
        OnPropertyChanged(nameof(PhaseIconSource));
        OnPropertyChanged(nameof(HasKnownPhase));
        OnPropertyChanged(nameof(CurrentPhaseColumn));
        OnPropertyChanged(nameof(PhaseTimeLeftValue));
        OnPropertyChanged(nameof(PhaseTimeLeftLabel));
        OnPropertyChanged(nameof(NextPeriodValue));
        OnPropertyChanged(nameof(LoadAdjustmentText));
        OnPropertyChanged(nameof(PhaseCardBackgroundColor));
        OnPropertyChanged(nameof(PhaseCardTextColor));
        OnPropertyChanged(nameof(PhaseCardDividerColor));
        NotifyTodayPresentation();
    }

    /// <summary>Raises the macro properties the page binds.</summary>
    private void NotifyMacroProperties()
    {
        MacroProgressFormatter.NotifyAll(OnPropertyChanged);
        OnPropertyChanged(nameof(NutritionCardAccessibilityText));
        NotifyTodayPresentation();
    }

    /// <summary>Refreshes the injury banner when injuries change.</summary>
    partial void OnHasActiveInjuriesChanged(bool value)
    {
        OnPropertyChanged(nameof(InjuryButtonAccessibilityText));
    }

    /// <summary>Raises the user's name and greeting properties.</summary>
    private void NotifyUserLinkedProperties()
    {
        OnPropertyChanged(nameof(Greetings));
        OnPropertyChanged(nameof(PhaseShortAdvice));
        // The session state arrives after the badge is first evaluated.
        OnPropertyChanged(nameof(IsWorkoutInProgress));
        OnPropertyChanged(nameof(WorkoutBadgeText));
        OnPropertyChanged(nameof(ShowWorkoutSubtitle));
    }


    /// <summary>How many days remain in the phase she is in.</summary>
    private int CalculateDaysLeftInCurrentPhase()
    {
        return _cyclePhaseProjection.GetDaysRemaining(
            new CyclePhaseCountdownInputDto(CurrentCycleDay, PredictedCycleLength, CurrentPhase)).DaysRemaining;
    }

    /// <summary>The first candidate that has content, empty when none of them do.</summary>
    private static string FirstPresent(params string[] values)
    {
        return values.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value)) ?? string.Empty;
    }

    /// <summary>Repaints the phase card from the current appearance palette; the cycle phase no longer changes colour.</summary>
    private void RefreshPhaseCardColors()
    {
        var tokens = AppThemeResources.GetAdaptiveTokens(
            UseDarkTheme ? AdaptiveAppearance.Dusk : AdaptiveAppearance.Day);
        PhaseCardBackgroundColor = tokens.Canvas;
        PhaseCardTextColor = tokens.Action;
        PhaseCardDividerColor = tokens.Edge;
    }

    /// <summary>Applies the phase presentation from the verified context and the last loaded summary, gated together.</summary>
    private void ApplyPhasePresentation()
    {
        var isPrivate = IsPhasePrivate;
        var phase = isPrivate ? CyclePhase.Unknown : (_phaseContext?.CurrentPhase ?? _summaryPhase);
        var wasBulkLoading = _isBulkLoading;
        _isBulkLoading = true;
        try
        {
            CurrentPhase = phase;
            var known = HasKnownPhase;
            HasActiveCycle = known && _summaryHasActiveCycle;
            CurrentCycleDay = known ? Math.Max(_summaryCurrentCycleDay, 0) : 0;
            PredictedCycleLength = known ? Math.Clamp(_summaryPredictedCycleLength, 21, 45) : 28;
            DaysUntilPeriod = known ? Math.Max(_summaryDaysUntilPeriod, 0) : 0;
            CycleCount = isPrivate ? 0 : Math.Max(_summaryCycleCount, 0);
            CycleInsightText = known ? _summaryCycleInsightText : string.Empty;
            UsePhaseCardColor = known && _summaryUsePhaseCardColor;
        }
        finally
        {
            _isBulkLoading = wasBulkLoading;
        }

        RefreshPhaseCardColors();
        NotifyPhaseProperties();
    }

    /// <summary>Clears the previous account's cached phase presentation before another account can appear.</summary>
    private void ClearPhasePresentationForAccountChange()
    {
        _summaryPhase = CyclePhase.Unknown;
        _summaryHasActiveCycle = false;
        _summaryCurrentCycleDay = 0;
        _summaryPredictedCycleLength = 28;
        _summaryDaysUntilPeriod = 0;
        _summaryCycleCount = 0;
        _summaryCycleInsightText = string.Empty;
        _summaryUsePhaseCardColor = false;
        var wasBulkLoading = _isBulkLoading;
        _isBulkLoading = true;
        try
        {
            CurrentPhase = CyclePhase.Unknown;
            HasActiveCycle = false;
            CurrentCycleDay = 0;
            PredictedCycleLength = 28;
            DaysUntilPeriod = 0;
            CycleCount = 0;
            CycleInsightText = string.Empty;
            UsePhaseCardColor = false;
        }
        finally
        {
            _isBulkLoading = wasBulkLoading;
        }

        RefreshPhaseCardColors();
        NotifyPhaseProperties();
    }

    /// <summary>Re-applies the gated phase presentation when the verified context changes.</summary>
    private void OnAdaptivePhaseChanged(object? sender, EventArgs e)
    {
        if (_disposed)
            return;
        if (Microsoft.Maui.ApplicationModel.MainThread.IsMainThread)
            ApplyPhasePresentation();
        else
            Microsoft.Maui.ApplicationModel.MainThread.BeginInvokeOnMainThread(ApplyPhasePresentation);
    }

    /// <summary>Refreshes the phase visuals when the phase changes.</summary>
    partial void OnCurrentPhaseChanged(CyclePhase value)
    {
        if (_isBulkLoading) return;
        RefreshPhaseCardColors();
        NotifyPhaseProperties();
    }

    /// <summary>Refreshes the phase card colour when the setting changes.</summary>
    partial void OnUsePhaseCardColorChanged(bool value)
    {
        if (_isBulkLoading) return;
        RefreshPhaseCardColors();
    }

    /// <summary>Rebuilds the themed visuals when the theme changes.</summary>
    partial void OnUseDarkThemeChanged(bool value)
    {
        RefreshPhaseCardColors();
    }

    /// <summary>Refreshes the macro bars when the calories change.</summary>
    partial void OnConsumedCaloriesChanged(float value)
    {
        if (_isBulkLoading) return;
        MacroProgressFormatter.NotifyCaloriesConsumed(OnPropertyChanged);
    }

    /// <summary>Refreshes the macro bars when the target changes.</summary>
    partial void OnTargetCaloriesChanged(float value)
    {
        if (_isBulkLoading) return;
        MacroProgressFormatter.NotifyCaloriesGoal(OnPropertyChanged);
    }

    /// <summary>Refreshes the greeting when the name changes.</summary>
    partial void OnDisplayNameChanged(string value)
    {
        if (_isBulkLoading) return;
        OnPropertyChanged(nameof(Greetings));
        OnPropertyChanged(nameof(DisplayNameInitial));
        OnPropertyChanged(nameof(HasDisplayNameInitial));
    }

    /// <summary>Refreshes the cycle summary when the day changes.</summary>
    partial void OnCurrentCycleDayChanged(int value)
    {
        if (_isBulkLoading) return;
        OnPropertyChanged(nameof(PhaseStatusText));
        OnPropertyChanged(nameof(PhaseTimeLeftValue));
        OnPropertyChanged(nameof(NextPeriodValue));
    }

    /// <summary>Refreshes the cycle summary when the length changes.</summary>
    partial void OnPredictedCycleLengthChanged(int value)
    {
        if (_isBulkLoading) return;
        OnPropertyChanged(nameof(PhaseStatusText));
        OnPropertyChanged(nameof(PhaseTimeLeftValue));
    }

    /// <summary>Refreshes the countdown when it changes.</summary>
    partial void OnDaysUntilPeriodChanged(int value)
    {
        if (_isBulkLoading) return;
        OnPropertyChanged(nameof(NextPeriodValue));
    }

    /// <summary>Refreshes the insight card when the text changes.</summary>
    partial void OnCycleInsightTextChanged(string value)
    {
        if (_isBulkLoading) return;
        OnPropertyChanged(nameof(PhaseShortAdvice));
    }

    /// <summary>Refreshes the workout card when the subtitle changes.</summary>
    partial void OnWorkoutSubtitleChanged(string value)
    {
        if (_isBulkLoading) return;
        OnPropertyChanged(nameof(IsWorkoutInProgress));
        OnPropertyChanged(nameof(WorkoutBadgeText));
        OnPropertyChanged(nameof(ShowWorkoutSubtitle));
    }

    /// <summary>Refreshes the workout card when the progress text changes.</summary>
    partial void OnSessionProgressTextChanged(string value)
    {
        OnPropertyChanged(nameof(WorkoutActionText));
        OnPropertyChanged(nameof(IsWorkoutInProgress));
        if (_isBulkLoading) return;
        OnPropertyChanged(nameof(WorkoutBadgeText));
        OnPropertyChanged(nameof(IsTodaysWorkoutCompleted));
        OnPropertyChanged(nameof(ShowWorkoutSubtitle));
    }

    /// <summary>Refreshes the streak when the workout days change.</summary>
    partial void OnWorkoutStreakDaysChanged(int value)
    {
        if (_isBulkLoading) return;
        OnPropertyChanged(nameof(WorkoutStreakText));
    }

    /// <summary>Refreshes the streak when the nutrition days change.</summary>
    partial void OnNutritionStreakDaysChanged(int value)
    {
        if (_isBulkLoading) return;
        OnPropertyChanged(nameof(NutritionStreakText));
    }

    /// <summary>Refreshes the check-in prompt when the need changes.</summary>
    partial void OnNeedsDailyCheckInChanged(bool value)
    {
        OpenDailyCheckInCommand.NotifyCanExecuteChanged();
        NotifyTodayPresentation();
    }

    /// <summary>Renders a server hydration string such as "0.2 L" in the app language and unit label.</summary>
    private static string FormatHydration(string? value)
    {
        const string litresSuffix = " L";
        var text = value?.Trim() ?? string.Empty;
        if (!text.EndsWith(litresSuffix, StringComparison.Ordinal))
            return MuscleCuties.UI.Services.Localization.UiTextCatalog.TranslateRuntimeText(text);

        var number = text[..^litresSuffix.Length].Trim();
        if (!double.TryParse(number, NumberStyles.Float, CultureInfo.InvariantCulture, out var litres))
            return MuscleCuties.UI.Services.Localization.UiTextCatalog.TranslateRuntimeText(text);

        return $"{litres.ToString("N1", CultureInfo.CurrentCulture)} " +
               MuscleCuties.UI.Services.Localization.UiTextCatalog.Get("Common_Unit_L");
    }
}

/// <summary>What the dashboard shows, saved as its screen snapshot. Plain data only: no photos, paths or image references.</summary>
/// <param name="Summary">The overview, with the health calorie adjustment already applied to its target.</param>
/// <param name="UseMetricWeight">The body weight unit preference, or null when it could not be read.</param>
/// <param name="UseMetricDistance">The distance unit preference, or null when it could not be read.</param>
/// <param name="Ready">The plan state shown with the overview, or null when it was not known.</param>
public sealed record DashboardSnapshot(
    DashboardOverviewResponse Summary,
    bool? UseMetricWeight,
    bool? UseMetricDistance,
    ReadyWorkoutState? Ready = null);

/// <summary>Treats two snapshots as equal when their saved JSON is equal. Arrays inside the overview compare by
/// content, so a silent refresh that changes nothing does not re-apply the screen.</summary>
public sealed class DashboardSnapshotComparer : IEqualityComparer<DashboardSnapshot>
{
    public bool Equals(DashboardSnapshot? x, DashboardSnapshot? y) =>
        ReferenceEquals(x, y) ||
        x is not null && y is not null &&
        JsonSerializer.Serialize(x) == JsonSerializer.Serialize(y);

    public int GetHashCode(DashboardSnapshot obj) => JsonSerializer.Serialize(obj).GetHashCode(StringComparison.Ordinal);
}

