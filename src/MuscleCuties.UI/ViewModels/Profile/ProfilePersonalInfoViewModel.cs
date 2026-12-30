using MuscleCuties.Core.Domain.Auth;
using MuscleCuties.Core.Models.Enums.Users;
using MuscleCuties.UI.Models.UI.Common;
using MuscleCuties.UI.Services.Profile;
using MuscleCuties.UI.Services.Units;
using MuscleCuties.UI.ViewModels.Common;
using MuscleCuties.UseCases.Features.Caching;
using MuscleCuties.UseCases.Features.Profile.PersonalInfo.Contracts;
using MuscleCuties.UseCases.Features.Profile.UnitsDisplay.Contracts;

namespace MuscleCuties.UI.ViewModels.Profile;

/// <summary>The saved copy of the personal-info page: the stored profile and the units it is shown in. No photos.</summary>
public sealed record ProfilePersonalInfoSnapshot(string Email, PersonalInfoProfileDto? Profile,
    bool UseMetricHeight, bool UseMetricWeight);

/// <summary>The personal-info page: name and contact, birth date, body measurements in the chosen units, cycle</summary>
/// baselines and the password change, which is saved separately from the profile itself.</summary>
public partial class ProfilePersonalInfoViewModel : ObservableObject, IPageLoadAware
{
    private readonly IProfilePersonalInfoUseCase _useCase;
    private readonly IProfileUnitsUseCase _units;
    private readonly IProfileRefreshNotifier _refreshNotifier;

    // F06: height and weight are entered in the saved system and stored in cm/kg.
    private bool _useMetricHeight = true;
    private bool _useMetricWeight = true;
    // What was loaded, so an unedited field saves the stored value rather than its rounded display.
    private (string Text, float Value) _loadedHeight;
    private (string Text, float Value) _loadedWeight;
    private readonly Func<Task> _navigateBackAsync;
    private bool _hasContent;
    private string _initialSnapshot = string.Empty;
    private readonly CachedScreen<ProfilePersonalInfoSnapshot>? _snapshot;
    private readonly Func<CancellationToken, Task<Guid?>>? _accountIdProvider;
    private ScreenScope? _scope;
    internal static readonly ScreenSnapshotKey SnapshotKey = new("profile-personal-info", null, null, 1);
    private readonly ILocalCacheService? _snapshotCache;
    /// <summary>True once the server has answered in this visit, so the form is not built on an old copy.</summary>
    private bool _hasFreshRead;
    /// <summary>True while a stored or server copy is put on the form, as opposed to the person's own edits.</summary>
    private bool _isApplying;
    /// <summary>True while a server answer is laid over typed edits; the save bar waits for the finished form.</summary>
    private bool _isMerging;
    private FormValues _loadedForm = new(string.Empty, string.Empty, default, string.Empty, string.Empty, string.Empty,
        null, null);

