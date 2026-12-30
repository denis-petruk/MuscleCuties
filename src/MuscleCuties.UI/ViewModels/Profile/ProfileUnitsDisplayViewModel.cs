using System.Globalization;
using MuscleCuties.UI.Services.Profile;
using MuscleCuties.UI.Services.Units;
using MuscleCuties.UI.ViewModels.Common;
using MuscleCuties.UseCases.Features.Caching;
using MuscleCuties.UseCases.Features.Profile.UnitsDisplay.Contracts;

namespace MuscleCuties.UI.ViewModels.Profile;

/// <summary>
///     Units and display preferences state.
/// </summary>
public partial class ProfileUnitsDisplayViewModel : ObservableObject, IPageLoadAware
{
    private readonly Func<Task> _navigateBackAsync;
    private readonly IProfileRefreshNotifier? _refreshNotifier;
    private readonly IProfileUnitsUseCase _useCase;
    private readonly CachedScreen<ProfileUnitsResponse>? _snapshot;
    private readonly Func<CancellationToken, Task<Guid?>>? _accountIdProvider;
    private ScreenScope? _scope;
    /// <summary>Canonical example weight shown in the calibration preview; formatting never changes it.</summary>
    public const double ExampleWeightKilograms = 20d;
    /// <summary>Canonical example distance shown in the calibration preview; formatting never changes it.</summary>
    public const double ExampleDistanceKilometres = 5d;
    private const string MetricChoice = "metric";
    private bool _hasContent;
    private (string Weight, string Height, string Distance) _initialUnits = ("kg", "cm", "km");

