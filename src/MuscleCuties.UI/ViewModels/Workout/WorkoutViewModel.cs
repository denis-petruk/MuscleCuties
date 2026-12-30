using Microsoft.Maui.Graphics;
using MuscleCuties.Infrastructure.Cloud;
using MuscleCuties.UI.Models.UI.Workout;
using MuscleCuties.UI.Pages.Profile;
using MuscleCuties.UI.Pages.Workout;
using MuscleCuties.UI.Services.Api;
using MuscleCuties.UI.Services.Dashboard;
using MuscleCuties.UI.Services.Workout;
using MuscleCuties.UI.ViewModels.Common;
using MuscleCuties.UseCases.Features.Caching;
using MuscleCuties.UseCases.Features.Workout.Contracts;
using MuscleCuties.UseCases.Features.Workout.Injury;
using MuscleCuties.UseCases.Features.Workout.Overview;
using MuscleCuties.UseCases.Features.Workout.Overview.Contracts;
using MuscleCuties.UseCases.Features.Workout.Planning;
using MuscleCuties.UseCases.Features.Workout.Planning.Contracts;
using MuscleCuties.UseCases.Features.Workout.Session;
using ActiveWorkoutSessionSnapshot = MuscleCuties.UseCases.Features.Workout.ActiveSession.ActiveWorkoutSessionSnapshot;

namespace MuscleCuties.UI.ViewModels.Workout;

/// <summary>The train tab: the active plan's week, the schedule strip, the featured workout and the filters over</summary>
/// them, plus the injury banner that qualifies what the plan will ask for.</summary>
public partial class WorkoutViewModel : ObservableObject, IPageLoadAware, IDisposable
{
    private const int FirstWeekIndex = 0;
    private const int LastWeekIndex = 3;
    private const int MissingWorkoutDayId = 0;
    private const int SingleActivityCount = 1;
    private readonly AdaptivePhaseContext? _phaseContext;
    private string _summaryPhaseName = string.Empty;

