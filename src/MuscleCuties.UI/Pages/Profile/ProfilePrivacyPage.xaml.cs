using System.Windows.Input;
using CommunityToolkit.Mvvm.Input;
using MuscleCuties.UI.Services.Localization;
using MuscleCuties.UI.ViewModels.Profile;

namespace MuscleCuties.UI.Pages.Profile;

/// <summary>
///     Privacy page: data handling, health sync disclosure, and account deletion.
/// </summary>
public partial class ProfilePrivacyPage : ContentPage
{
    public const string PrivacyPolicyUrl = "https://musclecuties.app/privacy";
    public const string TermsOfUseUrl = "https://musclecuties.app/terms";

    /// <summary>The command that returns to the profile.</summary>
    public ICommand BackCommand { get; }
    /// <summary>Opens the private photo album.</summary>
    public ICommand OpenAlbumCommand { get; }
    /// <summary>Opens the privacy notice.</summary>
    public ICommand OpenPolicyCommand { get; }
    /// <summary>Opens the terms of use.</summary>
    public ICommand OpenTermsCommand { get; }
    /// <summary>The health sync settings shown on the page.</summary>
    public ProfileHealthSyncViewModel HealthSync { get; }
    /// <summary>The account-scoped phase visibility switch and preview shown on the page.</summary>
    public ProfilePhaseVisibilityViewModel PhaseVisibility { get; }

    /// <summary>The private photo lock switch.</summary>
    public PhotoLockSettingViewModel PhotoLock { get; }

    /// <summary>The reminder switches.</summary>
    public RemindersViewModel Reminders { get; }

    /// <summary>Opens this app's page in the system settings.</summary>
    public ICommand OpenSystemSettingsCommand { get; } = new RelayCommand(() => AppInfo.Current.ShowSettingsUI());

    /// <summary>Takes the health-sync state, phase visibility, photo lock and reminders the page displays.</summary>
    public ProfilePrivacyPage(ProfileHealthSyncViewModel healthSync, ProfilePhaseVisibilityViewModel phaseVisibility,
        PhotoLockSettingViewModel photoLock, RemindersViewModel reminders)
    {
        Reminders = reminders;
        PhotoLock = photoLock;
        HealthSync = healthSync;
        PhaseVisibility = phaseVisibility;
        BackCommand = new AsyncRelayCommand(() => LeaveAsync(NavigateBackAsync));
        OpenAlbumCommand = new AsyncRelayCommand(() => LeaveAsync(() =>
            Shell.Current?.GoToAsync(nameof(PhotoJourneyVaultPage), false) ?? Task.CompletedTask));
        OpenPolicyCommand = new AsyncRelayCommand(() => OpenPolicySafelyAsync(OpenPrivacyPolicyAsync));
        OpenTermsCommand = new AsyncRelayCommand(() => OpenPolicySafelyAsync(OpenTermsOfUseAsync));
        BindingContext = this;
        this.InitializeWithTiming(InitializeComponent);
    }

    /// <summary>Starts the health sync section and observes phase visibility when the page appears.</summary>
    protected override void OnAppearing()
    {
        base.OnAppearing();
        PhaseVisibility.Attach();
        _ = HealthSync.RefreshAsync();
        _ = PhotoLock.RefreshAsync();
        _ = Reminders.RefreshAsync();
        if (Window is { } window)
        {
            _window = window;
            window.Resumed += OnWindowResumed;
        }
    }

    private Window? _window;

    /// <summary>Back from the system settings the permission may have changed.</summary>
    private void OnWindowResumed(object? sender, EventArgs e) => _ = Reminders.RefreshAsync();

    /// <summary>Stops observing phase visibility when the page leaves the screen.</summary>
    protected override void OnDisappearing()
    {
        PhaseVisibility.Detach();
        if (_window is not null)
            _window.Resumed -= OnWindowResumed;
        base.OnDisappearing();
    }

    /// <summary>Asks before an unsaved choice is dropped.</summary>
    private Task<bool> LeaveAsync(Func<Task> navigate) =>
        ProfileNavigationGuard.TryNavigateBackAsync(PhaseVisibility.HasPendingChoice,
            ProfileDiscardPrompt.ConfirmAsync, navigate);

    /// <summary>Keeps the platform back gesture behind the same question.</summary>
    protected override bool OnBackButtonPressed()
    {
        if (!PhaseVisibility.HasPendingChoice)
            return base.OnBackButtonPressed();

        BackCommand.Execute(null);
        return true;
    }

    private bool _isOpeningPolicy;

    /// <summary>Goes back, doing nothing when there is no shell to navigate.</summary>
    private static async Task NavigateBackAsync()
    {
        if (Shell.Current is not { } shell)
            return;

        try
        {
            await shell.GoToAsync("..", false);
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"[ProfilePrivacyPage] Back navigation failed ({ex.GetType().Name}).");
        }
    }

    /// <summary>Prevents re-entrant taps and isolates unexpected exceptions from async void policy handlers.</summary>
    private async Task OpenPolicySafelyAsync(Func<Task> openAction)
    {
        if (_isOpeningPolicy)
            return;

        _isOpeningPolicy = true;
        try
        {
            await openAction();
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"[ProfilePrivacyPage] Policy open failed ({ex.GetType().Name}).");
        }
        finally
        {
            _isOpeningPolicy = false;
        }
    }

    /// <summary>Opens the privacy policy in the system browser.</summary>
    public static Task OpenPrivacyPolicyAsync() =>
        OpenPolicyAsync(
            PrivacyPolicyUrl,
            "Profile_Privacy_UnavailableTitle",
            "Profile_Privacy_UnavailableMessage");

    /// <summary>Opens the terms of use in the system browser.</summary>
    public static Task OpenTermsOfUseAsync() =>
        OpenPolicyAsync(
            TermsOfUseUrl,
            "Profile_Privacy_TermsUnavailableTitle",
            "Profile_Privacy_TermsUnavailableMessage");

    /// <summary>Opens a policy in the browser; when no browser can handle the link it explains why in the reader's</summary>
    /// language instead of failing silently.</summary>
    private static async Task OpenPolicyAsync(string url, string unavailableTitleKey, string unavailableMessageKey)
    {
        var isRussian = LocalizationService.ActiveLanguage == LocalizationService.RussianLanguageCode;
        if (Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
            uri.Scheme == Uri.UriSchemeHttps && string.IsNullOrEmpty(uri.UserInfo))
        {
            try
            {
                var policyUri = new UriBuilder(uri) { Query = isRussian ? "lang=ru" : "lang=en" }.Uri;
                if (await Launcher.Default.OpenAsync(policyUri))
                    return;
            }
            catch (Exception)
            {
                // Show the same recovery message when the browser cannot open.
            }
        }

        if (Shell.Current is { } shell)
            await shell.DisplayAlertAsync(
                UiTextCatalog.Get(unavailableTitleKey),
                UiTextCatalog.Get(unavailableMessageKey),
                UiTextCatalog.Get("Profile_Privacy_Ok"));
    }
}
