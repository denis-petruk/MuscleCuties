using MuscleCuties.UI.Models.UI.Common;
using MuscleCuties.UI.Models.UI.Workout;
using MuscleCuties.UI.Services.Navigation;
using MuscleCuties.UI.ViewModels.Common;
using MuscleCuties.UI.ViewModels.Workout;
using MuscleCuties.UseCases.Features.Caching;
using MuscleCuties.UseCases.Features.Profile.PersonalInfo.Contracts;
using MuscleCuties.UseCases.Features.Profile.WorkoutPreferences;
using MuscleCuties.UseCases.Features.Workout.Contracts;
using MuscleCuties.UseCases.Features.Workout.Planning;
using MuscleCuties.UseCases.Features.Workout.Planning.Contracts;

namespace MuscleCuties.UI.ViewModels.Profile;

/// <summary>The workout preferences page: activities, equipment and what the home or gym has, training weekdays and</summary>
/// excluded exercises — the inputs the plan generator reads.</summary>
/// <summary>The saved copy of the workout preferences page: the stored preferences and the training level they use.</summary>
public sealed record ProfileWorkoutPreferencesSnapshot(WorkoutPreferencesDto? Preferences, int? TrainingExperienceLevel);

public partial class ProfileWorkoutPreferencesViewModel : ObservableObject, IPageLoadAware
{
    public const string OnboardingWeekdaysContextKey = "onboarding-workout-weekdays";
    private const string FullGymEquipmentValue = "FullGym";
    private const string HomeDumbbellsBandsEquipmentValue = "HomeDumbbellsBands";
    private const string BodyweightEquipmentValue = "Bodyweight";

    private readonly Func<Task> _navigateAfterSaveAsync;
    private readonly Func<RollingFuturePreferenceDto, CancellationToken, Task<RollingPlanChangeResult?>>?
        _saveFuturePreferenceAsync;
    private readonly IProfileWorkoutPreferencesUseCase _useCase;
    private readonly INavigationContextService? _navigationContext;
    private readonly IProfilePersonalInfoUseCase? _personalInfo;
    private int? _trainingExperienceLevel;
    internal const string StyleNeedsHistoryKey = "Workout_Generation_StyleNeedsHistory";
    internal const string DraftPreferencesContextKey = "workout-planning-draft-preferences";
    private readonly GetReviewedExerciseExclusionCatalogV020UseCase _exerciseExclusionCatalog;
    private readonly Func<ReadyWorkoutState?>? _readyWorkout;
    private Dictionary<int, int> _savedActivitySessionDurationsMinutes = new();
    private int? _generalStrengthDurationDraft;
    private int _strengthSessionDurationMinutes =
        WorkoutPreferencesConstraints.DefaultSessionDurationMinutes(WorkoutActivityDto.GeneralStrength) ??
        WorkoutPreferencesConstraints.DefaultActivitySessionDurationMinutes;
    private string _savedPreferencesSnapshot = string.Empty;
    private bool _hasLoadedPreferences;
    /// <summary>True when this visit is a step towards a plan, so the way on stays even with nothing changed.</summary>
    private bool _leadsToPlanSetup;
    private readonly CachedScreen<ProfileWorkoutPreferencesSnapshot>? _snapshot;
    private readonly Func<CancellationToken, Task<Guid?>>? _accountIdProvider;
    private ScreenScope? _scope;
    private WorkoutPreferencesDto? _pendingLoadPreferences;
    private int[]? _pendingOnboardingWeekdays;