    [ObservableProperty] private string _bodyWeightUnit = "kg";
    [ObservableProperty] private string _distanceUnit = "km";
    [ObservableProperty] private string _energyUnit = "kcal";
    [ObservableProperty] private string _foodMassUnit = "g";
    [ObservableProperty] private string _heightUnit = "cm";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsPageLoading), nameof(CanSave))]
    private bool _isBusy;
    [ObservableProperty] private bool _isLoadError;
    [ObservableProperty] private bool _isStatusError;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsSaveBar))]
    private string _statusMessage = string.Empty;
    [ObservableProperty] private bool _useMetricSystem = true;

    /// <summary>Takes the units use case and the navigation callbacks. The saved copy and the account id are optional:
    /// without them the page always asks the server.</summary>
    public ProfileUnitsDisplayViewModel(
        IProfileUnitsUseCase useCase,
        Func<Task> navigateBackAsync,
        IProfileRefreshNotifier? refreshNotifier = null,
        ILocalCacheService? snapshotCache = null,
        TimeProvider? timeProvider = null,
        Func<CancellationToken, Task<Guid?>>? accountIdProvider = null)
    {
        _useCase = useCase ?? throw new ArgumentNullException(nameof(useCase));
        _navigateBackAsync = navigateBackAsync ?? throw new ArgumentNullException(nameof(navigateBackAsync));
        _refreshNotifier = refreshNotifier;
        _accountIdProvider = accountIdProvider;
        _snapshot = snapshotCache is null
            ? null
            : new CachedScreen<ProfileUnitsResponse>(snapshotCache, timeProvider ?? TimeProvider.System, "profile-units",
                schemaVersion: 1);
        BackCommand = new AsyncRelayCommand(BackAsync);
        LoadDataCommand = new AsyncRelayCommand(LoadDataAsync);
        SaveCommand = new AsyncRelayCommand(SaveAsync);
        SelectWeightUnitCommand = new RelayCommand<string>(system => SelectWeight(system == MetricChoice));
        SelectHeightUnitCommand = new RelayCommand<string>(system => HeightUnit = system == MetricChoice ? "cm" : "in");
        SelectDistanceUnitCommand = new RelayCommand<string>(system => DistanceUnit = system == MetricChoice ? "km" : "mi");
    }

    /// <summary>The full-page indicator belongs to the first load only, so switching units does not blank the page.</summary>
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
            OnPropertyChanged(nameof(CanSave));
            NotifyUnitsChanged();
        }
    }
    /// <summary>True when a choice differs from the saved one.</summary>
    public bool HasUnsavedChanges => HasLoadedOnce && (BodyWeightUnit, HeightUnit, DistanceUnit) != _initialUnits;
    /// <summary>The save bar appears with a choice to save or a message to read, never on a page opened to look.</summary>
    public bool ShowsSaveBar => HasUnsavedChanges || !string.IsNullOrEmpty(StatusMessage);
    /// <summary>True when the preference can be saved.</summary>
    public bool CanSave => !IsBusy && HasLoadedOnce;
    /// <summary>True when weight reads in kilograms.</summary>
    public bool IsWeightMetric => HasLoadedOnce && UnitsFormatter.IsMetric(BodyWeightUnit, UseMetricSystem);
    /// <summary>True when weight reads in pounds.</summary>
    public bool IsWeightImperial => HasLoadedOnce && !IsWeightMetric;
    /// <summary>True when height reads in centimetres.</summary>
    public bool IsHeightMetric => HasLoadedOnce && UnitsFormatter.IsMetric(HeightUnit, UseMetricSystem);
    /// <summary>True when height reads in inches.</summary>
    public bool IsHeightImperial => HasLoadedOnce && !IsHeightMetric;
    /// <summary>True when distance reads in kilometres.</summary>
    public bool IsDistanceMetric => HasLoadedOnce && UnitsFormatter.IsMetric(DistanceUnit, UseMetricSystem);
    /// <summary>True when distance reads in miles.</summary>
    public bool IsDistanceImperial => HasLoadedOnce && !IsDistanceMetric;
    /// <summary>The paired weight and distance example in the chosen units, converted for display only.</summary>
    public string LiveExampleText => !HasLoadedOnce ? "\u00A0" :
        $"{UnitsFormatter.FormatWeight(ExampleWeightKilograms, IsWeightMetric, IsWeightMetric ? 0 : 1, CultureInfo.CurrentCulture)} · " +
        UnitsFormatter.FormatDistance(ExampleDistanceKilometres, IsDistanceMetric, IsDistanceMetric ? 0 : 1, CultureInfo.CurrentCulture);
    /// <summary>Live example sentence for the screen reader.</summary>
    public string LiveExampleAccessibilityText =>
        $"{UiTextCatalog.Get("Profile_Units_ExampleLabel")}: {LiveExampleText}. {UiTextCatalog.Get("Profile_Units_ExampleBody")}";

    /// <summary>Returns to the profile.</summary>
    public AsyncRelayCommand BackCommand { get; }
    /// <summary>Loads the unit preference.</summary>
    public AsyncRelayCommand LoadDataCommand { get; }
    /// <summary>Saves the unit preference.</summary>
    public AsyncRelayCommand SaveCommand { get; }
    /// <summary>Chooses the weight unit; the parameter is "metric" or "imperial".</summary>
    public RelayCommand<string> SelectWeightUnitCommand { get; }
    /// <summary>Chooses the height unit.</summary>
    public RelayCommand<string> SelectHeightUnitCommand { get; }
    /// <summary>Chooses the distance unit.</summary>
    public RelayCommand<string> SelectDistanceUnitCommand { get; }

    /// <summary>Weight also decides the overall system and food mass, which have no control of their own.</summary>
    private void SelectWeight(bool metric)
    {
        UseMetricSystem = metric;
        BodyWeightUnit = metric ? "kg" : "lb";
        FoodMassUnit = metric ? "g" : "oz";
    }

    /// <summary>Returns to the profile, saving first when the preference changed.</summary>
    private async Task BackAsync() =>
        await ProfileNavigationGuard.TryNavigateBackAsync(HasUnsavedChanges, ProfileDiscardPrompt.ConfirmAsync,
            _navigateBackAsync);

    /// <summary>Reads the saved unit system. A saved copy shows at once and the server answer replaces it only when it
    /// differs; a refresh never overwrites a choice the person has not saved yet.</summary>
    private async Task LoadDataAsync()
    {
        IsBusy = true;
        IsLoadError = false;
        StatusMessage = string.Empty;
        IsStatusError = false;
        try
        {
            _scope = await ScopeAsync().ConfigureAwait(true);
            if (_snapshot is null || _scope is null)
            {
                ApplySettings(await FetchUnitsAsync(CancellationToken.None).ConfigureAwait(true));
                return;
            }

            var saved = await _snapshot.HydrateAsync(_scope).ConfigureAwait(true);
            if (saved is not null)
                ApplySettings(saved);

            var result = await _snapshot.RefreshAsync(_scope, FetchUnitsAsync,
                settings =>
                {
                    if (!HasUnsavedChanges)
                        ApplySettings(settings);
                }).ConfigureAwait(true);

            // No content and no answer: the error state with Retry. With content, the page keeps it quietly.
            if (!HasLoadedOnce && result is ScreenRefreshResult.Offline or ScreenRefreshResult.Failed)
                IsLoadError = true;
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"[ProfileUnitsDisplayViewModel] Load failed ({ex.GetType().Name}).");
            if (!HasLoadedOnce)
                IsLoadError = true;
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>The server's units. Without a saved preference the page keeps its defaults, as it always did.</summary>
    private async Task<ProfileUnitsResponse> FetchUnitsAsync(CancellationToken cancellationToken)
    {
        var result = await _useCase.LoadAsync(cancellationToken).ConfigureAwait(true);
        return result.Settings ?? new ProfileUnitsResponse(UseMetricSystem, BodyWeightUnit, FoodMassUnit, HeightUnit,
            DistanceUnit, EnergyUnit);
    }

    private void ApplySettings(ProfileUnitsResponse settings)
    {
        UseMetricSystem = settings.UseMetricSystem;
        // Registration wrote "lbs"; saving accepts only "lb".
        BodyWeightUnit = settings.BodyWeightUnit == "lbs" ? "lb" : settings.BodyWeightUnit;
        FoodMassUnit = settings.FoodMassUnit;
        HeightUnit = settings.HeightUnit;
        DistanceUnit = settings.DistanceUnit;
        EnergyUnit = settings.EnergyUnit;
        _initialUnits = (BodyWeightUnit, HeightUnit, DistanceUnit);
        HasLoadedOnce = true;
        OnPropertyChanged(nameof(HasUnsavedChanges));
    }

    private async Task<ScreenScope?> ScopeAsync()
    {
        if (_accountIdProvider is null)
            return null;
        var accountId = await _accountIdProvider(CancellationToken.None).ConfigureAwait(true);
        return accountId is { } id && id != Guid.Empty ? new ScreenScope(id) : null;
    }

    /// <summary>Saves the chosen system and moves the baseline, so the page stops reporting unsaved changes once it has</summary>
    /// succeeded.</summary>
    private async Task SaveAsync()
    {
        if (IsBusy)
            return;

        IsBusy = true;
        IsStatusError = false;
        try
        {
            var result = await _useCase.SaveAsync(new SaveProfileUnitsRequest(
                UseMetricSystem,
                BodyWeightUnit,
                FoodMassUnit,
                HeightUnit,
                DistanceUnit,
                EnergyUnit));
            if (!result.Succeeded)
            {
                IsStatusError = true;
                StatusMessage = "Ui_Profile_Status_CompletePersonalInfo";
                return;
            }

            _initialUnits = (BodyWeightUnit, HeightUnit, DistanceUnit);
            OnPropertyChanged(nameof(HasUnsavedChanges));
            if (_snapshot is not null && _scope is not null)
            {
                await _snapshot.ApplyLocalWriteAsync(_scope, _ => new ProfileUnitsResponse(UseMetricSystem,
                    BodyWeightUnit, FoodMassUnit, HeightUnit, DistanceUnit, EnergyUnit));
            }
            _refreshNotifier?.InvalidateAll();
            IsStatusError = false;
            StatusMessage = "Ui_Profile_Status_UnitsSaved";
            // Keep the saved confirmation on screen long enough to read before the page closes.
            await Task.Delay(1200);
            await _navigateBackAsync();
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"[ProfileUnitsDisplayViewModel] Save failed ({ex.GetType().Name}).");
            IsStatusError = true;
            StatusMessage = UiTextCatalog.Get("Profile_Units_SaveFailed");
        }
        finally
        {
            IsBusy = false;
        }
    }

    partial void OnBodyWeightUnitChanged(string value) => NotifyUnitsChanged();

    partial void OnHeightUnitChanged(string value) => NotifyUnitsChanged();

    partial void OnDistanceUnitChanged(string value) => NotifyUnitsChanged();

    private void NotifyUnitsChanged()
    {
        OnPropertyChanged(nameof(IsWeightMetric));
        OnPropertyChanged(nameof(IsWeightImperial));
        OnPropertyChanged(nameof(IsHeightMetric));
        OnPropertyChanged(nameof(IsHeightImperial));
        OnPropertyChanged(nameof(IsDistanceMetric));
        OnPropertyChanged(nameof(IsDistanceImperial));
        OnPropertyChanged(nameof(LiveExampleText));
        OnPropertyChanged(nameof(LiveExampleAccessibilityText));
        // A message about the last save does not belong to a new choice.
        if (!IsBusy)
            StatusMessage = string.Empty;
        OnPropertyChanged(nameof(HasUnsavedChanges));
    }

    /// <summary>Keeps the save bar in step with every change and every save.</summary>
    protected override void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName == nameof(HasUnsavedChanges))
            OnPropertyChanged(nameof(ShowsSaveBar));
    }
}
