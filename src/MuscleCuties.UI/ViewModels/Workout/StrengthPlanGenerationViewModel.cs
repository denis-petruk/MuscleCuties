using System.ComponentModel;
using Microsoft.Maui.ApplicationModel;
using MuscleCuties.Infrastructure.ApiClient;
using MuscleCuties.UI.Services.Api;
using MuscleCuties.UI.Services.Navigation;
using MuscleCuties.UI.Services.Workout;
using MuscleCuties.UI.ViewModels.Common;
using MuscleCuties.UI.ViewModels.Profile;
using MuscleCuties.UseCases.Features.Caching;
using MuscleCuties.UseCases.Features.Profile.PersonalInfo.Contracts;
using MuscleCuties.UseCases.Features.Profile.WorkoutPreferences;
using MuscleCuties.UseCases.Features.Workout.Archive;
using MuscleCuties.UseCases.Features.Workout.Contracts;
using MuscleCuties.UseCases.Features.Workout.Overview;
using MuscleCuties.UseCases.Features.Workout.Overview.Contracts;
using MuscleCuties.UseCases.Features.Workout.Planning;

namespace MuscleCuties.UI.ViewModels.Workout;

/// <summary>The action a plan preview's footer leads with.</summary>
public enum PreviewActionState
{
    /// <summary>No preview is open, so the footer has no primary action.</summary>
    None,
    /// <summary>The plan is feasible, so Apply leads and Edit details stays secondary.</summary>
    Apply,
    /// <summary>The plan cannot be applied, so Edit details is the one route out.</summary>
    EditDetails
}

/// <summary>The generation flow: the athlete's answers, the preview the server returns, the gaps that block it, and</summary>
/// the single route from preview to an applied plan.</summary>
public partial class StrengthPlanGenerationViewModel : ObservableObject, IPageLoadAware, IDisposable
{
    internal const string OfferedStrengthStyleContextKey = "offered-strength-style";
    private const int NoPolicyReasons = 0;
    private const string MovementOmittedAdvisoryPrefix = "MovementOmitted:";
    private const long InitialAnswersVersion = 0;
    private const string NoStatusMessage = "";
    private const int RecentWorkoutArchiveLimit = 100;
    private const int DaysPerHistoryPeriod = 7;
    private const int RecentHistoryPeriodCount = 4;
    private const int RecentHistoryWindowDays = DaysPerHistoryPeriod * RecentHistoryPeriodCount;
    private const int DefaultSessionWarmupMinutes = 5;
    private const int DefaultSessionCooldownMinutes = 5;
    private const int LeaseRenewalIntervalMinutes = 2;
    private static readonly TimeSpan LeaseRenewalInterval = TimeSpan.FromMinutes(LeaseRenewalIntervalMinutes);

    private const string PlanChangedKey = "Workout_Generation_PlanChanged";
    private const string ConnectionErrorKey = "Workout_Generation_ConnectionError";
    private const string RequiredAnswersKey = "Workout_Generation_RequiredAnswers";
    private const string AcceptUnavailableKey = "Workout_Generation_AcceptUnavailable";
    private const string AcceptFailedKey = "Workout_Generation_AcceptFailed";
    private const string AppliedTrainNavigationFailedKey = "Workout_Generation_AppliedTrainNavigationFailed";
    private const string StrengthPreferenceRequiredKey = "Workout_Generation_StrengthPreferenceRequired";
    private const string AvailableDaysMissingKey = "Workout_Generation_AvailableDaysMissing";
    private const string LoadFailedKey = "Workout_Generation_LoadFailed";
    private const string CreateFailedKey = "Workout_Generation_CreateFailed";
    private const string OptionalActivitiesSkippedKey = "Workout_Generation_OptionalActivitiesSkipped";
    private const string PreviewNotSavedKey = "Workout_Generation_PreviewNotSaved";
    private const string ReplacementSummaryKey = "Workout_Generation_ReplacementSummary";
    private const string ReplacementDisclosureKey = "Workout_Generation_ReplacesActivePlanNotice";
    private const string ReplacementApplyNoticeKey = "Workout_Generation_ApplyReplacesActivePlan";
    private const string SwitchStyleFailedKey = "Workout_Generation_SwitchStyleFailed";
    private const string ExploreOtherFeaturesKey = "Workout_Generation_ExploreOtherFeatures";
    private const string NoSavedWorkoutHistoryKey = "Workout_Generation_NoSavedWorkoutHistory";
    private const string NoRecentWorkoutHistoryKey = "Workout_Generation_NoRecentWorkoutHistory";
    private const string RecentHistorySummaryKey = "Workout_Generation_RecentHistorySummary";
    private const string HistoryUnavailableKey = "Workout_Generation_HistoryUnavailable";
    private const string HideTrainingDetailsKey = "Workout_Generation_HideTrainingDetails";
    private const string EditTrainingDetailsKey = "Workout_Generation_EditTrainingDetails";
    private const string EvidenceYesKey = "Workout_Generation_EvidenceYes";
    private const string EvidenceNoKey = "Workout_Generation_EvidenceNo";
    private const string SwimmingContinuousKey = "Workout_Generation_SwimmingContinuous";
    private const string SwimmingIntervalsKey = "Workout_Generation_SwimmingIntervals";
    private const string YogaGentleKey = "Workout_Generation_YogaGentle";
    private const string YogaDemandingKey = "Workout_Generation_YogaDemanding";
    private const string SavedAvailabilityFormatKey = "Workout_Generation_SavedAvailabilityFormat";
    private const string RecentWeekLastSevenDaysKey = "Workout_Generation_RecentWeekLastSevenDays";
    private const string RecentWeekRangeFormatKey = "Workout_Generation_RecentWeekRangeFormat";
    private const string RecentWeekAccessibilityFormatKey = "Workout_Generation_RecentWeekAccessibilityFormat";
    private const int HistoryStartOffset = 0;
    private const int HistoryOffsetOne = 1;

    private static readonly WorkoutActivityDto[] StrengthActivities = WorkoutPlanningConstants.StrengthActivities;
    private static readonly DayOfWeek[] CalendarWeekdays =
    [
        DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday,
        DayOfWeek.Friday, DayOfWeek.Saturday, DayOfWeek.Sunday
    ];

    private readonly IStrengthPlanProposalClientV020 _proposalClient;
    private readonly IProfileWorkoutPreferencesUseCase _preferences;
    private readonly IWorkoutArchiveUseCase _workoutArchive;
    private readonly IProfileRefreshNotifier _refreshNotifier;
    private readonly Func<Task> _navigateBackAsync;
    private readonly Func<Task> _navigateToTrainAsync;
    private readonly Func<Task> _navigateToWorkoutPreferencesAsync;
    private readonly INavigationContextService? _navigationContext;
    private readonly Func<string, Task<bool>>? _confirmReplacementAsync;
    private readonly Func<string, Task>? _showCoverageNoticeAsync;
    private readonly Func<Task>? _navigateToDashboardAsync;
    private readonly IWorkoutAccountCalendarClient? _accountCalendar;
    private readonly IWorkoutOverviewUseCase? _overview;
    private readonly IProfilePersonalInfoUseCase? _personalInfo;
    private int? _trainingExperienceLevel;
    private WorkoutPreferencesDto? _draftPreferences;
    private SavedActivityAnswersDto? _savedAnswers;
    private ActivityAnswersPendingSave? _pendingAnswerSave;
    private bool _safetyPlanChanged;
    private HashSet<WorkoutActivityDto> _selectedProfileActivities = [];
    private DayOfWeek[] _availableWeekdays = [];
    private WorkoutActivityDto? _historyActivity;
    private StrengthPlanProposalCreatedV020? _proposal;
    private bool _proposalInvalidated;
    private bool _showMissingAnswers;
    private bool _hasExistingPlan;
    private AcceptStrengthPlanProposalRequestV020? _pendingAcceptance;
    private Guid? _activeOtherProposalId;
    private CancellationTokenSource? _leaseRenewalCancellation;
    /// <summary>Navigation context key that marks plan setup as the last onboarding step.</summary>
    public const string OnboardingPlanStepContextKey = "OnboardingPlanStep";
    private bool _historyWasSelfReported;
    private bool _isOnboardingPlanStep;

    // PG01/CR01: an in-flight generation may only publish, lease or activate while it is still the
    // current appearance's current request. The page bumps this on entry and departure.
    private long _generationVersion;
    private readonly CachedScreen<StrengthPlanFormCopy>? _formScreen;
    private readonly Func<CancellationToken, Task<Guid?>>? _accountIdProvider;
    private readonly Task _savedCopyShown;
    private bool _inputsKnown;
    private DateOnly[] _historyDates = [];
    private bool _isAppearanceCurrent = true;
    private bool _foregroundIntent;
    private ApiFailureNotice? _lastPlanningFailure;

