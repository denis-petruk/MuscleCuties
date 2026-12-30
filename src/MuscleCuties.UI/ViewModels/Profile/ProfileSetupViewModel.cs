using System.Text.Json;
using MuscleCuties.Contracts.Onboarding;
using MuscleCuties.Core.Domain.Auth;
using MuscleCuties.Core.Models.Enums.Users;
using MuscleCuties.Core.Models.Enums.Workout;
using MuscleCuties.UI.Models.UI.Common;
using MuscleCuties.UI.Models.UI.Workout;
using MuscleCuties.UseCases.Features.Onboarding.ProfileSetup;
using MuscleCuties.UseCases.Features.Onboarding.Quiz;
using MuscleCuties.UseCases.Features.Workout.Contracts;
using MuscleCuties.UseCases.Features.Workout.Planning;

namespace MuscleCuties.UI.ViewModels.Profile;

/// <summary>The first-run setup form: height and weight in the chosen system, birth date, goal and activity, saved as</summary>
/// the profile before the app opens.</summary>
public partial class ProfileSetupViewModel : ObservableObject
{
    private const int InchesPerFoot = 12;
    private const float CentimetersPerInch = 2.54f;
    private const float KilogramsPerPound = 0.453592f;
    private const string CyclePhaseNotSureKey = "NotSure";

    private readonly Func<Task> _navigateAfterSetupAsync;
    private readonly Func<Task> _navigateBackAsync;
    private readonly IProfileSetupUseCase _useCase;
    private readonly IOnboardingQuizUseCase? _onboardingQuizUseCase;
    private readonly Func<Task>? _navigateToLoginAsync;
    // Only where the empty picker opens. It is never an answer: that needs BirthDateConfirmed.
    [ObservableProperty] private DateTime _birthDate = DateTime.Today.AddYears(-25);

    /// <summary>True once the user picked a full date or a saved one was loaded. The picker sets it.</summary>
    [ObservableProperty] private bool _birthDateConfirmed;
    [ObservableProperty] private int _cycleLength = 28;
    [ObservableProperty] private string _errorMessage = string.Empty;
    private bool _hasLoadedProfile;
    private readonly Func<string?>? _readFormDraft;
    private readonly Func<string, Task>? _saveFormDraftAsync;
    private readonly TimeSpan _formDraftDelay;
    private readonly Func<bool>? _needsPassword;
    private readonly Action<string>? _setPassword;
    private readonly Func<string, Task>? _navigateToExistingLoginAsync;
    private int _formDraftVersion;
    [ObservableProperty] private bool _isBusy;