    [ObservableProperty] private bool _isBusy;
    /// <summary>True only while a save runs; a refresh behind the form never shows it.</summary>
    [ObservableProperty] private bool _isSaving;
    [ObservableProperty] private bool _isLoadingData;
    [ObservableProperty] private bool _isLoadError;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SaveActionText))]
    private bool _isPlanSetupNavigationPending;
    [ObservableProperty] private SelectionOption<string>? _selectedEquipmentOption;
    [ObservableProperty] private bool _gluteFocus;
    [ObservableProperty] private bool _hasDumbbells = true;
    [ObservableProperty] private bool _hasBands = true;
    [ObservableProperty] private bool _hasConfirmedBandAnchor;
    [ObservableProperty] private bool _hasSliders;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsStatusError))]
    private string _statusMessage = string.Empty;

    /// <summary>Messages on this footer explain why preferences or setup could not continue.</summary>
    public bool IsStatusError => !string.IsNullOrWhiteSpace(StatusMessage);
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFutureEffectMessage))]
    private string _futureEffectMessage = string.Empty;

    /// <summary>True while this account has no plan yet, so the page builds the first week.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SaveActionText), nameof(ShowsFirstSetup))]
    private bool _isFirstSetup;

    /// <summary>True once the first plan was built here; the button then returns to it.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SaveActionText), nameof(ShowsFirstSetup))]
    private bool _isFirstPlanReady;

    /// <summary>What the server found to change; null when it named nothing.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FirstSetupTitle), nameof(FirstSetupBody), nameof(FirstSetupOptions),
        nameof(HasFirstSetupOptions))]
    private RollingPlanSetupDto? _firstSetup;

    public bool ShowsFirstSetup => IsFirstSetup && !IsFirstPlanReady;
    public string FirstSetupTitle => UiTextCatalog.Get(FirstSetupCopy.TitleKey(FirstSetup));
    public string FirstSetupBody => UiTextCatalog.Get(FirstSetupCopy.BodyKey(FirstSetup));
    /// <summary>The checked changes, each applied and saved with one tap.</summary>
    public IReadOnlyList<FirstSetupOption> FirstSetupOptions => FirstSetupCopy.Options(FirstSetup);
    public bool HasFirstSetupOptions => FirstSetupOptions.Count > 0;

    /// <summary>True from the moment the answers are saved until the plan has taken them, so a plan that could not be
    /// reached can be tried again.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsSaveAction), nameof(ShowsFooter))]
    private bool _isPlanUpdateDue;

    /// <summary>True when the button leads somewhere: a change to pass on, a plan still to build or one just built.
    /// With a plan in place and nothing changed the page is only read.</summary>
    public bool ShowsSaveAction => IsSaving || _hasLoadedPreferences &&
        (HasUnsavedChanges || IsPlanUpdateDue || IsFirstSetup || IsFirstPlanReady || _leadsToPlanSetup);

    /// <summary>The footer holds the button and the answers of a save.</summary>
    public bool ShowsFooter => ShowsSaveAction || IsStatusError || HasFutureEffectMessage;

    /// <summary>True when the next effect of a saved future preference is shown.</summary>
    public bool HasFutureEffectMessage => !string.IsNullOrWhiteSpace(FutureEffectMessage);
    [ObservableProperty] private ObservableCollection<WorkoutActivityOptionItem> _workoutActivityOptions = new();
    [ObservableProperty] private ObservableCollection<WorkoutWeekdayOptionItem> _availableWeekdays = new();
    [ObservableProperty] private ObservableCollection<WorkoutExerciseExclusionOptionItem> _exerciseExclusionOptions = new();
    [ObservableProperty] private string _exerciseExclusionSearchText = string.Empty;
    [ObservableProperty] private bool _isExerciseExclusionCatalogLoaded;

    /// <summary>Takes the preferences use case and the navigation callbacks.</summary>
    public ProfileWorkoutPreferencesViewModel(
        IProfileWorkoutPreferencesUseCase useCase,
        GetReviewedExerciseExclusionCatalogV020UseCase exerciseExclusionCatalog,
        Func<Task> navigateBackAsync,
        Func<Task> navigateAfterSaveAsync,
        INavigationContextService? navigationContext = null,
        IProfilePersonalInfoUseCase? personalInfo = null,
        Func<RollingFuturePreferenceDto, CancellationToken, Task<RollingPlanChangeResult?>>? saveFuturePreferenceAsync = null,
        ILocalCacheService? snapshotCache = null,
        TimeProvider? timeProvider = null,
        Func<CancellationToken, Task<Guid?>>? accountIdProvider = null,
        Func<ReadyWorkoutState?>? readyWorkout = null)
    {
        _readyWorkout = readyWorkout;
        _accountIdProvider = accountIdProvider;
        _snapshot = snapshotCache is null
            ? null
            : new CachedScreen<ProfileWorkoutPreferencesSnapshot>(snapshotCache, timeProvider ?? TimeProvider.System,
                "profile-workout-preferences", schemaVersion: 1);
        _saveFuturePreferenceAsync = saveFuturePreferenceAsync;
        _useCase = useCase;
        _personalInfo = personalInfo;
        _navigationContext = navigationContext;
        _exerciseExclusionCatalog = exerciseExclusionCatalog;
        _navigateAfterSaveAsync = navigateAfterSaveAsync;
        BackCommand = new AsyncRelayCommand(navigateBackAsync);
        LoadDataCommand = new AsyncRelayCommand(LoadDataAsync);
        SaveCommand = new AsyncRelayCommand(SaveAsync);
        ToggleWorkoutActivityCommand = new RelayCommand<WorkoutActivityOptionItem>(ToggleWorkoutActivity);
        ToggleWeekdayCommand = new RelayCommand<WorkoutWeekdayOptionItem>(ToggleWeekday);
        SwitchToGeneralStrengthCommand = new RelayCommand(SwitchToGeneralStrength);
        ToggleDumbbellsCommand = new RelayCommand(() => HasDumbbells = !HasDumbbells);
        ToggleBandsCommand = new RelayCommand(() => HasBands = !HasBands);
        ToggleBandAnchorCommand = new RelayCommand(() => HasConfirmedBandAnchor = !HasConfirmedBandAnchor);
        ToggleSlidersCommand = new RelayCommand(() => HasSliders = !HasSliders);
        ToggleGluteFocusCommand = new RelayCommand(() => GluteFocus = !GluteFocus);
        WorkoutActivityOptions = ProfileWorkoutActivityOptions.Build(new HashSet<WorkoutActivityDto>());
        AvailableWeekdays = new ObservableCollection<WorkoutWeekdayOptionItem>(CreateWeekdays()
            .Select(day => new WorkoutWeekdayOptionItem(day)));
        SelectedEquipmentOption = EquipmentOptions.First(option => option.Value == FullGymEquipmentValue);
    }


    private static readonly SelectionOption<string> BodyweightEquipmentOption =
        new(BodyweightEquipmentValue, "Profile_WorkoutPrefs_EquipmentBodyweight");

    /// <summary>
    /// Gate 60: All approved equipment profiles including bodyweight-only and explicit home hardware capabilities are offered.
    /// </summary>
    [ObservableProperty]
    private IReadOnlyList<SelectionOption<string>> _equipmentOptions = OfferedEquipmentOptions(null);

    /// <summary>The equipment options the saved level allows.</summary>
    internal static IReadOnlyList<SelectionOption<string>> OfferedEquipmentOptions(string? savedEquipmentLevel) =>
    [
        new(FullGymEquipmentValue, "Profile_WorkoutPrefs_EquipmentFullGym"),
        new(HomeDumbbellsBandsEquipmentValue, "Profile_WorkoutPrefs_EquipmentHome"),
        BodyweightEquipmentOption
    ];

    /// <summary>The extra gear toggles only apply to the home option, so they are hidden for a gym or bodyweight setup.</summary>
    public bool ShowHomeEquipmentCapabilities =>
        string.Equals(SelectedEquipmentOption?.Value, HomeDumbbellsBandsEquipmentValue, StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether a full gym was chosen, which decides what still has to be confirmed below.</summary>
    public bool IsFullGymEquipment =>
        string.Equals(SelectedEquipmentOption?.Value, FullGymEquipmentValue, StringComparison.OrdinalIgnoreCase);

    // A full gym includes bands, but the anchor is never inferred: the user must confirm it here
    // just as a home user does. Hiding this for FullGym made the planner's anchor requirement
    // impossible to satisfy.
    /// <summary>A full gym includes bands, but the anchor is never inferred: the confirmation is shown there too, because a</summary>
    /// planner that needs an anchor cannot proceed without one.</summary>
    public bool ShowBandAnchorConfirmation => IsFullGymEquipment || (ShowHomeEquipmentCapabilities && HasBands);

    /// <summary>C1/OD-7: a saved strength style that is no longer offered for this profile.</summary>
    public bool HasIneligibleSavedStyle =>
        WorkoutActivityOptions.Any(option => option.IsSelected && option.HasUnavailableReason);

    /// <summary>Switches the focus back to general strength.</summary>
    public RelayCommand SwitchToGeneralStrengthCommand { get; }
    /// <summary>Toggles the dumbbell equipment.</summary>
    public RelayCommand ToggleDumbbellsCommand { get; }
    /// <summary>Toggles the band equipment.</summary>
    public RelayCommand ToggleBandsCommand { get; }
    /// <summary>Toggles the band anchor.</summary>
    public RelayCommand ToggleBandAnchorCommand { get; }
    /// <summary>Toggles the sliders.</summary>
    public RelayCommand ToggleSlidersCommand { get; }
    /// <summary>Toggles the glute focus.</summary>
    public RelayCommand ToggleGluteFocusCommand { get; }

    /// <summary>The activities grouped into the picker's sections.</summary>
    public IReadOnlyList<WorkoutActivityGroupSection> GroupedWorkoutActivityOptions =>
        ProfileWorkoutActivityOptions.BuildGroups(WorkoutActivityOptions);

    /// <summary>Whether the current choices include the general-strength preference.</summary>
    public bool HasGeneralStrength => WorkoutActivityOptions.Any(option =>
        option.IsSelected && option.ActivityType == WorkoutActivityDto.GeneralStrength);

    /// <summary>The already supported duration choices for general strength.</summary>
    public IReadOnlyList<SelectionOption<int>> GeneralStrengthDurationOptions { get; private set; } = [];

    /// <summary>Duration to include in the next explicit preferences save; changing it does not apply a plan.</summary>
    public SelectionOption<int>? SelectedGeneralStrengthDuration
    {
        get => GeneralStrengthDurationOptions.FirstOrDefault(option =>
            option.Value == ResolveSessionDurationMinutes(WorkoutActivityDto.GeneralStrength));
        set
        {
            if (IsBusy || !HasGeneralStrength || value is null ||
                !WorkoutPreferencesConstraints.IsValidSessionDuration(WorkoutActivityDto.GeneralStrength, value.Value) ||
                value.Value == ResolveSessionDurationMinutes(WorkoutActivityDto.GeneralStrength))
                return;

            _generalStrengthDurationDraft = value.Value;
            StatusMessage = string.Empty;
            OnPropertyChanged(nameof(SelectedGeneralStrengthDuration));
            OnPropertyChanged(nameof(HasUnsavedChanges));
        }
    }

    /// <summary>How many training days are chosen, shown next to the weekday row.</summary>
    public int SelectedWeekdayCount => AvailableWeekdays.Count(day => day.IsSelected);
    /// <summary>Localized live summary of the selected training days; the days off are implied.</summary>
    public string WeekdaySummaryText => !_hasLoadedPreferences ? "\u00A0" :
        UiTextCatalog.FormatPlural("Profile_WorkoutPrefs_TrainingDaysSummary", SelectedWeekdayCount);
    /// <summary>True while the page loads.</summary>
    public bool IsPageLoading => IsLoadingData;
    /// <inheritdoc />
    public bool IsContentPending => !_hasLoadedPreferences;
    /// <summary>Compares the current inputs with the snapshot taken when they were loaded or saved, so a change and its undo</summary>
    /// read correctly.</summary>
    public bool HasUnsavedChanges => _hasLoadedPreferences &&
        !string.Equals(_savedPreferencesSnapshot, CapturePreferencesSnapshot(), StringComparison.Ordinal);
    /// <summary>True when the exclusion search has text.</summary>
    public bool HasExerciseExclusionQuery => !string.IsNullOrWhiteSpace(ExerciseExclusionSearchText);
    /// <summary>True when the search matched no exercises.</summary>
    public bool HasNoExerciseExclusionMatches => IsExerciseExclusionCatalogLoaded && HasExerciseExclusionQuery &&
        FilteredExerciseExclusionOptions.Count == 0;
    /// <summary>The search results, listing only exercises not already excluded so the list never offers a duplicate.</summary>
    public IReadOnlyList<WorkoutExerciseExclusionOptionItem> FilteredExerciseExclusionOptions =>
        !HasExerciseExclusionQuery
            ? []
            : ExerciseExclusionOptions.Where(option =>
                    !option.IsSelected && option.Name.Contains(ExerciseExclusionSearchText.Trim(), StringComparison.CurrentCultureIgnoreCase))
                .ToArray();
    /// <summary>The exercises currently kept out of generated plans.</summary>
    public IReadOnlyList<WorkoutExerciseExclusionOptionItem> SelectedExerciseExclusions =>
        ExerciseExclusionOptions.Where(option => option.IsSelected).ToArray();
    /// <summary>True when the preferences can be saved.</summary>
    public bool CanSave => !IsBusy && IsExerciseExclusionCatalogLoaded;
    /// <summary>The button says what it will do: continue to the plan setup when there are changes to save, otherwise just</summary>
    /// open it.</summary>
    public string SaveActionText => UiTextCatalog.Get(IsFirstPlanReady && !HasUnsavedChanges
        ? "Workout_FirstSetup_OpenWeek"
        : IsFirstSetup ? "Workout_FirstSetup_Build"
        : IsPlanSetupNavigationPending && !HasUnsavedChanges
        ? "Profile_WorkoutPrefs_OpenPlanSetup"
        : "Profile_WorkoutPrefs_ContinueToPlanSetup");

    /// <summary>Returns to the profile.</summary>
    public AsyncRelayCommand BackCommand { get; }
    /// <summary>Loads the preferences.</summary>
    public AsyncRelayCommand LoadDataCommand { get; }
    /// <summary>Saves the preferences.</summary>
    public AsyncRelayCommand SaveCommand { get; }
    /// <summary>Toggles a workout activity.</summary>
    public RelayCommand<WorkoutActivityOptionItem> ToggleWorkoutActivityCommand { get; }
    /// <summary>Toggles a training weekday.</summary>
    public RelayCommand<WorkoutWeekdayOptionItem> ToggleWeekdayCommand { get; }

    /// <summary>Loads the saved preferences and the exercise catalog together, and keeps the loaded inputs as the baseline for</summary>
    /// the unsaved-changes flag.</summary>
    private async Task LoadDataAsync()
    {
        IsLoadError = false;
        IsBusy = true;
        IsExerciseExclusionCatalogLoaded = false;
        StatusMessage = string.Empty;
        FirstSetup = _readyWorkout?.Invoke()?.Setup;
        IsFirstSetup = _readyWorkout?.Invoke()?.Kind == ReadyWorkoutKind.FirstSetup;
        _leadsToPlanSetup |= _readyWorkout?.Invoke() is not { PlanId: not null, Kind: not ReadyWorkoutKind.NoFit };
        try
        {
            // A draft only applies to the navigation that supplied it; the saved copy is never used for it.
            _pendingLoadPreferences = null;
            if (_navigationContext?.TryTake<WorkoutPreferencesDto>(DraftPreferencesContextKey, out var draft) == true)
            {
                _pendingLoadPreferences = draft;
                _leadsToPlanSetup = true;
            }
            var catalog = await _exerciseExclusionCatalog.ExecuteAsync();
            if (_pendingLoadPreferences is not null)
            {
                IsLoadingData = true;
                ApplyLoaded(_pendingLoadPreferences, await TryLoadTrainingExperienceLevelAsync(), catalog);
                return;
            }

            _scope = await ScopeAsync().ConfigureAwait(true);
            if (_snapshot is null || _scope is null)
            {
                IsLoadingData = true;
                var fresh = await FetchAsync(CancellationToken.None).ConfigureAwait(true);
                ApplyLoaded(fresh.Preferences, fresh.TrainingExperienceLevel, catalog);
                return;
            }

            // A saved copy shows at once; the cover is only for the first open with no copy.
            var saved = await _snapshot.HydrateAsync(_scope).ConfigureAwait(true);
            IsLoadingData = saved is null;
            if (saved is not null)
                ApplyLoaded(saved.Preferences, saved.TrainingExperienceLevel, catalog);

            var result = await _snapshot.RefreshAsync(_scope, FetchAsync, server =>
            {
                if (!HasUnsavedChanges)
                    ApplyLoaded(server.Preferences, server.TrainingExperienceLevel, catalog);
            }).ConfigureAwait(true);
            if (!_hasLoadedPreferences && result is ScreenRefreshResult.Offline or ScreenRefreshResult.Failed)
                IsLoadError = true;
        }
        catch (Exception exception)
        {
            Trace.WriteLine($"[ProfileWorkoutPreferencesViewModel] Catalog load failed ({exception.GetType().Name}).");
            IsExerciseExclusionCatalogLoaded = false;
            IsLoadError = true;
            StatusMessage = UiTextCatalog.Get("Profile_WorkoutPrefs_ExerciseCatalogUnavailable");
        }
        finally
        {
            IsLoadingData = false;
            IsBusy = false;
            OnPropertyChanged(nameof(CanSave));
        }
    }

    /// <summary>The server's preferences and the training level they are shown with. Shared by the first load and the refresh.</summary>
    private async Task<ProfileWorkoutPreferencesSnapshot> FetchAsync(CancellationToken cancellationToken)
    {
        var preferences = await _useCase.LoadAsync(cancellationToken).ConfigureAwait(true);
        return new ProfileWorkoutPreferencesSnapshot(preferences, await TryLoadTrainingExperienceLevelAsync().ConfigureAwait(true));
    }

    private async Task<ScreenScope?> ScopeAsync()
    {
        if (_accountIdProvider is null)
            return null;
        var accountId = await _accountIdProvider(CancellationToken.None).ConfigureAwait(true);
        return accountId is { } id && id != Guid.Empty ? new ScreenScope(id) : null;
    }

    /// <summary>Puts preferences on the form. Synchronous so a silent refresh can apply it without awaiting.</summary>
    private void ApplyLoaded(WorkoutPreferencesDto? preferences, int? trainingExperienceLevel,
        IReadOnlyList<ReviewedExerciseExclusionOptionV020> catalog)
    {
            var selectedTypes = preferences?.ActivityTypes
                                   .Where(value => Enum.IsDefined(typeof(WorkoutActivityDto), value))
                                   .Select(value => (WorkoutActivityDto)value).ToHashSet()
                               ?? new HashSet<WorkoutActivityDto>();
            WorkoutActivityOptions = ProfileWorkoutActivityOptions.Build(selectedTypes);
            _trainingExperienceLevel = trainingExperienceLevel;
            ApplyStyleEligibility();
            _savedActivitySessionDurationsMinutes = (preferences?.ActivitySessionDurationsMinutes ??
                    new Dictionary<int, int>())
                .Where(pair => Enum.IsDefined(typeof(WorkoutActivityDto), pair.Key) &&
                               WorkoutPreferencesConstraints.IsValidSessionDuration(
                                   (WorkoutActivityDto)pair.Key, pair.Value))
                .ToDictionary(pair => pair.Key, pair => pair.Value);
            _strengthSessionDurationMinutes = _savedActivitySessionDurationsMinutes
                .Where(pair => WorkoutPlanningConstants.IsStrengthActivity((WorkoutActivityDto)pair.Key))
                .Select(pair => (int?)pair.Value)
                .FirstOrDefault() ??
                WorkoutPreferencesConstraints.DefaultSessionDurationMinutes(WorkoutActivityDto.GeneralStrength) ??
                WorkoutPreferencesConstraints.DefaultActivitySessionDurationMinutes;

            _generalStrengthDurationDraft = null;
            GeneralStrengthDurationOptions = WorkoutPreferencesConstraints
                .SessionDurationChoices(WorkoutActivityDto.GeneralStrength)
                .Select(minutes => new SelectionOption<int>(minutes,
                    UiTextCatalog.Format("Workout_Generation_MixedSessionDurationFormat", minutes)))
                .ToArray();
            OnPropertyChanged(nameof(GeneralStrengthDurationOptions));
            OnPropertyChanged(nameof(SelectedGeneralStrengthDuration));

            var selectedDays = preferences?.AvailableWeekdays
                                   .Where(value => Enum.IsDefined(typeof(DayOfWeek), value))
                                   .Select(value => (DayOfWeek)value).ToHashSet()
                               ?? new HashSet<DayOfWeek>();
            if (_navigationContext?.TryTake<int[]>(OnboardingWeekdaysContextKey, out var onboardingDays) == true)
            {
                _pendingOnboardingWeekdays = onboardingDays;
                _leadsToPlanSetup = true;
            }
            if (_pendingOnboardingWeekdays is not null)
                selectedDays = _pendingOnboardingWeekdays.Where(value => Enum.IsDefined(typeof(DayOfWeek), value))
                    .Select(value => (DayOfWeek)value).ToHashSet();
            // Keep the bound collection and update its items in place: replacing it left the visible
            // count and check rings on the old items when the page is already on screen.
            foreach (var option in AvailableWeekdays)
                option.IsSelected = selectedDays.Contains(option.DayOfWeek);
            NotifyWeekdaySummaryChanged();
            OnPropertyChanged(nameof(HasUnsavedChanges));

            EquipmentOptions = OfferedEquipmentOptions(preferences?.EquipmentLevel);
            SelectedEquipmentOption = EquipmentOptions.FirstOrDefault(option =>
                                          string.Equals(option.Value, preferences?.EquipmentLevel,
                                              StringComparison.OrdinalIgnoreCase)) ??
                                      EquipmentOptions.First(option => option.Value == FullGymEquipmentValue);
            GluteFocus = preferences?.GluteFocus ?? false;
            HasDumbbells = preferences?.HasDumbbells ?? true;
            HasBands = preferences?.HasBands ?? true;
            HasConfirmedBandAnchor = preferences?.HasConfirmedBandAnchor ?? false;
            HasSliders = preferences?.HasSliders ?? false;

            var excludedExerciseIds = preferences?.ExcludedExerciseIds ?? new HashSet<int>();
            var exclusionOptions = catalog;
            ExerciseExclusionOptions = new ObservableCollection<WorkoutExerciseExclusionOptionItem>(
                exclusionOptions.Select(option => new WorkoutExerciseExclusionOptionItem(
                    option.ExerciseId, option.PublicExerciseId, UiTextCatalog.TranslateRuntimeText(option.Name))
                {
                    IsSelected = excludedExerciseIds.Contains(option.ExerciseId)
                }));
            foreach (var option in ExerciseExclusionOptions)
                option.PropertyChanged += (_, args) =>
                {
                    if (args.PropertyName != nameof(WorkoutExerciseExclusionOptionItem.IsSelected)) return;
                    OnPropertyChanged(nameof(SelectedExerciseExclusions));
                    OnPropertyChanged(nameof(FilteredExerciseExclusionOptions));
                    OnPropertyChanged(nameof(HasNoExerciseExclusionMatches));
                    OnPropertyChanged(nameof(HasUnsavedChanges));
                };
            IsExerciseExclusionCatalogLoaded = true;
            _pendingLoadPreferences = null;
            _pendingOnboardingWeekdays = null;
            _hasLoadedPreferences = true;
            OnPropertyChanged(nameof(IsContentPending));
            OnPropertyChanged(nameof(WeekdaySummaryText));
            _savedPreferencesSnapshot = CapturePreferencesSnapshot();
            OnPropertyChanged(nameof(HasUnsavedChanges));
            OnPropertyChanged(nameof(GroupedWorkoutActivityOptions));
            NotifyWeekdaySummaryChanged();
            OnPropertyChanged(nameof(FilteredExerciseExclusionOptions));
            OnPropertyChanged(nameof(SelectedExerciseExclusions));
            OnPropertyChanged(nameof(HasNoExerciseExclusionMatches));
    }

    /// <summary>Saves the preferences, moves the baseline and carries on to the plan setup; refused input stays on the page as</summary>
    /// errors.</summary>
    private async Task SaveAsync()
    {
        if (IsBusy)
            return;
        if (IsFirstPlanReady && !HasUnsavedChanges)
        {
            await BackCommand.ExecuteAsync(null).ConfigureAwait(true);
            return;
        }

        IsBusy = IsSaving = true;
        StatusMessage = string.Empty;
        FutureEffectMessage = string.Empty;
        var settingsSaved = false;
        try
        {
            if (!IsExerciseExclusionCatalogLoaded)
            {
                StatusMessage = UiTextCatalog.Get("Profile_WorkoutPrefs_ExerciseCatalogUnavailable");
                return;
            }

            var selectedActivities = WorkoutActivityOptions.Where(option => option.IsSelected).ToArray();
            var availableWeekdays = AvailableWeekdays.Where(day => day.IsSelected)
                .Select(day => (int)day.DayOfWeek).ToArray();
            var validationErrors = CollectValidationErrors(selectedActivities, availableWeekdays);
            if (validationErrors.Count > 0)
            {
                StatusMessage = string.Join(" ", validationErrors);
                return;
            }

            var isHomeEquipment = string.Equals(SelectedEquipmentOption!.Value, HomeDumbbellsBandsEquipmentValue,
                StringComparison.OrdinalIgnoreCase);

            var draftPreferences = new WorkoutPreferencesDto(
                selectedActivities.Select(option => (int)option.ActivityType).ToArray(),
                availableWeekdays,
                selectedActivities
                    .Where(option => WorkoutPreferencesConstraints.ActivityRequiresSessionDuration(
                        option.ActivityType))
                    .ToDictionary(option => (int)option.ActivityType,
                        option => ResolveSessionDurationMinutes(option.ActivityType)),
                SelectedEquipmentOption.Value,
                selectedActivities
                    .Where(option => WorkoutPreferencesConstraints.ActivityRequiresExplicitWeeklyFrequency(
                        option.ActivityType))
                    .ToDictionary(option => (int)option.ActivityType,
                        option => WorkoutPreferencesConstraints.DefaultWeeklyFrequency(
                            option.ActivityType, availableWeekdays.Length)!.Value),
                ExerciseExclusionOptions.Where(option => option.IsSelected)
                    .Select(option => option.ExerciseId).ToHashSet(),
                GluteFocus: GluteFocus,
                HasSliders: HasSliders,
                HasConfirmedBandAnchor: HasConfirmedBandAnchor && (isHomeEquipment ? HasBands : IsFullGymEquipment),
                HasDumbbells: isHomeEquipment ? HasDumbbells : null,
                HasBands: isHomeEquipment ? HasBands : null);
            var outcome = await _useCase.SaveAsync(draftPreferences).ConfigureAwait(true);
            if (outcome != WorkoutPreferencesSaveOutcome.Saved)
            {
                // A refused save used to read as an outage, which invited a retry that could never work.
                StatusMessage = outcome switch
                {
                    WorkoutPreferencesSaveOutcome.PlanConflict =>
                        UiTextCatalog.Get("Profile_WorkoutPrefs_SavePlanChanged"),
                    WorkoutPreferencesSaveOutcome.Refused =>
                        UiTextCatalog.Get("Profile_WorkoutPrefs_SaveChoicesUnavailable"),
                    _ => UiTextCatalog.Get("Profile_WorkoutPrefs_SaveServerUnavailable")
                };
                return;
            }

            IsPlanUpdateDue = true;
            if (await TrySaveFuturePreferenceAsync(availableWeekdays).ConfigureAwait(true))
            {
                settingsSaved = true;
                _savedPreferencesSnapshot = CapturePreferencesSnapshot();
                OnPropertyChanged(nameof(HasUnsavedChanges));
                return;
            }

            if (_navigationContext is null)
                throw new InvalidOperationException("Workout planning draft context is unavailable.");
            _navigationContext.Set(DraftPreferencesContextKey, draftPreferences);
            settingsSaved = true;
            _savedPreferencesSnapshot = CapturePreferencesSnapshot();
            OnPropertyChanged(nameof(HasUnsavedChanges));
            await OpenPlanSetupAsync();
            return;
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"[ProfileWorkoutPreferencesViewModel] Save failed ({ex.GetType().Name}).");
            StatusMessage = !settingsSaved
                ? UiTextCatalog.Get("Profile_WorkoutPrefs_DraftUnavailable")
                : UiTextCatalog.Get("Profile_WorkoutPrefs_PlanSetupCouldNotOpen");
        }
        finally
        {
            IsBusy = IsSaving = false;
            OnPropertyChanged(nameof(CanSave));
        }
    }

    /// <summary>Sends the recurring days to the rolling plan once and shows what happens next. False when no rolling
    /// plan is wired, so the legacy plan setup still opens.</summary>
    private async Task<bool> TrySaveFuturePreferenceAsync(int[] availableWeekdays)
    {
        if (_saveFuturePreferenceAsync is null) return false;
        var preference = new RollingFuturePreferenceDto(
            availableWeekdays.Select(day => (DayOfWeek)day).OrderBy(day => day).ToArray());
        var result = await _saveFuturePreferenceAsync(preference, CancellationToken.None).ConfigureAwait(true);
        if (result is null) return false;
        if (result.Status == RollingPlanChangeStatus.Busy) return true;
        if (result.Response is { } answer && FirstSetupCopy.IsNeeded(answer))
        {
            // The card at the top names the change; without reviewed minimums there is nothing to correct.
            IsFirstSetup = true;
            FirstSetup = answer.Setup;
            if (FirstSetupCopy.IsNotOpenYet(answer.Setup))
                FutureEffectMessage = UiTextCatalog.Get("Workout_FirstSetup_SavedNotOpen");
            else
                StatusMessage = UiTextCatalog.Get("Workout_FirstSetup_StillNeeds");
            return true;
        }

        if (result.Status != RollingPlanChangeStatus.Saved)
        {
            StatusMessage = UiTextCatalog.Get(result.Status is RollingPlanChangeStatus.Offline
                or RollingPlanChangeStatus.Unavailable ? "Workout_Plan_PreferenceOffline" : result.MessageKey);
            return true;
        }

        IsPlanUpdateDue = false;
        var today = result.Response?.LocalDate ?? DateOnly.FromDateTime(DateTime.Today);
        if (IsFirstSetup)
        {
            var first = result.Response?.Occurrences?
                .Where(item => item.LocalDate >= today && !item.IsRest)
                .OrderBy(item => item.LocalDate)
                .FirstOrDefault();
            IsFirstPlanReady = true;
            IsFirstSetup = false;
            FutureEffectMessage = first is null || first.LocalDate == today
                ? UiTextCatalog.Get("Workout_FirstSetup_ReadyToday")
                : UiTextCatalog.Format("Workout_FirstSetup_ReadyFormat",
                    DisplayFormat.DayMonthWithWeekday(first.LocalDate.ToDateTime(TimeOnly.MinValue)));
            return true;
        }

        var next = result.Response?.Occurrences?
            .Where(item => item.LocalDate > today && !item.IsRest && !item.IsStarted)
            .OrderBy(item => item.LocalDate)
            .Select(item => (DateOnly?)item.LocalDate)
            .FirstOrDefault();
        var effect = UiTextCatalog.Get("Workout_Plan_PreferenceEffect");
        FutureEffectMessage = next is { } date
            ? UiTextCatalog.Format("Workout_Plan_PreferenceSavedNextFormat", effect,
                DisplayFormat.DayMonthWithWeekday(date.ToDateTime(TimeOnly.MinValue)))
            : UiTextCatalog.Format("Workout_Plan_PreferenceSavedFormat", effect);
        return true;
    }

    /// <summary>Puts one checked change on the form and saves it, which builds the week.</summary>
    [RelayCommand]
    private async Task ApplyFirstSetupOptionAsync(FirstSetupOption? option)
    {
        if (option is null || !CanSave)
            return;
        var change = option.Change;
        SelectedEquipmentOption = EquipmentOptions.First(item => item.Value == change.EquipmentLevel);
        if (ShowHomeEquipmentCapabilities)
        {
            HasDumbbells = change.HasDumbbells;
            HasBands = change.HasBands;
        }

        HasConfirmedBandAnchor = change.HasConfirmedBandAnchor;
        foreach (var style in WorkoutActivityOptions.Where(item => item.IsSelected &&
                     WorkoutPlanningConstants.IsStrengthActivity(item.ActivityType)))
            _savedActivitySessionDurationsMinutes[(int)style.ActivityType] = change.SessionMinutes;
        if (HasGeneralStrength)
            _generalStrengthDurationDraft = change.SessionMinutes;
        OnPropertyChanged(nameof(SelectedGeneralStrengthDuration));
        OnPropertyChanged(nameof(HasUnsavedChanges));
        await SaveAsync().ConfigureAwait(true);
    }

    /// <summary>The reasons the preferences cannot be saved.</summary>
    private List<string> CollectValidationErrors(
        WorkoutActivityOptionItem[] selectedActivities,
        int[] availableWeekdays)
    {
        var errors = new List<string>();
        if (!selectedActivities.Any(option => WorkoutPlanningConstants.IsStrengthActivity(option.ActivityType)))
            errors.Add(UiTextCatalog.Get("Profile_WorkoutPrefs_AtLeastOneStrengthActivityIs"));

        if (availableWeekdays.Length is < WorkoutPreferencesConstraints.MinimumAvailableWeekdays or >
            WorkoutPreferencesConstraints.MaximumAvailableWeekdays)
            errors.Add(UiTextCatalog.Get("Profile_WorkoutPrefs_PickAtLeastTwoDays"));

        if (SelectedEquipmentOption is null)
        {
            errors.Add(UiTextCatalog.Get("Profile_WorkoutPrefs_ChooseEquipment"));
        }
        else if (string.Equals(SelectedEquipmentOption.Value, HomeDumbbellsBandsEquipmentValue,
                     StringComparison.OrdinalIgnoreCase) && !HasDumbbells && !HasBands)
        {
            errors.Add(UiTextCatalog.Get("Profile_WorkoutPrefs_HomeNeedsEquipment"));
        }

        return errors;
    }

    /// <summary>Opens the plan setup and marks that navigation as pending, so the button keeps the label it was tapped with</summary>
    /// while the page changes.</summary>
    private async Task OpenPlanSetupAsync()
    {
        IsPlanSetupNavigationPending = true;
        await _navigateAfterSaveAsync();
        IsPlanSetupNavigationPending = false;
    }

    /// <summary>Refreshes the derived state whenever a property changes.</summary>
    protected override void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName == nameof(HasUnsavedChanges))
            OnPropertyChanged(nameof(SaveActionText));
        if (e.PropertyName is nameof(HasUnsavedChanges) or nameof(IsSaving) or nameof(IsFirstSetup)
            or nameof(IsFirstPlanReady) or nameof(IsStatusError) or nameof(HasFutureEffectMessage))
        {
            OnPropertyChanged(nameof(ShowsSaveAction));
            OnPropertyChanged(nameof(ShowsFooter));
        }
    }

    /// <summary>Adds or removes one activity, keeping the list free of duplicates.</summary>
    private void ToggleWorkoutActivity(WorkoutActivityOptionItem? item)
    {
        if (item is null)
            return;

        var toggleResult = ProfileWorkoutActivityOptions.ToggleSelection(WorkoutActivityOptions, item);
        StatusMessage = toggleResult == "At least one strength activity is required for your plan."
            ? UiTextCatalog.Get("Profile_WorkoutPrefs_AtLeastOneStrengthActivityIs")
            : toggleResult == "Choose at least one activity."
                ? UiTextCatalog.Get("Onboarding_ProfileSetup_StrengthActivityRequired")
                : toggleResult;
        // The option items notify their own row and group count; rebuilding the group list here
        // would recreate every dropdown and close the one the user is working in.
        OnPropertyChanged(nameof(HasGeneralStrength));
        OnPropertyChanged(nameof(HasUnsavedChanges));
        OnPropertyChanged(nameof(HasIneligibleSavedStyle));
    }

    /// <summary>Falls back to general strength when the saved style is no longer offered for this profile, so the page opens</summary>
    /// on a style that exists.</summary>
    private void SwitchToGeneralStrength()
    {
        foreach (var option in WorkoutActivityOptions)
        {
            if (option.ActivityType == WorkoutActivityDto.GeneralStrength)
                option.IsSelected = true;
            else if (option.IsSelected && option.HasUnavailableReason)
                option.IsSelected = false;
        }

        StatusMessage = string.Empty;
        OnPropertyChanged(nameof(HasGeneralStrength));
        OnPropertyChanged(nameof(HasUnsavedChanges));
        OnPropertyChanged(nameof(HasIneligibleSavedStyle));
    }

    /// <summary>The training experience level the style eligibility needs, or nothing when it cannot be read.</summary>
    private async Task<int?> TryLoadTrainingExperienceLevelAsync()
    {
        if (_personalInfo is null)
            return null;
        try
        {
            return (await _personalInfo.LoadAsync()).Profile?.TrainingExperienceLevel;
        }
        catch (Exception exception)
        {
            // The server stays authoritative; an unavailable profile restricts nothing here.
            Trace.WriteLine($"[ProfileWorkoutPreferencesViewModel] Experience load failed ({exception.GetType().Name}).");
            return null;
        }
    }

    /// <summary>Hides the styles this profile cannot use and switches away from one that is already selected.</summary>
    private void ApplyStyleEligibility()
    {
        foreach (var option in WorkoutActivityOptions.Where(option =>
                     WorkoutPlanningConstants.IsStrengthActivity(option.ActivityType)))
            option.UnavailableReason = StrengthStyleChoiceEligibilityProjection.IsOffered(
                option.ActivityType, _trainingExperienceLevel)
                ? string.Empty
                : UiTextCatalog.Get(StyleNeedsHistoryKey);
        OnPropertyChanged(nameof(HasIneligibleSavedStyle));
    }

    /// <summary>Turns one training day on or off.</summary>
    private void ToggleWeekday(WorkoutWeekdayOptionItem? item)
    {
        if (item is null)
            return;

        item.IsSelected = !item.IsSelected;
        StatusMessage = string.Empty;
        NotifyWeekdaySummaryChanged();
        OnPropertyChanged(nameof(HasUnsavedChanges));
    }

    /// <summary>Refreshes the selected-day count and the localized live totals together.</summary>
    private void NotifyWeekdaySummaryChanged()
    {
        OnPropertyChanged(nameof(SelectedWeekdayCount));
        OnPropertyChanged(nameof(WeekdaySummaryText));
    }

    /// <summary>The session length to save for an activity, falling back to the page's current length when the activity has</summary>
    /// no answer of its own.</summary>
    private int ResolveSessionDurationMinutes(WorkoutActivityDto activityType)
    {
        if (activityType == WorkoutActivityDto.GeneralStrength && _generalStrengthDurationDraft is { } draft)
            return draft;

        if (_savedActivitySessionDurationsMinutes.TryGetValue((int)activityType, out var savedDuration) &&
            WorkoutPreferencesConstraints.IsValidSessionDuration(activityType, savedDuration))
            return savedDuration;

        if (WorkoutPlanningConstants.IsStrengthActivity(activityType) &&
            WorkoutPreferencesConstraints.IsValidSessionDuration(activityType, _strengthSessionDurationMinutes))
            return _strengthSessionDurationMinutes;

        return WorkoutPreferencesConstraints.DefaultSessionDurationMinutes(activityType) ??
               WorkoutPreferencesConstraints.DefaultActivitySessionDurationMinutes;
    }

    /// <summary>Every editable input as one canonical string, which is what the unsaved-changes comparison reads.</summary>
    private string CapturePreferencesSnapshot()
    {
        var selectedActivities = string.Join(",", WorkoutActivityOptions
            .Where(option => option.IsSelected)
            .Select(option => ((int)option.ActivityType).ToString(CultureInfo.InvariantCulture))
            .OrderBy(value => value, StringComparer.Ordinal));
        var selectedWeekdays = string.Join(",", AvailableWeekdays
            .Where(day => day.IsSelected)
            .Select(day => ((int)day.DayOfWeek).ToString(CultureInfo.InvariantCulture))
            .OrderBy(value => value, StringComparer.Ordinal));
        var excludedExercises = string.Join(",", ExerciseExclusionOptions
            .Where(option => option.IsSelected)
            .Select(option => option.ExerciseId.ToString(CultureInfo.InvariantCulture))
            .OrderBy(value => value, StringComparer.Ordinal));

        return string.Join("|",
            SelectedEquipmentOption?.Value ?? string.Empty,
            GluteFocus.ToString(CultureInfo.InvariantCulture),
            HasDumbbells.ToString(CultureInfo.InvariantCulture),
            HasBands.ToString(CultureInfo.InvariantCulture),
            HasConfirmedBandAnchor.ToString(CultureInfo.InvariantCulture),
            HasSliders.ToString(CultureInfo.InvariantCulture),
            selectedActivities,
            selectedWeekdays,
            excludedExercises,
            HasGeneralStrength
                ? ResolveSessionDurationMinutes(WorkoutActivityDto.GeneralStrength).ToString(CultureInfo.InvariantCulture)
                : string.Empty);
    }

    /// <summary>The weekdays the picker offers.</summary>
    private static IReadOnlyList<DayOfWeek> CreateWeekdays() =>
    [
        DayOfWeek.Monday,
        DayOfWeek.Tuesday,
        DayOfWeek.Wednesday,
        DayOfWeek.Thursday,
        DayOfWeek.Friday,
        DayOfWeek.Saturday,
        DayOfWeek.Sunday
    ];

    /// <summary>Follows the activity options when they are replaced.</summary>
    partial void OnWorkoutActivityOptionsChanged(ObservableCollection<WorkoutActivityOptionItem> value)
    {
        OnPropertyChanged(nameof(GroupedWorkoutActivityOptions));
        OnPropertyChanged(nameof(HasGeneralStrength));
        OnPropertyChanged(nameof(HasIneligibleSavedStyle));
    }

    /// <summary>Follows the exclusion options when they are replaced.</summary>
    partial void OnExerciseExclusionOptionsChanged(ObservableCollection<WorkoutExerciseExclusionOptionItem> value)
    {
        OnPropertyChanged(nameof(FilteredExerciseExclusionOptions));
        OnPropertyChanged(nameof(SelectedExerciseExclusions));
        OnPropertyChanged(nameof(HasNoExerciseExclusionMatches));
    }

    /// <summary>Refreshes the filtered exclusions when the search changes.</summary>
    partial void OnExerciseExclusionSearchTextChanged(string value)
    {
        OnPropertyChanged(nameof(HasExerciseExclusionQuery));
        OnPropertyChanged(nameof(FilteredExerciseExclusionOptions));
        OnPropertyChanged(nameof(HasNoExerciseExclusionMatches));
    }

    /// <summary>Refreshes the save state when busy changes.</summary>
    partial void OnIsBusyChanged(bool value) => OnPropertyChanged(nameof(CanSave));

    /// <summary>Refreshes the save state when the catalog loads.</summary>
    partial void OnIsExerciseExclusionCatalogLoadedChanged(bool value) => OnPropertyChanged(nameof(CanSave));

    /// <summary>Refreshes the loading flag when loading changes.</summary>
    partial void OnIsLoadingDataChanged(bool value) => OnPropertyChanged(nameof(IsPageLoading));

    /// <summary>Applies the chosen equipment level.</summary>
    partial void OnSelectedEquipmentOptionChanged(SelectionOption<string>? value)
    {
        OnPropertyChanged(nameof(ShowHomeEquipmentCapabilities));
        OnPropertyChanged(nameof(IsFullGymEquipment));
        OnPropertyChanged(nameof(ShowBandAnchorConfirmation));
        OnPropertyChanged(nameof(HasUnsavedChanges));
    }

    /// <summary>Refreshes the anchor state when dumbbells change.</summary>
    partial void OnHasDumbbellsChanged(bool value) =>
        OnPropertyChanged(nameof(HasUnsavedChanges));

    /// <summary>Clears the anchor when the bands are dropped.</summary>
    partial void OnHasBandsChanged(bool value)
    {
        if (!value)
            HasConfirmedBandAnchor = false;
        OnPropertyChanged(nameof(ShowBandAnchorConfirmation));
        OnPropertyChanged(nameof(HasUnsavedChanges));
    }

    /// <summary>Refreshes the anchor state when it changes.</summary>
    partial void OnHasConfirmedBandAnchorChanged(bool value) =>
        OnPropertyChanged(nameof(HasUnsavedChanges));

    /// <summary>Refreshes the equipment flags when sliders change.</summary>
    partial void OnHasSlidersChanged(bool value) =>
        OnPropertyChanged(nameof(HasUnsavedChanges));

    /// <summary>Refreshes the equipment flags when the focus changes.</summary>
    partial void OnGluteFocusChanged(bool value) =>
        OnPropertyChanged(nameof(HasUnsavedChanges));
}