    private readonly IWorkoutInjuryUseCase _injuries;
    private readonly IStrengthStyleOfferClient? _styleOffers;
    private readonly Func<StrengthStyleOfferDto, Task<WorkoutActivityDto?>>? _chooseStyleAsync;
    private readonly Func<WorkoutActivityDto, Task>? _openStylePreviewAsync;
    private StrengthStyleOfferDto? _styleOffer;
    [ObservableProperty] private bool _hasStrengthStyleOffer;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStyleOfferMessage))]
    private string? _styleOfferMessage;
    /// <summary>True when a style offer message is shown.</summary>
    public bool HasStyleOfferMessage => !string.IsNullOrWhiteSpace(StyleOfferMessage);
    private readonly AppPageLoadGate _loadGate = new(AppPageLoadGate.PageFreshnessWindow);
    private readonly Func<string, Task> _navigateAsync;
    private readonly Func<int, Task> _openWorkoutSessionAsync;
    private readonly IWorkoutSessionActionUseCase? _sessionActions;
    private readonly Func<Guid, Task<ActiveWorkoutSessionSnapshot?>>? _readSessionAsync;
    private readonly Func<Guid, Task>? _openCompletedWorkoutAsync;
    [ObservableProperty] private bool _isOpeningCompletedWorkout;
    private readonly Dictionary<int, Guid> _completedSessionIds = [];
    private int _completedWorkoutNavigationRevision;
    private readonly IWorkoutOverviewUseCase _overview;
    private readonly CachedScreen<WorkoutOverviewResponse>? _overviewScreen;
    private readonly CachedScreen<WorkoutAdvisoryCopy>? _advisoryScreen;
    private readonly WorkoutSessionCopies? _sessionCopies;
    private bool _advisoriesFromCopy;
    private readonly IRollingPlanGateway? _rollingGateway;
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

    [ObservableProperty] private string? _activePlanName;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasInProgressWorkout))]
    private WorkoutListEntry? _inProgressWorkout;
    private MuscleCuties.UseCases.Features.Workout.Overview.Contracts.WorkoutOverviewResponse? _lastOverview;
    private bool _hasLoadedOverview;
    private int _detailsRequest;
    private int _authorityRequest;
    private int _readyRevision = -1;
    private Task _authorityLoad = Task.CompletedTask;
    [ObservableProperty] private bool _hasOverviewError;
    // The palette the cached colours were resolved against, so a theme change repaints them once.
    private bool _useDarkTheme = WorkoutPresentationPalette.IsDarkTheme;
    private int _accountRevision;
    private List<WorkoutItem> _allWorkouts = new();
    [ObservableProperty] private ObservableCollection<string> _blockedCardioNames = new();
    [ObservableProperty] private ObservableCollection<string> _blockedExerciseNames = new();
    [ObservableProperty] private string _currentPhaseName = string.Empty;
    private IReadOnlyList<ScheduleDayItem> _datedSchedule = [];
    private IReadOnlyList<WorkoutDayExercisePreview> _dayPreviews = [];
    private WorkoutItem? _featuredWorkout;
    // Keeps a week the user tapped across reloads; until then the first week with training wins,
    // so a plan whose sessions start in Week 2 never opens on an empty Week 1.
    private bool _hasUserChosenWeek;
    [ObservableProperty]
    private string _featuredWorkoutActionText =
        UiTextCatalog.Get("Dashboard_Workout_StartWorkout");
    [ObservableProperty] private bool _featuredWorkoutHasAction;
    [ObservableProperty] private bool _featuredWorkoutIsEditAction;
    [ObservableProperty] private bool _featuredWorkoutIsRestDay = true;
    // The shortcut card repeats the featured card's Resume action when both show the same workout.
    [ObservableProperty] private bool _showInProgressBanner;

    [ObservableProperty]
    private Color _featuredWorkoutActivityBackground =
        WorkoutPresentationPalette.Background("STRENGTH");

    [ObservableProperty] private ObservableCollection<WorkoutActivitySection> _featuredWorkoutActivitySections = [];

    [ObservableProperty]
    private Color _featuredWorkoutActivityTextColor =
        WorkoutPresentationPalette.Text("STRENGTH");

    [ObservableProperty]
    private string _featuredWorkoutBadgeText =
        UiTextCatalog.Get("Dashboard_Workout_TodayRecovery");
    [ObservableProperty]
    private string _featuredWorkoutDurationText =
        UiTextCatalog.Get("Dashboard_Workout_Flexible");
    [ObservableProperty] private ObservableCollection<string> _featuredWorkoutExercisePreviews = [];
    [ObservableProperty] private string _featuredWorkoutExercisesCount = "0";
    [ObservableProperty] private bool _featuredWorkoutHasMultipleActivities;
    [ObservableProperty]
    private string _featuredWorkoutIntensity =
        UiTextCatalog.Get("Dashboard_Workout_IntensityLight");
    [ObservableProperty]
    private string _featuredWorkoutSubtitle =
        UiTextCatalog.Get("Dashboard_Workout_RecoverySubtitle");
    // C2: the rest-day copy is authored by the server; the client never substitutes its own.
    [ObservableProperty] private string _featuredWorkoutTitle = string.Empty;
    [ObservableProperty] private ObservableCollection<FilterChipItem> _filters = new();

    // The week picker uses the same chip item and the same shared card selection state as the
    // filters below it, so the screen has one selection language instead of two.
    [ObservableProperty] private ObservableCollection<FilterChipItem> _weeks = new();

    [ObservableProperty] private bool _hasActiveInjuries;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(InjuryBannerTitle))]
    private string _injuryBannerSummary = string.Empty;

    /// <summary>What the plan looks after, "Looking after: knee". Text the app does not recognise is shown as it came.</summary>
    public string InjuryBannerTitle => InjurySummaryText.Places(InjuryBannerSummary, UiTextCatalog.TranslateRuntimeText) is { Length: > 0 } places
        ? UiTextCatalog.Format("Workout_Injury_LookingAfterFormat", places)
        : UiTextCatalog.TranslateRuntimeText(InjuryBannerSummary);

    /// <summary>How much of the plan the injury changes: only the exercises that load the place are left out.</summary>
    public string InjuryBannerDetail => HasBlockedExercises
        ? UiTextCatalog.FormatPlural("Workout_Injury_LeftOut", BlockedExerciseNames.Count)
        : UiTextCatalog.Get("Workout_Injury_NothingLeftOut");
    private InjuryLogViewModel? _injuryLogVm;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsPageLoading))]
    private bool _isBusy;

    [ObservableProperty] private bool _isInjuryBannerExpanded;

    [ObservableProperty] private bool _isInjuryModalVisible;
    [ObservableProperty] private bool _isLoadError;
    [ObservableProperty] private bool _isRefreshing;
    [ObservableProperty] private ObservableCollection<string> _rehabExerciseNames = new();
    [ObservableProperty] private ObservableCollection<ScheduleDayItem> _scheduleDays = [];
    [ObservableProperty] private ScheduleDayItem? _selectedScheduleDay;
    [ObservableProperty] private int _selectedWeekIndex;
    [ObservableProperty] private bool _hasPlannedSessions;
    [ObservableProperty] private bool _hasCompletedTodaySession;
    [ObservableProperty] private bool _hasPendingReviewFlags;

    [ObservableProperty] private string _weekTitle = "This week's plan";
    [ObservableProperty] private ObservableCollection<WorkoutItem> _workouts = new();
    [ObservableProperty] private ObservableCollection<WorkoutDayGroup> _workoutDayGroups = new();

    [ObservableProperty] private bool _isRescheduleModalVisible;
    [ObservableProperty] private bool _isRescheduleBusy;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasRescheduleStatusMessage))]
    private string _rescheduleStatusMessage = string.Empty;
    /// <summary>True when a reschedule status is shown.</summary>
    public bool HasRescheduleStatusMessage => !string.IsNullOrWhiteSpace(RescheduleStatusMessage);
    [ObservableProperty] private WorkoutItem? _reschedulingWorkout;
    [ObservableProperty] private string _reschedulingWorkoutTitle = string.Empty;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAvailableRescheduleDates), nameof(CanConfirmReschedule),
        nameof(RescheduleWeekText))]
    private ObservableCollection<RescheduleDateOption> _availableRescheduleDates = [];
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanConfirmReschedule))]
    private RescheduleDateOption? _selectedRescheduleDate;
    /// <summary>True when there are dates to reschedule to.</summary>
    public bool HasAvailableRescheduleDates => AvailableRescheduleDates.Count > 0;
    /// <summary>True when the reschedule can be confirmed.</summary>
    public bool CanConfirmReschedule => SelectedRescheduleDate is { IsAvailable: true } && !IsRescheduleBusy;

    /// <summary>Takes the use cases and the navigation callbacks.</summary>
    public WorkoutViewModel(
        IWorkoutOverviewUseCase overview,
        IWorkoutInjuryUseCase injuries,
        Func<string, Task>? navigateAsync = null,
        Func<int, Task>? openWorkoutSessionAsync = null,
        IStrengthStyleOfferClient? styleOffers = null,
        Func<StrengthStyleOfferDto, Task<WorkoutActivityDto?>>? chooseStyleAsync = null,
        Func<WorkoutActivityDto, Task>? openStylePreviewAsync = null,
        IWorkoutSessionActionUseCase? sessionActions = null,
        Func<Guid, Task>? openCompletedWorkoutAsync = null,
        AdaptivePhaseContext? phaseContext = null,
        IRollingPlanGateway? rollingGateway = null,
        Func<CancellationToken, Task<Guid?>>? rollingAccountIdProvider = null,
        Func<RollingPlanGatewayContext>? rollingContextProvider = null,
        ReadyWorkoutStateTracker? readyWorkoutTracker = null,
        WorkoutStartIntent? startIntent = null,
        CachedScreen<WorkoutOverviewResponse>? overviewScreen = null,
        CachedScreen<WorkoutAdvisoryCopy>? advisoryScreen = null, WorkoutSessionCopies? sessionCopies = null,
        Func<Guid, Task<ActiveWorkoutSessionSnapshot?>>? readSessionAsync = null)
    {
        _startIntent = startIntent ?? new WorkoutStartIntent();
        _overviewScreen = overviewScreen;
        _advisoryScreen = advisoryScreen;
        _sessionCopies = sessionCopies;
        if (sessionCopies is not null) sessionCopies.ActiveChanged += NotifyReadyPresentation;
        _overview = overview;
        _rollingGateway = rollingGateway;
        _rollingAccountIdProvider = rollingAccountIdProvider;
        _rollingContextProvider = rollingContextProvider;
        _readyWorkoutTracker = readyWorkoutTracker ??
            (rollingGateway is not null && rollingAccountIdProvider is not null
                ? new ReadyWorkoutStateTracker(rollingGateway, rollingAccountIdProvider, rollingContextProvider)
                : null);
        _ownsReadyWorkoutTracker = readyWorkoutTracker is null && _readyWorkoutTracker is not null;
        _injuries = injuries;
        _styleOffers = styleOffers;
        _chooseStyleAsync = chooseStyleAsync;
        _openStylePreviewAsync = openStylePreviewAsync;
        _navigateAsync = navigateAsync ?? (_ => Task.CompletedTask);
        _openWorkoutSessionAsync = openWorkoutSessionAsync ?? (_ => Task.CompletedTask);
        _sessionActions = sessionActions;
        _readSessionAsync = readSessionAsync;
        _openCompletedWorkoutAsync = openCompletedWorkoutAsync;
        _phaseContext = phaseContext;
        if (_phaseContext is not null)
            _phaseContext.Changed += OnPhaseContextChanged;
        LoadDataCommand = new AsyncRelayCommand(LoadCurrentDataAsync);
        RefreshCommand = new AsyncRelayCommand(RefreshAsync);
        RetryOverviewCommand = new AsyncRelayCommand(() => LoadOverviewAsync(_loadGate.Revision));
        EmptyWorkoutsActionCommand = new AsyncRelayCommand(HandleEmptyWorkoutsActionAsync, CanUseEmptyWorkoutsAction);
        GeneratePlanCommand = new AsyncRelayCommand(GeneratePlanAsync, () => !IsBusy);
        OpenHistoryCommand = new AsyncRelayCommand(OpenHistoryAsync);
        ResumeInProgressWorkoutCommand = new AsyncRelayCommand(ResumeInProgressWorkoutAsync);
        InspectWorkoutCommand = new AsyncRelayCommand<WorkoutItem>(InspectWorkoutAsync, AsyncRelayCommandOptions.AllowConcurrentExecutions);
        OpenWorkoutCommand = new AsyncRelayCommand<WorkoutItem>(workout => OpenWorkoutAsync(workout));
        ToggleSessionOptionalCommand = new AsyncRelayCommand<WorkoutItem>(ToggleSessionOptionalAsync);
        ToggleEasierAlternativeCommand = new AsyncRelayCommand<WorkoutItem>(ToggleEasierAlternativeAsync);
        SelectFilterCommand = new RelayCommand<FilterChipItem>(item =>
        {
            SelectFilter(item);
            AgendaFilterChanged?.Invoke();
        });
        StartFeaturedWorkoutCommand = new AsyncRelayCommand(OpenFeaturedWorkoutAsync);
        ReadyPrimaryCommand = new AsyncRelayCommand(ExecuteReadyPrimaryAsync);
        SelectWeekCommand = new RelayCommand<int>(weekIndex =>
        {
            _hasUserChosenWeek = true;
            SelectWeek(weekIndex);
        });
        SelectWeekChipCommand = new RelayCommand<FilterChipItem>(chip =>
        {
            _hasUserChosenWeek = true;
            SelectWeekChip(chip);
            AgendaFilterChanged?.Invoke();
        });
        SelectScheduleDayCommand = new RelayCommand<ScheduleDayItem>(day =>
        {
            _hasUserChosenWeek = true;
            SelectScheduleDay(day);
            if (day is not null)
                AgendaDaySelected?.Invoke(day);
        });
        ToggleInjuryBannerCommand = new RelayCommand(() => IsInjuryBannerExpanded = !IsInjuryBannerExpanded);
        NavigateToInjuryLogCommand = new AsyncRelayCommand(OpenInjuryModalAsync);
        StartRescheduleCommand = new RelayCommand<WorkoutItem>(StartReschedule);
        SelectRescheduleDateCommand = new RelayCommand<RescheduleDateOption>(SelectRescheduleDate);
        ConfirmRescheduleCommand = new AsyncRelayCommand(ConfirmRescheduleAsync, () => CanConfirmReschedule);
        CloseRescheduleModalCommand = new RelayCommand(CloseRescheduleModal);
        Filters = new ObservableCollection<FilterChipItem>
        {
            new() { Column = 0, Tag = WorkoutListFilterRule.AllTag, Label = UiTextCatalog.Get("Workout_Filter_All"), IsSelected = true },
            new() { Column = 1, Tag = WorkoutListFilterRule.StrengthTag, Label = UiTextCatalog.Get("Workout_Filter_Strength") },
            new() { Column = 2, Tag = WorkoutListFilterRule.CardioTag, Label = UiTextCatalog.Get("Workout_Filter_Cardio") },
            new() { Column = 3, Tag = WorkoutListFilterRule.RecoveryTag, Label = UiTextCatalog.Get("Workout_Filter_Recovery") }
        };
        Weeks = new ObservableCollection<FilterChipItem>
        {
            new() { Column = 0, Index = FirstWeekIndex, Label = UiTextCatalog.Get("Workout_Page_Week1"), IsSelected = true },
            new() { Column = 1, Index = FirstWeekIndex + 1, Label = UiTextCatalog.Get("Workout_Page_Week2") },
            new() { Column = 2, Index = FirstWeekIndex + 2, Label = UiTextCatalog.Get("Workout_Page_Week3") },
            new() { Column = 3, Index = FirstWeekIndex + 3, Label = UiTextCatalog.Get("Workout_Page_Week4") }
        };
        var initialWeekStart = DateTime.Today.AddDays(-(((int)DateTime.Today.DayOfWeek + 6) % 7));
        _datedSchedule = Enumerable.Range(0, 7).Select(offset =>
        {
            var date = initialWeekStart.AddDays(offset);
            var isToday = date.Date == DateTime.Today.Date;
            return new ScheduleDayItem
            {
                Date = date,
                WeekIndex = FirstWeekIndex,
                DayLabel = FormatDayLabel(date.DayOfWeek),
                WorkoutTag = "REST",
                WorkoutTitle = string.Empty,
                Sessions = [new ScheduleSessionChip(0, "REST", WorkoutPresentationPalette.Background("REST"), false, 1, string.Empty, false)],
                IsToday = isToday,
                IsRestDay = true,
                IsSelected = isToday,
                AccentColor = WorkoutPresentationPalette.Background("REST"),
                AccentTextColor = WorkoutPresentationPalette.Text("REST")
            };
        }).ToArray();
        ScheduleDays = new ObservableCollection<ScheduleDayItem>(_datedSchedule);
    }

    /// <summary>Marks the chip for the selected week, so the strip and the schedule cannot disagree.</summary>
    private void SyncWeekChips(int weekIndex)
    {
        foreach (var week in Weeks)
            week.IsSelected = week.Index == weekIndex;
    }

    /// <summary>True when injuries block exercises.</summary>
    public bool HasBlockedExercises => BlockedExerciseNames.Count > 0;
    /// <summary>True when rehab exercises are listed.</summary>
    public bool HasRehabExercises => RehabExerciseNames.Count > 0;
    /// <summary>True when injuries block cardio.</summary>
    public bool HasBlockedCardio => BlockedCardioNames.Count > 0;
    /// <summary>True when phase styling is visible for the signed-in account.</summary>
    public bool IsPhaseVisible => _phaseContext is null || (!_phaseContext.IsHidden && _phaseContext.HasKnownPhase);
    /// <summary>False while the phase is unknown, which the card shows as no phase rather than as an empty label.</summary>
    public bool HasKnownCyclePhase => !string.IsNullOrWhiteSpace(CurrentPhaseName) &&
                                      !CurrentPhaseName.Equals("Unknown", StringComparison.OrdinalIgnoreCase);

    /// <summary>Refreshes the phase guidance when the name changes.</summary>
    partial void OnCurrentPhaseNameChanged(string value)
    {
        OnPropertyChanged(nameof(HasKnownCyclePhase));
    }

    /// <summary>Applies the visible phase state, keeping the phase label hidden while private or unknown.</summary>
    private void ApplyPhaseVisibility()
    {
        CurrentPhaseName = _phaseContext is null ? _summaryPhaseName
            : IsPhaseVisible ? _phaseContext.CurrentPhase.ToString() : string.Empty;
        OnPropertyChanged(nameof(IsPhaseVisible));
    }

    private void OnPhaseContextChanged(object? sender, EventArgs e) => ApplyPhaseVisibility();

    /// <summary>True when the tab bar is shown.</summary>
    public bool IsTabBarVisible => !IsInjuryModalVisible && !IsRescheduleModalVisible;

    /// <summary>Refreshes the tab bar when the injury modal opens.</summary>
    partial void OnIsInjuryModalVisibleChanged(bool value) =>
        OnPropertyChanged(nameof(IsTabBarVisible));

    /// <summary>Refreshes the tab bar when the reschedule modal opens.</summary>
    partial void OnIsRescheduleModalVisibleChanged(bool value) =>
        OnPropertyChanged(nameof(IsTabBarVisible));

    /// <summary>Refreshes the resume state when the in-progress workout changes.</summary>
    partial void OnInProgressWorkoutChanged(WorkoutListEntry? value) =>
        ApplyFeaturedWorkout(SelectedScheduleDay);

    /// <summary>The injury log this page shares, created once with a callback that refreshes the plan after an injury</summary>
    /// changes.</summary>
    public InjuryLogViewModel InjuryLogVm
    {
        get
        {
            var accountRevision = _accountRevision;
            return _injuryLogVm ??= new InjuryLogViewModel(_injuries, () => Task.CompletedTask,
                () => accountRevision == _accountRevision ? RefreshAfterInjuryChangeAsync() : Task.CompletedTask);
        }
    }

    /// <summary>True when no plan is active.</summary>
    public bool HasNoPlan => string.IsNullOrEmpty(ActivePlanName);
    /// <summary>True when a workout is in progress.</summary>
    public bool HasInProgressWorkout => InProgressWorkout is { IsInProgress: true, WorkoutDayId: > MissingWorkoutDayId };
    /// <summary>The ready workout supersedes the legacy no-plan prompt and optional generation prompts.</summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1822", Justification = "Bound view-model property.")]
    public bool ShowNoPlanPrompt => false;
    /// <summary>True once the shared ready state has a decision to present.</summary>
    public bool HasReadyWorkout => ReadyWorkout.Kind != ReadyWorkoutKind.Preparing;
    /// <summary>The legacy featured card is only used when no rolling ready state is available.</summary>
    public bool ShowLegacyFeaturedCard => _readyWorkoutTracker is null && HasLoadedOverview;
    public bool HasTrainContent => HasReadyWorkout || HasLoadedOverview;
    private bool IsPendingSession => ReadyWorkout.PendingWriteId.HasValue && ReadyWorkout.CanStart;
    private bool IsCachedSession => ReadyWorkout.IsOffline && (ReadyWorkout.CanStart || ReadyWorkout.CanResume);
    /// <summary>The localized status line for the ready state.</summary>
    /// <summary>A workout in progress says how far it is. Its pending write is only the running clock, so nothing is
    /// waiting to be sent.</summary>
    private string InProgressText => WorkoutSessionCopies.ProgressText(_sessionCopies?.Progress(ReadyWorkout.ActiveSessionId));
    public string ReadyStatusText => IsPendingSession ? UiTextCatalog.Get("Workout_Ready_PendingSync") : ReadyWorkout.CanResume && !ReadyWorkout.IsOffline
        ? InProgressText : IsCachedSession
        ? UiTextCatalog.Get("Workout_Ready_CachedOffline")
        : ReadyWorkout.IsOffline && ReadyWorkout.Kind is ReadyWorkoutKind.Rest or ReadyWorkoutKind.Completed or ReadyWorkoutKind.Unscheduled
            ? UiTextCatalog.Format("Workout_Ready_OfflineStatus", ReadyWorkout.StatusText)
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
    private WorkoutItem? ReadyMatchedWorkout
    {
        get
        {
            if (HasOverviewError) return null;
            if (ReadyWorkout.BoundDayId is int selected)
            {
                var matches = _allWorkouts.Where(item => item.WorkoutDayId == selected).Take(2).ToArray();
                return matches.Length == 1 ? matches[0] : null;
            }
            var occurrence = ReadyOccurrence;
            if (occurrence is not null)
            {
                var date = occurrence.LocalDate;
                var day = _datedSchedule.FirstOrDefault(item => DateOnly.FromDateTime(item.Date) == date)
                          ?? _datedSchedule.FirstOrDefault(item => item.IsToday);
                if (day is not null)
                {
                    var ids = day.SessionWorkoutDayIds.Count > 0
                        ? day.SessionWorkoutDayIds
                        : [day.WorkoutDayId];
                    var match = _allWorkouts.FirstOrDefault(item =>
                                    ids.Contains(item.WorkoutDayId) && !item.IsRestDay && !item.IsCompleted)
                                ?? _allWorkouts.FirstOrDefault(item => ids.Contains(item.WorkoutDayId));
                    if (match is not null) return match;
                }
            }
            var todayDay = _datedSchedule.FirstOrDefault(item => item.IsToday);
            if (todayDay is not null)
            {
                var todayIds = todayDay.SessionWorkoutDayIds.Count > 0
                    ? todayDay.SessionWorkoutDayIds
                    : [todayDay.WorkoutDayId];
                var todayMatch = _allWorkouts.FirstOrDefault(item =>
                    todayIds.Contains(item.WorkoutDayId) && !item.IsRestDay && !item.IsCompleted);
                if (todayMatch is not null) return todayMatch;
            }
            return _allWorkouts.FirstOrDefault(item => !item.IsRestDay && !item.IsCompleted)
                   ?? _allWorkouts.FirstOrDefault(item => item.IsRestDay);
        }
    }
    private WorkoutDayExercisePreview? ReadyPreview => ReadyMatchedWorkout is { } workout
        ? _dayPreviews.FirstOrDefault(preview => preview.WorkoutDayId == workout.WorkoutDayId)
        : null;
    /// <summary>The session title for the active ready decision.</summary>
    public string ReadySessionTitle
    {
        get
        {
            if (ReadyWorkout.Kind == ReadyWorkoutKind.FirstSetup)
                return UiTextCatalog.Get(FirstSetupCopy.TitleKey(ReadyWorkout.Setup));
            if (ReadyWorkout.Kind == ReadyWorkoutKind.Rest)
                return ReadyMatchedWorkout?.Title ?? UiTextCatalog.Get("Dashboard_Workout_RestDay");
            // A blocked state is not a rest day, so it never borrows the rest day's name.
            return (ReadyIsCaution && ReadyMatchedWorkout is { IsRestDay: true } ? null : ReadyMatchedWorkout?.Title)
                   ?? (ReadyWorkout.Kind is ReadyWorkoutKind.NoFit or ReadyWorkoutKind.SafetyBlocked or
                       ReadyWorkoutKind.ServiceFailure or ReadyWorkoutKind.UnverifiedOffline or
                       ReadyWorkoutKind.Unscheduled
                       ? string.Empty
                       : UiTextCatalog.Get("Workout_Page_PlaceholderTitle"));
        }
    }
    /// <summary>The session emphasis, from the overview's details or activity label.</summary>
    public string ReadyEmphasisText => ReadyMatchedWorkout is { } workout
        ? (!string.IsNullOrWhiteSpace(workout.DetailsText)
            ? workout.DetailsText
            : LocalizedActivityTag(workout.Tag))
        : string.Empty;
    /// <summary>The engine's duration estimate.</summary>
    public string ReadyEstimateText => ReadyMatchedWorkout?.Duration ?? string.Empty;
    /// <summary>The movement total formatted with its label.</summary>
    public string ReadyMovementsText => ReadyMatchedWorkout is { ExerciseCount: > 0 } workout
        ? $"{UiTextCatalog.Get("Dashboard_Workout_CountExercises")}: {workout.ExerciseCount.ToString(CultureInfo.CurrentCulture)}"
        : string.Empty;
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
    /// <summary>The first movement in the ready session.</summary>
    public string ReadyFirstMovementText
    {
        get
        {
            var preview = ReadyPreview;
            if (preview is null) return string.Empty;
            return preview.Names.Count > 0
                ? preview.Names[0]
                : preview.Activities.Count > 0 ? preview.Activities[0].Title : string.Empty;
        }
    }
    /// <summary>True when there is a first movement to show.</summary>
    public bool HasReadyFirstMovement => !string.IsNullOrWhiteSpace(ReadyFirstMovementText);
    /// <summary>The label for the ready card's primary action.</summary>
    public string ReadyPrimaryActionText
    {
        get
        {
            var state = ReadyWorkout;
            if (IsCachedSession || IsPendingSession) return UiTextCatalog.Get("Dashboard_Shared_Retry");
            if (state.Kind == ReadyWorkoutKind.Preparing) return string.Empty;
            if (state.Kind == ReadyWorkoutKind.Rest) return string.Empty;
            if (state.Kind == ReadyWorkoutKind.Completed ||
                string.Equals(state.PrimaryAction, "ViewHistory", StringComparison.OrdinalIgnoreCase))
                return UiTextCatalog.Get("Workout_Featured_ViewHistory");
            if (state.CanResume || string.Equals(state.PrimaryAction, "ResumeSession", StringComparison.OrdinalIgnoreCase))
                return WorkoutSessionCopies.ResumeText(_sessionCopies?.Progress(state.ActiveSessionId));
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
    /// <summary>True when the ready state is a warning or blocked state.</summary>
    public bool ReadyIsCaution => ReadyWorkout.Kind is ReadyWorkoutKind.NoFit or ReadyWorkoutKind.SafetyBlocked
        or ReadyWorkoutKind.ServiceFailure or ReadyWorkoutKind.UnverifiedOffline or ReadyWorkoutKind.PendingSync;
    [ObservableProperty] private string _statusMessage = string.Empty;

    /// <summary>True when the schedule has days.</summary>
    public bool HasScheduleDays => _hasLoadedOverview && ScheduleDays.Count > 0;
    /// <summary>
    /// A plan always offers its weeks. The chip row must not follow the selected week's days: a
    /// week without dated days would hide the only control that leads back to a week with sessions.
    /// </summary>
    public bool HasPlanWeeks => _hasLoadedOverview && !HasNoPlan;
    /// <summary>True when the plan has no scheduled days.</summary>
    public bool HasNoScheduleDays => _hasLoadedOverview && !HasOverviewError && !IsLoadError && !HasNoPlan && !HasScheduleDays;
    /// <summary>True when the week has workouts.</summary>
    public bool HasWorkouts => Workouts.Count > 0;
    /// <summary>True when the week has no workouts.</summary>
    public bool HasNoWorkouts => _hasLoadedOverview && !HasOverviewError && !IsLoadError && Workouts.Count == 0;
    /// <summary>
    /// The empty card is a full page-flow overlay: the collection is hidden while it is shown, so
    /// VoiceOver reads one surface and the week and filter chips remain the way out.
    /// </summary>
    public bool ShowEmptyWorkouts => _hasLoadedOverview && HasNoWorkouts && !ShowNoPlanPrompt && !HasNoPlan &&
        (!HasReadyWorkout || _hasUserChosenWeek || Filters.Any(f => f.IsSelected && f.Tag != WorkoutListFilterRule.AllTag));
    /// <summary>True when the agenda collection owns the content slot; hidden under the no-plan and empty overlays so
    /// its nodes are not exposed to accessibility while another surface owns the screen.</summary>
    public bool ShowWorkoutAgenda => !ShowNoPlanPrompt && !ShowEmptyWorkouts;
    /// <summary>True when the selected week exists but contains only rest days on the All filter.</summary>
    private bool IsRestOnlyWeekSelected
    {
        get
        {
            if (!_hasLoadedOverview || HasNoPlan ||
                !Filters.Any(filter => filter.IsSelected && filter.Tag == WorkoutListFilterRule.AllTag))
                return false;

            var weekDays = _datedSchedule.Where(day => day.WeekIndex == SelectedWeekIndex).ToArray();
            return weekDays.Length > 0 && weekDays.All(day => day.IsRestDay);
        }
    }
    /// <summary>The plan's name, or the no-plan wording when the user has none yet.</summary>
    public string ActivePlanTitle => ActivePlanName ?? "No active plan";

    /// <summary>The selected week in one line, falling back to the empty-week wording before anything is loaded.</summary>
    public string PlanSummaryText => _lastOverview is null
        ? UiTextCatalog.Get("Workout_Page_PlanSummaryNoSessions")
        : FormatPlanSummary(_lastOverview, SelectedWeekIndex);

    /// <summary>
    /// The overview's week in one localized line. The infrastructure formatter builds English
    /// grammar, which the catalog can only partially replace; counting here keeps every part of the
    /// sentence in the user's language and gives the parts one separator.
    /// </summary>
    private static string FormatPlanSummary(WorkoutOverviewResponse overview, int weekIndex)
    {
        var weekSchedule = overview.Schedule.Where(day => day.WeekIndex == weekIndex).ToArray();
        var scheduleIds = weekSchedule.Where(day => !day.IsRestDay)
            .Select(day => day.WorkoutDayId)
            .ToHashSet();
        var weekWorkouts = weekSchedule.Length > 0
            ? overview.Workouts.Where(workout => scheduleIds.Contains(workout.WorkoutDayId)).ToArray()
            : overview.Workouts.ToArray();

        var trainingDays = weekSchedule.Length > 0
            ? weekSchedule.Count(day => !day.IsRestDay)
            : weekWorkouts.Where(workout => !workout.IsRestDay)
                .Select(workout => workout.DayLabel)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Count();
        if (trainingDays == 0)
            return UiTextCatalog.Get("Workout_Page_PlanSummaryNoSessions");

        var restDays = weekSchedule.Length > 0
            ? weekSchedule.Count(day => day.IsRestDay)
            : weekWorkouts.Where(workout => workout.IsRestDay)
                .Select(workout => workout.DayLabel)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Count();
        var activities = weekWorkouts.Where(workout => !workout.IsRestDay)
            .Sum(workout => workout.ActivityCount);

        var parts = new List<string>
        {
            UiTextCatalog.FormatPlural("Workout_Page_PlanSummaryTrainingDays", trainingDays),
            UiTextCatalog.FormatPlural("Workout_Page_PlanSummaryRestDays", restDays)
        };
        if (activities > trainingDays)
            parts.Add(UiTextCatalog.FormatPlural("Workout_Page_PlanSummaryActivities", activities));

        return string.Join(" · ", parts);
    }

    /// <summary>Heading for the empty list, which differs between having no plan at all and having filtered everything</summary>
    /// out of a plan that exists.</summary>
    public string EmptyWorkoutsTitle => HasNoPlan
        ? "Workout_Generation_PromptNoPlanTitle"
        : IsRestOnlyWeekSelected
            ? "Workout_Page_EmptyWeekTitle"
            : "Workout_Page_EmptyFilterTitle";

    /// <summary>The matching body for those cases.</summary>
    public string EmptyWorkoutsSubtitle => HasNoPlan
        ? "Workout_Generation_PromptNoPlanSubtitle"
        : IsRestOnlyWeekSelected
            ? "Workout_Page_EmptyWeekSubtitle"
            : "Workout_Page_EmptyFilterSubtitle";

    /// <summary>The empty list's button: create a plan, or clear the filter.</summary>
    public string EmptyWorkoutsButtonText => HasNoPlan
        ? "Workout_Generation_PromptGeneratePlanButton"
        : "Workout_Page_EmptyFilterShowAll";
    /// <summary>
    /// A no-plan state offers plan creation, and a filtered empty state offers “Show all”. When All
    /// is already selected, the week itself is empty; the week chips are the escape, so the no-op
    /// button is hidden rather than offered.
    /// </summary>
    public bool EmptyWorkoutsButtonVisible => HasNoPlan ||
        Filters.Any(filter => filter.IsSelected && filter.Tag != WorkoutListFilterRule.AllTag);

    /// <summary>Runs the empty state's action.</summary>
    public AsyncRelayCommand EmptyWorkoutsActionCommand { get; }
    /// <summary>Opens the plan generation.</summary>
    public AsyncRelayCommand GeneratePlanCommand { get; }
    /// <summary>Opens the workout history.</summary>
    public AsyncRelayCommand OpenHistoryCommand { get; }
    /// <summary>Resumes the workout in progress.</summary>
    public AsyncRelayCommand ResumeInProgressWorkoutCommand { get; }
    /// <summary>Opens a workout day.</summary>
    public AsyncRelayCommand<WorkoutItem> OpenWorkoutCommand { get; }
    /// <summary>Expands the exact tapped day without entering the session workflow.</summary>
    public AsyncRelayCommand<WorkoutItem> InspectWorkoutCommand { get; }
    /// <summary>Marks a session optional or required.</summary>
    public AsyncRelayCommand<WorkoutItem> ToggleSessionOptionalCommand { get; }
    /// <summary>Marks a session as an easier alternative.</summary>
    public AsyncRelayCommand<WorkoutItem> ToggleEasierAlternativeCommand { get; }
    /// <summary>Selects a filter chip.</summary>
    public RelayCommand<FilterChipItem> SelectFilterCommand { get; }
    /// <summary>Starts the featured workout.</summary>
    public AsyncRelayCommand StartFeaturedWorkoutCommand { get; }
    /// <summary>Runs the ready workout's primary action.</summary>
    public AsyncRelayCommand ReadyPrimaryCommand { get; }
    /// <summary>Selects a week.</summary>
    public RelayCommand<int> SelectWeekCommand { get; }
    /// <summary>Selects a week chip.</summary>
    public RelayCommand<FilterChipItem> SelectWeekChipCommand { get; }
    /// <summary>Selects a schedule day.</summary>
    public RelayCommand<ScheduleDayItem> SelectScheduleDayCommand { get; }
    /// <summary>Raised after a filter or week change, so the page can keep the grouped agenda in view.</summary>
    public event Action? AgendaFilterChanged;
    /// <summary>Raised after the strip selects a day, so the page can reveal that day's group.</summary>
    public event Action<ScheduleDayItem>? AgendaDaySelected;
    /// <summary>Shows or hides the injury banner.</summary>
    public RelayCommand ToggleInjuryBannerCommand { get; }
    /// <summary>Opens the injury log.</summary>
    public AsyncRelayCommand NavigateToInjuryLogCommand { get; }
    /// <summary>Starts rescheduling a workout.</summary>
    public RelayCommand<WorkoutItem> StartRescheduleCommand { get; }
    /// <summary>Selects the date to reschedule to.</summary>
    public RelayCommand<RescheduleDateOption> SelectRescheduleDateCommand { get; }
    /// <summary>Confirms the reschedule.</summary>
    public AsyncRelayCommand ConfirmRescheduleCommand { get; }
    /// <summary>Closes the reschedule modal.</summary>
    public RelayCommand CloseRescheduleModalCommand { get; }

    private bool _disposed;

    /// <summary>Releases the view model's subscriptions.</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_phaseContext is not null)
            _phaseContext.Changed -= OnPhaseContextChanged;
        if (_ownsReadyWorkoutTracker) _readyWorkoutTracker?.Dispose();
        _injuryLogVm?.Dispose();
        _loadGate.Dispose();
        GC.SuppressFinalize(this);
    }

    /// <summary>Loads the overview.</summary>
    public AsyncRelayCommand LoadDataCommand { get; }
    /// <summary>Reloads the overview.</summary>
    public AsyncRelayCommand RefreshCommand { get; }
    /// <summary>Retry week details without changing the current Ready decision.</summary>
    public AsyncRelayCommand RetryOverviewCommand { get; }
    // The spinner shows only while a load is actually running. A stale plan is refreshed on the next appearance;
    // showing a spinner for staleness alone could stay on screen when no reload starts (F04).
    /// <summary>True while the page loads.</summary>
    public bool IsPageLoading => AppPageLoadGate.IsLoading(IsBusy, HasTrainContent);

    /// <summary>True once there is an overview to display.</summary>
    public bool HasLoadedOverview => _hasLoadedOverview;

    /// <summary>Opens the injury modal.</summary>
    [RelayCommand]
    private async Task OpenInjuryModalAsync()
    {
        await InjuryLogVm.OpenModalAsync(() => IsInjuryModalVisible = true);
    }

    /// <summary>Closes the injury modal.</summary>
    [RelayCommand]
    private void CloseInjuryModal()
    {
        _injuryLogVm?.ResetForm();
        IsInjuryModalVisible = false;
    }

    /// <summary>Refreshes the overview after an injury change.</summary>
    private Task RefreshAfterInjuryChangeAsync() =>
        _loadGate.RefreshAfterInjuryChangeAsync(
            InjuryLogVm.HasActiveInjuries,
            hasActiveInjuries => HasActiveInjuries = hasActiveInjuries,
            LoadDataCoreAsync,
            this);

    /// <summary>Pull-to-refresh, ignored while the page is already loading so the refresh spinner cannot spin forever.</summary>
    private async Task RefreshAsync()
    {
        if (IsBusy)
        {
            IsRefreshing = false;
            return;
        }

        try
        {
            await _loadGate.RunAsync(LoadDataCoreAsync, this, true);
        }
        finally
        {
            IsRefreshing = false;
        }
    }

    /// <summary>Marks the data stale so the next appearance reloads it.</summary>
    public void Invalidate()
    {
        _loadGate.MarkStale(discardLoadedState: false);
    }

    /// <summary>Clears the previous account's workout data before another account can open the tab.</summary>
    internal void ResetForAccountChange()
    {
        _accountRevision++;
        _completedSessionIds.Clear();
        _completedOn.Clear();
        _doneSummaries.Clear();
        _completedWorkoutNavigationRevision++;
        _loadGate.MarkStale(discardLoadedState: true);
        _planChangeFlow = null;
        _movingOccurrenceId = null;
        IsReplacementReviewVisible = false;
        PlanChangeMessage = string.Empty;
        _lastOverview = null;
        _hasLoadedOverview = false;
        _overviewScreen?.Reset();
        _advisoryScreen?.Reset();
        _sessionCopies?.Reset();
        _advisoriesFromCopy = false;
        HasOverviewError = false;
        _allWorkouts = [];
        _datedSchedule = [];
        _dayPreviews = [];
        SelectedScheduleDay = null;
        InProgressWorkout = null;
        ActivePlanName = null;
        _readyWorkoutTracker?.ResetForAccountChange();
        _rollingPlanVersion = null;
        _rollingEvidenceFingerprint = null;
        ReadyWorkout = ReadyWorkoutState.Preparing();
        RollingOutcome = string.Empty;
        RollingNextAction = string.Empty;
        RollingStatusText = string.Empty;
        RollingPlanId = null;
        RollingPendingWriteId = null;
        _summaryPhaseName = string.Empty;
        CurrentPhaseName = string.Empty;
        StatusMessage = string.Empty;
        IsLoadError = false;
        IsRefreshing = false;
        IsRescheduleModalVisible = false;
        ReschedulingWorkout = null;
        ReschedulingWorkoutTitle = string.Empty;
        RescheduleStatusMessage = string.Empty;
        AvailableRescheduleDates = [];
        SelectedRescheduleDate = null;
        IsInjuryModalVisible = false;
        IsInjuryBannerExpanded = false;
        _injuryLogVm?.InvalidateForAccountChange();
        _injuryLogVm = null;
        HasActiveInjuries = false;
        InjuryBannerSummary = string.Empty;
        BlockedExerciseNames = [];
        RehabExerciseNames = [];
        BlockedCardioNames = [];
        NotifyInjuryBannerProperties();
        _styleOffer = null;
        HasStrengthStyleOffer = false;
        StyleOfferMessage = null;
        _hasUserChosenWeek = false;
        SelectWeek(FirstWeekIndex);
        OnPropertyChanged(nameof(IsPageLoading));
        OnPropertyChanged(nameof(HasLoadedOverview));
    }

    /// <summary>Loads the page, and once more when the data was marked stale while the load was running: the page that is
    /// being left does that after Train has already started to read.</summary>
    private async Task LoadCurrentDataAsync()
    {
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var revision = _loadGate.Revision;
            await _loadGate.RunAsync(LoadDataCoreAsync, this);
            if (revision == _loadGate.Revision) return;
        }
    }

    /// <summary>The load: overview, injury impact and style offer, restoring the week the user was looking at.</summary>
    private async Task LoadDataCoreAsync()
    {
        var revision = _loadGate.Revision;
        IsBusy = true;
        var loadStarted = Stopwatch.GetTimestamp();
        try
        {
            await Task.WhenAll(LoadRollingResolutionAsync(revision), LoadOverviewAsync(revision));
        }
        finally
        {
            IsBusy = false;
        }
        if (revision != _loadGate.Revision) return;
        if (!_advisoriesFromCopy)
            await Task.WhenAll(LoadInjuryBannerAsync(revision), LoadStrengthStyleOfferAsync(revision));
        WriteLoadStage("advisory data", loadStarted);
    }

    /// <summary>The overview for the Train tab: the last-known copy first when the page has no content yet, then the
    /// live answer, applied only when it changed. A failure with a copy on screen keeps the copy.</summary>
    private async Task LoadOverviewAsync(int revision)
    {
        var request = ++_detailsRequest;
        var loadStarted = Stopwatch.GetTimestamp();
        var today = DateOnly.FromDateTime(DateTime.Today);
        _advisoriesFromCopy = false;
        try
        {
            var scope = await ResolveOverviewScopeAsync(today);
            if (_overviewScreen is not null && scope is not null)
            {
                if (!_hasLoadedOverview)
                {
                    var cached = await _overviewScreen.HydrateAsync(scope);
                    if (cached is not null && revision == _loadGate.Revision && request == _detailsRequest)
                        ApplyOverview(cached, loadStarted);
                    if (_advisoryScreen is not null)
                    {
                        // The banner and the offer paint with the overview, not after it.
                        var advisories = await _advisoryScreen.HydrateAsync(scope);
                        if (advisories is not null && revision == _loadGate.Revision && request == _detailsRequest)
                            ApplyAdvisories(advisories);
                    }
                }
                _advisoriesFromCopy = _advisoryScreen is not null;
                if (_advisoryScreen is not null)
                    _ = _advisoryScreen.RefreshAsync(scope, FetchAdvisoriesAsync, copy =>
                    {
                        if (revision == _loadGate.Revision && request == _detailsRequest)
                            ApplyAdvisories(copy);
                    });

                var result = await _overviewScreen.RefreshAsync(scope,
                    _ => _overview.LoadAsync(new WorkoutOverviewRequest(today)),
                    summary =>
                    {
                        if (revision == _loadGate.Revision && request == _detailsRequest)
                            ApplyOverview(summary, loadStarted);
                    });
                if (revision != _loadGate.Revision || request != _detailsRequest) return;
                // A fetch shared with an earlier read reports to that read only, so this one checks what is on screen.
                if (_overviewScreen.Current is { } current && !JsonValueEqualityComparer<WorkoutOverviewResponse>
                        .Instance.Equals(_lastOverview, current))
                    ApplyOverview(current, loadStarted);
                HasOverviewError = _overviewScreen.Current is null;
                if (result is not (ScreenRefreshResult.Applied or ScreenRefreshResult.Unchanged))
                    _loadGate.KeepStale();
                // Every workout that can be opened from this screen is read ahead, so its page opens drawn.
                if (_sessionCopies is not null && _overviewScreen.Current is { } shown)
                    _ = _sessionCopies.WarmAsync(shown.Workouts.Where(day => !day.IsRestDay && !day.IsCompleted)
                        .Select(day => day.WorkoutDayId), onlyMissing: true);
                _ = InjuryLogVm.WarmAsync();
                _ = WarmCompletedSessionsAsync();
                return;
            }

            var live = await _overview.LoadAsync(new WorkoutOverviewRequest(today));
            if (revision != _loadGate.Revision || request != _detailsRequest) return;
            WriteLoadStage("overview", loadStarted);
            ApplyOverview(live, loadStarted);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            if (revision != _loadGate.Revision || request != _detailsRequest) return;
            Trace.WriteLine($"[Workout] Overview unavailable: generation={revision}, request={request}, error={error.GetType().Name}.");
            HasOverviewError = true;
            _loadGate.KeepStale();
        }
    }

    /// <summary>The live advisories. A failed part keeps the value it had, so a copy on screen is never blanked by an
    /// outage.</summary>
    private async Task<WorkoutAdvisoryCopy> FetchAdvisoriesAsync(CancellationToken cancellationToken)
    {
        var previous = _advisoryScreen?.Current;
        var injury = previous?.Injury;
        try
        {
            injury = await _injuries.GetImpactAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException and not OperationCanceledException)
        {
            Trace.WriteLine($"[Workout] Injury banner unavailable ({ex.GetType().Name}).");
        }

        var offer = previous?.StyleOffer;
        if (_styleOffers is not null)
        {
            try
            {
                offer = (await _styleOffers.GetCurrentAsync(cancellationToken)).Offer;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException and not OperationCanceledException)
            {
                Trace.WriteLine($"[Workout] Strength style offer unavailable ({ex.GetType().Name}).");
            }
        }

        return new WorkoutAdvisoryCopy(injury, offer);
    }

    /// <summary>Shows the injury banner and the style offer from one advisory copy.</summary>
    private void ApplyAdvisories(WorkoutAdvisoryCopy copy)
    {
        if (copy.Injury is { } impact)
        {
            HasActiveInjuries = impact.HasActiveInjuries;
            InjuryBannerSummary = impact.Summary;
            BlockedExerciseNames = new ObservableCollection<string>(impact.BlockedExercises);
            RehabExerciseNames = new ObservableCollection<string>(impact.RehabExercises);
            BlockedCardioNames = new ObservableCollection<string>(
                impact.BlockedActivities.Select(StrengthPlanGenerationDisplayMapper.BlockedActivityLabel));
            NotifyInjuryBannerProperties();
        }

        _styleOffer = copy.StyleOffer;
        HasStrengthStyleOffer = _styleOffer is not null;
    }

    /// <summary>The snapshot scope for the signed-in account and today; null when no account or cache is wired.</summary>
    private async Task<ScreenScope?> ResolveOverviewScopeAsync(DateOnly today)
    {
        if (_overviewScreen is null || _rollingAccountIdProvider is null) return null;
        var accountId = await _rollingAccountIdProvider(CancellationToken.None).ConfigureAwait(true);
        return accountId is null ? null : new ScreenScope(accountId.Value, today);
    }

    /// <summary>Shows one overview: the day's workouts, the schedule and the previews.</summary>
    private void ApplyOverview(WorkoutOverviewResponse summary, long loadStarted)
    {
            var pictures = TrainPictures(summary);
            var workouts = summary.Workouts.Select(item => new WorkoutItem
            {
                WorkoutDayId = item.WorkoutDayId,
                Tag = item.Tag,
                Picture = pictures.GetValueOrDefault(item.WorkoutDayId),
                DayLabel = item.DayLabel,
                Title = item.Title,
                Duration = item.Duration,
                ExerciseCount = item.ExerciseCount,
                ActivityCount = item.ActivityCount,
                DetailsText = item.DetailsText,
                IsRestDay = item.IsRestDay,
                IsCompleted = item.IsCompleted,
                IsOptional = item.IsOptional,
                IsEasierAlternative = item.IsEasierAlternative,
                SessionProgressText = item.IsCompleted
                    ? "Workout_Overview_Status_Completed"
                    : "Workout_Overview_Status_Upcoming",
                ActivityBackground = WorkoutPresentationPalette.Background(item.Tag),
                ActivityTextColor = WorkoutPresentationPalette.Text(item.Tag)
            }).ToList();
            var schedule = BuildSchedule(summary);
            _allWorkouts = workouts;
            _datedSchedule = schedule;
            _dayPreviews = summary.ExercisePreviews;
            _lastOverview = summary;
            _hasLoadedOverview = true;
            HasOverviewError = false;
            _summaryPhaseName = summary.PhaseName;
            ApplyPhaseVisibility();
            ActivePlanName = summary.PlanName;
            InProgressWorkout = summary.InProgressWorkout;
            if (!_hasUserChosenWeek)
                SelectedWeekIndex = PickDefaultWeekIndex(schedule);
            SelectWeek(SelectedWeekIndex, SelectedScheduleDay?.Date);
            NotifyReadyPresentation();
            OnPropertyChanged(nameof(HasLoadedOverview));
            WriteLoadStage("view state", loadStarted);
    }

    private Task LoadRollingResolutionAsync(int revision) => _authorityLoad = ResolveReadyWorkoutAsync(revision);

    /// <summary>Reads today's decision. What is on screen stays until the answer arrives, and every read ends in a state:
    /// only a newer read or another account may drop its answer.</summary>
    private async Task ResolveReadyWorkoutAsync(int revision)
    {
        if (_readyWorkoutTracker is null) return;
        var request = ++_authorityRequest;
        var account = _accountRevision;
        ReadyWorkoutState state;
        try
        {
            state = await _readyWorkoutTracker.LoadAsync();
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Trace.WriteLine($"[Workout] Ready authority unavailable: generation={revision}, request={request}, error={error.GetType().Name}.");
            state = ReadyWorkoutState.TemporaryFailure(null);
        }
        if (account != _accountRevision || request != _authorityRequest) return;
        // A read that was cancelled has no decision of its own.
        if (state.Kind == ReadyWorkoutKind.Preparing)
            state = HasReadyWorkout ? ReadyWorkout : ReadyWorkoutState.TemporaryFailure(null);
        _readyRevision = revision;
        ApplyReadyWorkout(state);
    }

    /// <summary>Waits for the newest decision before acting on a card that stayed on screen during a refresh. False when
    /// the card now offers something else, so a tap never does what its button did not say.</summary>
    private async Task<bool> ConfirmReadyWorkoutAsync()
    {
        if (_readyWorkoutTracker is null) return true;
        var shown = ReadyWorkout;
        if (!_authorityLoad.IsCompleted) await _authorityLoad;
        else if (_readyRevision != _loadGate.Revision && shown.CanStart) await LoadRollingResolutionAsync(_loadGate.Revision);
        return ReadyWorkout.CanStart == shown.CanStart && ReadyWorkout.CanResume == shown.CanResume &&
            ReadyWorkout.PrimaryAction == shown.PrimaryAction && ReadyWorkout.OccurrenceId == shown.OccurrenceId;
    }

    private void ApplyReadyWorkout(ReadyWorkoutState state)
    {
        // A verified status alone is not a route: a new Start needs the exact unique occurrence
        // and revision, while an existing session resumes by its own independently bound identity.
        if ((state.CanStart && (state.BoundDayId is null || state.PlanId is not { } plan || plan == Guid.Empty ||
                state.RevisionId is not { } revision || revision == Guid.Empty || state.PlanVersion is not > 0)) ||
            (state.CanResume && state.LockedSessionDayId is null))
            state = ReadyWorkoutState.TemporaryFailure(null);
        ReadyWorkout = state;
        if (state.CanResume) ClearPlanChangeNote();
        NotifyReadyPresentation();
        RollingOutcome = state.Outcome;
        RollingNextAction = state.NextAction;
        RollingStatusText = state.StatusText;
        RollingPlanId = state.PlanId;
        _rollingPlanVersion = state.PlanVersion;
        _rollingEvidenceFingerprint = _readyWorkoutTracker?.EvidenceFingerprint;
        RollingPendingWriteId = state.PendingWriteId;
    }

    private void ApplyRollingResolution(RollingPlanResolutionResponse response)
    {
        if (_readyWorkoutTracker is not null)
        {
            _readyWorkoutTracker.ApplyResponse(response);
            ApplyReadyWorkout(_readyWorkoutTracker.State);
            return;
        }
        RollingOutcome = response.Outcome ?? string.Empty;
        RollingNextAction = response.NextAction ?? string.Empty;
        RollingStatusText = RollingPlanUiCopy.StatusText(response);
        RollingPlanId = response.PlanId;
        _rollingPlanVersion = response.PlanVersion;
        if (!string.IsNullOrWhiteSpace(response.EvidenceFingerprint))
            _rollingEvidenceFingerprint = response.EvidenceFingerprint;
        RollingPendingWriteId = response.PendingWriteId;
    }

    /// <summary>Moves one occurrence once through the occurrence-adjustment route.</summary>
    public Task<RollingPlanResolutionResponse?> MoveOccurrenceAsync(Guid occurrenceId, DateOnly targetDate,
        string? idempotencyKey = null, CancellationToken cancellationToken = default) =>
        AdjustOccurrenceAsync(occurrenceId, targetDate, null, null, idempotencyKey, cancellationToken);

    /// <summary>Marks one occurrence as rest once through the occurrence-adjustment route.</summary>
    public Task<RollingPlanResolutionResponse?> RestOccurrenceAsync(Guid occurrenceId,
        string? idempotencyKey = null, CancellationToken cancellationToken = default) =>
        AdjustOccurrenceAsync(null, null, occurrenceId, null, idempotencyKey, cancellationToken);

    /// <summary>Undoes one occurrence adjustment through the occurrence-adjustment route.</summary>
    public Task<RollingPlanResolutionResponse?> UndoOccurrenceAdjustmentAsync(Guid adjustmentId,
        string? idempotencyKey = null, CancellationToken cancellationToken = default) =>
        AdjustOccurrenceAsync(null, null, null, adjustmentId, idempotencyKey, cancellationToken);

    private async Task<RollingPlanResolutionResponse?> AdjustOccurrenceAsync(Guid? moveId, DateOnly? targetDate,
        Guid? restId, Guid? undoId, string? idempotencyKey, CancellationToken cancellationToken)
    {
        if (_rollingGateway is null || _rollingAccountIdProvider is null) return null;
        var accountId = await _rollingAccountIdProvider(cancellationToken).ConfigureAwait(false) ?? Guid.Empty;
        if (accountId == Guid.Empty) return null;
        var localDate = DateOnly.FromDateTime(DateTime.Today);
        var timeZoneId = TimeZoneInfo.Local.Id;
        var request = RollingPlanUiCopy.Request(idempotencyKey ?? Guid.NewGuid().ToString("N"), localDate,
            timeZoneId, _rollingPlanVersion ?? _readyWorkoutTracker?.PlanVersion, moveId, targetDate, restId, undoId,
            evidenceFingerprint: _rollingEvidenceFingerprint ?? _readyWorkoutTracker?.EvidenceFingerprint);
        var response = await _rollingGateway.AdjustOccurrenceAsync(accountId, request, cancellationToken)
            .ConfigureAwait(false);
        ApplyRollingResolution(response);
        return response;
    }

    /// <summary>Saves a recurring future preference through the resolve route.</summary>
    public async Task<RollingPlanResolutionResponse?> SaveFuturePreferenceAsync(
        RollingFuturePreferenceDto preference, string? idempotencyKey = null,
        CancellationToken cancellationToken = default)
    {
        if (_rollingGateway is null || _rollingAccountIdProvider is null) return null;
        var accountId = await _rollingAccountIdProvider(cancellationToken).ConfigureAwait(false) ?? Guid.Empty;
        if (accountId == Guid.Empty) return null;
        var localDate = DateOnly.FromDateTime(DateTime.Today);
        var timeZoneId = TimeZoneInfo.Local.Id;
        var request = RollingPlanUiCopy.Request(idempotencyKey ?? Guid.NewGuid().ToString("N"), localDate,
            timeZoneId, _rollingPlanVersion ?? _readyWorkoutTracker?.PlanVersion, futurePreference: preference,
            evidenceFingerprint: _rollingEvidenceFingerprint ?? _readyWorkoutTracker?.EvidenceFingerprint);
        var response = await _rollingGateway.ResolveAsync(accountId, request, cancellationToken)
            .ConfigureAwait(false);
        ApplyRollingResolution(response);
        return response;
    }

    /// <summary>Picks today's week when it is in the plan, otherwise the first week with a training session.</summary>
    private static int PickDefaultWeekIndex(IReadOnlyList<ScheduleDayItem> schedule)
    {
        var todayWeek = schedule.FirstOrDefault(day => day.IsToday);
        if (todayWeek is not null) return todayWeek.WeekIndex;
        for (var week = FirstWeekIndex; week <= LastWeekIndex; week++)
        {
            var weekDays = schedule.Where(day => day.WeekIndex == week).ToArray();
            if (weekDays.Any(day => !day.IsRestDay &&
                    (day.WorkoutDayId > MissingWorkoutDayId || day.Sessions.Count > 0)))
                return week;
        }

        return FirstWeekIndex;
    }

    /// <summary>Builds the week strip's days and their palette colours from one overview response, so a
    /// theme change can rebuild them without another request.</summary>
    private static ScheduleDayItem[] BuildSchedule(WorkoutOverviewResponse summary)
    {
        return summary.Schedule.Select(day =>
        {
            var sessions = day.Sessions is { Count: > 0 }
                ? day.Sessions.OrderBy(s => s.DayOrder ?? 0).Select(s => new ScheduleSessionChip(
                    s.WorkoutDayId,
                    s.Tag,
                    WorkoutPresentationPalette.Text(s.Tag),
                    s.IsCompleted,
                    s.DayOrder,
                    s.Title,
                    s.IsEasierAlternative)).ToList()
                : (!day.IsRestDay && day.WorkoutDayId > 0
                    ? new List<ScheduleSessionChip>
                    {
                        new(
                            day.WorkoutDayId,
                            day.Tag,
                            WorkoutPresentationPalette.Background(day.Tag),
                            day.IsCompleted,
                            1,
                            day.Title,
                            day.IsEasierAlternative)
                    }
                    : []);

            return new ScheduleDayItem
            {
                Date = day.Date.ToDateTime(TimeOnly.MinValue),
                WeekIndex = day.WeekIndex,
                DayLabel = day.DayLabel,
                WorkoutTag = day.Tag,
                WorkoutTitle = day.Title,
                AccessibilityDescription = BuildScheduleDayAccessibility(day),
                WorkoutDayId = day.WorkoutDayId,
                CompanionWorkoutDayId = day.CompanionWorkoutDayId,
                SessionWorkoutDayIds = day.Sessions?.Select(s => s.WorkoutDayId).ToList()
                    ?? (day.CompanionWorkoutDayId is { } companion ? [day.WorkoutDayId, companion] : [day.WorkoutDayId]),
                Sessions = sessions,
                HasReviewFlag = day.IsEasierAlternative || sessions.Any(s => s.HasReviewFlag),
                IsToday = day.IsToday,
                IsCompleted = day.IsCompleted,
                IsRestDay = day.IsRestDay,
                AccentColor = WorkoutPresentationPalette.Background(day.Tag),
                AccentTextColor = WorkoutPresentationPalette.Text(day.Tag)
            };
        }).ToArray();
    }

    /// <summary>Writes one load stage's elapsed time when performance logging is on.</summary>
    private static void WriteLoadStage(string stage, long started)
    {
        if (Environment.GetEnvironmentVariable("MUSCLECUTIES_PERF_CONSOLE") != "1")
            return;

        Console.WriteLine($"[Performance][WorkoutViewModel] {stage} reached at {Stopwatch.GetElapsedTime(started).TotalMilliseconds:F1} ms.");
    }

    /// <summary>Makes the tapped chip the only selected one and reapplies the filter.</summary>
    private void SelectFilter(FilterChipItem? item)
    {
        if (item is null) return;
        foreach (var f in Filters)
            f.IsSelected = false;
        item.IsSelected = true;
        ApplyFilter();
    }

    /// <summary>Rebuilds the visible workouts from the selected week and tag, so the list always reflects both.</summary>
    private void ApplyFilter()
    {
        var selectedFilterTag = Filters.FirstOrDefault(f => f.IsSelected)?.Tag;
        var selectedWeekIds = GetSelectedWeekWorkoutIds();
        var hasWeekSchedule = _datedSchedule.Any(day => day.WeekIndex == SelectedWeekIndex);
        var weekWorkouts = hasWeekSchedule
            ? _allWorkouts.Where(workout => selectedWeekIds.Contains(workout.WorkoutDayId))
            : _allWorkouts.AsEnumerable();

        var visible = weekWorkouts.Where(workout =>
            WorkoutListFilterRule.IsVisible(workout.IsRestDay, workout.Tag, selectedFilterTag)).ToList();
        Workouts = new ObservableCollection<WorkoutItem>(visible);
        var groups = BuildWorkoutDayGroups(visible);
        // Update the bound collection in place: replacing the property resets the list to the
        // top, which hid the filter and empty state the reader was looking at.
        WorkoutDayGroups.Clear();
        foreach (var group in groups)
            WorkoutDayGroups.Add(group);
        // NotifyWorkoutStateProperties() is already called by OnWorkoutsChanged; do not call again.
    }

    /// <summary>Builds the Train agenda from the visible sessions, one group per weekday.</summary>
    private List<WorkoutDayGroup> BuildWorkoutDayGroups(IReadOnlyList<WorkoutItem> visible)
    {
        var schedule = _datedSchedule
            .Where(day => day.WeekIndex == SelectedWeekIndex)
            .OrderBy(day => day.Date)
            .ToList();
        var plans = WorkoutAgendaGrouping.Build(visible, schedule);
        return plans
            .Select(plan => CreateWorkoutDayGroup(plan, plan.Sessions.Cast<WorkoutItem>().ToList()))
            .ToList();
    }

    /// <summary>Projects one weekday plan into the localized header and rows the agenda renders.</summary>
    private static WorkoutDayGroup CreateWorkoutDayGroup(
        WorkoutAgendaGroupPlan plan,
        List<WorkoutItem> items)
    {
        var day = plan.Day as ScheduleDayItem;
        var localizedFallback = LocalizeFallbackDayLabel(plan.FallbackDayLabel);
        var dayName = day is not null ? FullDayLabel(day.Date.DayOfWeek) : localizedFallback;
        var dayNumber = day is not null ? DisplayFormat.DayNumberPadded(day.Date) : string.Empty;
        var activityCount = UiTextCatalog.FormatPlural("Workout_Page_PlanSummaryActivities", items.Count);
        // A paired day can be half done. Saying "Upcoming" while one of its cards is finished
        // made the label disagree with the card's own state, so the mixed state gets its count.
        var status = plan.CompletedCount > 0 && plan.CompletedCount < plan.SessionCount
            ? UiTextCatalog.Format(
                "Workout_Overview_Status_PartiallyCompletedFormat",
                plan.CompletedCount,
                plan.SessionCount)
            : UiTextCatalog.Get(plan.StatusKey);

        return new WorkoutDayGroup
        {
            DayLabel = day is not null ? FormatDayLabel(day.Date.DayOfWeek) : localizedFallback,
            DayName = dayName,
            DayNumberText = dayNumber,
            Date = day?.Date,
            IsToday = day?.IsToday == true,
            IsCompleted = plan.AllCompleted,
            ActivityCountText = activityCount,
            StatusText = status,
            AccessibilityDescription = UiTextCatalog.Format(
                "Workout_Page_ScheduleDayAccessibility",
                dayName,
                dayNumber,
                $"{activityCount}, {status}"),
            Items = items
        };
    }

    /// <summary>Switches week from the strip.</summary>
    private void SelectWeekChip(FilterChipItem? chip)
    {
        if (chip is null) return;
        SelectWeek(chip.Index);
    }

    /// <summary>Switches to a week inside the plan's four, re-chips the strip, rebuilds the schedule and keeps the day</summary>
    /// selection on today when that week contains it.</summary>
    private void SelectWeek(int weekIndex) => SelectWeek(weekIndex, null);

    private void SelectWeek(int weekIndex, DateTime? selectedDate)
    {
        if (weekIndex < FirstWeekIndex || weekIndex > LastWeekIndex) return;
        SelectedWeekIndex = weekIndex;
        SyncWeekChips(weekIndex);
        ScheduleDays = new ObservableCollection<ScheduleDayItem>(
            _datedSchedule.Where(day => day.WeekIndex == weekIndex));
        UpdateSessionProgressForSelectedWeek();
        var dayToSelect = ScheduleDays.FirstOrDefault(day => day.Date == selectedDate)
                          ?? ScheduleDays.FirstOrDefault(day => day.IsToday)
                          ?? ScheduleDays.FirstOrDefault();
        if (dayToSelect is not null)
            SelectScheduleDay(dayToSelect);
        else
        {
            SelectedScheduleDay = null;
            ApplyFeaturedWorkout();
        }
        ApplyFilter();
    }

    /// <summary>Re-reads each session's completion from the schedule for the selected week, so a finished session stops</summary>
    /// looking outstanding after the week changes.</summary>
    private void UpdateSessionProgressForSelectedWeek()
    {
        var today = DateTime.Today.Date;
        foreach (var workout in _allWorkouts)
        {
            var scheduledDay = ScheduleDays.FirstOrDefault(day =>
                day.WorkoutDayId == workout.WorkoutDayId ||
                day.CompanionWorkoutDayId == workout.WorkoutDayId ||
                day.SessionWorkoutDayIds.Contains(workout.WorkoutDayId));
            if (scheduledDay is null)
                continue;

            workout.SessionProgressText = workout.IsCompleted
                ? "Workout_Overview_Status_Completed"
                : scheduledDay.Date.Date < today
                    ? "Workout_Overview_Status_NotLogged"
                    : scheduledDay.Date.Date == today
                        ? "Workout_Overview_Status_Today"
                        : "Workout_Overview_Status_Upcoming";
        }

        UpdateOverviewStatusTransitions();
    }

    /// <summary>Recomputes the overview's derived flags — planned sessions, pending review, whether today has training —</summary>
    /// after the schedule or the injury state changed.</summary>
    private void UpdateOverviewStatusTransitions()
    {
        HasPlannedSessions = _datedSchedule.Any(day => !day.IsRestDay && day.WorkoutDayId > MissingWorkoutDayId)
            || _allWorkouts.Any(w => !w.IsRestDay);

        var todayLabel = FormatDayLabel(DateTime.Today.DayOfWeek);
        var todayWorkouts = _allWorkouts
            .Where(w => string.Equals(w.DayLabel, todayLabel, StringComparison.OrdinalIgnoreCase) && !w.IsRestDay)
            .ToList();

        var todayScheduledDay = _datedSchedule.FirstOrDefault(d => d.IsToday);

        HasCompletedTodaySession = (todayWorkouts.Count > 0 && todayWorkouts.Any(w => w.IsCompleted))
            || (todayScheduledDay is { IsCompleted: true })
            || (todayScheduledDay?.Sessions.Any(s => s.IsCompleted) == true);

        HasPendingReviewFlags = HasActiveInjuries
            || _allWorkouts.Any(w => w.IsEasierAlternative)
            || _datedSchedule.Any(d => d.HasReviewFlag);
    }

    /// <summary>Marks a session done locally after the session page reports it, and updates everything derived from it</summary>
    /// without a reload.</summary>
    public void MarkSessionCompleted(int workoutDayId)
    {
        var workout = _allWorkouts.FirstOrDefault(w => w.WorkoutDayId == workoutDayId);
        if (workout is not null)
        {
            workout.IsCompleted = true;
            workout.SessionProgressText = "Workout_Overview_Status_Completed";
            _completedOn[workoutDayId] = DateOnly.FromDateTime(DateTime.Today);
        }

        foreach (var day in _datedSchedule)
        {
            if (day.WorkoutDayId == workoutDayId || day.SessionWorkoutDayIds.Contains(workoutDayId))
            {
                day.Sessions = day.Sessions.Select(s => s.WorkoutDayId == workoutDayId
                    ? s with { IsCompleted = true }
                    : s).ToList();
                day.IsCompleted = day.Sessions.All(s => s.IsCompleted);
            }
        }

        ClearPlanChangeNote();
        _ = WarmCompletedSessionsAsync();
        // The decision on the card was about this workout, which can no longer be started or resumed.
        if (ReadyWorkout.BoundDayId == workoutDayId || ReadyWorkout.LockedSessionDayId == workoutDayId)
            ApplyReadyWorkout(ReadyWorkoutState.Preparing());
        UpdateSessionProgressForSelectedWeek();
        ApplyFilter();
        ApplyFeaturedWorkout(SelectedScheduleDay);
        NotifyWorkoutStateProperties();
    }

    /// <summary>Repaints the palette-derived colours after a theme change, reusing the loaded overview so
    /// the plan, its week and the selected day survive.</summary>
    public void RefreshThemeColors(bool useDarkTheme)
    {
        if (_useDarkTheme == useDarkTheme)
            return;

        _useDarkTheme = useDarkTheme;
        if (_lastOverview is null)
            return;

        foreach (var workout in _allWorkouts)
        {
            workout.ActivityBackground = WorkoutPresentationPalette.Background(workout.Tag);
            workout.ActivityTextColor = WorkoutPresentationPalette.Text(workout.Tag);
        }

        _datedSchedule = BuildSchedule(_lastOverview);
        // The overview is the server's snapshot; a session finished after it loaded lives only in
        // _allWorkouts, so carry that local completion onto the rebuilt days instead of reverting it.
        foreach (var day in _datedSchedule)
        {
            var completed = day.SessionWorkoutDayIds
                .Where(id => _allWorkouts.FirstOrDefault(workout => workout.WorkoutDayId == id)?.IsCompleted == true)
                .ToHashSet();
            if (completed.Count == 0)
                continue;

            day.Sessions = day.Sessions
                .Select(session => completed.Contains(session.WorkoutDayId)
                    ? session with { IsCompleted = true }
                    : session)
                .ToList();
            day.IsCompleted = day.Sessions.Count > 0 && day.Sessions.All(session => session.IsCompleted);
        }
        SelectWeek(SelectedWeekIndex, SelectedScheduleDay?.Date);
    }

    /// <summary>The workout ids in the selected week, including the companion session of a two-a-day, so filtering by week</summary>
    /// keeps both halves.</summary>
    private HashSet<int> GetSelectedWeekWorkoutIds()
    {
        return _datedSchedule
            .Where(day => day.WeekIndex == SelectedWeekIndex && day.WorkoutDayId > MissingWorkoutDayId)
            .SelectMany(day => day.SessionWorkoutDayIds.Count > 0
                ? day.SessionWorkoutDayIds
                : (day.CompanionWorkoutDayId is { } companionWorkoutDayId
                    ? new[] { day.WorkoutDayId, companionWorkoutDayId }
                    : [day.WorkoutDayId]))
            .ToHashSet();
    }

    /// <summary>Selects one day in the strip and features what that day trains.</summary>
    public void SelectScheduleDay(ScheduleDayItem? day)
    {
        if (day is null) return;
        CancelPendingCompletedWorkoutOpen();
        SelectedScheduleDay = day;
        foreach (var candidate in ScheduleDays)
            candidate.IsSelected = ReferenceEquals(candidate, day);
        ApplyFeaturedWorkout(day);
    }

    /// <summary>Builds the featured card for the selected day, falling back to today's training and then to the week's</summary>
    /// first session when the day has none.</summary>
    private void ApplyFeaturedWorkout(ScheduleDayItem? selectedDay = null)
    {
        var todayLabel = selectedDay?.DayLabel ?? FormatDayLabel(DateTime.Today.DayOfWeek);
        var todayWorkouts = _allWorkouts.Where(workout => workout.DayLabel == todayLabel).ToList();
        var featuredWorkout = selectedDay is { WorkoutDayId: > 0 }
            ? _allWorkouts.FirstOrDefault(workout => workout.WorkoutDayId == selectedDay.WorkoutDayId)
            : null;
        featuredWorkout ??= todayWorkouts.FirstOrDefault(workout => !workout.IsCompleted)
                            ?? todayWorkouts.FirstOrDefault()
                            ?? _allWorkouts.FirstOrDefault();

        if (selectedDay is { IsRestDay: true })
        {
            _featuredWorkout = null;
            FeaturedWorkoutIsRestDay = true;
            FeaturedWorkoutHasAction = false;
            FeaturedWorkoutIsEditAction = false;
            FeaturedWorkoutBadgeText = UiTextCatalog.Format(
                "Workout_Featured_RestBadgeFormat",
                UiTextCatalog.TranslateRuntimeText(selectedDay.DayLabel));
            FeaturedWorkoutTitle = selectedDay.WorkoutTitle;
            FeaturedWorkoutSubtitle = UiTextCatalog.Get("Dashboard_Workout_RecoverySubtitle");
            FeaturedWorkoutDurationText = UiTextCatalog.Get("Dashboard_Workout_RestDay");
            FeaturedWorkoutExercisesCount = "0";
            FeaturedWorkoutIntensity = UiTextCatalog.Get("Dashboard_Workout_IntensityNone");
            FeaturedWorkoutActionText = string.Empty;
            FeaturedWorkoutActivityBackground = WorkoutPresentationPalette.Background("REST");
            FeaturedWorkoutActivityTextColor = WorkoutPresentationPalette.Text("REST");
            FeaturedWorkoutActivitySections = [];
            FeaturedWorkoutExercisePreviews = [];
            FeaturedWorkoutHasMultipleActivities = false;
            ShowInProgressBanner = _readyWorkoutTracker is null && HasInProgressWorkout;
            return;
        }

        if (featuredWorkout is null)
        {
            _featuredWorkout = null;
            FeaturedWorkoutIsRestDay = true;
            FeaturedWorkoutHasAction = false;
            FeaturedWorkoutIsEditAction = false;
            FeaturedWorkoutBadgeText = UiTextCatalog.Get("Dashboard_Workout_TodayRecovery");
            FeaturedWorkoutTitle = HasNoPlan
                ? UiTextCatalog.Get("Dashboard_Prompt_NoActivePlan")
                : UiTextCatalog.Get("Workout_Page_PlaceholderTitle");
            FeaturedWorkoutSubtitle = HasNoPlan
                ? UiTextCatalog.Get("Dashboard_Prompt_NoPlanBody")
                : UiTextCatalog.Get("Dashboard_Workout_RecoverySubtitle");
            FeaturedWorkoutDurationText = UiTextCatalog.Get("Dashboard_Workout_RestDay");
            FeaturedWorkoutExercisesCount = "0";
            FeaturedWorkoutIntensity = UiTextCatalog.Get("Dashboard_Workout_IntensityLight");
            FeaturedWorkoutActionText = UiTextCatalog.Get("Dashboard_Workout_StartWorkout");
            FeaturedWorkoutActivityBackground =
                WorkoutPresentationPalette.Background("REST");
            FeaturedWorkoutActivityTextColor =
                WorkoutPresentationPalette.Text("REST");
            FeaturedWorkoutActivitySections = [];
            FeaturedWorkoutExercisePreviews = [];
            FeaturedWorkoutHasMultipleActivities = false;
            ShowInProgressBanner = _readyWorkoutTracker is null && HasInProgressWorkout;
            return;
        }

        var isFeaturedInProgress = HasInProgressWorkout &&
            featuredWorkout.WorkoutDayId == InProgressWorkout?.WorkoutDayId;

        _featuredWorkout = featuredWorkout;
        ShowInProgressBanner = _readyWorkoutTracker is null && HasInProgressWorkout && !isFeaturedInProgress;
        FeaturedWorkoutIsRestDay = featuredWorkout.IsRestDay;
        FeaturedWorkoutHasAction = !featuredWorkout.IsRestDay &&
            (!HasInProgressWorkout || featuredWorkout.IsCompleted || isFeaturedInProgress);
        FeaturedWorkoutIsEditAction = featuredWorkout.IsCompleted;
        FeaturedWorkoutActivityBackground = featuredWorkout.ActivityBackground;
        FeaturedWorkoutActivityTextColor = featuredWorkout.ActivityTextColor;
        var featuredDayLabel = selectedDay is { IsToday: false }
            ? UiTextCatalog.TranslateRuntimeText(selectedDay.DayLabel)
            : UiTextCatalog.Get("Common_Today");
        FeaturedWorkoutBadgeText = featuredWorkout.IsCompleted
            ? UiTextCatalog.Get("Workout_Featured_CompletedBadge")
            : isFeaturedInProgress
                ? UiTextCatalog.Get("Workout_Overview_InProgressTitle")
                : UiTextCatalog.Format(
                    "Workout_Featured_DayActivityFormat",
                    featuredDayLabel,
                    LocalizedActivityTag(featuredWorkout.Tag));
        FeaturedWorkoutTitle = featuredWorkout.Title;
        FeaturedWorkoutSubtitle = featuredWorkout.DetailsText;
        FeaturedWorkoutDurationText = featuredWorkout.Duration;
        FeaturedWorkoutExercisesCount = featuredWorkout.ExerciseCount.ToString(CultureInfo.InvariantCulture);
        FeaturedWorkoutIntensity = BuildFeaturedIntensity(featuredWorkout.Tag);
        FeaturedWorkoutActionText = featuredWorkout.IsCompleted
            ? UiTextCatalog.Get("Workout_Featured_ViewHistory")
            : featuredWorkout.IsRestDay
                ? UiTextCatalog.Get("Workout_Featured_LogRestDay")
                : isFeaturedInProgress
                    ? UiTextCatalog.Get("Workout_Overview_ResumeWorkout")
                    : UiTextCatalog.Get("Dashboard_Workout_StartWorkout");

        var sections = BuildFeaturedActivitySections(featuredWorkout);
        FeaturedWorkoutActivitySections = new ObservableCollection<WorkoutActivitySection>(sections);
        FeaturedWorkoutHasMultipleActivities = sections.Length > SingleActivityCount;
        FeaturedWorkoutExercisePreviews = new ObservableCollection<string>(
            _dayPreviews.FirstOrDefault(day => day.WorkoutDayId == featuredWorkout.WorkoutDayId)?.Names ?? []);
    }

    /// <summary>The empty list's action: send the user to create a plan when there is none, otherwise clear the filter.</summary>
    private async Task HandleEmptyWorkoutsActionAsync()
    {
        if (HasNoPlan)
        {
            await GeneratePlanAsync();
            return;
        }

        var allFilter = Filters.FirstOrDefault(f => f.Tag == WorkoutListFilterRule.AllTag);
        if (allFilter is not null)
            SelectFilter(allFilter);
    }

    /// <summary>Loads the optional style offer for the current overview.</summary>
    private async Task LoadStrengthStyleOfferAsync(int revision)
    {
        if (_styleOffers is null) return;
        try
        {
            var offer = (await _styleOffers.GetCurrentAsync()).Offer;
            if (revision != _loadGate.Revision)
                return;

            _styleOffer = offer;
            HasStrengthStyleOffer = _styleOffer is not null;
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"[Workout] Strength style offer unavailable ({ex.GetType().Name}).");
        }
    }

    /// <summary>Applies another strength style.</summary>
    [RelayCommand]
    private async Task ExploreStrengthStyleAsync()
    {
        if (_styleOffer is null || _styleOffers is null || _chooseStyleAsync is null ||
            _openStylePreviewAsync is null)
            return;
        var offer = _styleOffer;
        var accountRevision = _accountRevision;
        StyleOfferMessage = null;
        try
        {
            var chosenStyle = await _chooseStyleAsync(offer);
            if (accountRevision != _accountRevision || chosenStyle is null ||
                !offer.AlternativeStyleIds.Contains((int)chosenStyle.Value))
                return;
            await _openStylePreviewAsync(chosenStyle.Value);
            if (accountRevision != _accountRevision)
                return;
            var result = await _styleOffers.DismissAsync(offer.Id);
            if (accountRevision == _accountRevision && result.Dismissed)
            {
                _styleOffer = null;
                HasStrengthStyleOffer = false;
            }
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"[Workout] Strength style offer unavailable ({ex.GetType().Name}).");
            if (accountRevision == _accountRevision)
                StyleOfferMessage = ApiFailurePresenter.FromException(ex, "Workout_StyleOffer_ActionFailed").MessageText;
        }
    }

    /// <summary>Dismisses the strength style offer.</summary>
    [RelayCommand]
    private async Task DismissStrengthStyleAsync()
    {
        if (_styleOffers is null || _styleOffer is null) return;
        var accountRevision = _accountRevision;
        StyleOfferMessage = null;
        try
        {
            var result = await _styleOffers.DismissAsync(_styleOffer.Id);
            if (accountRevision != _accountRevision)
                return;
            if (result.Dismissed) { _styleOffer = null; HasStrengthStyleOffer = false; }
            else await LoadStrengthStyleOfferAsync(_loadGate.Revision);
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"[Workout] Dismiss strength style failed ({ex.GetType().Name}).");
            if (accountRevision == _accountRevision)
                StyleOfferMessage = ApiFailurePresenter.FromException(ex, "Workout_StyleOffer_ActionFailed").MessageText;
        }
    }
    /// <summary>Sends the user to the preferences screen, which is where a plan is actually generated.</summary>
    private async Task GeneratePlanAsync()
    {
        await _navigateAsync(nameof(ProfileWorkoutPreferencesPage));
    }

    /// <summary>The empty-state action is available whenever the page is not loading.</summary>
    private bool CanUseEmptyWorkoutsAction()
    {
        return !IsBusy;
    }

    /// <summary>Splits the featured workout into its activities with their colours and counts; a rest day or an unloaded day</summary>
    /// has none.</summary>
    private WorkoutActivitySection[] BuildFeaturedActivitySections(WorkoutItem featuredWorkout)
    {
        var day = _dayPreviews.FirstOrDefault(d => d.WorkoutDayId == featuredWorkout.WorkoutDayId);
        if (day is null || featuredWorkout.IsRestDay)
            return [];

        return day.Activities.Select(activity => new WorkoutActivitySection(
            activity.Tag, activity.Title, activity.ExerciseCount,
            WorkoutPresentationPalette.Background(activity.Tag),
            WorkoutPresentationPalette.Text(activity.Tag))).ToArray();
    }

    /// <summary>The tag in the reader's language, falling back to the lower-cased tag for an activity the catalog does</summary>
    /// not name.</summary>
    private static string LocalizedActivityTag(string tag)
    {
        return tag switch
        {
            "CARDIO" => UiTextCatalog.Get("Workout_Featured_TagCardio"),
            "RECOVERY" => UiTextCatalog.Get("Workout_Featured_TagRecovery"),
            "REST" => UiTextCatalog.Get("Workout_Featured_TagRest"),
            "STRENGTH" => UiTextCatalog.Get("Workout_Featured_TagStrength"),
            _ => tag.ToLowerInvariant()
        };
    }

    /// <summary>Runs the active ready state's primary action without changing the selected week.</summary>
    private async Task ExecuteReadyPrimaryAsync()
    {
        if (!await ConfirmReadyWorkoutAsync()) return;
        var state = ReadyWorkout;
        if (IsCachedSession || IsPendingSession)
        {
            await LoadRollingResolutionAsync(_loadGate.Revision);
            return;
        }
        if (state.Kind == ReadyWorkoutKind.Preparing) return;
        if (state.Kind == ReadyWorkoutKind.Rest) return;
        if (state.Kind == ReadyWorkoutKind.Completed ||
            string.Equals(state.PrimaryAction, "ViewHistory", StringComparison.OrdinalIgnoreCase))
        {
            await OpenHistoryAsync();
            return;
        }
        if (state.CanResume || string.Equals(state.PrimaryAction, "ResumeSession", StringComparison.OrdinalIgnoreCase))
        {
            if (_readyWorkoutTracker is not null)
            {
                if (state.LockedSessionDayId is int locked) await OpenSessionOnceAsync(locked);
                else if (ReferenceEquals(ReadyWorkout, state)) ReadyWorkout = ReadyWorkoutState.TemporaryFailure(state);
                return;
            }
            if (HasInProgressWorkout)
            {
                await ResumeInProgressWorkoutAsync();
                return;
            }
            var readyResume = ReadyMatchedWorkout;
            if (readyResume is not null)
            {
                await OpenWorkoutAsync(readyResume);
                return;
            }
        }
        if (string.Equals(state.PrimaryAction, "Retry", StringComparison.OrdinalIgnoreCase)
            || state.Retryable || state.Kind is ReadyWorkoutKind.ServiceFailure
                or ReadyWorkoutKind.UnverifiedOffline or ReadyWorkoutKind.PendingSync)
        {
            await LoadRollingResolutionAsync(_loadGate.Revision);
            return;
        }
        if (string.Equals(state.PrimaryAction, "ReviewSafety", StringComparison.OrdinalIgnoreCase))
        {
            await OpenInjuryModalAsync();
            return;
        }
        if (state.Kind == ReadyWorkoutKind.FirstSetup ||
            string.Equals(state.PrimaryAction, "ReviewConstraints", StringComparison.OrdinalIgnoreCase))
        {
            await _navigateAsync(nameof(ProfileWorkoutPreferencesPage));
            return;
        }
        if (state.CanStart || string.Equals(state.PrimaryAction, "StartSession", StringComparison.OrdinalIgnoreCase)
            || string.Equals(state.PrimaryAction, "Start", StringComparison.OrdinalIgnoreCase))
        {
            if (state.SymptomNotice && await SymptomStartPrompt.AskAsync() is var choice &&
                choice != SymptomStartChoice.Start)
            {
                if (choice == SymptomStartChoice.Rest) await RestReadyWorkoutAsync(state);
                return;
            }
            if (_readyWorkoutTracker is not null && state.BoundDayId is int exactDay)
            {
                await OpenSessionOnceAsync(exactDay, start: true);
                return;
            }
            var readyWorkout = ReadyMatchedWorkout;
            if (readyWorkout is not null)
                await OpenSessionOnceAsync(readyWorkout.WorkoutDayId, start: true);
            else ReadyWorkout = ReadyWorkoutState.TemporaryFailure(state);
        }
    }

    private async Task RestReadyWorkoutAsync(ReadyWorkoutState state)
    {
        if (state.OccurrenceId is not { } occurrenceId) return;
        try
        {
            await RestOccurrenceAsync(occurrenceId).ConfigureAwait(true);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Trace.WriteLine($"[Workout] Rest failed ({exception.GetType().Name}).");
            if (ReferenceEquals(ReadyWorkout, state)) ReadyWorkout = ReadyWorkoutState.TemporaryFailure(state);
        }
    }

    private void NotifyReadyPresentation()
    {
        OnPropertyChanged(nameof(HasReadyWorkout));
        OnPropertyChanged(nameof(ShowLegacyFeaturedCard));
        OnPropertyChanged(nameof(ReadyStatusText));
        OnPropertyChanged(nameof(HasTrainContent));
        OnPropertyChanged(nameof(IsPageLoading));
        OnPropertyChanged(nameof(ShowEmptyWorkouts));
        OnPropertyChanged(nameof(ShowWorkoutAgenda));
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
        NotifyTrainPresentation();
        NotifyPlanChangeAvailability();
    }

    partial void OnReadyWorkoutChanged(ReadyWorkoutState? oldValue, ReadyWorkoutState newValue)
    {
        if (oldValue?.PlanId != newValue.PlanId || oldValue?.RevisionId != newValue.RevisionId)
            foreach (var row in _allWorkouts)
            {
                row.InspectionRevision++;
                row.InspectionOpen = false;
                row.InspectionText = string.Empty;
            }
        RefreshWeekRowAccess();
        NotifyReadyPresentation();
    }

    /// <summary>Opens the featured workout, resuming it instead of restarting when it is the session already in progress.</summary>
    private async Task OpenFeaturedWorkoutAsync()
    {
        if (_featuredWorkout is { IsCompleted: true })
        {
            await OpenCompletedWorkoutAsync(_featuredWorkout.WorkoutDayId);
            return;
        }
        if (HasInProgressWorkout && _featuredWorkout?.WorkoutDayId == InProgressWorkout?.WorkoutDayId)
        {
            await ResumeInProgressWorkoutAsync();
            return;
        }

        if (_featuredWorkout is not null)
            await OpenWorkoutAsync(_featuredWorkout, start: true);
    }

    /// <summary>Continues the session in progress on its own page, which resumes the unfinished activity.</summary>
    private async Task ResumeInProgressWorkoutAsync()
    {
        if (InProgressWorkout is not { IsInProgress: true, WorkoutDayId: > MissingWorkoutDayId } workout)
            return;
        CancelPendingCompletedWorkoutOpen();
        await OpenSessionOnceAsync(workout.WorkoutDayId);
    }

    /// <summary>Opens the session through the start intent shared with Today, keyed to the verified occurrence when it is
    /// this day's, so a repeated tap on either tab opens nothing more. Only an explicit <paramref name="start"/> or a
    /// resume acts on the ready session; anything else opens its intro, which creates nothing.</summary>
    private async Task OpenSessionOnceAsync(int workoutDayId, bool start = false)
    {
        var state = ReadyWorkout;
        if (!CanOpenSession(workoutDayId)) return;
        if (_readyWorkoutTracker is not null && (start || state.CanResume) && (state.BoundDayId == workoutDayId || ReadyMatchedWorkout?.WorkoutDayId == workoutDayId ||
            state.CanResume && (state.LockedSessionDayId == workoutDayId || InProgressWorkout?.WorkoutDayId == workoutDayId)))
        {
            try
            {
                if (await _startIntent.OpenReadyAsync(state, workoutDayId, _rollingAccountIdProvider,
                        () => ReferenceEquals(ReadyWorkout, state))) return;
            }
            catch (Exception error) when (error is HttpRequestException or InvalidOperationException or TaskCanceledException or
                MuscleCuties.UseCases.Features.Workout.ActiveSession.WorkoutActivityNoLongerSafeException or
                MuscleCuties.UseCases.Features.Workout.ActiveSession.WorkoutHiitHistoryConfirmationRequiredException)
            {
                Trace.WriteLine($"[Workout] Ready start unavailable ({error.GetType().Name}).");
            }
            if (ReferenceEquals(ReadyWorkout, state)) ReadyWorkout = ReadyWorkoutState.TemporaryFailure(state);
            return;
        }
        await _startIntent.RunAsync(WorkoutStartIntent.KeyFor(null, workoutDayId),
            () => _openWorkoutSessionAsync(workoutDayId));
    }

    private async Task InspectWorkoutAsync(WorkoutItem? workout)
    {
        if (workout is null || workout.WorkoutDayId <= 0) return;
        var generation = ++workout.InspectionRevision;
        workout.InspectionOpen = !workout.InspectionOpen;
        workout.InspectionText = string.Empty;
        if (!workout.InspectionOpen) return;
        if (_sessionActions is not IRollingSessionInspection inspection ||
            ReadyWorkout.PlanId is not { } plan || ReadyWorkout.RevisionId is not { } revision)
        {
            workout.InspectionText = UiTextCatalog.Get("Workout_Inspection_Unavailable");
            return;
        }

        var account = _accountRevision;
        workout.InspectionText = UiTextCatalog.Get("Workout_Inspection_Loading");
        string text;
        try
        {
            text = await RollingWorkoutInspection.ReadAsync(workout.WorkoutDayId, plan, revision,
                inspection.InspectAsync);
        }
        catch (Exception exception)
        {
            Trace.WriteLine($"[Workout] Inspection unavailable ({exception.GetType().Name}).");
            text = UiTextCatalog.Get("Workout_Inspection_Unavailable");
        }
        if (generation != workout.InspectionRevision || account != _accountRevision || !_allWorkouts.Contains(workout)) return;
        workout.InspectionText = ReadyWorkout.PlanId == plan && ReadyWorkout.RevisionId == revision
            ? text : UiTextCatalog.Get("Workout_Inspection_Unavailable");
    }

    /// <summary>Opens a session the same way, ignoring an entry with no day behind it.</summary>
    private async Task OpenWorkoutAsync(WorkoutItem? workout, bool start = false)
    {
        if (workout is null || workout.WorkoutDayId <= 0)
            return;

        // A day can hold more than one session. A shared day card must open the part that is still
        // open; only a day with nothing left sends the tap to its saved record.
        var remaining = FindRemainingSessionFor(workout);
        if (remaining is not null)
        {
            CancelPendingCompletedWorkoutOpen();
            await OpenSessionOnceAsync(remaining.WorkoutDayId, start);
            return;
        }

        if (workout.IsCompleted)
        {
            await OpenCompletedWorkoutAsync(workout.WorkoutDayId);
            return;
        }

        CancelPendingCompletedWorkoutOpen();
        await OpenSessionOnceAsync(workout.WorkoutDayId, start);
    }

    /// <summary>The first incomplete session on the day this card belongs to, if one is left.</summary>
    private WorkoutItem? FindRemainingSessionFor(WorkoutItem workout)
    {
        var day = _datedSchedule.FirstOrDefault(candidate =>
            WorkoutAgendaGrouping.IsOnScheduleDay(workout, candidate));
        if (day is null)
            return null;

        var dayIds = day.SessionWorkoutDayIds.Count > 0
            ? day.SessionWorkoutDayIds
            : [day.WorkoutDayId];
        return _allWorkouts.FirstOrDefault(item =>
            item.WorkoutDayId > MissingWorkoutDayId &&
            !item.IsCompleted &&
            dayIds.Contains(item.WorkoutDayId));
    }

    /// <summary>Looks up which saved session belongs to each finished day on screen, so opening it needs no request.</summary>
    private async Task WarmCompletedSessionsAsync()
    {
        if (_sessionActions is null) return;
        var accountRevision = _accountRevision;
        var days = _allWorkouts.Where(item => item.IsCompleted && item.WorkoutDayId > MissingWorkoutDayId)
            .Select(item => item.WorkoutDayId).Distinct().ToArray();
        foreach (var dayId in days)
        {
            try
            {
                if (_completedSessionIds.TryGetValue(dayId, out var known))
                {
                    await ReadDoneSummaryAsync(dayId, known, accountRevision);
                    continue;
                }
                var completion = LatestCompletion(await _sessionActions.GetPlannedSessionHistoryAsync(dayId));
                if (accountRevision != _accountRevision) return;
                if (completion?.CompletedAtUtc is not { } completedAt) continue;
                _completedSessionIds[dayId] = completion.SessionId;
                var completedOn = DateOnly.FromDateTime(DateTime.SpecifyKind(completedAt, DateTimeKind.Utc).ToLocalTime());
                RememberCompletedDay(dayId, completedOn);
                await ReadDoneSummaryAsync(dayId, completion.SessionId, accountRevision);
            }
            catch (Exception exception)
            {
                Trace.WriteLine($"[Workout] Completed session lookup failed ({exception.GetType().Name}).");
                return;
            }
        }
    }

    private static MuscleCuties.UseCases.Features.Workout.ActiveSession.PlannedWorkoutSessionHistoryEntry? LatestCompletion(
        IReadOnlyList<MuscleCuties.UseCases.Features.Workout.ActiveSession.PlannedWorkoutSessionHistoryEntry>? history) => history?
        .Where(item => item.CompletedAtUtc is not null)
        .OrderByDescending(item => item.CompletedAtUtc).ThenByDescending(item => item.SessionId)
        .FirstOrDefault();

    /// <summary>Opens the latest saved completion for this day, or the archive for older records.</summary>
    private async Task OpenCompletedWorkoutAsync(int workoutDayId)
    {
        if (IsOpeningCompletedWorkout || workoutDayId <= MissingWorkoutDayId)
            return;

        IsOpeningCompletedWorkout = true;
        var accountRevision = _accountRevision;
        var navigationRevision = _completedWorkoutNavigationRevision;
        StatusMessage = string.Empty;
        try
        {
            if (_openCompletedWorkoutAsync is not null && _completedSessionIds.TryGetValue(workoutDayId, out var known))
            {
                await _openCompletedWorkoutAsync(known);
                return;
            }

            var history = _sessionActions is null
                ? null
                : await _sessionActions.GetPlannedSessionHistoryAsync(workoutDayId);
            if (accountRevision != _accountRevision || navigationRevision != _completedWorkoutNavigationRevision)
                return;

            var completion = LatestCompletion(history);
            if (completion is not null && _openCompletedWorkoutAsync is not null)
                await _openCompletedWorkoutAsync(completion.SessionId);
            else
                await _navigateAsync(nameof(WorkoutHistoryPage));
        }
        catch (Exception exception)
        {
            Trace.WriteLine($"[Workout] Open completed workout failed ({exception.GetType().Name}).");
            if (accountRevision == _accountRevision && navigationRevision == _completedWorkoutNavigationRevision)
                StatusMessage = ApiFailurePresenter.FromException(exception, "Workout_History_Error_Detail").MessageText;
        }
        finally
        {
            IsOpeningCompletedWorkout = false;
        }
    }

    /// <summary>Stops a pending archive lookup from navigating after the train tab is left.</summary>
    internal void CancelPendingCompletedWorkoutOpen() => _completedWorkoutNavigationRevision++;

    private Task OpenHistoryAsync()
    {
        CancelPendingCompletedWorkoutOpen();
        return _navigateAsync(nameof(WorkoutHistoryPage));
    }

    /// <summary>Marks a session optional or required again, restoring the previous state when the server rejects the</summary>
    /// change so the card never shows a setting that was not saved.</summary>
    private async Task ToggleSessionOptionalAsync(WorkoutItem? workout)
    {
        if (workout is null || workout.WorkoutDayId <= 0 || workout.IsCompleted || workout.IsRestDay) return;
        StatusMessage = string.Empty;
        var wasOptional = workout.IsOptional;
        var wasEasierAlternative = workout.IsEasierAlternative;
        workout.IsOptional = !wasOptional;
        if (wasOptional) workout.IsEasierAlternative = false;
        OnPropertyChanged(nameof(Workouts));
        try
        {
            await _overview.SetSessionOptionalAsync(new SetWorkoutSessionOptionalRequest(
                workout.WorkoutDayId, workout.IsOptional, workout.IsEasierAlternative));
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"[WorkoutViewModel] Toggle optional failed ({ex.GetType().Name}).");
            workout.IsOptional = wasOptional;
            workout.IsEasierAlternative = wasEasierAlternative;
            OnPropertyChanged(nameof(Workouts));
            StatusMessage = Services.Api.ApiFailurePresenter.FromException(ex, "Workout_Overview_UpdateFailed").MessageText;
        }
    }

    /// <summary>The same optimistic toggle for the easier-alternative flag.</summary>
    private async Task ToggleEasierAlternativeAsync(WorkoutItem? workout)
    {
        if (workout is null || !workout.CanMarkEasierAlternative) return;
        StatusMessage = string.Empty;
        var previous = workout.IsEasierAlternative;
        workout.IsEasierAlternative = !previous;
        try
        {
            await _overview.SetSessionOptionalAsync(new SetWorkoutSessionOptionalRequest(
                workout.WorkoutDayId, IsOptional: true, IsEasierAlternative: workout.IsEasierAlternative));
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"[WorkoutViewModel] Toggle easier alternative failed ({ex.GetType().Name}).");
            workout.IsEasierAlternative = previous;
            StatusMessage = Services.Api.ApiFailurePresenter.FromException(ex, "Workout_Overview_UpdateFailed").MessageText;
        }
    }

    /// <summary>Opens the reschedule sheet. Rescheduling is closed for this release, so this refuses even if a caller</summary>
    /// reaches the command behind the hidden entry point.</summary>
    public void StartReschedule(WorkoutItem? workout)
    {
        // Beta 1.0.0 gates rescheduling to 1.1: the entry point stays closed even if a caller
        // reaches the command while the presentation hides it.
        if (!MuscleCuties.Core.Domain.Workout.BetaWorkoutScope.ReschedulingEnabled) return;
        if (workout is null || workout.WorkoutDayId <= 0) return;

        RescheduleStatusMessage = string.Empty;
        ReschedulingWorkout = workout;
        ReschedulingWorkoutTitle = workout.Title;

        if (workout.IsCompleted)
        {
            RescheduleStatusMessage = UiTextCatalog.Get("Workout_Reschedule_Error_Completed");
            AvailableRescheduleDates = [];
            IsRescheduleModalVisible = true;
            return;
        }

        if (InProgressWorkout is { IsInProgress: true } inProgress && inProgress.WorkoutDayId == workout.WorkoutDayId)
        {
            RescheduleStatusMessage = UiTextCatalog.Get("Workout_Reschedule_Error_InProgress");
            AvailableRescheduleDates = [];
            IsRescheduleModalVisible = true;
            return;
        }

        var activeWeekSchedule = _datedSchedule.Where(day => day.WeekIndex == SelectedWeekIndex).ToList();
        var emptyDays = activeWeekSchedule
            .Where(day => day.IsRestDay && (day.Sessions == null || day.Sessions.All(s => s.WorkoutDayId <= 0)))
            .Select(day => new RescheduleDateOption(
                DateOnly.FromDateTime(day.Date),
                day.DayLabel,
                DisplayFormat.DayMonth(day.Date)))
            .ToList();

        AvailableRescheduleDates = new ObservableCollection<RescheduleDateOption>(emptyDays);
        if (emptyDays.Count == 0)
        {
            RescheduleStatusMessage = UiTextCatalog.Get("Workout_Reschedule_NoEmptyDates");
            SelectedRescheduleDate = null;
        }
        else
        {
            SelectRescheduleDate(emptyDays[0]);
        }

        IsRescheduleModalVisible = true;
    }

    /// <summary>Picks the new date and re-evaluates whether the move can be confirmed.</summary>
    public void SelectRescheduleDate(RescheduleDateOption? option)
    {
        if (option is null || !option.IsAvailable) return;
        foreach (var opt in AvailableRescheduleDates)
            opt.IsSelected = opt == option;
        SelectedRescheduleDate = option;
        var warning = UiTextCatalog.Get("Workout_Move_RecoveryWarning");
        if (option.IsWarning) RescheduleStatusMessage = warning;
        else if (RescheduleStatusMessage == warning) RescheduleStatusMessage = string.Empty;
        ConfirmRescheduleCommand.NotifyCanExecuteChanged();
    }

    /// <summary>Closes the sheet and forgets the workout, the date and any message it was showing.</summary>
    public void CloseRescheduleModal()
    {
        IsRescheduleModalVisible = false;
        ReschedulingWorkout = null;
        _movingOccurrenceId = null;
        SelectedRescheduleDate = null;
        RescheduleStatusMessage = string.Empty;
        ConfirmRescheduleCommand.NotifyCanExecuteChanged();
    }

    /// <summary>Moves the session to the chosen date, closing the sheet when rescheduling is unavailable rather than</summary>
    /// leaving a dead confirm button.</summary>
    public async Task ConfirmRescheduleAsync()
    {
        // The ready week's one-date move uses the rolling one-off route, which is open in this release;
        // the legacy day reschedule below stays behind the beta scope gate.
        if (_movingOccurrenceId is { } occurrenceId && PlanChanges is not null)
        {
            if (SelectedRescheduleDate is { IsAvailable: true } target && !IsRescheduleBusy)
                await ConfirmReadyMoveAsync(occurrenceId, target);
            return;
        }

        if (!MuscleCuties.Core.Domain.Workout.BetaWorkoutScope.ReschedulingEnabled)
        {
            CloseRescheduleModal();
            return;
        }

        if (ReschedulingWorkout is null || SelectedRescheduleDate is null || IsRescheduleBusy)
            return;

        // Optimistic concurrency verification:
        // 1. Check if the session is currently in progress
        if (InProgressWorkout is { IsInProgress: true } inProgress &&
            inProgress.WorkoutDayId == ReschedulingWorkout.WorkoutDayId)
        {
            RescheduleStatusMessage = UiTextCatalog.Get("Workout_Reschedule_Error_InProgress");
            return;
        }

        // 2. Check if destination date is already occupied
        var targetDate = SelectedRescheduleDate.Date;
        var occupied = _datedSchedule.Any(day =>
            DateOnly.FromDateTime(day.Date) == targetDate && !day.IsRestDay && day.WorkoutDayId > 0);
        if (occupied)
        {
            RescheduleStatusMessage = UiTextCatalog.Get("Workout_Reschedule_Error_Occupied");
            return;
        }

        IsRescheduleBusy = true;
        ConfirmRescheduleCommand.NotifyCanExecuteChanged();
        try
        {
            await _overview.RescheduleAsync(new RescheduleWorkoutDayRequest(
                ReschedulingWorkout.WorkoutDayId,
                targetDate));

            IsRescheduleModalVisible = false;
            ReschedulingWorkout = null;
            SelectedRescheduleDate = null;
            RescheduleStatusMessage = string.Empty;

            await _loadGate.RunAsync(LoadDataCoreAsync, this, true);
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"[Workout] Reschedule failed ({ex.GetType().Name}).");
            RescheduleStatusMessage = ApiFailurePresenter.FromException(ex, "Workout_Reschedule_Failed").MessageText;
        }
        finally
        {
            IsRescheduleBusy = false;
            ConfirmRescheduleCommand.NotifyCanExecuteChanged();
        }
    }

    /// <summary>The effort wording for the featured card. A strength tag reports a neutral effort, because the tag names</summary>
    /// the activity type and not how heavy the session is.</summary>
    private static string BuildFeaturedIntensity(string tag)
    {
        if (tag.Contains("RECOVERY", StringComparison.OrdinalIgnoreCase))
            return UiTextCatalog.Get("Dashboard_Workout_IntensityLight");

        if (tag.Contains("REST", StringComparison.OrdinalIgnoreCase))
            return UiTextCatalog.Get("Dashboard_Workout_IntensityNone");

        if (tag.Contains("CARDIO", StringComparison.OrdinalIgnoreCase))
            return UiTextCatalog.Get("Dashboard_Workout_IntensitySteady");

        // The tag carries the activity type, not the planned load. "Heavy" was a false claim
        // on general-strength and beginner plans, so strength work reports a neutral effort.
        return UiTextCatalog.Get("Dashboard_Workout_IntensityModerate");
    }

    /// <summary>The spoken description of a day in the strip: its weekday, date, training and that it is today.</summary>
    private static string BuildScheduleDayAccessibility(WorkoutScheduleEntry day)
    {
        var description = UiTextCatalog.Format(
            "Workout_Page_ScheduleDayAccessibility",
            UiTextCatalog.TranslateRuntimeText(day.DayLabel),
            DisplayFormat.DayNumberPadded(day.Date.ToDateTime(TimeOnly.MinValue)),
            UiTextCatalog.TranslateRuntimeText(day.Title));

        return day.IsToday
            ? UiTextCatalog.Format(
                "Workout_Page_ScheduleDayTodayAccessibility",
                description,
                UiTextCatalog.Get("Common_Today"))
            : description;
    }

    /// <summary>A weekday in the reader's language.</summary>
    private static string FormatDayLabel(DayOfWeek dayOfWeek)
    {
        return dayOfWeek switch
        {
            DayOfWeek.Sunday => UiTextCatalog.Get("Workout_Schedule_DaySunday"),
            DayOfWeek.Monday => UiTextCatalog.Get("Workout_Schedule_DayMonday"),
            DayOfWeek.Tuesday => UiTextCatalog.Get("Workout_Schedule_DayTuesday"),
            DayOfWeek.Wednesday => UiTextCatalog.Get("Workout_Schedule_DayWednesday"),
            DayOfWeek.Thursday => UiTextCatalog.Get("Workout_Schedule_DayThursday"),
            DayOfWeek.Friday => UiTextCatalog.Get("Workout_Schedule_DayFriday"),
            DayOfWeek.Saturday => UiTextCatalog.Get("Workout_Schedule_DaySaturday"),
            _ => string.Empty
        };
    }

    /// <summary>Localizes an off-plan workout's short day label, which may arrive as an English key.</summary>
    private static string LocalizeFallbackDayLabel(string label) => label switch
    {
        "MON" => FormatDayLabel(DayOfWeek.Monday),
        "TUE" => FormatDayLabel(DayOfWeek.Tuesday),
        "WED" => FormatDayLabel(DayOfWeek.Wednesday),
        "THU" => FormatDayLabel(DayOfWeek.Thursday),
        "FRI" => FormatDayLabel(DayOfWeek.Friday),
        "SAT" => FormatDayLabel(DayOfWeek.Saturday),
        "SUN" => FormatDayLabel(DayOfWeek.Sunday),
        _ => UiTextCatalog.TranslateRuntimeText(label)
    };

    /// <summary>The full weekday name in the app language, used by the weekly agenda header.</summary>
    private static string FullDayLabel(DayOfWeek dayOfWeek)
    {
        return dayOfWeek switch
        {
            DayOfWeek.Sunday => UiTextCatalog.Get("Workout_Generation_FullDaySunday"),
            DayOfWeek.Monday => UiTextCatalog.Get("Workout_Generation_FullDayMonday"),
            DayOfWeek.Tuesday => UiTextCatalog.Get("Workout_Generation_FullDayTuesday"),
            DayOfWeek.Wednesday => UiTextCatalog.Get("Workout_Generation_FullDayWednesday"),
            DayOfWeek.Thursday => UiTextCatalog.Get("Workout_Generation_FullDayThursday"),
            DayOfWeek.Friday => UiTextCatalog.Get("Workout_Generation_FullDayFriday"),
            DayOfWeek.Saturday => UiTextCatalog.Get("Workout_Generation_FullDaySaturday"),
            _ => string.Empty
        };
    }

    /// <summary>Raises the workout state properties.</summary>
    private void NotifyWorkoutStateProperties()
    {
        UpdateOverviewStatusTransitions();
        OnPropertyChanged(nameof(HasNoPlan));
        OnPropertyChanged(nameof(ShowNoPlanPrompt));
        OnPropertyChanged(nameof(HasWorkouts));
        OnPropertyChanged(nameof(HasNoWorkouts));
        OnPropertyChanged(nameof(HasScheduleDays));
        OnPropertyChanged(nameof(HasNoScheduleDays));
        OnPropertyChanged(nameof(ActivePlanTitle));
        OnPropertyChanged(nameof(PlanSummaryText));
        OnPropertyChanged(nameof(HasPlanWeeks));
        OnPropertyChanged(nameof(ShowEmptyWorkouts));
        OnPropertyChanged(nameof(ShowWorkoutAgenda));
        OnPropertyChanged(nameof(EmptyWorkoutsTitle));
        OnPropertyChanged(nameof(EmptyWorkoutsSubtitle));
        OnPropertyChanged(nameof(EmptyWorkoutsButtonText));
        OnPropertyChanged(nameof(EmptyWorkoutsButtonVisible));
        EmptyWorkoutsActionCommand.NotifyCanExecuteChanged();
        GeneratePlanCommand.NotifyCanExecuteChanged();
    }

    /// <summary>Refreshes the plan flags when the name changes.</summary>
    partial void OnActivePlanNameChanged(string? value)
    {
        NotifyWorkoutStateProperties();
    }

    /// <summary>Refreshes the workout flags when the list changes.</summary>
    partial void OnWorkoutsChanged(ObservableCollection<WorkoutItem> value)
    {
        RefreshTrainRows();
        NotifyWorkoutStateProperties();
    }

    /// <summary>Refreshes the schedule flags when the days change.</summary>
    partial void OnScheduleDaysChanged(ObservableCollection<ScheduleDayItem> value)
    {
        OnPropertyChanged(nameof(HasScheduleDays));
        OnPropertyChanged(nameof(HasNoScheduleDays));
    }

    /// <summary>Refreshes the command states when busy changes.</summary>
    partial void OnIsBusyChanged(bool value)
    {
        NotifyWorkoutStateProperties();
    }

    /// <summary>Refreshes the state flags when the load fails.</summary>
    partial void OnHasOverviewErrorChanged(bool value)
    {
        NotifyReadyPresentation();
        NotifyWorkoutStateProperties();
    }

    partial void OnIsLoadErrorChanged(bool value)
    {
        NotifyWorkoutStateProperties();
    }

    /// <summary>Refreshes the injury banner when injuries change.</summary>
    partial void OnHasActiveInjuriesChanged(bool value)
    {
        UpdateOverviewStatusTransitions();
    }

    /// <summary>Loads what the user's injuries do to the plan. The banner is advisory, so a failure leaves the plan usable</summary>
    /// instead of failing the page.</summary>
    private async Task LoadInjuryBannerAsync(int revision)
    {
        // The safety banner is advisory. A failure here must never hide an otherwise usable plan.
        try
        {
            var impact = await _injuries.GetImpactAsync();
            if (revision != _loadGate.Revision)
                return;

            HasActiveInjuries = impact.HasActiveInjuries;
            InjuryBannerSummary = impact.Summary;
            BlockedExerciseNames = new ObservableCollection<string>(impact.BlockedExercises);
            RehabExerciseNames = new ObservableCollection<string>(impact.RehabExercises);
            BlockedCardioNames = new ObservableCollection<string>(
                impact.BlockedActivities.Select(StrengthPlanGenerationDisplayMapper.BlockedActivityLabel));
            NotifyInjuryBannerProperties();
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"[Workout] Injury banner unavailable ({ex.GetType().Name}).");
        }
    }

    /// <summary>Raises the injury banner properties.</summary>
    private void NotifyInjuryBannerProperties()
    {
        OnPropertyChanged(nameof(HasBlockedExercises));
        OnPropertyChanged(nameof(InjuryBannerDetail));
        OnPropertyChanged(nameof(HasRehabExercises));
        OnPropertyChanged(nameof(HasBlockedCardio));
    }
}

