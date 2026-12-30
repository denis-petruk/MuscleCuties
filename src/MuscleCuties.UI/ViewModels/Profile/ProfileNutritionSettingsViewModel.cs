using MuscleCuties.Core.Models.Enums.Users;
using MuscleCuties.UI.Models.UI.Common;
using MuscleCuties.UI.Services.Profile;
using MuscleCuties.UI.ViewModels.Common;
using MuscleCuties.UseCases.Features.Caching;
using MuscleCuties.UseCases.Features.Profile.NutritionSettings;

namespace MuscleCuties.UI.ViewModels.Profile;

/// <summary>The saved copy of the nutrition settings page: the stored profile, null when there is none.</summary>
public sealed record ProfileNutritionSettingsSnapshot(NutritionSettingsProfileDto? Profile);

/// <summary>
///     Nutrition settings state: dietary preferences, per-meal targets, and unsaved-change tracking.
/// </summary>
public partial class ProfileNutritionSettingsViewModel : ObservableObject, IPageLoadAware
{
    private const float MinCaloriesKcal = 800f;
    private const float MaxCaloriesKcal = 8000f;
    private const float MinProteinGrams = 20f;
    private const float MaxProteinGrams = 500f;
    private const float MinCarbsGrams = 0f;
    private const float MaxCarbsGrams = 1000f;
    private const float MinFatsGrams = 15f;
    private const float MaxFatsGrams = 300f;

    private readonly Func<Task> _navigateBackAsync;
    private readonly Func<Task> _navigateAfterSaveAsync;
    private readonly IProfileRefreshNotifier _refreshNotifier;
    private readonly IProfileNutritionSettingsUseCase _useCase;
    private const string ShowMacrosPreferenceKey = "nutrition.showMacrosOnToday";
    private bool _hasContent;
    private string _initialSnapshot = string.Empty;
    private readonly CachedScreen<ProfileNutritionSettingsSnapshot>? _snapshot;
    private readonly Func<CancellationToken, Task<Guid?>>? _accountIdProvider;
    private ScreenScope? _scope;
    internal static readonly ScreenSnapshotKey SnapshotKey = new("profile-nutrition-settings", null, null, 1);
    private readonly ILocalCacheService? _snapshotCache;
    /// <summary>True once the server has answered in this visit, so the form is not built on an old copy.</summary>
    private bool _hasFreshRead;
    private FormValues? _loadedForm;
    /// <summary>True while a stored or server copy is put on the form; the save bar waits for the finished form.</summary>
    private bool _isApplying;
    /// <summary>The energy and macros after the last calculation, so leaving an untouched field recalculates nothing.</summary>
    private (string Calories, string Protein, string Carbs, string Fats) _settledTargets;

