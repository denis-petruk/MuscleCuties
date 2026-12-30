using MuscleCuties.UI.Services.Privacy;
using MuscleCuties.UI.Services.Units;
using MuscleCuties.Core.Models.Enums.Users;
using MuscleCuties.Core.Services.Auth;
using MuscleCuties.UI.Services.Dashboard;
using MuscleCuties.UI.ViewModels.Common;
using MuscleCuties.UseCases.Features.Caching;
using MuscleCuties.UseCases.Features.Profile.Overview;
using CyclePhase = MuscleCuties.UseCases.Features.Cycle.Contracts.CyclePhaseDto;

namespace MuscleCuties.UI.ViewModels.Profile;

/// <summary>The you tab: the athlete's identity and summary figures, the rows that lead to each settings page, and the
/// photo vault's privacy state.</summary>
public partial class ProfileViewModel : ObservableObject, IPageLoadAware, IDisposable
{
    private readonly AppPageLoadGate _loadGate = new(AppPageLoadGate.PageFreshnessWindow);
    private readonly Func<Task> _navigateToLoginAsync;
    private readonly Func<bool, Task> _navigateAfterDeletionAsync;
    private readonly Func<string, Task> _navigateToPreferenceAsync;
    private readonly IProfileRefreshNotifier _refreshNotifier;
    private readonly IProfileOverviewUseCase _useCase;
    private readonly ILocalPhotoCacheService? _photoCache;
    private readonly AdaptivePhaseContext? _phaseContext;
    private readonly CachedScreen<ProfileOverviewDto>? _snapshot;
    private readonly Func<CancellationToken, Task<Guid?>>? _accountIdProvider;
    private bool _keptCopyAfterFailure;
    private CyclePhase _summaryPhase = CyclePhase.Unknown;
    private int _accountRevision;
    private CancellationTokenSource _accountCancellation = new();
    private bool _disposed;
    [ObservableProperty] private bool _hasProfileContent;
    [ObservableProperty] private string _accountActionError = string.Empty;
    [ObservableProperty]
    private string _activeInjuryBadgeText = UiTextCatalog.Format(
        "Profile_Summary_ActiveInjuryFormat", 0);
    [ObservableProperty] private int _activeInjuryCount;