    [ObservableProperty] private string _name = string.Empty;
    [ObservableProperty] private string _profileImagePath = string.Empty;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAnsweredFeet))]
    private int _selectedFeet;
    [ObservableProperty] private SelectionOption<UserGoal>? _selectedGoalOption;

    [ObservableProperty] private int _selectedHeightCm;
    [ObservableProperty] private int _selectedInches;

    [ObservableProperty] private int _selectedWeightKg;
    [ObservableProperty] private int _selectedWeightLbs;

    /// <summary>True on a reopened sign-up, whose password was never kept on the device.</summary>
    [ObservableProperty] private bool _isPasswordRequired;
    [ObservableProperty] private string _password = string.Empty;
    [ObservableProperty] private string _passwordError = string.Empty;

    /// <summary>True once the server refused the sign-up as already taken: only signing in is left to do.</summary>
    [ObservableProperty] private bool _isSignInOffered;
    private string _signInEmail = string.Empty;

    // Field-level validation: every gap is reported next to the control that owns it, and all gaps
    // are reported by a single Continue press instead of one per attempt.
    [ObservableProperty] private string _nameError = string.Empty;
    [ObservableProperty] private string _birthDateError = string.Empty;
    [ObservableProperty] private string _heightError = string.Empty;
    [ObservableProperty] private string _weightError = string.Empty;
    [ObservableProperty] private string _strengthActivityError = string.Empty;

    /// <summary>True while the footer line lists what is still missing, so it shrinks as gaps are filled.</summary>
    private bool _showsMissingSummary;

    /// <summary>False while a new account is being made: the sign-up button already carried the acceptance notice.</summary>
    [ObservableProperty] private bool _isConsentAsked = true;

    /// <summary>The optional training goal chosen on B06; empty until one is picked.</summary>
    [ObservableProperty] private string _selectedTrainingGoalKey = string.Empty;
    /// <summary>Where she trains. A gym is only the visible starting choice; the plan uses what is selected here.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsGymSelected), nameof(IsHomeDumbbellsSelected), nameof(IsNoEquipmentSelected))]
    private Equipment _selectedEquipment = Equipment.FullGym;

    /// <summary>The optional current cycle phase chosen on B07; NotSure keeps the form neutral.</summary>
    [ObservableProperty] private string _selectedCyclePhaseKey = CyclePhaseNotSureKey;

    [ObservableProperty] private bool _useMetricSystem = true;
    [ObservableProperty] private ObservableCollection<WorkoutActivityOptionItem> _workoutActivityOptions = new();

    /// <summary>Takes the setup use case, the callback that opens the app after setup, the back callback and
    /// the optional fresh-journey completion that retires the questionnaire.</summary>
    public ProfileSetupViewModel(
        IProfileSetupUseCase useCase,
        Func<Task> navigateToQuizAsync,
        Func<Task>? navigateBackAsync = null,
        IOnboardingQuizUseCase? onboardingQuizUseCase = null,
        Func<Task>? navigateToLoginAsync = null,
        Func<string?>? readFormDraft = null,
        Func<string, Task>? saveFormDraftAsync = null,
        TimeSpan? formDraftDelay = null,
        Func<bool>? needsPassword = null,
        Action<string>? setPassword = null,
        Func<string, Task>? navigateToExistingLoginAsync = null)
    {
        _needsPassword = needsPassword;
        _setPassword = setPassword;
        _navigateToExistingLoginAsync = navigateToExistingLoginAsync;
        _readFormDraft = readFormDraft;
        _saveFormDraftAsync = saveFormDraftAsync;
        _formDraftDelay = formDraftDelay ?? TimeSpan.FromMilliseconds(400);
        _useCase = useCase;
        _navigateAfterSetupAsync = navigateToQuizAsync;
        _navigateBackAsync = navigateBackAsync ?? (() => Task.CompletedTask);
        _onboardingQuizUseCase = onboardingQuizUseCase;
        _navigateToLoginAsync = navigateToLoginAsync;
        ContinueCommand = new AsyncRelayCommand(ContinueAsync, () => !IsBusy);
        BackCommand = new AsyncRelayCommand(BackAsync, () => !IsBusy);
        LoadDataCommand = new AsyncRelayCommand(LoadDataAsync);
        SelectMetricUnitsCommand = new RelayCommand(() => UseMetricSystem = true);
        SelectImperialUnitsCommand = new RelayCommand(() => UseMetricSystem = false);
        ToggleWorkoutActivityCommand = new RelayCommand<WorkoutActivityOptionItem>(ToggleWorkoutActivity);
        SelectTrainingGoalCommand = new RelayCommand<string>(SelectTrainingGoal);
        SelectCyclePhaseCommand = new RelayCommand<string>(SelectCyclePhase);
        WorkoutActivityOptions = ProfileWorkoutActivityOptions.Build(new HashSet<WorkoutActivityDto>());
    }

    /// <summary>The earliest birth date the form accepts.</summary>
    public DateTime MinBirthDate { get; } = DateTime.Today.AddYears(-100);
    /// <summary>The latest birth date the picker offers. The 18+ rule is checked on the chosen date, so a younger
    /// user sees why she cannot continue instead of having her date moved to an allowed one.</summary>
    public DateTime MaxBirthDate { get; } = DateTime.Today;

    /// <summary>The height values in centimetres.</summary>
    public List<int> MetricHeightOptions { get; } = Enumerable.Range(100, 121).ToList();
    /// <summary>The feet values.</summary>
    public List<int> FeetOptions { get; } = Enumerable.Range(4, 4).ToList();
    /// <summary>The inch values.</summary>
    public List<int> InchesOptions { get; } = Enumerable.Range(0, 12).ToList();
    /// <summary>The weight values in kilograms.</summary>
    public List<int> MetricWeightOptions { get; } = Enumerable.Range(30, 171).ToList();
    /// <summary>The weight values in pounds.</summary>
    public List<int> ImperialWeightOptions { get; } = Enumerable.Range(66, 375).ToList();

    /// <summary>Selectable goals with their localized labels.</summary>
    public IReadOnlyList<SelectionOption<UserGoal>> GoalOptions { get; } =
    [
        new(UserGoal.FatLoss, "Fat Loss"),
        new(UserGoal.MuscleTone, "Muscle Tone"),
        new(UserGoal.Strength, "Profile_NutritionSettings_GoalStrength"),
        new(UserGoal.MaintainHealth, "Maintain Health")
    ];

    /// <summary>True when imperial units are chosen.</summary>
    public bool UseImperialSystem => !UseMetricSystem;

    // Measurements start unanswered so an untouched form can never save the old seeded defaults.
    /// <summary>Height only counts as answered once a value above zero is entered, so an untouched form can never save the</summary>
    /// seeded defaults.</summary>
    public bool HasAnsweredHeight => UseMetricSystem ? SelectedHeightCm > 0 : SelectedFeet > 0;
    /// <summary>True once feet are chosen, which makes zero inches an answer.</summary>
    public bool HasAnsweredFeet => SelectedFeet > 0;
    /// <summary>The same rule for weight, which also starts unanswered.</summary>
    public bool HasAnsweredWeight => UseMetricSystem ? SelectedWeightKg > 0 : SelectedWeightLbs > 0;

    /// <summary>The activity choices grouped into their sections for the picker, rebuilt whenever the selection changes.</summary>
    public IReadOnlyList<WorkoutActivityGroupSection> GroupedWorkoutActivityOptions { get; private set; } = [];

    /// <summary>The resource key for the weight unit this system enters.</summary>
    public string WeightUnit => UseMetricSystem ? "Common_Unit_Kg" : "Common_Unit_Lbs";
    /// <summary>An avatar is shown only while its file still exists, so a deleted picture does not leave an empty frame.</summary>
    public bool HasProfileImage => !string.IsNullOrWhiteSpace(ProfileImagePath) && File.Exists(ProfileImagePath);
    /// <summary>True when no photo was picked.</summary>
    public bool HasNoProfileImage => !HasProfileImage;
    /// <summary>The avatar path when there is a usable one, empty when there is not.</summary>
    public string ProfileImageSource => HasProfileImage ? ProfileImagePath : string.Empty;

    public float Height
    {
        get => UseMetricSystem ? SelectedHeightCm : (SelectedFeet * InchesPerFoot + SelectedInches) * CentimetersPerInch;
        set => SelectedHeightCm = (int)value;
    }

    public float Weight
    {
        get => UseMetricSystem ? SelectedWeightKg : SelectedWeightLbs * KilogramsPerPound;
        set => SelectedWeightKg = (int)value;
    }

    /// <summary>Saves the profile and continues.</summary>
    public AsyncRelayCommand ContinueCommand { get; }
    /// <summary>Loads the setup draft.</summary>
    public AsyncRelayCommand LoadDataCommand { get; }
    /// <summary>Chooses metric units.</summary>
    public RelayCommand SelectMetricUnitsCommand { get; }
    /// <summary>Chooses imperial units.</summary>
    public RelayCommand SelectImperialUnitsCommand { get; }
    /// <summary>Toggles a workout activity.</summary>
    public RelayCommand<WorkoutActivityOptionItem> ToggleWorkoutActivityCommand { get; }
    /// <summary>Picks an optional training goal chip; tapping the current one clears it.</summary>
    public RelayCommand<string> SelectTrainingGoalCommand { get; }
    public bool IsGymSelected => SelectedEquipment == Equipment.FullGym;
    public bool IsHomeDumbbellsSelected => SelectedEquipment == Equipment.HomeDumbbellsBands;
    /// <summary>True without equipment, where the form says that a plan needs something to pull.</summary>
    public bool IsNoEquipmentSelected => SelectedEquipment == Equipment.Bodyweight;
    /// <summary>Picks an optional current cycle phase chip on the combined form.</summary>
    public RelayCommand<string> SelectCyclePhaseCommand { get; }

    /// <summary>True when the Build strength goal chip is selected.</summary>
    public bool IsStrengthGoalSelected => SelectedTrainingGoalKey == "Strength";
    /// <summary>True when the Feel more active goal chip is selected.</summary>
    public bool IsFeelMoreActiveGoalSelected => SelectedTrainingGoalKey == "Active";
    /// <summary>True when the Build a routine goal chip is selected.</summary>
    public bool IsBuildRoutineGoalSelected => SelectedTrainingGoalKey == "Routine";
    /// <summary>True when the Menstrual cycle preference chip is selected.</summary>
    public bool IsMenstrualSelected => SelectedCyclePhaseKey == "Menstrual";
    /// <summary>True when the Follicular cycle preference chip is selected.</summary>
    public bool IsFollicularSelected => SelectedCyclePhaseKey == "Follicular";
    /// <summary>True when the Ovulatory cycle preference chip is selected.</summary>
    public bool IsOvulatorySelected => SelectedCyclePhaseKey == "Ovulatory";
    /// <summary>True when the Luteal cycle preference chip is selected.</summary>
    public bool IsLutealSelected => SelectedCyclePhaseKey == "Luteal";
    /// <summary>True when the neutral Not sure cycle preference chip is selected.</summary>
    public bool IsNotSureSelected => SelectedCyclePhaseKey == CyclePhaseNotSureKey;
    /// <summary>True when a cycle preference was chosen; false for Not sure.</summary>
    public bool HasChosenCyclePhase => SelectedCyclePhaseKey != CyclePhaseNotSureKey;

    /// <summary>Saves the profile.</summary>
    public AsyncRelayCommand SaveCommand => ContinueCommand;

    /// <summary>Fills the form from an existing profile.</summary>
    private async Task LoadDataAsync()
    {
        if (IsBusy)
            return;

        IsBusy = true;
        ErrorMessage = string.Empty;
        try
        {
            var result = await _useCase.LoadAsync();
            IsConsentAsked = !result.HasPendingRegistration;
            IsPasswordRequired = result.HasPendingRegistration && _needsPassword?.Invoke() == true;
            if (result.HasPendingRegistration)
            {
                if (TryRestoreFormDraft())
                    return;

                if (result.Profile is { } staged)
                {
                    Name = staged.Name;
                    ApplyLoadedBirthDate(staged.BirthDate);
                    ProfileImagePath = staged.ProfileImagePath;
                    CycleLength = staged.CycleLength;
                    UseMetricSystem = staged.UseMetricSystem;
                    SelectedHeightCm = (int)staged.HeightCm;
                    SelectedWeightKg = (int)staged.WeightKg;
                    var totalInches = (int)Math.Round(staged.HeightCm / CentimetersPerInch);
                    SelectedFeet = totalInches / InchesPerFoot;
                    SelectedInches = totalInches % InchesPerFoot;
                    SelectedWeightLbs = (int)Math.Round(staged.WeightKg / KilogramsPerPound);

                    var selectedOptions = ProfileWorkoutActivityOptions.Build(
                        staged.SelectedActivityTypes.Select(value => (WorkoutActivityDto)value).ToHashSet());
                    foreach (var option in WorkoutActivityOptions)
                        option.IsSelected = selectedOptions.Any(s => s.ActivityType == option.ActivityType && s.IsSelected);
                }
                else if (!string.IsNullOrWhiteSpace(result.PendingUsername))
                {
                    Name = result.PendingUsername;
                }

                return;
            }

            var profile = result.Profile;
            if (profile is null)
                return;

            Name = profile.Name;
            ApplyLoadedBirthDate(profile.BirthDate);
            ProfileImagePath = profile.ProfileImagePath;
            var selectedActivities = profile.SelectedActivityTypes
                .Select(value => (WorkoutActivityDto)value).ToHashSet();
            var loadedOptions = ProfileWorkoutActivityOptions.Build(selectedActivities);
            foreach (var option in WorkoutActivityOptions)
                option.IsSelected =
                    loadedOptions.Any(loaded => loaded.ActivityType == option.ActivityType && loaded.IsSelected);
            _hasLoadedProfile = true;
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"[ProfileSetupViewModel] Load failed ({ex.GetType().Name}).");
            ErrorMessage = "Onboarding_ProfileSetup_LoadError";
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>Refreshes the command states when busy changes.</summary>
    partial void OnIsBusyChanged(bool value)
    {
        ContinueCommand.NotifyCanExecuteChanged();
        BackCommand.NotifyCanExecuteChanged();
    }

    /// <summary>Leaves an incomplete onboarding session and returns to sign-in, clearing the session first.</summary>
    private async Task BackAsync()
    {
        if (IsBusy)
            return;

        try
        {
            await _navigateBackAsync();
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"[ProfileSetupViewModel] Back navigation failed ({ex.GetType().Name}).");
        }
    }

    /// <summary>Converts the shown height and weight when the units change.</summary>
    partial void OnUseMetricSystemChanged(bool value)
    {
        if (value)
        {
            if (SelectedHeightCm == 0 && SelectedFeet > 0)
                SelectedHeightCm = Math.Clamp(
                    (int)Math.Round((SelectedFeet * InchesPerFoot + SelectedInches) * CentimetersPerInch), 100, 220);
            if (SelectedWeightKg == 0 && SelectedWeightLbs > 0)
                SelectedWeightKg = Math.Clamp((int)Math.Round(SelectedWeightLbs * KilogramsPerPound), 30, 200);
        }
        else
        {
            if (SelectedFeet == 0 && SelectedHeightCm > 0)
            {
                var totalInches = (int)Math.Round(SelectedHeightCm / CentimetersPerInch);
                SelectedFeet = Math.Clamp(totalInches / InchesPerFoot, 4, 7);
                SelectedInches = Math.Clamp(totalInches % InchesPerFoot, 0, 11);
            }

            if (SelectedWeightLbs == 0 && SelectedWeightKg > 0)
                SelectedWeightLbs = Math.Clamp((int)Math.Round(SelectedWeightKg / KilogramsPerPound), 66, 440);
        }

        OnPropertyChanged(nameof(WeightUnit));
        OnPropertyChanged(nameof(UseImperialSystem));
    }

    /// <summary>Keeps the imperial height in step.</summary>
    partial void OnSelectedHeightCmChanged(int value)
    {
        if (value > 0 && HeightError == HeightRequiredError)
            HeightError = string.Empty;
    }

    /// <summary>Keeps the metric height in step.</summary>
    partial void OnSelectedFeetChanged(int value)
    {
        if (value > 0 && HeightError == HeightRequiredError)
            HeightError = string.Empty;
    }

    /// <summary>Keeps the imperial weight in step.</summary>
    partial void OnSelectedWeightKgChanged(int value)
    {
        if (value > 0 && WeightError == WeightRequiredError)
            WeightError = string.Empty;
    }

    /// <summary>Keeps the metric weight in step.</summary>
    partial void OnSelectedWeightLbsChanged(int value)
    {
        if (value > 0 && WeightError == WeightRequiredError)
            WeightError = string.Empty;
    }

    /// <summary>Republishes the goal chip states when the chosen goal changes.</summary>
    partial void OnSelectedTrainingGoalKeyChanged(string value)
    {
        OnPropertyChanged(nameof(IsStrengthGoalSelected));
        OnPropertyChanged(nameof(IsFeelMoreActiveGoalSelected));
        OnPropertyChanged(nameof(IsBuildRoutineGoalSelected));
    }

    /// <summary>Republishes the cycle phase chip states when the chosen phase changes.</summary>
    partial void OnSelectedCyclePhaseKeyChanged(string value)
    {
        OnPropertyChanged(nameof(IsMenstrualSelected));
        OnPropertyChanged(nameof(IsFollicularSelected));
        OnPropertyChanged(nameof(IsOvulatorySelected));
        OnPropertyChanged(nameof(IsLutealSelected));
        OnPropertyChanged(nameof(IsNotSureSelected));
        OnPropertyChanged(nameof(HasChosenCyclePhase));
    }

    /// <summary>Picks where she trains; one choice is always selected.</summary>
    [RelayCommand]
    private void SelectEquipment(string? level)
    {
        if (Enum.TryParse<Equipment>(level, out var equipment) && Enum.IsDefined(equipment))
            SelectedEquipment = equipment;
    }

    /// <summary>Picks a goal or clears it when the same chip is tapped again.</summary>
    private void SelectTrainingGoal(string? key)
    {
        if (string.IsNullOrEmpty(key))
            return;
        SelectedTrainingGoalKey = SelectedTrainingGoalKey == key ? string.Empty : key;
    }

    /// <summary>Picks one cycle phase chip, replacing any earlier choice.</summary>
    private void SelectCyclePhase(string? key)
    {
        if (string.IsNullOrEmpty(key))
            return;
        SelectedCyclePhaseKey = key;
    }

    /// <summary>Clears the password error once the password meets the rules of Create account.</summary>
    partial void OnPasswordChanged(string value)
    {
        if (AuthInputValidator.IsStrongPassword(value))
            PasswordError = string.Empty;
    }

    /// <summary>Opens Log in with the email of the sign-up that turned out to be taken.</summary>
    [RelayCommand]
    private Task SignInInsteadAsync() => _navigateToExistingLoginAsync?.Invoke(_signInEmail) ?? Task.CompletedTask;

    /// <summary>Clears the missing-name error as soon as a name is typed.</summary>
    partial void OnNameChanged(string value)
    {
        if (!string.IsNullOrWhiteSpace(value))
            NameError = string.Empty;
    }

    /// <summary>Clears the missing-date error once a date is chosen.</summary>
    partial void OnBirthDateConfirmedChanged(bool value)
    {
        if (value && BirthDateError == BirthDateRequiredError)
            BirthDateError = string.Empty;
    }

    /// <summary>Refreshes the age shown for the birth date.</summary>
    partial void OnBirthDateChanged(DateTime value)
    {
        var today = DateTime.Today;
        var age = today.Year - value.Year;
        if (value.Date > today.AddYears(-age))
            age--;

        if (age < 18)
            BirthDateError = AgeErrorKey;
        // Clear only the age error this handler raised, so a corrected date never leaves it behind.
        else if (BirthDateError == AgeErrorKey)
            BirthDateError = string.Empty;
    }

    private const string NameRequiredError = "Ui_Onboarding_Error_NameRequired";
    private const string AgeErrorKey = "Ui_Onboarding_Error_Age";
    private const string BirthDateRequiredError = "Ui_Onboarding_Error_BirthDateRequired";
    private const string HeightRequiredError = "Ui_Onboarding_Error_HeightRequired";
    private const string WeightRequiredError = "Ui_Onboarding_Error_WeightRequired";
    private const string StrengthRequiredError = "Ui_Onboarding_Error_StrengthRequired";

    /// <summary>Shows a stored birth date, which counts as an answer; an empty one leaves the field unanswered.</summary>
    private void ApplyLoadedBirthDate(DateTime birthDate)
    {
        if (birthDate != default)
            BirthDate = birthDate;
        BirthDateConfirmed = birthDate != default;
    }

    partial void OnPasswordErrorChanged(string value) => RefreshMissingSummary();
    partial void OnNameErrorChanged(string value) => RefreshMissingSummary();
    partial void OnBirthDateErrorChanged(string value) => RefreshMissingSummary();
    partial void OnHeightErrorChanged(string value) => RefreshMissingSummary();
    partial void OnWeightErrorChanged(string value) => RefreshMissingSummary();
    partial void OnStrengthActivityErrorChanged(string value) => RefreshMissingSummary();

    /// <summary>Names the gaps in one footer line, in page order: up to three by name, a longer list as the first two and
    /// a count.</summary>
    private void RefreshMissingSummary()
    {
        if (!_showsMissingSummary)
            return;

        var missing = new List<string>();
        void Add(string error, string labelKey)
        {
            if (error.Length > 0)
                missing.Add(UiTextCatalog.Get(labelKey));
        }

        Add(PasswordError, "Bloom_ProfileSetup_Missing_Password");
        Add(NameError, "Bloom_ProfileSetup_Missing_Name");
        Add(BirthDateError, BirthDateError == AgeErrorKey
            ? "Bloom_ProfileSetup_Missing_AdultBirthDate"
            : "Bloom_ProfileSetup_Missing_BirthDate");
        Add(HeightError, "Bloom_ProfileSetup_Missing_Height");
        Add(WeightError, "Bloom_ProfileSetup_Missing_Weight");
        Add(StrengthActivityError, "Bloom_ProfileSetup_Missing_Strength");

        if (missing.Count == 0)
        {
            _showsMissingSummary = false;
            ErrorMessage = string.Empty;
            return;
        }

        ErrorMessage = missing.Count <= 3
            ? UiTextCatalog.Format("Bloom_ProfileSetup_MissingFormat", string.Join(", ", missing))
            : UiTextCatalog.Format("Bloom_ProfileSetup_MissingMoreFormat",
                string.Join(", ", missing.Take(2)), missing.Count - 2);
    }

    /// <summary>Validates the form, saves the profile and moves on; anything refused stays on the page as field errors.</summary>
    private async Task ContinueAsync()
    {
        // The combined form has exactly one final submission: a second tap while the first save is in
        // flight must not save or navigate again.
        if (IsBusy)
            return;

        IsBusy = true;
        _showsMissingSummary = false;
        ErrorMessage = string.Empty;
        try
        {
            ClearFieldErrors();

            if (IsPasswordRequired && !AuthInputValidator.IsStrongPassword(Password))
                PasswordError = Password.Length == 0
                    ? "Ui_Auth_Error_PasswordRequired"
                    : "Auth_Register_PasswordRequirements";
            // The save refuses an empty name, so it is asked for here beside its field.
            if (string.IsNullOrWhiteSpace(Name))
                NameError = NameRequiredError;
            if (!BirthDateConfirmed || BirthDate == default)
                BirthDateError = BirthDateRequiredError;
            if (!HasAnsweredHeight)
                HeightError = HeightRequiredError;
            if (!HasAnsweredWeight)
                WeightError = WeightRequiredError;

            var selectedActivities = WorkoutActivityOptions
                .Where(option => option.IsSelected)
                .Select(option => (int)option.ActivityType)
                .ToArray();

            if (!WorkoutActivityOptions.Any(option => option.IsSelected && WorkoutPlanningConstants.IsStrengthActivity(option.ActivityType)))
                StrengthActivityError = StrengthRequiredError;

            // Every gap is reported in one pass, beside its own control; nothing is saved while any
            // answer the planner depends on is missing.
            if (PasswordError.Length > 0 || NameError.Length > 0 || BirthDateError.Length > 0 || HeightError.Length > 0 || WeightError.Length > 0 ||
                StrengthActivityError.Length > 0)
            {
                _showsMissingSummary = true;
                RefreshMissingSummary();
                return;
            }

            if (IsPasswordRequired)
                _setPassword?.Invoke(Password);

            var heightCm = UseMetricSystem
                ? SelectedHeightCm
                : (SelectedFeet * InchesPerFoot + SelectedInches) * CentimetersPerInch;

            var weightKg = UseMetricSystem
                ? SelectedWeightKg
                : SelectedWeightLbs * KilogramsPerPound;

            var result = await _useCase.SaveAndPrepareQuizAsync(new ProfileSetupDraft(
                Name, BirthDate, heightCm, weightKg, ProfileImagePath,
                CycleLength, selectedActivities, UseMetricSystem,
                _hasLoadedProfile));
            if (!result.Succeeded)
            {
                ErrorMessage = result.ErrorMessage ??
                    (result.Error == ProfileSetupError.AccountMissing
                        ? "Ui_Onboarding_Error_SetupFailed"
                        : "Auth_Register_Error_InvalidProfile");
                return;
            }

            if (_onboardingQuizUseCase is not null)
            {
                // The combined profile form is the last onboarding step: the retired questionnaire is
                // answered from its optional chips and neutral defaults, so a fresh journey asks zero
                // training questions.
                var goal = SelectedTrainingGoalKey == "Strength" ? UserGoal.Strength : (UserGoal?)null;
                var commit = await _onboardingQuizUseCase.CompleteFreshJourneyAsync(
                    goal, SelectedCyclePhaseKey, SelectedEquipment, CancellationToken.None);
                if (!commit.Succeeded)
                {
                    ErrorMessage = commit.ErrorMessage ?? "Ui_Onboarding_Error_SetupFailed";
                    if (commit.SignInEmail is { } email)
                    {
                        _signInEmail = email;
                        Password = string.Empty;
                        IsSignInOffered = true;
                    }
                    return;
                }
                if (commit.AccountCreatedNeedsLogin)
                {
                    await (_navigateToLoginAsync ?? _navigateAfterSetupAsync)();
                    return;
                }
            }

            await _navigateAfterSetupAsync();
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"[ProfileSetupViewModel] Setup failed ({ex.GetType().Name}).");
            ErrorMessage = "Ui_Onboarding_Error_SetupFailed";
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>Returns from onboarding to sign-in without saving the unfinished profile.</summary>
    public AsyncRelayCommand BackCommand { get; }

    /// <summary>Drops the per-field errors so a retry starts from a clean form rather than showing stale complaints.</summary>
    private void ClearFieldErrors()
    {
        PasswordError = string.Empty;
        NameError = string.Empty;
        // The age error belongs to the birthday field and survives a Continue press until fixed.
        if (BirthDateError != AgeErrorKey)
            BirthDateError = string.Empty;
        HeightError = string.Empty;
        WeightError = string.Empty;
        StrengthActivityError = string.Empty;
    }

    /// <summary>Turns one activity on or off and keeps the grouped sections in step with the selection.</summary>
    private void ToggleWorkoutActivity(WorkoutActivityOptionItem? item)
    {
        if (item is null)
            return;

        ErrorMessage = ProfileWorkoutActivityOptions.ToggleSelection(WorkoutActivityOptions, item);
        if (WorkoutActivityOptions.Any(option => option.IsSelected && WorkoutPlanningConstants.IsStrengthActivity(option.ActivityType)))
            StrengthActivityError = string.Empty;
        if (ErrorMessage.Length == 0)
            RefreshMissingSummary();
        QueueFormDraft();
    }

    /// <summary>The form as typed so far.</summary>
    private sealed record FormDraft(
        string Name, DateTime? BirthDate, bool UseMetricSystem, int HeightCm, int WeightKg, int Feet, int Inches,
        int WeightLbs, int[] Activities, string TrainingGoalKey, string CyclePhaseKey, Equipment Equipment,
        string ProfileImagePath, int CycleLength);

    /// <summary>Keeps every answer as it is given, so an app closed before Save opens on the same form.</summary>
    protected override void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName is nameof(Name) or nameof(BirthDate) or nameof(BirthDateConfirmed) or nameof(UseMetricSystem)
            or nameof(SelectedHeightCm) or nameof(SelectedWeightKg) or nameof(SelectedFeet) or nameof(SelectedInches)
            or nameof(SelectedWeightLbs) or nameof(SelectedTrainingGoalKey) or nameof(SelectedCyclePhaseKey)
            or nameof(SelectedEquipment) or nameof(ProfileImagePath) or nameof(CycleLength))
            QueueFormDraft();
    }

    /// <summary>Saves once typing pauses. Values the page fills in itself while loading are not answers.</summary>
    private async void QueueFormDraft()
    {
        if (_saveFormDraftAsync is null || IsBusy)
            return;

        var version = ++_formDraftVersion;
        try
        {
            await Task.Delay(_formDraftDelay);
            if (version != _formDraftVersion)
                return;

            await _saveFormDraftAsync(JsonSerializer.Serialize(new FormDraft(
                Name, BirthDateConfirmed ? BirthDate : null, UseMetricSystem, SelectedHeightCm, SelectedWeightKg,
                SelectedFeet, SelectedInches, SelectedWeightLbs,
                WorkoutActivityOptions.Where(option => option.IsSelected).Select(option => (int)option.ActivityType)
                    .ToArray(),
                SelectedTrainingGoalKey, SelectedCyclePhaseKey, SelectedEquipment, ProfileImagePath, CycleLength)));
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"[ProfileSetupViewModel] Form draft not kept ({ex.GetType().Name}).");
        }
    }

    /// <summary>Fills the form with what was typed before the app was closed.</summary>
    private bool TryRestoreFormDraft()
    {
        if (_readFormDraft?.Invoke() is not { Length: > 0 } json)
            return false;

        FormDraft? draft;
        try
        {
            draft = JsonSerializer.Deserialize<FormDraft>(json);
        }
        catch (JsonException)
        {
            return false;
        }
        if (draft is null)
            return false;

        Name = draft.Name;
        ApplyLoadedBirthDate(draft.BirthDate ?? default);
        // Units first: changing them converts whichever measurements are already there.
        UseMetricSystem = draft.UseMetricSystem;
        SelectedHeightCm = draft.HeightCm;
        SelectedWeightKg = draft.WeightKg;
        SelectedFeet = draft.Feet;
        SelectedInches = draft.Inches;
        SelectedWeightLbs = draft.WeightLbs;
        SelectedTrainingGoalKey = draft.TrainingGoalKey;
        SelectedCyclePhaseKey = draft.CyclePhaseKey;
        SelectedEquipment = draft.Equipment;
        ProfileImagePath = draft.ProfileImagePath;
        CycleLength = draft.CycleLength;
        foreach (var option in WorkoutActivityOptions)
            option.IsSelected = draft.Activities.Contains((int)option.ActivityType);
        return true;
    }

    /// <summary>Stores the chosen avatar and republishes everything that depends on whether a picture exists.</summary>
    public void SetProfileImage(string? imagePath)
    {
        ProfileImagePath = string.IsNullOrWhiteSpace(imagePath) ? string.Empty : imagePath.Trim();
        ErrorMessage = string.Empty;
        RefreshMissingSummary();
    }

    /// <summary>Follows the activity options when they are replaced.</summary>
    partial void OnWorkoutActivityOptionsChanged(ObservableCollection<WorkoutActivityOptionItem> value)
    {
        GroupedWorkoutActivityOptions = ProfileWorkoutActivityOptions.BuildGroups(value);
        OnPropertyChanged(nameof(GroupedWorkoutActivityOptions));
    }


    /// <summary>Refreshes the photo state when the path changes.</summary>
    partial void OnProfileImagePathChanged(string value)
    {
        OnPropertyChanged(nameof(HasProfileImage));
        OnPropertyChanged(nameof(HasNoProfileImage));
        OnPropertyChanged(nameof(ProfileImageSource));
    }
}