    [ObservableProperty] private ObservableCollection<StrengthPlanRecentWeekDisplay> _recentTrainingWeeks = [];
    [ObservableProperty] private ObservableCollection<StrengthPlanSessionDisplay> _strengthPreviewSessions = [];
    [ObservableProperty] private ObservableCollection<MixedActivityDayDisplay> _mixedActivityDays = [];
    [ObservableProperty] private string _restDaysSummary = NoStatusMessage;
    [ObservableProperty] private ObservableCollection<MixedActivityDecisionDisplay> _activityDecisions = [];
    [ObservableProperty] private ObservableCollection<string> _scheduleInputReasons = [];
    [ObservableProperty] private ObservableCollection<string> _previewLimitations = [];
    [ObservableProperty] private ObservableCollection<string> _previewNotes = [];
    [ObservableProperty] private ObservableCollection<string> _previewDetailNotes = [];
    [ObservableProperty] private StrengthPlanActivityChoice? _selectedActivity;
    [ObservableProperty] private ObservableCollection<StrengthPlanActivityChoice> _fittingStrengthStyleChoices = [];
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StrengthStyleText), nameof(StrengthStyleSpokenText))]
    private StrengthPlanActivityChoice? _selectedFittingStrengthStyle;
    [ObservableProperty] private ObservableCollection<StrengthPlanActivityChoice> _hiitUnderlyingCardioActivities = [];
    [ObservableProperty] private StrengthPlanActivityChoice? _selectedHiitUnderlyingCardioActivity;
    [ObservableProperty] private HiitEligibilityEvidenceCaptureViewModel _hiitEvidenceCapture = new();
    [ObservableProperty] private StrengthPlanPreviewResponseV020? _preview;
    [ObservableProperty] private string _consistentWeeks = string.Empty;
    [ObservableProperty] private string _averageSessionsPerWeek = string.Empty;
    [ObservableProperty] private string _daysSinceLastSession = string.Empty;
    [ObservableProperty] private string _warmupMinutes = DefaultSessionWarmupMinutes.ToString(CultureInfo.InvariantCulture);
    [ObservableProperty] private string _cooldownMinutes = DefaultSessionCooldownMinutes.ToString(CultureInfo.InvariantCulture);
    [ObservableProperty] private ObservableCollection<ActivityEvidenceAnswerChoice> _evidenceYesNoChoices = [];
    [ObservableProperty] private ObservableCollection<ActivityEvidenceAnswerChoice> _swimmingStyleChoices = [];
    [ObservableProperty] private ObservableCollection<ActivityEvidenceAnswerChoice> _yogaContentChoices = [];
    [ObservableProperty] private ActivityEvidenceAnswerChoice? _selectedSwimmingFacilityAccessChoice;
    [ObservableProperty] private ActivityEvidenceAnswerChoice? _selectedIndependentSwimmingChoice;
    [ObservableProperty] private ActivityEvidenceAnswerChoice? _selectedSwimmingStyleChoice;
    [ObservableProperty] private ActivityEvidenceAnswerChoice? _selectedRopeClimbingCompetenceChoice;
    [ObservableProperty] private ActivityEvidenceAnswerChoice? _selectedClimbingInstructionChoice;
    [ObservableProperty] private ActivityEvidenceAnswerChoice? _selectedYogaContentChoice;
    [ObservableProperty] private bool? _hasSwimmingFacilityAccess;
    [ObservableProperty] private bool? _canSwimIndependently;
    [ObservableProperty] private bool? _wantsContinuousSwimming;
    [ObservableProperty] private bool? _hasRopeClimbingCompetence;
    [ObservableProperty] private bool? _appropriateClimbingInstructionAvailable;
    [ObservableProperty] private bool? _isDemandingYogaContent;
    [ObservableProperty] private string _statusMessage = NoStatusMessage;
    [ObservableProperty] private string _recentTrainingSummary = string.Empty;
    [ObservableProperty] private bool _isTrainingDetailsExpanded;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private bool _isLoadingData;
    [ObservableProperty] private bool _isLoadError;
    [ObservableProperty] private bool _isProposalAccepted;
    [ObservableProperty] private bool _isTrainNavigationPending;

    /// <summary>Takes the clients and the navigation callbacks.</summary>
    public StrengthPlanGenerationViewModel(
        IStrengthPlanProposalClientV020 proposalClient,
        IProfileWorkoutPreferencesUseCase preferences,
        IWorkoutArchiveUseCase workoutArchive,
        IProfileRefreshNotifier refreshNotifier,
        Func<Task> navigateBackAsync,
        Func<Task> navigateToTrainAsync,
        Func<Task> navigateToWorkoutPreferencesAsync,
        INavigationContextService? navigationContext = null,
        Func<string, Task<bool>>? confirmReplacementAsync = null,
        Func<Task>? navigateToDashboardAsync = null,
        IWorkoutAccountCalendarClient? accountCalendar = null,
        IWorkoutOverviewUseCase? overview = null,
        IProfilePersonalInfoUseCase? personalInfo = null,
        Func<string, Task>? showCoverageNoticeAsync = null,
        CachedScreen<StrengthPlanFormCopy>? formScreen = null,
        Func<CancellationToken, Task<Guid?>>? accountIdProvider = null,
        bool hasPlanOnTrain = false)
    {
        _personalInfo = personalInfo;
        _showCoverageNoticeAsync = showCoverageNoticeAsync;
        _proposalClient = proposalClient;
        _preferences = preferences;
        _workoutArchive = workoutArchive;
        _refreshNotifier = refreshNotifier;
        _navigateBackAsync = navigateBackAsync;
        _navigateToTrainAsync = navigateToTrainAsync;
        _navigateToWorkoutPreferencesAsync = navigateToWorkoutPreferencesAsync;
        _navigationContext = navigationContext;
        _confirmReplacementAsync = confirmReplacementAsync;
        _navigateToDashboardAsync = navigateToDashboardAsync;
        _accountCalendar = accountCalendar;
        _overview = overview;
        EvidenceYesNoChoices = CreateYesNoChoices();
        SwimmingStyleChoices = CreateSwimmingStyleChoices();
        YogaContentChoices = CreateYogaContentChoices();

        LoadCommand = new AsyncRelayCommand(LoadAsync, () => CanRetryLoad);
        ToggleTrainingDetailsCommand = new RelayCommand(ToggleTrainingDetails, CanToggleTrainingDetails);
        CreateProposalCommand = new AsyncRelayCommand(CreateProposalAsync, CanCreateProposal);
        AcceptProposalCommand = new AsyncRelayCommand(AcceptProposalAsync, CanAcceptProposal);
        EditDetailsCommand = new AsyncRelayCommand(EditDetailsAsync, CanEditDetails);
        ClosePreviewCommand = new AsyncRelayCommand(DismissPreviewAsync, CanClosePreview);
        // Back stays enabled while a request runs: BackAsync closes a visible preview first, so
        // the header button can never be the one control that traps the sheet.
        BackCommand = new AsyncRelayCommand(BackAsync);
        OpenTrainCommand = new AsyncRelayCommand(OpenTrainAsync, CanOpenTrain);
        ExploreOtherFeaturesCommand = new AsyncRelayCommand(ExploreOtherFeaturesAsync, CanExploreOtherFeatures);
        TakeOverPreviewCommand = new AsyncRelayCommand(TakeOverPreviewAsync, () => !IsBusy && HasActiveOtherPreview);
        SwitchToGeneralStrengthCommand = new AsyncRelayCommand(SwitchToGeneralStrengthAsync,
            () => !IsBusy && HasIneligibleSavedStyle);

        // The first frame has its final height: Train knows whether there is a plan, the saved copy knows the rest.
        _hasExistingPlan = hasPlanOnTrain;
        _formScreen = formScreen;
        _accountIdProvider = accountIdProvider;
        RecentTrainingSummary = Unknown;
        RecentTrainingWeeks = new(BuildRecentTrainingWeeks([], DateOnly.FromDateTime(DateTime.Now))
            .Select(week => week with { SessionCount = "\u2013" }));
        _savedCopyShown = ShowSavedCopyAsync();
    }

    private const string Unknown = "\u00a0";

    /// <summary>The four weeks are listed only when one of them has a session; otherwise the line above already says it.</summary>
    [ObservableProperty] private bool _hasRecentTraining;

    /// <summary>The days row keeps its place until the saved preferences say there are none.</summary>
    public bool ShowsAvailability => HasSavedAvailability || !_inputsKnown;

    /// <summary>The style row keeps its place until the saved preferences say there is none.</summary>
    public bool ShowsStrengthStyle => HasSavedStrengthActivity || !_inputsKnown;

    /// <summary>The saved style by name.</summary>
    public string StrengthStyleText => SelectedFittingStrengthStyle?.Label ?? SelectedActivity?.Label ?? Unknown;

    /// <summary>How to pick a first weight, said once for the whole week.</summary>
    public string PreviewStartAdvice => Preview is null ? string.Empty : StrengthPlanSessionDisplay.StartAdvice(Preview.Sessions);

    /// <summary>True when the week holds a movement without a known weight.</summary>
    public bool HasPreviewStartAdvice => PreviewStartAdvice.Length > 0;

    /// <summary>How hard every set should be, said once for the week instead of on each exercise.</summary>
    public string PreviewSharedReserve => Preview is null ? string.Empty : StrengthPlanSessionDisplay.SharedReserveText(Preview.Sessions);

    /// <summary>True when the exercises share one effort target.</summary>
    public bool HasPreviewSharedReserve => PreviewSharedReserve.Length > 0;

    /// <summary>The copy of the form for the signed-in account; null when none is wired.</summary>
    private async Task<ScreenScope?> ResolveFormScopeAsync() =>
        _formScreen is not null && _accountIdProvider is not null &&
        await _accountIdProvider(CancellationToken.None) is { } account ? new ScreenScope(account) : null;

    private async Task ShowSavedCopyAsync()
    {
        try
        {
            if (await ResolveFormScopeAsync() is not { } scope || await _formScreen!.HydrateAsync(scope) is not { } copy) return;
            _hasExistingPlan |= copy.HasPlan;
            ShowInputs(copy.ActivityTypes, copy.AvailableWeekdays);
            ShowHistory([.. copy.SessionDates], DateOnly.FromDateTime(DateTime.Now));
            OnPropertyChanged(nameof(HasExistingPlan));
            OnPropertyChanged(nameof(ShowsReplacementDisclosure));
            OnPropertyChanged(nameof(CanOfferExploreOtherFeatures));
            NotifyCommandStates();
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Trace.WriteLine($"[StrengthPlanGeneration] Saved copy unavailable ({exception.GetType().Name}).");
        }
    }

    private async Task SaveFormCopyAsync(WorkoutPreferencesDto preferences)
    {
        if (await ResolveFormScopeAsync() is not { } scope) return;
        var copy = new StrengthPlanFormCopy([.. preferences.ActivityTypes], [.. preferences.AvailableWeekdays ?? []],
            _historyDates, _hasExistingPlan);
        await _formScreen!.RefreshAsync(scope, _ => Task.FromResult(copy), _ => { });
    }

    /// <summary>Shows the saved days and strength style.</summary>
    private void ShowInputs(IReadOnlyList<int> activityTypes, IReadOnlyList<int>? weekdays)
    {
        _inputsKnown = true;
        _availableWeekdays = NormalizeWeekdays(weekdays);
        UpdateSelectedProfileActivities(activityTypes);
        NotifyAvailabilityChanged();
        var style = activityTypes.Select(activity => (WorkoutActivityDto)activity).Where(StrengthActivities.Contains).ToArray();
        SelectedActivity = style.Length == 0
            ? null
            : new StrengthPlanActivityChoice(style[0], StrengthPlanGenerationDisplayMapper.ActivityLabel(style[0]),
                StrengthPlanGenerationDisplayMapper.StrengthPlanDescription(style[0]));
        OnPropertyChanged(nameof(ShowsStrengthStyle));
    }

    /// <summary>Switches the plan back to general strength.</summary>
    public AsyncRelayCommand SwitchToGeneralStrengthCommand { get; }

    /// <summary>
    /// C1/OD-7: the saved strength style is one the reviewed templates restrict for this profile. The
    /// setup card states why and offers the switch; the server planner remains authoritative.
    /// </summary>
    public bool HasIneligibleSavedStyle => IsBeforePreview && SelectedActivity is { } saved &&
        !StrengthStyleChoiceEligibilityProjection.IsOffered(saved.Activity, _trainingExperienceLevel);

    /// <summary>Replaces a saved strength style the server would no longer offer with general strength, then reloads so</summary>
    /// the form shows what will actually be planned.</summary>
    private async Task SwitchToGeneralStrengthAsync()
    {
        if (IsBusy || SelectedActivity is not { } saved)
            return;

        IsBusy = true;
        var switched = false;
        try
        {
            var preferences = _draftPreferences ?? await _preferences.LoadAsync();
            if (preferences is null)
                return;

            var general = (int)WorkoutActivityDto.GeneralStrength;
            var activities = preferences.ActivityTypes
                .Where(activity => activity != (int)saved.Activity)
                .Append(general).Distinct().ToArray();
            var durations = preferences.ActivitySessionDurationsMinutes.ToDictionary(pair => pair.Key, pair => pair.Value);
            if (!durations.ContainsKey(general) && durations.TryGetValue((int)saved.Activity, out var minutes))
                durations[general] = minutes;
            durations.Remove((int)saved.Activity);
            var updated = preferences with { ActivityTypes = activities, ActivitySessionDurationsMinutes = durations };
            if (await _preferences.SaveAsync(updated) != WorkoutPreferencesSaveOutcome.Saved)
            {
                StatusMessage = UiTextCatalog.Get(SwitchStyleFailedKey);
                return;
            }

            _refreshNotifier.InvalidateWorkoutAndDashboard();
            switched = true;
        }
        catch (Exception exception)
        {
            System.Diagnostics.Debug.WriteLine(
                $"[StrengthPlanGeneration] Style switch failed: {exception.GetType().Name}.");
            StatusMessage = UiTextCatalog.Get(SwitchStyleFailedKey);
        }
        finally
        {
            IsBusy = false;
        }

        if (switched)
            await LoadAsync();
    }

    /// <summary>Reads the athlete's training experience, which decides which strength styles are offered; without the</summary>
    /// profile port the form stays on its safe default.</summary>
    private async Task LoadTrainingExperienceLevelAsync()
    {
        if (_personalInfo is null)
            return;
        try
        {
            _trainingExperienceLevel = (await _personalInfo.LoadAsync()).Profile?.TrainingExperienceLevel;
        }
        catch (Exception)
        {
            // An unavailable profile restricts nothing on the client; the planner still decides.
            _trainingExperienceLevel = null;
        }
    }

    /// <summary>Loads the generation page.</summary>
    public AsyncRelayCommand LoadCommand { get; }
    /// <summary>Shows or hides the training details.</summary>
    public RelayCommand ToggleTrainingDetailsCommand { get; }
    /// <summary>Creates the plan proposal.</summary>
    public AsyncRelayCommand CreateProposalCommand { get; }
    /// <summary>Accepts the proposal.</summary>
    public AsyncRelayCommand AcceptProposalCommand { get; }
    /// <summary>Returns to the details for editing.</summary>
    public AsyncRelayCommand EditDetailsCommand { get; }
    /// <summary>Closes the preview.</summary>
    public AsyncRelayCommand ClosePreviewCommand { get; }
    /// <summary>Returns to the previous page.</summary>
    public AsyncRelayCommand BackCommand { get; }
    /// <summary>Opens the workout page.</summary>
    public AsyncRelayCommand OpenTrainCommand { get; }
    /// <summary>Leaves generation and opens the other features.</summary>
    public AsyncRelayCommand ExploreOtherFeaturesCommand { get; }
    /// <summary>Takes over the preview another device left open.</summary>
    public AsyncRelayCommand TakeOverPreviewCommand { get; }
    /// <summary>Loads the page's data.</summary>
    public AsyncRelayCommand LoadDataCommand => LoadCommand;

    /// <summary>True when a preview is loaded.</summary>
    public bool HasPreview => Preview is not null;
    /// <summary>True when the preview can still be reviewed.</summary>
    public bool CanReviewPreview => HasPreview && !IsProposalAccepted && !IsTrainNavigationPending;
    /// <summary>True when the details can be edited from the preview.</summary>
    public bool CanEditDetailsFromPreview => CanReviewPreview;
    /// <summary>Which action the preview's footer leads with, so the buttons cannot disagree.</summary>
    public PreviewActionState PreviewPrimaryAction => !CanReviewPreview
        ? PreviewActionState.None
        : HasFeasiblePreview
            ? PreviewActionState.Apply
            : PreviewActionState.EditDetails;
    /// <summary>True when Edit details is the preview's route out and takes the primary emphasis.</summary>
    public bool ShowsEditDetailsPrimary => PreviewPrimaryAction == PreviewActionState.EditDetails;
    /// <summary>True when Apply carries the preview and Edit details stays secondary beside it.</summary>
    public bool ShowsEditDetailsSecondary => PreviewPrimaryAction == PreviewActionState.Apply;
    /// <summary>True when the details can be edited before a preview.</summary>
    public bool CanEditDetailsFromPrerequisites => IsBeforePreview && !IsBusy && !IsProposalAccepted;
    /// <summary>True when the preview can be submitted.</summary>
    public bool HasFeasiblePreview => CanSubmitProposal;
    /// <summary>Any status other than feasible is a limitation the user has to read before applying.</summary>
    public bool HasLimitation => Preview is not null && Preview.Status != "Feasible";
    /// <summary>True when the preview carries a mixed schedule.</summary>
    public bool HasMixedSchedule => Preview?.MixedActivitySchedule is not null;
    /// <summary>True when the schedule has sessions.</summary>
    public bool HasMixedActivitySessions => MixedActivityDays.Count > NoPolicyReasons;
    /// <summary>True when the schedule has no sessions.</summary>
    public bool HasNoMixedActivitySessions => !HasMixedActivitySessions;
    /// <summary>True when rest days are summarised.</summary>
    public bool HasRestDays => !string.IsNullOrWhiteSpace(RestDaysSummary);
    /// <summary>True when the schedule made activity decisions.</summary>
    public bool HasActivityDecisions => ActivityDecisions.Count > NoPolicyReasons;
    /// <summary>True when the plan left movements out, which the preview must disclose rather than pass off as a full</summary>
    /// session.</summary>
    public bool HasOmittedMovements => Preview?.AdvisoryCodes.Any(code =>
        code.StartsWith(MovementOmittedAdvisoryPrefix, StringComparison.Ordinal)) == true;
    /// <summary>Pyramid of disclosures: omitted movements, or an activity that was asked for but scheduled at no
    /// sessions. The strength alternative being declined is not a loss, so it does not count.</summary>
    public bool HasOptionalOmissions => HasOmittedMovements || Preview?.MixedActivitySchedule?.Activities.Any(
        decision => decision.ActivityTypeId != (int)WorkoutActivityDto.RestDay &&
                    decision.ScheduledSessionsPerWeek == NoPolicyReasons &&
                    !decision.ReasonCodes.Contains("StrengthAlternativeNotChosen") &&
                    !decision.ReasonCodes.Contains("ReplacedWithGeneralStrength")) == true;
    /// <summary>True when the activity decisions start expanded.</summary>
    public bool ExpandActivityDecisions => HasLimitation || HasOptionalOmissions;
    /// <summary>True when the schedule reported input reasons.</summary>
    public bool HasScheduleInputReasons => ScheduleInputReasons.Count > NoPolicyReasons;
    /// <summary>True when the preview has notes.</summary>
    public bool HasPreviewNotes => PreviewNotes.Any(note => !string.IsNullOrWhiteSpace(note));
    /// <summary>True when more notes wait under the plan details.</summary>
    public bool HasPreviewDetailNotes => PreviewDetailNotes.Count > NoPolicyReasons;
    /// <summary>True when there is something under the plan details.</summary>
    public bool HasPlanDetails => HasActivityDecisions || HasPreviewDetailNotes;
    /// <summary>True when the preview has strength sessions.</summary>
    public bool HasStrengthPreviewSessions => StrengthPreviewSessions.Count > NoPolicyReasons;
    /// <summary>The day-by-day activity list, shown only when it says more than the strength days above it.</summary>
    public bool ShowsActivitySchedule => HasMixedSchedule && (!HasStrengthPreviewSessions ||
        MixedActivityDays.Sum(day => day.Sessions.Count) > StrengthPreviewSessions.Count);
    /// <summary>True when the chosen strength sessions are summarised.</summary>
    public bool HasChosenStrengthSummary => Preview?.EffectiveActivityTypeId is not null && HasStrengthPreviewSessions;
    /// <summary>Which strength style the plan ended up using and over how many sessions, shown only when sessions exist.</summary>
    public string ChosenStrengthSummary => Preview?.EffectiveActivityTypeId is { } activity
        ? LocalizedFormat.Format("Workout_Generation_ChosenStrengthSummary",
            StrengthPlanGenerationDisplayMapper.ActivityLabel(activity),
            UiTextCatalog.FormatPlural("Workout_Generation_WeeklySummarySessions", StrengthPreviewSessions.Count))
        : string.Empty;
    /// <summary>Names the actual inputs offered when recovery spacing makes the current time too short.</summary>
    public string PreviewEditDetailsText => UiTextCatalog.Get(
        StrengthPlanGenerationDisplayMapper.HasRecoverySpacingDurationLimit(Preview)
            ? "Workout_Generation_EditTrainingDaysOrTime"
            : "Workout_Generation_EditDetails");

    /// <summary>True before a preview is created.</summary>
    public bool IsBeforePreview => Preview is null;
    /// <summary>True when a status message is shown.</summary>
    public bool HasStatusMessage => !string.IsNullOrWhiteSpace(StatusMessage);

    /// <summary>
    /// A missing saved strength activity or a missing valid weekday set blocks generation. The page
    /// must offer the way out of that state instead of leaving the user on a status message.
    /// </summary>
    public bool NeedsPrerequisiteRecovery => IsBeforePreview && !IsBusy && HasStatusMessage &&
        (!HasSavedStrengthActivity || !HasSavedAvailability);

    [System.Diagnostics.CodeAnalysis.SuppressMessage(
        "Performance", "CA1822:Mark members as static",
        Justification = "Target of compiled XAML bindings; must stay an instance member.")]
    /// <summary>Wording for the action that recovers a missing prerequisite.</summary>
    public string PrerequisiteRecoveryActionText =>
        UiTextCatalog.Get("Workout_Generation_PrerequisiteRecoveryAction");

    /// <summary>True when the weekly summary is shown.</summary>
    public bool HasWeeklySummary => Preview is not null;

    /// <summary>
    /// The week's composition in one line: scheduled strength sessions, prescribed working sets and
    /// timed aerobic minutes. Values come from the preview itself, never from a second estimate.
    /// </summary>
    public string WeeklySummaryText
    {
        get
        {
            if (Preview is null)
                return NoStatusMessage;

            var sessions = Preview.Sessions.Count;
            var workingSets = Preview.Sessions.Sum(session => session.Slots.Sum(slot => slot.Sets ?? 0));
            var parts = new List<string>
            {
                UiTextCatalog.FormatPlural("Workout_Generation_WeeklySummarySessions", sessions),
                UiTextCatalog.FormatPlural("Workout_Generation_WeeklySummarySets", workingSets)
            };
            // Strength rows include their optional finisher. Neither part is required aerobic time.
            var aerobic = Preview.MixedActivitySchedule?.Sessions
                .Where(s => (WorkoutActivityDto)s.ActivityTypeId is WorkoutActivityDto.Walking or WorkoutActivityDto.Running
                    or WorkoutActivityDto.Cycling or WorkoutActivityDto.Swimming or WorkoutActivityDto.Rowing
                    or WorkoutActivityDto.Elliptical or WorkoutActivityDto.Hiit)
                .Sum(s => s.DurationMinutes) ?? 0m;
            if (aerobic > 0)
                parts.Add(UiTextCatalog.FormatPlural("Workout_Generation_WeeklySummaryAerobic", (int)Math.Ceiling(aerobic)));
            return string.Join(" · ", parts);
        }
    }
    /// <summary>True when the training history was typed by the user.</summary>
    public bool IsHistorySelfReported => _historyWasSelfReported;
    /// <summary>The training-details toggle reads as edit or hide, following the expanded state.</summary>
    public string TrainingDetailsToggleText => UiTextCatalog.Get(IsTrainingDetailsExpanded
        ? HideTrainingDetailsKey
        : EditTrainingDetailsKey);
    /// <summary>True when the HIIT cardio choice is needed.</summary>
    public bool ShouldShowHiitUnderlyingCardioChoice =>
        _selectedProfileActivities.Contains(WorkoutActivityDto.Hiit) &&
        HiitUnderlyingCardioActivities.Count > NoPolicyReasons;
    /// <summary>True when swimming is one of the chosen activities.</summary>
    public bool IsSwimmingSelected => _selectedProfileActivities.Contains(WorkoutActivityDto.Swimming);
    /// <summary>True when rock climbing is one of the chosen activities.</summary>
    public bool IsRockClimbingSelected => _selectedProfileActivities.Contains(WorkoutActivityDto.RockClimbing);
    /// <summary>True when yoga is one of the chosen activities.</summary>
    public bool IsYogaSelected => _selectedProfileActivities.Contains(WorkoutActivityDto.Yoga);
    /// <summary>Whether the plan still needs the user's swimming facility answer.</summary>
    public bool MissingSwimmingFacility => IsRequiredAnswerMissing(WorkoutActivityRequirements.SwimmingFacilityMissing);
    /// <summary>Whether the plan still needs the user's swimming ability answer.</summary>
    public bool MissingSwimmingAbility => IsRequiredAnswerMissing(WorkoutActivityRequirements.SwimmingAbilityMissing);
    /// <summary>Whether the plan still needs the user's swimming style answer.</summary>
    public bool MissingSwimmingStyle => IsRequiredAnswerMissing(WorkoutActivityRequirements.SwimmingStyleMissing);
    /// <summary>Whether the plan still needs the user's climbing competence answer.</summary>
    public bool MissingClimbingCompetence => IsRequiredAnswerMissing(WorkoutActivityRequirements.ClimbingCompetenceMissing);
    /// <summary>Whether the plan still needs to know whether instruction is available.</summary>
    public bool MissingClimbingInstruction => IsRequiredAnswerMissing(WorkoutActivityRequirements.ClimbingInstructionMissing);
    /// <summary>Whether the plan still needs the user's yoga type answer.</summary>
    public bool MissingYogaType => IsRequiredAnswerMissing(WorkoutActivityRequirements.YogaTypeMissing);
    /// <summary>True when the HIIT cardio choice is required but missing.</summary>
    public bool MissingHiitUnderlyingActivity => _showMissingAnswers && ShouldShowHiitUnderlyingCardioChoice &&
        SelectedHiitUnderlyingCardioActivity is null;
    /// <summary>Offered only when the plan cannot proceed on the chosen activities, so the alternative is not shown as a</summary>
    /// casual detour.</summary>
    public bool CanOfferExploreOtherFeatures =>
        !HasExistingPlan && (IsBeforePreview
            ? IsSwimmingSelected || IsRockClimbingSelected || IsYogaSelected ||
              ShouldShowHiitUnderlyingCardioChoice || HasFittingStrengthStyleChoices
            : HasNoSafeActivityPreview);
    /// <summary>A preview the plan refused for safety or missing answers, but not one that is merely infeasible.</summary>
    public bool HasNoSafeActivityPreview => Preview is
    {
        Status: not "Feasible" and not "RequiredAnswersMissing" and
        not "StrengthStyleChoiceRequired"
    } preview &&
        (preview.MixedActivitySchedule?.Sessions.Count ?? NoPolicyReasons) == NoPolicyReasons;
    /// <summary>Whether applying would replace a plan the user already trains with, which needs saying before it happens.</summary>
    public bool HasExistingPlan => _hasExistingPlan || (_proposal?.ReplacesExistingPlan == true);
    /// <summary>True when another device has a preview open.</summary>
    public bool HasActiveOtherPreview => _activeOtherProposalId.HasValue;
    /// <summary>True when strength styles fit the profile.</summary>
    public bool HasFittingStrengthStyleChoices => FittingStrengthStyleChoices.Count > NoPolicyReasons;
    /// <summary>Whether the preview asks the user to accept starting on less volume than requested.</summary>
    public bool RequiresReducedVolumeAcknowledgment =>
        Preview.RequiresReducedVolumeAcknowledgment();
    [System.Diagnostics.CodeAnalysis.SuppressMessage(
        "Performance", "CA1822:Mark members as static",
        Justification = "Target of compiled XAML bindings; must stay an instance member.")]
    public string ExploreOtherFeaturesButtonText
    {
        get
        {
            var text = UiTextCatalog.Get(ExploreOtherFeaturesKey);
            return !string.Equals(text, ExploreOtherFeaturesKey, StringComparison.Ordinal)
                ? text
                : "Explore other features";
        }
    }
    /// <summary>True when the swimming style can be chosen.</summary>
    public bool CanChooseSwimmingStyle => HasSwimmingFacilityAccess is true && CanSwimIndependently is true;
    /// <summary>The instruction question is only asked when nothing else is missing, so the form never stacks questions the</summary>
    /// user cannot yet answer.</summary>
    public bool ShouldAskClimbingInstruction => MissingRequirements(ignoreClimbingInstruction: true)
        .Contains(WorkoutActivityRequirements.ClimbingInstructionMissing);
    /// <summary>True when the saved availability can be used.</summary>
    public bool HasSavedAvailability => HasValidSavedAvailability;
    /// <summary>True when a strength activity was saved.</summary>
    public bool HasSavedStrengthActivity => SelectedActivity is not null;
    /// <summary>True when plan setup is reached straight from onboarding.</summary>
    public bool IsOnboardingPlanStep => _isOnboardingPlanStep;
    /// <summary>True while the page loads. An open preview owns the surface: the page spinner and its
    /// failure cover must never sit on top of a sheet the user has to dismiss.</summary>
    public bool IsPageLoading => IsLoadingData && !HasPreview;
    /// <summary>True while an action the person started runs. The first load has no progress mark of its own.</summary>
    public bool ShowsActionProgress => IsBusy && !IsLoadingData;
    /// <summary>True when the inputs can still be edited.</summary>
    public bool CanEditInputs => !IsBusy && Preview is null && !IsProposalAccepted && !IsTrainNavigationPending;
    /// <summary>The saved training days as one readable line.</summary>
    public string SavedAvailabilitySummary => LocalizedFormat.Format(
        SavedAvailabilityFormatKey,
        string.Join(", ", _availableWeekdays.Select(StrengthPlanGenerationDisplayMapper.FullWeekdayLabel)));
    /// <summary>The training days row as it is read out: what it is and the full weekday names.</summary>
    public string SavedAvailabilitySpokenText =>
        $"{UiTextCatalog.Get("Workout_Generation_SavedAvailabilityLabel")}, {(_availableWeekdays.Length == 0 ? Unknown : SavedAvailabilitySummary)}";
    /// <summary>The strength style row as it is read out.</summary>
    public string StrengthStyleSpokenText =>
        $"{UiTextCatalog.Get("Workout_Generation_StrengthPlanType")}, {StrengthStyleText}";
    /// <summary>The saved training days as compact labels, for example “Mon · Wed · Fri”.</summary>
    public string SavedAvailabilityDaysText => _availableWeekdays.Length == 0 ? Unknown : string.Join(" · ",
        _availableWeekdays.Select(StrengthPlanGenerationDisplayMapper.ShortWeekdayLabel));
    /// <summary>The single line explaining why the preview is limited, from the preview's own codes.</summary>
    public string PreviewLimitationMessage =>
        StrengthPlanGenerationDisplayMapper.GetPreviewLimitationMessage(Preview);
    /// <summary>Submitting needs an untouched proposal, no acceptance in flight and no navigation already pending.</summary>
    public bool CanSubmitProposal => !_proposalInvalidated && !IsProposalAccepted && !IsTrainNavigationPending &&
        _proposal is { IsPersisted: true, Lease: not null } &&
        Preview?.Status == "Feasible";
    /// <summary>
    /// U-04/U-05: whenever Apply is disabled for the visible preview, the sticky footer states why next
    /// to it, including limitations and a feasible week without strength sessions. A reason the status
    /// line already shows is not repeated.
    /// </summary>
    public bool HasUnavailableApplyReason => CanReviewPreview && !IsBusy &&
        !string.IsNullOrWhiteSpace(UnavailableApplyReason) &&
        !string.Equals(UnavailableApplyReason, StatusMessage, StringComparison.Ordinal);
    /// <summary>Why the plan cannot be applied yet, phrased for the user, or empty when it can.</summary>
    public string UnavailableApplyReason => StrengthPlanGenerationDecisions.ApplyUnavailableReason(
        Preview, _proposal, _proposalInvalidated, _pendingAcceptance is not null);

    /// <summary>
    /// PG01: the initiating Generate/Regenerate action states the consequence of replacing the new
    /// active plan, so no second replacement confirmation is needed for that intent.
    /// </summary>
    public bool ShowsReplacementDisclosure => HasExistingPlan && !IsProposalAccepted;

    /// <summary>G-01: next to Apply, a replacement preview states that Apply replaces the current plan.</summary>
    public bool ShowsReplacementApplyNotice => _proposal?.ReplacesExistingPlan == true && CanReviewPreview;

    [System.Diagnostics.CodeAnalysis.SuppressMessage(
        "Performance", "CA1822:Mark members as static",
        Justification = "Target of compiled XAML bindings; must stay an instance member.")]
    /// <summary>Wording that warns the apply action replaces the current plan.</summary>
    public string ReplacementApplyNoticeText => UiTextCatalog.Get(ReplacementApplyNoticeKey);

    [System.Diagnostics.CodeAnalysis.SuppressMessage(
        "Performance", "CA1822:Mark members as static",
        Justification = "Target of compiled XAML bindings; must stay an instance member.")]
    /// <summary>The fuller replacement disclosure, including what happens to the plan being replaced.</summary>
    public string ReplacementDisclosureText => UiTextCatalog.Get(ReplacementDisclosureKey);

    /// <summary>The typed failure copy shown in the page's foreground state.</summary>
    public string LoadErrorMessage => StatusMessage;

    /// <summary>
    /// PG01: retry is only offered when the outcome permits repeating the same request. An outcome
    /// that needs different input points at editable details instead.
    /// </summary>
    public bool CanRetryLoad => _lastPlanningFailure is null || _lastPlanningFailure.IsRetryable;

    /// <summary>Retry is offered only when repeating the same request can succeed; an outcome that needs different input</summary>
    /// points at the editable details instead.</summary>
    public AsyncRelayCommand? RetryLoadCommand => CanRetryLoad ? LoadCommand : null;

    /// <summary>Records the last planning failure and re-publishes whether retrying is allowed.</summary>
    private void SetLastPlanningFailure(ApiFailureNotice? notice)
    {
        _lastPlanningFailure = notice;
        OnPropertyChanged(nameof(CanRetryLoad));
        OnPropertyChanged(nameof(RetryLoadCommand));
        OnPropertyChanged(nameof(LoadErrorMessage));
        LoadCommand.NotifyCanExecuteChanged();
    }

    /// <summary>
    /// CR01: the page enters a new appearance. Work started by the previous appearance is no longer
    /// allowed to publish a preview, start a lease or activate a plan.
    /// </summary>
    public void NotifyAppearanceEntered()
    {
        _isAppearanceCurrent = true;
        _generationVersion++;
    }

    /// <summary>Marks the page as gone and invalidates work started for it, so a late response cannot navigate or overwrite</summary>
    /// the next visit.</summary>
    public void NotifyAppearanceExited()
    {
        _isAppearanceCurrent = false;
        _generationVersion++;
    }

    /// <summary>True when the request version is still the current one.</summary>
    private bool IsCurrentGeneration(long requestVersion) =>
        WorkoutPlanningFlow.IsCurrentGeneration(_isAppearanceCurrent, requestVersion, _generationVersion);

    /// <summary>The saved training days are usable only between the smallest and largest number of days the planner</summary>
    /// accepts.</summary>
    private bool HasValidSavedAvailability =>
        _availableWeekdays.Length is >= WorkoutPreferencesConstraints.MinimumAvailableWeekdays and
            <= WorkoutPreferencesConstraints.MaximumAvailableWeekdays;

    /// <summary>True when a required answer is still missing.</summary>
    private bool HasMissingRequiredAnswers() => MissingRequirements().Count > NoPolicyReasons ||
        (ShouldShowHiitUnderlyingCardioChoice &&
         !HiitEvidenceCapture.IsComplete(DateOnly.FromDateTime(DateTime.Now),
             SelectedHiitUnderlyingCardioActivity?.Activity));

    /// <summary>True when this answer is required and missing.</summary>
    private bool IsRequiredAnswerMissing(string code) => _showMissingAnswers && MissingRequirements().Contains(code);

    /// <summary>The requirement codes the user still has to answer.</summary>
    private IReadOnlyList<string> MissingRequirements(bool ignoreClimbingInstruction = false) =>
        WorkoutActivityRequirements.Missing(_selectedProfileActivities,
            CurrentActivityEvidence(ignoreClimbingInstruction), DateOnly.FromDateTime(DateTime.Now));

    /// <summary>The activity evidence built from the answers.</summary>
    private ActivityEligibilityInputV020[] CurrentActivityEvidence(bool ignoreClimbingInstruction = false) =>
        StrengthPlanActivityEvidenceMapper.Create(_selectedProfileActivities, HasSwimmingFacilityAccess,
                CanSwimIndependently, WantsContinuousSwimming, HasRopeClimbingCompetence,
                ignoreClimbingInstruction ? null : AppropriateClimbingInstructionAvailable, IsDemandingYogaContent)
            .Select(answer => answer with
            {
                ActivityHistory = _savedAnswers?.ActivityEligibilityEvidence
                    .FirstOrDefault(previous => previous.Activity == answer.Activity)?.ActivityHistory
            }).ToArray();

    // Closing the preview returns to wherever generation started. The builder stays on screen only
    // when a safety answer is still missing and preferences have to change before previewing again.
    /// <summary>Closing the preview must keep the builder on screen when a safety answer is still missing, because</summary>
    /// preferences have to change before another preview is possible.</summary>
    private bool RequiresSafetyInput => _safetyPlanChanged || HasMissingRequiredAnswers();

    /// <summary>Closes the preview and returns to wherever generation started, staying on the builder when a safety answer</summary>
    /// is still missing.</summary>
    private async Task DismissPreviewAsync()
    {
        // During onboarding there is no plan yet to return to in Train: closing the preview must
        // land back on the builder, never on an empty Train tab with no plan. The builder's own
        // Back button remains the deliberate exit.
        var keepBuilder = RequiresSafetyInput || IsOnboardingPlanStep || !HasExistingPlan;
        await ClosePreviewSurfaceAsync();
        if (keepBuilder && !IsTrainNavigationPending)
            return;

        // Closing returns to the training surface. Popping ".." here assumed a pushed page and left a
        // root-opened builder on screen, so the destination is explicit instead.
        try
        {
            await _navigateToTrainAsync();
        }
        catch (Exception exception)
        {
            System.Diagnostics.Debug.WriteLine(
                $"[StrengthPlanGeneration] Return to Train after closing the preview failed: {exception.GetType().Name}.");
        }
    }

    /// <summary>Releases the lease of a proposal that is no longer current, so an abandoned proposal does not hold the</summary>
    /// user's plan slot.</summary>
    private async Task DiscardStaleProposalAsync(StrengthPlanProposalCreatedV020? proposal)
    {
        _proposal = null;
        if (proposal?.Lease is not { } lease)
            return;

        try
        {
            await _proposalClient.CloseAsync(
                new PlanningLeaseRequest(proposal.ProposalId, lease.LeaseId, lease.Fence));
        }
        catch (Exception)
        {
            // The server lease expires on its own; nothing else may be published for this request.
        }
    }

    /// <summary>
    /// PG01: one visible recovery state keeps the server's own status, category and reference. The
    /// localized reference is appended only when the server actually sent one.
    /// </summary>
    private static string DescribePlanningFailure(PlanningRequestFailedException failure)
    {
        var notice = ApiFailurePresenter.FromException(failure, ConnectionErrorKey);
        return ComposeNotice(notice);
    }

    /// <summary>The notice text with its reference line.</summary>
    private static string ComposeNotice(ApiFailureNotice notice) =>
        string.IsNullOrEmpty(notice.ReferenceText)
            ? notice.MessageText
            : $"{notice.MessageText} {notice.ReferenceText}";

    /// <summary>Loads the form: saved preferences, history and the activity answers already on file.</summary>
    private async Task LoadAsync()
    {
        IsLoadError = false;
        IsLoadingData = true;
        _foregroundIntent = false;
        _showMissingAnswers = false;
        NotifyMissingAnswers();
        SetLastPlanningFailure(null);
        await _savedCopyShown;
        var generation = ++_generationVersion;
        if (!IsTrainNavigationPending)
        {
            IsProposalAccepted = false;
            if (Preview is not null)
                await ClosePreviewAsync();
        }
        IsBusy = true;
        StatusMessage = NoStatusMessage;
        try
        {
            if (_accountCalendar is not null)
                await _accountCalendar.UpdateForegroundTimeZoneAsync();
            if (_overview is not null)
                _hasExistingPlan = (await _overview.LoadAsync(new WorkoutOverviewRequest(DateOnly.FromDateTime(DateTime.Now)))).PlanName is not null;
            OnPropertyChanged(nameof(HasExistingPlan));
            OnPropertyChanged(nameof(ShowsReplacementDisclosure));
            OnPropertyChanged(nameof(CanOfferExploreOtherFeatures));
            _activeOtherProposalId = (await _proposalClient.GetActivePreviewAsync()).ProposalId;
            OnPropertyChanged(nameof(HasActiveOtherPreview));

            if (_navigationContext?.TryTake<bool>(OnboardingPlanStepContextKey, out var onboardingPlanStep) == true)
            {
                _isOnboardingPlanStep = onboardingPlanStep;
                OnPropertyChanged(nameof(IsOnboardingPlanStep));
            }

            // A draft belongs to the navigation that produced it. Keeping a previously consumed draft
            // here made every later visit reuse preferences the user had since changed, so the page
            // now falls back to the persisted preferences unless a fresh draft was just handed over.
            _draftPreferences = null;
            if (_navigationContext?.TryTake<WorkoutPreferencesDto>(ProfileWorkoutPreferencesViewModel.DraftPreferencesContextKey, out var draft) == true)
            {
                // A draft can only drive generation when it names a strength activity. A draft with
                // none (for example after the user removed strength from the activity list) used to
                // hijack the page and block both the preview and the recovery route, so it is
                // discarded and the persisted preferences decide the page's state instead.
                if (draft is { } usableDraft
                    && (usableDraft.ActivityTypes ?? []).Any(value =>
                        StrengthActivities.Contains((WorkoutActivityDto)value)))
                    _draftPreferences = usableDraft;
            }
            var preferences = _draftPreferences ?? await _preferences.LoadAsync();
            preferences ??= new WorkoutPreferencesDto(
                ActivityTypes: [],
                AvailableWeekdays: [],
                ActivitySessionDurationsMinutes: new Dictionary<int, int>());

            ShowInputs(preferences.ActivityTypes, preferences.AvailableWeekdays);
            _savedMinutes = preferences.ActivitySessionDurationsMinutes;
            _savedAnswers = await _proposalClient.ReadAnswersAsync();
            PrefillActivityAnswers(_savedAnswers);

            if (_navigationContext?.TryTake<WorkoutActivityDto>(OfferedStrengthStyleContextKey, out var offeredStyle) == true &&
                StrengthActivities.Contains(offeredStyle) && preferences.ActivityTypes.Contains((int)offeredStyle))
            {
                SelectedFittingStrengthStyle = new StrengthPlanActivityChoice(offeredStyle,
                    StrengthPlanGenerationDisplayMapper.ActivityLabel(offeredStyle));
            }

            if (string.IsNullOrWhiteSpace(WarmupMinutes))
                WarmupMinutes = DefaultSessionWarmupMinutes.ToString(CultureInfo.InvariantCulture);
            if (string.IsNullOrWhiteSpace(CooldownMinutes))
                CooldownMinutes = DefaultSessionCooldownMinutes.ToString(CultureInfo.InvariantCulture);

            await LoadRecentWorkoutHistoryAsync(DateOnly.FromDateTime(DateTime.Now));
            await LoadTrainingExperienceLevelAsync();
            OnPropertyChanged(nameof(HasIneligibleSavedStyle));
            if (_draftPreferences is null) await SaveFormCopyAsync(preferences);

            var missingPrerequisites = CollectMissingPrerequisites();
            if (missingPrerequisites.Count > 0)
            {
                StatusMessage = string.Join(" ", missingPrerequisites);
                OnPropertyChanged(nameof(NeedsPrerequisiteRecovery));
            }
            else
            {
                // Required-answer messages wait for the first Preview/Create attempt instead of
                // appearing in red before the user has touched the pickers.
                NotifyMissingAnswers();
            }

            OnPropertyChanged(nameof(NeedsPrerequisiteRecovery));
            CreateProposalCommand.NotifyCanExecuteChanged();
        }
        catch (WorkoutPreviewAlreadyOpenException)
        {
            try
            {
                _activeOtherProposalId = (await _proposalClient.GetActivePreviewAsync()).ProposalId;
                OnPropertyChanged(nameof(HasActiveOtherPreview));
                StatusMessage = UiTextCatalog.Get("Workout_Generation_ActivePreviewElsewhere");
            }
            catch (Exception ex)
            {
                Trace.WriteLine($"[StrengthPlanGeneration] Active preview lookup failed ({ex.GetType().Name}).");
                IsLoadError = true;
                StatusMessage = UiTextCatalog.Get(ConnectionErrorKey);
            }
        }
        catch (WorkoutPlanningInputsChangedException)
        {
            IsLoadError = true;
            StatusMessage = UiTextCatalog.Get(PlanChangedKey);
        }
        catch (PlanningRequestFailedException failure)
        {
            IsLoadError = true;
            var notice = ApiFailurePresenter.FromException(failure, ConnectionErrorKey);
            SetLastPlanningFailure(notice);
            StatusMessage = ComposeNotice(notice);
        }
        catch (HttpRequestException)
        {
            IsLoadError = true;
            StatusMessage = UiTextCatalog.Get(ConnectionErrorKey);
        }
        catch (TaskCanceledException)
        {
            IsLoadError = true;
            StatusMessage = UiTextCatalog.Get(ConnectionErrorKey);
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"[StrengthPlanGeneration] Load failed ({ex.GetType().Name}).");
            IsLoadError = true;
            StatusMessage = UiTextCatalog.Get(LoadFailedKey);
        }
        finally
        {
            IsBusy = false;
            IsLoadingData = false;
            CreateProposalCommand.NotifyCanExecuteChanged();
            NotifyCommandStates();
        }
    }

    /// <summary>Loads the recent training weeks that qualify the user for HIIT, and failing that leaves the evidence</summary>
    /// form empty rather than assuming none.</summary>
    private async Task LoadRecentWorkoutHistoryAsync(DateOnly localDate)
    {
        try
        {
            var workoutHistory = await _workoutArchive.GetWorkoutHistoryAsync(RecentWorkoutArchiveLimit, HistoryStartOffset);
            var sessionDates = workoutHistory
                .Select(session => ToLocalSessionDate(session.StartedAt))
                .Where(sessionDate => sessionDate <= localDate)
                .OrderByDescending(sessionDate => sessionDate)
                .ToArray();

            _historyDates = sessionDates;
            ShowHistory(sessionDates, localDate);

            // Archive summaries have no activity identifier, so they cannot establish
            // resistance-specific history for GS/HVS eligibility.
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"[StrengthPlanGeneration] Recent workout history unavailable ({ex.GetType().Name}).");
            RecentTrainingWeeks = BuildRecentTrainingWeeks([], localDate);
            HasRecentTraining = false;
            RecentTrainingSummary = UiTextCatalog.Get(HistoryUnavailableKey);
        }
    }

    private void ShowHistory(DateOnly[] sessionDates, DateOnly localDate)
    {
        RecentTrainingWeeks = BuildRecentTrainingWeeks(sessionDates, localDate);
        var recentWindowStart = localDate.AddDays(-(RecentHistoryWindowDays - HistoryOffsetOne));
        var recentCount = sessionDates.Count(date => date >= recentWindowStart);
        HasRecentTraining = recentCount > 0;
        RecentTrainingSummary = sessionDates.Length == NoPolicyReasons
            ? UiTextCatalog.Get(NoSavedWorkoutHistoryKey)
            : recentCount == 0
                ? UiTextCatalog.Get(NoRecentWorkoutHistoryKey)
                : UiTextCatalog.FormatPlural(RecentHistorySummaryKey, recentCount);
    }

    /// <summary>The recent training weeks from the session dates.</summary>
    private static ObservableCollection<StrengthPlanRecentWeekDisplay> BuildRecentTrainingWeeks(
        DateOnly[] sessionDates,
        DateOnly localDate)
    {
        var result = new ObservableCollection<StrengthPlanRecentWeekDisplay>();
        for (var periodIndex = 0; periodIndex < RecentHistoryPeriodCount; periodIndex++)
        {
            var daysAgo = periodIndex * DaysPerHistoryPeriod;
            var periodEnd = localDate.AddDays(-daysAgo);
            var periodStart = periodEnd.AddDays(-(DaysPerHistoryPeriod - HistoryOffsetOne));
            var count = sessionDates.Count(sessionDate => sessionDate >= periodStart && sessionDate <= periodEnd);
            var periodLabel = periodIndex == NoPolicyReasons
                ? UiTextCatalog.Get(RecentWeekLastSevenDaysKey)
                : LocalizedFormat.Format(
                    RecentWeekRangeFormatKey,
                    (daysAgo + HistoryOffsetOne).ToString(CultureInfo.CurrentCulture),
                    (daysAgo + DaysPerHistoryPeriod).ToString(CultureInfo.CurrentCulture));
            result.Add(new StrengthPlanRecentWeekDisplay(
                periodLabel,
                count.ToString(CultureInfo.CurrentCulture),
                LocalizedFormat.Format(
                    RecentWeekAccessibilityFormatKey,
                    periodLabel,
                    UiTextCatalog.FormatPlural("Workout_Generation_RecentWeekSessions", count)),
                count));
        }

        return result;
    }

    /// <summary>The local date of a session start.</summary>
    private static DateOnly ToLocalSessionDate(DateTime startedAt) =>
        DateOnly.FromDateTime(DateTime.SpecifyKind(startedAt, DateTimeKind.Utc).ToLocalTime());

    /// <summary>True when a proposal can be created.</summary>
    private bool CanCreateProposal() => (!IsBusy || IsLoadingData) && !IsLoadError && !HasActiveOtherPreview && SelectedActivity is not null &&
        HasValidSavedAvailability && Preview is null && !IsProposalAccepted && !IsTrainNavigationPending;

    /// <summary>True when the training details can be toggled.</summary>
    private bool CanToggleTrainingDetails() => CanEditInputs;

    /// <summary>Shows or hides the training details.</summary>
    private void ToggleTrainingDetails() => IsTrainingDetailsExpanded = !IsTrainingDetailsExpanded;

    /// <summary>Creates the preview and the proposal.</summary>
    private async Task CreateProposalAsync()
    {
        // The saved copy lets her tap at once; the plan is still built from the answer of the server.
        if (LoadCommand.ExecutionTask is { IsCompleted: false } loading) await loading;
        if (CanCreateProposal()) await CreatePreviewAsync();
    }

    /// <summary>Requests a preview, recording the request as user intent so an auto-requested preview is not mistaken for</summary>
    /// one the user asked to apply.</summary>
    private async Task CreatePreviewAsync(bool isUserIntent = true)
    {
        StatusMessage = NoStatusMessage;
        if (isUserIntent)
        {
            // A foreground Generate/Regenerate discloses any replacement consequence up front. It may
            // only activate a first plan; a replacement waits for Apply plan (G-01).
            _foregroundIntent = true;
            SetLastPlanningFailure(null);
        }

        var generation = ++_generationVersion;
        var selectedActivity = SelectedActivity;
        if (selectedActivity is null)
            return;

        if (!StrengthPlanGenerationInputReader.TryRead(
                selectedActivity.Activity,
                ConsistentWeeks,
                AverageSessionsPerWeek,
                DaysSinceLastSession,
                WarmupMinutes,
                CooldownMinutes,
                IsHistorySelfReported,
                DateOnly.FromDateTime(DateTime.Now),
                out var history,
                out var warmup,
                out var cooldown,
                out var inputErrorMessageKey))
        {
            StatusMessage = UiTextCatalog.Get(inputErrorMessageKey);
            return;
        }

        IsBusy = true;
        try
        {
            var preferences = _draftPreferences ?? await _preferences.LoadAsync();
            if (preferences is null)
            {
                StatusMessage = UiTextCatalog.Get(StrengthPreferenceRequiredKey);
                return;
            }

            _availableWeekdays = NormalizeWeekdays(preferences.AvailableWeekdays);
            UpdateSelectedProfileActivities(preferences.ActivityTypes);
            NotifyAvailabilityChanged();
            var refreshGaps = new List<string>();
            if (!preferences.ActivityTypes.Contains((int)selectedActivity.Activity))
            {
                SelectedActivity = null;
                refreshGaps.Add(UiTextCatalog.Get(StrengthPreferenceRequiredKey));
            }
            if (!HasValidSavedAvailability)
                refreshGaps.Add(UiTextCatalog.Get(AvailableDaysMissingKey));
            if (refreshGaps.Count > 0)
            {
                StatusMessage = string.Join(" ", refreshGaps);
                OnPropertyChanged(nameof(NeedsPrerequisiteRecovery));
                return;
            }

            var request = BuildPreviewRequest(selectedActivity.Activity, preferences, history, warmup, cooldown);

            _showMissingAnswers = true;
            if (ShouldShowHiitUnderlyingCardioChoice)
                HiitEvidenceCapture.ShowValidationErrors(request.LocalDate);
            NotifyMissingAnswers();
            var currentEvidence = request.ActivityEligibilityEvidence ?? [];
            var savedEvidence = (_savedAnswers?.ActivityEligibilityEvidence ?? [])
                .Where(answer => currentEvidence.All(current => current.Activity != answer.Activity))
                .Concat(currentEvidence).ToArray();
            var candidate = new SaveActivityAnswersRequest(
                _savedAnswers?.Version ?? InitialAnswersVersion, savedEvidence,
                _selectedProfileActivities.Contains(WorkoutActivityDto.Hiit) ? request.HiitEligibilityEvidence : _savedAnswers?.HiitEligibilityEvidence)
            {
                HiitUnderlyingCardioActivity = _selectedProfileActivities.Contains(WorkoutActivityDto.Hiit)
                    ? request.HiitUnderlyingCardioActivity : _savedAnswers?.HiitUnderlyingCardioActivity
            };
            var confirmCurrentWeeks = _selectedProfileActivities.Contains(WorkoutActivityDto.Hiit) && HiitEvidenceCapture.ConfirmCurrentWeeks;
            if (_pendingAnswerSave is not null && !_pendingAnswerSave.Matches(candidate, confirmCurrentWeeks))
            {
                _savedAnswers = await _proposalClient.ReadAnswersAsync();
                _pendingAnswerSave = null;
                StatusMessage = UiTextCatalog.Get("Workout_Generation_AnswersRefreshedReview");
                return;
            }
            if (_pendingAnswerSave is null)
            {
                if (confirmCurrentWeeks && candidate.HiitEligibilityEvidence is not null && candidate.HiitUnderlyingCardioActivity is not null)
                    candidate = candidate with { HiitCaptureChallengeId = (await _proposalClient.IssueHiitCaptureChallengeAsync()).ChallengeId };
                _pendingAnswerSave = new ActivityAnswersPendingSave(candidate, confirmCurrentWeeks);
            }
            var submitted = _pendingAnswerSave.Request;
            _savedAnswers = await _proposalClient.SaveAnswersAsync(submitted);
            _pendingAnswerSave = null;
            if (submitted.HiitCaptureChallengeId is not null)
                HiitEvidenceCapture.ConfirmCurrentWeeks = false;
            _safetyPlanChanged |= _savedAnswers.SafetyPlanChanged;
            if (_safetyPlanChanged)
            {
                _refreshNotifier.InvalidateWorkoutAndDashboard();
                StatusMessage = UiTextCatalog.Get("Workout_Generation_SafetyPlanChanged");
            }

            if (HasMissingRequiredAnswers())
            {
                StatusMessage = RequiredAnswersMessage();
                return;
            }

            _proposal = await _proposalClient.CreateAsync(request);
            if (!IsCurrentGeneration(generation))
            {
                await DiscardStaleProposalAsync(_proposal);
                return;
            }
            if (HandlePreflightRequirement(_proposal.Preview))
            {
                _proposal = null;
                return;
            }
            _hasExistingPlan = _proposal.ReplacesExistingPlan;
            OnPropertyChanged(nameof(ShowsReplacementDisclosure));
            _proposalInvalidated = false;
            StartLeaseRenewal(_proposal);
            PopulatePreviewDisplays(_proposal.Preview);
            if (_safetyPlanChanged)
                StatusMessage = UiTextCatalog.Get("Workout_Generation_SafetyPlanChanged");

        }
        catch (WorkoutPreviewAlreadyOpenException)
        {
            try
            {
                _activeOtherProposalId = (await _proposalClient.GetActivePreviewAsync()).ProposalId;
                OnPropertyChanged(nameof(HasActiveOtherPreview));
                StatusMessage = UiTextCatalog.Get("Workout_Generation_ActivePreviewElsewhere");
            }
            catch (Exception ex)
            {
                Trace.WriteLine($"[StrengthPlanGeneration] Active preview lookup failed ({ex.GetType().Name}).");
                StatusMessage = WithSafetyNotice(UiTextCatalog.Get(ConnectionErrorKey));
            }
        }
        catch (WorkoutPlanningInputsChangedException)
        {
            if (_pendingAnswerSave is not null)
            {
                try
                {
                    _savedAnswers = await _proposalClient.ReadAnswersAsync();
                    _pendingAnswerSave = null;
                    StatusMessage = WithSafetyNotice(UiTextCatalog.Get("Workout_Generation_AnswersRefreshedReview"));
                    return;
                }
                catch (Exception ex)
                {
                    Trace.WriteLine($"[StrengthPlanGeneration] Refresh answers failed ({ex.GetType().Name}).");
                    StatusMessage = WithSafetyNotice(UiTextCatalog.Get(ConnectionErrorKey));
                    return;
                }
            }
            StatusMessage = WithSafetyNotice(UiTextCatalog.Get(PlanChangedKey));
        }
        catch (PlanningRequestFailedException failure)
        {
            StatusMessage = WithSafetyNotice(DescribePlanningFailure(failure));
        }
        catch (HttpRequestException)
        {
            StatusMessage = WithSafetyNotice(UiTextCatalog.Get(ConnectionErrorKey));
        }
        catch (TaskCanceledException)
        {
            StatusMessage = WithSafetyNotice(UiTextCatalog.Get(ConnectionErrorKey));
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[StrengthPlanGeneration] Proposal creation failed: {ex.GetType().Name}.");
            StatusMessage = WithSafetyNotice(UiTextCatalog.Get(CreateFailedKey));
        }
        finally
        {
            IsBusy = false;
            NotifyCommandStates();
        }
    }

    /// <summary>Fills every preview surface — sessions, decisions, notices and the mixed-activity schedule — from one</summary>
    /// response so they cannot disagree.</summary>
    private void PopulatePreviewDisplays(StrengthPlanPreviewResponseV020 preview)
    {
        Preview = preview;
        var sharedReserve = StrengthPlanSessionDisplay.SharedReserve(preview.Sessions);
        StrengthPreviewSessions = new ObservableCollection<StrengthPlanSessionDisplay>(
            preview.Sessions.Select(session => StrengthPlanSessionDisplay.From(session, HasOmittedMovements, preview.GenerationV2, sharedReserve)));
        var mixedSchedule = preview.MixedActivitySchedule;
        var allDays = mixedSchedule?.Sessions.Count > NoPolicyReasons
            ? CalendarWeekdays.Select(day =>
                {
                    var sessions = mixedSchedule.Sessions.Where(session =>
                            session.Weekday == day &&
                            session.ActivityTypeId != (int)WorkoutActivityDto.RestDay)
                        .OrderBy(session => session.DayOrder ?? int.MaxValue)
                        .Select(session => StrengthPlanGenerationDisplayMapper.ToMixedActivitySessionDisplay(session, preview))
                        .ToArray();
                    return new MixedActivityDayDisplay(
                        StrengthPlanGenerationDisplayMapper.FullWeekdayLabel(day), sessions,
                        sessions.Length == NoPolicyReasons);
                }).ToArray()
            : Array.Empty<MixedActivityDayDisplay>();
        var trainingDays = allDays.Where(day => !day.IsRestDay).ToArray();
        var restDays = allDays.Where(day => day.IsRestDay).Select(day => day.Day).ToArray();
        MixedActivityDays = new ObservableCollection<MixedActivityDayDisplay>(trainingDays);
        RestDaysSummary = trainingDays.Length > NoPolicyReasons && restDays.Length > NoPolicyReasons
            ? LocalizedFormat.Format(
                "Workout_Generation_RestDaysSummaryFormat", string.Join(" · ", restDays))
            : NoStatusMessage;
        ActivityDecisions = new ObservableCollection<MixedActivityDecisionDisplay>(
            mixedSchedule?.Activities
                .Where(decision => decision.ActivityTypeId != (int)WorkoutActivityDto.RestDay)
                .Select(StrengthPlanGenerationDisplayMapper.ToMixedActivityDecisionDisplay) ??
            Array.Empty<MixedActivityDecisionDisplay>());
        ScheduleInputReasons = new ObservableCollection<string>(
            mixedSchedule?.InputReasonCodes
                .Where(code => !StrengthPlanGenerationDisplayMapper.IsInformationalDiagnosticCode(code))
                .Select(StrengthPlanGenerationDisplayMapper.ScheduleReasonMessage)
                .Where(reason => reason.Length > 0)
                .Distinct() ??
            Array.Empty<string>());
        PreviewLimitations = new ObservableCollection<string>(HasLimitation
            ? [PreviewLimitationMessage]
            : []);
        var notes = StrengthPlanNotes.From(preview, ScheduleInputReasons, SavedSessionMinutes(preview));
        PreviewNotes = new ObservableCollection<string>(notes.Shown);
        PreviewDetailNotes = new ObservableCollection<string>(notes.Details);
        StatusMessage = preview.Status == "Feasible" && (_proposal?.IsPersisted ?? false)
        ? preview.AdvisoryCodes.Contains("NoSafeStrengthStyleFit")
            ? UiTextCatalog.Get("Workout_Generation_Reason_NoSafeStrengthContentRemaining")
            : HasOptionalOmissions
            ? UiTextCatalog.Get(OptionalActivitiesSkippedKey)
            : NoStatusMessage
        : preview.Status == "Feasible"
            ? UiTextCatalog.Get(PreviewNotSavedKey)
            : NoStatusMessage;

        NotifyPreviewChanged();
    }

    /// <summary>The request that asks for a preview.</summary>
    private StrengthPlanPreviewRequestV020 BuildPreviewRequest(
        WorkoutActivityDto activity,
        WorkoutPreferencesDto preferences,
        ActivityTrainingHistoryInputV020? history,
        int warmupMinutes,
        int cooldownMinutes)
    {
        var localDate = DateOnly.FromDateTime(DateTime.Now);
        var underlyingCardioActivity = ShouldShowHiitUnderlyingCardioChoice
            ? SelectedHiitUnderlyingCardioActivity?.Activity
            : null;

        return new StrengthPlanPreviewRequestV020(activity,
            localDate,
            history,
            WarmupMinutes: warmupMinutes,
            CooldownMinutes: cooldownMinutes)
        {
            DraftPreferences = preferences,
            ExplicitStrengthStyleChoice = SelectedFittingStrengthStyle?.Activity,
            SelectedActivityTypes = preferences.ActivityTypes.ToHashSet(),
            AvailableWeekdays = _availableWeekdays.ToHashSet(),
            ActivitySessionDurationsMinutes = preferences.ActivitySessionDurationsMinutes,
            RequestedSessionsPerWeek = preferences.RequestedSessionsPerWeek,
            ExcludedExerciseIds = preferences.ExcludedExerciseIds?.ToHashSet(),
            ActivityEligibilityEvidence = CurrentActivityEvidence(),
            HiitUnderlyingCardioActivity = underlyingCardioActivity,
            HiitEligibilityEvidence = underlyingCardioActivity is { } selectedUnderlyingActivity
                ? HiitEvidenceCapture.ToRequestInput(localDate, selectedUnderlyingActivity)
                : null
        };
    }

    /// <summary>True when the proposal can be accepted.</summary>
    private bool CanAcceptProposal() => WorkoutPlanningFlow.CanAccept(IsBusy, IsProposalAccepted,
        IsTrainNavigationPending, _proposalInvalidated, _proposal?.IsPersisted == true,
        _proposal?.Lease is not null, IsPreviewApplicable, _pendingAcceptance is not null) &&
        HasStrengthPreviewSessions;

    // Only a feasible preview can be applied. Preferences are saved before the preview is requested.
    /// <summary>True when the preview is feasible and can be applied.</summary>
    private bool IsPreviewApplicable => Preview is { Status: "Feasible" };

    /// <summary>True when the other features can be offered.</summary>
    private bool CanExploreOtherFeatures() => !IsBusy && CanOfferExploreOtherFeatures;

    /// <summary>Leaves generation for the other features when the chosen activities cannot be planned, after closing the</summary>
    /// preview so nothing stays interactive behind it.</summary>
    private async Task ExploreOtherFeaturesAsync()
    {
        if (!CanExploreOtherFeatures())
            return;

        if (Preview is not null)
            await ClosePreviewAsync();
        if (_navigateToDashboardAsync is not null)
            await _navigateToDashboardAsync();
    }

    /// <summary>Takes over a plan proposal another device created, so the user can continue here rather than being blocked</summary>
    /// by their own earlier session.</summary>
    private async Task TakeOverPreviewAsync()
    {
        if (_activeOtherProposalId is not { } proposalId)
            return;
        IsBusy = true;
        try
        {
            var result = await _proposalClient.TakeoverAsync(proposalId);
            if (result.Lease is not { } lease || !string.Equals(result.Status, "Active", StringComparison.Ordinal))
            {
                _activeOtherProposalId = (await _proposalClient.GetActivePreviewAsync()).ProposalId;
                OnPropertyChanged(nameof(HasActiveOtherPreview));
                StatusMessage = _activeOtherProposalId is null
                    ? NoStatusMessage
                    : UiTextCatalog.Get(PlanChangedKey);
                return;
            }
            var closed = await _proposalClient.CloseAsync(new PlanningLeaseRequest(proposalId, lease.LeaseId, lease.Fence));
            if (!string.Equals(closed.Status, "Closed", StringComparison.Ordinal))
            {
                StatusMessage = UiTextCatalog.Get(PlanChangedKey);
                return;
            }
            _activeOtherProposalId = null;
            OnPropertyChanged(nameof(HasActiveOtherPreview));
            StatusMessage = NoStatusMessage;
        }
        catch (HttpRequestException)
        {
            StatusMessage = UiTextCatalog.Get(ConnectionErrorKey);
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"[StrengthPlanGeneration] Close active preview failed ({ex.GetType().Name}).");
            StatusMessage = UiTextCatalog.Get(CreateFailedKey);
        }
        finally
        {
            IsBusy = false;
            NotifyCommandStates();
        }
    }

    /// <summary>Handles the responses that must not become a preview — missing answers and safety refusals — and reports</summary>
    /// whether the preview was consumed.</summary>
    private bool HandlePreflightRequirement(StrengthPlanPreviewResponseV020 preview)
    {
        if (string.Equals(preview.Status, "RequiredAnswersMissing", StringComparison.Ordinal))
        {
            _showMissingAnswers = true;
            NotifyMissingAnswers();
            StatusMessage = RequiredAnswersMessage();
            return true;
        }
        if (!preview.StrengthStyleChoiceRequired)
            return false;
        var previouslyChosenStyle = SelectedFittingStrengthStyle?.Activity;
        FittingStrengthStyleChoices = new ObservableCollection<StrengthPlanActivityChoice>(
            preview.FittingStrengthStyleIds.Select(id => (WorkoutActivityDto)id)
                .Select(activity => new StrengthPlanActivityChoice(activity,
                    StrengthPlanGenerationDisplayMapper.ActivityLabel(activity))));
        SelectedFittingStrengthStyle = FittingStrengthStyleChoices
            .FirstOrDefault(choice => choice.Activity == previouslyChosenStyle);
        OnPropertyChanged(nameof(HasFittingStrengthStyleChoices));
        OnPropertyChanged(nameof(CanOfferExploreOtherFeatures));
        ExploreOtherFeaturesCommand.NotifyCanExecuteChanged();
        // The picker below already carries the "choose a strength style" label, so this banner only
        // speaks when it has something the field cannot say.
        StatusMessage = _safetyPlanChanged
            ? UiTextCatalog.Get("Workout_Generation_SafetyPlanChanged")
            : string.Empty;
        return true;
    }

    /// <summary>True when the details can be edited.</summary>
    private bool CanEditDetails() => !IsBusy && !IsProposalAccepted && !IsTrainNavigationPending;

    /// <summary>True when the preview can be closed. Closing stays available while a request runs so a
    /// slow apply can never trap the preview; the request's result is ignored once it is closed.</summary>
    private bool CanClosePreview() => Preview is not null;

    /// <summary>True when the train page can open.</summary>
    private bool CanOpenTrain() => !IsBusy && IsTrainNavigationPending;

    /// <summary>Leaves the page through the back callback. A visible preview always closes first, even
    /// while a request runs, so navigation is never trapped behind a busy state.</summary>
    private async Task BackAsync()
    {
        if (Preview is not null)
        {
            await ClosePreviewSurfaceAsync();
            return;
        }

        // Back is the one way out of the form, so it also leaves while the form loads or a preview is being made;
        // an answer that arrives later finds the page gone and is dropped.
        if (IsBusy && IsTrainNavigationPending)
            return;

        var action = WorkoutPlanningFlow.Back(Preview is not null, IsTrainNavigationPending);
        if (action == WorkoutPlanningBackActionDto.ClosePreview)
        {
            await ClosePreviewAsync();
            return;
        }

        if (action == WorkoutPlanningBackActionDto.ResumeAfterApply)
        {
            await OpenTrainAsync();
            return;
        }

        await _navigateBackAsync();
    }

    /// <summary>The one dismissal path: make any running apply stale, then close the preview.</summary>
    private async Task ClosePreviewSurfaceAsync()
    {
        CancelInFlightApply();
        await ClosePreviewAsync();
    }

    /// <summary>Makes the running apply's eventual result stale before the preview is dismissed, so a
    /// late acceptance cannot navigate after the user has left the preview.</summary>
    private void CancelInFlightApply()
    {
        _generationVersion++;
        _pendingAcceptance = null;
        IsBusy = false;
        NotifyCommandStates();
    }

    /// <summary>Closes the foreground sheet before routing to the editable details, so a stale preview cannot stay</summary>
    /// interactive behind the editor.</summary>
    private async Task EditDetailsAsync()
    {
        // Closing clears the foreground preview immediately. A slow lease-release response must not
        // block navigation to the already existing editor.
        var releasePreview = ClosePreviewAsync();
        if (_draftPreferences is not null)
            _navigationContext?.Set(ProfileWorkoutPreferencesViewModel.DraftPreferencesContextKey, _draftPreferences);

        try
        {
            await _navigateToWorkoutPreferencesAsync();
        }
        catch (Exception ex)
        {
            if (_draftPreferences is not null)
                _navigationContext?.TryTake<WorkoutPreferencesDto>(
                    ProfileWorkoutPreferencesViewModel.DraftPreferencesContextKey, out _);
            System.Diagnostics.Trace.WriteLine(
                $"[StrengthPlanGeneration] Workout preferences failed ({ex.GetType().Name}).");
            StatusMessage = UiTextCatalog.Get("Workout_Generation_PreferencesOpenFailed");
        }
        finally
        {
            await releasePreview;
        }
    }

    /// <summary>Closes the preview, releasing its lease and any pending omissions choice.</summary>
    private async Task ClosePreviewAsync()
    {
        CancelAndDisposeLeaseRenewal();
        var lease = _proposal?.Lease;
        var proposalId = _proposal?.ProposalId;
        _pendingAcceptance = null;
        // The surface leaves at once. Waiting for the lease round-trip here kept the preview on
        // screen while a slow or unreachable server answered, which is the trap this path removes.
        ClearPreview(clearStatus: !IsTrainNavigationPending);
        if (lease is null || proposalId is null)
            return;
        try
        {
            await _proposalClient.CloseAsync(new PlanningLeaseRequest(proposalId.Value, lease.LeaseId, lease.Fence));
        }
        catch (Exception)
        {
            // The server lease expires if the connection is unavailable.
        }
    }

    /// <summary>Opens the train tab once navigation to it is allowed.</summary>
    private async Task OpenTrainAsync()
    {
        if (!CanOpenTrain())
            return;

        IsBusy = true;
        try
        {
            if (WorkoutPlanningFlow.Success(_proposal?.ReplacesExistingPlan != false) == WorkoutPlanningSuccessDestinationDto.Dashboard && _navigateToDashboardAsync is not null)
                await _navigateToDashboardAsync();
            else
                await _navigateToTrainAsync();
            IsTrainNavigationPending = false;
            StatusMessage = NoStatusMessage;
            NotifyPreviewChanged();
        }
        catch (Exception exception)
        {
            System.Diagnostics.Debug.WriteLine(
                $"[StrengthPlanGeneration] Train navigation retry failed: {exception.GetType().Name}.");
            StatusMessage = UiTextCatalog.Get(AppliedTrainNavigationFailedKey);
        }
        finally
        {
            IsBusy = false;
            NotifyCommandStates();
        }
    }

    /// <summary>Accepts the proposal after the apply tap.</summary>
    private Task AcceptProposalAsync() => AcceptProposalResponseAsync(++_generationVersion, fromApplyTap: true);

    /// <summary>Applies the plan, refusing a response that belongs to a superseded generation or a proposal that can no</summary>
    /// longer be accepted, so an apply cannot land twice or land late.</summary>
    private async Task AcceptProposalResponseAsync(long generation, bool fromApplyTap)
    {
        // A closed preview has already bumped the generation; a task that starts or resumes after
        // that must not write a status into the next surface.
        if (!IsCurrentGeneration(generation))
            return;
        var proposal = _proposal;
        if (proposal is null || !CanAcceptProposal())
        {
            StatusMessage = UiTextCatalog.Get(AcceptUnavailableKey);
            return;
        }

        // G-01: an existing active plan is only ever replaced by the user's Apply tap.
        if (proposal.ReplacesExistingPlan && !fromApplyTap)
            return;

        bool IsCurrentPreview() => IsCurrentGeneration(generation) && ReferenceEquals(_proposal, proposal);

        IsBusy = true;
        StatusMessage = NoStatusMessage;
        try
        {
            if (!IsPreviewApplicable)
            {
                NotifyPreviewChanged();
                NotifyCommandStates();
                return;
            }
            if (_pendingAcceptance is null)
            {
                var prepared = await StrengthPlanGenerationDecisions.PrepareApplyAsync(proposal, fromApplyTap,
                    replacementDisclosedUpFront: _foregroundIntent, _confirmReplacementAsync,
                    BuildReplacementSummary, request => _proposalClient.RenewAsync(request), IsCurrentPreview);
                if (!IsCurrentPreview())
                    return;
                if (prepared.InvalidLease)
                {
                    _proposalInvalidated = true;
                    StatusMessage = UiTextCatalog.Get(PlanChangedKey);
                    NotifyPreviewChanged();
                    NotifyCommandStates();
                    return;
                }
                if (prepared.Request is null)
                    return;

                _pendingAcceptance = prepared.Request;
            }
#if DEBUG
            // TEMP (remove in follow-up): MC_DELAY_PLAN_ACCEPT_SECONDS lets a simulator capture run
            // see the apply in flight. DEBUG only, no release behaviour; unset means no delay.
            if (double.TryParse(Environment.GetEnvironmentVariable("MC_DELAY_PLAN_ACCEPT_SECONDS"),
                    NumberStyles.Float, CultureInfo.InvariantCulture, out var acceptDelaySeconds) &&
                acceptDelaySeconds is > 0 and <= 120)
                await Task.Delay(TimeSpan.FromSeconds(acceptDelaySeconds));
#endif
            var dispatch = StrengthPlanGenerationDecisions.DispatchApplyIfCurrent(
                _pendingAcceptance, IsCurrentPreview, request => _proposalClient.AcceptAsync(request));
            if (dispatch is null)
                return;
            var result = await dispatch;
            if (!IsCurrentPreview())
                return;
            if (result.Status != "Accepted")
            {
                _pendingAcceptance = null;
                var statusKey = result.Status is "Conflict" or "Stale"
                    ? PlanChangedKey
                    : AcceptFailedKey;
                if (result.Status is "Conflict" or "Stale")
                {
                    _proposalInvalidated = true;
                    NotifyPreviewChanged();
                }
                // Name what the server refused: the plan limit or validity code is shown with the
                // plain failure line, so the user can tell a stale plan from a real restriction.
                StatusMessage = string.IsNullOrWhiteSpace(result.LimitationCode)
                    ? UiTextCatalog.Get(statusKey)
                    : UiTextCatalog.Format("Workout_Generation_AcceptRejected", result.LimitationCode);
                return;
            }

            _refreshNotifier.InvalidateWorkoutAndDashboard();
            CancelAndDisposeLeaseRenewal();
            IsProposalAccepted = true;
            IsTrainNavigationPending = true;
            NotifyPreviewChanged();
            try
            {
                var notice = StrengthPlanGenerationDisplayMapper.PostAcceptanceNotices(Preview, SavedSessionMinutes(Preview));
                if (!fromApplyTap && notice.Count > 0 && _showCoverageNoticeAsync is not null)
                    await _showCoverageNoticeAsync(string.Join(Environment.NewLine, notice));
                if (WorkoutPlanningFlow.Success(proposal.ReplacesExistingPlan) == WorkoutPlanningSuccessDestinationDto.Dashboard && _navigateToDashboardAsync is not null)
                    await _navigateToDashboardAsync();
                else
                    await _navigateToTrainAsync();
                IsTrainNavigationPending = false;
                StatusMessage = NoStatusMessage;
                NotifyPreviewChanged();
            }
            catch (Exception exception)
            {
                System.Diagnostics.Debug.WriteLine(
                    $"[StrengthPlanGeneration] Accepted plan could not open Train ({exception.GetType().Name}).");
                if (IsCurrentGeneration(generation))
                    StatusMessage = UiTextCatalog.Get(AppliedTrainNavigationFailedKey);
            }
        }
        catch (HttpRequestException)
        {
            if (IsCurrentGeneration(generation))
                StatusMessage = UiTextCatalog.Get(ConnectionErrorKey);
        }
        catch (TaskCanceledException)
        {
            if (IsCurrentGeneration(generation))
                StatusMessage = UiTextCatalog.Get(ConnectionErrorKey);
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"[StrengthPlanGeneration] Accept plan failed ({ex.GetType().Name}).");
            if (IsCurrentGeneration(generation))
                StatusMessage = UiTextCatalog.Get(AcceptFailedKey);
        }
        finally
        {
            // A dismissed preview owns no busy state: the close already cleared it, and a newer
            // apply owns it now. Only the task still in charge may release it.
            if (IsCurrentGeneration(generation))
            {
                IsBusy = false;
                NotifyCommandStates();
            }
        }
    }

    /// <summary>Refreshes the page when the chosen activity changes.</summary>
    partial void OnSelectedActivityChanged(StrengthPlanActivityChoice? value)
    {
        OnPropertyChanged(nameof(HasSavedStrengthActivity));
        OnPropertyChanged(nameof(ShowsStrengthStyle));
        OnPropertyChanged(nameof(StrengthStyleText));
        OnPropertyChanged(nameof(StrengthStyleSpokenText));
        OnPropertyChanged(nameof(HasIneligibleSavedStyle));
        if (_historyActivity == value?.Activity)
            return;

        _historyActivity = value?.Activity;
        ConsistentWeeks = string.Empty;
        AverageSessionsPerWeek = string.Empty;
        DaysSinceLastSession = string.Empty;
        WarmupMinutes = DefaultSessionWarmupMinutes.ToString(CultureInfo.InvariantCulture);
        CooldownMinutes = DefaultSessionCooldownMinutes.ToString(CultureInfo.InvariantCulture);
        _historyWasSelfReported = false;
        OnPropertyChanged(nameof(IsHistorySelfReported));
        ClearPreview();
    }

    /// <summary>Refreshes the status flag when the text changes.</summary>
    partial void OnStatusMessageChanged(string value)
    {
        OnPropertyChanged(nameof(HasStatusMessage));
        OnPropertyChanged(nameof(HasUnavailableApplyReason));
    }

    /// <summary>Refreshes the details state when it expands.</summary>
    partial void OnIsTrainingDetailsExpandedChanged(bool value) =>
        OnPropertyChanged(nameof(TrainingDetailsToggleText));

    /// <summary>Marks the history as self-reported.</summary>
    partial void OnConsistentWeeksChanged(string value) => MarkHistoryAsSelfReported();

    /// <summary>Marks the history as self-reported.</summary>
    partial void OnAverageSessionsPerWeekChanged(string value) => MarkHistoryAsSelfReported();

    /// <summary>Marks the history as self-reported.</summary>
    partial void OnDaysSinceLastSessionChanged(string value) => MarkHistoryAsSelfReported();

    /// <summary>Records that the user typed their training history themselves, which the plan must disclose rather than</summary>
    /// present as logged data.</summary>
    private void MarkHistoryAsSelfReported()
    {
        if (_historyWasSelfReported)
            return;

        _historyWasSelfReported = true;
        OnPropertyChanged(nameof(IsHistorySelfReported));
    }

    /// <summary>Forgets the preview, its lease and its displays, keeping the status message when the caller needs to show</summary>
    /// why the preview went away.</summary>
    private void ClearPreview(bool clearStatus = true)
    {
        CancelAndDisposeLeaseRenewal();
        _pendingAcceptance = null;
        _proposalInvalidated = false;
        _proposal = null;
        Preview = null;
        FittingStrengthStyleChoices.Clear();
        SelectedFittingStrengthStyle = null;
        OnPropertyChanged(nameof(HasFittingStrengthStyleChoices));
        StrengthPreviewSessions.Clear();
        MixedActivityDays.Clear();
        RestDaysSummary = NoStatusMessage;
        ActivityDecisions.Clear();
        ScheduleInputReasons.Clear();
        PreviewLimitations.Clear();
        PreviewNotes.Clear();
        PreviewDetailNotes.Clear();
        if (clearStatus)
            StatusMessage = NoStatusMessage;

        NotifyPreviewChanged();
    }

    private bool _disposed;

    /// <summary>Releases the view model's active lease-renewal timer.</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        CancelAndDisposeLeaseRenewal();
        GC.SuppressFinalize(this);
    }

    /// <summary>Cancels and disposes the active lease-renewal token source.</summary>
    private void CancelAndDisposeLeaseRenewal()
    {
        var cancellation = Interlocked.Exchange(ref _leaseRenewalCancellation, null);
        if (cancellation is null)
            return;

        try
        { cancellation.Cancel(); }
        catch (ObjectDisposedException)
        { /* Already disposed on another path. */ }
        finally
        { cancellation.Dispose(); }
    }

    /// <summary>Keeps the proposal's lease alive while the preview is open, so the user can take their time deciding.</summary>
    private void StartLeaseRenewal(StrengthPlanProposalCreatedV020 proposal)
    {
        CancelAndDisposeLeaseRenewal();
        if (proposal.Lease is null)
            return;
        var cancellation = new CancellationTokenSource();
        _leaseRenewalCancellation = cancellation;
        _ = RenewLeaseUntilClosedAsync(proposal, cancellation.Token);
    }

    private IReadOnlyDictionary<int, int>? _savedMinutes;

    /// <summary>The workout length she saved for the style this plan uses.</summary>
    private int? SavedSessionMinutes(StrengthPlanPreviewResponseV020? preview) =>
        preview?.EffectiveActivityTypeId is { } effective && _savedMinutes?.TryGetValue(effective, out var minutes) == true
            ? minutes
            : null;

    /// <summary>What applying will replace: the activities and sessions of the plan currently held.</summary>
    private string BuildReplacementSummary()
    {
        var activities = Preview?.MixedActivitySchedule?.Activities
            .Where(decision => decision.ActivityTypeId != (int)WorkoutActivityDto.RestDay)
            .Select(StrengthPlanGenerationDisplayMapper.ToMixedActivityDecisionDisplay)
            .Select(decision => $"{decision.Activity}: {decision.Status}. {decision.Frequency} {string.Join(", ", decision.Reasons)}".Trim())
            .ToArray() ?? [];
        var lines = activities.Prepend(UiTextCatalog.Get(ReplacementSummaryKey))
            .Concat(PreviewNotes);
        return string.Join(Environment.NewLine, lines);
    }

    /// <summary>The message listing the answers still needed.</summary>
    private string RequiredAnswersMessage() => WithSafetyNotice(UiTextCatalog.Get(RequiredAnswersKey));

    /// <summary>The message prefixed with the safety notice when the plan changed.</summary>
    private string WithSafetyNotice(string message) => _safetyPlanChanged
        ? $"{UiTextCatalog.Get("Workout_Generation_SafetyPlanChanged")}{Environment.NewLine}{message}"
        : message;

    /// <summary>Restores the activity answers already on file, including the HIIT evidence, so a returning user does not</summary>
    /// answer the same questions twice.</summary>
    private void PrefillActivityAnswers(SavedActivityAnswersDto saved)
    {
        var swimming = saved.ActivityEligibilityEvidence.FirstOrDefault(answer => answer.Activity == WorkoutActivityDto.Swimming);
        var climbing = saved.ActivityEligibilityEvidence.FirstOrDefault(answer => answer.Activity == WorkoutActivityDto.RockClimbing);
        var yoga = saved.ActivityEligibilityEvidence.FirstOrDefault(answer => answer.Activity == WorkoutActivityDto.Yoga);
        SelectedSwimmingFacilityAccessChoice = EvidenceYesNoChoices.FirstOrDefault(choice => choice.Value == swimming?.HasSwimmingFacilityAccess);
        SelectedIndependentSwimmingChoice = EvidenceYesNoChoices.FirstOrDefault(choice => choice.Value == swimming?.CanSwimIndependently);
        SelectedSwimmingStyleChoice = SwimmingStyleChoices.FirstOrDefault(choice => choice.Value == swimming?.WantsContinuousSwimming);
        SelectedRopeClimbingCompetenceChoice = EvidenceYesNoChoices.FirstOrDefault(choice => choice.Value == climbing?.HasRopeClimbingCompetence);
        SelectedClimbingInstructionChoice = EvidenceYesNoChoices.FirstOrDefault(choice => choice.Value == climbing?.AppropriateClimbingInstructionAvailable);
        SelectedYogaContentChoice = YogaContentChoices.FirstOrDefault(choice => choice.Value == yoga?.IsDemandingYogaContent);
        SelectedHiitUnderlyingCardioActivity = HiitUnderlyingCardioActivities
            .FirstOrDefault(choice => choice.Activity == saved.HiitUnderlyingCardioActivity);
        HiitEvidenceCapture.Prefill(saved.HiitEligibilityEvidence, DateOnly.FromDateTime(DateTime.Now));
    }

    /// <summary>Re-publishes every missing-answer flag after an answer changes.</summary>
    private void NotifyMissingAnswers()
    {
        OnPropertyChanged(nameof(MissingSwimmingFacility));
        OnPropertyChanged(nameof(MissingSwimmingAbility));
        OnPropertyChanged(nameof(MissingSwimmingStyle));
        OnPropertyChanged(nameof(MissingClimbingCompetence));
        OnPropertyChanged(nameof(MissingClimbingInstruction));
        OnPropertyChanged(nameof(MissingYogaType));
        OnPropertyChanged(nameof(MissingHiitUnderlyingActivity));
    }

    /// <summary>Refreshes the enabled state whenever a property changes.</summary>
    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName is nameof(HasSwimmingFacilityAccess) or nameof(CanSwimIndependently) or
            nameof(WantsContinuousSwimming) or nameof(HasRopeClimbingCompetence) or
            nameof(AppropriateClimbingInstructionAvailable) or nameof(IsDemandingYogaContent))
            NotifyMissingAnswers();
    }

    /// <summary>The renewal loop; a transient failure waits for the next round or for Apply to revalidate, rather than</summary>
    /// discarding a preview the user is still reading.</summary>
    private async Task RenewLeaseUntilClosedAsync(StrengthPlanProposalCreatedV020 proposal, CancellationToken cancellationToken)
    {
        try
        {
            var lease = proposal.Lease!;
            while (!cancellationToken.IsCancellationRequested)
            {
                await Task.Delay(LeaseRenewalInterval, cancellationToken);
                if (DateTimeOffset.UtcNow >= lease.ExpiresAtUtc)
                {
                    MainThread.BeginInvokeOnMainThread(() =>
                    {
                        if (!ReferenceEquals(_proposal, proposal) || cancellationToken.IsCancellationRequested ||
                            _pendingAcceptance is not null)
                            return;
                        _proposalInvalidated = true;
                        StatusMessage = UiTextCatalog.Get(PlanChangedKey);
                        NotifyPreviewChanged();
                        NotifyCommandStates();
                    });
                    return;
                }

                PlanningLeaseResult result;
                try
                {
                    result = await _proposalClient.RenewAsync(
                        new PlanningLeaseRequest(proposal.ProposalId, lease.LeaseId, lease.Fence), cancellationToken);
                }
                catch (HttpRequestException)
                {
                    MainThread.BeginInvokeOnMainThread(() =>
                    {
                        if (!ReferenceEquals(_proposal, proposal) || cancellationToken.IsCancellationRequested)
                            return;
                        StatusMessage = UiTextCatalog.Get(ConnectionErrorKey);
                    });
                    continue;
                }
                catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    MainThread.BeginInvokeOnMainThread(() =>
                    {
                        if (!ReferenceEquals(_proposal, proposal) || cancellationToken.IsCancellationRequested)
                            return;
                        StatusMessage = UiTextCatalog.Get(ConnectionErrorKey);
                    });
                    continue;
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    System.Diagnostics.Debug.WriteLine(
                        $"[StrengthPlanGeneration] Lease renewal failed: {exception.GetType().Name}.");
                    continue;
                }

                if (result.Lease is null || string.Equals(result.Status, "Stale", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(result.Status, "Expired", StringComparison.OrdinalIgnoreCase))
                {
                    MainThread.BeginInvokeOnMainThread(() =>
                    {
                        if (!ReferenceEquals(_proposal, proposal) || cancellationToken.IsCancellationRequested ||
                            _pendingAcceptance is not null)
                            return;
                        _proposalInvalidated = true;
                        StatusMessage = UiTextCatalog.Get(PlanChangedKey);
                        NotifyPreviewChanged();
                        NotifyCommandStates();
                    });
                    return;
                }
                lease = result.Lease;
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
    }

    /// <summary>Re-publishes every preview-derived flag and command state after the preview changes.</summary>
    private void NotifyPreviewChanged()
    {
        OnPropertyChanged(nameof(HasPreview));
        OnPropertyChanged(nameof(IsBeforePreview));
        OnPropertyChanged(nameof(CanEditDetailsFromPrerequisites));
        OnPropertyChanged(nameof(CanReviewPreview));
        OnPropertyChanged(nameof(CanEditDetailsFromPreview));
        OnPropertyChanged(nameof(PreviewPrimaryAction));
        OnPropertyChanged(nameof(ShowsEditDetailsPrimary));
        OnPropertyChanged(nameof(ShowsEditDetailsSecondary));
        OnPropertyChanged(nameof(HasFeasiblePreview));
        OnPropertyChanged(nameof(HasLimitation));
        OnPropertyChanged(nameof(HasMixedSchedule));
        OnPropertyChanged(nameof(HasMixedActivitySessions));
        OnPropertyChanged(nameof(HasNoMixedActivitySessions));
        OnPropertyChanged(nameof(HasRestDays));
        OnPropertyChanged(nameof(HasActivityDecisions));
        OnPropertyChanged(nameof(HasOptionalOmissions));
        OnPropertyChanged(nameof(HasOmittedMovements));
        OnPropertyChanged(nameof(ExpandActivityDecisions));
        OnPropertyChanged(nameof(HasScheduleInputReasons));
        OnPropertyChanged(nameof(HasPreviewNotes));
        OnPropertyChanged(nameof(HasPreviewDetailNotes));
        OnPropertyChanged(nameof(HasPlanDetails));
        OnPropertyChanged(nameof(HasStrengthPreviewSessions));
        OnPropertyChanged(nameof(PreviewStartAdvice));
        OnPropertyChanged(nameof(HasPreviewStartAdvice));
        OnPropertyChanged(nameof(PreviewSharedReserve));
        OnPropertyChanged(nameof(HasPreviewSharedReserve));
        OnPropertyChanged(nameof(ShowsActivitySchedule));
        OnPropertyChanged(nameof(HasChosenStrengthSummary));
        OnPropertyChanged(nameof(ChosenStrengthSummary));
        OnPropertyChanged(nameof(CanEditInputs));
        OnPropertyChanged(nameof(CanSubmitProposal));
        OnPropertyChanged(nameof(HasUnavailableApplyReason));
        OnPropertyChanged(nameof(UnavailableApplyReason));
        OnPropertyChanged(nameof(PreviewLimitationMessage));
        OnPropertyChanged(nameof(RequiresReducedVolumeAcknowledgment));
        OnPropertyChanged(nameof(PreviewEditDetailsText));
        OnPropertyChanged(nameof(CanOfferExploreOtherFeatures));
        OnPropertyChanged(nameof(HasExistingPlan));
        OnPropertyChanged(nameof(ShowsReplacementDisclosure));
        OnPropertyChanged(nameof(ShowsReplacementApplyNotice));
        OnPropertyChanged(nameof(HasIneligibleSavedStyle));
        NotifyCommandStates();
    }

    /// <summary>Re-publishes the availability summary and the flags that depend on the saved days.</summary>
    private void NotifyAvailabilityChanged()
    {
        OnPropertyChanged(nameof(HasSavedAvailability));
        OnPropertyChanged(nameof(ShowsAvailability));
        OnPropertyChanged(nameof(SavedAvailabilitySummary));
        OnPropertyChanged(nameof(SavedAvailabilityDaysText));
        OnPropertyChanged(nameof(SavedAvailabilitySpokenText));
    }

    /// <summary>Replaces the activity selection and drops an underlying-HIIT activity that is no longer valid for it.</summary>
    private void UpdateSelectedProfileActivities(IReadOnlyList<int>? activityTypes)
    {
        var previousUnderlyingActivity = SelectedHiitUnderlyingCardioActivity?.Activity;
        _selectedProfileActivities = activityTypes is null
            ? []
            : activityTypes.Where(value => Enum.IsDefined(typeof(WorkoutActivityDto), value))
                .Select(value => (WorkoutActivityDto)value)
                .ToHashSet();
        if (!IsSwimmingSelected)
        {
            SelectedSwimmingFacilityAccessChoice = null;
            SelectedIndependentSwimmingChoice = null;
            SelectedSwimmingStyleChoice = null;
        }
        if (!IsRockClimbingSelected)
        {
            SelectedRopeClimbingCompetenceChoice = null;
            SelectedClimbingInstructionChoice = null;
        }
        if (!IsYogaSelected)
            SelectedYogaContentChoice = null;
        var supportedHiitActivities = WorkoutPlanningConstants.SupportedHiitUnderlyingCardioActivities
            .Where(_selectedProfileActivities.Contains).ToArray();
        if (!HiitUnderlyingCardioActivities.Select(choice => choice.Activity).SequenceEqual(supportedHiitActivities))
        {
            HiitUnderlyingCardioActivities = new ObservableCollection<StrengthPlanActivityChoice>(
                supportedHiitActivities.Select(activity => new StrengthPlanActivityChoice(activity,
                    StrengthPlanGenerationDisplayMapper.ActivityLabel(activity))));
            SelectedHiitUnderlyingCardioActivity = HiitUnderlyingCardioActivities
                .FirstOrDefault(choice => choice.Activity == previousUnderlyingActivity);
        }

        OnPropertyChanged(nameof(ShouldShowHiitUnderlyingCardioChoice));
        OnPropertyChanged(nameof(IsSwimmingSelected));
        OnPropertyChanged(nameof(IsRockClimbingSelected));
        OnPropertyChanged(nameof(IsYogaSelected));
        OnPropertyChanged(nameof(ShouldAskClimbingInstruction));
    }

    /// <summary>The yes and no answers.</summary>
    private static ObservableCollection<ActivityEvidenceAnswerChoice> CreateYesNoChoices() =>
    [
        new(UiTextCatalog.Get(EvidenceYesKey), true),
        new(UiTextCatalog.Get(EvidenceNoKey), false)
    ];

    /// <summary>The swimming style answers.</summary>
    private static ObservableCollection<ActivityEvidenceAnswerChoice> CreateSwimmingStyleChoices() =>
    [
        new(UiTextCatalog.Get(SwimmingContinuousKey), true),
        new(UiTextCatalog.Get(SwimmingIntervalsKey), false)
    ];

    /// <summary>The yoga content answers.</summary>
    private static ObservableCollection<ActivityEvidenceAnswerChoice> CreateYogaContentChoices() =>
    [
        new(UiTextCatalog.Get(YogaGentleKey), false),
        new(UiTextCatalog.Get(YogaDemandingKey), true)
    ];

    /// <summary>Stores the swimming access answer.</summary>
    partial void OnSelectedSwimmingFacilityAccessChoiceChanged(ActivityEvidenceAnswerChoice? value) =>
        HasSwimmingFacilityAccess = value?.Value;

    /// <summary>Stores the independent swimming answer.</summary>
    partial void OnSelectedIndependentSwimmingChoiceChanged(ActivityEvidenceAnswerChoice? value) =>
        CanSwimIndependently = value?.Value;

    /// <summary>Stores the swimming style answer.</summary>
    partial void OnSelectedSwimmingStyleChoiceChanged(ActivityEvidenceAnswerChoice? value) =>
        WantsContinuousSwimming = value?.Value;

    /// <summary>Stores the climbing competence answer.</summary>
    partial void OnSelectedRopeClimbingCompetenceChoiceChanged(ActivityEvidenceAnswerChoice? value) =>
        HasRopeClimbingCompetence = value?.Value;

    /// <summary>Stores the climbing instruction answer.</summary>
    partial void OnSelectedClimbingInstructionChoiceChanged(ActivityEvidenceAnswerChoice? value) =>
        AppropriateClimbingInstructionAvailable = value?.Value;

    /// <summary>Stores the yoga content answer.</summary>
    partial void OnSelectedYogaContentChoiceChanged(ActivityEvidenceAnswerChoice? value) =>
        IsDemandingYogaContent = value?.Value;

    /// <summary>Refreshes the preview flags when a preview arrives.</summary>
    partial void OnPreviewChanged(StrengthPlanPreviewResponseV020? value)
    {
        OnPropertyChanged(nameof(CanEditInputs));
        // Opening or closing the preview hands the page-load surface over, so the overlay must
        // re-evaluate at the same moment the sheet appears or leaves.
        OnPropertyChanged(nameof(IsPageLoading));
    }

    /// <summary>Refreshes the HIIT evidence when the cardio activity changes.</summary>
    partial void OnSelectedHiitUnderlyingCardioActivityChanged(
        StrengthPlanActivityChoice? value)
    {
        HiitEvidenceCapture.Reset();
        if (_showMissingAnswers && ShouldShowHiitUnderlyingCardioChoice)
            HiitEvidenceCapture.ShowValidationErrors(DateOnly.FromDateTime(DateTime.Now));
        NotifyMissingAnswers();
    }

    /// <summary>Refreshes the swimming choices when the access answer changes.</summary>
    partial void OnHasSwimmingFacilityAccessChanged(bool? value)
    {
        OnPropertyChanged(nameof(CanChooseSwimmingStyle));
        if (value is not true)
            SelectedSwimmingStyleChoice = null;
    }

    /// <summary>Refreshes the swimming choices when the independence answer changes.</summary>
    partial void OnCanSwimIndependentlyChanged(bool? value)
    {
        OnPropertyChanged(nameof(CanChooseSwimmingStyle));
        if (value is not true)
            SelectedSwimmingStyleChoice = null;
    }

    /// <summary>Refreshes the climbing answer when competence changes.</summary>
    partial void OnHasRopeClimbingCompetenceChanged(bool? value)
    {
        OnPropertyChanged(nameof(ShouldAskClimbingInstruction));
        if (value is false)
            SelectedClimbingInstructionChoice = null;
    }

    /// <summary>Every prerequisite still unanswered, so the page can name them together instead of one at a time.</summary>
    private List<string> CollectMissingPrerequisites()
    {
        var gaps = new List<string>();
        if (SelectedActivity is null)
            gaps.Add(UiTextCatalog.Get(StrengthPreferenceRequiredKey));
        if (!HasValidSavedAvailability)
            gaps.Add(UiTextCatalog.Get(AvailableDaysMissingKey));
        return gaps;
    }

    /// <summary>Refreshes the command states when busy changes.</summary>
    partial void OnIsBusyChanged(bool value)
    {
        OnPropertyChanged(nameof(ShowsActionProgress));
        OnPropertyChanged(nameof(CanEditInputs));
        OnPropertyChanged(nameof(HasUnavailableApplyReason));
        OnPropertyChanged(nameof(NeedsPrerequisiteRecovery));
        NotifyCommandStates();
    }

    /// <summary>Refreshes the loading flag when loading changes.</summary>
    partial void OnIsLoadingDataChanged(bool value)
    {
        OnPropertyChanged(nameof(IsPageLoading));
        OnPropertyChanged(nameof(ShowsActionProgress));
    }

    /// <summary>Re-evaluates every command's availability after the state that gates them changed.</summary>
    private void NotifyCommandStates()
    {
        ToggleTrainingDetailsCommand.NotifyCanExecuteChanged();
        CreateProposalCommand.NotifyCanExecuteChanged();
        AcceptProposalCommand.NotifyCanExecuteChanged();
        EditDetailsCommand.NotifyCanExecuteChanged();
        ClosePreviewCommand.NotifyCanExecuteChanged();
        BackCommand.NotifyCanExecuteChanged();
        OpenTrainCommand.NotifyCanExecuteChanged();
        ExploreOtherFeaturesCommand.NotifyCanExecuteChanged();
        TakeOverPreviewCommand.NotifyCanExecuteChanged();
        SwitchToGeneralStrengthCommand.NotifyCanExecuteChanged();
        LoadCommand.NotifyCanExecuteChanged();
    }

    /// <summary>The weekdays from their stored numbers.</summary>
    private static DayOfWeek[] NormalizeWeekdays(IReadOnlyList<int>? values) =>
        values is null
            ? []
            : values.Where(value => Enum.IsDefined(typeof(DayOfWeek), value))
                .Select(value => (DayOfWeek)value)
                .Distinct()
                .ToArray();
}
