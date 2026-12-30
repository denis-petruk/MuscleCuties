using System.Text.RegularExpressions;
using Microsoft.Maui.Devices;
using MuscleCuties.Core.Domain.Workout;
using MuscleCuties.Core.Domain.Workout.Planning;
using MuscleCuties.Core.Models.Enums.Workout;
using MuscleCuties.Infrastructure.Cloud;
using MuscleCuties.Infrastructure.Services.Workout;
using MuscleCuties.UseCases.Features.Caching;
using MuscleCuties.UseCases.Features.Workout.Planning.Contracts;
using MuscleCuties.UI.Models.UI.Workout;
using MuscleCuties.UI.Pages.Workout;
using MuscleCuties.UI.Services.Api;
using MuscleCuties.UI.Services.Workout;
using MuscleCuties.UseCases.Features.Cycle.Overview;
using MuscleCuties.UseCases.Features.Workout.ActiveSession;
using MuscleCuties.UseCases.Features.Workout.Contracts;
using MuscleCuties.UseCases.Features.Workout.Planning;
using MuscleCuties.UseCases.Features.Workout.Session;
using MuscleCuties.UseCases.Features.Workout.Session.Contracts;
using CyclePhase = MuscleCuties.UseCases.Features.Cycle.Contracts.CyclePhaseDto;

namespace MuscleCuties.UI.ViewModels.Workout;

/// <summary>Which stage of an activity the session page is showing.</summary>
public enum SessionScreen { ActivityIntro, ExerciseFlow, TimedActivity, ActivitySummary, Review, SaveFailed, Saved, SavedSummary }

/// <summary>How large a celebration a logged set earned, from none to a personal record.</summary>
public enum CelebrationType { None, SmallCheckmark, MediumFirstTime, BigPR }
/// <summary>The three answers to whether saved HIIT evidence still holds before a plan is built from it.</summary>
public enum HiitConfirmationChoice { Cancel, Confirm, Update }

/// <summary>Maps rolling decisions to stable localized text without exposing private health or cycle details.</summary>
public static class RollingPlanUiCopy
{
    public const string DefaultCatalogVersion = "rolling-catalog-1";
    public const string DefaultEvidenceFingerprint = "rolling-evidence-1";

    public static RollingPlanGatewayContext Context(bool networkAvailable = true, int? activePlanVersion = null,
        bool restrictionsValid = true, string catalogVersion = DefaultCatalogVersion,
        string? evidenceFingerprint = null, string? timeZoneId = null) =>
        new(networkAvailable, catalogVersion, evidenceFingerprint ?? string.Empty, restrictionsValid, activePlanVersion,
            timeZoneId ?? TimeZoneInfo.Local.Id);

    public static ResolveWorkoutPlanRequest Request(string key, DateOnly localDate, string timeZoneId,
        int? activePlanVersion = null, Guid? moveOccurrenceId = null, DateOnly? moveTargetDate = null,
        Guid? restOccurrenceId = null, Guid? undoAdjustmentId = null,
        RollingFuturePreferenceDto? futurePreference = null, string? evidenceFingerprint = null) =>
        new(localDate, timeZoneId, key, DefaultCatalogVersion, evidenceFingerprint, activePlanVersion,
            false, moveOccurrenceId, moveTargetDate, restOccurrenceId, undoAdjustmentId, futurePreference,
            RollingPlanContract.SupportedVersion, false);

    public static string StatusText(RollingPlanResolutionResponse response)
    {
        var outcomeKey = response.Outcome switch
        {
            RollingPlanResolutionOutcome.Ready => "Workout_Rolling_Outcome_Ready",
            RollingPlanResolutionOutcome.Adapted => "Workout_Rolling_Outcome_Adapted",
            RollingPlanResolutionOutcome.Rest => "Workout_Rolling_Outcome_Rest",
            RollingPlanResolutionOutcome.ServiceUnavailable => "Workout_Rolling_Outcome_Retry",
            _ => "Workout_Rolling_Outcome_Unsolved"
        };
        var reason = response.ReasonCodes.Select(ReasonKey).FirstOrDefault(key => key is not null);
        return string.IsNullOrWhiteSpace(reason)
            ? UiTextCatalog.Get(outcomeKey)
            : UiTextCatalog.Format("Workout_Rolling_StatusFormat", UiTextCatalog.Get(outcomeKey),
                UiTextCatalog.Get(reason));
    }

    internal static string? ReasonKey(string code) => code switch
    {
        RollingPlanReason.StaleEvidenceVersion => "Workout_Rolling_Reason_StaleEvidence",
        RollingPlanReason.StaleCatalogVersion => "Workout_Rolling_Reason_StaleCatalog",
        RollingPlanReason.StaleSafetyVersion => "Workout_Rolling_Reason_StalePlan",
        RollingPlanReason.SafetyReviewRequired => "Workout_Rolling_Reason_SafetyReview",
        RollingPlanReason.NoEligibleContent => "Workout_Rolling_Reason_NoEligibleContent",
        RollingPlanReason.InvalidAccount => "Workout_Rolling_Reason_AccountChanged",
        RollingPlanReason.TrainingDaysChanged => "Workout_Rolling_Reason_TrainingDaysChanged",
        RollingPlanReason.NoSafeOpportunity => "Workout_Rolling_Reason_NoSafeOpportunity",
        _ => null
    };
}

/// <summary>One exercise in the progress strip: its position, its name and what state it is in.</summary>
public sealed record SessionExerciseProgress(int Index, string Name, bool IsLogged, bool IsCurrent, bool IsSkipped,
    double SetsDone = 0)
{
    /// <summary>The strip item as spoken text, naming the position and the state rather than colour.</summary>
    public string AccessibilityText => UiTextCatalog.Format(
        "Workout_Session_ExerciseProgressAccessibilityFormat",
        Index + 1,
        UiTextCatalog.TranslateRuntimeText(Name),
        UiTextCatalog.Get(IsCurrent ? "Workout_Session_ExerciseStateCurrent"
            : IsLogged ? "Workout_Session_ExerciseStateLogged"
            : IsSkipped ? "Workout_Session_ExerciseStateSkipped"
            : "Workout_Session_ExerciseStatePending"));
}

/// <summary>The session itself: the activity list, the exercise flow or the timed clock, logging and swapping, the</summary>
/// rest timer, and completing or abandoning the session.</summary>
public partial class WorkoutSessionViewModel : ObservableObject, IDisposable
{
    private const int TimingCheckpointIntervalSeconds = 15;
    private const int SingleConcurrentOperation = 1;
    private readonly Dictionary<WorkoutActivitySectionItem, Stopwatch> _activityTimers = [];
    private readonly Func<string, Task> _navigateAsync;
    private readonly HashSet<int> _prIds = [];
    private readonly Dictionary<int, WorkoutExerciseLogDto> _savedLogs = [];
    private readonly IWorkoutSessionActionUseCase _session;
    private readonly Func<StartWorkoutSessionCommand, Task<MuscleCuties.UseCases.Features.Workout.ActiveSession.ActiveWorkoutSessionSnapshot>>? _startReadyAsync;
    private readonly IStrengthPlanProposalClientV020? _planning;
    private readonly Func<SavedActivityAnswersDto, Task<HiitConfirmationChoice>>? _confirmHiitAsync;
    private readonly Func<Task>? _updateHiitAsync;
    private readonly Func<int, Task>? _sessionCompletedAsync;
    private readonly CancellationToken _accountCancellation;
    private readonly HashSet<int> _skippedIds = [];
    // S-04: exercises the user reported as painful in this session (stopped, never made up for).
    private readonly HashSet<int> _painReportedIds = [];
    /// <summary>True when the session has pain reports.</summary>
    [ObservableProperty] private bool _isPainReportVisible;
    public bool HasPainReports => _painReportedIds.Count > 0;

    /// <summary>Names the movements left out after pain, so the pause says why another exercise is next.</summary>
    public string PainSkippedText
    {
        get
        {
            var names = SelectedActivity?.Exercises.Where(IsPainSkipped)
                .Select(item => UiTextCatalog.TranslateRuntimeText(item.Name)).ToList() ?? [];
            return names.Count == 0 ? string.Empty
                : UiTextCatalog.Format("Workout_Session_PainSkippedFormat", string.Join(", ", names));
        }
    }

    /// <summary>True while a movement is left out after pain.</summary>
    public bool HasPainSkippedText => PainSkippedText.Length > 0;
    /// <summary>The Stop sheet offers Pause only while something is running.</summary>
    public bool CanPauseWorkout => IsTimedActivityScreen
        ? CanPauseTimedActivity
        : IsExerciseFlow && !IsSessionPaused && _plannedSessionId.HasValue && !IsBusy && _pendingCompletionAtUtc is null;
    /// <summary>B29 "Back to Today". Not offered after a pain report: the skipped painful movement is remembered only
    /// by this view model, so coming back through Today would offer it again.</summary>
    public bool CanLeavePaused => !HasPainReports && _plannedSessionId.HasValue;