    [ObservableProperty] private int _completedSessions;
    [ObservableProperty] private int _cycleDays = 28;
    [ObservableProperty] private int _cyclesTracked;
    [ObservableProperty] private string _email = string.Empty;
    [ObservableProperty] private UserGoal _goal;
    [ObservableProperty] private bool _hasActiveInjuries;
    [ObservableProperty] private bool _hasVaultPhotos;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsPageLoading))]
    private bool _isBusy;

    /// <summary>True while a sign-out or an account deletion runs; a page refresh never sets it.</summary>
    [ObservableProperty] private bool _isAccountActionBusy;

    [ObservableProperty] private bool _isLoadError;

    // Private Photo Journey Vault
    [ObservableProperty] private bool _isVaultRevealed;
    [ObservableProperty] private string _latestVaultPhotoPath = string.Empty;
    [ObservableProperty] private string _memberSince = string.Empty;

    [ObservableProperty] private string _name = string.Empty;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NutritionRowAccessibilityText))]
    private string _nutritionPacingText = UiTextCatalog.Get("Profile_Summary_Maintenance");
    [ObservableProperty] private int _nutritionStreakDays;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasProfileImage), nameof(HasNoProfileImage), nameof(ProfileImageSource))]
    private string _profileImagePath = string.Empty;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(WorkoutAvailabilityRowAccessibilityText))]
    private string _availableWeekdaysText = UiTextCatalog.Format(
        "Profile_Summary_AvailableDaysFormat", 3);

    // Account & Preferences Section
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UnitsDisplayRowAccessibilityText))]
    private string _unitsDisplayText = UiTextCatalog.Get("Profile_Summary_MetricUnits");
    [ObservableProperty] private int _vaultPhotoCount;
    [ObservableProperty]
    private string _vaultPhotoCountText = UiTextCatalog.Format(
        "Profile_Summary_PhotoCountFormat", 0);
    [ObservableProperty] private int _workoutStreakDays;

    private readonly PhotoLock? _photoLock;

    /// <summary>Takes the profile use cases and the navigation callbacks.</summary>
    public ProfileViewModel(
        IProfileOverviewUseCase useCase,
        IProfileRefreshNotifier refreshNotifier,
        Func<Task> navigateToLoginAsync,
        Func<string, Task>? navigateToPreferenceAsync = null,
        ILocalPhotoCacheService? photoCache = null,
        AdaptivePhaseContext? phaseContext = null,
        PhotoLock? photoLock = null,
        ILocalCacheService? snapshotCache = null,
        TimeProvider? timeProvider = null,
        Func<CancellationToken, Task<Guid?>>? accountIdProvider = null,
        Func<bool, Task>? navigateAfterDeletionAsync = null)
    {
        _navigateAfterDeletionAsync = navigateAfterDeletionAsync ?? (_ => navigateToLoginAsync());
        _accountIdProvider = accountIdProvider;
        _snapshot = snapshotCache is null
            ? null
            : new CachedScreen<ProfileOverviewDto>(snapshotCache, timeProvider ?? TimeProvider.System, "profile-tab",
                schemaVersion: 1, comparer: JsonValueEqualityComparer<ProfileOverviewDto>.Instance);
        _photoLock = photoLock;
        _useCase = useCase;
        _refreshNotifier = refreshNotifier;
        _navigateToLoginAsync = navigateToLoginAsync;
        _navigateToPreferenceAsync = navigateToPreferenceAsync ?? (_ => Task.CompletedTask);
        _photoCache = photoCache;
        _phaseContext = phaseContext;
        if (_phaseContext is not null)
            _phaseContext.Changed += OnPhaseContextChanged;

        LoadDataCommand = new AsyncRelayCommand(LoadPageAsync);
        LogoutCommand = new AsyncRelayCommand(LogoutAsync);
        DeleteAccountAndDataCommand = new AsyncRelayCommand<ConfirmedAccountDeletion>(DeleteAccountAndDataAsync);
        OpenRouteCommand = new AsyncRelayCommand<string>(OpenRouteAsync);
        ToggleVaultPrivacyCommand = new RelayCommand(ToggleVaultPrivacy);
        OpenVaultCommand = new AsyncRelayCommand(OpenVaultAsync);
    }

    /// <summary>The avatar letter, taken from the display name and falling back to a neutral letter when there is no</summary>
    /// name.</summary>
    public string UserInitial => !string.IsNullOrWhiteSpace(Name) ? Name[0].ToString().ToUpperInvariant() : "U";

    /// <summary>The name shown for the user.</summary>
    public string UserName => !HasProfileContent ? UnknownValue :
        !string.IsNullOrWhiteSpace(Name) ? Name :
        !string.IsNullOrWhiteSpace(Email) ? Email.Split('@')[0] : UiTextCatalog.TranslateRuntimeText("Athlete");

    /// <summary>How many sessions the profile has completed.</summary>
    public int SessionCount => CompletedSessions;
    /// <summary>How many cycles the profile has tracked.</summary>
    public int PhasesTracked => CyclesTracked;
    /// <summary>How many cycles have been tracked, worded for one or many.</summary>
    public string CyclesTrackedText => CyclesTracked == 1 ? "1 cycle" : $"{CyclesTracked} cycles";
    /// <summary>The current cycle phase, or Unknown while phase styling is hidden or unresolved.</summary>
    public CyclePhase CurrentPhase => _phaseContext?.CurrentPhase ?? _summaryPhase;
    /// <summary>True when phase styling is visible for the signed-in account.</summary>
    public bool IsPhaseVisible => _phaseContext is null || (!_phaseContext.IsHidden && _phaseContext.HasKnownPhase);
    /// <summary>True when the phase pill has a visible phase to show.</summary>
    public bool HasVisiblePhase => IsPhaseVisible && CurrentPhase != CyclePhase.Unknown;
    /// <summary>The current cycle phase as the summary row shows it.</summary>
    public string CurrentPhaseLabel => CurrentPhase.ToString();
    /// <summary>An avatar is only shown when its file still exists or it is an HTTPS image, so a deleted local file or a</summary>
    /// stale path cannot leave a broken picture. A Local build serves its photos over plain HTTP on the loopback
    /// address, which is the one cleartext host an avatar may come from.</summary>
    public bool HasProfileImage => !string.IsNullOrWhiteSpace(ProfileImagePath) &&
                                   (File.Exists(ProfileImagePath) ||
                                    (Uri.TryCreate(ProfileImagePath, UriKind.Absolute, out var uri) &&
                                     (uri.Scheme == Uri.UriSchemeHttps ||
                                      (uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback))));
    /// <summary>True when no profile photo is set.</summary>
    public bool HasNoProfileImage => !HasProfileImage;
    /// <summary>The avatar path when there is a usable one, empty when there is not.</summary>
    public string ProfileImageSource => HasProfileImage ? ProfileImagePath : string.Empty;
    /// <summary>Signs the user out.</summary>
    public AsyncRelayCommand LogoutCommand { get; }
    /// <summary>Deletes the account and its data.</summary>
    public AsyncRelayCommand<ConfirmedAccountDeletion> DeleteAccountAndDataCommand { get; }
    /// <summary>Opens the given route.</summary>
    public AsyncRelayCommand<string> OpenRouteCommand { get; }
    /// <summary>Shows or hides the vault photos.</summary>
    public RelayCommand ToggleVaultPrivacyCommand { get; }
    /// <summary>Opens the photo vault.</summary>
    public AsyncRelayCommand OpenVaultCommand { get; }
    /// <summary>True when an account action failed.</summary>
    public bool HasAccountActionError => !string.IsNullOrWhiteSpace(AccountActionError);

    // The photo preview has three mutually exclusive states: an actionable empty state,
    // a revealed photo, and the privacy veil. Without photos there is nothing to reveal,
    // so the veil and its "show" action must not appear.
    /// <summary>True when the vault could not be read, which is not the same as an empty album.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowVaultEmptyState), nameof(ShowVaultUnavailableState))]
    private bool _isVaultUnavailable;
    /// <summary>True when the vault has no photos and could be read.</summary>
    public bool ShowVaultEmptyState => !HasVaultPhotos && !IsVaultUnavailable;
    /// <summary>True when the vault could not be read, so the card says so instead of claiming it is empty.</summary>
    public bool ShowVaultUnavailableState => IsVaultUnavailable;
    /// <summary>True when the vault preview is shown.</summary>
    public bool ShowVaultPhotoPreview => HasVaultPhotos && IsVaultRevealed;
    /// <summary>True when the vault privacy overlay is shown.</summary>
    public bool ShowVaultPrivacyOverlay => HasVaultPhotos && !IsVaultRevealed;

    /// <summary>The availability row as spoken text: its title plus the days it currently holds.</summary>
    public string WorkoutAvailabilityRowAccessibilityText =>
        RowAccessibilityText("Profile_Details_WorkoutAvailability", AvailableWeekdaysText);

    /// <summary>The nutrition row as spoken text, with the current pacing.</summary>
    public string NutritionRowAccessibilityText =>
        RowAccessibilityText("Profile_Details_Nutrition", NutritionPacingText);

    /// <summary>The personal-info row as spoken text, naming what the page holds.</summary>
    public static string PersonalInfoRowAccessibilityText =>
        RowAccessibilityText("Profile_Details_PersonalInfo",
            UiTextCatalog.Get("Profile_Details_NameEmailPasswordCycleBaselines"));

    /// <summary>The units row as spoken text, with the system currently chosen.</summary>
    public string UnitsDisplayRowAccessibilityText =>
        RowAccessibilityText("Profile_Details_UnitsDisplay", UnitsDisplayText);

    /// <summary>The privacy row as spoken text, stating that health records stay on the device.</summary>
    public static string PrivacyRowAccessibilityText =>
        RowAccessibilityText("Profile_Privacy_Policy",
            UiTextCatalog.Get("Profile_Details_HealthRecordsStayOnThisDevice"));

    /// <summary>The feedback row as spoken text, naming what it is for.</summary>
    public static string SendFeedbackRowAccessibilityText =>
        RowAccessibilityText("Profile_Details_SendFeedback",
            UiTextCatalog.Get("Profile_Details_ReportAnIssueOrSuggestA"));

    /// <summary>The workout archive row as spoken text, naming what the page holds.</summary>
    public static string WorkoutArchiveRowAccessibilityText =>
        RowAccessibilityText("Workout_History_ArchiveTitle",
            UiTextCatalog.Get("Profile_Details_WorkoutArchiveDetail"));

    /// <summary>The workout streak as spoken text: one day is singular, every other count plural.</summary>
    public string WorkoutStreakAccessibilityText =>
        UiTextCatalog.FormatPlural("Profile_Page_WorkoutSessionStreakValue", Math.Max(WorkoutStreakDays, 0));

    /// <summary>The nutrition-log streak as spoken text, with the same singular/plural rule.</summary>
    public string NutritionStreakAccessibilityText =>
        UiTextCatalog.FormatPlural("Profile_Page_NutritionLogStreakValue", Math.Max(NutritionStreakDays, 0));

    /// <summary>Loads the profile.</summary>
    public AsyncRelayCommand LoadDataCommand { get; }
    /// <summary>The first-load indicator, not shown for a reload the page has already rendered once.</summary>
    public bool IsPageLoading => AppPageLoadGate.IsLoading(IsBusy, HasProfileContent);

    /// <summary>Releases the view model's subscriptions.</summary>
    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        if (_phaseContext is not null)
            _phaseContext.Changed -= OnPhaseContextChanged;
        _accountCancellation.Cancel();
        _accountCancellation.Dispose();
        _loadGate.Dispose();
        GC.SuppressFinalize(this);
    }

    /// <summary>Marks the summary stale so the next appearance reloads it. The content on screen stays, so the
    /// page never shows the full-page cover again on a tab visit.</summary>
    public void Invalidate()
    {
        _loadGate.MarkStale(discardLoadedState: false);
    }

    /// <summary>Discards private content and invalidates continuations from the previous account.</summary>
    internal void ResetForAccountChange()
    {
        _accountRevision++;
        var previousCancellation = _accountCancellation;
        _accountCancellation = new CancellationTokenSource();
        previousCancellation.Cancel();
        previousCancellation.Dispose();
        _loadGate.MarkStale();
        _summaryPhase = CyclePhase.Unknown;
        NotifyPhaseChanged();
        HasProfileContent = false;
        _snapshot?.Reset();
        _keptCopyAfterFailure = false;
        IsAccountActionBusy = false;
        IsVaultRevealed = false;
        IsLoadError = false;
        IsBusy = false;
        AccountActionError = string.Empty;
        Email = string.Empty;
        Name = string.Empty;
        MemberSince = string.Empty;
        BloomAvailableWeekdayCount = 0;
        _availableWeekdays = [];
        _sessionMinutes = null;
        _targetCalories = null;
        ProfileImagePath = string.Empty;
        LatestVaultPhotoPath = string.Empty;
        HasVaultPhotos = false;
        IsVaultUnavailable = false;
        VaultPhotoCount = 0;
        _photoLockStatus = null;
        OnPropertyChanged(nameof(UserName));
        NotifyBloomChanged();
    }

    /// <summary>Identifies the account which started a page interaction.</summary>
    internal int AccountRevision => _accountRevision;
    internal CancellationToken AccountCancellationToken => _accountCancellation.Token;

    /// <summary>Refreshes the error flag when the text changes.</summary>
    partial void OnAccountActionErrorChanged(string value)
    {
        OnPropertyChanged(nameof(HasAccountActionError));
    }

    /// <summary>A failed refresh behind a saved copy counts as not loaded, so the next visit asks the server again.</summary>
    private Task LoadPageAsync()
    {
        var retry = _keptCopyAfterFailure;
        _keptCopyAfterFailure = false;
        return _loadGate.RunAsync(LoadDataCoreAsync, this, force: retry);
    }

    /// <summary>Loads the identity, the summary figures and the vault's first photo, which is what the tab shows without</summary>
    /// the user opening anything.</summary>
    private async Task LoadDataCoreAsync()
    {
        var revision = _loadGate.Revision;
        var accountRevision = _accountRevision;
        IsBusy = true;
        try
        {
            var scope = await SnapshotScopeAsync();
            if (IsSuperseded())
                return;
            ProfileOverviewDto? overview = null;
            if (_snapshot is { } snapshot && scope is not null)
            {
                if (await snapshot.HydrateAsync(scope) is { } saved)
                {
                    if (IsSuperseded())
                        return;
                    if (!HasProfileContent)
                        ApplyOverview(saved);
                }

                var result = await snapshot.RefreshAsync(scope, async cancellationToken =>
                {
                    overview = await _useCase.LoadAsync(cancellationToken);
                    return WithoutPhotoReferences(overview);
                });
                if (IsSuperseded())
                    return;
                if (result is ScreenRefreshResult.Offline or ScreenRefreshResult.Failed)
                {
                    // With content on screen the page keeps it quietly; without any it offers Retry.
                    IsLoadError = !HasProfileContent;
                    _keptCopyAfterFailure = HasProfileContent;
                    return;
                }
                if (overview is null || result is not (ScreenRefreshResult.Applied or ScreenRefreshResult.Unchanged))
                    return;
            }
            else
            {
                overview = await _useCase.LoadAsync();
                if (IsSuperseded())
                    return;
            }

            ApplyOverview(overview);
            if (_photoLock is not null)
            {
                var lockStatus = await _photoLock.ReadAsync();
                if (IsSuperseded())
                    return;
                _photoLockStatus = lockStatus;
            }
            NotifyBloomChanged();
        }
        finally
        {
            if (accountRevision == _accountRevision)
                IsBusy = false;
        }

        bool IsSuperseded() => revision != _loadGate.Revision || accountRevision != _accountRevision;
    }

    /// <summary>Shows one overview, from the saved copy or from the server.</summary>
    private void ApplyOverview(ProfileOverviewDto overview)
    {
        Email = overview.Email;
        MemberSince = overview.MemberSince is { } joined
            ? UiTextCatalog.Format("Profile_Bloom_MemberSinceFormat", DisplayFormat.SinceMonth(joined))
            : string.Empty;
        Name = overview.Name;
        Goal = overview.Goal;
        CycleDays = overview.CycleDays;
        ProfileImagePath = overview.ProfileImagePath;
        var metric = !string.Equals(overview.UnitSystem, "Imperial", StringComparison.OrdinalIgnoreCase);
        _hasMixedUnits = new[] { overview.BodyWeightUnit, overview.HeightUnit, overview.DistanceUnit }
            .Any(unit => UnitsFormatter.IsMetric(unit, metric) != metric);
        UnitsDisplayText = $"{overview.UnitSystem} ({overview.BodyWeightUnit}, {overview.HeightUnit})";
        AvailableWeekdaysText = $"{overview.AvailableWeekdaysCount} available days / week";
        BloomAvailableWeekdayCount = overview.AvailableWeekdaysCount;
        _availableWeekdays = overview.AvailableWeekdays ?? [];
        _sessionMinutes = overview.SessionMinutes;
        _targetCalories = overview.TargetCalories;
        NutritionPacingText = FormatNutritionGoalPace(overview.Goal, overview.WeightGoalPace);
        CompletedSessions = overview.CompletedSessions;
        WorkoutStreakDays = overview.WorkoutStreakDays;
        NutritionStreakDays = overview.NutritionStreakDays;
        OnPropertyChanged(nameof(WorkoutStreakAccessibilityText));
        OnPropertyChanged(nameof(NutritionStreakAccessibilityText));
        _summaryPhase = overview.CurrentPhase;
        NotifyPhaseChanged();
        CyclesTracked = overview.CyclesTracked;
        ActiveInjuryCount = overview.ActiveInjuryCount;
        HasActiveInjuries = ActiveInjuryCount > 0;
        ActiveInjuryBadgeText = UiTextCatalog.Format(
            "Profile_Summary_ActiveInjuryFormat", ActiveInjuryCount);
        if (overview.VaultPhotoCount < 0)
        {
            IsVaultUnavailable = true;
            VaultPhotoCount = 0;
            VaultPhotoCountText = UiTextCatalog.Get("Profile_PhotoJourney_PhotoUnavailable");
            LatestVaultPhotoPath = string.Empty;
            HasVaultPhotos = false;
        }
        else
        {
            IsVaultUnavailable = false;
            VaultPhotoCount = overview.VaultPhotoCount;
            VaultPhotoCountText = VaultPhotoCount == 1 ? "1 photo" : $"{VaultPhotoCount} photos";
            LatestVaultPhotoPath = overview.LatestVaultPhotoPath;
            HasVaultPhotos = VaultPhotoCount > 0;
        }
        HasProfileContent = true;
        OnPropertyChanged(nameof(IsPageLoading));
        OnPropertyChanged(nameof(UserInitial));
        OnPropertyChanged(nameof(UserName));
        NotifyBloomChanged();
    }

    /// <summary>The saved copy never holds a photo or a path to one.</summary>
    private static ProfileOverviewDto WithoutPhotoReferences(ProfileOverviewDto overview) =>
        overview with { ProfileImagePath = string.Empty, LatestVaultPhotoPath = string.Empty };

    private async Task<ScreenScope?> SnapshotScopeAsync()
    {
        if (_snapshot is null || _accountIdProvider is null)
            return null;
        var accountId = await _accountIdProvider(CancellationToken.None);
        return accountId is { } id && id != Guid.Empty ? new ScreenScope(id) : null;
    }

    /// <summary>Reveals or re-covers the vault's photos; the veil is the only thing standing between a shoulder-surfer</summary>
    /// and the pictures.</summary>
    private void ToggleVaultPrivacy()
    {
        IsVaultRevealed = !IsVaultRevealed;
    }

    /// <summary>Opens the photo journey vault.</summary>
    private async Task OpenVaultAsync()
    {
        await _navigateToPreferenceAsync("PhotoJourneyVaultPage");
    }

    /// <summary>
    ///     A settings row is one VoiceOver element. Its value is part of the label because a row
    ///     that carries a tap gesture stops exposing its child labels once it is a button.
    /// </summary>
    private static string RowAccessibilityText(string titleKey, string detail) =>
        UiTextCatalog.Format("Profile_Details_RowAccessibilityFormat",
            UiTextCatalog.Get(titleKey), UiTextCatalog.TranslateRuntimeText(detail));

    /// <summary>Opens a settings page by its registered route, ignoring an empty one so a row without a target does</summary>
    /// nothing.</summary>
    private async Task OpenRouteAsync(string? route)
    {
        if (string.IsNullOrWhiteSpace(route))
            return;

        await _navigateToPreferenceAsync(route);
    }

    /// <summary>Signs out and returns to the login screen, after the confirmation the command's own page puts up.</summary>
    private async Task LogoutAsync()
    {
        if (IsAccountActionBusy) return;
        var accountRevision = _accountRevision;
        IsAccountActionBusy = true;
        AccountActionError = string.Empty;
        try
        {
            _refreshNotifier.InvalidateAll();
            if (_photoCache is not null)
                await _photoCache.ClearAsync();
            if (accountRevision != _accountRevision) return;
            await _useCase.LogoutAsync();
            if (accountRevision != _accountRevision) return;
            await _navigateToLoginAsync();
        }
        catch (Exception ex)
        {
            if (accountRevision != _accountRevision) return;
            Trace.WriteLine($"[ProfileViewModel] Logout failed ({ex.GetType().Name}).");
            AccountActionError = UiTextCatalog.Get("Profile_Logout_Failed");
        }
        finally
        {
            if (accountRevision == _accountRevision) IsAccountActionBusy = false;
        }
    }

    /// <summary>Deletes the account and its data and returns to login; a refusal is reported on the page rather than leaving</summary>
    /// the user in a half-deleted state.</summary>
    internal async Task<ConfirmedAccountDeletion?> CaptureDeletionConfirmationAsync()
    {
        if (_accountIdProvider is null) return null;
        var version = AccountSessionGate.Shared.Version;
        var accountId = await _accountIdProvider(CancellationToken.None);
        return accountId is { } confirmed && confirmed != Guid.Empty && version == AccountSessionGate.Shared.Version
            ? new ConfirmedAccountDeletion(confirmed, version)
            : null;
    }

    private async Task DeleteAccountAndDataAsync(ConfirmedAccountDeletion? confirmation)
    {
        if (IsAccountActionBusy || confirmation is null ||
            confirmation.SessionVersion != AccountSessionGate.Shared.Version) return;
        var accountRevision = _accountRevision;
        IsAccountActionBusy = true;
        AccountActionError = string.Empty;
        try
        {
            var result = await _useCase.PurgeCurrentAccountAsync(confirmation);
            if (accountRevision != _accountRevision) return;
            if (!result.AccountFound)
            {
                AccountActionError = "Could not identify the local account to delete. Please try again.";
                return;
            }

            if (!result.Succeeded)
            {
                AccountActionError = result.FailureMessage ??
                    "Deletion could not be completed. Your local data may still be on this device. Please contact support before handing over the device.";
                return;
            }

            // The purge service owns device cleanup while it holds the account gate.
            if (_accountIdProvider is not null && await _accountIdProvider(CancellationToken.None) is { } replacement && replacement != Guid.Empty)
                return;
            if (accountRevision != _accountRevision) return;
            await _navigateAfterDeletionAsync(result.ManualAppleRevocationRequired);
        }
        catch (Exception ex)
        {
            if (accountRevision != _accountRevision) return;
            Trace.WriteLine($"[ProfileViewModel] Account deletion failed ({ex.GetType().Name}).");
            AccountActionError = "Deletion could not be completed. Please try again.";
        }
        finally
        {
            if (accountRevision == _accountRevision) IsAccountActionBusy = false;
        }
    }

    /// <summary>Stores the newly chosen avatar path and republishes everything that depends on whether a picture exists.</summary>
    public async Task UpdateProfileImageAsync(string? imagePath)
    {
        var accountRevision = _accountRevision;
        var savedImagePath = await _useCase.UpdateProfileImageAsync(imagePath);
        if (savedImagePath is null || accountRevision != _accountRevision)
            return;

        ProfileImagePath = savedImagePath;
    }

    /// <summary>The goal and its pace as the single line the details row shows, with no pace for goals that do not use</summary>
    /// one.</summary>
    private static string FormatNutritionGoalPace(UserGoal goal, WeightGoalPace pace)
    {
        return goal switch
        {
            UserGoal.FatLoss => pace switch
            {
                WeightGoalPace.Steady => "Fat Loss • Steady (12% deficit)",
                WeightGoalPace.Aggressive => "Fat Loss • Aggressive (22% deficit)",
                _ => "Fat Loss"
            },
            UserGoal.MuscleTone => pace switch
            {
                WeightGoalPace.Steady => "Muscle Tone • Steady (+150 kcal)",
                WeightGoalPace.Aggressive => "Muscle Tone • Aggressive (+300 kcal)",
                _ => "Muscle Tone"
            },
            UserGoal.Strength => "Strength • Maintenance",
            UserGoal.MaintainHealth => "Maintain Health",
            _ => goal.ToString()
        };
    }

    /// <summary>Refreshes the shown name when it changes.</summary>
    partial void OnNameChanged(string value)
    {
        OnPropertyChanged(nameof(UserInitial));
        OnPropertyChanged(nameof(UserName));
    }

    /// <summary>Refreshes the session count.</summary>
    partial void OnCompletedSessionsChanged(int value)
    {
        OnPropertyChanged(nameof(SessionCount));
    }

    /// <summary>Refreshes the phase count.</summary>
    partial void OnCyclesTrackedChanged(int value)
    {
        OnPropertyChanged(nameof(PhasesTracked));
        OnPropertyChanged(nameof(CyclesTrackedText));
    }

    /// <summary>Refreshes the phase visuals when the phase changes.</summary>
    private void NotifyPhaseChanged()
    {
        OnPropertyChanged(nameof(CurrentPhase));
        OnPropertyChanged(nameof(CurrentPhaseLabel));
        OnPropertyChanged(nameof(IsPhaseVisible));
        OnPropertyChanged(nameof(HasVisiblePhase));
        NotifyBloomChanged();
    }

    private void OnPhaseContextChanged(object? sender, EventArgs e) => NotifyPhaseChanged();

    /// <summary>Refreshes the photo state when the path changes.</summary>
    partial void OnProfileImagePathChanged(string value)
    {
        OnPropertyChanged(nameof(HasProfileImage));
        OnPropertyChanged(nameof(HasNoProfileImage));
        OnPropertyChanged(nameof(ProfileImageSource));
    }

    /// <summary>Refreshes the vault flags when photos change.</summary>
    partial void OnHasVaultPhotosChanged(bool value)
    {
        OnPropertyChanged(nameof(ShowVaultEmptyState));
        OnPropertyChanged(nameof(ShowVaultPhotoPreview));
        OnPropertyChanged(nameof(ShowVaultPrivacyOverlay));
    }

    /// <summary>Refreshes the vault flags when the blur changes.</summary>
    partial void OnIsVaultRevealedChanged(bool value)
    {
        OnPropertyChanged(nameof(ShowVaultPhotoPreview));
        OnPropertyChanged(nameof(ShowVaultPrivacyOverlay));
    }
}