    /// <summary>The fields this page edits, with the targets in the order of <see cref="ReadTargets"/>.</summary>
    private sealed record FormValues(UserGoal Goal, WeightGoalPace Pace, bool Vegetarian, bool Vegan, bool GlutenFree,
        bool LactoseFree, string[] Targets);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AdvancedSettingsButtonText))]
    private bool _areAdvancedSettingsVisible;
    [ObservableProperty] private string _calciumGoal = string.Empty;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CaloriesGoalText))] private string _caloriesGoal = string.Empty;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CarbsGoalText))] private string _carbsGoal = string.Empty;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(FatsGoalText))] private string _fatsGoal = string.Empty;
    [ObservableProperty] private string _fiberGoal = string.Empty;
    [ObservableProperty] private string _folateGoal = string.Empty;

    [ObservableProperty] private UserGoal _goal;
    [ObservableProperty] private string _ironGoal = string.Empty;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsPageLoading))]
    private bool _isBusy;
    [ObservableProperty] private bool _isLoadError;
    [ObservableProperty] private bool _isStatusError;
    [ObservableProperty] private bool _isGlutenFree;
    [ObservableProperty] private bool _isLactoseFree;
    private bool _isSyncingTargets;
    [ObservableProperty] private bool _isVegan;
    [ObservableProperty] private bool _isVegetarian;
    private NutritionSettingsProfileDto? _loadedProfile;
    [ObservableProperty] private string _magnesiumGoal = string.Empty;
    [ObservableProperty] private string _potassiumGoal = string.Empty;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ProteinGoalText))] private string _proteinGoal = string.Empty;
    [ObservableProperty] private SelectionOption<UserGoal>? _selectedGoalOption;
    [ObservableProperty] private SelectionOption<WeightGoalPace>? _selectedWeightGoalPaceOption;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsSaveBar))]
    private string _statusMessage = string.Empty;
    /// <summary>True while a field differs from the saved copy.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsSaveBar))]
    private bool _hasEditsToSave;
    [ObservableProperty] private string _vitaminAGoal = string.Empty;
    [ObservableProperty] private string _vitaminB12Goal = string.Empty;
    [ObservableProperty] private string _vitaminB6Goal = string.Empty;
    [ObservableProperty] private string _vitaminCGoal = string.Empty;
    [ObservableProperty] private string _vitaminDGoal = string.Empty;
    [ObservableProperty] private string _waterGoal = string.Empty;
    [ObservableProperty] private WeightGoalPace _weightGoalPace;
    [ObservableProperty] private string _zincGoal = string.Empty;

    /// <summary>B21 toggle: whether Today's Daily insights show the protein ring. Stored on this device.</summary>
    [ObservableProperty] private bool _showMacrosOnToday = true;
    /// <summary>Takes the settings use case and the navigation callbacks.</summary>
    public ProfileNutritionSettingsViewModel(
        IProfileNutritionSettingsUseCase useCase,
        IProfileRefreshNotifier refreshNotifier,
        Func<Task> navigateBackAsync,
        Func<Task> navigateAfterSaveAsync,
        ILocalCacheService? snapshotCache = null,
        TimeProvider? timeProvider = null,
        Func<CancellationToken, Task<Guid?>>? accountIdProvider = null)
    {
        _useCase = useCase;
        _accountIdProvider = accountIdProvider;
        _snapshotCache = snapshotCache;
        _snapshot = snapshotCache is null
            ? null
            : new CachedScreen<ProfileNutritionSettingsSnapshot>(snapshotCache, timeProvider ?? TimeProvider.System,
                SnapshotKey.Screen, SnapshotKey.SchemaVersion);
        try
        {
            ShowMacrosOnToday = Microsoft.Maui.Storage.Preferences.Default.Get(ShowMacrosPreferenceKey, true);
        }
        catch (Exception exception)
        {
            Trace.WriteLine($"[ProfileNutritionSettingsViewModel] Preference read failed ({exception.GetType().Name}).");
        }
        _refreshNotifier = refreshNotifier;
        _navigateBackAsync = navigateBackAsync;
        _navigateAfterSaveAsync = navigateAfterSaveAsync;
        BackCommand = new AsyncRelayCommand(BackAsync);
        LoadDataCommand = new AsyncRelayCommand(LoadDataAsync);
        SaveCommand = new AsyncRelayCommand(SaveAsync);
        ResetToCalculatedCommand = new RelayCommand(ResetToCalculated);
        ToggleVegetarianCommand = new RelayCommand(ToggleVegetarian);
        ToggleVeganCommand = new RelayCommand(ToggleVegan);
        ToggleGlutenFreeCommand = new RelayCommand(ToggleGlutenFree);
        ToggleLactoseFreeCommand = new RelayCommand(ToggleLactoseFree);
        ToggleAdvancedSettingsCommand = new RelayCommand(ToggleAdvancedSettings);
        SelectedGoalOption = GoalOptions.First(option => option.Value == Goal);
        SelectedWeightGoalPaceOption = WeightGoalPaceOptions.First(option => option.Value == WeightGoalPace);
    }

    /// <summary>The first-load indicator, so saving or recalculating does not blank a page that is already on screen.</summary>
    public bool IsPageLoading => AppPageLoadGate.IsLoading(IsBusy, HasLoadedOnce);

    /// <inheritdoc />
    public bool IsContentPending => !HasLoadedOnce;
    /// <summary>The target rows, or a dash until the first answer or saved copy.</summary>
    public string CaloriesGoalText => HasLoadedOnce ? Grouped(CaloriesGoal) : "\u00A0";
    public string ProteinGoalText => HasLoadedOnce ? Grouped(ProteinGoal) : "\u00A0";
    public string CarbsGoalText => HasLoadedOnce ? Grouped(CarbsGoal) : "\u00A0";
    public string FatsGoalText => HasLoadedOnce ? Grouped(FatsGoal) : "\u00A0";

    /// <summary>True once the form holds saved or live values.</summary>
    private bool HasLoadedOnce
    {
        get => _hasContent;
        set
        {
            if (_hasContent == value)
                return;
            _hasContent = value;
            OnPropertyChanged(nameof(IsPageLoading));
            OnPropertyChanged(nameof(IsContentPending));
            OnPropertyChanged(nameof(CaloriesGoalText));
            OnPropertyChanged(nameof(ProteinGoalText));
            OnPropertyChanged(nameof(CarbsGoalText));
            OnPropertyChanged(nameof(FatsGoalText));
        }
    }
    /// <summary>Compares a snapshot of the editable state with the one loaded, so changing a value and changing it back</summary>
    /// correctly reads as no change.</summary>
    public bool HasUnsavedChanges =>
        HasLoadedOnce && !string.Equals(BuildSnapshot(), _initialSnapshot, StringComparison.Ordinal);

    /// <summary>The save bar appears with an edit to save or a message to read, never on a page opened to look.</summary>
    public bool ShowsSaveBar => HasEditsToSave || !string.IsNullOrEmpty(StatusMessage);

    /// <summary>Every edit goes through here, so the save bar follows the fields as they are typed.</summary>
    protected override void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (!_isApplying && e.PropertyName is not (nameof(HasEditsToSave) or nameof(ShowsSaveBar)))
            HasEditsToSave = HasUnsavedChanges;
    }

    /// <summary>A message about a save has nothing left to say once the edit it was about is taken back.</summary>
    partial void OnHasEditsToSaveChanged(bool value)
    {
        if (!value && !IsBusy)
            StatusMessage = string.Empty;
    }

    /// <summary>The settings snapshot used to detect changes.</summary>
    private string BuildSnapshot() =>
        $"{Goal}|{WeightGoalPace}|{BuildDietaryTags()}|{CaloriesGoal}|{ProteinGoal}|{CarbsGoal}|{FatsGoal}|{FiberGoal}|{WaterGoal}|{IronGoal}|{VitaminB12Goal}|{VitaminCGoal}|{VitaminDGoal}|{VitaminAGoal}|{VitaminB6Goal}|{FolateGoal}|{CalciumGoal}|{MagnesiumGoal}|{ZincGoal}|{PotassiumGoal}";

    /// <summary>Leaves the page, asking first when there are unsaved changes.</summary>
    private async Task BackAsync() =>
        await ProfileNavigationGuard.TryNavigateBackAsync(HasUnsavedChanges, ProfileDiscardPrompt.ConfirmAsync,
            _navigateBackAsync);

    /// <summary>After the calorie field is left, rebalances the macros to match — but only for a value inside the accepted</summary>
    /// range, and never while the targets are being filled in programmatically, which would loop.</summary>
    public void CommitCaloriesEdit()
    {
        if (_isSyncingTargets || CaloriesGoal == _settledTargets.Calories)
            return;
        var calories = ParseOptionalGoal(CaloriesGoal);
        if (calories is null or < MinCaloriesKcal or > MaxCaloriesKcal)
            return;
        RebalanceMacrosFromCalories(calories.Value);
        SettleTargets();
    }

    /// <summary>After a macro field is left, recomputes the calories those macros add up to.</summary>
    public void CommitMacroEdit()
    {
        if (_isSyncingTargets || (ProteinGoal, CarbsGoal, FatsGoal) ==
            (_settledTargets.Protein, _settledTargets.Carbs, _settledTargets.Fats))
            return;
        RecalculateCaloriesFromMacros();
        SettleTargets();
    }

    private void SettleTargets() => _settledTargets = (CaloriesGoal, ProteinGoal, CarbsGoal, FatsGoal);

    /// <summary>Restores the targets the plan calculates for this profile, discarding the user's own numbers.</summary>
    private void ResetToCalculated()
    {
        if (_loadedProfile is null)
            return;
        ApplyGoals(CreateCalculatedGoals());
        StatusMessage = string.Empty;
        IsStatusError = false;
    }

    /// <summary>Selectable goals with their localized labels.</summary>
    public IReadOnlyList<SelectionOption<UserGoal>> GoalOptions { get; } =
    [
        new(UserGoal.FatLoss, "Fat Loss"),
        new(UserGoal.MuscleTone, "Muscle Tone"),
        new(UserGoal.Strength, "Profile_NutritionSettings_GoalStrength"),
        new(UserGoal.MaintainHealth, "Maintain Health")
    ];

    /// <summary>The weight pace options.</summary>
    public IReadOnlyList<SelectionOption<WeightGoalPace>> WeightGoalPaceOptions { get; } =
    [
        new(WeightGoalPace.Steady, "Steady"),
        new(WeightGoalPace.Aggressive, "Aggressive")
    ];

    /// <summary>Weight-goal pace is only meaningful for fat loss and strength, so the choice is hidden for other goals.</summary>
    public bool IsGoalPaceVisible => Goal is UserGoal.FatLoss or UserGoal.Strength;

    /// <summary>The micronutrient toggle names the action it will take.</summary>
    public string AdvancedSettingsButtonText => AreAdvancedSettingsVisible
        ? "Profile_Nutrition_HideMicronutrients"
        : "Profile_Nutrition_ShowMicronutrients";

    /// <summary>Returns to the profile.</summary>
    public AsyncRelayCommand BackCommand { get; }
    /// <summary>Loads the settings.</summary>
    public AsyncRelayCommand LoadDataCommand { get; }
    /// <summary>Saves the settings.</summary>
    public AsyncRelayCommand SaveCommand { get; }
    /// <summary>Resets the targets to the calculated values.</summary>
    public RelayCommand ResetToCalculatedCommand { get; }
    /// <summary>Shows or hides the advanced settings.</summary>
    public RelayCommand ToggleAdvancedSettingsCommand { get; }
    /// <summary>Toggles the vegetarian filter.</summary>
    public RelayCommand ToggleVegetarianCommand { get; }
    /// <summary>Toggles the vegan filter.</summary>
    public RelayCommand ToggleVeganCommand { get; }
    /// <summary>Toggles the gluten-free filter.</summary>
    public RelayCommand ToggleGlutenFreeCommand { get; }
    /// <summary>Toggles the lactose-free filter.</summary>
    public RelayCommand ToggleLactoseFreeCommand { get; }

    /// <summary>Loads the profile and its saved goals. A saved copy shows at once; the server answer then replaces
    /// every field the person has not touched, and a failed refresh keeps what is on screen.</summary>
    private async Task LoadDataAsync()
    {
        IsBusy = true;
        _hasFreshRead = false;
        IsLoadError = false;
        StatusMessage = string.Empty;
        IsStatusError = false;
        try
        {
            _scope = await ScopeAsync().ConfigureAwait(true);
            if (_snapshot is null || _scope is null)
            {
                ApplySnapshot(await FetchAsync(CancellationToken.None).ConfigureAwait(true));
                _hasFreshRead = true;
            }
            else
            {
                var saved = await _snapshot.HydrateAsync(_scope).ConfigureAwait(true);
                if (saved is not null)
                    ApplySnapshot(saved);

                var result = await _snapshot.RefreshAsync(_scope, FetchAsync, MergeSnapshot).ConfigureAwait(true);
                _hasFreshRead = result is ScreenRefreshResult.Applied or ScreenRefreshResult.Unchanged;

                if (!HasLoadedOnce && result is ScreenRefreshResult.Offline or ScreenRefreshResult.Failed)
                    IsLoadError = true;
            }
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"[ProfileNutritionSettingsViewModel] Load failed ({ex.GetType().Name}).");
            if (!HasLoadedOnce)
                IsLoadError = true;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task<ProfileNutritionSettingsSnapshot> FetchAsync(CancellationToken cancellationToken) =>
        new(await _useCase.LoadAsync(cancellationToken).ConfigureAwait(true));

    private FormValues CurrentForm() => new(Goal, WeightGoalPace, IsVegetarian, IsVegan, IsGlutenFree, IsLactoseFree,
        ReadTargets());

    private string[] ReadTargets() =>
        [
            CaloriesGoal, ProteinGoal, CarbsGoal, FatsGoal,
            FiberGoal, WaterGoal, IronGoal, VitaminB12Goal,
            VitaminCGoal, VitaminDGoal, VitaminAGoal, VitaminB6Goal,
            FolateGoal, CalciumGoal, MagnesiumGoal, ZincGoal,
            PotassiumGoal
        ];

    private void WriteTargets(string[] targets)
    {
        _isSyncingTargets = true;
        try
        {
            CaloriesGoal = targets[0];
            ProteinGoal = targets[1];
            CarbsGoal = targets[2];
            FatsGoal = targets[3];
            FiberGoal = targets[4];
            WaterGoal = targets[5];
            IronGoal = targets[6];
            VitaminB12Goal = targets[7];
            VitaminCGoal = targets[8];
            VitaminDGoal = targets[9];
            VitaminAGoal = targets[10];
            VitaminB6Goal = targets[11];
            FolateGoal = targets[12];
            CalciumGoal = targets[13];
            MagnesiumGoal = targets[14];
            ZincGoal = targets[15];
            PotassiumGoal = targets[16];
        }
        finally
        {
            _isSyncingTargets = false;
        }
        SettleTargets();
    }

    /// <summary>Puts a server answer on the form and keeps every field the person has changed since the last copy.
    /// Targets that only followed from her goal are calculated again for the fresh profile.</summary>
    private void MergeSnapshot(ProfileNutritionSettingsSnapshot server)
    {
        if (!HasLoadedOnce || _loadedForm is not { } before || _loadedProfile is null || server.Profile is null)
        {
            ApplySnapshot(server);
            return;
        }

        _isApplying = true;
        try
        {
            MergeEdits(server, before);
        }
        finally
        {
            _isApplying = false;
        }
    }

    private void MergeEdits(ProfileNutritionSettingsSnapshot server, FormValues before)
    {
        var typed = CurrentForm();
        var goalTouched = typed.Goal != before.Goal;
        var paceTouched = typed.Pace != before.Pace;
        var calculated = FormatTargets(CreateCalculatedGoals());
        var followsPlan = goalTouched || paceTouched ||
                          (typed.Targets.SequenceEqual(calculated) && !typed.Targets.SequenceEqual(before.Targets));
        var untouched = followsPlan ? calculated : before.Targets;

        FillForm(server);
        _loadedForm = CurrentForm();

        _isSyncingTargets = true;
        try
        {
            if (goalTouched)
                Goal = typed.Goal;
            if (paceTouched)
                WeightGoalPace = typed.Pace;
            if (!IsGoalPaceVisible)
                WeightGoalPace = WeightGoalPace.Steady;
        }
        finally
        {
            _isSyncingTargets = false;
        }
        if (typed.Vegetarian != before.Vegetarian)
            IsVegetarian = typed.Vegetarian;
        if (typed.Vegan != before.Vegan)
            IsVegan = typed.Vegan;
        if (typed.GlutenFree != before.GlutenFree)
            IsGlutenFree = typed.GlutenFree;
        if (typed.LactoseFree != before.LactoseFree)
            IsLactoseFree = typed.LactoseFree;

        if (followsPlan)
            ApplyGoals(CreateCalculatedGoals());
        WriteTargets(ReadTargets()
            .Select((fresh, index) => typed.Targets[index] == untouched[index] ? fresh : typed.Targets[index])
            .ToArray());
    }

    /// <summary>Puts a stored or server copy on the form.</summary>
    private void ApplySnapshot(ProfileNutritionSettingsSnapshot snapshot)
    {
        _isApplying = true;
        try
        {
            FillForm(snapshot);
        }
        finally
        {
            _isApplying = false;
        }
        _loadedForm = CurrentForm();
    }

    private void FillForm(ProfileNutritionSettingsSnapshot snapshot)
    {
        var profile = snapshot.Profile;
        if (profile is null)
        {
            HasLoadedOnce = true;
            _initialSnapshot = BuildSnapshot();
            return;
        }

        _loadedProfile = profile;

        _isSyncingTargets = true;
        try
        {
            Goal = profile.Goal;
            WeightGoalPace = profile.Goal is UserGoal.FatLoss or UserGoal.Strength
                ? profile.WeightGoalPace
                : WeightGoalPace.Steady;
            SelectedGoalOption = GoalOptions.First(option => option.Value == Goal);
            SelectedWeightGoalPaceOption = WeightGoalPaceOptions.First(option => option.Value == WeightGoalPace);
            ApplyDietaryTags(profile.DietaryTags);
        }
        finally
        {
            _isSyncingTargets = false;
        }

        var calculatedGoals = CreateCalculatedGoals();
        var savedGoals = profile.SavedGoals;
        var hasSavedCustomGoals = _useCase.HasOverrides(savedGoals, calculatedGoals);
        ApplyGoals(hasSavedCustomGoals
            ? _useCase.MergeGoals(savedGoals, calculatedGoals)
            : calculatedGoals);
        HasLoadedOnce = true;
        _initialSnapshot = BuildSnapshot();
    }

    private async Task<ScreenScope?> ScopeAsync()
    {
        if (_accountIdProvider is null)
            return null;
        var accountId = await _accountIdProvider(CancellationToken.None).ConfigureAwait(true);
        return accountId is { } id && id != Guid.Empty ? new ScreenScope(id) : null;
    }

    /// <summary>Stores the B21 show-macros toggle on the device as soon as it changes.</summary>
    partial void OnShowMacrosOnTodayChanged(bool value)
    {
        try
        {
            Microsoft.Maui.Storage.Preferences.Default.Set(ShowMacrosPreferenceKey, value);
        }
        catch (Exception exception)
        {
            Trace.WriteLine($"[ProfileNutritionSettingsViewModel] Preference write failed ({exception.GetType().Name}).");
        }
    }

    /// <summary>Validates the form and saves it; the validation failures become the page's error list rather than a
    /// generic failure.</summary>
    private async Task SaveAsync()
    {
        if (LoadDataCommand.ExecutionTask is { IsCompleted: false } loading)
            await loading;
        if (IsBusy)
            return;

        // Save can be tapped while a target field still has focus.
        CommitCaloriesEdit();
        CommitMacroEdit();

        IsBusy = true;
        StatusMessage = string.Empty;
        IsStatusError = false;
        var settingsSaved = false;
        try
        {
            await EnsureFreshAsync();
            if (_loadedProfile is null)
            {
                IsStatusError = true;
                StatusMessage = "Ui_Profile_Status_CompletePersonalInfo";
                return;
            }

            NutritionGoalsDto editedGoals = BuildGoals();
            var validationErrors = CollectValidationErrors(editedGoals);
            if (validationErrors.Count > 0)
            {
                IsStatusError = true;
                StatusMessage = string.Join(" ", validationErrors);
                return;
            }

            var selection = CurrentSelection();
            var saved = await _useCase.SaveAsync(new NutritionSettingsSaveDto(_loadedProfile, selection, editedGoals));
            if (!saved)
            {
                IsStatusError = true;
                StatusMessage = "Ui_Profile_Status_NutritionSaveFailed";
                return;
            }

            settingsSaved = true;
            _initialSnapshot = BuildSnapshot();
            _loadedForm = CurrentForm();
            _loadedProfile = _loadedProfile with
            {
                Goal = selection.Goal,
                WeightGoalPace = selection.WeightGoalPace,
                DietaryTags = selection.DietaryTags,
                SavedGoals = editedGoals
            };
            _refreshNotifier.NutritionSettingsSaved(BuildDietaryTags());
            await KeepSavedAsync(new ProfileNutritionSettingsSnapshot(_loadedProfile));
            IsStatusError = false;
            StatusMessage = "Ui_Profile_Status_NutritionSaved";
            await _navigateAfterSaveAsync();
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"[ProfileNutritionSettingsViewModel] Save failed ({ex.GetType().Name}).");
            IsStatusError = true;
            StatusMessage = settingsSaved
                ? "Settings saved, but Nutrition could not open. Use the Nutrition tab to continue."
                : "Nutrition settings could not be saved. Please try again.";
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>Keeps what was just saved as the copy for the next open, and drops the personal info page's copy, which may
    /// still show the values from before. The save itself has succeeded, so a failure here is only logged.</summary>
    private async Task KeepSavedAsync(ProfileNutritionSettingsSnapshot saved)
    {
        if (_snapshot is null || _snapshotCache is null || _scope is null)
            return;

        try
        {
            await _snapshotCache.RemoveScreenSnapshotAsync(_scope.AccountId, ProfilePersonalInfoViewModel.SnapshotKey).ConfigureAwait(true);
            await _snapshot.ApplyLocalWriteAsync(_scope, _ => saved).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"[ProfileNutritionSettingsViewModel] Saved copy not updated ({ex.GetType().Name}).");
        }
    }

    /// <summary>Waits for a server answer of this visit. Until there is one, the form may hold values another page has
    /// already changed, and saving would put them back.</summary>
    private async Task EnsureFreshAsync()
    {
        if (_hasFreshRead)
            return;

        MergeSnapshot(await FetchAsync(CancellationToken.None).ConfigureAwait(true));
        _hasFreshRead = true;
    }

    /// <summary>Per-field range errors, reported only for fields the user actually filled in, so an empty optional target</summary>
    /// is not an error.</summary>
    private List<string> CollectValidationErrors(NutritionGoalsDto goals)
    {
        var errors = new List<string>();
        if (!string.IsNullOrWhiteSpace(CaloriesGoal) &&
            (goals.Calories is null || goals.Calories < MinCaloriesKcal || goals.Calories > MaxCaloriesKcal))
            errors.Add(UiTextCatalog.Get("Profile_Nutrition_InvalidCalories"));

        if (!string.IsNullOrWhiteSpace(ProteinGoal) &&
            (goals.Protein is null || goals.Protein < MinProteinGrams || goals.Protein > MaxProteinGrams))
            errors.Add(UiTextCatalog.Get("Profile_Nutrition_InvalidProtein"));

        if (!string.IsNullOrWhiteSpace(CarbsGoal) &&
            (goals.Carbs is null || goals.Carbs < MinCarbsGrams || goals.Carbs > MaxCarbsGrams))
            errors.Add(UiTextCatalog.Get("Profile_Nutrition_InvalidCarbs"));

        if (!string.IsNullOrWhiteSpace(FatsGoal) &&
            (goals.Fats is null || goals.Fats < MinFatsGrams || goals.Fats > MaxFatsGrams))
            errors.Add(UiTextCatalog.Get("Profile_Nutrition_InvalidFats"));

        return errors;
    }

    /// <summary>Turns the stored comma-separated tags into the four switches.</summary>
    private void ApplyDietaryTags(string tags)
    {
        IsVegetarian = HasTag(tags, DietaryTag.Vegetarian);
        IsVegan = HasTag(tags, DietaryTag.Vegan);
        IsGlutenFree = HasTag(tags, DietaryTag.GlutenFree);
        IsLactoseFree = HasTag(tags, DietaryTag.LactoseFree);
    }

    /// <summary>The switches back in the stored form, so a round trip does not reorder or duplicate a tag.</summary>
    private string BuildDietaryTags()
    {
        var tags = new List<string>();

        if (IsVegetarian)
            tags.Add(DietaryTag.Vegetarian.ToString());
        if (IsVegan)
            tags.Add(DietaryTag.Vegan.ToString());
        if (IsGlutenFree)
            tags.Add(DietaryTag.GlutenFree.ToString());
        if (IsLactoseFree)
            tags.Add(DietaryTag.LactoseFree.ToString());

        return string.Join(",", tags);
    }

    /// <summary>Flips the vegetarian filter.</summary>
    private void ToggleVegetarian() => IsVegetarian = !IsVegetarian;
    /// <summary>Flips the vegan filter.</summary>
    private void ToggleVegan() => IsVegan = !IsVegan;
    /// <summary>Flips the gluten-free filter.</summary>
    private void ToggleGlutenFree() => IsGlutenFree = !IsGlutenFree;
    /// <summary>Flips the lactose-free filter.</summary>
    private void ToggleLactoseFree() => IsLactoseFree = !IsLactoseFree;
    /// <summary>Flips the advanced settings visibility.</summary>
    private void ToggleAdvancedSettings() => AreAdvancedSettingsVisible = !AreAdvancedSettingsVisible;

    /// <summary>Writes goals into the fields behind a guard, so the field-change handlers do not re-derive the numbers they</summary>
    /// are being given.</summary>
    private void ApplyGoals(NutritionGoalsDto goals) => WriteTargets(FormatTargets(goals));

    private static string[] FormatTargets(NutritionGoalsDto goals) =>
        [
            FormatGoal(goals.Calories), FormatGoal(goals.Protein), FormatGoal(goals.Carbs),
            FormatGoal(goals.Fats), FormatGoal(goals.Fiber), FormatGoal(goals.WaterLiters),
            FormatGoal(goals.Iron), FormatGoal(goals.VitaminB12), FormatGoal(goals.VitaminC),
            FormatGoal(goals.VitaminD), FormatGoal(goals.VitaminA), FormatGoal(goals.VitaminB6),
            FormatGoal(goals.Folate), FormatGoal(goals.Calcium), FormatGoal(goals.Magnesium),
            FormatGoal(goals.Zinc), FormatGoal(goals.Potassium)
        ];

    /// <summary>The goal, its pace and the dietary tags as one selection; pace falls back to steady when the goal does not</summary>
    /// use one, so the saved value is never left over from a previous goal.</summary>
    private NutritionSettingsSelectionDto CurrentSelection()
    {
        return new(Goal, IsGoalPaceVisible ? WeightGoalPace : WeightGoalPace.Steady, BuildDietaryTags());
    }

    /// <summary>The targets the use case calculates for the current selection, or empty before a profile is loaded.</summary>
    private NutritionGoalsDto CreateCalculatedGoals()
    {
        return _loadedProfile is null
            ? NutritionGoalsDto.Empty
            : _useCase.CalculateGoals(_loadedProfile, CurrentSelection());
    }

    /// <summary>Recalculates the targets after the goal or the tags change, skipped while a programmatic update is running.</summary>
    private void RefreshCalculatedTargets()
    {
        if (_loadedProfile is null || _isSyncingTargets)
            return;

        ApplyGoals(CreateCalculatedGoals());
    }

    /// <summary>Redistributes the three macros to fit a calorie value, keeping their proportions instead of scaling one.</summary>
    private void RebalanceMacrosFromCalories(float calories)
    {
        if (_isSyncingTargets || _loadedProfile is null)
            return;

        var macros = _useCase.RebalanceMacros(_loadedProfile, CurrentSelection(), calories);
        if (macros is null)
            return;
        _isSyncingTargets = true;
        try
        {
            ProteinGoal = FormatGoal(macros.Protein);
            CarbsGoal = FormatGoal(macros.Carbs);
            FatsGoal = FormatGoal(macros.Fats);
            FiberGoal = FormatGoal(macros.Fiber);
        }
        finally
        {
            _isSyncingTargets = false;
        }
    }

    /// <summary>The inverse direction: adds the macros' calories up, which needs all three to be present.</summary>
    private void RecalculateCaloriesFromMacros()
    {
        if (_isSyncingTargets || _loadedProfile is null ||
            ParseOptionalGoal(ProteinGoal) is not { } protein ||
            ParseOptionalGoal(CarbsGoal) is not { } carbs ||
            ParseOptionalGoal(FatsGoal) is not { } fats)
            return;

        var targets = _useCase.CalculateCalories(_loadedProfile, protein, carbs, fats);
        if (targets is null)
            return;
        _isSyncingTargets = true;
        try
        {
            CaloriesGoal = FormatGoal(targets.Calories);
            FiberGoal = FormatGoal(targets.Fiber);
        }
        finally
        {
            _isSyncingTargets = false;
        }
    }

    /// <summary>The form as the goals it will save, with blank optional fields staying unset rather than zero.</summary>
    private NutritionGoalsDto BuildGoals()
    {
        return new NutritionGoalsDto(
            ParseOptionalGoal(CaloriesGoal),
            ParseOptionalGoal(ProteinGoal),
            ParseOptionalGoal(CarbsGoal),
            ParseOptionalGoal(FatsGoal),
            ParseOptionalGoal(FiberGoal),
            ParseOptionalGoal(WaterGoal),
            ParseOptionalGoal(IronGoal),
            ParseOptionalGoal(VitaminB12Goal),
            ParseOptionalGoal(VitaminCGoal),
            ParseOptionalGoal(VitaminDGoal),
            ParseOptionalGoal(VitaminAGoal),
            ParseOptionalGoal(VitaminB6Goal),
            ParseOptionalGoal(FolateGoal),
            ParseOptionalGoal(CalciumGoal),
            ParseOptionalGoal(MagnesiumGoal),
            ParseOptionalGoal(ZincGoal),
            ParseOptionalGoal(PotassiumGoal));
    }

    /// <summary>Whether the stored tag list contains one tag, compared case-insensitively and ignoring padding.</summary>
    private static bool HasTag(string tags, DietaryTag tag)
    {
        return tags.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Any(value => string.Equals(value, tag.ToString(), StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>A goal value, where an empty field means the target is not set.</summary>
    private static float? ParseOptionalGoal(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;

        if (float.TryParse(value, NumberStyles.Float, CultureInfo.CurrentCulture, out var current))
            return Math.Max(0f, current);

        return float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var invariant)
            ? Math.Max(0f, invariant)
            : null;
    }

    /// <summary>A target for reading, with the separator the rest of the app uses. The field keeps plain digits.</summary>
    private static string Grouped(string goal) =>
        ParseOptionalGoal(goal) is { } value ? value.ToString("#,0.##", CultureInfo.CurrentCulture) : goal;

    /// <summary>A goal value as the field's text, showing that it is unset rather than a zero the user never entered.</summary>
    private static string FormatGoal(float? value)
    {
        return value is > 0f ? value.Value.ToString("0.##", CultureInfo.CurrentCulture) : string.Empty;
    }

    /// <summary>Recalculates the targets when the goal changes.</summary>
    partial void OnGoalChanged(UserGoal value)
    {
        var selected = GoalOptions.FirstOrDefault(option => option.Value == value);
        if (selected is not null && SelectedGoalOption?.Value != value)
            SelectedGoalOption = selected;

        if (value is not (UserGoal.FatLoss or UserGoal.Strength))
            WeightGoalPace = WeightGoalPace.Steady;

        OnPropertyChanged(nameof(IsGoalPaceVisible));
        RefreshCalculatedTargets();
    }

    /// <summary>Recalculates the targets when the pace changes.</summary>
    partial void OnWeightGoalPaceChanged(WeightGoalPace value)
    {
        var selected = WeightGoalPaceOptions.FirstOrDefault(option => option.Value == value);
        if (selected is not null && SelectedWeightGoalPaceOption?.Value != value)
            SelectedWeightGoalPaceOption = selected;

        RefreshCalculatedTargets();
    }

    /// <summary>Keeps the goal selection in step with the chosen option.</summary>
    partial void OnSelectedGoalOptionChanged(SelectionOption<UserGoal>? value)
    {
        if (value is not null && Goal != value.Value)
            Goal = value.Value;
    }

    /// <summary>Keeps the pace selection in step with the chosen option.</summary>
    partial void OnSelectedWeightGoalPaceOptionChanged(SelectionOption<WeightGoalPace>? value)
    {
        if (value is not null && WeightGoalPace != value.Value)
            WeightGoalPace = value.Value;
    }
}