    // P10: the paused surface (B29), pain report (B34) and stop sheet (S40).
    private readonly IHapticFeedback? _haptics;
    // P11: S42 review, S41 save failed, B30 saved and B35 saved summary.
    private readonly Func<Guid, Task>? _openHistoryAsync;
    private Guid? _completedSessionId;
    private MuscleCuties.UseCases.Features.Workout.ActiveSession.ActiveWorkoutSessionSnapshot? _completedSnapshot;
    private bool _saveCelebrated;
    private int _reviewElapsedSeconds;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(SavedMinutesLabel))] private string _savedMinutesText = "0";
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(SavedExercisesLabel))] private string _savedExercisesText = "0";
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(SavedSetsLabel))] private string _savedSetsText = "0";
    [ObservableProperty] private string _savedSubtitleText = string.Empty;
    [ObservableProperty] private string _savedEyebrowText = string.Empty;
    [ObservableProperty] private string _savedHeadlineText = string.Empty;
    /// <summary>How it felt, in the words of the effort she rated; empty when she rated nothing.</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasSavedFelt))] private string _savedFeltText = string.Empty;
    /// <summary>B35 tiles: only the numbers the workout really has.</summary>
    [ObservableProperty] private IReadOnlyList<WorkoutMetric> _savedMetrics = [];
    [ObservableProperty] private string _saveFailedContextText = string.Empty;
    [ObservableProperty] private string _saveFailedSetsKeptText = string.Empty;
    [ObservableProperty] private string _reviewDurationText = "<1 min";
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(ReviewSetsLabel))] private string _reviewSetsValueText = "0";
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(ReviewExercisesLabel))] private string _reviewExercisesValueText = "0";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasReviewError))]
    private string _reviewErrorText = string.Empty;
    /// <summary>Recorded sets per exercise, shown on S42, S41 and B35.</summary>
    public ObservableCollection<ReviewExerciseItem> ReviewExercises { get; } = [];
    /// <summary>True when a set correction could not be saved.</summary>
    public bool HasReviewError => !string.IsNullOrWhiteSpace(ReviewErrorText);
    /// <summary>True when she rated the effort, so the summary may say how it felt.</summary>
    public bool HasSavedFelt => SavedFeltText.Length > 0;
    /// <summary>True when there are recorded sets to list.</summary>
    public bool HasReviewExercises => ReviewExercises.Count > 0;
    /// <summary>How many confirmed saves fired the completion celebration on this page, at most once per session.</summary>
    public int ConfirmedSaveCelebrations { get; private set; }
    /// <summary>Raised once, inside the save-success callback, so the page can play the 300–360 ms celebration.</summary>
    public event EventHandler? SaveCelebrationRequested;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSessionRunning), nameof(CanLeavePaused))]
    [NotifyPropertyChangedFor(nameof(ShowsInputHint))]
    private bool _isSessionPaused;
    [ObservableProperty] private string _pausedElapsedText = "00:00";
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(StopSetsLabel))] private string _stopSetsText = "0";
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(StopExercisesLabel))] private string _stopExercisesText = "0";
    [ObservableProperty] private string _stopMinutesText = "0";
    /// <summary>B34 pain-location chips, built once with localized labels.</summary>
    public ObservableCollection<PainLocationOption> PainLocations { get; } = [];
    /// <summary>True while the live strength screen is running (not paused).</summary>
    public bool IsSessionRunning => IsExerciseFlow && !IsSessionPaused;
    /// <summary>The working set the B10 stepper cards edit: the first non-warm-up row.</summary>
    /// <summary>The preview duration number: the plan's estimate, or "unknown" when it has none.</summary>
    public string PreviewDurationValue => PreviewDuration().Value;

    /// <summary>The unit beside the preview duration; empty when the duration is unknown.</summary>
    public string PreviewDurationUnit => PreviewDuration().Unit;

    private decimal? _sessionEstimatedMinutes;

    private (string Value, string Unit) PreviewDuration()
    {
        // The session estimate covers every activity, so it names one activity only when there is one.
        if (ActivityCards.Count == 1 && _sessionEstimatedMinutes is > 0 and var minutes)
            return (minutes.ToString("0", CultureInfo.CurrentCulture), UiTextCatalog.Get("Workout_Bloom_StopMin"));
        // A strength activity's metric is its exercise count; only a minutes metric is a duration.
        var metric = (SelectedActivity ?? ActivityCards.FirstOrDefault())?.MetricText.Replace('\u00A0', ' ') ?? string.Empty;
        return metric.EndsWith(" min", StringComparison.Ordinal)
            ? (metric[..^4], UiTextCatalog.Get("Workout_Bloom_StopMin"))
            : (UiTextCatalog.Get("Workout_Bloom_EstimateUnknown"), string.Empty);
    }

    public string SavedMinutesLabel => SavedMinutesText.StartsWith('<')
        ? UiTextCatalog.Get("Workout_Label_MinutesUnderOne")
        : CountLabel("Workout_Label_Minutes", SavedMinutesText);
    public string SavedExercisesLabel => CountLabel("Workout_Label_Exercises", SavedExercisesText);
    public string SavedSetsLabel => CountLabel("Workout_Label_Sets", SavedSetsText);
    public string StopSetsLabel => CountLabel("Workout_Label_StopSets", StopSetsText);
    public string StopExercisesLabel => CountLabel("Workout_Label_StopExercises", StopExercisesText);
    public string ReviewSetsLabel => CountLabel("Workout_Heading_Sets", ReviewSetsValueText);
    public string ReviewExercisesLabel => CountLabel("Workout_Heading_Exercises", ReviewExercisesValueText);

    /// <summary>The noun under a stat number, in the plural form that number takes.</summary>
    private static string CountLabel(string baseKey, string value) => UiTextCatalog.FormatPlural(baseKey,
        int.TryParse(value, NumberStyles.Integer, CultureInfo.CurrentCulture, out var count) ? count : 0);

    /// <summary>How many exercises the preview lists.</summary>
    public string PreviewExercisesCount => TotalExercisesInActivity.ToString(CultureInfo.CurrentCulture);

    /// <summary>The noun under the preview exercise count.</summary>
    public string PreviewExercisesLabel =>
        UiTextCatalog.FormatPlural("Workout_Heading_Exercises", TotalExercisesInActivity);

    /// <summary>True when the B10 weight and reps cards can show.</summary>
    public bool HasLiveStrengthCards => CurrentExercise?.UsesStrengthMetrics == true && ActiveSet is not null;
    /// <summary>Primary verified muscle focus for the live exercise card.</summary>
    public string LiveFocusPrimary => FocusParts().Primary;
    /// <summary>Secondary verified muscle focus for the live exercise card.</summary>
    public string LiveFocusSecondary => FocusParts().Secondary;
    /// <summary>True when the plan names a verified muscle focus for this movement.</summary>
    public bool HasLiveFocus => !string.IsNullOrWhiteSpace(LiveFocusPrimary);
    /// <summary>The focus card's primary line, falling back to the unknown-target sentence.</summary>
    public string LiveFocusPrimaryText => HasLiveFocus ? LiveFocusPrimary : UiTextCatalog.Get("Workout_Bloom_LiveTargetsUnknown");
    /// <summary>Every verified muscle of the live exercise in one quiet line; empty when the plan names none.</summary>
    public string LiveFocusText => string.Join(", ",
        new[] { LiveFocusPrimary, LiveFocusSecondary }.Where(part => !string.IsNullOrWhiteSpace(part)));
    /// <summary>True when a secondary muscle line exists.</summary>
    public bool HasLiveFocusSecondary => !string.IsNullOrWhiteSpace(LiveFocusSecondary);
    /// <summary>True when the exercise has a real previous entry to show.</summary>
    public bool HasLiveLastTime => CurrentExercise?.HasPreviousLog == true;
    /// <summary>The previous entry line shown beside the set heading.</summary>
    public string LiveLastTimeText => HasLiveLastTime
        ? UiTextCatalog.TranslateRuntimeText(CurrentExercise!.PreviousText)
        : string.Empty;
    /// <summary>True when a rest will follow the set and none is running yet.</summary>
    public bool ShowsRestPromise => PromisedRestSeconds > 0 && !IsRestTimerVisible;
    /// <summary>The B29 header, position and movement on one line.</summary>
    public string PausedPositionText => CurrentExercise is { } exercise
        ? $"{ExercisePositionText} · {UiTextCatalog.TranslateRuntimeText(exercise.Name)}"
        : ExercisePositionText;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNoActivities), nameof(HasActivityChoices))]
    private ObservableCollection<WorkoutActivitySectionItem> _activityCards = [];

    [ObservableProperty] private string _activityIntroIntensity = string.Empty;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNoActivityPrescription))]
    private string _activityPrescriptionText = string.Empty;
    /// <summary>The general warm-up line, shown as the first step of the session preview.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasActivityWarmup))]
    private string _activityWarmupText = string.Empty;
    /// <summary>The attached finisher, shown after the previewed exercises.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasActivityFinisher))]
    private string _activityFinisherText = string.Empty;
    public bool HasActivityWarmup => !string.IsNullOrWhiteSpace(ActivityWarmupText);
    public bool HasActivityFinisher => !string.IsNullOrWhiteSpace(ActivityFinisherText);
    private string _sessionWarmupText = string.Empty;
    private string _sessionFinisherText = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCelebration))]
    private CelebrationType _celebration;

    [ObservableProperty] private string _celebrationText = string.Empty;
    [ObservableProperty] private WorkoutExerciseItem? _currentExercise;

    /// <summary>The exercise whose typed rows are watched while a pre-save input hint is on screen.</summary>
    private WorkoutExerciseItem? _watchedExercise;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ExercisePositionText))]
    private int _currentExerciseIndex;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsActivityIntro), nameof(IsExerciseFlow),
        nameof(IsActivitySummary), nameof(IsTimedSummary), nameof(IsReviewScreen), nameof(IsSaveFailed),
        nameof(ShowsSessionHeader), nameof(HasInlineError),
        nameof(IsSavedScreen), nameof(IsSavedSummary), nameof(IsTimedActivityScreen), nameof(IsTimedActivityActive),
        nameof(IsTimedActivitySummary), nameof(ShowsTimedActivityDistance), nameof(ShowActivityIntro),
        nameof(CanPauseTimedActivity), nameof(CanResumeTimedActivity), nameof(HasCelebration))]
    private SessionScreen _currentScreen;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDoseAdjustmentNote))]
    private string _doseAdjustmentNote = string.Empty;
    /// <summary>True when a dose adjustment note is shown.</summary>
    public bool HasDoseAdjustmentNote => !string.IsNullOrWhiteSpace(DoseAdjustmentNote);
    [ObservableProperty] private string _dayTitle = "Workout";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError), nameof(CanRetryLoad), nameof(HasNoActivities),
        nameof(HasActivityChoices), nameof(IsSessionUnavailable), nameof(HasInlineError),
        nameof(ShowActivityIntro))]
    private string _errorText = string.Empty;

    [ObservableProperty] private ObservableCollection<ActivityMovementRow> _activityMovements = [];
    [ObservableProperty] private ObservableCollection<SessionExerciseProgress> _exerciseProgress = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanInteract), nameof(CanAbandonPlannedSession), nameof(HasNoActivities),
        nameof(HasActivityChoices), nameof(CanPauseTimedActivity), nameof(CanResumeTimedActivity))]
    private bool _isBusy;
    [ObservableProperty] private bool _isActivityComplete;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsRestFinished), nameof(IsRestOnHold), nameof(RestTitleText))]
    private bool _isRestTimerRunning;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsRestPromise), nameof(IsRestFinished), nameof(IsRestOnHold), nameof(RestTitleText))]
    [NotifyPropertyChangedFor(nameof(RestUpName))]
    private bool _isRestTimerVisible;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SwapStatusTextKey), nameof(HasSwapStatus), nameof(ShowNoSwapCandidates), nameof(CanConfirmSwap), nameof(ShowSwapLeave), nameof(ShowSwapConfirmHint), nameof(SwapConfirmHint), nameof(ShowSwapConfirm))]
    private bool _isSwapLoading;

    [ObservableProperty] private string _swapEmptyTextKey = "Workout_Swap_NoAlternativesAvailable";

    [ObservableProperty] private bool _isSwapPanelVisible;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TipsButtonText))]
    private bool _isTipsExpanded;

    private int _loadVersion;
    private bool _sessionLoadInProgress;
    private int _timingGeneration;
    private bool _loadPickerOnly;
    private ReadySessionRoute? _readyRoute;
    private string? _requestedActivityTag;
    private CancellationTokenSource? _restTimerCancellation;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RestTimerDisplay), nameof(RestTimerProgress), nameof(IsRestFinished),
        nameof(IsRestOnHold), nameof(RestTitleText))]
    private int _restTimerRemainingSeconds;

    [ObservableProperty] private int _restTimerTotalSeconds;
    private int _restTimerVersion;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanStartActivity), nameof(ShowStrengthSummaryMetrics),
        nameof(IsTimedActivitySummary), nameof(ShowsTimedActivityDistance))]
    private WorkoutActivitySectionItem? _selectedActivity;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TimedSummaryMetrics))]
    private string _summaryDuration = "<1 min";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TimedSummaryMetrics))]
    private string _summaryEffortText = string.Empty;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TimedSummaryMetrics))]
    private string _summaryDistanceText = string.Empty;
    [ObservableProperty] private int _summaryPrCount;
    [ObservableProperty] private string _summaryStatusText = string.Empty;
    [ObservableProperty] private string _summaryTitle = "Workout_Session_SummaryCompleteTitle";
    [ObservableProperty] private string _summaryTotalVolume = "0 kg";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SwapStatusTextKey), nameof(HasSwapStatus), nameof(HasSwapCandidates), nameof(ShowNoSwapCandidates), nameof(CanConfirmSwap), nameof(ShowSwapLeave), nameof(ShowSwapConfirmHint), nameof(SwapConfirmHint), nameof(ShowSwapConfirm))]
    private ObservableCollection<ExerciseSwapOption> _swapCandidates = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SwapStatusTextKey), nameof(HasSwapStatus), nameof(HasSwapError), nameof(CanRetrySwap), nameof(ShowNoSwapCandidates), nameof(ShowSwapConfirm))]
    private string _swapErrorText = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanDismissSwap), nameof(ShowSwapLeave), nameof(SwapConfirmText), nameof(CanConfirmSwap), nameof(ShowSwapConfirmHint), nameof(SwapConfirmHint), nameof(ShowSwapConfirm))]
    private bool _swapNeedsReload;

    [ObservableProperty] private string _swapTargetName = string.Empty;
    private int _swapVersion;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ExercisePositionText), nameof(PreviewExercisesCount),
        nameof(PreviewExercisesLabel))]
    private int _totalExercisesInActivity;

    [ObservableProperty] private bool _isMovementNoteOpen;
    [ObservableProperty] private bool _isMovementNoteBusy;
    [ObservableProperty] private string _movementNoteText = string.Empty;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMovementNoteError))]
    private string _movementNoteErrorText = string.Empty;
    /// <summary>True when saving the movement note failed.</summary>
    public bool HasMovementNoteError => !string.IsNullOrWhiteSpace(MovementNoteErrorText);
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMovementNoteStatus))]
    private string _movementNoteStatusText = string.Empty;
    /// <summary>True when a movement note status is shown.</summary>
    public bool HasMovementNoteStatus => !string.IsNullOrWhiteSpace(MovementNoteStatusText);

    private int _workoutDayId;
    private bool _isRestDay;
    private Guid? _plannedSessionId;
    private DateTime _plannedSessionStartedAtUtc;
    private DateTime? _pendingCompletionAtUtc;
    private int? _pendingCompletionSeconds;
    private int? _pendingCompletionRpe;
    private decimal? _pendingCompletionDistanceKm;
    private readonly Stopwatch _plannedSessionTimer = new();
    private readonly SemaphoreSlim _timingGate = new(SingleConcurrentOperation, SingleConcurrentOperation);
    // A non-waiting guard: a late Finish can release it even after this page is disposed.
    private int _completionInFlight;
    private CancellationTokenSource? _timingLoopCancellation;
    private Guid? _timingIntervalId;
    private Guid? _pendingResumeOperationId;
    private PendingTimingCheckpoint? _pendingTimingCheckpoint;
    private int _confirmedActiveSeconds;
    private bool _sessionCreated;
    // A start whose answer never arrived. It is reconciled with the server before it is replayed, and a replay reuses
    // the same identity, so a lost response can never create a second session.
    private (int WorkoutDayId, Guid SessionId, DateTime StartedAtUtc)? _unacknowledgedStart;

    /// <summary>The session this page is running, or nothing before a start is acknowledged.</summary>
    internal Guid? PlannedSessionId => _sessionCreated ? _plannedSessionId : null;
    private bool _appSuspended;
    private bool _hasLoadedSession;
    /// <summary>A measured interval the server has not confirmed yet, replayed on the next checkpoint.</summary>
    private sealed record PendingTimingCheckpoint(Guid OperationId, Guid IntervalId, int MeasuredSeconds, bool Pause);
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsTimedActivityActive), nameof(CanPauseTimedActivity),
        nameof(CanResumeTimedActivity), nameof(TimedActivityStateKey))]
    private bool _isTimedActivityRunning;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanStartActivity))]
    private bool _isActivityUnsafe;

    // Timed running surface. One timing authority stays behind these values: confirmed server time
    // plus the existing local stopwatch, exactly like the strength flow.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanPauseTimedActivity), nameof(CanResumeTimedActivity),
        nameof(TimedActivityStateKey))]
    private bool _isTimedActivityPaused;
    [ObservableProperty] private bool _isAbandonConfirmationVisible;
    [ObservableProperty] private string _timedActivityElapsedText = "00:00";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTimedActivityPhase))]
    private string _timedActivityPhaseKey = string.Empty;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTimedActivityCountdown))]
    private string _timedActivityRemainingText = string.Empty;
    [ObservableProperty] private double _timedActivityProgressValue;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TimedActivityRpe), nameof(TimedActivityRpeText),
        nameof(HasTimedActivityRpe))]
    private double _timedActivityRpeValue;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTimedActivityDistance))]
    private string _timedActivityDistanceText = string.Empty;
    private CancellationTokenSource? _timedDisplayCancellation;
    private bool _abandonOutcomeUnknown;
    /// <summary>One abandon request at a time. The page-wide busy flag is not the gate: it is true for
    /// every session operation, so a slow load or sync left both confirmation buttons inert.</summary>
    private bool _abandonInFlight;
    private readonly IRollingPlanGateway? _rollingGateway;
    private readonly Func<CancellationToken, Task<Guid?>>? _rollingAccountIdProvider;
    private readonly Func<RollingPlanGatewayContext>? _rollingContextProvider;
    private Guid? _rollingAccountId;
    private Guid? _rollingPendingWriteId;
    private DateTimeOffset? _rollingTimerDeadlineUtc;
    private string _rollingOutcome = string.Empty;
    private string _rollingNextAction = string.Empty;
    private string _rollingStatusText = string.Empty;
    private Guid? _rollingPlanId;
    private Guid? _rollingRevisionId;
    private int? _rollingPlanVersion;
    private string? _rollingEvidenceFingerprint;
    private IReadOnlyList<RollingPlanOccurrenceDto> _rollingOccurrences = [];

    /// <summary>Takes the session use cases and the navigation callbacks.</summary>
    public WorkoutSessionViewModel(
        IWorkoutSessionActionUseCase session,
        ICycleOverviewUseCase cycleOverview,
        Func<string, Task> navigateAsync,
        IStrengthPlanProposalClientV020? planning = null,
        Func<SavedActivityAnswersDto, Task<HiitConfirmationChoice>>? confirmHiitAsync = null,
        Func<Task>? updateHiitAsync = null,
        Func<int, Task>? sessionCompletedAsync = null,
        IRollingPlanGateway? rollingGateway = null,
        Func<CancellationToken, Task<Guid?>>? rollingAccountIdProvider = null,
        Func<RollingPlanGatewayContext>? rollingContextProvider = null,
        Func<StartWorkoutSessionCommand, Task<MuscleCuties.UseCases.Features.Workout.ActiveSession.ActiveWorkoutSessionSnapshot>>? startReadyAsync = null,
        Func<Task>? planAdjustedAsync = null,
        MuscleCuties.Core.Services.Auth.ITokenStorage? protectedRecovery = null,
        TimeProvider? clock = null, WorkoutFinishRecovery? finishRecovery = null,
        IHapticFeedback? haptics = null, Func<Guid, Task>? openHistoryAsync = null,
        CancellationToken accountCancellation = default, WorkoutSessionCopies? copies = null)
    {
        _copies = copies;
        _haptics = haptics;
        _openHistoryAsync = openHistoryAsync;
        PainLocations.Add(new PainLocationOption { Key = "Knee", Label = UiTextCatalog.Get("Workout_Bloom_PainKnee") });
        PainLocations.Add(new PainLocationOption { Key = "Hip", Label = UiTextCatalog.Get("Workout_Bloom_PainHip") });
        PainLocations.Add(new PainLocationOption { Key = "Back", Label = UiTextCatalog.Get("Workout_Bloom_PainBackLocation") });
        PainLocations.Add(new PainLocationOption { Key = "Shoulder", Label = UiTextCatalog.Get("Workout_Bloom_PainShoulder") });
        PainLocations.Add(new PainLocationOption { Key = "Wrist", Label = UiTextCatalog.Get("Workout_Bloom_PainWrist") });
        PainLocations.Add(new PainLocationOption { Key = "Other", Label = UiTextCatalog.Get("Workout_Bloom_PainOther") });
        _session = session;
        _protectedRecovery = protectedRecovery;
        _finishRecovery = finishRecovery;
        _clock = clock ?? TimeProvider.System;
        _planAdjustedAsync = planAdjustedAsync;
        _navigateAsync = navigateAsync;
        _planning = planning;
        _confirmHiitAsync = confirmHiitAsync;
        _updateHiitAsync = updateHiitAsync;
        _sessionCompletedAsync = sessionCompletedAsync;
        _accountCancellation = accountCancellation;
        _rollingGateway = rollingGateway;
        _rollingAccountIdProvider = rollingAccountIdProvider;
        _rollingContextProvider = rollingContextProvider;
        _startReadyAsync = startReadyAsync;
    }

    /// <summary>The last rolling outcome shown for this session.</summary>
    public string RollingOutcome => _rollingOutcome;
    /// <summary>The next action the server asked for.</summary>
    public string RollingNextAction => _rollingNextAction;
    /// <summary>Localized outcome and reason text, free of private health details.</summary>
    public string RollingStatusText => _rollingStatusText;
    /// <summary>The stable plan ID from the rolling decision.</summary>
    public Guid? RollingPlanId => _rollingPlanId;
    /// <summary>The exact plan revision the rolling decision was read from.</summary>
    public Guid? RollingRevisionId => _rollingRevisionId;
    /// <summary>The saved rolling plan version.</summary>
    public int? RollingPlanVersion => _rollingPlanVersion;
    /// <summary>The pending write identity preserved across reconnect and relaunch.</summary>
    public Guid? RollingPendingWriteId => _rollingPendingWriteId;
    /// <summary>The active timer deadline carried by the rolling session snapshot.</summary>
    public DateTimeOffset? RollingTimerDeadlineUtc => _rollingTimerDeadlineUtc;
    /// <summary>The occurrences returned by the rolling decision.</summary>
    public IReadOnlyList<RollingPlanOccurrenceDto> RollingOccurrences => _rollingOccurrences;
    /// <summary>True when a rolling decision has been applied.</summary>
    public bool HasRollingResolution => !string.IsNullOrWhiteSpace(_rollingOutcome);

    /// <summary>Resolves once for this open without starting a session.</summary>
    public async Task<RollingPlanResolutionResponse?> ResolveRollingPlanAsync(
        CancellationToken cancellationToken = default)
    {
        if (_rollingGateway is null) return null;
        var accountId = _rollingAccountIdProvider is null
            ? Guid.Empty
            : await _rollingAccountIdProvider(cancellationToken).ConfigureAwait(false) ?? Guid.Empty;
        if (accountId == Guid.Empty) return null;
        if (_rollingAccountId is { } previousAccount && previousAccount != accountId)
            _rollingEvidenceFingerprint = null;
        _rollingAccountId = accountId;
        var localDate = DateOnly.FromDateTime(DateTime.Today);
        var timeZoneId = TimeZoneInfo.Local.Id;
        var request = RollingPlanUiCopy.Request(Guid.NewGuid().ToString("N"), localDate, timeZoneId,
            _rollingPlanVersion, evidenceFingerprint: _rollingEvidenceFingerprint);
        var context = _rollingContextProvider?.Invoke() ??
            RollingPlanUiCopy.Context(activePlanVersion: _rollingPlanVersion, timeZoneId: timeZoneId,
                evidenceFingerprint: _rollingEvidenceFingerprint);
        var response = await _rollingGateway.ResolveOrLoadCachedAsync(accountId, request, context,
            cancellationToken).ConfigureAwait(false);
        ApplyRollingResponse(response);
        return response;
    }

    /// <summary>Moves one occurrence once; does not change the recurring future preference.</summary>
    public Task<RollingPlanResolutionResponse?> MoveOccurrenceAsync(Guid occurrenceId, DateOnly targetDate,
        string? idempotencyKey = null, CancellationToken cancellationToken = default) =>
        AdjustOccurrenceAsync(occurrenceId, targetDate, null, null, idempotencyKey, cancellationToken);

    /// <summary>Marks one occurrence as rest once.</summary>
    public Task<RollingPlanResolutionResponse?> RestOccurrenceAsync(Guid occurrenceId,
        string? idempotencyKey = null, CancellationToken cancellationToken = default) =>
        AdjustOccurrenceAsync(null, null, occurrenceId, null, idempotencyKey, cancellationToken);

    /// <summary>Undoes one earlier occurrence adjustment.</summary>
    public Task<RollingPlanResolutionResponse?> UndoOccurrenceAdjustmentAsync(Guid adjustmentId,
        string? idempotencyKey = null, CancellationToken cancellationToken = default) =>
        AdjustOccurrenceAsync(null, null, null, adjustmentId, idempotencyKey, cancellationToken);

    private async Task<RollingPlanResolutionResponse?> AdjustOccurrenceAsync(Guid? moveId, DateOnly? targetDate,
        Guid? restId, Guid? undoId, string? idempotencyKey, CancellationToken cancellationToken)
    {
        if (_rollingGateway is null) return null;
        var accountId = await ResolveRollingAccountAsync(cancellationToken).ConfigureAwait(false);
        if (accountId == Guid.Empty) return null;
        var localDate = DateOnly.FromDateTime(DateTime.Today);
        var timeZoneId = TimeZoneInfo.Local.Id;
        var request = RollingPlanUiCopy.Request(idempotencyKey ?? Guid.NewGuid().ToString("N"), localDate,
            timeZoneId, _rollingPlanVersion, moveId, targetDate, restId, undoId,
            evidenceFingerprint: _rollingEvidenceFingerprint);
        var response = await _rollingGateway.AdjustOccurrenceAsync(accountId, request, cancellationToken)
            .ConfigureAwait(false);
        ApplyRollingResponse(response);
        return response;
    }

    /// <summary>Saves a recurring future preference through the resolve route.</summary>
    public async Task<RollingPlanResolutionResponse?> SaveFuturePreferenceAsync(
        RollingFuturePreferenceDto preference, string? idempotencyKey = null,
        CancellationToken cancellationToken = default)
    {
        if (_rollingGateway is null) return null;
        var accountId = await ResolveRollingAccountAsync(cancellationToken).ConfigureAwait(false);
        if (accountId == Guid.Empty) return null;
        var localDate = DateOnly.FromDateTime(DateTime.Today);
        var timeZoneId = TimeZoneInfo.Local.Id;
        var request = RollingPlanUiCopy.Request(idempotencyKey ?? Guid.NewGuid().ToString("N"), localDate,
            timeZoneId, _rollingPlanVersion, futurePreference: preference,
            evidenceFingerprint: _rollingEvidenceFingerprint);
        var response = await _rollingGateway.ResolveAsync(accountId, request, cancellationToken)
            .ConfigureAwait(false);
        ApplyRollingResponse(response);
        return response;
    }

    private async Task<Guid> ResolveRollingAccountAsync(CancellationToken cancellationToken)
    {
        if (_rollingAccountId is { } bound && bound != Guid.Empty) return bound;
        if (_rollingAccountIdProvider is null) return Guid.Empty;
        var accountId = await _rollingAccountIdProvider(cancellationToken).ConfigureAwait(false) ?? Guid.Empty;
        if (accountId != Guid.Empty) _rollingAccountId = accountId;
        return accountId;
    }

    private void ApplyRollingResponse(RollingPlanResolutionResponse response)
    {
        _rollingOutcome = response.Outcome ?? string.Empty;
        _rollingNextAction = response.NextAction ?? string.Empty;
        _rollingStatusText = RollingPlanUiCopy.StatusText(response);
        _rollingPlanId = response.PlanId;
        _rollingRevisionId = response.RevisionId;
        _rollingPlanVersion = response.PlanVersion;
        if (!string.IsNullOrWhiteSpace(response.EvidenceFingerprint))
            _rollingEvidenceFingerprint = response.EvidenceFingerprint;
        _rollingPendingWriteId = response.PendingWriteId;
        _rollingTimerDeadlineUtc = response.ActiveSession?.TimerDeadlineUtc;
        _rollingOccurrences = response.Occurrences ?? [];
        OnPropertyChanged(nameof(RollingOutcome));
        OnPropertyChanged(nameof(RollingNextAction));
        OnPropertyChanged(nameof(RollingStatusText));
        OnPropertyChanged(nameof(RollingPlanId));
        OnPropertyChanged(nameof(RollingRevisionId));
        OnPropertyChanged(nameof(RollingPlanVersion));
        OnPropertyChanged(nameof(RollingPendingWriteId));
        OnPropertyChanged(nameof(RollingTimerDeadlineUtc));
        OnPropertyChanged(nameof(RollingOccurrences));
        OnPropertyChanged(nameof(HasRollingResolution));
        NotifyTodayAdjustment();
    }

    private async Task<bool> EnsureRollingAccountCurrentAsync()
    {
        if (_rollingGateway is null || _rollingAccountId is null || _rollingAccountIdProvider is null)
            return true;
        var current = await _rollingAccountIdProvider(CancellationToken.None).ConfigureAwait(false);
        return current == _rollingAccountId;
    }

    private volatile bool _disposed;
    private bool CompletionInactive => _disposed || _accountCancellation.IsCancellationRequested;

    /// <summary>Releases the view model's subscriptions and timers.</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _recoveryOwner = null;
        ResetRestClock();
        _timingLoopCancellation?.Cancel();
        _timingLoopCancellation?.Dispose();
        _timingLoopCancellation = null;
        StopTimedActivityDisplay();
        _timingGate.Dispose();
        GC.SuppressFinalize(this);
    }

    /// <summary>The workout day the session belongs to.</summary>
    public int WorkoutDayId => _workoutDayId;
    /// <summary>True on the activity intro screen.</summary>
    public bool IsActivityIntro => CurrentScreen == SessionScreen.ActivityIntro;
    /// <summary>True when the day holds more than one activity and the intro offers the choice.</summary>
    public bool ShowsActivityChoices => IsActivityIntro && ActivityCards.Count > 1;

    /// <summary>Keeps the intro's activity list in step with the screen.</summary>
    partial void OnCurrentScreenChanged(SessionScreen value)
    {
        OnPropertyChanged(nameof(ShowsActivityChoices));
        OnPropertyChanged(nameof(IsSessionRunning));
        NotifyLiveBloom();
    }
    /// <summary>True on the exercise screen.</summary>
    public bool IsExerciseFlow => CurrentScreen == SessionScreen.ExerciseFlow;
    /// <summary>True on any summary-family screen: the timed summary, S42 review, S41 save failed, B30 saved or B35 summary.</summary>
    public bool IsActivitySummary => CurrentScreen is SessionScreen.ActivitySummary or SessionScreen.Review
        or SessionScreen.SaveFailed or SessionScreen.Saved or SessionScreen.SavedSummary;
    /// <summary>True on the legacy timed activity summary screen.</summary>
    public bool IsTimedSummary => CurrentScreen == SessionScreen.ActivitySummary;
    /// <summary>True on S42, the review workout screen before saving.</summary>
    public bool IsReviewScreen => CurrentScreen == SessionScreen.Review;
    /// <summary>True on S41, the workout not saved screen.</summary>
    public bool IsSaveFailed => CurrentScreen == SessionScreen.SaveFailed;
    /// <summary>True on B30, the workout saved screen.</summary>
    public bool IsSavedScreen => CurrentScreen == SessionScreen.Saved;
    /// <summary>True on B35, the saved workout summary.</summary>
    public bool IsSavedSummary => CurrentScreen == SessionScreen.SavedSummary;
    /// <summary>True on the timed activity screen.</summary>
    public bool IsTimedActivityScreen => CurrentScreen == SessionScreen.TimedActivity;
    /// <summary>True when a timed activity is running.</summary>
    public bool IsTimedActivityActive => IsTimedActivityScreen && _plannedSessionId.HasValue;
    /// <summary>True when the timed activity can be paused.</summary>
    public bool CanPauseTimedActivity =>
        IsTimedActivityActive && !IsTimedActivityPaused && !IsBusy && _pendingCompletionAtUtc is null;
    /// <summary>True when the timed activity can be resumed.</summary>
    public bool CanResumeTimedActivity =>
        IsTimedActivityActive && IsTimedActivityPaused && !IsBusy && _pendingCompletionAtUtc is null;
    /// <summary>True when the timed activity has a phase.</summary>
    public bool HasTimedActivityPhase => !string.IsNullOrEmpty(TimedActivityPhaseKey);
    /// <summary>True when a countdown is shown.</summary>
    public bool HasTimedActivityCountdown => !string.IsNullOrEmpty(TimedActivityRemainingText);
    /// <summary>Distance is only offered on a timed activity that has one, so a walk shows it and a mobility flow does</summary>
    /// not.</summary>
    public bool ShowsTimedActivityDistance => IsTimedActivityScreen && SelectedActivity is not null &&
        TimedActivityProgress.SupportsDistance(SelectedActivity.Tag);
    /// <summary>True when a distance is shown for the timed activity.</summary>
    public bool HasTimedActivityDistance => !string.IsNullOrWhiteSpace(TimedActivityDistanceText);
    /// <summary>The numbers she recorded for a timed activity: the time, then effort and distance when she gave them.</summary>
    public IReadOnlyList<WorkoutMetric> TimedSummaryMetrics =>
        new[]
        {
            new WorkoutMetric(SummaryDuration, UiTextCatalog.Get("Workout_Session_ActiveTimeLabel")),
            new WorkoutMetric(SummaryEffortText, UiTextCatalog.Get("Workout_Session_SummaryEffortHeader")),
            new WorkoutMetric(SummaryDistanceText, UiTextCatalog.Get("Workout_Session_SummaryDistanceHeader"))
        }.Where(metric => metric.Value.Length > 0).ToArray();
    /// <summary>True when the summary belongs to a timed activity.</summary>
    public bool IsTimedActivitySummary => IsTimedSummary && SelectedActivity?.IsTimedActivity == true;
    /// <summary>True when the session is a rest day.</summary>
    public bool IsRestDaySession => _isRestDay;
    /// <summary>True when the start button is shown.</summary>
    public bool ShowStartButton => !_isRestDay;

    /// <summary>The intro CTA: a workout already in progress resumes instead of starting again.</summary>
    public string StartButtonText => UiTextCatalog.Get(_plannedSessionId.HasValue
        ? "Workout_Overview_ResumeWorkout"
        : "Workout_Session_StartButton");
    /// <summary>True when an effort rating was given.</summary>
    public bool HasTimedActivityRpe => TimedActivityRpe.HasValue;
    /// <summary>The effort normalised to the scale the server accepts, or null when the user left it unrated.</summary>
    public int? TimedActivityRpe => TimedActivityProgress.NormalizeRpe(TimedActivityRpeValue);
    /// <summary>The effort as text, or the unrated wording.</summary>
    public string TimedActivityRpeText => TimedActivityRpe is { } rpe
        ? UiTextCatalog.Format("Workout_Session_TimedRpeValueFormat", rpe)
        : UiTextCatalog.Get("Workout_Session_TimedRpeUnrated");
    /// <summary>The catalog key for the clock's state label, paused or running.</summary>
    public string TimedActivityStateKey => IsTimedActivityPaused
        ? "Workout_Session_TimedStatePaused"
        : "Workout_Session_TimedStateRunning";
    /// <summary>True when the strength metrics are summarised.</summary>
    public bool ShowStrengthSummaryMetrics => SelectedActivity?.IsTimedActivity != true;
    /// <summary>True when the planned session can be abandoned.</summary>
    public bool CanAbandonPlannedSession => (_sessionCreated || _unconfirmed is not null) && _plannedSessionId.HasValue && !IsBusy && _pendingCompletionAtUtc is null;
    /// <summary>True when the chosen activity can start.</summary>
    public bool CanStartActivity => !IsActivityUnsafe && !_isRestDay && SelectedActivity is not null;
    /// <summary>True when no prescription is shown.</summary>
    public bool HasNoActivityPrescription => string.IsNullOrEmpty(ActivityPrescriptionText);
    /// <summary>True when the screen accepts input.</summary>
    public bool CanInteract => !IsBusy;

    /// <summary>Do not present an incomplete exercise or intro while the initial action is still resolving.</summary>
    public bool IsSessionBodyReady => _hasLoadedSession;

    /// <summary>Marks an exercise optional or required again, dropping its sets when it becomes optional. Ignored once the</summary>
    /// exercise is logged, because the log already records what was done.</summary>
    public async Task SaveOptionalExerciseAsync(WorkoutExerciseItem item)
    {
        if (item is null || item.WorkoutDayExerciseId <= 0) return;
        if (item.IsLogged || !item.CanMarkOptional) return;
        if (!item.IsOptional) item.OptionalSets = 0;
        if (item.IsOptional == item.LastSavedIsOptional && item.OptionalSets == item.LastSavedOptionalSets)
            return;

        try
        {
            if (!await SessionOpenedAsync())
            {
                item.RevertOptionalState();
                return;
            }
            await _session.SetExerciseOptionalAsync(new SetWorkoutExerciseOptionalRequest(
                item.WorkoutDayExerciseId, item.IsOptional, item.IsOptional ? item.OptionalSets : 0));
            item.SyncSavedOptionalState();
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"[WorkoutSessionViewModel] Failed to save optional exercise state ({ex.GetType().Name}).");
            item.RevertOptionalState();
        }
    }
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasErrorReference))]
    private string _errorReference = string.Empty;

    private bool _isInitialLoadError;

    /// <summary>True when the session has an error.</summary>
    public bool HasError => !string.IsNullOrEmpty(ErrorText);
    /// <summary>True when the workout itself did not load, so the page shows one centred error state instead of an
    /// introduction with empty labels and a dead Start button.</summary>
    public bool IsSessionUnavailable => HasError && _isInitialLoadError;
    /// <summary>True when an error is reported above a session that did load. The pre-save input hint has its own
    /// reserved band, so it never opens this card.</summary>
    public bool HasInlineError => HasError && !IsSessionUnavailable && _inputValidationKey is null
        && !SaveFailedScreenCoversError;
    /// <summary>S41 already says the workout was not saved and the sets are kept, so a generic connection or finish
    /// failure is not repeated above it. A support reference or a specific reason keeps the card.</summary>
    private bool SaveFailedScreenCoversError => IsSaveFailed && !HasErrorReference &&
        ErrorText is "Workout_Session_ConnectionRetry" or "Workout_Session_FinishFailed";
    /// <summary>The live set, S41 and B30 own their whole frame, so the Back and session-name header is left out.</summary>
    public bool ShowsSessionHeader => !IsExerciseFlow && !IsSaveFailed && !IsSavedScreen;
    /// <summary>The pre-save input hint on screen, or empty. The band above the logging body shows it.</summary>
    public string InputValidationText => _inputValidationKey ?? string.Empty;
    /// <summary>True while the input hint is on screen.</summary>
    public bool HasInputValidationMessage => _inputValidationKey is not null;
    /// <summary>True when the hint floats over the live set; the paused screen has no fields to correct.</summary>
    public bool ShowsInputHint => HasInputValidationMessage && !IsSessionPaused;
    /// <summary>True when the activity introduction is shown; a failed load keeps it hidden.</summary>
    public bool ShowActivityIntro => IsActivityIntro && !IsSessionUnavailable;
    /// <summary>True when the failed load can be retried.</summary>
    public bool CanRetryLoad => HasError && _isInitialLoadError;
    /// <summary>True when the error has a reference.</summary>
    public bool HasErrorReference => HasError && !string.IsNullOrEmpty(ErrorReference);
    // The page is pushed before the session is fetched. Without this gate the empty state
    // renders for one frame and then disappears once the activities arrive.
    /// <summary>True when the day has no activities.</summary>
    public bool HasNoActivities => _hasLoadedSession && !IsBusy && !HasError && ActivityCards.Count == 0;
    /// <summary>True when the day has activities to choose from.</summary>
    public bool HasActivityChoices => _hasLoadedSession && !IsBusy && !HasError && ActivityCards.Count > 0;
    /// <summary>True when swap candidates are loaded.</summary>
    public bool HasSwapCandidates => SwapCandidates.Count > 0;
    /// <summary>True when the swap failed.</summary>
    public bool HasSwapError => !string.IsNullOrEmpty(SwapErrorText);

    /// <summary>Trying again helps after a failed request, not when the rules refuse a swap of this exercise.</summary>
    public bool CanRetrySwap => HasSwapError && SwapErrorText is not
        ("Workout_Swap_AfterCompletedSet" or "Workout_Swap_AfterLoggedSet" or "Workout_Swap_AfterOccurrenceEdit" or "Workout_Swap_NotApplied");
    /// <summary>True when the swap panel can be dismissed.</summary>
    public bool CanDismissSwap => !SwapNeedsReload;
    /// <summary>Leaving is offered once a sent swap needs a reload, not while it is still being saved.</summary>
    public bool ShowSwapLeave => SwapNeedsReload && !IsBusy;
    /// <summary>A swap can be confirmed with a chosen candidate, or by reloading when the recorded alternative no longer</summary>
    /// applies.</summary>
    public bool CanConfirmSwap => !IsBusy && !IsSwapLoading && (SwapNeedsReload || SwapCandidates.Any(c => c.IsSelected));
    /// <summary>True when the confirm hint is shown.</summary>
    public bool ShowSwapConfirmHint => HasSwapCandidates && !CanConfirmSwap && !IsSwapLoading && !IsBusy;
    /// <summary>The one quiet line that stands where the alternatives will appear, or null when they are there.</summary>
    public string SwapStatusTextKey => HasSwapError ? SwapErrorText
        : IsSwapLoading ? "Workout_Swap_Finding" : HasSwapCandidates ? string.Empty : SwapEmptyTextKey;
    /// <summary>True while that line is shown.</summary>
    public bool HasSwapStatus => !string.IsNullOrEmpty(SwapStatusTextKey);
    /// <summary>The confirm button stands while there is something to confirm or still to load.</summary>
    public bool ShowSwapConfirm => IsSwapLoading || HasSwapCandidates || SwapNeedsReload;
    /// <summary>Explains what the swap is still waiting for, empty once it can be confirmed.</summary>
    public string SwapConfirmHint => ShowSwapConfirmHint ? UiTextCatalog.Get("Workout_Swap_SelectCandidateHint") : string.Empty;
    /// <summary>The confirm button reads as a reload when the exercise has to be fetched again rather than exchanged.</summary>
    public string SwapConfirmText => SwapNeedsReload
        ? UiTextCatalog.Get("Workout_Swap_ReloadExercise")
        : UiTextCatalog.Get(_introSwapTarget is null ? "Workout_Swap_ConfirmSwap" : "Workout_Adjust_ReviewSwap");
    /// <summary>True when no swap candidate was found.</summary>
    public bool ShowNoSwapCandidates => !IsSwapLoading && !HasSwapCandidates && !HasSwapError;
    /// <summary>True when a celebration is shown.</summary>
    public bool HasCelebration => Celebration != CelebrationType.None && !IsActivitySummary;
    /// <summary>Where the current exercise sits in its activity, counted from one.</summary>
    public string ExercisePositionText => UiTextCatalog.Format(
        "Workout_Session_ExercisePositionFormat", CurrentExerciseIndex + 1, TotalExercisesInActivity);
    /// <summary>Show or hide wording for the tips toggle.</summary>
    public string TipsButtonText => UiTextCatalog.Get(
        IsTipsExpanded ? "Workout_Session_TipsHide" : "Workout_Session_TipsShow");
    /// <summary>The remaining rest as a clock.</summary>
    public string RestTimerDisplay => DisplayFormat.Timer(RestTimerRemainingSeconds);

    /// <summary>True once the rest has run out and the next set is due.</summary>
    public bool IsRestFinished => IsRestTimerVisible && !IsRestTimerRunning && RestTimerRemainingSeconds == 0;
    /// <summary>True while a paused rest still has time left.</summary>
    public bool IsRestOnHold => IsRestTimerVisible && !IsRestTimerRunning && RestTimerRemainingSeconds > 0;
    /// <summary>Names the rest bar: resting, or done resting.</summary>
    public string RestTitleText => UiTextCatalog.Get(IsRestFinished ? "Workout_Live_RestFinished" : "Workout_Live_Rest");

    /// <summary>The remaining rest as a 0–1 fraction for the ring; without a running timer there is no progress to draw.</summary>
    public double RestTimerProgress => RestTimerTotalSeconds > 0
        ? Math.Clamp((double)RestTimerRemainingSeconds / RestTimerTotalSeconds, 0, 1)
        : 0;

    /// <summary>Starts the rest countdown.</summary>
    [RelayCommand]
    public async Task StartRestTimerAsync(int seconds)
    {
        ResetRestClock();
        if (seconds <= 0) return;
        RestTimerTotalSeconds = RestTimerRemainingSeconds = Math.Min(seconds, 3600);
        IsRestTimerVisible = true;
        RunRestClock();
        await SaveDraftAsync();
    }

    private void RunRestClock()
    {
        IsRestTimerRunning = true;
        _restSample = _clock.GetUtcNow();
        _restDeadline = _restSample.Value.AddSeconds(RestTimerRemainingSeconds);
        var cancellation = new CancellationTokenSource();
        _restTimerCancellation?.Cancel();
        _restTimerCancellation?.Dispose();
        _restTimerCancellation = cancellation;
        _ = CountRestTimerAsync(++_restTimerVersion, SynchronizationContext.Current, cancellation.Token);
    }

    /// <summary>Freezes the remaining time, not an active deadline.</summary>
    [RelayCommand]
    public async Task PauseRestTimerAsync()
    {
        if (!IsRestTimerRunning) return;
        AdvanceRestTimer(_restTimerVersion);
        IsRestTimerRunning = false;
        _restDeadline = null;
        await SaveDraftAsync();
    }

    /// <summary>Only this explicit action turns paused rest into a running clock.</summary>
    [RelayCommand]
    public async Task ResumeRestTimerAsync()
    {
        if (IsRestTimerRunning || !IsRestTimerVisible || RestTimerRemainingSeconds <= 0) return;
        RunRestClock();
        await SaveDraftAsync();
    }

    [RelayCommand]
    public async Task AddRestTimerSecondsAsync(int seconds)
    {
        if (!IsRestTimerVisible || seconds <= 0) return;
        if (IsRestTimerRunning) AdvanceRestTimer(_restTimerVersion);
        var added = Math.Min(seconds, 3600 - RestTimerRemainingSeconds);
        RestTimerRemainingSeconds += added;
        RestTimerTotalSeconds = Math.Min(3600, RestTimerTotalSeconds + added);
        if (IsRestTimerRunning) RunRestClock();
        await SaveDraftAsync();
    }

    [RelayCommand]
    public async Task StopRestTimerAsync()
    {
        ResetRestClock();
        await SaveDraftAsync();
    }

    private void ResetRestClock()
    {
        ++_restTimerVersion;
        _restTimerCancellation?.Cancel();
        _restTimerCancellation?.Dispose();
        _restTimerCancellation = null;
        _restDeadline = _restSample = null;
        IsRestTimerRunning = IsRestTimerVisible = false;
        RestTimerRemainingSeconds = RestTimerTotalSeconds = 0;
    }

    /// <summary>Counts the rest down and reports each tick.</summary>
    private async Task CountRestTimerAsync(int version, SynchronizationContext? context,
        CancellationToken cancellationToken)
    {
        try
        {
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
            while (await timer.WaitForNextTickAsync(cancellationToken))
                if (context is null)
                    AdvanceRestTimer(version);
                else
                    context.Post(_ => AdvanceRestTimer(version), null);
        }
        catch (OperationCanceledException) { }
    }

    /// <summary>Counts the rest down one second per tick and stops at zero, ignoring ticks from a timer that has been</summary>
    /// replaced.</summary>
    private void AdvanceRestTimer(int version)
    {
        if (version != _restTimerVersion || !IsRestTimerRunning) return;
        var now = _clock.GetUtcNow();
        RestTimerRemainingSeconds = _restDeadline is { } deadline && now >= _restSample
            ? (int)Math.Clamp(Math.Ceiling((deadline - now).TotalSeconds), 0, RestTimerRemainingSeconds) : 0;
        _restSample = now;
        if (RestTimerRemainingSeconds == 0)
        {
            IsRestTimerRunning = false;
            _restTimerCancellation?.Cancel();
        }
    }

    // Awaitable for callers and tests; the query setter can start it without async void.
    /// <summary>Loads one session day. A running timed session is checkpointed first, and the load is refused when that</summary>
    /// checkpoint cannot be confirmed, so measured time is never lost silently.</summary>
    public async Task LoadSession(int workoutDayId, string? activityTag = null, bool pickerOnly = false, ReadySessionRoute? readyRoute = null,
        WorkoutOpening? opening = null)
    {
        var version = ++_loadVersion;
        _sessionLoadInProgress = true;
        (int? Effort, decimal? Distance)? rejectedFinishDraft = null;
        _loadPickerOnly = pickerOnly;
        _recoveryOwner = null;
        _readyRoute = readyRoute;
        _requestedActivityTag = activityTag;
        if (_plannedSessionId.HasValue)
        {
            var suspended = await SuspendTimingAsync();
            if (version != _loadVersion)
                return;
            if (!suspended)
            {
                _sessionLoadInProgress = false;
                return;
            }
        }
        ResetRestClock();
        if (_workoutDayId != workoutDayId)
        {
            _todayActiveAdjustmentId = null;
            _todayActiveAdjustmentVersion = null;
            _todayInspectedStamp = null;
            _todayLastAdjustedRowId = 0;
        }
        ClearTodayPreview();
        _todayAdjustmentMessage = string.Empty;
        _workoutDayId = workoutDayId;
        SetSessionBodyReady(false);
        OnPropertyChanged(nameof(HasNoActivities));
        OnPropertyChanged(nameof(HasActivityChoices));
        ResetSwapPanel();
        ActivityCards = [];
        SelectedActivity = null;
        OnPropertyChanged(nameof(ShowsActivityChoices));
        CurrentExercise = null;
        CurrentExerciseIndex = 0;
        TotalExercisesInActivity = 0;
        ExerciseProgress = [];
        ActivityMovements = [];
        DayTitle = "Workout";
        _skippedIds.Clear();
        _painReportedIds.Clear();
        IsPainReportVisible = false;
        IsSessionPaused = false;
        PausedElapsedText = "00:00";
        OnPropertyChanged(nameof(HasPainReports));
        _prIds.Clear();
        _zeroWeightAccepted.Clear();
        _tapSettledAt = null;
        _savedLogs.Clear();
        _activityTimers.Clear();
        _completedSessionId = null;
        _completedSnapshot = null;
        _saveCelebrated = false;
        ConfirmedSaveCelebrations = 0;
        _reviewElapsedSeconds = 0;
        ReviewExercises.Clear();
        ReviewErrorText = string.Empty;
        OnPropertyChanged(nameof(HasReviewExercises));
        Celebration = CelebrationType.None;
        IsActivityComplete = false;
        CurrentScreen = SessionScreen.ActivityIntro;
        ErrorText = string.Empty;
        if (!pickerOnly && TryPaint(workoutDayId, activityTag, readyRoute, opening))
        {
            // The page is complete already. What follows is the server's confirmation, never a wait on screen.
            _sessionLoadInProgress = false;
            _appSuspended = false;
            _confirming = ConfirmOpeningAsync(version);
            await (_filling = FillAfterAsync(_confirming, version));
            return;
        }
        IsBusy = true;
        try
        {
            if (workoutDayId <= 0)
                throw new InvalidOperationException("This workout could not be found. Go back and choose a workout.");
            if (opening is not null)
            {
                // The copy is gone since the tap: wait for the start here, as the page did without one.
                var started = await opening.AnswerOrRepeat();
                if (version != _loadVersion) return;
                _readyRoute = readyRoute = opening.Route with { SessionId = started.SessionId };
            }

            var detail = await _session.GetDetailAsync(workoutDayId);
            if (version != _loadVersion) return;
            RollingPlanResolutionResponse? rolling = null;
            if (_rollingGateway is not null)
            {
                try
                {
                    rolling = await ResolveRollingPlanAsync();
                    if (version != _loadVersion) return;
                    await RefreshDayPrescriptionAsync(version);
                    if (version != _loadVersion) return;
                }
                catch (Exception exception) when (exception is not OutOfMemoryException)
                {
                    Trace.WriteLine($"[WorkoutSession] Rolling resolution unavailable ({exception.GetType().Name}).");
                }
            }
            var existingSession = readyRoute is not null && _finishRecovery is not null
                ? await _finishRecovery.ReadExactAsync(readyRoute.SessionId)
                : await _session.GetPlannedSessionAsync(workoutDayId);
            if (version != _loadVersion) return;
            if (readyRoute is not null && (readyRoute.DayId != workoutDayId || existingSession is not
                { IsCompleted: false, IsCanceled: false, CompletedAtUtc: null } ||
                existingSession.SessionId != readyRoute.SessionId || existingSession.OccurrenceId != readyRoute.OccurrenceId ||
                existingSession.PlannedWorkoutDayId != workoutDayId))
                throw new WorkoutSessionStartBlockedException(WorkoutSessionStartBlockCode.SessionNotActive);
            var recoveryOwner = readyRoute is not null && _rollingAccountIdProvider is not null
                ? await _rollingAccountIdProvider(default) : null;
            if (version != _loadVersion) return;
            ApplyDetailFacts(detail,
                string.Equals(rolling?.Outcome, RollingPlanResolutionOutcome.Rest, StringComparison.Ordinal));
            _sessionOccurrence = existingSession?.OccurrenceId;
            _plannedSessionId = !pickerOnly && existingSession is { IsCompleted: false, IsCanceled: false }
                ? existingSession.SessionId : null;
            _sessionCreated = _plannedSessionId.HasValue;
            if (_unacknowledgedStart is { } unacknowledged &&
                (unacknowledged.WorkoutDayId != workoutDayId || _sessionCreated))
                _unacknowledgedStart = null;
            OnPropertyChanged(nameof(StartButtonText));
            IsActivityUnsafe = false;
            if (rolling?.Outcome is RollingPlanResolutionOutcome.Unsolved or RollingPlanResolutionOutcome.ServiceUnavailable)
            {
                ErrorText = RollingStatusText;
                IsActivityUnsafe = rolling.RequiresSafetyReview ||
                    string.Equals(rolling.NextAction, "ReviewSafety", StringComparison.Ordinal);
            }
            ResetSessionClocks();
            _confirmedActiveSeconds = existingSession?.ConfirmedActiveSeconds ?? 0;
            _plannedSessionStartedAtUtc = existingSession?.StartedAtUtc ?? default;
            OnPropertyChanged(nameof(CanAbandonPlannedSession));
            if (readyRoute is not null && recoveryOwner is Guid draftOwner && _finishRecovery is not null)
            {
                rejectedFinishDraft = await _finishRecovery.ReadRejectedDraftAsync(draftOwner, readyRoute);
                if (version != _loadVersion) return;
            }
            TimedActivityRpeValue = rejectedFinishDraft?.Effort ?? 0;
            TimedActivityDistanceText = rejectedFinishDraft?.Distance?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
            if (version != _loadVersion) return;
            ShowDetail(detail);
            _ = RememberAsync();
            await RestorePainSkipsAsync();
            if (version != _loadVersion) return;
            RefreshActivityCards();
            IsBusy = false;
            SelectActivity(OpeningActivity(activityTag, _sessionCreated));

            if (!pickerOnly && _plannedSessionId is { } sessionId && SelectedActivity is not null)
            {
                var firstPending = SelectedActivity.Exercises
                    .Select((item, index) => (item, index))
                    .FirstOrDefault(p => !p.item.IsLogged && !_skippedIds.Contains(p.item.WorkoutDayExerciseId));
                if (!SelectedActivity.IsTimedActivity && firstPending.item is null)
                {
                    if (SelectedActivity.Exercises.Count == 0) return;
                    if (recoveryOwner is Guid setsOwner && setsOwner != Guid.Empty)
                    {
                        // Sets completed before a pain report wait on the phone until the workout is saved.
                        _recoveryOwner = setsOwner;
                        await RestoreDraftAsync();
                        if (version != _loadVersion) return;
                    }
                    ShowSummary();
                    return;
                }

                if (SelectedActivity.IsTimedActivity)
                {
                    // A saved timed activity may have become unsafe since it was last open. Do not show a
                    // running surface until the server accepts the resume for this appearance.
                    IsBusy = true;
                    var timingGeneration = Volatile.Read(ref _timingGeneration);
                    if (!await ResumeTimingAsync(sessionId, timingGeneration) || version != _loadVersion)
                        return;
                    if (!_activityTimers.TryGetValue(SelectedActivity, out var timer))
                        _activityTimers[SelectedActivity] = timer = new Stopwatch();
                    timer.Start();
                    IsTimedActivityRunning = true;
                    IsTimedActivityPaused = false;
                    CurrentScreen = SessionScreen.TimedActivity;
                    StartTimedActivityDisplay();
                }
                else if (firstPending.item is not null)
                {
                    IsBusy = true;
                    // A route comes from a tap on Start or Resume, which opens the exercise running. A workout found
                    // open without that tap waits on the paused page, and so does one with a pain report: nothing
                    // restarts the clock on its own. A refused finish waits there too, where it can be sent again.
                    CurrentScreen = SessionScreen.ExerciseFlow;
                    IsSessionPaused = true;
                    PausedElapsedText = FormatClock(_confirmedActiveSeconds);
                    SetCurrentExercise(firstPending.index);
                    if (recoveryOwner is Guid owner && owner != Guid.Empty && _rollingAccountIdProvider is not null &&
                        await _rollingAccountIdProvider(default) == owner && version == _loadVersion)
                    {
                        _recoveryOwner = owner;
                        await RestoreDraftAsync();
                    }
                    if (version != _loadVersion || readyRoute is null || HasPainReports || rejectedFinishDraft.HasValue) return;
                    CurrentScreen = SessionScreen.ExerciseFlow;
                    SetInitialLoadError(false);
                    await ContinueSessionAsync(sessionId);
                }
            }
        }
        catch (WorkoutActivityNoLongerSafeException) when (version == _loadVersion)
        {
            IsActivityUnsafe = true;
            ErrorText = "Workout_Session_ActivityNoLongerSafe";
        }
        catch (Exception exception)
        {
            if (version == _loadVersion)
            {
                SetInitialLoadError(true);
                ApplyFailure(ApiFailurePresenter.FromException(exception, "Ui_Workout_Error_Load"));
                OnPropertyChanged(nameof(CanRetryLoad));
            }
        }
        finally
        {
            if (version == _loadVersion)
            {
                _sessionLoadInProgress = false;
                if (rejectedFinishDraft.HasValue && !HasError && !IsActivityUnsafe)
                    ErrorText = "Workout_Session_FinishTimingRejected";
                if (!HasError)
                {
                    SetInitialLoadError(false);
                    OnPropertyChanged(nameof(CanRetryLoad));
                }
                SetSessionBodyReady(true);
                IsBusy = false;
                OnPropertyChanged(nameof(HasNoActivities));
                OnPropertyChanged(nameof(HasActivityChoices));
            }
        }
    }

    /// <summary>The facts of the day around its exercises: length, warm-up, finisher and rest.</summary>
    private void ApplyDetailFacts(WorkoutSessionDetailDto detail, bool isRestByPlan)
    {
        _isRestDay = detail.IsRestDay || isRestByPlan;
        _sessionEstimatedMinutes = detail.EstimatedTotalMinutes;
        _sessionWarmupText = detail.GeneralWarmupMinutes is > 0
            ? UiTextCatalog.Format("Workout_Session_GeneralWarmupFormat", detail.GeneralWarmupMinutes.Value)
            : string.Empty;
        _sessionFinisherText = detail.AttachedFinisher is { ActivityTypeId: (int)WorkoutActivityDto.Walking, DurationMinutes: > 0 } walk
            ? StrengthPlanGenerationDisplayMapper.StrengthDuration(detail.EstimatedTotalMinutes, walk)
            : detail.AttachedFinisher is { DurationMinutes: > 0 } finisher
            ? UiTextCatalog.Format("Workout_Session_FinisherFormat", finisher.DurationMinutes,
                WorkoutActivityOptionCatalog.Build(Enum.GetValues<WorkoutActivityDto>().ToHashSet())
                    .FirstOrDefault(option => (int)option.ActivityType == finisher.ActivityTypeId)?.Title ??
                UiTextCatalog.Get("Workout_Session_FinisherActivity"),
                finisher.TargetRpeMin, finisher.TargetRpeMax)
            : string.Empty;
        OnPropertyChanged(nameof(CanStartActivity));
        OnPropertyChanged(nameof(IsRestDaySession));
        OnPropertyChanged(nameof(ShowStartButton));
    }

    /// <summary>Clears every clock and pending finish of the previous session before another one is shown.</summary>
    private void ResetSessionClocks()
    {
        _confirmedActiveSeconds = 0;
        _timingIntervalId = null;
        _pendingResumeOperationId = null;
        _pendingTimingCheckpoint = null;
        _plannedSessionStartedAtUtc = default;
        _plannedSessionTimer.Reset();
        _pendingCompletionAtUtc = null;
        _pendingCompletionSeconds = null;
        _pendingCompletionRpe = null;
        _pendingCompletionDistanceKm = null;
        IsTimedActivityRunning = false;
        IsTimedActivityPaused = false;
        IsAbandonConfirmationVisible = false;
        _abandonOutcomeUnknown = false;
        StopTimedActivityDisplay();
        TimedActivityElapsedText = "00:00";
        TimedActivityPhaseKey = string.Empty;
        TimedActivityRemainingText = string.Empty;
        TimedActivityProgressValue = 0;
        TimedActivityRpeValue = 0;
        TimedActivityDistanceText = string.Empty;
        SummaryEffortText = string.Empty;
        SummaryDistanceText = string.Empty;
    }

    /// <summary>Invalidates a session load that has not finished when its page is left.</summary>
    internal bool CancelPendingSessionLoad()
    {
        if (!_sessionLoadInProgress)
            return false;
        _loadVersion++;
        _sessionLoadInProgress = false;
        SetSessionBodyReady(false);
        IsBusy = false;
        return true;
    }

    private void SetSessionBodyReady(bool ready)
    {
        if (_hasLoadedSession == ready)
            return;
        _hasLoadedSession = ready;
        OnPropertyChanged(nameof(IsSessionBodyReady));
    }

    /// <summary>Records whether the last load failed, and republishes the states that read it.</summary>
    private void SetInitialLoadError(bool value)
    {
        if (_isInitialLoadError == value) return;
        _isInitialLoadError = value;
        OnPropertyChanged(nameof(IsSessionUnavailable));
        OnPropertyChanged(nameof(HasInlineError));
        OnPropertyChanged(nameof(ShowActivityIntro));
    }

    /// <summary>Retries loading the session.</summary>
    [RelayCommand]
    private Task RetryLoadAsync()
    {
        return IsBusy ? Task.CompletedTask : LoadSession(_workoutDayId, _requestedActivityTag, _loadPickerOnly, _readyRoute);
    }

    /// <summary>Chooses the activity whose plan the intro shows; the Start button then starts that one.</summary>
    [RelayCommand]
    private void ChooseActivity(WorkoutActivitySectionItem? activity) => SelectActivity(activity);

    private void SelectActivity(WorkoutActivitySectionItem? activity)
    {
        if (IsBusy || activity is null || !ActivityCards.Contains(activity)) return;
        foreach (var card in ActivityCards)
            card.IsSelected = ReferenceEquals(card, activity);
        SelectedActivity = activity;
        TotalExercisesInActivity = activity.Exercises.Count;
        RefreshActivityIntro();
        if (RollingOutcome is not (RollingPlanResolutionOutcome.Unsolved or RollingPlanResolutionOutcome.ServiceUnavailable))
            ErrorText = string.Empty;
        Celebration = CelebrationType.None;
        CurrentScreen = SessionScreen.ActivityIntro;
    }

    /// <summary>Rebuilds the introduction's preview names and its prescription from the chosen activity.</summary>
    private void RefreshActivityIntro()
    {
        if (SelectedActivity is null) return;
        var canAdjust = CanAdjustToday;
        ActivityMovements =
            new ObservableCollection<ActivityMovementRow>(
                SelectedActivity.Exercises.Select((exercise, index) => BuildMovementRow(exercise, index, canAdjust)));
        var targets = string.Join(" ",
            SelectedActivity.Exercises.Select(exercise => exercise.TargetText + " " + exercise.RecommendationText));
        var rpe = Regex.Match(targets, @"RPE\s*(\d+(?:[.,]\d+)?(?:\s*[-–]\s*\d+(?:[.,]\d+)?)?)",
            RegexOptions.IgnoreCase);
        ActivityIntroIntensity = rpe.Success
            ? UiTextCatalog.Format("Workout_Session_TargetRpeFormat", rpe.Groups[1].Value)
            : UiTextCatalog.Get(targets.Contains("steady", StringComparison.OrdinalIgnoreCase)
                ? "Workout_Session_SteadyEffort"
                : "Workout_Session_ComfortableEffort");
        ActivityPrescriptionText = FormatPrescription(SelectedActivity.Prescription);
        NotifyTodayAdjustment();
        // Warm-up and finisher bracket the exercise list, so the intro orders them around it instead of
        // stacking three different kinds of line into one paragraph.
        ActivityWarmupText = SelectedActivity.Tag.Equals("STRENGTH", StringComparison.OrdinalIgnoreCase)
            ? _sessionWarmupText
            : string.Empty;
        ActivityFinisherText = SelectedActivity.Tag.Equals("STRENGTH", StringComparison.OrdinalIgnoreCase)
            ? _sessionFinisherText
            : string.Empty;
    }

    /// <summary>One inspection row: order, named target, rest, and comparable history or light first-load
    /// guidance. Progression is only shown from a comparable previous log, never invented.</summary>
    private static ActivityMovementRow BuildMovementRow(WorkoutExerciseItem exercise, int index, bool canAdjust)
    {
        var name = UiTextCatalog.TranslateRuntimeText(exercise.Name);
        var rest = exercise.Sets.FirstOrDefault(set => !set.IsWarmup)?.RestTimeSeconds ?? 0;
        var guidance = exercise.HasPreviousLog
            ? UiTextCatalog.Format("Workout_Inspect_PreviousFormat",
                UiTextCatalog.TranslateRuntimeText(exercise.PreviousText))
            : exercise.UsesStrengthMetrics && exercise.UsesWeight && !exercise.IsBodyweight
                ? UiTextCatalog.Get("Workout_Inspect_FirstLoad")
                : string.Empty;
        return new ActivityMovementRow(index + 1, name)
        {
            TargetText = exercise.TargetText,
            RestText = rest > 0 ? UiTextCatalog.Format("Workout_Inspect_RestFormat", rest) : string.Empty,
            GuidanceText = guidance,
            Cues = exercise.CueLines,
            MuscleText = exercise.TargetMuscleText,
            WorkoutDayExerciseId = exercise.WorkoutDayExerciseId,
            ExerciseId = exercise.ExerciseId,
            CanSwap = canAdjust && exercise.UsesStrengthMetrics && !exercise.IsLogged,
            SwapAccessibilityText = UiTextCatalog.Format("Workout_Adjust_SwapRowAccessibilityFormat", name)
        };
    }

    // ---- B12: today's read-only previews, Keep, Use for today and Undo ----
    // A preview never writes. Only "Use for today" commits, once, through the reviewed occurrence adjustment
    // with the future preference left untouched. The active edit and inspected stamp are read from the server,
    // so Undo after a relaunch and Start both consume the durable receipt instead of a local guess.
    private readonly Func<Task>? _planAdjustedAsync;
    private RollingAdjustmentPreview? _todayPreview;
    private OccurrenceAdjustmentApplyDto? _todayPreviewApply;
    private int? _todayPreviewPlanVersion;
    private int _todayPreviewLoadVersion;
    private int _todayPreviewTargetRowId;
    private int _todayPreviewSwapExerciseId;
    private int _todayPreviewOriginalExerciseId;
    private Guid? _todayActiveAdjustmentId;
    private long? _todayActiveAdjustmentVersion;
    private string? _todayInspectedStamp;
    private int _todayLastAdjustedRowId;
    private readonly Dictionary<string, string> _todayAdjustmentKeys = new(StringComparer.Ordinal);
    private bool _todayAdjustmentInFlight;
    private WorkoutExerciseItem? _introSwapTarget;
    private string _todayAdjustmentTitle = string.Empty;
    private string _todayAdjustmentChangeText = string.Empty;
    private string _todayAdjustmentMessage = string.Empty;

    /// <summary>Whether today's occurrence can be previewed: no live session, not unsafe, not rest.</summary>
    public bool CanAdjustToday => _rollingGateway is not null && !_sessionCreated && _unconfirmed is null && !IsActivityUnsafe &&
        !_isRestDay && SelectedActivity is not null && TodayOccurrenceId is not null &&
        RollingOutcome is RollingPlanResolutionOutcome.Ready or RollingPlanResolutionOutcome.Adapted;
    /// <summary>Whether the adjust section is shown at all (actions, a preview, a message or an undo).</summary>
    public bool ShowTodayAdjustments => CanAdjustToday || HasTodayAdjustmentPreview ||
        HasTodayAdjustmentMessage || CanUndoTodayAdjustment;
    public bool HasTodayAdjustmentPreview => _todayPreview is not null;
    /// <summary>The previewed change's name.</summary>
    public string TodayAdjustmentTitle => _todayAdjustmentTitle;
    /// <summary>The exact before and after of the previewed change.</summary>
    public string TodayAdjustmentChangeText => _todayAdjustmentChangeText;
    /// <summary>Why an action is unavailable, or what changed after a commit or undo.</summary>
    public string TodayAdjustmentMessage => _todayAdjustmentMessage;
    public bool HasTodayAdjustmentMessage => !string.IsNullOrWhiteSpace(_todayAdjustmentMessage);
    /// <summary>Only a server-reviewed ready proposal with its exact inputs can be applied for today.</summary>
    public bool CanUseTodayAdjustment => !_todayAdjustmentInFlight && !_sessionCreated && _todayPreview is
    {
        Outcome: RollingPlanResolutionOutcome.Ready, IsReadOnly: true, SessionStarted: false
    } && _todayPreviewApply is not null && _todayPreviewPlanVersion == RollingPlanVersion &&
        _todayPreview.OccurrenceId == TodayOccurrenceId;
    /// <summary>True while the server holds an active edit for today, named by its exact id and version.</summary>
    public bool CanUndoTodayAdjustment => _todayActiveAdjustmentId is { } id && id != Guid.Empty &&
        _todayActiveAdjustmentVersion is > 0 && !_sessionCreated;
    /// <summary>The effective prescription stamp last read from the server for this day's occurrence.</summary>
    public string? TodayInspectedStamp => _todayInspectedStamp;

    private Guid? TodayOccurrenceId
    {
        get
        {
            var today = DateOnly.FromDateTime(DateTime.Today);
            return RollingOccurrences.FirstOrDefault(item => item.LocalDate == today && !item.IsRest &&
                !item.IsStarted && item.OccurrenceId is not null)?.OccurrenceId;
        }
    }

    private Guid? OccurrenceForDay(int workoutDayId)
    {
        var matches = RollingOccurrences.Where(item => item.OccurrenceId is Guid id &&
            MuscleCuties.Core.Domain.Workout.WorkoutSessionActionRule.ToLegacyIdentifier(id) == workoutDayId)
            .Take(2).ToArray();
        return matches is [{ IsRest: false } one] && one.OccurrenceId is { } occurrence ? occurrence : null;
    }

    private Guid? CurrentOccurrenceId => OccurrenceForDay(_workoutDayId) ?? TodayOccurrenceId;

    /// <summary>Previews today's session at a shorter duration. Reads only.</summary>
    [RelayCommand]
    private Task PreviewShorterTodayAsync() => PreviewTodayAsync(RollingAdjustmentKind.Shorter, null, null);

    /// <summary>Previews the reviewed easier variation of today's session. Reads only.</summary>
    [RelayCommand]
    private Task PreviewEasierTodayAsync() => PreviewTodayAsync(RollingAdjustmentKind.EasierVariation, null, null);

    /// <summary>Opens reviewed alternatives for one row of today's plan; choosing one only previews it.</summary>
    [RelayCommand]
    private Task OpenIntroSwapAsync(ActivityMovementRow? row)
    {
        if (row is not { CanSwap: true } || IsBusy || !CanAdjustToday || SelectedActivity is null)
            return Task.CompletedTask;
        var exercise = SelectedActivity.Exercises.FirstOrDefault(item =>
            item.WorkoutDayExerciseId == row.WorkoutDayExerciseId);
        if (exercise is not { UsesStrengthMetrics: true, IsLogged: false }) return Task.CompletedTask;
        _introSwapTarget = exercise;
        SwapEmptyTextKey = "Workout_Swap_NoAlternativesAvailable";
        return LoadSwapCandidatesAsync(exercise);
    }

    /// <summary>Keeps today's prescription: discards the preview without any write.</summary>
    [RelayCommand]
    private void KeepTodayPlan()
    {
        if (_todayAdjustmentInFlight) return;
        ClearTodayPreview();
        SetTodayAdjustmentMessage(string.Empty);
    }

    /// <summary>Commits the reviewed occurrence change once, for today only, through the occurrence adjustment route.</summary>
    [RelayCommand]
    private async Task UseTodayAdjustmentAsync()
    {
        if (!CanUseTodayAdjustment || IsBusy || _todayPreview is null || _todayPreviewApply is not { } apply) return;
        if (_todayPreviewLoadVersion != _loadVersion || _todayPreviewPlanVersion != RollingPlanVersion ||
            _todayPreview.OccurrenceId != TodayOccurrenceId || _sessionCreated ||
            _rollingPlanVersion is not { } planVersion)
        {
            ClearTodayPreview();
            SetTodayAdjustmentMessage(UiTextCatalog.Get("Workout_Adjust_Stale"));
            return;
        }
        var summary = _todayAdjustmentChangeText;
        var rowId = _todayPreviewTargetRowId;
        var intent = "apply:" + apply.DayId.ToString("N") + ":" + apply.AdjustmentKind + ":" +
            apply.TargetDurationSeconds + ":" + apply.PlanningSessionIndex + ":" + apply.SlotId + ":" +
            apply.SwapExerciseId;
        var version = _loadVersion;
        SetTodayAdjustmentInFlight(true);
        IsBusy = true;
        try
        {
            if (!await EnsureRollingAccountCurrentAsync())
            {
                ClearTodayPreview();
                SetTodayAdjustmentMessage(UiTextCatalog.Get("Workout_Session_AccountChanged"));
                return;
            }
            var accountId = await ResolveRollingAccountAsync(CancellationToken.None);
            if (accountId == Guid.Empty)
            {
                ClearTodayPreview();
                SetTodayAdjustmentMessage(UiTextCatalog.Get("Workout_Session_AccountChanged"));
                return;
            }
            var key = PendingTodayAdjustmentKey(intent);
            var request = RollingPlanUiCopy.Request(key, DateOnly.FromDateTime(DateTime.Today),
                TimeZoneInfo.Local.Id, planVersion, evidenceFingerprint: _rollingEvidenceFingerprint) with
            {
                OccurrenceAdjustment = new OccurrenceAdjustmentCommandDto(Apply: apply)
            };
            RollingPlanResolutionResponse response;
            try
            {
                response = await _rollingGateway!.AdjustOccurrenceAsync(accountId, request).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is HttpRequestException or TimeoutException or TaskCanceledException)
            {
                Trace.WriteLine($"[WorkoutSession] Use today adjustment interrupted ({ex.GetType().Name}).");
                if (version == _loadVersion)
                    SetTodayAdjustmentMessage(UiTextCatalog.Get("Workout_Adjust_SaveFailed"));
                return;
            }
            if (version != _loadVersion) return;
            await ApplyTodayAdjustmentOutcomeAsync(response, intent, isUndo: false, summary, rowId, version);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Trace.WriteLine($"[WorkoutSession] Use today adjustment failed ({ex.GetType().Name}).");
            if (version == _loadVersion)
            {
                ClearTodayPreview();
                SetTodayAdjustmentMessage(UiTextCatalog.Get("Workout_Adjust_SaveFailed"));
            }
        }
        finally
        {
            if (version == _loadVersion) IsBusy = false;
            SetTodayAdjustmentInFlight(false);
        }
    }

    /// <summary>Restores today's plan by undoing the exact active edit the server reports; nothing else changes.</summary>
    [RelayCommand]
    private async Task UndoTodayAdjustmentAsync()
    {
        if (_todayActiveAdjustmentId is not { } adjustmentId || _todayActiveAdjustmentVersion is not > 0 ||
            _todayAdjustmentInFlight || IsBusy || _sessionCreated) return;
        if (TodayOccurrenceId is not { } occurrenceId || _rollingPlanId is not { } planId ||
            _rollingRevisionId is not { } revisionId || _rollingPlanVersion is not { } planVersion)
        {
            SetTodayAdjustmentMessage(UiTextCatalog.Get("Workout_Adjust_Stale"));
            return;
        }
        var expectedVersion = _todayActiveAdjustmentVersion.Value;
        var rowId = _todayLastAdjustedRowId;
        var intent = "undo:" + occurrenceId.ToString("N") + ":" + adjustmentId.ToString("N") + ":" + expectedVersion;
        var version = _loadVersion;
        SetTodayAdjustmentInFlight(true);
        IsBusy = true;
        try
        {
            if (!await EnsureRollingAccountCurrentAsync())
            {
                SetTodayAdjustmentMessage(UiTextCatalog.Get("Workout_Session_AccountChanged"));
                return;
            }
            var accountId = await ResolveRollingAccountAsync(CancellationToken.None);
            if (accountId == Guid.Empty)
            {
                SetTodayAdjustmentMessage(UiTextCatalog.Get("Workout_Session_AccountChanged"));
                return;
            }
            var key = PendingTodayAdjustmentKey(intent);
            var request = RollingPlanUiCopy.Request(key, DateOnly.FromDateTime(DateTime.Today),
                TimeZoneInfo.Local.Id, planVersion, evidenceFingerprint: _rollingEvidenceFingerprint) with
            {
                OccurrenceAdjustment = new OccurrenceAdjustmentCommandDto(Undo:
                    new OccurrenceAdjustmentUndoDto(occurrenceId, planId, revisionId, adjustmentId, expectedVersion))
            };
            RollingPlanResolutionResponse response;
            try
            {
                response = await _rollingGateway!.AdjustOccurrenceAsync(accountId, request).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is HttpRequestException or TimeoutException or TaskCanceledException)
            {
                Trace.WriteLine($"[WorkoutSession] Undo today adjustment interrupted ({ex.GetType().Name}).");
                if (version == _loadVersion) SetTodayAdjustmentMessage(UiTextCatalog.Get("Workout_Adjust_SaveFailed"));
                return;
            }
            if (version != _loadVersion) return;
            await ApplyTodayAdjustmentOutcomeAsync(response, intent, isUndo: true, string.Empty, rowId, version);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Trace.WriteLine($"[WorkoutSession] Undo today adjustment failed ({ex.GetType().Name}).");
            if (version == _loadVersion) SetTodayAdjustmentMessage(UiTextCatalog.Get("Workout_Adjust_SaveFailed"));
        }
        finally
        {
            if (version == _loadVersion) IsBusy = false;
            SetTodayAdjustmentInFlight(false);
        }
    }

    private async Task<OccurrencePrescriptionReadResponse?> ReadTodayPrescriptionAsync(Guid accountId,
        Guid occurrenceId, Guid planId, Guid revisionId, string? kind = null,
        int? targetDurationSeconds = null, int? planningSessionIndex = null, string? slotId = null,
        int? swapExerciseId = null)
    {
        if (_rollingGateway is null) return null;
        try
        {
            return await _rollingGateway.ReadOccurrencePrescriptionAsync(accountId,
                new OccurrencePrescriptionReadRequest(occurrenceId, planId, revisionId, kind,
                    targetDurationSeconds, planningSessionIndex, slotId, swapExerciseId),
                CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException or TimeoutException or TaskCanceledException)
        {
            Trace.WriteLine($"[WorkoutSession] Occurrence prescription unavailable ({ex.GetType().Name}).");
            return null;
        }
    }

    private async Task RefreshDayPrescriptionAsync(int version)
    {
        if (_rollingGateway is null) return;
        if (CurrentOccurrenceId is not { } occurrence || _rollingPlanId is not { } planId ||
            _rollingRevisionId is not { } revisionId)
        {
            ClearOccurrenceReadState();
            return;
        }
        var accountId = await ResolveRollingAccountAsync(CancellationToken.None);
        if (accountId == Guid.Empty) return;
        var read = await ReadTodayPrescriptionAsync(accountId, occurrence, planId, revisionId);
        if (version != _loadVersion || read is null) return;
        ApplyOccurrenceReadState(read, occurrence);
    }

    private void ApplyOccurrenceReadState(OccurrencePrescriptionReadResponse read, Guid occurrenceId)
    {
        if (occurrenceId != CurrentOccurrenceId) return;
        var projection = read.Projection;
        var available = read.Outcome == RollingPlanResolutionOutcome.Ready &&
            projection.Status == OccurrenceProjectionStatus.Available;
        _todayInspectedStamp = available ? projection.EffectiveStamp : null;
        var active = available && projection.ActiveAdjustmentId is { } id && id != Guid.Empty &&
            read.ActiveAdjustmentVersion is > 0 ? id : (Guid?)null;
        _todayActiveAdjustmentId = active;
        _todayActiveAdjustmentVersion = active is null ? null : read.ActiveAdjustmentVersion;
        NotifyTodayAdjustment();
    }

    private void ClearOccurrenceReadState()
    {
        _todayInspectedStamp = null;
        _todayActiveAdjustmentId = null;
        _todayActiveAdjustmentVersion = null;
        NotifyTodayAdjustment();
    }

    private static string PreviewFailureKey(OccurrencePrescriptionReadResponse? read)
    {
        if (read is null) return "Workout_Adjust_Offline";
        var code = read.Proposal?.ReasonCode ?? read.Projection.ReasonCode;
        if (code == RollingPlanReason.OccurrenceAdjustmentWritesDisabled) return "Workout_Adjust_WritesOff";
        if (code is RollingPlanReason.StaleSafetyVersion or RollingPlanReason.StaleEvidenceVersion or
            RollingPlanReason.StaleCatalogVersion or RollingPlanReason.OccurrenceStale)
            return "Workout_Adjust_Stale";
        if (code == RollingPlanReason.SafetyReviewRequired ||
            read.Projection.Status == OccurrenceProjectionStatus.Unsafe)
            return "Workout_Adjust_OnHold";
        return "Workout_Adjust_NotAvailable";
    }

    private static string ApplyFailureKey(RollingPlanResolutionResponse response)
    {
        if (response.ReasonCodes.Contains(RollingPlanReason.OccurrenceAdjustmentWritesDisabled) ||
            string.Equals(response.DiagnosticCode, RollingPlanDiagnosticCode.OccurrenceAdjustmentWritesDisabled,
                StringComparison.Ordinal))
            return "Workout_Adjust_WritesOff";
        if (response.RequiresSafetyReview ||
            string.Equals(response.NextAction, "ReviewSafety", StringComparison.Ordinal) ||
            response.ReasonCodes.Contains(RollingPlanReason.SafetyReviewRequired))
            return "Workout_Adjust_OnHold";
        if (response.Outcome == RollingPlanResolutionOutcome.ServiceUnavailable || response.Retryable)
            return "Workout_Adjust_SaveFailed";
        return "Workout_Adjust_CheckFailed";
    }

    private static bool IsTodayAdjustmentConflict(RollingPlanResolutionResponse response) =>
        response.DiagnosticCode is RollingPlanDiagnosticCode.StalePlanVersion or
            RollingPlanDiagnosticCode.StaleCatalogVersion or RollingPlanDiagnosticCode.StaleEvidenceVersion or
            RollingPlanDiagnosticCode.StaleTimeZone ||
        response.ReasonCodes.Any(code => code is RollingPlanReason.StaleSafetyVersion or
            RollingPlanReason.StaleEvidenceVersion or RollingPlanReason.StaleCatalogVersion or
            RollingPlanReason.OccurrenceStale);

    private string PendingTodayAdjustmentKey(string intent)
    {
        if (!_todayAdjustmentKeys.TryGetValue(intent, out var key))
        {
            key = Guid.NewGuid().ToString("N");
            _todayAdjustmentKeys[intent] = key;
        }
        return key;
    }

    private async Task ApplyTodayAdjustmentOutcomeAsync(RollingPlanResolutionResponse response, string intent,
        bool isUndo, string summary, int rowId, int version)
    {
        if (version != _loadVersion) return;
        var receipt = response.OccurrenceAdjustment;
        var applied = receipt is not null && string.Equals(receipt.Outcome,
            isUndo ? "Undone" : "Applied", StringComparison.Ordinal);
        if (!applied)
        {
            if (IsTodayAdjustmentConflict(response))
            {
                _todayAdjustmentKeys.Remove(intent);
                ClearTodayPreview();
                if (response.PlanId is not null)
                {
                    _rollingPlanId = response.PlanId;
                    _rollingRevisionId = response.RevisionId;
                    _rollingPlanVersion = response.PlanVersion;
                    OnPropertyChanged(nameof(RollingPlanId));
                    OnPropertyChanged(nameof(RollingRevisionId));
                    OnPropertyChanged(nameof(RollingPlanVersion));
                }
                try
                {
                    await ResolveRollingPlanAsync().ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    Trace.WriteLine($"[WorkoutSession] Plan refresh after conflict failed ({ex.GetType().Name}).");
                }
                if (version != _loadVersion) return;
                await RefreshDayPrescriptionAsync(version);
                if (version == _loadVersion) SetTodayAdjustmentMessage(UiTextCatalog.Get("Workout_Adjust_Stale"));
                return;
            }
            var key = ApplyFailureKey(response);
            if (key != "Workout_Adjust_SaveFailed") _todayAdjustmentKeys.Remove(intent);
            if (key == "Workout_Adjust_WritesOff") ClearTodayPreview();
            SetTodayAdjustmentMessage(UiTextCatalog.Get(key));
            return;
        }
        _todayAdjustmentKeys.Remove(intent);
        ApplyRollingResponse(response);
        if (version != _loadVersion) return;
        _todayInspectedStamp = receipt!.EffectiveStamp;
        if (isUndo || !receipt.CanUndo)
        {
            _todayActiveAdjustmentId = null;
            _todayActiveAdjustmentVersion = null;
            if (isUndo) _todayLastAdjustedRowId = 0;
        }
        else
        {
            _todayActiveAdjustmentId = receipt.AdjustmentId;
            _todayActiveAdjustmentVersion = receipt.AdjustmentVersion;
            _todayLastAdjustedRowId = rowId;
        }
        ClearTodayPreview();
        SetTodayAdjustmentMessage(isUndo
            ? UiTextCatalog.Get("Workout_Adjust_Undone")
            : UiTextCatalog.Format("Workout_Adjust_WhatChangedFormat", summary));
        NotifyTodayAdjustment();
        if (rowId > 0) await ReloadPlannedRowAsync(rowId, version);
        await RefreshDayPrescriptionAsync(version);
        await NotifyPlanAdjustedAsync();
    }

    private async Task PreviewTodayAsync(string kind, ExerciseSwapOption? candidate, WorkoutExerciseItem? target)
    {
        if (_rollingGateway is null || _todayAdjustmentInFlight || IsBusy) return;
        if (!CanAdjustToday || TodayOccurrenceId is not { } occurrenceId)
        {
            SetTodayAdjustmentMessage(UiTextCatalog.Get(IsActivityUnsafe
                ? "Workout_Adjust_OnHold"
                : "Workout_Adjust_NotAvailable"));
            return;
        }
        if (_rollingPlanId is not { } planId || _rollingRevisionId is not { } revisionId)
        {
            SetTodayAdjustmentMessage(UiTextCatalog.Get("Workout_Adjust_Stale"));
            return;
        }
        var version = _loadVersion;
        var planVersion = RollingPlanVersion;
        ClearTodayPreview();
        SetTodayAdjustmentMessage(string.Empty);
        SetTodayAdjustmentInFlight(true);
        try
        {
            var accountId = await ResolveRollingAccountAsync(CancellationToken.None);
            if (accountId == Guid.Empty || !await EnsureRollingAccountCurrentAsync())
            {
                SetTodayAdjustmentMessage(UiTextCatalog.Get("Workout_Session_AccountChanged"));
                return;
            }
            var baseline = await ReadTodayPrescriptionAsync(accountId, occurrenceId, planId, revisionId);
            if (version != _loadVersion || planVersion != RollingPlanVersion) return;
            if (baseline is null)
            {
                SetTodayAdjustmentMessage(UiTextCatalog.Get("Workout_Adjust_Offline"));
                return;
            }
            if (baseline.Outcome != RollingPlanResolutionOutcome.Ready ||
                baseline.Projection.Status != OccurrenceProjectionStatus.Available)
            {
                SetTodayAdjustmentMessage(UiTextCatalog.Get(PreviewFailureKey(baseline)));
                return;
            }
            ApplyOccurrenceReadState(baseline, occurrenceId);
            if (kind == RollingAdjustmentKind.SafeSwap && (candidate is null || target is null))
            {
                SetTodayAdjustmentMessage(UiTextCatalog.Get("Workout_Adjust_NotAvailable"));
                return;
            }
            int? targetDurationSeconds = null;
            int? planningSessionIndex = null;
            string? slotId = null;
            int? swapExerciseId = null;
            if (kind == RollingAdjustmentKind.Shorter)
            {
                var capped = baseline.Projection.EffectiveSeconds?.Capped ?? 0m;
                if (capped <= 0m)
                {
                    SetTodayAdjustmentMessage(UiTextCatalog.Get("Workout_Adjust_NotAvailable"));
                    return;
                }
                targetDurationSeconds = Math.Max(300, (int)Math.Floor(capped * 2m / 3m));
            }
            else if (kind == RollingAdjustmentKind.SafeSwap)
            {
                var targetExerciseId = target!.ExerciseId;
                var matches = baseline.Projection.Effective
                    .Where(slot => slot.ExerciseId == targetExerciseId).Take(2).ToArray();
                if (matches is not [var slot])
                {
                    SetTodayAdjustmentMessage(UiTextCatalog.Get("Workout_Adjust_NotAvailable"));
                    return;
                }
                planningSessionIndex = slot.PlanningSessionIndex;
                slotId = slot.SlotId;
                swapExerciseId = candidate!.ExerciseId;
            }
            var read = await ReadTodayPrescriptionAsync(accountId, occurrenceId, planId, revisionId, kind,
                targetDurationSeconds, planningSessionIndex, slotId, swapExerciseId);
            if (version != _loadVersion || planVersion != RollingPlanVersion) return;
            if (read is null)
            {
                SetTodayAdjustmentMessage(UiTextCatalog.Get("Workout_Adjust_Offline"));
                return;
            }
            ApplyTodayPreview(read, kind, candidate, target, version, planVersion, occurrenceId, planId,
                revisionId, targetDurationSeconds, planningSessionIndex, slotId, swapExerciseId);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Trace.WriteLine($"[WorkoutSession] Today preview unavailable ({ex.GetType().Name}).");
            if (version == _loadVersion) SetTodayAdjustmentMessage(UiTextCatalog.Get("Workout_Adjust_Offline"));
        }
        finally
        {
            SetTodayAdjustmentInFlight(false);
        }
    }

    private void ApplyTodayPreview(OccurrencePrescriptionReadResponse read, string kind,
        ExerciseSwapOption? candidate, WorkoutExerciseItem? target, int version, int? planVersion,
        Guid occurrenceId, Guid planId, Guid revisionId, int? targetDurationSeconds, int? planningSessionIndex,
        string? slotId, int? swapExerciseId)
    {
        var proposal = read.Proposal;
        var ready = read.Outcome == RollingPlanResolutionOutcome.Ready &&
            read.Projection.Status == OccurrenceProjectionStatus.Available &&
            proposal is { Status: OccurrenceProjectionStatus.Available } &&
            string.Equals(proposal.Intent.ToString(), kind, StringComparison.Ordinal);
        if (!ready || proposal is null)
        {
            SetTodayAdjustmentMessage(UiTextCatalog.Get(PreviewFailureKey(read)));
            return;
        }
        var beforeMinutes = proposal.BeforeSeconds is { } before
            ? (int)Math.Ceiling(before.Capped / 60m)
            : 0;
        var afterMinutes = proposal.AfterSeconds is { } after
            ? (int)Math.Ceiling(after.Capped / 60m)
            : 0;
        var changes = kind switch
        {
            RollingAdjustmentKind.Shorter => Array.Empty<RollingExerciseChange>(),
            RollingAdjustmentKind.EasierVariation => proposal.Before.Zip(proposal.After,
                    (beforeSlot, afterSlot) => (beforeSlot, afterSlot))
                .Where(pair => pair.beforeSlot.WorkingSets != pair.afterSlot.WorkingSets ||
                    pair.beforeSlot.ExerciseId != pair.afterSlot.ExerciseId)
                .Select(pair => new RollingExerciseChange(pair.beforeSlot.SlotId, pair.beforeSlot.WorkingSets,
                    pair.afterSlot.WorkingSets, pair.beforeSlot.ExerciseId.ToString(CultureInfo.InvariantCulture),
                    pair.afterSlot.ExerciseId.ToString(CultureInfo.InvariantCulture)))
                .ToArray(),
            _ => new[]
            {
                new RollingExerciseChange(slotId ?? string.Empty, null, null,
                    target?.ExerciseId.ToString(CultureInfo.InvariantCulture),
                    candidate?.ExerciseId.ToString(CultureInfo.InvariantCulture))
            }
        };
        _todayPreview = new RollingAdjustmentPreview(RollingPlanResolutionOutcome.Ready, kind, occurrenceId,
            proposal.BeforeSeconds is null ? null : beforeMinutes,
            proposal.AfterSeconds is null ? null : afterMinutes, changes,
            proposal.ReasonCode, read.Projection.ActiveAdjustmentId, false, true, false);
        _todayPreviewApply = new OccurrenceAdjustmentApplyDto(occurrenceId, planId, revisionId, kind,
            targetDurationSeconds, planningSessionIndex, slotId, swapExerciseId);
        _todayPreviewLoadVersion = version;
        _todayPreviewPlanVersion = planVersion;
        _todayPreviewTargetRowId = target?.WorkoutDayExerciseId ?? 0;
        _todayPreviewOriginalExerciseId = target?.ExerciseId ?? 0;
        _todayPreviewSwapExerciseId = kind == RollingAdjustmentKind.SafeSwap ? candidate?.ExerciseId ?? 0 : 0;
        var change = changes.FirstOrDefault();
        (_todayAdjustmentTitle, _todayAdjustmentChangeText) = kind switch
        {
            RollingAdjustmentKind.Shorter => (UiTextCatalog.Get("Workout_Adjust_Shorter"),
                UiTextCatalog.Format("Workout_Adjust_DurationFormat", beforeMinutes, afterMinutes)),
            RollingAdjustmentKind.EasierVariation => (UiTextCatalog.Get("Workout_Adjust_Easier"),
                UiTextCatalog.Format("Workout_Adjust_SetsFormat", change?.BeforeSets ?? 0, change?.AfterSets ?? 0)),
            _ => (UiTextCatalog.Get("Workout_Swap_Title"),
                UiTextCatalog.Format("Workout_Adjust_SwapFormat",
                    UiTextCatalog.TranslateRuntimeText(target?.Name ?? string.Empty),
                    UiTextCatalog.TranslateRuntimeText(candidate?.Name ?? string.Empty)))
        };
        SetTodayAdjustmentMessage(CanUseTodayAdjustment
            ? string.Empty
            : UiTextCatalog.Get("Workout_Adjust_SaveUnavailable"));
        NotifyTodayAdjustment();
    }

    private async Task ReloadPlannedRowAsync(int rowId, int version)
    {
        var detail = await _session.GetDetailAsync(_workoutDayId);
        if (version != _loadVersion || SelectedActivity is null) return;
        var replacement = GetActivities(detail).SelectMany(activity => activity.Exercises)
            .FirstOrDefault(exercise => exercise.WorkoutDayExerciseId == rowId);
        var index = SelectedActivity.Exercises.ToList().FindIndex(exercise => exercise.WorkoutDayExerciseId == rowId);
        if (replacement is null || index < 0) return;
        SelectedActivity.Exercises[index] = replacement;
        RefreshActivityCards();
        RefreshActivityIntro();
    }

    private async Task NotifyPlanAdjustedAsync()
    {
        if (_planAdjustedAsync is null) return;
        try
        {
            await _planAdjustedAsync();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Trace.WriteLine($"[WorkoutSession] Plan reconciliation failed ({ex.GetType().Name}).");
        }
    }

    private void ClearTodayPreview()
    {
        _todayPreview = null;
        _todayPreviewApply = null;
        _todayPreviewPlanVersion = null;
        _todayPreviewTargetRowId = 0;
        _todayPreviewSwapExerciseId = 0;
        _todayPreviewOriginalExerciseId = 0;
        _todayAdjustmentTitle = string.Empty;
        _todayAdjustmentChangeText = string.Empty;
        NotifyTodayAdjustment();
    }

    private void SetTodayAdjustmentMessage(string message)
    {
        _todayAdjustmentMessage = message;
        NotifyTodayAdjustment();
    }

    private void SetTodayAdjustmentInFlight(bool value)
    {
        _todayAdjustmentInFlight = value;
        OnPropertyChanged(nameof(CanUseTodayAdjustment));
    }

    private void NotifyTodayAdjustment()
    {
        OnPropertyChanged(nameof(CanAdjustToday));
        OnPropertyChanged(nameof(ShowTodayAdjustments));
        OnPropertyChanged(nameof(HasTodayAdjustmentPreview));
        OnPropertyChanged(nameof(TodayAdjustmentTitle));
        OnPropertyChanged(nameof(TodayAdjustmentChangeText));
        OnPropertyChanged(nameof(TodayAdjustmentMessage));
        OnPropertyChanged(nameof(HasTodayAdjustmentMessage));
        OnPropertyChanged(nameof(CanUseTodayAdjustment));
        OnPropertyChanged(nameof(CanUndoTodayAdjustment));
        OnPropertyChanged(nameof(TodayInspectedStamp));
    }

    /// <summary>Shows a failure's message and its reference code, which is what support needs to trace it.</summary>
    private void ApplyFailure(ApiFailureNotice notice)
    {
        ErrorText = notice.MessageKey;
        ErrorReference = notice.ReferenceText;
    }

    private static string FormatDoseAdjustmentNote(WorkoutSessionDetailDto detail)
    {
        var key = detail.DoseAdjustmentReason switch
        {
            WorkoutDoseAdjustmentReason.DailyReadiness => "Workout_Session_AdjustmentDaily",
            WorkoutDoseAdjustmentReason.ProvisionalPhaseFeeling => "Workout_Session_AdjustmentPhase",
            WorkoutDoseAdjustmentReason.RepeatedPhasePattern => "Workout_Session_AdjustmentPattern",
            WorkoutDoseAdjustmentReason.SafetyReview => "Workout_Session_AdjustmentSafety",
            WorkoutDoseAdjustmentReason.ReturnAfterAbsence => "Workout_Session_AdjustmentReturn",
            WorkoutDoseAdjustmentReason.RecoveryReduction => "Workout_Session_AdjustmentRecovery",
            _ => null
        };
        if (key is null) return string.Empty;
        var text = UiTextCatalog.Get(key);
        if (detail.DoseAdjustmentBeforeWorkingSets is { } before &&
            detail.DoseAdjustmentAfterWorkingSets is { } after && before != after)
            text += " " + UiTextCatalog.Format("Workout_Session_AdjustmentSetsFormat", before, after);
        return text;
    }

    /// <summary>The prescription as labelled lines, skipping every value the plan did not set.</summary>
    private static string FormatPrescription(ActivitySessionPrescriptionOutputV020? prescription)
    {
        if (prescription is null) return string.Empty;
        var lines = new List<string>();
        void AddValue(string key, decimal? value)
        {
            if (value is not null)
                lines.Add(UiTextCatalog.Format(key, value));
        }
        AddValue("Workout_Session_PrescriptionWarmup", prescription.WarmupMinutes);
        AddValue("Workout_Session_PrescriptionMain", prescription.MainMinutes);
        AddValue("Workout_Session_PrescriptionCooldown", prescription.CooldownMinutes);
        var intensityKey = prescription.Intensity switch
        {
            "Easy" => "Workout_Session_PrescriptionEasy",
            "Moderate" => "Workout_Session_PrescriptionModerate",
            "Vigorous" => "Workout_Session_PrescriptionVigorous",
            _ => null
        };
        if (intensityKey is not null) lines.Add(UiTextCatalog.Get(intensityKey));
        if (prescription.IntervalWorkCount is not null && prescription.IntervalWorkSeconds is not null)
            lines.Add(UiTextCatalog.Format("Workout_Session_PrescriptionWorkIntervals",
                prescription.IntervalWorkCount, prescription.IntervalWorkSeconds));
        if (prescription.IntervalRecoveryCount is not null && prescription.IntervalRecoverySeconds is not null)
            lines.Add(UiTextCatalog.Format("Workout_Session_PrescriptionRecoveryIntervals",
                prescription.IntervalRecoveryCount, prescription.IntervalRecoverySeconds));
        return string.Join(Environment.NewLine, lines);
    }

    /// <summary>Starts the chosen activity.</summary>
    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task StartActivityAsync() => RunTapAsync(StartActivityCoreAsync, "Workout_Session_ButtonOpening");

    private async Task StartActivityCoreAsync()
    {
        if (_pendingCompletionAtUtc is not null)
        {
            ErrorText = "Workout_Session_ConnectionRetry";
            return;
        }
        if (IsBusy || IsActivityUnsafe || !IsActivityIntro || SelectedActivity is null || _isRestDay) return;
        if (_filling is { IsCompleted: false } || _unconfirmed is not null)
        {
            var inspected = _detail;
            if (!await SessionOpenedAsync()) return;
            if (_filling is { } late) await late;
            if (IsBusy || IsActivityUnsafe || !IsActivityIntro || SelectedActivity is null || _isRestDay) return;
            if (!_sessionCreated && inspected is not null && _detail is not null && !SameRows(inspected, _detail))
            {
                // She agreed to another workout than the one now on screen: show it, start nothing.
                ErrorText = "Workout_Session_StartPrescriptionChanged";
                return;
            }
        }
        _appSuspended = false;
        var timingGeneration = Volatile.Read(ref _timingGeneration);
        IsBusy = true;
        try
        {
            if (!_sessionCreated && _unacknowledgedStart is { } unacknowledged &&
                unacknowledged.WorkoutDayId == _workoutDayId)
            {
                // The last start may have been applied without its answer arriving: read before replaying it.
                var existing = await _session.GetPlannedSessionAsync(_workoutDayId);
                if (existing is { IsCompleted: false, IsCanceled: false })
                {
                    _plannedSessionStartedAtUtc = existing.StartedAtUtc;
                    AdoptStartedSession(existing);
                }
                else
                {
                    _plannedSessionId = unacknowledged.SessionId;
                    _plannedSessionStartedAtUtc = unacknowledged.StartedAtUtc;
                }
            }
            _plannedSessionId ??= Guid.NewGuid();
            if (_plannedSessionStartedAtUtc == default)
                _plannedSessionStartedAtUtc = DateTime.UtcNow;
            if (!_sessionCreated)
            {
                _unacknowledgedStart = (_workoutDayId, _plannedSessionId.Value, _plannedSessionStartedAtUtc);
                MuscleCuties.UseCases.Features.Workout.ActiveSession.ActiveWorkoutSessionSnapshot started;
                if (_startReadyAsync is not null && OccurrenceForDay(_workoutDayId) is { } occurrence &&
                    _rollingPlanId is { } planId && _rollingRevisionId is { } revisionId &&
                    _rollingPlanVersion is { } planVersion)
                {
                    // The explicit Start names the exact plan and the inspected effective stamp, so the
                    // server refuses with a typed code when the prescription changed or the edit is gone.
                    var binding = new ReadySessionBinding(planId, revisionId, planVersion, occurrence,
                        _todayInspectedStamp);
                    var command = new StartWorkoutSessionCommand(_plannedSessionId.Value.ToString("N"),
                        _plannedSessionId.Value, "Workout", _plannedSessionStartedAtUtc,
                        PlannedWorkoutDayId: _workoutDayId, ReadyBinding: binding);
                    started = await _startReadyAsync(command);
                }
                else
                {
                    started = await _session.StartPlannedSessionAsync(_workoutDayId, _plannedSessionId.Value,
                        _plannedSessionStartedAtUtc);
                }
                AdoptStartedSession(started);
                await NotifyPlanAdjustedAsync();
                await KeepDraftsAsync();
            }
            if (timingGeneration != Volatile.Read(ref _timingGeneration) ||
                !await ResumeTimingAsync(_plannedSessionId.Value, timingGeneration)) return;
            ErrorText = string.Empty;
        }
        catch (Exception) when (timingGeneration != Volatile.Read(ref _timingGeneration))
        {
            return;
        }
        catch (WorkoutActivityNoLongerSafeException)
        {
            if (!_sessionCreated) _unacknowledgedStart = null;
            IsActivityUnsafe = true;
            ErrorText = _sessionCreated ? "Workout_Session_ActivityNoLongerSafe" : "Workout_Session_ActivityRestsWithInjury";
            return;
        }
        catch (WorkoutHiitHistoryConfirmationRequiredException)
        {
            await ConfirmHiitHistoryAsync();
            return;
        }
        catch (WorkoutTimingIntervalExpiredException)
        {
            ErrorText = "Workout_Session_TimingExpired";
            return;
        }
        catch (WorkoutSessionStartBlockedException exception)
        {
            // The server answered with a refusal, so nothing is left to reconcile.
            _unacknowledgedStart = null;
            if (!_sessionCreated) _plannedSessionId = null;
            ErrorText = StartRefusalTextKey(exception.Code);
            return;
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException)
        {
            ApplyFailure(ApiFailurePresenter.FromException(exception, "Workout_Session_ConnectionRetry"));
            return;
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"[WorkoutSession] Start activity failed ({ex.GetType().Name}).");
            ErrorText = "Workout_Session_StartFailed";
            return;
        }
        finally { IsBusy = false; }
        if (timingGeneration != Volatile.Read(ref _timingGeneration)) return;
        if (!_activityTimers.TryGetValue(SelectedActivity, out var timer))
            _activityTimers[SelectedActivity] = timer = new Stopwatch();
        timer.Start();
        if (SelectedActivity.IsTimedActivity)
        {
            // Every non-strength timed activity shares this one running surface: the same phase,
            // clock, pause/resume and summary lifecycle, driven only by that activity's prescription.
            IsTimedActivityRunning = true;
            IsTimedActivityPaused = false;
            CurrentScreen = SessionScreen.TimedActivity;
            StartTimedActivityDisplay();
            return;
        }
        IsSessionPaused = false;
        CurrentScreen = SessionScreen.ExerciseFlow;
        var firstUnlogged = SelectedActivity.Exercises
            .Select((item, index) => (item, index))
            .FirstOrDefault(pair => !pair.item.IsLogged && !_skippedIds.Contains(pair.item.WorkoutDayExerciseId));
        var opening = firstUnlogged.item is not null ? firstUnlogged.index : StepFrom(-1, 1);
        if (opening < 0) ShowSummary();
        else SetCurrentExercise(opening);
    }

    /// <summary>A workout started or found by the page itself keeps typed values and its finish on the phone, exactly
    /// like one opened from Today.</summary>
    private async Task KeepDraftsAsync()
    {
        if (_readyRoute is not null || _protectedRecovery is null || _rollingAccountIdProvider is null ||
            _plannedSessionId is not { } sessionId || _sessionOccurrence is not Guid occurrence ||
            occurrence == Guid.Empty) return;
        var version = _loadVersion;
        if (await _rollingAccountIdProvider(default) is not Guid owner || owner == Guid.Empty ||
            version != _loadVersion || _disposed) return;
        _recoveryOwner = owner;
        _readyRoute = new ReadySessionRoute(_workoutDayId, sessionId, occurrence);
    }

    private const string StartFailedTextKey = "Workout_Session_StartFailed";

    /// <summary>Takes the session the server acknowledged as this page's session.</summary>
    private void AdoptStartedSession(MuscleCuties.UseCases.Features.Workout.ActiveSession.ActiveWorkoutSessionSnapshot started)
    {
        _sessionOccurrence = started.OccurrenceId;
        _plannedSessionId = started.SessionId;
        _sessionCreated = true;
        _unacknowledgedStart = null;
        _confirmedActiveSeconds = started.ConfirmedActiveSeconds;
        OnPropertyChanged(nameof(StartButtonText));
        OnPropertyChanged(nameof(CanAbandonPlannedSession));
    }

    /// <summary>After an acknowledged finish: marks the day completed and makes Today, Workout and history re-read the
    /// saved record, so no surface shows success the server has not confirmed.</summary>
    private async Task PublishCompletionAsync(int workoutDayId)
    {
        if (_sessionCompletedAsync is not null)
        {
            try { await _sessionCompletedAsync(workoutDayId); }
            catch (Exception ex) { Trace.WriteLine($"[WorkoutSession] Local completion update failed ({ex.GetType().Name})."); }
        }
        await NotifyPlanAdjustedAsync();
    }

    /// <summary>The text key explaining why the activity cannot start.</summary>
    private static string StartRefusalTextKey(string code) => code switch
    {
        WorkoutSessionStartBlockCode.PlannedWorkoutUnavailable => "Workout_Session_StartUnavailable",
        WorkoutSessionStartBlockCode.TimeZoneNotEstablished => "Workout_Session_StartTimeZoneMissing",
        WorkoutSessionStartBlockCode.NotScheduledToday => "Workout_Session_StartNotToday",
        WorkoutSessionStartBlockCode.ActiveSessionOrPreviewOpen => "Workout_Session_StartSessionOrPreviewOpen",
        WorkoutSessionStartBlockCode.PrescriptionChanged => "Workout_Session_StartPrescriptionChanged",
        WorkoutSessionStartBlockCode.SafetyReviewRequired => "Workout_Session_StartSafetyReview",
        WorkoutSessionStartBlockCode.ActiveWorkoutInProgress => "Workout_Session_StartActiveWorkout",
        WorkoutSessionStartBlockCode.WorkoutDayAlreadyCompleted => "Workout_Session_StartDayCompleted",
        _ => StartFailedTextKey
    };

    /// <summary>Asks whether the saved HIIT answers still hold before a plan is built from them; does nothing when either</summary>
    /// half of that conversation is unavailable.</summary>
    private async Task ConfirmHiitHistoryAsync()
    {
        try
        {
            if (_planning is null || _confirmHiitAsync is null)
            {
                ErrorText = "Workout_Session_HiitConfirmationRequired";
                return;
            }
            var saved = await _planning.ReadAnswersAsync();
            var choice = await _confirmHiitAsync(saved);
            if (choice == HiitConfirmationChoice.Update)
            {
                if (_updateHiitAsync is not null) await _updateHiitAsync();
                return;
            }
            if (choice != HiitConfirmationChoice.Confirm || saved.HiitEligibilityEvidence is null ||
                saved.HiitUnderlyingCardioActivity is null)
                return;
            var challenge = await _planning.IssueHiitCaptureChallengeAsync();
            await _planning.SaveAnswersAsync(new SaveActivityAnswersRequest(saved.Version,
                saved.ActivityEligibilityEvidence, saved.HiitEligibilityEvidence)
            {
                HiitUnderlyingCardioActivity = saved.HiitUnderlyingCardioActivity,
                HiitCaptureChallengeId = challenge.ChallengeId
            });
            ErrorText = "Workout_Session_HiitConfirmedRetry";
        }
        catch (WorkoutPreviewAlreadyOpenException)
        {
            ErrorText = "Workout_Session_HiitPreviewOpen";
        }
        catch (WorkoutPlanningInputsChangedException)
        {
            ErrorText = "Workout_Session_HiitAnswersChanged";
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"[WorkoutSession] Confirm HIIT history failed ({ex.GetType().Name}).");
            ErrorText = "Workout_Session_ConnectionRetry";
        }
    }

    /// <summary>Moves to the next exercise.</summary>
    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task NextExerciseAsync() => RunTapAsync(NextExerciseCoreAsync, "Workout_Session_ButtonSaving");

    /// <summary>One tap at a time: the button keeps its label and colour, further taps do nothing, and only a wait
    /// that lasts is named in a quiet line.</summary>
    private async Task RunTapAsync(Func<Task> action, string slowTextKey)
    {
        if (_tapRunning) return;
        _tapRunning = true;
        try
        {
            var running = action();
            if (!running.IsCompleted &&
                await Task.WhenAny(running, Task.Delay(SlowActionDelay, _clock)) != running)
                SlowActionText = UiTextCatalog.Get(slowTextKey);
            await running;
        }
        finally
        {
            _tapRunning = false;
            SlowActionText = string.Empty;
        }
    }

    private static readonly TimeSpan SlowActionDelay = TimeSpan.FromMilliseconds(1500);
    private bool _tapRunning;
    private int? _restStartedFor;
    /// <summary>Names a start or save that takes long, empty otherwise.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSlowActionText))]
    private string _slowActionText = string.Empty;
    /// <summary>True while a slow start or save is named.</summary>
    public bool HasSlowActionText => SlowActionText.Length > 0;

    /// <summary>The main button: completes the current set. Only the last set saves the exercise and moves on.</summary>
    private async Task NextExerciseCoreAsync()
    {
        if (IsRepeatedTap() || !CanChangeExercise() || CurrentExercise is not { } exercise) return;
        ErrorText = string.Empty;
        Celebration = CelebrationType.None;
        var set = OpenSet(exercise);
        if (!ValidateInputs(exercise) || (set is not null && AsksForWeight(exercise, set))) return;
        _pinnedRows.Add(exercise.WorkoutDayExerciseId);
        if (set is not null && SetAfterCurrent is not null)
        {
            CompleteSetOnPhone(exercise, set);
            return;
        }
        var promisedRest = PromisedRestSeconds;
        _completingSet = set;
        // Done from here on: a save that fails or waits never loses it.
        if (set is not null) set.IsCompleted = true;
        ShowSetsDone();
        try { await SaveExerciseAsync(exercise, promisedRest, keepRest: promisedRest > 0 || set is null); }
        finally
        {
            _completingSet = null;
            NotifyLiveSets();
        }
    }

    /// <summary>Sends the completed sets of the exercise and moves on once the server has them.</summary>
    private async Task SaveExerciseAsync(WorkoutExerciseItem exercise, int promisedRest, bool keepRest)
    {
        // While the start was being confirmed a set may have been taken back or added: then there is nothing to save yet.
        if (!await SessionOpenedAsync() || IsBusy || OpenSet(exercise) is not null || !ValidateInputs(exercise)) return;
        var version = _loadVersion;
        var workoutDayId = _workoutDayId;
        IsBusy = true;
        try
        {
            var log = BuildLogInput(exercise);
            if (version != _loadVersion) return;
            // The rest begins with the tap; the save runs behind it. A repeated save keeps the rest already running.
            if (promisedRest > 0 && !(IsRestTimerVisible && _restStartedFor == exercise.WorkoutDayExerciseId))
                _ = StartRestTimerAsync(promisedRest);
            _restStartedFor = exercise.WorkoutDayExerciseId;
            await _session.LogAsync(new LogWorkoutSessionRequest(
                workoutDayId, DateOnly.FromDateTime(DateTime.Today), [log], _plannedSessionId));
            if (version != _loadVersion) return;
            ClickHaptic();
            var celebration = GetCelebration(exercise, log);
            MarkSaved(exercise, log);
            if (celebration == CelebrationType.BigPR) _prIds.Add(exercise.WorkoutDayExerciseId);
            RefreshActivityCards();
            if (!ReferenceEquals(CurrentExercise, exercise))
            {
                RefreshProgress(); // She moved on while this set was being saved.
                return;
            }
            _restStartedFor = null;
            _completingSet = null;
            _tapSettledAt = _clock.GetUtcNow();
            AdvanceExercise(keepRest);
            Celebration = celebration;
            CelebrationText = celebration switch
            {
                CelebrationType.BigPR => UiTextCatalog.Format(
                    "Workout_Session_CelebrationPrFormat", UiTextCatalog.TranslateRuntimeText(exercise.Name)),
                CelebrationType.MediumFirstTime => UiTextCatalog.Format(
                    "Workout_Session_CelebrationFirstFormat", UiTextCatalog.TranslateRuntimeText(exercise.Name)),
                _ => UiTextCatalog.Format("Workout_Session_CelebrationLoggedFormat", UiTextCatalog.TranslateRuntimeText(exercise.Name))
            };
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"[WorkoutSession] Save exercise failed ({ex.GetType().Name}).");
            if (version == _loadVersion)
                ErrorText = "Ui_Workout_Error_SaveExercise";
        }
        finally
        {
            if (version == _loadVersion) IsBusy = false;
        }
    }

    /// <summary>Moves to the previous exercise.</summary>
    [RelayCommand]
    private void PreviousExercise()
    {
        if (!CanChangeExercise()) return;
        var previous = StepFrom(CurrentExerciseIndex, -1);
        if (previous >= 0) SetCurrentExercise(previous);
    }

    /// <summary>Jumps to the exercise at the index.</summary>
    [RelayCommand]
    private void JumpToExercise(int index)
    {
        if (CanChangeExercise() && index >= 0 && index < TotalExercisesInActivity) SetCurrentExercise(index);
    }

    /// <summary>
    /// S-04 / P10: reporting pain pauses the session at once and never auto-resumes or continues the painful
    /// movement. The movement is skipped, B34 shows on the paused state, and the person chooses
    /// to stay paused or end the session. The injury itself is logged after the session.
    /// </summary>
    [RelayCommand]
    private async Task ReportPainAsync()
    {
        if (IsBusy || CurrentExercise is not { } exercise) return;
        if (!IsExerciseFlow && !IsSessionPaused) return;
        if (IsPainReportVisible) return;
        ClickHaptic();
        Celebration = CelebrationType.None;
        foreach (var item in PainLocations) item.IsSelected = false;
        var version = _loadVersion;
        var exerciseId = exercise.WorkoutDayExerciseId;
        _painReportedIds.Add(exerciseId);
        OnPropertyChanged(nameof(HasPainReports));
        OnPropertyChanged(nameof(CanLeavePaused));
        var stored = await SavePainSkipsAsync();
        if (version != _loadVersion || (!IsSessionPaused && !await PauseStrengthSessionAsync())) return;
        ResetRestClock();
        // The painful movement is not continued, from the live set or the paused screen. Sets completed before the pain
        // stay completed and are saved with the workout; nothing is added.
        if (!exercise.IsLogged) _skippedIds.Add(exerciseId);
        RefreshActivityCards();
        AdvanceExercise();
        // Said after moving on, which clears the message line.
        if (!stored) ErrorText = "Workout_Session_ConnectionRetry";
        IsPainReportVisible = true;
        NotifyPainArea();
        NotifyLiveBloom();
    }

    /// <summary>Stops the clock and shows B29. False when the session was replaced while the checkpoint was saving.</summary>
    private async Task<bool> PauseStrengthSessionAsync()
    {
        var version = _loadVersion;
        IsBusy = true;
        try
        {
            if (_sessionCreated && _plannedSessionId.HasValue)
                await SuspendTimingAsync();
            else
                PauseActivity();
        }
        finally { IsBusy = false; }
        if (version != _loadVersion) return false;
        PausedElapsedText = FormatClock(CurrentTimedElapsedSeconds);
        IsSessionPaused = true;
        if (_sessionCreated) _ = RememberAsync();
        return true;
    }

    /// <summary>S40 "Pause workout": B29 for a strength session, the activity's own pause for a timed one.</summary>
    [RelayCommand]
    private async Task PauseWorkoutAsync()
    {
        if (!CanPauseWorkout) return;
        IsAbandonConfirmationVisible = false;
        if (IsTimedActivityScreen)
        {
            await PauseTimedActivityAsync();
            return;
        }
        Celebration = CelebrationType.None;
        if (await PauseStrengthSessionAsync()) NotifyLiveBloom();
    }

    /// <summary>B29 "Back to Today": the session stays saved, unfinished and paused; Today offers Resume.</summary>
    [RelayCommand]
    private async Task LeavePausedAsync()
    {
        if (!IsSessionPaused || !CanLeavePaused || CompletionInactive || IsBusy) return;
        IsBusy = true;
        try
        {
            if (!await SuspendTimingAsync()) return;
            // Today has to read the open session again, or it would still offer Start.
            await NotifyPlanAdjustedAsync();
        }
        finally { IsBusy = false; }
        // Pop first, so a session opened from Train does not stay on that tab.
        await _navigateAsync("..");
        await _navigateAsync("//DashboardPage");
    }

    /// <summary>Closes B34 and stays on the paused surface (B29). Never resumes on its own.</summary>
    [RelayCommand]
    private void KeepPaused()
    {
        IsPainReportVisible = false;
        if (LeaveOutPainArea()) _ = SavePainSkipsAsync();
    }

    /// <summary>The open exercises that load the area she named.</summary>
    private IEnumerable<WorkoutExerciseItem> PainAreaExercises()
    {
        var area = PainLocations.FirstOrDefault(item => item.IsSelected)?.Key switch
        {
            "Knee" => InjuryFlag.Knee,
            "Hip" => InjuryFlag.Hip,
            "Back" => InjuryFlag.LowBack,
            "Shoulder" => InjuryFlag.Shoulder,
            "Wrist" => InjuryFlag.Wrist,
            _ => InjuryFlag.None
        };
        return (SelectedActivity?.Exercises ?? []).Where(item => !item.IsLogged &&
            !_painReportedIds.Contains(item.WorkoutDayExerciseId) && ExerciseLoadedAreas.Loads(item.Name, area));
    }

    /// <summary>Names the other exercises that go when she continues, so nothing disappears unannounced.</summary>
    public string PainAreaText => PainAreaExercises().Select(item => UiTextCatalog.TranslateRuntimeText(item.Name)).ToArray()
        is { Length: > 0 } names ? UiTextCatalog.Format("Workout_Bloom_PainAlsoFormat", string.Join(", ", names)) : string.Empty;

    /// <summary>True when the named area leaves out more than the painful exercise.</summary>
    public bool HasPainAreaText => PainAreaText.Length > 0;

    /// <summary>True when an exercise is left that she can do.</summary>
    public bool CanContinueAfterPain => SelectedActivity is { } activity && activity.Exercises.Any(item => !item.IsLogged &&
        !_skippedIds.Contains(item.WorkoutDayExerciseId) && !PainAreaExercises().Contains(item));

    private void NotifyPainArea()
    {
        OnPropertyChanged(nameof(PainAreaText));
        OnPropertyChanged(nameof(HasPainAreaText));
        OnPropertyChanged(nameof(CanContinueAfterPain));
    }

    /// <summary>Skips the exercises that load the named area. Logged sets stay.</summary>
    private bool LeaveOutPainArea()
    {
        var ids = PainAreaExercises().Select(item => item.WorkoutDayExerciseId).ToArray();
        if (ids.Length == 0) return false;
        _painReportedIds.UnionWith(ids);
        _skippedIds.UnionWith(ids);
        RefreshActivityCards();
        // Already moved on from the painful exercise; an unaffected one she stands on is not jumped over.
        if (CurrentExercise is { } current && _skippedIds.Contains(current.WorkoutDayExerciseId)) AdvanceExercise();
        NotifyLiveBloom();
        return true;
    }

    /// <summary>B34 "Continue without it": her own tap goes on with the exercises that do not load the painful area.</summary>
    [RelayCommand]
    private async Task ContinueAfterPainAsync()
    {
        if (!IsPainReportVisible || !CanContinueAfterPain || IsBusy) return;
        if (LeaveOutPainArea()) await SavePainSkipsAsync();
        if (!IsPainReportVisible) return; // She chose to stay paused meanwhile.
        // Closed first: if the workout cannot be reopened, the paused page says why and offers Resume.
        IsPainReportVisible = false;
        await ResumeSessionCommand.ExecuteAsync(null);
    }

    /// <summary>Ends the paused session from B34, saving what was already logged.</summary>
    [RelayCommand]
    private async Task EndSessionNowAsync()
    {
        IsPainReportVisible = false;
        IsSessionPaused = false;
        await CompleteSessionAsync();
    }

    /// <summary>Selects one pain-location chip on B34, replacing any earlier choice.</summary>
    [RelayCommand]
    private void SelectPainLocation(PainLocationOption? option)
    {
        if (option is null) return;
        var wasSelected = option.IsSelected;
        foreach (var item in PainLocations) item.IsSelected = false;
        if (!wasSelected) option.IsSelected = true;
        NotifyPainArea();
    }

    /// <summary>Dismisses B34 without resuming: the session stays paused.</summary>
    [RelayCommand]
    private void CancelPainReport() => KeepPaused();

    /// <summary>Resumes a paused strength session from B29, keeping the same session id, set, reps and timer.</summary>
    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task ResumeSessionAsync() => RunTapAsync(ResumeSessionCoreAsync, "Workout_Session_ButtonOpening");

    private async Task ResumeSessionCoreAsync()
    {
        if (!IsSessionPaused || IsBusy || _pendingCompletionAtUtc is not null) return;
        if (!await SessionOpenedAsync() || !IsSessionPaused || IsBusy) return;
        if (_plannedSessionId is not { } sessionId) return;
        _appSuspended = false;
        await ContinueSessionAsync(sessionId);
    }

    /// <summary>Starts the clock and leaves the paused page. When the server does not agree, the page stays and says why.</summary>
    private async Task ContinueSessionAsync(Guid sessionId)
    {
        var timingGeneration = Volatile.Read(ref _timingGeneration);
        IsBusy = true;
        try
        {
            if (_sessionCreated && !await ResumeTimingAsync(sessionId, timingGeneration)) return;
            if (timingGeneration != Volatile.Read(ref _timingGeneration)) return;
            IsSessionPaused = false;
            IsPainReportVisible = false;
            if (SelectedActivity is { } activity)
            {
                if (!_activityTimers.TryGetValue(activity, out var timer))
                    _activityTimers[activity] = timer = new Stopwatch();
                timer.Start();
            }
            CurrentScreen = SessionScreen.ExerciseFlow;
            PausedElapsedText = FormatClock(_confirmedActiveSeconds);
            ErrorText = string.Empty;
        }
        catch (Exception) when (timingGeneration != Volatile.Read(ref _timingGeneration)) { }
        catch (WorkoutActivityNoLongerSafeException)
        {
            IsActivityUnsafe = true;
            ErrorText = "Workout_Session_ActivityNoLongerSafe";
        }
        catch (WorkoutTimingIntervalExpiredException)
        {
            ErrorText = "Workout_Session_TimingExpired";
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException)
        {
            ApplyFailure(ApiFailurePresenter.FromException(exception, "Workout_Session_ConnectionRetry"));
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"[WorkoutSession] Resume session failed ({ex.GetType().Name}).");
            ErrorText = "Workout_Session_TimingFailed";
        }
        finally { IsBusy = false; }
    }

    /// <summary>S40 "Stop and save": finishes the active session and keeps every logged set.</summary>
    [RelayCommand]
    private async Task StopAndSaveAsync()
    {
        if (!await SessionOpenedAsync())
        {
            IsAbandonConfirmationVisible = false; // The page says why nothing could be saved yet.
            return;
        }
        IsAbandonConfirmationVisible = false;
        IsPainReportVisible = false;
        IsSessionPaused = false;
        if (IsTimedActivityScreen)
        {
            if (IsTimedActivityPaused && _plannedSessionId is { } timedId)
            {
                _appSuspended = false;
                IsBusy = true;
                try
                {
                    if (!await ResumeTimingAsync(timedId)) return;
                    IsTimedActivityPaused = false;
                    IsTimedActivityRunning = true;
                }
                finally { IsBusy = false; }
            }
            await FinishTimedActivityAsync();
            return;
        }
        await CompleteSessionAsync();
    }

    /// <summary>S40 "Report pain instead": closes the stop sheet and opens B34 at once.</summary>
    [RelayCommand]
    private async Task StopReportPainAsync()
    {
        IsAbandonConfirmationVisible = false;
        await ReportPainAsync();
    }

    /// <summary>Steps the active set's weight by a signed kilogram delta in either decimal locale.</summary>
    [RelayCommand]
    private void StepWeight(string? delta)
    {
        if (IsCompletingHere || ActiveSet is not { } set || !decimal.TryParse(delta, NumberStyles.Float, CultureInfo.InvariantCulture, out var step)) return;
        var current = ExerciseSetInputItem.ParseWeight(set.WeightInput) ?? (decimal)set.WeightKg;
        set.WeightInput = Math.Max(0m, current + step).ToString("0.##", CultureInfo.CurrentCulture);
    }

    /// <summary>Steps the active set's reps by a whole-number delta.</summary>
    [RelayCommand]
    private void StepReps(string? delta)
    {
        if (IsCompletingHere || ActiveSet is not { } set ||
            !int.TryParse(delta, NumberStyles.Integer, CultureInfo.InvariantCulture, out var step)) return;
        if (set.ShowPerSideReps)
        {
            // Both sides move together; a side without a number starts from the planned reps.
            string Step(int? side) => Math.Max(0, (side ?? set.RepsCompleted) + step).ToString(CultureInfo.CurrentCulture);
            (set.LeftSideRepsInput, set.RightSideRepsInput) = (Step(set.LeftSideReps), Step(set.RightSideReps));
            return;
        }
        var current = int.TryParse(set.RepsInput, NumberStyles.Integer, CultureInfo.CurrentCulture, out var parsed) ? parsed : set.RepsCompleted;
        set.RepsInput = Math.Max(0, current + step).ToString(CultureInfo.CurrentCulture);
    }

    /// <summary>Skips what is left of the current exercise. Sets already completed are saved, and only those.</summary>
    [RelayCommand]
    private async Task SkipExerciseAsync()
    {
        if (!CanChangeExercise() || IsCompletingHere || CurrentExercise is not { } exercise) return;
        if (HasUnsavedSets(exercise))
        {
            var version = _loadVersion;
            // Without a connection she moves on all the same: the sets stay on the phone and go with the finish.
            await RunTapAsync(() => SaveUnsavedSetsAsync([exercise]), "Workout_Session_ButtonSaving");
            if (version != _loadVersion || !IsExerciseFlow || !ReferenceEquals(CurrentExercise, exercise)) return;
        }
        // A skip never erases an exercise that was already successfully logged.
        if (!exercise.IsLogged) _skippedIds.Add(exercise.WorkoutDayExerciseId);
        Celebration = CelebrationType.None;
        RefreshActivityCards();
        AdvanceExercise();
    }

    /// <summary>Shows or hides the exercise tips.</summary>
    [RelayCommand]
    private void ToggleTips()
    {
        IsTipsExpanded = !IsTipsExpanded;
    }

    /// <summary>Opens the load field of a bodyweight movement.</summary>
    [RelayCommand]
    private void AddWeight()
    {
        if (CurrentExercise is { } exercise) exercise.HasAddedWeight = true;
    }

    /// <summary>How long the milestone note stays on screen.</summary>
    private static readonly TimeSpan CelebrationNoteTime = TimeSpan.FromSeconds(3);
    private int _celebrationVersion;

    /// <summary>The note leaves by itself; a newer one restarts the time.</summary>
    partial void OnCelebrationChanged(CelebrationType value)
    {
        var version = ++_celebrationVersion;
        if (value != CelebrationType.None) _ = HideCelebrationAsync(version);
    }

    private async Task HideCelebrationAsync(int version)
    {
        await Task.Delay(CelebrationNoteTime, _clock);
        if (version == _celebrationVersion) Celebration = CelebrationType.None;
    }

    /// <summary>Hides the celebration.</summary>
    [RelayCommand]
    private void DismissCelebration()
    {
        Celebration = CelebrationType.None;
    }

    /// <summary>Exercises can only be changed inside the exercise flow, with no swap waiting to be resolved.</summary>
    private bool CanChangeExercise()
    {
        return !IsBusy && IsExerciseFlow && !IsSwapPanelVisible && !SwapNeedsReload;
    }

    /// <summary>Moves the flow to one exercise and collapses the previous one's tips.</summary>
    private void SetCurrentExercise(int index, bool keepRest = false)
    {
        if (!keepRest && CurrentExercise is { } old && old != SelectedActivity!.Exercises[index])
            ResetRestClock();
        CurrentExerciseIndex = index;
        CurrentExercise = SelectedActivity!.Exercises[index];
        _ = SaveDraftAsync();
        if (_copies is not null && _sessionCreated) _ = PrefetchSwapAsync(_loadVersion);
        IsTipsExpanded = false;
        ErrorText = string.Empty;
        Celebration = CelebrationType.None;
        RefreshProgress();
    }

    /// <summary>The distance entered for the timed activity.</summary>
    private decimal? ReadTimedActivityDistance() =>
        TryReadTimedActivityDistance(out var distanceKm) ? distanceKm : null;

    /// <summary>Reads the entered distance; false means it was filled in but is unusable, which blocks the save instead of</summary>
    /// discarding it.</summary>
    private bool TryReadTimedActivityDistance(out decimal? distanceKm)
    {
        distanceKm = null;
        if (!ShowsTimedActivityDistance || string.IsNullOrWhiteSpace(TimedActivityDistanceText))
            return true;
        var normalized = TimedActivityDistanceText.Trim().Replace(',', '.');
        if (!decimal.TryParse(normalized,
                NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign,
                CultureInfo.InvariantCulture, out var value) ||
            value < 0m || value > TimedActivityProgress.MaximumDistanceKm)
            return false;
        distanceKm = TimedActivityProgress.NormalizeDistance(value);
        return true;
    }

    /// <summary>Rebuilds the progress strip from the activity's exercises and the current position.</summary>
    private void RefreshProgress()
    {
        ExerciseProgress = new ObservableCollection<SessionExerciseProgress>(
            SelectedActivity!.Exercises.Select((exercise, index) =>
                new SessionExerciseProgress(index, UiTextCatalog.TranslateRuntimeText(exercise.Name),
                    exercise.IsLogged, index == CurrentExerciseIndex,
                    _skippedIds.Contains(exercise.WorkoutDayExerciseId), DoneShare(exercise))));
    }

    // Moving on never offers a movement skipped after pain; only tapping its own dot opens it.
    private bool IsPainSkipped(WorkoutExerciseItem item) =>
        !item.IsLogged && _painReportedIds.Contains(item.WorkoutDayExerciseId);

    /// <summary>The nearest position in that direction that may be opened, or -1.</summary>
    private int StepFrom(int index, int step)
    {
        for (index += step; index >= 0 && index < TotalExercisesInActivity; index += step)
            if (!IsPainSkipped(SelectedActivity!.Exercises[index])) return index;
        return -1;
    }

    /// <summary>Moves to the next open exercise, or to the summary after the last one.</summary>
    private void AdvanceExercise(bool keepRest = false)
    {
        // The same rule names the next movement under the button, so the line there is always true.
        if (NextPendingExercise() is { } next) SetCurrentExercise(SelectedActivity!.Exercises.IndexOf(next), keepRest);
        else ShowSummary();
    }

    /// <summary>Fills the activity summary from sample values, so the screen can be rendered and
    /// reviewed without logging a workout into any database. Debug builds only, and only when the
    /// preview flag is set: an ordinary run never calls it.</summary>
    internal void LoadPreviewSummary()
    {
        SelectedActivity = new WorkoutActivitySectionItem
        {
            Title = "Strength & Sculpt",
            Tag = "STRENGTH",
            MetricText = "45 min",
            Exercises = new ObservableCollection<WorkoutExerciseItem>
            {
                new() { Name = "Leg Press", IsLogged = true, PlannedSets = 3 },
                new() { Name = "Hip Thrust", IsLogged = true, PlannedSets = 3 },
                new() { Name = "Cable Kickback", IsLogged = true, PlannedSets = 3 }
            }
        };
        DayTitle = "General strength training";
        SummaryTitle = UiTextCatalog.Get("Workout_Session_SummaryCompleteTitle");
        SummaryStatusText = UiTextCatalog.Format("Workout_Session_SummaryLoggedFormat", 3, 3);
        SummaryTotalVolume = DisplayFormat.SummaryVolume(1840);
        SummaryPrCount = 2;
        SummaryDuration = FormatReviewDuration(47 * 60);
        SummaryEffortText = string.Empty;
        SummaryDistanceText = string.Empty;
        IsActivityComplete = true;
        Celebration = CelebrationType.None;
        ErrorText = string.Empty;
        IsBusy = false;
        CurrentScreen = SessionScreen.ActivitySummary;
        SetSessionBodyReady(true);
    }

    /// <summary>Ends the activity: stops both clocks and builds the summary from what was logged.</summary>
    private void ShowSummary()
    {
        ResetRestClock();
        _timingLoopCancellation?.Cancel();
        _plannedSessionTimer.Stop();
        var activity = SelectedActivity!;
        if (_activityTimers.TryGetValue(activity, out var timer)) timer.Stop();
        var ids = activity.Exercises.Select(exercise => exercise.WorkoutDayExerciseId).ToHashSet();
        var volume = RecordedLogs().Where(pair => ids.Contains(pair.Key))
            .Sum(pair => (double)pair.Value.CompletedSets * pair.Value.CompletedReps * (pair.Value.WeightKg ?? 0));
        SummaryTotalVolume = DisplayFormat.SummaryVolume(volume);
        SummaryPrCount = _prIds.Count(ids.Contains);
        // The same total the archive will show for this workout.
        _reviewElapsedSeconds = 0;
        CaptureElapsedForReview();
        if (_reviewElapsedSeconds == 0) _reviewElapsedSeconds = (int)(timer?.Elapsed.TotalSeconds ?? 0);
        SummaryDuration = FormatReviewDuration(_reviewElapsedSeconds);
        SummaryEffortText = string.Empty;
        var logged = activity.Exercises.Count(exercise => exercise.IsLogged);
        IsActivityComplete = logged == ids.Count;
        SummaryTitle = UiTextCatalog.Get(IsActivityComplete
            ? "Workout_Session_SummaryCompleteTitle"
            : "Workout_Session_SummaryReviewedTitle");
        SummaryStatusText = UiTextCatalog.Format("Workout_Session_SummaryLoggedFormat", logged, ids.Count) +
                            (ids.Any(_skippedIds.Contains)
                                ? UiTextCatalog.Format("Workout_Session_SummarySkippedFormat",
                                    ids.Count(_skippedIds.Contains))
                                : string.Empty);
        ErrorText = string.Empty;
        RefreshProgress();
        // P11: a strength activity lands on S42 Review workout before saving; its totals and sets are real.
        ShowReviewScreen();
    }

    /// <summary>Finishes the current activity.</summary>
    [RelayCommand]
    private async Task FinishActivityAsync()
    {
        if (CompletionInactive || IsBusy || SwapNeedsReload) return;
        await SaveWorkoutCoreAsync();
    }

    /// <summary>Finishes the timed activity and stores its metrics.</summary>
    [RelayCommand]
    private async Task FinishTimedActivityAsync()
    {
        if (CompletionInactive || IsBusy) return;
        // A retained completion identity means the previous finish was not acknowledged. Retrying
        // it with the frozen body is safe; the guard against a second identity stays inside
        // CompletePlannedSessionCoreAsync.
        if (!IsTimedActivityRunning && !IsTimedActivityPaused) return;
        if (!await SessionOpenedAsync() || IsBusy) return;
        decimal? requestedDistance = null;
        if (_pendingCompletionAtUtc is null && !TryReadTimedActivityDistance(out requestedDistance))
        {
            ErrorText = "Workout_Session_DistanceInvalid";
            return;
        }
        var measuredSeconds = CurrentTimedElapsedSeconds;
        var summaryRpe = _pendingCompletionAtUtc.HasValue ? _pendingCompletionRpe : TimedActivityRpe;
        var summaryDistance = _pendingCompletionAtUtc.HasValue ? _pendingCompletionDistanceKm : requestedDistance;
        if (!await CompletePlannedSessionAsync())
        {
            if (CompletionInactive) return;
            // The finish was not acknowledged. Keep the draft, the confirmed time and the retained
            // completion identity so a retry reuses them instead of starting a second session.
            if (CurrentScreen == SessionScreen.TimedActivity && _plannedSessionId.HasValue)
            {
                IsTimedActivityRunning = false;
                IsTimedActivityPaused = true;
                PauseActivity();
                RefreshTimedActivityDisplay();
            }
            return;
        }
        StopTimedActivityDisplay();
        PauseActivity();
        IsTimedActivityRunning = false;
        IsTimedActivityPaused = false;
        ShowTimedActivitySummary(measuredSeconds, summaryRpe, summaryDistance);
    }

    /// <summary>Summarises a timed activity, where volume does not apply and the duration is spelled in minutes once it</summary>
    /// passes a minute.</summary>
    private void ShowTimedActivitySummary(int measuredSeconds, int? rpe, decimal? distanceKm)
    {
        SummaryTotalVolume = UiTextCatalog.Get("Workout_Session_NotApplicable");
        SummaryPrCount = 0;
        SummaryDuration = FormatReviewDuration(measuredSeconds);
        SummaryEffortText = rpe is { } rating
            ? UiTextCatalog.Format("Workout_Session_SummaryEffortFormat", rating)
            : string.Empty;
        SummaryDistanceText = distanceKm is { } km
            ? UiTextCatalog.Format("Workout_Session_SummaryDistanceFormat", DisplayFormat.Decimal2((double)km))
            : string.Empty;
        SummaryTitle = "Workout_Session_TimedSummaryTitle";
        SummaryStatusText = "Workout_Session_TimedSummaryStatus";
        IsActivityComplete = true;
        ErrorText = string.Empty;
        CurrentScreen = SessionScreen.ActivitySummary;
    }

    /// <summary>Pauses the timed activity.</summary>
    [RelayCommand]
    private async Task PauseTimedActivityAsync()
    {
        if (!CanPauseTimedActivity) return;
        IsBusy = true;
        try
        {
            if (!await SuspendTimingAsync()) return;
            IsTimedActivityRunning = false;
            IsTimedActivityPaused = true;
            StopTimedActivityDisplay();
            RefreshTimedActivityDisplay();
        }
        finally { IsBusy = false; }
    }

    /// <summary>Resumes the timed activity.</summary>
    [RelayCommand]
    private async Task ResumeTimedActivityAsync()
    {
        if (_pendingCompletionAtUtc is not null)
        {
            // A finish was already submitted. Retry that finish instead of resuming past it.
            ErrorText = "Workout_Session_ConnectionRetry";
            return;
        }
        if (!CanResumeTimedActivity || !await SessionOpenedAsync() || !CanResumeTimedActivity ||
            _plannedSessionId is not { } sessionId) return;
        // An explicit resume means the page is visible again. Clear the suspension flag that backgrounding
        // set, otherwise ResumeTimingAsync reports success but refuses to restart the local clock and the
        // paused surface keeps a Resume button that can never recover. A later suspension sets it again.
        _appSuspended = false;
        var timingGeneration = Volatile.Read(ref _timingGeneration);
        IsBusy = true;
        try
        {
            if (!await ResumeTimingAsync(sessionId, timingGeneration)) return;
            IsTimedActivityPaused = false;
            IsTimedActivityRunning = true;
            ErrorText = string.Empty;
            StartTimedActivityDisplay();
        }
        catch (Exception) when (timingGeneration != Volatile.Read(ref _timingGeneration))
        {
        }
        catch (WorkoutActivityNoLongerSafeException)
        {
            IsActivityUnsafe = true;
            ErrorText = "Workout_Session_ActivityNoLongerSafe";
        }
        catch (WorkoutTimingIntervalExpiredException)
        {
            ErrorText = "Workout_Session_TimingExpired";
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException)
        {
            ApplyFailure(ApiFailurePresenter.FromException(exception, "Workout_Session_ConnectionRetry"));
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"[WorkoutSession] Resume timed activity failed ({ex.GetType().Name}).");
            ErrorText = "Workout_Session_TimingFailed";
        }
        finally { IsBusy = false; }
    }

    /// <summary>Active seconds so far: the part the server confirmed plus what the running clock has measured since.</summary>
    private int CurrentTimedElapsedSeconds => _plannedSessionTimer.ElapsedTicks == 0 ? _confirmedActiveSeconds
        : Math.Max(_confirmedActiveSeconds, _intervalStartSeconds + (int)_plannedSessionTimer.Elapsed.TotalSeconds);

    // What was confirmed when the running interval began. Checkpoints report the interval from its beginning, so the
    // confirmed total already holds part of the running clock.
    private int _intervalStartSeconds;

    /// <summary>Starts the one-second clock display, replacing any display already running.</summary>
    private void StartTimedActivityDisplay()
    {
        StopTimedActivityDisplay();
        RefreshTimedActivityDisplay();
        var cancellation = new CancellationTokenSource();
        _timedDisplayCancellation = cancellation;
        _ = RunTimedActivityDisplayAsync(cancellation.Token);
    }

    /// <summary>Stops and disposes the clock display.</summary>
    private void StopTimedActivityDisplay()
    {
        _timedDisplayCancellation?.Cancel();
        _timedDisplayCancellation?.Dispose();
        _timedDisplayCancellation = null;
    }

    /// <summary>Redraws the timed activity clock once a second until cancelled.</summary>
    private async Task RunTimedActivityDisplayAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
            while (await timer.WaitForNextTickAsync(cancellationToken))
                MainThread.BeginInvokeOnMainThread(RefreshTimedActivityDisplay);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
    }

    /// <summary>Recomputes the warm-up, main and cool-down phase, the time remaining and the progress ring.</summary>
    private void RefreshTimedActivityDisplay()
    {
        var prescription = SelectedActivity?.Prescription;
        var state = TimedActivityProgress.Describe(CurrentTimedElapsedSeconds,
            prescription?.WarmupMinutes, prescription?.MainMinutes, prescription?.CooldownMinutes);
        TimedActivityElapsedText = FormatClock(state.ElapsedSeconds);
        TimedActivityPhaseKey = state.PhaseKey;
        TimedActivityRemainingText = state.RemainingSeconds is { } remaining ? FormatClock(remaining) : string.Empty;
        TimedActivityProgressValue = state.Progress;
    }

    /// <summary>Seconds as a clock, growing an hours field only when the value needs one.</summary>
    private static string FormatClock(int seconds)
    {
        var clamped = Math.Max(0, seconds);
        return clamped >= 3600
            ? $"{clamped / 3600}:{clamped % 3600 / 60:00}:{clamped % 60:00}"
            : $"{clamped / 60:00}:{clamped % 60:00}";
    }

    /// <summary>Completes the session and records the finished sets.</summary>
    [RelayCommand]
    private async Task CompleteSessionAsync()
    {
        // P11: a confirmed save lands on B30 Workout saved; a failed save lands on S41 with every set kept.
        await SaveWorkoutCoreAsync();
    }

    /// <summary>Completes the session under a gate that refuses to run twice, so a double tap cannot post two</summary>
    /// completions.</summary>
    private async Task<bool> CompletePlannedSessionAsync()
    {
        if (CompletionInactive || Interlocked.Exchange(ref _completionInFlight, 1) != 0) return false;
        try
        {
            var day = _workoutDayId;
            if (!await CompletePlannedSessionCoreAsync() || CompletionInactive)
                return false;
            // Strength has two exits; timed sessions commit before either exit. Signal once,
            // after acknowledgment and outside the retry boundary, before returning to the tab.
            await PublishCompletionAsync(day);
            return !CompletionInactive;
        }
        finally { Volatile.Write(ref _completionInFlight, 0); }
    }

    /// <summary>Posts the completion, records the celebration and leaves the page; refuses while busy or without a</summary>
    /// session to complete.</summary>
    private async Task<bool> CompletePlannedSessionCoreAsync()
    {
        if (CompletionInactive || IsBusy || _plannedSessionId is not { } sessionId) return false;
        if (!await EnsureRollingAccountCurrentAsync())
        {
            ErrorText = "Workout_Session_AccountChanged";
            return false;
        }
        if (CompletionInactive || _plannedSessionId != sessionId) return false;
        _timingLoopCancellation?.Cancel();
        _plannedSessionTimer.Stop();
        CaptureElapsedForReview();
        var durable = _finishRecovery is not null && _readyRoute?.SessionId == sessionId;
        try
        {
            if (!durable) await CheckpointTimingAsync(pause: true);
            if (CompletionInactive || _plannedSessionId != sessionId) return false;
        }
        catch (Exception) when (CompletionInactive) { return false; }
        catch (WorkoutTimingIntervalExpiredException)
        {
            ErrorText = "Workout_Session_TimingExpired";
            IsTimedActivityRunning = false;
            CurrentScreen = SessionScreen.ActivityIntro;
            return false;
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException)
        {
            ErrorText = "Workout_Session_ConnectionRetry";
            return false;
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"[WorkoutSession] Finish checkpoint failed ({ex.GetType().Name}).");
            ErrorText = "Workout_Session_TimingFailed";
            return false;
        }
        _pendingCompletionSeconds ??= _confirmedActiveSeconds;
        if (_pendingCompletionSeconds <= 0 && (!durable || _timingIntervalId is null))
        {
            ErrorText = "Ui_Workout_Error_MinimumDuration";
            _pendingCompletionSeconds = null;
            IsTimedActivityRunning = false;
            CurrentScreen = SessionScreen.ActivityIntro;
            return false;
        }
        if (_pendingCompletionAtUtc is null)
        {
            _pendingCompletionAtUtc = _clock.GetUtcNow().UtcDateTime;
            // Null is also frozen: changing a field after a lost reply cannot change the original body.
            _pendingCompletionRpe = SelectedActivity?.IsTimedActivity == true
            ? TimedActivityProgress.NormalizeRpe(TimedActivityRpeValue)
            : null;
            _pendingCompletionDistanceKm = ReadTimedActivityDistance();
        }
        OnPropertyChanged(nameof(CanAbandonPlannedSession));
        IsBusy = true;
        MuscleCuties.UseCases.Features.Workout.ActiveSession.ActiveWorkoutSessionSnapshot? finishedSnapshot = null;
        try
        {
            if (durable)
            {
                if (_rollingAccountIdProvider is null || await _rollingAccountIdProvider(default) is not Guid owner ||
                    _rollingAccountId != owner || owner == Guid.Empty)
                    throw new InvalidOperationException("Workout account changed.");
                await _timingGate.WaitAsync();
                try
                {
                    List<FinishTimingStep> steps = [];
                    if (_pendingTimingCheckpoint is { } previous)
                        steps.Add(new(previous.OperationId, previous.IntervalId, previous.MeasuredSeconds, previous.Pause));
                    if (_timingIntervalId is Guid open && _pendingTimingCheckpoint is not { Pause: true })
                        steps.Add(new(Guid.NewGuid(), open, (int)_plannedSessionTimer.Elapsed.TotalSeconds, true));
                    await _finishRecovery!.FinishAsync(owner, _readyRoute!, _pendingCompletionAtUtc.Value,
                        _pendingCompletionSeconds.Value, _pendingCompletionRpe, _pendingCompletionDistanceKm, steps.ToArray());
                }
                finally { _timingGate.Release(); }
                if (CompletionInactive || _readyRoute?.SessionId != sessionId || _plannedSessionId != sessionId ||
                    !await EnsureRollingAccountCurrentAsync()) return false;
            }
            else
            {
                var finished = await _session.FinishPlannedSessionAsync(sessionId, _pendingCompletionAtUtc.Value,
                    _pendingCompletionSeconds.Value, _pendingCompletionRpe, _pendingCompletionDistanceKm);
                finishedSnapshot = finished;
                if (CompletionInactive || _plannedSessionId != sessionId) return false;
                // The session ID is required. An optional planned day must agree if present.
                if (finished.SessionId != sessionId || !finished.IsCompleted || finished.IsCanceled ||
                    (finished.PlannedWorkoutDayId is int finishedDay && finishedDay != _workoutDayId))
                {
                    // An ambiguous response must keep the original completion identity for retry.
                    ErrorText = "Workout_Session_ConnectionRetry";
                    return false;
                }
            }
            _recoveryOwner = null;
            _ = _copies?.ForgetAsync(_workoutDayId);
            _completedSessionId = sessionId;
            _completedSnapshot = finishedSnapshot;
            _plannedSessionId = null;
            OnPropertyChanged(nameof(StartButtonText));
            OnPropertyChanged(nameof(CanAbandonPlannedSession));
            _plannedSessionStartedAtUtc = default;
            _plannedSessionTimer.Reset();
            _sessionCreated = false;
            _confirmedActiveSeconds = 0;
            _timingIntervalId = null;
            _pendingResumeOperationId = null;
            _pendingTimingCheckpoint = null;
            _pendingCompletionAtUtc = null;
            _pendingCompletionSeconds = null;
            _pendingCompletionRpe = null;
            _pendingCompletionDistanceKm = null;
            ErrorText = string.Empty;
            return true;
        }
        catch (Exception) when (CompletionInactive) { return false; }
        catch (FinishTimingRejectedException rejected)
        {
            if (_readyRoute?.SessionId != sessionId || !await EnsureRollingAccountCurrentAsync()) return false;
            _confirmedActiveSeconds = rejected.ConfirmedSeconds;
            _pendingCompletionAtUtc = null;
            _pendingCompletionSeconds = null;
            _pendingCompletionRpe = null;
            _pendingCompletionDistanceKm = null;
            _pendingTimingCheckpoint = null;
            _timingIntervalId = null;
            _plannedSessionTimer.Reset();
            ErrorText = "Workout_Session_FinishTimingRejected";
            OnPropertyChanged(nameof(CanAbandonPlannedSession));
            return false;
        }
        catch (WorkoutFinishRefusedException)
        {
            // A definitive refusal, not a lost reply: unfreeze the finish so she can stop the workout.
            _pendingCompletionAtUtc = null;
            _pendingCompletionSeconds = null;
            _pendingCompletionRpe = null;
            _pendingCompletionDistanceKm = null;
            _pendingTimingCheckpoint = null;
            _timingIntervalId = null;
            ErrorText = "Workout_Session_FinishFailed";
            OnPropertyChanged(nameof(CanAbandonPlannedSession));
            return false;
        }
        catch (WorkoutActivityNoLongerSafeException)
        {
            // The server definitively refused the finish; this is not an uncertain commit.
            // Keep the recorded session so the user can explicitly abandon it.
            _pendingCompletionAtUtc = null;
            _pendingCompletionSeconds = null;
            _pendingCompletionRpe = null;
            _pendingCompletionDistanceKm = null;
            IsActivityUnsafe = true;
            IsTimedActivityRunning = false;
            IsTimedActivityPaused = false;
            CurrentScreen = SessionScreen.ActivityIntro;
            ErrorText = "Workout_Session_ActivityNoLongerSafe";
            OnPropertyChanged(nameof(CanAbandonPlannedSession));
            return false;
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException)
        {
            ErrorText = "Workout_Session_ConnectionRetry";
            return false;
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"[WorkoutSession] Finish session failed ({ex.GetType().Name}).");
            ErrorText = "Workout_Session_FinishFailed";
            return false;
        }
        finally { if (!CompletionInactive) IsBusy = false; }
    }

    /// <summary>Asks whether to abandon the planned session.</summary>
    [RelayCommand]
    public void AbandonPlannedSession()
    {
        if (_pendingCompletionAtUtc is not null)
        {
            ErrorText = "Workout_Session_ConnectionRetry";
            return;
        }
        if (IsBusy) return;
        if (IsAbandonConfirmationVisible) return;
        ClickHaptic();
        // S40 shows what is already logged before the person decides to stop and save.
        StopSetsText = CountLoggedSets().ToString(CultureInfo.CurrentCulture);
        StopExercisesText = RecordedLogs().Count.ToString(CultureInfo.CurrentCulture);
        StopMinutesText = DisplayFormat.CompletedWorkoutMinutes(CurrentTimedElapsedSeconds);
        ErrorText = string.Empty;
        OnPropertyChanged(nameof(CanPauseWorkout));
        IsAbandonConfirmationVisible = true;
    }

    /// <summary>Keeps the planned session.</summary>
    [RelayCommand]
    public void CancelAbandonPlannedSession()
    {
        // Cancelling keeps the active state and any confirmed time; nothing is sent to the server.
        // It never waits on a request, so the sheet always closes when the reader changes their mind.
        IsAbandonConfirmationVisible = false;
    }

    /// <summary>Abandons the planned session.</summary>
    [RelayCommand]
    public async Task ConfirmAbandonPlannedSessionAsync()
    {
        if (_pendingCompletionAtUtc is not null)
        {
            // The finish is already on its way. Close the sheet so the reason is visible on the page
            // instead of a button that appears to do nothing.
            IsAbandonConfirmationVisible = false;
            ErrorText = "Workout_Session_ConnectionRetry";
            return;
        }
        if (_abandonInFlight) return;
        if (!await SessionOpenedAsync())
        {
            IsAbandonConfirmationVisible = false;
            return;
        }
        if (_plannedSessionId is not { } sessionId)
        {
            // A previous request already settled the session; just close the confirmation.
            IsAbandonConfirmationVisible = false;
            return;
        }

        _abandonInFlight = true;
        IsBusy = true;
        try
        {
            if (_abandonOutcomeUnknown)
            {
                // An earlier attempt may have landed. Reconcile before sending a second abandon so a
                // lost response can never duplicate or mis-complete the session.
                var existing = await _session.GetPlannedSessionAsync(_workoutDayId);
                if (existing is null || existing.IsCompleted || existing.IsCanceled)
                {
                    await SettleAbandonedSessionAsync();
                    return;
                }
            }

            await _session.AbandonPlannedSessionAsync(sessionId);
            await SettleAbandonedSessionAsync();
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException)
        {
            _abandonOutcomeUnknown = true;
            // Close the sheet on failure as well: the page owns the message, and a sheet that stays
            // open over it hides every reason the tap could have failed.
            IsAbandonConfirmationVisible = false;
            ErrorText = "Workout_Session_AbandonOutcomeUnknown";
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"[WorkoutSession] Abandon session failed ({ex.GetType().Name}).");
            _abandonOutcomeUnknown = true;
            IsAbandonConfirmationVisible = false;
            ErrorText = "Workout_Session_AbandonFailed";
        }
        finally
        {
            _abandonInFlight = false;
            IsBusy = false;
        }
    }

    /// <summary>Clears the clock, pending work and every overlay before leaving an abandoned session, so nothing keeps</summary>
    /// running behind the page.</summary>
    private async Task SettleAbandonedSessionAsync()
    {
        // Every exit path clears the timer, pending work and overlays before one bounded return.
        StopTimedActivityDisplay();
        _timingLoopCancellation?.Cancel();
        ResetRestClock();
        PauseActivity();
        _activityTimers.Clear();
        _plannedSessionTimer.Reset();
        _plannedSessionId = null;
        _ = _copies?.ForgetAsync(_workoutDayId);
        OnPropertyChanged(nameof(StartButtonText));
        _sessionCreated = false;
        _timingIntervalId = null;
        _pendingTimingCheckpoint = null;
        _pendingResumeOperationId = null;
        _pendingCompletionAtUtc = null;
        _pendingCompletionSeconds = null;
        _pendingCompletionRpe = null;
        _pendingCompletionDistanceKm = null;
        _confirmedActiveSeconds = 0;
        _plannedSessionStartedAtUtc = default;
        _abandonOutcomeUnknown = false;
        IsTimedActivityRunning = false;
        IsTimedActivityPaused = false;
        IsAbandonConfirmationVisible = false;
        IsPainReportVisible = false;
        IsSessionPaused = false;
        ErrorText = string.Empty;
        OnPropertyChanged(nameof(CanAbandonPlannedSession));
        // Train and Today still offer to continue this workout until they read the plan again.
        await NotifyPlanAdjustedAsync();
        await _navigateAsync("..");
    }

    /// <summary>Closes the session and returns.</summary>
    [RelayCommand]
    private async Task FinishSessionAsync()
    {
        if (IsBusy) return;
        ResetRestClock();
        if (!await SuspendTimingAsync()) return;
        await _navigateAsync("..");
    }

    /// <summary>Goes back one step in the session.</summary>
    [RelayCommand]
    private async Task BackAsync()
    {
        if (IsBusy) return;
        if (_pendingCompletionAtUtc is not null)
        {
            ErrorText = "Workout_Session_ConnectionRetry";
            return;
        }
        if (SwapNeedsReload)
        {
            await FinishSessionAsync();
            return;
        }

        if (IsMovementNoteOpen)
        {
            IsMovementNoteOpen = false;
            return;
        }

        if (IsAbandonConfirmationVisible)
        {
            IsAbandonConfirmationVisible = false;
            return;
        }

        if (IsPainReportVisible)
        {
            KeepPaused();
            return;
        }

        // P11: B35 Back returns to B30; S41 Back returns to S42; S42 Back keeps the session and leaves.
        if (IsSavedSummary)
        {
            CurrentScreen = SessionScreen.Saved;
            return;
        }
        if (IsSaveFailed)
        {
            ReturnToReview();
            return;
        }
        if (IsReviewScreen)
        {
            if (await SuspendTimingAsync()) await _navigateAsync("..");
            return;
        }
        if (IsSavedScreen)
        {
            await _navigateAsync("..");
            return;
        }

        if (IsSwapPanelVisible)
        {
            CloseSwapPanel();
            return;
        }

        if (IsExerciseFlow)
        {
            if (!await SuspendTimingAsync()) return;
            Celebration = CelebrationType.None;
            ErrorText = string.Empty;
            IsSessionPaused = false;
            IsPainReportVisible = false;
            CurrentScreen = SessionScreen.ActivityIntro;
            return;
        }

        if (!await SuspendTimingAsync()) return;
        IsTimedActivityRunning = false;
        IsTimedActivityPaused = false;
        IsAbandonConfirmationVisible = false;
        StopTimedActivityDisplay();
        // The page keeps its content until it is gone.
        await _navigateAsync("..");
        SelectedActivity = null;
        CurrentExercise = null;
    }

    /// <summary>Restarts the checkpoint loop for an existing session, under the timing gate so it cannot interleave with a</summary>
    /// checkpoint.</summary>
    private async Task<bool> ResumeTimingAsync(Guid sessionId, int? expectedGeneration = null)
    {
        var timingGeneration = expectedGeneration ?? Volatile.Read(ref _timingGeneration);
        await _timingGate.WaitAsync();
        try
        {
            if (_appSuspended || timingGeneration != Volatile.Read(ref _timingGeneration))
                return false;
            await FlushPendingTimingCheckpointAsync(sessionId);
            if (_appSuspended || timingGeneration != Volatile.Read(ref _timingGeneration))
                return false;
            _pendingResumeOperationId ??= Guid.NewGuid();
            var snapshot = await _session.ResumePlannedTimingAsync(sessionId, _pendingResumeOperationId.Value);
            _pendingResumeOperationId = null;
            _timingIntervalId = snapshot.TimingIntervalId ?? throw new InvalidOperationException("Workout timing could not resume.");
            _confirmedActiveSeconds = snapshot.ConfirmedActiveSeconds;
            if (_appSuspended || timingGeneration != Volatile.Read(ref _timingGeneration))
            {
                // The queued pause must still close the server interval, but no off-screen time is counted.
                _plannedSessionTimer.Reset();
                return false;
            }
            _intervalStartSeconds = _confirmedActiveSeconds;
            _plannedSessionTimer.Restart();
            _timingLoopCancellation?.Cancel();
            _timingLoopCancellation?.Dispose();
            _timingLoopCancellation = new CancellationTokenSource();
            _ = CheckpointTimingLoopAsync(_timingLoopCancellation.Token);
            return true;
        }
        finally { _timingGate.Release(); }
    }

    /// <summary>Sends the measured interval, replaying an earlier unconfirmed one first.</summary>
    internal async Task CheckpointTimingAsync(bool pause)
    {
        await _timingGate.WaitAsync();
        try
        {
            if (_plannedSessionId is not { } sessionId ||
                (_pendingCompletionAtUtc.HasValue && _finishRecovery is not null && _readyRoute?.SessionId == sessionId)) return;
            await FlushPendingTimingCheckpointAsync(sessionId);
            if (_timingIntervalId is not { } intervalId) return;
            var measuredSeconds = (int)_plannedSessionTimer.Elapsed.TotalSeconds;
            _pendingTimingCheckpoint = new PendingTimingCheckpoint(Guid.NewGuid(), intervalId, measuredSeconds, pause);
            await FlushPendingTimingCheckpointAsync(sessionId);
        }
        finally { _timingGate.Release(); }
    }

    /// <summary>Replays the unconfirmed interval; the pending value is only dropped once the server has acknowledged it.</summary>
    private async Task FlushPendingTimingCheckpointAsync(Guid sessionId)
    {
        if (_pendingTimingCheckpoint is not { } pending) return;
        MuscleCuties.UseCases.Features.Workout.ActiveSession.ActiveWorkoutSessionSnapshot snapshot;
        try
        {
            snapshot = await _session.CheckpointPlannedTimingAsync(sessionId, pending.OperationId,
                pending.IntervalId, pending.MeasuredSeconds, pending.Pause);
        }
        catch (WorkoutTimingIntervalExpiredException)
        {
            _pendingTimingCheckpoint = null;
            _timingIntervalId = null;
            _plannedSessionTimer.Reset();
            throw;
        }
        _confirmedActiveSeconds = snapshot.ConfirmedActiveSeconds;
        _timingIntervalId = snapshot.TimingIntervalId;
        _pendingTimingCheckpoint = null;
        if (pending.Pause) _plannedSessionTimer.Reset();
    }

    /// <summary>Sends a checkpoint every fifteen seconds until cancelled.</summary>
    private async Task CheckpointTimingLoopAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(TimingCheckpointIntervalSeconds));
            while (await timer.WaitForNextTickAsync(cancellationToken))
            {
                if (!await KeepTimeAsync(cancellationToken)) return;
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
    }

    /// <summary>One checkpoint of the running clock; false ends the loop. A lost connection leaves the person where
    /// they are: the clock keeps measuring and the next checkpoint repeats the unconfirmed one. When the server no
    /// longer accepts the interval, a new one begins. Only a refusal pauses the workout.</summary>
    internal async Task<bool> KeepTimeAsync(CancellationToken cancellationToken = default)
    {
        var generation = Volatile.Read(ref _timingGeneration);
        try
        {
            if (_timingIntervalId is null && _plannedSessionId is { } sessionId)
                return !await ResumeTimingAsync(sessionId, generation) && !cancellationToken.IsCancellationRequested;
            await CheckpointTimingAsync(pause: false);
            MainThread.BeginInvokeOnMainThread(() =>
            {
                if (ErrorText is "Workout_Session_ConnectionRetry" or "Workout_Session_TimingFailed")
                    ErrorText = string.Empty;
            });
            return true;
        }
        catch (Exception) when (cancellationToken.IsCancellationRequested ||
                                generation != Volatile.Read(ref _timingGeneration))
        {
            return false;
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException)
        {
            MainThread.BeginInvokeOnMainThread(() => ErrorText = "Workout_Session_ConnectionRetry");
            return true;
        }
        catch (WorkoutTimingIntervalExpiredException) when (_timingIntervalId is null)
        {
            return true;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Trace.WriteLine($"[WorkoutSession] Clock stopped ({exception.GetType().Name}).");
            _plannedSessionTimer.Stop();
            MainThread.BeginInvokeOnMainThread(() =>
            {
                var timed = IsTimedActivityScreen;
                if (exception is WorkoutActivityNoLongerSafeException) IsActivityUnsafe = true;
                PausedElapsedText = FormatClock(CurrentTimedElapsedSeconds);
                if (timed) (IsTimedActivityRunning, IsTimedActivityPaused) = (false, true);
                else if (IsExerciseFlow) IsSessionPaused = true;
                ErrorText = exception is WorkoutActivityNoLongerSafeException
                    ? "Workout_Session_ActivityNoLongerSafe" : "Workout_Session_TimingFailed";
            });
            return false;
        }
    }

    /// <summary>Pauses and checkpoints the session; a false result means the checkpoint could not be confirmed, and the</summary>
    /// caller must not navigate away on it.</summary>
    public async Task<bool> SuspendTimingAsync()
    {
        Interlocked.Increment(ref _timingGeneration);
        _timingLoopCancellation?.Cancel();
        StopTimedActivityDisplay();
        PauseActivity();
        try
        {
            await CheckpointTimingAsync(pause: true);
            return true;
        }
        catch (WorkoutTimingIntervalExpiredException)
        {
            ErrorText = "Workout_Session_TimingExpired";
            return true;
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException)
        {
            ErrorText = "Workout_Session_ConnectionRetry";
            return false;
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"[WorkoutSession] Suspend timing failed ({ex.GetType().Name}).");
            ErrorText = "Workout_Session_TimingFailed";
            return false;
        }
    }

    /// <summary>Suspends the running session when the app leaves the foreground, remembering which screen to come back</summary>
    /// to.</summary>
    public async Task SuspendForAppBackgroundAsync()
    {
        _appSuspended = true;
        ++_backgroundTrip;
        var wasTimedActivity = IsTimedActivityScreen;
        var wasExerciseFlow = IsExerciseFlow;
        _leftWhileResting = IsSessionRunning && IsRestTimerRunning;
        var suspend = SuspendTimingAsync();
        _suspending = suspend;
        if ((wasTimedActivity || wasExerciseFlow) && _pendingCompletionAtUtc is null)
        {
            IsTimedActivityRunning = false;
            if (wasTimedActivity)
            {
                // Keep the running surface visible; the user resumes from where they left off.
                IsTimedActivityPaused = true;
                StopTimedActivityDisplay();
                RefreshTimedActivityDisplay();
            }
            else
            {
                // B29: a backgrounded strength session stays on the paused surface with its own Resume.
                PausedElapsedText = FormatClock(CurrentTimedElapsedSeconds);
                // The rest goes on by the clock: its deadline is a moment in time, not measured training.
                IsSessionPaused = true;
            }
        }
        await suspend;
    }

    private int _backgroundTrip;
    private bool _leftWhileResting;
    private Task _suspending = Task.CompletedTask;

    /// <summary>Back in the foreground: shows the rest that is left. A rest that is still running when she returns also
    /// resumes the workout, exactly as a tap on Resume would, so the time away is never counted as training. After a
    /// longer absence the workout stays paused.</summary>
    public async Task ReturnToForegroundAsync()
    {
        AdvanceRestTimer(_restTimerVersion);
        if (!_leftWhileResting) return;
        _leftWhileResting = false;
        if (!IsRestTimerRunning) return;
        var trip = _backgroundTrip;
        await _suspending;
        if (trip != _backgroundTrip || _disposed || IsPainReportVisible || IsAbandonConfirmationVisible) return;
        await ResumeSessionCommand.ExecuteAsync(null);
    }

    /// <summary>Stops the session clock and the current activity's timer without finishing anything.</summary>
    private void PauseActivity()
    {
        _plannedSessionTimer.Stop();
        if (SelectedActivity is not null && _activityTimers.TryGetValue(SelectedActivity, out var timer)) timer.Stop();
    }

    /// <summary>Opens the swap panel and loads the candidates.</summary>
    [RelayCommand]
    private Task OpenSwapPanelAsync()
    {
        SwapEmptyTextKey = "Workout_Swap_NoAlternativesAvailable";
        if (_introSwapTarget is { } introTarget && !IsBusy && !HasCompletedSet(introTarget)) return LoadSwapCandidatesAsync(introTarget);
        return OpenSwapPanelCoreAsync();
    }

    /// <summary>Opens the swap panel for a strength exercise and loads its alternatives, ignoring the request when the</summary>
    /// exercise cannot be changed right now.</summary>
    private async Task OpenSwapPanelCoreAsync()
    {
        if (!CanChangeExercise() || CurrentExercise is not { UsesStrengthMetrics: true } exercise) return;
        _introSwapTarget = null;
        // A completed set stays on the device until the exercise is saved; a swap would drop it silently.
        if (HasCompletedSet(exercise))
        {
            SwapTargetName = exercise.Name;
            SwapCandidates = [];
            IsSwapLoading = false;
            SwapErrorText = "Workout_Swap_AfterCompletedSet";
            IsSwapPanelVisible = true;
            return;
        }
        await LoadSwapCandidatesAsync(exercise);
    }

    private bool HasCompletedSet(WorkoutExerciseItem exercise) =>
        exercise.Sets.Any(set => set.IsCompleted) ||
        (_savedLogs.TryGetValue(exercise.WorkoutDayExerciseId, out var saved) && saved.CompletedSets > 0);

    /// <summary>Loads reviewed alternatives for one exercise into the swap sheet.</summary>
    private async Task LoadSwapCandidatesAsync(WorkoutExerciseItem exercise)
    {
        Celebration = CelebrationType.None;
        var version = ++_swapVersion;
        OnPropertyChanged(nameof(SwapConfirmText));
        SwapErrorText = string.Empty;
        SwapTargetName = exercise.Name;
        var known = KnownSwapCandidates(exercise);
        SwapCandidates = [];
        IsSwapLoading = !known.IsCompletedSuccessfully;
        if (known.IsCompletedSuccessfully) ShowCandidates(known.Result);
        IsSwapPanelVisible = true;
        if (known.IsCompletedSuccessfully) return;
        try
        {
            var candidates = await known;
            if (version == _swapVersion) ShowCandidates(candidates);
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"[WorkoutSession] Load swap candidates failed ({ex.GetType().Name}).");
            if (version == _swapVersion) SwapErrorText = "Ui_Workout_Error_SwapLoad";
        }
        finally
        {
            if (version == _swapVersion) IsSwapLoading = false;
        }

        void ShowCandidates(IReadOnlyList<WorkoutSwapCandidateDto> candidates) =>
                SwapCandidates = new ObservableCollection<ExerciseSwapOption>(candidates.Select(candidate =>
                    new ExerciseSwapOption
                    {
                        ExerciseId = candidate.ExerciseId,
                        PublicExerciseId = candidate.PublicExerciseId,
                        Name = candidate.Name,
                        MuscleMatch = candidate.MuscleMatch,
                        Equipment = RollingWorkoutInspection.FormatEquipment(candidate.Equipment),
                        PrimaryMuscles = RollingWorkoutInspection.FormatMuscleList(candidate.PrimaryMuscles)
                    }));
    }

    // The alternatives of the exercise on screen are read before she asks, so the sheet opens filled.
    private readonly Dictionary<(int Row, int Exercise), Task<IReadOnlyList<WorkoutSwapCandidateDto>>> _swapReads = [];

    private Task<IReadOnlyList<WorkoutSwapCandidateDto>> KnownSwapCandidates(WorkoutExerciseItem exercise)
    {
        var key = (exercise.WorkoutDayExerciseId, exercise.ExerciseId);
        if (!_swapReads.TryGetValue(key, out var reading) || reading.IsFaulted || reading.IsCanceled)
            _swapReads[key] = reading = _session.GetSwapCandidatesAsync(exercise.WorkoutDayExerciseId);
        return reading;
    }

    private async Task PrefetchSwapAsync(int version)
    {
        if (version != _loadVersion || !IsExerciseFlow || CurrentExercise is not { UsesStrengthMetrics: true, IsLogged: false } exercise)
            return;
        await ReadLateAsync(() => KnownSwapCandidates(exercise));
    }

    /// <summary>Selects a swap candidate.</summary>
    [RelayCommand]
    private void SelectSwapCandidate(ExerciseSwapOption? option)
    {
        if (IsBusy || SwapNeedsReload || option is null || !SwapCandidates.Contains(option)) return;
        foreach (var candidate in SwapCandidates) candidate.IsSelected = candidate == option;
        OnPropertyChanged(nameof(CanConfirmSwap));
        OnPropertyChanged(nameof(ShowSwapConfirmHint));
        OnPropertyChanged(nameof(SwapConfirmHint));
    }

    /// <summary>Swaps the exercise for the chosen candidate.</summary>
    [RelayCommand]
    private async Task ConfirmSwapAsync()
    {
        var selected = SwapCandidates.FirstOrDefault(candidate => candidate.IsSelected);
        if (_introSwapTarget is { } introTarget)
        {
            // Before a session, choosing an alternative only previews it; "Use for today" commits.
            if (IsBusy || IsSwapLoading || !IsSwapPanelVisible || selected is null) return;
            ResetSwapPanel();
            await PreviewTodayAsync(RollingAdjustmentKind.SafeSwap, selected, introTarget);
            return;
        }
        if (IsBusy || IsSwapLoading || !IsSwapPanelVisible ||
            (!SwapNeedsReload && selected is null) || CurrentExercise is null) return;
        if (!await SessionOpenedAsync())
        {
            if (IsSwapPanelVisible && HasError) SwapErrorText = ErrorText;
            return;
        }
        if (IsBusy || !IsSwapPanelVisible || CurrentExercise is null) return;
        var version = _loadVersion;
        var workoutDayId = _workoutDayId;
        IsBusy = true;
        SwapErrorText = string.Empty;
        try
        {
            var targetId = CurrentExercise.WorkoutDayExerciseId;
            if (version != _loadVersion) return;
            var sentNow = !SwapNeedsReload;
            if (sentNow)
            {
                // The committed replacement must be reloaded before old metrics can be submitted.
                SwapNeedsReload = true;
                await _session.SwapAsync(new SwapWorkoutExerciseRequest(targetId, selected!.ExerciseId, true));
            }

            var detail = await _session.GetDetailAsync(workoutDayId);
            // Train and Today name the exercises of this workout, so they must read the plan again.
            await NotifyPlanAdjustedAsync();
            if (version != _loadVersion) return;
            var replacement = GetActivities(detail).SelectMany(activity => activity.Exercises)
                .First(exercise => exercise.WorkoutDayExerciseId == targetId);
            if (sentNow && replacement.ExerciseId == CurrentExercise.ExerciseId)
            {
                // The started workout still prescribes the old exercise: say so and keep what she entered.
                SwapNeedsReload = false;
                SwapErrorText = "Workout_Swap_NotApplied";
                return;
            }
            SelectedActivity!.Exercises[CurrentExerciseIndex] = replacement;
            _pinnedRows.Add(targetId);
            _swapReads.Clear(); // The replacement changes what the other rows may use.
            _paintedInputs[targetId] = OtherInputs(replacement);
            if (detail.Exercises.FirstOrDefault(row => row.WorkoutDayExerciseId == targetId) is { } swapped)
                RememberRows(row => row.WorkoutDayExerciseId == targetId ? swapped : row);
            _skippedIds.Remove(targetId);
            _prIds.Remove(targetId);
            _savedLogs.Remove(targetId);
            if (replacement.IsLogged) _savedLogs[targetId] = BuildLogInput(replacement);
            RefreshActivityCards();
            RefreshActivityIntro();
            SetCurrentExercise(CurrentExerciseIndex);
            if (version == _loadVersion) ResetSwapPanel();
        }
        catch (WorkoutSwapRefusedException refused)
        {
            // The server kept the old exercise: nothing to reload, the entered values stay on the same row.
            SwapNeedsReload = false;
            if (version == _loadVersion)
                SwapErrorText = refused.Code switch
                {
                    WorkoutSwapRefusedException.AfterLoggedSetCode => "Workout_Swap_AfterLoggedSet",
                    WorkoutSwapRefusedException.AfterOccurrenceEditCode => "Workout_Swap_AfterOccurrenceEdit",
                    _ => "Ui_Workout_Error_SwapChanged",
                };
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"[WorkoutSession] Confirm swap failed ({ex.GetType().Name}).");
            if (version == _loadVersion)
                SwapErrorText = "Ui_Workout_Error_SwapChanged";
        }
        finally
        {
            if (version == _loadVersion) IsBusy = false;
        }
    }

    /// <summary>Closes the swap panel.</summary>
    [RelayCommand]
    private void CloseSwapPanel()
    {
        if (IsBusy || SwapNeedsReload) return;
        ResetSwapPanel();
    }

    /// <summary>Opens the movement note for editing.</summary>
    [RelayCommand]
    public async Task OpenMovementNoteAsync()
    {
        if (CurrentExercise is not { WorkoutDayExerciseId: > 0 } exercise) return;

        MovementNoteErrorText = string.Empty;
        MovementNoteStatusText = string.Empty;
        IsMovementNoteOpen = true;
        IsMovementNoteBusy = true;
        try
        {
            var noteDto = await _session.GetMovementNoteAsync(exercise.WorkoutDayExerciseId);
            MovementNoteText = noteDto?.Notes ?? string.Empty;
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"[WorkoutSession] Failed to load movement note ({ex.GetType().Name}).");
            MovementNoteErrorText = UiTextCatalog.Get("Workout_Session_NoteSaveFailed");
        }
        finally
        {
            IsMovementNoteBusy = false;
        }
    }

    /// <summary>Opens the note editor in place, or closes it when it is already open.</summary>
    [RelayCommand]
    private void ToggleMovementNote()
    {
        if (IsMovementNoteOpen)
        {
            CloseMovementNote();
            return;
        }

        _ = OpenMovementNoteAsync();
    }

    /// <summary>Saves the movement note.</summary>
    [RelayCommand]
    public async Task SaveMovementNoteAsync()
    {
        if (CurrentExercise is not { WorkoutDayExerciseId: > 0 } exercise || IsMovementNoteBusy)
            return;

        MovementNoteErrorText = string.Empty;
        MovementNoteStatusText = string.Empty;
        IsMovementNoteBusy = true;
        try
        {
            await _session.SaveMovementNoteAsync(new SaveWorkoutMovementNoteRequest(
                exercise.WorkoutDayExerciseId,
                MovementNoteText));

            MovementNoteStatusText = UiTextCatalog.Get("Workout_Session_NoteSaved");
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"[WorkoutSession] Failed to save movement note ({ex.GetType().Name}).");
            MovementNoteErrorText = UiTextCatalog.Get("Workout_Session_NoteSaveFailed");
        }
        finally
        {
            IsMovementNoteBusy = false;
        }
    }

    /// <summary>Clears the movement note.</summary>
    [RelayCommand]
    public async Task ClearMovementNoteAsync()
    {
        MovementNoteText = string.Empty;
        await SaveMovementNoteAsync();
    }

    /// <summary>Closes the movement note.</summary>
    [RelayCommand]
    public void CloseMovementNote()
    {
        IsMovementNoteOpen = false;
        MovementNoteErrorText = string.Empty;
        MovementNoteStatusText = string.Empty;
    }

    /// <summary>Closes the swap panel and clears its candidates, target, errors and notes.</summary>
    private void ResetSwapPanel()
    {
        _introSwapTarget = null;
        ++_swapVersion;
        SwapNeedsReload = false;
        IsSwapPanelVisible = false;
        IsSwapLoading = false;
        SwapCandidates = [];
        SwapTargetName = string.Empty;
        SwapErrorText = string.Empty;
    }

    /// <summary>Rebuilds the activity cards around the same exercise objects, so selections, edits and elapsed time</summary>
    /// survive the refresh.</summary>
    private void RefreshActivityCards()
    {
        // The shared card model has init-only summary fields. Rebuild only its wrapper,
        // preserving exercise objects, edits, selection and elapsed time.
        ActivityCards = new ObservableCollection<WorkoutActivitySectionItem>(ActivityCards.Select(activity =>
        {
            var count = activity.Exercises.Count;
            var skipped = activity.Exercises.Count(exercise => _skippedIds.Contains(exercise.WorkoutDayExerciseId));
            var updated = new WorkoutActivitySectionItem
            {
                OrderIndex = activity.OrderIndex,
                TotalActivities = activity.TotalActivities,
                Tag = activity.Tag,
                Title = activity.Title,
                Subtitle = activity.Subtitle,
                // A timed activity lists no exercises, so its metric is the planned duration.
                MetricText = count == 0
                    ? activity.MetricText
                    : UiTextCatalog.FormatPlural("Workout_Session_ExerciseCount", count),
                SummaryText = skipped > 0
                    ? UiTextCatalog.Format("Workout_Session_SummaryStatusSkippedFormat",
                        activity.Exercises.Count(exercise => exercise.IsLogged), count, skipped)
                    : UiTextCatalog.Format("Workout_Session_SummaryStatusFormat",
                        activity.Exercises.Count(exercise => exercise.IsLogged), count),
                ActivityBackground = activity.ActivityBackground,
                Prescription = activity.Prescription,
                ActivityType = activity.ActivityType,
                ActivityTextColor = activity.ActivityTextColor,
                Exercises = activity.Exercises
            };
            if (_activityTimers.Remove(activity, out var timer)) _activityTimers[updated] = timer;
            if (SelectedActivity == activity) SelectedActivity = updated;
            return updated;
        }));
    }

    /// <summary>Builds the activity list from the session detail and gives every exercise the action that splits its</summary>
    /// superset.</summary>
    private IReadOnlyList<WorkoutActivitySectionItem> GetActivities(WorkoutSessionDetailDto detail)
    {
        var activities = WorkoutSessionPresentationMapper.MapActivities(detail);
        foreach (var exercise in activities.SelectMany(activity => activity.Exercises))
            exercise.SplitSupersetAction = SplitSupersetAsync;
        return activities;
    }

    /// <summary>Splits a superset into its separate exercises, reporting why when the session is not in a state that</summary>
    /// allows it.</summary>
    private async Task SplitSupersetAsync(WorkoutExerciseItem exercise)
    {
        if (!await SessionOpenedAsync()) return;
        if (_plannedSessionId is not { } sessionId || !_sessionCreated || !exercise.SupersetGroupId.HasValue)
        {
            ErrorText = "Workout_Session_SplitSupersetUnavailable";
            return;
        }

        var groupId = exercise.SupersetGroupId.Value;
        try
        {
            IsBusy = true;
            await _session.SplitSupersetAsync(new SplitWorkoutSupersetRequest(
                sessionId, exercise.WorkoutDayExerciseId, groupId));
            foreach (var member in ActivityCards.SelectMany(activity => activity.Exercises)
                         .Where(item => item.SupersetGroupId == groupId))
                member.SupersetGroupId = null;
            RememberRows(row => row.SupersetGroupId == groupId ? row with { SupersetGroupId = null } : row);
            ErrorText = string.Empty;
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"[WorkoutSessionViewModel] Failed to split superset ({ex.GetType().Name}).");
            ErrorText = "Workout_Session_SplitSupersetFailed";
        }
        finally
        {
            IsBusy = false;
        }
    }

    // P11: S42 review workout, S41 save failed, B30 workout saved and B35 saved summary.

    /// <summary>S42 "Save workout" and S41 "Retry save" attempt the one finish for the same session id.</summary>
    [RelayCommand]
    private Task SaveWorkoutAsync() => SaveWorkoutCoreAsync();

    /// <summary>Retries the failed save on S41 with the frozen completion body and the same session id.</summary>
    [RelayCommand]
    private Task RetrySaveAsync() => SaveWorkoutCoreAsync();

    /// <summary>S41 "Review workout": goes back to S42 with every recorded set still listed.</summary>
    [RelayCommand]
    private void ReviewWorkout() => ReturnToReview();

    /// <summary>S42 "Back to Today": leaves the review without saving, keeps the active session resumable and opens
    /// Today.</summary>
    [RelayCommand]
    private async Task BackToTodayAsync()
    {
        if (CompletionInactive || IsBusy) return;
        if (!await SuspendTimingAsync()) return;
        // Pop first, so a session opened from Train does not stay on that tab.
        await _navigateAsync("..");
        await _navigateAsync("//DashboardPage");
    }

    /// <summary>B30 "Done": returns to Today after the confirmed save.</summary>
    [RelayCommand]
    private Task SavedDoneAsync() => CompletionInactive || IsBusy ? Task.CompletedTask : _navigateAsync("..");

    /// <summary>B30 "View summary": opens B35 from the confirmed save without another write.</summary>
    [RelayCommand]
    private void SavedViewSummary()
    {
        if (IsBusy) return;
        BuildSavedSummary();
        CurrentScreen = SessionScreen.SavedSummary;
    }

    /// <summary>B35 "Workout history": opens the saved session in the archive by its exact id.</summary>
    [RelayCommand]
    private async Task OpenSavedHistoryAsync()
    {
        if (IsBusy) return;
        if (_completedSessionId is { } sessionId)
        {
            if (_openHistoryAsync is not null)
            {
                await _openHistoryAsync(sessionId);
                return;
            }
            await _navigateAsync(nameof(WorkoutHistoryPage));
        }
    }

    /// <summary>Opens the inline editor for one recorded set on S42; only one set is edited at a time.</summary>
    [RelayCommand]
    private void BeginReviewSetEdit(ReviewSetItem? item)
    {
        if (item is null || IsBusy || item.IsSaving) return;
        CloseReviewEditors();
        item.IsEditing = true;
        var exercise = ReviewExercises.FirstOrDefault(entry => entry.Sets.Contains(item));
        if (exercise is not null) exercise.EditingSet = item;
        ReviewErrorText = string.Empty;
    }

    /// <summary>Closes one recorded set editor without changing the set.</summary>
    [RelayCommand]
    private void CancelReviewSetEdit(ReviewSetItem? item)
    {
        if (item is null) return;
        item.IsEditing = false;
        var exercise = ReviewExercises.FirstOrDefault(entry => entry.Sets.Contains(item));
        if (exercise is not null && ReferenceEquals(exercise.EditingSet, item)) exercise.EditingSet = null;
        ReviewErrorText = string.Empty;
    }

    /// <summary>Saves a corrected set on S42: re-logs the same exercise on the same active session and refreshes the totals.</summary>
    [RelayCommand]
    private async Task SaveReviewSetEditAsync(ReviewSetItem? item)
    {
        if (item is null || item.IsSaving || IsBusy) return;
        var exercise = ReviewExercises.FirstOrDefault(entry => entry.Sets.Contains(item));
        if (exercise is null) return;
        if (!TryParseReviewSetInputs(item, out var weightKg, out var reps))
        {
            ReviewErrorText = "Workout_Bloom_ReviewEditFailed";
            return;
        }
        if (!RecordedLogs().TryGetValue(exercise.WorkoutDayExerciseId, out var log)) return;
        var existing = log.ObservedSets;
        var records = exercise.Sets.Select((set, index) =>
        {
            var previous = existing is not null && index < existing.Count ? existing[index] : null;
            var load = (decimal)(ReferenceEquals(set, item) ? weightKg : set.WeightKg);
            var count = ReferenceEquals(set, item) ? reps : set.RepsCompleted;
            return previous is null
                ? new ObservedSetRecord(index + 1, count, load)
                : previous with { SetIndex = index + 1, RepsCompleted = count, LoadKg = load };
        }).ToList();
        var updatedLog = log with
        {
            ObservedSets = records,
            CompletedSets = records.Count,
            CompletedReps = (int)Math.Round(records.Average(record => record.RepsCompleted)),
            WeightKg = exercise.UsesWeight ? (float?)records.Max(record => (double)record.LoadKg) : 0f
        };
        item.IsSaving = true;
        try
        {
            await _session.LogAsync(new LogWorkoutSessionRequest(
                _workoutDayId, DateOnly.FromDateTime(DateTime.Today), [updatedLog], _plannedSessionId));
            _savedLogs[exercise.WorkoutDayExerciseId] = updatedLog;
            foreach (var row in ExercisesWithUnsavedSets().Where(row => row.WorkoutDayExerciseId == exercise.WorkoutDayExerciseId))
                row.IsLogged = true;
            RememberLog(updatedLog);
            item.WeightKg = weightKg;
            item.RepsCompleted = reps;
            item.ValueText = FormatReviewSetValue(weightKg, reps, exercise.UsesWeight);
            item.WeightInput = FormatWeightText(weightKg);
            item.RepsInput = reps.ToString(CultureInfo.CurrentCulture);
            item.IsEditing = false;
            exercise.EditingSet = null;
            RefreshReviewExerciseText(exercise);
            RefreshReviewMetrics();
            ReviewErrorText = string.Empty;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Trace.WriteLine($"[WorkoutSession] Review set edit failed ({exception.GetType().Name}).");
            ReviewErrorText = "Workout_Bloom_ReviewEditFailed";
        }
        finally { item.IsSaving = false; }
    }

    /// <summary>Saves the reviewed workout, shows B30 on a confirmed save or S41 on a save that was not acknowledged.</summary>
    private async Task SaveWorkoutCoreAsync()
    {
        if (CompletionInactive || IsBusy) return;
        if (_plannedSessionId is null)
        {
            // A timed activity or a preview open on a summary: the save already happened; return to the plan.
            StopTimedActivityDisplay();
            PauseActivity();
            CloseSwapPanel();
            RefreshActivityCards();
            SelectedActivity = null;
            CurrentExercise = null;
            SummaryEffortText = string.Empty;
            SummaryDistanceText = string.Empty;
            Celebration = CelebrationType.None;
            ErrorText = string.Empty;
            await _navigateAsync("..");
            return;
        }
        if (!await SessionOpenedAsync() || CompletionInactive || IsBusy) return;
        // The server refuses to finish a planned strength day that has no logged exercise, so every way of
        // ending one with nothing logged cancels the session instead of sending a doomed save.
        if (SelectedActivity is { IsTimedActivity: false, Exercises.Count: > 0 } && RecordedLogs().Count == 0 &&
            _pendingCompletionAtUtc is null)
        {
            await ConfirmAbandonPlannedSessionAsync();
            return;
        }
        CaptureElapsedForReview();
        if (!await SaveUnsavedSetsAsync(ExercisesWithUnsavedSets()))
        {
            if (CompletionInactive || _plannedSessionId is null) return;
            if (!await EnsureRollingAccountCurrentAsync())
            {
                ErrorText = "Workout_Session_AccountChanged";
                return;
            }
            ErrorText = "Workout_Session_ConnectionRetry";
            ShowSaveFailedScreen();
            return;
        }
        var saved = await CompletePlannedSessionAsync();
        if (CompletionInactive) return;
        if (saved)
        {
            ShowConfirmedSave();
            return;
        }
        if (_plannedSessionId is not null && IsSaveFailureKey(ErrorText))
            ShowSaveFailedScreen();
    }

    /// <summary>Failure keys that leave the recorded sets on the phone and show S41 instead of just an inline error.</summary>
    private static bool IsSaveFailureKey(string key) => key is "Workout_Session_ConnectionRetry"
        or "Workout_Session_FinishFailed" or "Workout_Session_FinishTimingRejected"
        or "Workout_Session_TimingFailed" or "Ui_Workout_Error_MinimumDuration";

    /// <summary>Fires the one confirmed-save celebration and haptic inside the success callback, then shows B30.</summary>
    private void ShowConfirmedSave()
    {
        if (!_saveCelebrated)
        {
            _saveCelebrated = true;
            ConfirmedSaveCelebrations++;
            ClickHaptic();
            SaveCelebrationRequested?.Invoke(this, EventArgs.Empty);
        }
        CloseReviewEditors();
        BuildSavedSummary();
        CurrentScreen = SessionScreen.Saved;
    }

    /// <summary>Shows S42 with the recorded sets and protects against a double tap while saving.</summary>
    private void ShowReviewScreen()
    {
        ReviewErrorText = string.Empty;
        BuildReviewExercises();
        CurrentScreen = SessionScreen.Review;
    }

    /// <summary>Shows S41 with every recorded set, its count and the retry action.</summary>
    private void ShowSaveFailedScreen()
    {
        CloseReviewEditors();
        BuildReviewExercises();
        CurrentScreen = SessionScreen.SaveFailed;
    }

    /// <summary>Returns from S41 to S42 without dropping a set or the frozen completion body.</summary>
    private void ReturnToReview()
    {
        if (IsBusy) return;
        CloseReviewEditors();
        BuildReviewExercises();
        ReviewErrorText = string.Empty;
        CurrentScreen = SessionScreen.Review;
    }

    /// <summary>Keeps the elapsed session seconds for the review and saved screens before the finish clears them.</summary>
    private void CaptureElapsedForReview()
    {
        // The record keeps the measured active time, so the review shows that and not the time since the start:
        // a phone that was closed for an hour in between trained no hour.
        if (CurrentTimedElapsedSeconds is > 0 and var measured)
            _reviewElapsedSeconds = measured;
        else if (_plannedSessionStartedAtUtc != default && _plannedSessionId is not null)
        {
            var started = DateTime.SpecifyKind(_plannedSessionStartedAtUtc, DateTimeKind.Utc);
            _reviewElapsedSeconds = Math.Max(_reviewElapsedSeconds,
                (int)Math.Max(0, (DateTime.UtcNow - started).TotalSeconds));
        }
    }

    private void CloseReviewEditors()
    {
        foreach (var exercise in ReviewExercises)
        {
            foreach (var set in exercise.Sets) set.IsEditing = false;
            exercise.EditingSet = null;
        }
    }

    private static bool TryParseReviewSetInputs(ReviewSetItem item, out double weightKg, out int reps)
    {
        weightKg = 0;
        reps = 0;
        if (!int.TryParse(item.RepsInput.Trim(), NumberStyles.Integer, CultureInfo.CurrentCulture, out reps) || reps <= 0)
            return false;
        if (!item.UsesWeight) return true;
        var text = item.WeightInput.Trim();
        if (!double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out weightKg) &&
            !double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out weightKg))
            return false;
        return weightKg >= 0;
    }

    /// <summary>Rebuilds the recorded-set lists from the saved logs, so a corrected set shows its new value at once.</summary>
    private void BuildReviewExercises()
    {
        ReviewExercises.Clear();
        if (SelectedActivity is not null)
        {
            var recorded = RecordedLogs();
            foreach (var exercise in SelectedActivity.Exercises)
            {
                if (!recorded.TryGetValue(exercise.WorkoutDayExerciseId, out var log)) continue;
                var entry = new ReviewExerciseItem
                {
                    WorkoutDayExerciseId = exercise.WorkoutDayExerciseId,
                    ExerciseId = exercise.ExerciseId,
                    Name = UiTextCatalog.TranslateRuntimeText(exercise.Name),
                    UsesWeight = exercise.UsesWeight
                };
                if (log.ObservedSets is { Count: > 0 } observed)
                {
                    for (var index = 0; index < observed.Count; index++)
                    {
                        var set = observed[index];
                        entry.Sets.Add(BuildReviewSet(exercise.WorkoutDayExerciseId, index, (double)set.LoadKg,
                            set.RepsCompleted, exercise.UsesWeight));
                    }
                }
                else if (log.CompletedSets > 0)
                {
                    for (var index = 0; index < log.CompletedSets; index++)
                        entry.Sets.Add(BuildReviewSet(exercise.WorkoutDayExerciseId, index, (double)(log.WeightKg ?? 0f),
                            log.CompletedReps, exercise.UsesWeight));
                }
                if (entry.Sets.Count == 0) continue;
                RefreshReviewExerciseText(entry);
                ReviewExercises.Add(entry);
            }
        }
        OnPropertyChanged(nameof(HasReviewExercises));
        RefreshReviewMetrics();
    }

    private static ReviewSetItem BuildReviewSet(int exerciseId, int index, double weightKg, int reps, bool usesWeight) =>
        new()
        {
            WorkoutDayExerciseId = exerciseId,
            SetIndex = index,
            SetNumber = index + 1,
            UsesWeight = usesWeight,
            WeightKg = weightKg,
            RepsCompleted = reps,
            SetLabel = UiTextCatalog.Format("Workout_Bloom_ReviewSetFormat", index + 1),
            ValueText = FormatReviewSetValue(weightKg, reps, usesWeight),
            WeightInput = FormatWeightText(weightKg),
            RepsInput = reps.ToString(CultureInfo.CurrentCulture)
        };

    private static void RefreshReviewExerciseText(ReviewExerciseItem exercise) =>
        exercise.SetsJoinedText = string.Join(" · ", exercise.Sets.Select(set => set.ValueText));

    private void RefreshReviewMetrics()
    {
        var sets = ReviewExercises.Sum(exercise => exercise.Sets.Count);
        var exercises = ReviewExercises.Count;
        ReviewSetsValueText = sets.ToString(CultureInfo.CurrentCulture);
        ReviewExercisesValueText = exercises.ToString(CultureInfo.CurrentCulture);
        ReviewDurationText = FormatReviewDuration(_reviewElapsedSeconds);
        SaveFailedSetsKeptText = UiTextCatalog.FormatPlural("Workout_Bloom_SetsKept", sets);
    }

    // Rounded the way the archive rounds it, so the same workout never reads one minute shorter here.
    private static string FormatReviewDuration(int seconds) => DisplayFormat.CompletedWorkoutDuration(Math.Max(1, seconds));

    private static string FormatWeightText(double weightKg) => weightKg.ToString("0.##", CultureInfo.CurrentCulture);

    private static string FormatReviewSetValue(double weightKg, int reps, bool usesWeight) => usesWeight && weightKg > 0
        ? UiTextCatalog.Format("Workout_Bloom_ReviewSetValueFormat", FormatWeightText(weightKg), reps)
        : UiTextCatalog.FormatPlural("Workout_Session_Reps", reps);

    /// <summary>Fills B30 and B35 from the confirmed save and the recorded sets; never invents a value.</summary>
    private void BuildSavedSummary()
    {
        BuildReviewExercises();
        var seconds = _completedSnapshot?.TotalDurationSeconds is > 0 and var duration ? duration : _reviewElapsedSeconds;
        var sets = _completedSnapshot?.Sets is { Count: > 0 } savedSets
            ? savedSets.Count
            : ReviewExercises.Sum(exercise => exercise.Sets.Count);
        var exercises = ReviewExercises.Count > 0 ? ReviewExercises.Count : _savedLogs.Count;
        SavedMinutesText = DisplayFormat.CompletedWorkoutMinutes(Math.Max(1, seconds));
        SavedExercisesText = exercises.ToString(CultureInfo.CurrentCulture);
        SavedSetsText = sets.ToString(CultureInfo.CurrentCulture);
        ReviewDurationText = FormatReviewDuration(seconds);
        ReviewSetsValueText = sets.ToString(CultureInfo.CurrentCulture);
        ReviewExercisesValueText = exercises.ToString(CultureInfo.CurrentCulture);
        var title = SelectedActivity?.Title ?? DayTitle;
        var titleText = UiTextCatalog.TranslateRuntimeText(string.IsNullOrWhiteSpace(title) ? DayTitle : title);
        var today = DateTime.Today;
        var culture = CultureInfo.CurrentCulture;
        SavedSubtitleText = UiTextCatalog.Format("Workout_Bloom_SavedSubtitleFormat", titleText,
            today.ToString("dddd d MMMM", culture));
        // The page header already carries the workout's name; an activity with its own name adds it to the date.
        var day = today.ToString("dddd d MMMM", culture);
        SavedEyebrowText = (titleText.Equals(UiTextCatalog.TranslateRuntimeText(DayTitle), StringComparison.OrdinalIgnoreCase)
            ? day : $"{titleText} · {day}").ToUpper(culture);
        SavedHeadlineText = exercises > 0
            ? UiTextCatalog.FormatPlural("Workout_Bloom_SummaryDone", exercises)
            : UiTextCatalog.Get("Workout_Bloom_SavedTitle");
        var effort = _completedSnapshot?.RpeRating;
        SavedMetrics = new[]
        {
            WorkoutMetric.Duration(seconds),
            sets > 0 ? new WorkoutMetric(SavedSetsText, ReviewSetsLabel) : null,
            WorkoutMetric.Effort(effort)
        }.OfType<WorkoutMetric>().ToList();
        SavedFeltText = effort switch
        {
            null => string.Empty,
            <= 4 => UiTextCatalog.Get("Workout_Bloom_SummaryFeltLight"),
            <= 7 => UiTextCatalog.Get("Workout_Bloom_SummaryFeltModerate"),
            _ => UiTextCatalog.Get("Workout_Bloom_SummaryFeltHard")
        };
        SaveFailedContextText = SelectedActivity is { } activity
            ? string.Join(" · ", new[]
                {
                    UiTextCatalog.TranslateRuntimeText(activity.Title),
                    UiTextCatalog.TranslateRuntimeText(activity.Exercises.FirstOrDefault(exercise => exercise.IsLogged)
                        ?.Name ?? activity.Exercises.FirstOrDefault()?.Name ?? string.Empty)
                }.Where(part => !string.IsNullOrWhiteSpace(part)))
            : titleText;
    }

    /// <summary>Decides how big a celebration the logged set earned, by comparing its weight with the previous session's.</summary>
    /// A first log with no history earns the first-time celebration rather than a record.</summary>
    private CelebrationType GetCelebration(WorkoutExerciseItem exercise, WorkoutExerciseLogDto log)
    {
        var previous = Regex.Match(exercise.PreviousText, @"(\d+(?:[.,]\d+)?)\s*kg", RegexOptions.IgnoreCase);
        var previousWeight = previous.Success ? ParseOptionalFloat(previous.Groups[1].Value) :
            exercise.PreviousText.Contains("bodyweight", StringComparison.OrdinalIgnoreCase) ? 0f : null;
        // Updating a log cannot repeatedly celebrate the same weight.
        if (_savedLogs.TryGetValue(exercise.WorkoutDayExerciseId, out var saved))
            previousWeight = Math.Max(previousWeight ?? 0, saved.WeightKg ?? 0);
        if (exercise.UsesStrengthMetrics && exercise.UsesWeight && previousWeight.HasValue &&
            log.WeightKg > previousWeight)
            return CelebrationType.BigPR;
        if (!exercise.IsLogged && (string.IsNullOrWhiteSpace(exercise.PreviousText) ||
                                   exercise.PreviousText.Equals("No previous log", StringComparison.OrdinalIgnoreCase)))
            return CelebrationType.MediumFirstTime;
        return CelebrationType.SmallCheckmark;
    }

    /// <summary>Watches the rows of the exercise now on screen so a shown hint is re-checked on every keystroke.</summary>
    partial void OnCurrentExerciseChanged(WorkoutExerciseItem? value)
    {
        // A hint belongs to the exercise that raised it: a jump to another exercise must not leave it on screen.
        if (_inputValidationKey is not null)
            ErrorText = string.Empty;
        if (_watchedExercise is not null)
            _watchedExercise.InputsChanged -= OnExerciseInputsChanged;
        _watchedExercise = value;
        if (_watchedExercise is not null)
            _watchedExercise.InputsChanged += OnExerciseInputsChanged;
        _zeroWeightAskedFor = null;
        IsSetTableOpen = false;
        NotifyLiveBloom();
    }

    /// <summary>Raises the B10/B29 presentation properties after a movement, screen or pause change.</summary>
    private void NotifyLiveBloom()
    {
        NotifyLiveSets();
        OnPropertyChanged(nameof(LiveFocusPrimary));
        OnPropertyChanged(nameof(LiveFocusSecondary));
        OnPropertyChanged(nameof(HasLiveFocus));
        OnPropertyChanged(nameof(LiveFocusPrimaryText));
        OnPropertyChanged(nameof(LiveFocusText));
        OnPropertyChanged(nameof(HasLiveFocusSecondary));
        OnPropertyChanged(nameof(HasLiveLastTime));
        OnPropertyChanged(nameof(LiveLastTimeText));
        OnPropertyChanged(nameof(PausedPositionText));
        OnPropertyChanged(nameof(HasPainReports));
        OnPropertyChanged(nameof(PainSkippedText));
        OnPropertyChanged(nameof(HasPainSkippedText));
        ApplyLiveArt();
    }

    /// <summary>Resolves the current exercise's own still and loop for the live set card; the UI layer owns the files.</summary>
    partial void ApplyLiveArt();

    /// <summary>One short haptic on set logged, pain tap and stop tap only. Never throws on a simulator.</summary>
    private void ClickHaptic()
    {
        try { _haptics?.Perform(HapticFeedbackType.Click); }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Trace.WriteLine($"[WorkoutSession] Haptic feedback unavailable ({ex.GetType().Name}).");
        }
    }

    private int CountLoggedSets() => RecordedLogs().Values.Sum(log => Math.Max(0, log.CompletedSets));

    private int CurrentSetNumber() => CurrentSet is { } set ? SetNumber(set) : 1;

    private static int SetNumber(ExerciseSetInputItem set) =>
        Math.Max(1, set.DisplaySetNumber > 0 ? set.DisplaySetNumber : set.SetNumber);

    /// <summary>The next exercise with something to do: after the current one first, then from the beginning, so no
    /// unvisited exercise is finished silently.</summary>
    private WorkoutExerciseItem? NextPendingExercise() => SelectedActivity is not { } activity ? null
        : activity.Exercises.Skip(CurrentExerciseIndex + 1).Concat(activity.Exercises.Take(CurrentExerciseIndex))
            .FirstOrDefault(IsPending);

    private (string Primary, string Secondary) FocusParts()
    {
        if (CurrentExercise is not { } exercise || string.IsNullOrWhiteSpace(exercise.TargetMuscleText))
            return (string.Empty, string.Empty);
        var parts = exercise.TargetMuscleText
            .Split([',', ';', '|'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(part => RollingWorkoutInspection.InspectionLabel("Muscle", part))
            .Where(text => !string.IsNullOrWhiteSpace(text))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        return parts.Count == 0
            ? (string.Empty, string.Empty)
            : (string.Join(", ", parts.Take(2)), parts.Count > 2 ? string.Join(", ", parts.Skip(2)) : string.Empty);
    }

    /// <summary>Clears a hint once the rows satisfy the pre-save check, without waiting for the field to lose focus.
    /// It never swaps in a new complaint while the caret is still in the field: fixing one value cannot announce a
    /// different one that the person has not reached yet.</summary>
    private void OnExerciseInputsChanged(object? sender, EventArgs e)
    {
        if (CurrentExercise is not { } exercise || !ReferenceEquals(sender, exercise)) return;
        _ = SaveDraftAsync();
        if (ExerciseProgress.ElementAtOrDefault(CurrentExerciseIndex) is { } dot && dot.IsLogged != exercise.IsLogged)
            RefreshProgress();
        NotifyLiveSets();
        // The question about a missing weight is settled by a weight, never by another change in the row.
        var lacksWeight = CurrentSet is { } set && LacksWeight(exercise, set);
        if (!lacksWeight) _zeroWeightAskedFor = null;
        if (_inputValidationKey is null || (_zeroWeightAskedFor is not null && lacksWeight)) return;
        if (NextTapMessage(exercise) is null)
            ErrorText = string.Empty;
    }

    /// <summary>The key the pre-save check last put on screen. One owner: the check below sets it, any other message
    /// releases it, and the live re-check clears only while it is set, so a new rule cannot clear on the wrong key.</summary>
    private string? _inputValidationKey;

    /// <summary>Keeps the key in step with the message on screen. A request error, or clearing, releases it.</summary>
    partial void OnErrorTextChanged(string value)
    {
        if (!string.Equals(value, _inputValidationKey, StringComparison.Ordinal))
            _inputValidationKey = null;
        OnPropertyChanged(nameof(HasInlineError));
        OnPropertyChanged(nameof(InputValidationText));
        OnPropertyChanged(nameof(HasInputValidationMessage));
        OnPropertyChanged(nameof(ShowsInputHint));
    }

    /// <summary>The pre-save input message for the exercise, or null when its values can be saved. One list feeds both
    /// the save gate and the live re-check, so a new rule cannot clear on the wrong key.</summary>
    private string? InputValidationMessage(WorkoutExerciseItem exercise, ExerciseSetInputItem? completing = null)
    {
        // Check exactly the rows BuildLogInput sends, with the set this tap completes. Rows that were not
        // done must not block a set that was.
        var enteredSets = WorkingSetsToSave(exercise, completing);
        var missingReps = enteredSets.Any(set => !set.HasEnteredReps);
        if (exercise.IsUnilateral && (enteredSets.Length == 0 || missingReps))
            return "Workout_Session_SideRepsRequired";
        if (exercise.UsesStrengthMetrics && (missingReps || ParsePositiveInt(exercise.LoggedSetsText) == 0 ||
                                             ParsePositiveInt(exercise.LoggedRepsText) == 0))
            return "Ui_Workout_Error_SetsReps";
        // Once this exercise has a saved breakdown, untouched plan rows cannot replace it as an aggregate.
        if (enteredSets.Length == 0 && _savedLogs.TryGetValue(exercise.WorkoutDayExerciseId, out var saved) &&
            saved.ObservedSets is { Count: > 0 })
            return "Workout_Session_EditWorkingSet";
        if (exercise.UsesStrengthMetrics && exercise.UsesWeight &&
            (enteredSets.Any(set => set.HasInvalidWeight) ||
             !WorkoutWeightEntryRule.IsAcceptable(exercise.ResolveEnteredWeight())))
            return "Ui_Workout_Error_Weight";
        if (exercise.UsesDurationMetric && ParseDurationSeconds(exercise.LoggedDurationMinutesText) is null)
            return "Ui_Workout_Error_Duration";
        if ((exercise.UsesDistanceMetric && InvalidOptionalFloat(exercise.LoggedDistanceKmText)) ||
            (exercise.UsesHeartRateMetric && InvalidOptionalInt(exercise.LoggedHeartRateText)) ||
            (exercise.UsesPowerMetric && InvalidOptionalInt(exercise.LoggedPowerWattsText)) ||
            (exercise.UsesCadenceMetric && InvalidOptionalInt(exercise.LoggedCadenceRpmText)) ||
            (exercise.UsesPaceMetric && !string.IsNullOrWhiteSpace(exercise.LoggedPaceText) &&
             ParsePace(exercise.LoggedPaceText) is null) ||
            (exercise.UsesEffortMetric && !string.IsNullOrWhiteSpace(exercise.LoggedEffortText) &&
             ParsePositiveInt(exercise.LoggedEffortText) is not (>= 1 and <= 10)))
            return "Workout_Session_OptionalMetricsError";
        return null;
    }

    /// <summary>Checks the entered sets before saving, requiring reps on both sides of a unilateral exercise and a usable</summary>
    /// weight wherever one was typed.</summary>
    private bool ValidateInputs(WorkoutExerciseItem exercise)
    {
        if (NextTapMessage(exercise) is { } message)
        {
            ShowInputHint(message);
            // With no set left on the cards, the row to correct is in the table.
            if (ActiveSet is null) IsSetTableOpen = true;
        }
        return !HasError;
    }

    /// <summary>True when a value was typed but cannot be read as a number.</summary>
    private static bool InvalidOptionalFloat(string value)
    {
        return !string.IsNullOrWhiteSpace(value) && ParseOptionalFloat(value) is null;
    }

    /// <summary>True when a value was typed but is not a positive whole number.</summary>
    private static bool InvalidOptionalInt(string value)
    {
        return !string.IsNullOrWhiteSpace(value) && ParsePositiveInt(value) == 0;
    }

    /// <summary>The value when it is a positive whole number, otherwise zero.</summary>
    private static int ParsePositiveInt(string? value)
    {
        return int.TryParse(value, out var parsed) && parsed > 0 ? parsed : 0;
    }

    /// <summary>The parsed count when it is positive, otherwise null so an empty field stays empty.</summary>
    private static int? ParseOptionalInt(string? value)
    {
        return ParsePositiveInt(value) is > 0 and var parsed ? parsed : null;
    }

    /// <summary>A finite non-negative number read in the user's culture first and invariant culture second; anything else is</summary>
    /// null.</summary>
    private static float? ParseOptionalFloat(string? value)
    {
        const NumberStyles styles = NumberStyles.Float | NumberStyles.AllowThousands;
        if ((float.TryParse(value, styles, CultureInfo.CurrentCulture, out var parsed) ||
             float.TryParse(value, styles, CultureInfo.InvariantCulture, out parsed)) &&
            float.IsFinite(parsed) && parsed >= 0)
            return parsed;
        return null;
    }

    /// <summary>Minutes entered as seconds, never rounding down to zero.</summary>
    private static int? ParseDurationSeconds(string? value)
    {
        return ParseOptionalFloat(value) is > 0 and var minutes && minutes * 60d <= int.MaxValue
            ? Math.Max(1, (int)Math.Round(minutes * 60d))
            : null;
    }

    /// <summary>A mm:ss pace as seconds, falling back to reading the value as minutes when it has no colon.</summary>
    private static int? ParsePace(string? value)
    {
        var parts = value?.Split(':', StringSplitOptions.TrimEntries);
        if (parts is { Length: 2 })
            return int.TryParse(parts[0], out var minutes) && minutes >= 0 && minutes <= int.MaxValue / 60 - 1 &&
                   int.TryParse(parts[1], out var seconds) && seconds is >= 0 and < 60 && minutes * 60 + seconds > 0
                ? minutes * 60 + seconds
                : null;
        return ParseDurationSeconds(value);
    }

    /// <summary>Builds the exercise replacement, retaining aggregate-only logs when there are no observations.</summary>
    private static WorkoutExerciseLogDto BuildLogInput(WorkoutExerciseItem item)
    {
        var workingSets = WorkingSetsToSave(item);
        // Planned values done as written are sent as a count. As soon as one set differs, or some were not done, the
        // sets are named one by one.
        var namesSets = workingSets.Any(set => set.IsObserved || set.WasEdited) ||
            workingSets.Length < item.Sets.Count(set => !set.IsWarmup);
        var observedSets = ObservedSetInputMapping.Build(
            item.UsesStrengthMetrics && workingSets.Length > 0 && namesSets,
            workingSets.Select(set => new EditableObservedSet(
                set.SetNumber,
                set.EffectiveReps,
                !item.UsesWeight ? 0m : set.EnteredWeightKg
                    ?? (decimal)(item.ResolveEnteredWeight() ?? set.WeightKg),
                set.Rir is >= 0 and <= 10 ? (int)Math.Round(set.Rir.Value) : null,
                set.TechniqueAcceptable,
                set.IsWarmup,
                set.LeftSideReps,
                set.RightSideReps)));
        var completedSets = observedSets is { Count: > 0 }
            ? observedSets.Count
            : item.UsesStrengthMetrics ? ParsePositiveInt(item.LoggedSetsText) : 0;
        var completedReps = observedSets is { Count: > 0 }
            ? (int)Math.Round(observedSets.Average(set => set.RepsCompleted))
            : item.UsesStrengthMetrics ? ParsePositiveInt(item.LoggedRepsText) : 0;
        var completedWeight = observedSets is { Count: > 0 }
            ? (float?)observedSets.Max(set => set.LoadKg)
            : item.UsesStrengthMetrics && item.UsesWeight ? (float?)item.ResolveEnteredWeight() : 0f;

        return new WorkoutExerciseLogDto(
            item.WorkoutDayExerciseId, item.ExerciseId,
            completedSets, completedReps, completedWeight,
            item.UsesDurationMetric ? ParseDurationSeconds(item.LoggedDurationMinutesText) : null,
            item.UsesDistanceMetric ? ParseOptionalFloat(item.LoggedDistanceKmText) : null,
            item.UsesHeartRateMetric ? ParseOptionalInt(item.LoggedHeartRateText) : null,
            item.UsesPaceMetric ? ParsePace(item.LoggedPaceText) : null,
            item.UsesPowerMetric ? ParseOptionalInt(item.LoggedPowerWattsText) : null,
            item.UsesCadenceMetric ? ParseOptionalInt(item.LoggedCadenceRpmText) : null,
            item.UsesEffortMetric && ParsePositiveInt(item.LoggedEffortText) is >= 1 and <= 10 and var effort
                ? effort
                : null,
            ObservedSets: observedSets);
    }
}