    /// <summary>The fields this page edits. Goal and training experience are not among them.</summary>
    private sealed record FormValues(string Name, string Email, DateTime BirthDate, string Height, string Weight,
        string CycleLength, SelectionOption<int>? Pregnancy, SelectionOption<int>? Contraception);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsPageLoading))]
    private bool _isBusy;

    [ObservableProperty] private bool _isLoadError;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsSaveBar))]
    private string _statusMessage = string.Empty;
    /// <summary>True while a field differs from the saved copy. A typed password has its own button.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsSaveBar))]
    private bool _hasEditsToSave;
    [ObservableProperty] private bool _isStatusError;
    private bool _hasStoredBirthDate;
    private bool _birthDateWasExplicitlyChanged;
    [ObservableProperty] private DateTime _birthDate;
    [ObservableProperty] private string _cycleLength = string.Empty;
    [ObservableProperty] private string _email = string.Empty;
    [ObservableProperty] private UserGoal _goal;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HeightMeasurementText))]
    private string _heightCm = string.Empty;

    [ObservableProperty] private string _name = string.Empty;
    [ObservableProperty] private TrainingExperienceLevel _trainingExperienceLevel = TrainingExperienceLevel.Unknown;
    [ObservableProperty] private WeightGoalPace _weightGoalPace;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(WeightMeasurementText))]
    private string _weightKg = string.Empty;
    [ObservableProperty] private bool _isPasswordSectionOpen;
    [ObservableProperty] private string _currentPassword = string.Empty;
    [ObservableProperty] private string _newPassword = string.Empty;
    [ObservableProperty] private string _confirmNewPassword = string.Empty;
    [ObservableProperty] private string _passwordStatusMessage = string.Empty;
    [ObservableProperty] private bool _isPasswordStatusError;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CurrentPasswordToggleText))]
    private bool _isCurrentPasswordHidden = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NewPasswordToggleText))]
    private bool _isNewPasswordHidden = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ConfirmPasswordToggleText))]
    private bool _isConfirmPasswordHidden = true;

    [ObservableProperty] private SelectionOption<int>? _selectedPregnancyOption;
    [ObservableProperty] private SelectionOption<int>? _selectedContraceptionOption;

    /// <summary>Takes the use cases and the navigation callbacks.</summary>
    public ProfilePersonalInfoViewModel(
        IProfilePersonalInfoUseCase useCase,
        IProfileRefreshNotifier refreshNotifier,
        IProfileUnitsUseCase units,
        Func<Task> navigateBackAsync,
        BodyMeasurementClient? measurementClient = null,
        Func<Task>? navigatePrivacyAsync = null,
        ILocalCacheService? snapshotCache = null,
        TimeProvider? timeProvider = null,
        Func<CancellationToken, Task<Guid?>>? accountIdProvider = null)
    {
        _accountIdProvider = accountIdProvider;
        _snapshotCache = snapshotCache;
        _snapshot = snapshotCache is null
            ? null
            : new CachedScreen<ProfilePersonalInfoSnapshot>(snapshotCache, timeProvider ?? TimeProvider.System,
                SnapshotKey.Screen, SnapshotKey.SchemaVersion);
        OpenPasswordSectionCommand = new RelayCommand(() => IsPasswordSectionOpen = true);
        OpenPrivacyCommand = new AsyncRelayCommand(() => ProfileNavigationGuard.TryNavigateBackAsync(
            HasUnsavedChanges, ProfileDiscardPrompt.ConfirmAsync, navigatePrivacyAsync ?? (() => Task.CompletedTask)));
        _useCase = useCase;
        _units = units;
        _refreshNotifier = refreshNotifier;
        _navigateBackAsync = navigateBackAsync;
        _measurementClient = measurementClient;
        BackCommand = new AsyncRelayCommand(BackAsync);
        LoadDataCommand = new AsyncRelayCommand(LoadDataAsync);
        SaveCommand = new AsyncRelayCommand(SaveAsync);
        ChangePasswordCommand = new AsyncRelayCommand(ChangePasswordAsync);
        ToggleCurrentPasswordVisibilityCommand = new RelayCommand(() => IsCurrentPasswordHidden = !IsCurrentPasswordHidden);
        ToggleNewPasswordVisibilityCommand = new RelayCommand(() => IsNewPasswordHidden = !IsNewPasswordHidden);
        ToggleConfirmPasswordVisibilityCommand = new RelayCommand(() => IsConfirmPasswordHidden = !IsConfirmPasswordHidden);
        SelectedPregnancyOption = PregnancyOptions[0];
        SelectedContraceptionOption = ContraceptionOptions[0];
    }

    /// <summary>The first-load indicator; saving or changing the password leaves the loaded form on screen.</summary>
    public bool IsPageLoading => AppPageLoadGate.IsLoading(IsBusy, HasLoadedOnce);

    /// <inheritdoc />
    public bool IsContentPending => !HasLoadedOnce;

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
        }
    }
    /// <summary>True for an edited field or for a partly typed password change, since the passwords are sent on their own</summary>
    /// and would otherwise be lost without a warning.</summary>
    public bool HasUnsavedChanges =>
        HasLoadedOnce &&
        (HasFieldEdits ||
         !string.IsNullOrWhiteSpace(CurrentPassword) ||
         !string.IsNullOrWhiteSpace(NewPassword) ||
         !string.IsNullOrWhiteSpace(ConfirmNewPassword));

    private bool HasFieldEdits =>
        HasLoadedOnce && !string.Equals(BuildSnapshot(), _initialSnapshot, StringComparison.Ordinal);

    /// <summary>The save bar appears with an edit to save or a message to read, never on a page opened to look.</summary>
    public bool ShowsSaveBar => HasEditsToSave || !string.IsNullOrEmpty(StatusMessage);

    /// <summary>Every edit goes through here, so the save bar follows the fields as they are typed.</summary>
    protected override void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (!(_isApplying || _isMerging) && e.PropertyName is not (nameof(HasEditsToSave) or nameof(ShowsSaveBar)))
            HasEditsToSave = HasFieldEdits;
    }

    /// <summary>A message about a save has nothing left to say once the edit it was about is taken back.</summary>
    partial void OnHasEditsToSaveChanged(bool value)
    {
        if (!value && !IsBusy)
            StatusMessage = string.Empty;
    }

    /// <summary>The reveal button names what it will do to the field it sits on.</summary>
    public string CurrentPasswordToggleText =>
        UiTextCatalog.Get(IsCurrentPasswordHidden ? "Auth_ShowPassword" : "Auth_HidePassword");

    /// <summary>The reveal button's label for the new password field.</summary>
    public string NewPasswordToggleText =>
        UiTextCatalog.Get(IsNewPasswordHidden ? "Auth_ShowPassword" : "Auth_HidePassword");

    /// <summary>The reveal button's label for the confirmation field.</summary>
    public string ConfirmPasswordToggleText =>
        UiTextCatalog.Get(IsConfirmPasswordHidden ? "Auth_ShowPassword" : "Auth_HidePassword");

    /// <summary>Opens the password fields.</summary>
    public RelayCommand OpenPasswordSectionCommand { get; }
    /// <summary>Opens privacy settings, asking first when there are unsaved edits.</summary>
    public AsyncRelayCommand OpenPrivacyCommand { get; }

    /// <summary>Shows or hides the current password.</summary>
    public RelayCommand ToggleCurrentPasswordVisibilityCommand { get; }
    /// <summary>Shows or hides the new password.</summary>
    public RelayCommand ToggleNewPasswordVisibilityCommand { get; }
    /// <summary>Shows or hides the confirmation.</summary>
    public RelayCommand ToggleConfirmPasswordVisibilityCommand { get; }

    /// <summary>Hides all three password fields again, so a revealed password does not stay on screen after the page is</summary>
    /// left or the screen goes away.</summary>
    public void MaskSensitiveInputs()
    {
        IsCurrentPasswordHidden = true;
        IsNewPasswordHidden = true;
        IsConfirmPasswordHidden = true;
    }

    /// <summary>The profile snapshot used to detect changes.</summary>
    private string BuildSnapshot() =>
        $"{Name}|{Email}|{BirthDate:yyyy-MM-dd}|{HeightCm}|{WeightKg}|{CycleLength}|{SelectedPregnancyOption?.Value}|{SelectedContraceptionOption?.Value}";

    /// <summary>Leaves the page, asking first when there are unsaved changes.</summary>
    private async Task BackAsync() =>
        await ProfileNavigationGuard.TryNavigateBackAsync(HasUnsavedChanges, ProfileDiscardPrompt.ConfirmAsync,
            _navigateBackAsync);

    /// <summary>Pace applies only to the goals that use a weight target.</summary>
    public bool IsGoalPaceVisible => UsesWeightGoalPace(Goal);

    /// <summary>The pregnancy answers.</summary>
    public IReadOnlyList<SelectionOption<int>> PregnancyOptions { get; } =
    [
        new(0, "Prefer not to say"),
        new(1, "No"),
        new(2, "Yes")
    ];

    /// <summary>The contraception answers.</summary>
    public IReadOnlyList<SelectionOption<int>> ContraceptionOptions { get; } =
    [
        new(0, "Prefer not to say"),
        new(1, "Regular cycle (no hormonal contraception)"),
        new(2, "Hormonal contraception"),
        new(3, "Irregular cycle")
    ];

    /// <summary>F06: the entry hint names the unit the stored preference displays.</summary>
    public string HeightUnitLabel => UnitsFormatter.HeightUnitLabel(_useMetricHeight);

    /// <summary>The weight unit for this profile's chosen system.</summary>
    public string WeightUnitLabel => UnitsFormatter.WeightUnitLabel(_useMetricWeight);

    /// <summary>The stored height shown in the chosen units, so the summary matches what the fields are entered in.</summary>
    public string HeightMeasurementText => FormatMeasurement(HeightCm, HeightUnitLabel);

    /// <summary>The stored weight in the chosen units.</summary>
    public string WeightMeasurementText => FormatMeasurement(WeightKg, WeightUnitLabel);

    /// <summary>The earliest birth date the form accepts.</summary>
    public DateTime MinBirthDate { get; } = DateTime.Today.AddYears(-100);
    /// <summary>The latest birth date the form accepts.</summary>
    public DateTime MaxBirthDate { get; } = DateTime.Today.AddYears(-18);
    /// <summary>Loads the profile.</summary>
    public AsyncRelayCommand LoadDataCommand { get; }
    /// <summary>Saves the profile.</summary>
    public AsyncRelayCommand SaveCommand { get; }
    /// <summary>Changes the password.</summary>
    public AsyncRelayCommand ChangePasswordCommand { get; }
    /// <summary>Returns to the profile.</summary>
    public AsyncRelayCommand BackCommand { get; }

    /// <summary>Loads the profile and the unit preference it needs to display measurements. A saved copy shows at once,
    /// and the server answer then replaces every field the person has not touched.</summary>
    private async Task LoadDataAsync()
    {
        IsBusy = true;
        _hasFreshRead = false;
        IsLoadError = false;
        StatusMessage = string.Empty;
        IsStatusError = false;
        PasswordStatusMessage = string.Empty;
        IsPasswordStatusError = false;
        CurrentPassword = string.Empty;
        NewPassword = string.Empty;
        ConfirmNewPassword = string.Empty;
        MaskSensitiveInputs();
        IsPasswordSectionOpen = false;
        try
        {
            _scope = await ScopeAsync().ConfigureAwait(true);
            if (_snapshot is null || _scope is null)
            {
                ApplySnapshot(await FetchAsync(CancellationToken.None).ConfigureAwait(true));
                _hasFreshRead = true;
                return;
            }

            var saved = await _snapshot.HydrateAsync(_scope).ConfigureAwait(true);
            if (saved is not null)
                ApplySnapshot(saved);

            var result = await _snapshot.RefreshAsync(_scope, FetchAsync, MergeSnapshot).ConfigureAwait(true);
            _hasFreshRead = result is ScreenRefreshResult.Applied or ScreenRefreshResult.Unchanged;

            if (!HasLoadedOnce && result is ScreenRefreshResult.Offline or ScreenRefreshResult.Failed)
                IsLoadError = true;
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"[ProfilePersonalInfoViewModel] Load failed ({ex.GetType().Name}).");
            if (!HasLoadedOnce)
                IsLoadError = true;
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>The stored profile and the unit choice it is shown in. Without a stored profile the form stays empty.</summary>
    private async Task<ProfilePersonalInfoSnapshot> FetchAsync(CancellationToken cancellationToken)
    {
        var result = await _useCase.LoadAsync(cancellationToken).ConfigureAwait(true);
        if (result.Profile is null)
            return new ProfilePersonalInfoSnapshot(result.Email, null, _useMetricHeight, _useMetricWeight);

        var units = await _units.LoadAsync(cancellationToken).ConfigureAwait(true);
        var useMetricHeight = _useMetricHeight;
        var useMetricWeight = _useMetricWeight;
        if (units.Settings is { } settings)
        {
            useMetricHeight = UnitsFormatter.IsMetric(settings.HeightUnit, settings.UseMetricSystem);
            useMetricWeight = UnitsFormatter.IsMetric(settings.BodyWeightUnit, settings.UseMetricSystem);
        }
        return new ProfilePersonalInfoSnapshot(result.Email, result.Profile, useMetricHeight, useMetricWeight);
    }

    private FormValues CurrentForm() => new(Name, Email, BirthDate, HeightCm, WeightKg, CycleLength,
        SelectedPregnancyOption, SelectedContraceptionOption);

    /// <summary>Puts a server answer on the form and keeps every field the person has changed since the last copy.</summary>
    private void MergeSnapshot(ProfilePersonalInfoSnapshot server)
    {
        var before = _loadedForm;
        var typed = CurrentForm();
        var birthDateChosen = _birthDateWasExplicitlyChanged;
        var (wasMetricHeight, wasMetricWeight) = (_useMetricHeight, _useMetricWeight);
        var hadContent = HasLoadedOnce;
        _isMerging = true;
        try
        {
            ApplySnapshot(server);
            if (hadContent)
                RestoreEdits();
        }
        finally
        {
            _isMerging = false;
        }

        void RestoreEdits()
        {
            if (typed.Name != before.Name)
                Name = typed.Name;
            if (typed.Email != before.Email)
                Email = typed.Email;
            if (birthDateChosen || typed.BirthDate != before.BirthDate)
            {
                BirthDate = typed.BirthDate;
                _birthDateWasExplicitlyChanged = true;
            }
            // A typed number stays the same measurement when the unit has changed on another page.
            if (typed.Height != before.Height)
                HeightCm = wasMetricHeight == _useMetricHeight || ParseFloat(typed.Height) <= 0f
                    ? typed.Height
                    : FormatNumber((float)UnitsFormatter.ToDisplayHeight(
                        UnitsFormatter.FromDisplayHeight(ParseFloat(typed.Height), wasMetricHeight), _useMetricHeight));
            if (typed.Weight != before.Weight)
                WeightKg = wasMetricWeight == _useMetricWeight || ParseFloat(typed.Weight) <= 0f
                    ? typed.Weight
                    : FormatNumber((float)UnitsFormatter.ToDisplayWeight(
                        UnitsFormatter.FromDisplayWeight(ParseFloat(typed.Weight), wasMetricWeight), _useMetricWeight));
            if (typed.CycleLength != before.CycleLength)
                CycleLength = typed.CycleLength;
            if (typed.Pregnancy != before.Pregnancy)
                SelectedPregnancyOption = typed.Pregnancy;
            if (typed.Contraception != before.Contraception)
                SelectedContraceptionOption = typed.Contraception;
        }
    }

    /// <summary>Puts a stored or server copy on the form. Shared by the saved copy and the server answer.</summary>
    private void ApplySnapshot(ProfilePersonalInfoSnapshot snapshot)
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

    private void FillForm(ProfilePersonalInfoSnapshot snapshot)
    {
        Email = snapshot.Email;
        var profile = snapshot.Profile;
        _useMetricHeight = snapshot.UseMetricHeight;
        _useMetricWeight = snapshot.UseMetricWeight;
        if (profile is null)
        {
            _hasStoredBirthDate = false;
            _loadedHeight = _loadedWeight = default;
            HasLoadedOnce = true;
            _initialSnapshot = BuildSnapshot();
            return;
        }

        OnPropertyChanged(nameof(HeightUnitLabel));
        OnPropertyChanged(nameof(WeightUnitLabel));
        OnPropertyChanged(nameof(HeightMeasurementText));
        OnPropertyChanged(nameof(WeightMeasurementText));

        Name = profile.Name;
        _hasStoredBirthDate = profile.DateOfBirth != default;
        // Mirror the onboarding picker: an unset date stays unset instead of showing an
        // invented adult date that the user never chose.
        if (_hasStoredBirthDate)
            BirthDate = profile.DateOfBirth;
        _birthDateWasExplicitlyChanged = false;
        HeightCm = FormatNumber((float)UnitsFormatter.ToDisplayHeight(profile.Height, _useMetricHeight));
        WeightKg = FormatNumber((float)UnitsFormatter.ToDisplayWeight(profile.Weight, _useMetricWeight));
        _loadedHeight = (HeightCm, profile.Height);
        _loadedWeight = (WeightKg, profile.Weight);
        Goal = (UserGoal)profile.Goal;
        WeightGoalPace = UsesWeightGoalPace(Goal)
            ? (WeightGoalPace)profile.WeightGoalPace
            : WeightGoalPace.Steady;
        TrainingExperienceLevel = (TrainingExperienceLevel)profile.TrainingExperienceLevel;
        CycleLength = profile.CycleLength > 0
            ? profile.CycleLength.ToString(CultureInfo.CurrentCulture)
            : string.Empty;
        SelectedPregnancyOption = PregnancyOptions.FirstOrDefault(o => o.Value == profile.PregnancyStatus) ??
                                  PregnancyOptions[0];
        SelectedContraceptionOption =
            ContraceptionOptions.FirstOrDefault(o => o.Value == profile.ContraceptionStatus) ??
            ContraceptionOptions[0];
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

    /// <summary>Saves the profile fields; the password change is deliberately not part of this save.</summary>
    private async Task SaveAsync()
    {
        if (LoadDataCommand.ExecutionTask is { IsCompleted: false } loading)
            await loading;
        if (IsBusy)
            return;

        IsBusy = true;
        IsStatusError = false;
        try
        {
            await EnsureFreshAsync();
            if (!TryValidate(out var height, out var weight, out var cycleLength))
                return;

            var result = await _useCase.SaveAsync(new SavePersonalInfoRequest(
                Email, Name, BirthDate, height, weight,
                (int)Goal, (int)(IsGoalPaceVisible ? WeightGoalPace : WeightGoalPace.Steady),
                (int)TrainingExperienceLevel, cycleLength,
                SelectedPregnancyOption?.Value ?? 0,
                SelectedContraceptionOption?.Value ?? 0));
            if (!result.Succeeded)
            {
                IsStatusError = true;
                StatusMessage = result.Error switch
                {
                    PersonalInfoSaveError.AccountMissing => "Active account not found.",
                    PersonalInfoSaveError.InvalidBirthDate => "Please provide your date of birth.",
                    PersonalInfoSaveError.Underage =>
                        $"Please provide a valid date of birth (must be at least {PersonalInfoConstraints.MinimumEligibleAgeYears} years old).",
                    _ => "Check your personal info and try again."
                };
                return;
            }

            _refreshNotifier.InvalidateAll();
            _initialSnapshot = BuildSnapshot();
            _loadedForm = CurrentForm();
            await KeepSavedAsync(new ProfilePersonalInfoSnapshot(Email,
                new PersonalInfoProfileDto(Name, BirthDate, height, weight, (int)Goal,
                    (int)(IsGoalPaceVisible ? WeightGoalPace : WeightGoalPace.Steady),
                    (int)TrainingExperienceLevel, cycleLength, SelectedPregnancyOption?.Value ?? 0,
                    SelectedContraceptionOption?.Value ?? 0),
                _useMetricHeight, _useMetricWeight));
            IsStatusError = false;
            StatusMessage = "Ui_Profile_Status_PersonalInfoSaved";
            // Keep the saved confirmation on screen long enough to read before the page closes.
            await Task.Delay(1200);
            await _navigateBackAsync();
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"[ProfilePersonalInfoViewModel] Save failed ({ex.GetType().Name}).");
            IsStatusError = true;
            StatusMessage = UiTextCatalog.Get("Profile_PersonalInfo_SaveFailed");
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>Keeps what was just saved as the copy for the next open, and drops the nutrition settings page's copy, which may
    /// still show the values from before. The save itself has succeeded, so a failure here is only logged.</summary>
    private async Task KeepSavedAsync(ProfilePersonalInfoSnapshot saved)
    {
        if (_snapshot is null || _snapshotCache is null || _scope is null)
            return;

        try
        {
            await _snapshotCache.RemoveScreenSnapshotAsync(_scope.AccountId, ProfileNutritionSettingsViewModel.SnapshotKey).ConfigureAwait(true);
            await _snapshot.ApplyLocalWriteAsync(_scope, _ => saved).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"[ProfilePersonalInfoViewModel] Saved copy not updated ({ex.GetType().Name}).");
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

    /// <summary>Changes the password on its own call, and clears the three fields only once it has succeeded.</summary>
    private async Task ChangePasswordAsync()
    {
        if (IsBusy)
            return;

        if (string.IsNullOrWhiteSpace(CurrentPassword))
        {
            IsPasswordStatusError = true;
            PasswordStatusMessage = "Ui_Profile_Status_CurrentPasswordRequired";
            return;
        }

        if (!AuthInputValidator.TryValidatePasswordConfirmation(NewPassword, ConfirmNewPassword, out var passwordError))
        {
            IsPasswordStatusError = true;
            PasswordStatusMessage = passwordError;
            return;
        }

        IsBusy = true;
        IsPasswordStatusError = false;
        try
        {
            var result = await _useCase.ChangePasswordAsync(
                new ChangeAccountPasswordRequest(CurrentPassword, NewPassword));
            if (result.Succeeded)
            {
                CurrentPassword = string.Empty;
                NewPassword = string.Empty;
                ConfirmNewPassword = string.Empty;
                MaskSensitiveInputs();
            }

            IsPasswordStatusError = !result.Succeeded;
            PasswordStatusMessage = result.Message;
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"[ProfilePersonalInfoViewModel] ChangePassword failed ({ex.GetType().Name}).");
            IsPasswordStatusError = true;
            PasswordStatusMessage = UiTextCatalog.Get("Profile_PersonalInfo_PasswordChangeFailed");
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>Checks the numeric fields against the accepted ranges and hands back the parsed values, so the save path and</summary>
    /// the error messages can never disagree about what was entered.</summary>
    private bool TryValidate(out float height, out float weight, out int cycleLength)
    {
        height = HeightCm == _loadedHeight.Text
            ? _loadedHeight.Value
            : (float)UnitsFormatter.FromDisplayHeight(ParseFloat(HeightCm), _useMetricHeight);
        weight = WeightKg == _loadedWeight.Text
            ? _loadedWeight.Value
            : (float)UnitsFormatter.FromDisplayWeight(ParseFloat(WeightKg), _useMetricWeight);
        cycleLength = ParseInt(CycleLength);

        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(Name))
            errors.Add(UiTextCatalog.Get("Ui_Profile_Error_NameRequired"));

        if (!AuthInputValidator.IsValidEmail(Email))
            errors.Add(UiTextCatalog.Get("Ui_Profile_Error_EmailInvalid"));

        if (!_hasStoredBirthDate && !_birthDateWasExplicitlyChanged)
            errors.Add(UiTextCatalog.Get("Ui_Profile_Error_BirthDateRequired"));

        if (height <= 0f || weight <= 0f)
        {
            errors.Add(UiTextCatalog.Get("Ui_Profile_Error_HeightWeightInvalid"));
        }
        else
        {
            if (height is < 100f or > 250f)
                errors.Add(UiTextCatalog.Get("Profile_PersonalInfo_HeightBoundsError"));
            if (weight is < 30f or > 300f)
                errors.Add(UiTextCatalog.Get("Profile_PersonalInfo_WeightBoundsError"));
        }

        if (cycleLength is < 0 or > 60 ||
            (!string.IsNullOrWhiteSpace(CycleLength) && cycleLength == 0))
            errors.Add(UiTextCatalog.Get("Ui_Profile_Error_CycleLength"));

        if (errors.Count > 0)
        {
            IsStatusError = true;
            StatusMessage = string.Join(" ", errors);
            return false;
        }

        IsStatusError = false;
        StatusMessage = string.Empty;
        return true;
    }

    // Parses user-entered decimals using current locale first, falling back to invariant "." separator.
    /// <summary>A numeric field as a number, with unreadable text counting as zero so the range check reports it.</summary>
    private static float ParseFloat(string value)
    {
        return float.TryParse(value, NumberStyles.Float, CultureInfo.CurrentCulture, out var current)
            ? current
            : float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var invariant)
                ? invariant
                : 0f;
    }

    /// <summary>A whole-number field as a number, with the same unreadable-as-zero behaviour.</summary>
    private static int ParseInt(string value)
    {
        return int.TryParse(value, NumberStyles.Integer, CultureInfo.CurrentCulture, out var current)
            ? current
            : 0;
    }

    /// <summary>A stored number as field text, without trailing zeros, so a value does not change when it is loaded and</summary>
    /// saved again.</summary>
    private static string FormatNumber(float value)
    {
        return value <= 0f ? string.Empty : value.ToString("0.#", CultureInfo.CurrentCulture);
    }

    /// <summary>A measurement with the unit it is in, so the summary reads unambiguously in either system.</summary>
    private static string FormatMeasurement(string value, string unitLabel)
    {
        return double.TryParse(value, NumberStyles.Float, CultureInfo.CurrentCulture, out var parsed) ||
               double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out parsed)
            ? DisplayFormat.Measurement(parsed, unitLabel)
            : string.Empty;
    }

    /// <summary>The goals for which a pace choice applies.</summary>
    private static bool UsesWeightGoalPace(UserGoal goal)
    {
        return goal is UserGoal.FatLoss or UserGoal.Strength;
    }

    /// <summary>Keeps the age in step with the birth date.</summary>
    partial void OnBirthDateChanged(DateTime value)
    {
        if (!_isApplying)
            _birthDateWasExplicitlyChanged = true;
    }

    /// <summary>Records that the birth date was chosen: a date picker always holds a value, so its presence alone cannot say</summary>
    /// the user answered.</summary>
    public void MarkBirthDateSelected()
    {
        if (!_isApplying)
            _birthDateWasExplicitlyChanged = true;
    }
}
