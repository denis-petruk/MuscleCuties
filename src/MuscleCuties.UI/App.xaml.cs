using System.Diagnostics.CodeAnalysis;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Maui.Controls;
using Microsoft.Maui.Storage;
using MuscleCuties.Core.Data;
using MuscleCuties.Core.Services;
using MuscleCuties.Core.Services.Auth;
using MuscleCuties.Core.Services.Notifications;
using MuscleCuties.Infrastructure.ApiClient;
using MuscleCuties.UI.Models.UI.Cycle;
using MuscleCuties.UI.Pages.Auth;
using MuscleCuties.UI.Pages.Dashboard;
using MuscleCuties.UI.Pages.Onboarding;
using MuscleCuties.UI.Pages.Startup;
using MuscleCuties.UI.Resources.Styles;
using MuscleCuties.UI.Services.Dashboard;
using MuscleCuties.UI.Services.Navigation;
using MuscleCuties.UI.Services.Notifications;
using MuscleCuties.UI.Services.Security;
using MuscleCuties.UI.Services.Workout;
using MuscleCuties.UI.ViewModels.Dashboard;
using MuscleCuties.UI.ViewModels.Cycle;
using MuscleCuties.UI.ViewModels.Nutrition;
using MuscleCuties.UI.ViewModels.Profile;
using MuscleCuties.UI.ViewModels.Workout;
using MuscleCuties.UseCases.Features.Onboarding.Quiz;
using MuscleCuties.UseCases.Features.Profile.WorkoutPreferences;
using MuscleCuties.UseCases.Features.Profile.UnitsDisplay;
using CyclePhaseDto = MuscleCuties.UseCases.Features.Cycle.Contracts.CyclePhaseDto;

namespace MuscleCuties.UI;

/// <summary>Owns the app's lifetime: creates the window and shell, runs startup routing once, and reacts to</summary>
/// foreground, background and day changes.</summary>
public partial class App : Application, IDisposable
{
    private readonly IServiceProvider _services;
    private readonly SessionEndCoordinator? _sessionEnd;
    private readonly SemaphoreSlim _rootNavigation = new(1, 1);
    private readonly AdaptivePhaseContext? _phaseContext;
    private bool _startupFailed;
    private bool _startupFailedToUnlockData;
    private bool _startupShowsWelcome;
    private AppStartupPage? _startupPage;
    private int _startupStarted;
    private Task? _startupTask;
    private DateTime _lastDashboardRefreshDate = DateTime.MinValue;
    private bool _isForeground;
    private bool _disposed;
    private CancellationTokenSource? _foregroundCancellation;
    private CancellationTokenSource? _midnightCancellation;
    /// <summary>Raised when the app leaves the foreground, so a running workout timer can be checkpointed before</summary>
    /// the process is suspended.</summary>
    internal event EventHandler? WorkoutTimingSuspending;
    /// <summary>Raised when the app is back in the foreground, so a workout can show the rest that is left.</summary>
    internal event EventHandler? WorkoutTimingReturning;
    internal event Action? WorkoutAccountDetaching;
    /// <summary>Raised when the app has gone to the background, so private content can be locked.</summary>
    internal event Action? Backgrounded;

    /// <summary>Builds the app, wiring the theme and session-loss handlers.</summary>
    public App(IServiceProvider services)
    {
        _services = services;
        InitializeComponent();
        _phaseContext = services.GetService<AdaptivePhaseContext>();
        if (_phaseContext is not null)
            _phaseContext.Changed += OnAdaptivePhaseChanged;
        SyncActivityTheme();
        ApplyAdaptiveTheme();
        RequestedThemeChanged += OnRequestedThemeChanged;
        Connectivity.Current.ConnectivityChanged += OnConnectivityChanged;
        if (services.GetService<IBackendSessionLostSignal>() is { } sessionLostSignal)
            _sessionEnd = new SessionEndCoordinator(
                sessionLostSignal,
                services.GetRequiredService<IBackendSessionTokenStore>(),
                () => _services.GetRequiredService<MobileJourneyCloudGateway>().LogoutAndPurgeLocalStateAsync(),
                () => _services.GetRequiredService<ILocalPhotoCacheService>().ClearAsync(),
                ShowSessionEndedSignInAsync);
    }

    /// <summary>Re-publishes the adaptive token set when the appearance changes, keeping phase and appearance independent.</summary>
    private void OnRequestedThemeChanged(object? sender, AppThemeChangedEventArgs e)
    {
        SyncActivityTheme(e.RequestedTheme);
        ApplyAdaptiveTheme();
    }

    /// <summary>Re-publishes the companion art key when the resolved phase or visibility changes; the
    /// palette itself follows only the appearance.</summary>
    private void OnAdaptivePhaseChanged(object? sender, EventArgs e) => ApplyAdaptiveTheme();

    /// <summary>Publishes the current appearance palette and the companion art key on the UI thread.
    /// The cycle phase selects the companion illustration, never the palette.</summary>
    internal void ApplyAdaptiveTheme()
    {
        if (!MainThread.IsMainThread)
        {
            MainThread.BeginInvokeOnMainThread(ApplyAdaptiveTheme);
            return;
        }

        var appearance = AppThemeResources.IsDark ? AdaptiveAppearance.Dusk : AdaptiveAppearance.Day;
        var phase = _phaseContext?.CurrentPhase ?? CyclePhaseDto.Unknown;
        var tokens = AppThemeResources.GetAdaptiveTokens(appearance) with
        {
            AssetKey = CyclePhaseAssets.GetAssetKey(phase)
        };
        AppThemeResources.ApplyAdaptiveTheme(tokens);
    }

    /// <summary>The "Sign in again" action: ends the session as sign-out does and opens sign-in.</summary>
    internal Task SignInAgainAsync() => _sessionEnd?.EndAsync() ?? ActivateRootAsync("LoginPage");

    /// <summary>U-01: opens sign-in with the calm "session has ended" line and the email when it is known.</summary>
    private Task<bool> ShowSessionEndedSignInAsync(string? signInIdentifier)
    {
        _services.GetRequiredService<INavigationContextService>()
            .Set(LoginPage.SessionEndedContextKey, signInIdentifier ?? string.Empty);
        return ActivateRootAsync("LoginPage");
    }

    /// <summary>Unhooks the session-loss handler and releases the foreground and midnight cancellations.</summary>
    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _sessionEnd?.Dispose();
        Connectivity.Current.ConnectivityChanged -= OnConnectivityChanged;
        if (_phaseContext is not null)
            _phaseContext.Changed -= OnAdaptivePhaseChanged;
        _foregroundCancellation?.Cancel();
        _foregroundCancellation?.Dispose();
        _foregroundCancellation = null;
        CancelMidnightRefresh();
        GC.SuppressFinalize(this);
    }

    /// <summary>Asks again for the screens that failed while the phone was offline.</summary>
    private async void OnConnectivityChanged(object? sender, ConnectivityChangedEventArgs args)
    {
        if (args.NetworkAccess != NetworkAccess.Internet)
            return;
        try
        {
            await _services.GetRequiredService<IAppPreloadService>().RetryAfterReconnectAsync();
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"[Preload] Retry after reconnect failed ({ex.GetType().Name}).");
        }
    }

    /// <summary>Clears the previous account's phase and Today presentation synchronously, before any await.</summary>
    internal void ResetAdaptivePhaseForAccountChange()
    {
        _services.GetService<AdaptivePhaseContext>()?.Invalidate();
        var dashboard = _services.GetService<DashboardViewModel>();
        if (dashboard is null)
            return;
        if (MainThread.IsMainThread)
            dashboard.ResetCheckInForAccountChange();
        else
            MainThread.BeginInvokeOnMainThread(dashboard.ResetCheckInForAccountChange);
    }

    /// <summary>Resolves today's phase for the signed-in account after a reset.</summary>
    internal Task RefreshAdaptivePhaseAsync()
    {
        var context = _services.GetService<AdaptivePhaseContext>();
        return context is null ? Task.CompletedTask : context.RefreshAsync();
    }

    /// <summary>The one reset-and-refresh path used at startup, authenticated entry and account replacement.</summary>
    internal async Task ResetAndRefreshAdaptivePhaseAsync()
    {
        ResetAdaptivePhaseForAccountChange();
        await RefreshAdaptivePhaseAsync();
    }

    /// <summary>Replaces the single local-midnight callback, so a timezone change or resume reschedules it.</summary>
    private void ScheduleMidnightRefresh()
    {
        if (_disposed)
            return;
        CancelMidnightRefresh();
        var cancellation = new CancellationTokenSource();
        _midnightCancellation = cancellation;
        _ = RunMidnightRefreshLoopAsync(cancellation.Token);
    }

    /// <summary>Cancels the local-midnight callback during teardown or sign-out.</summary>
    private void CancelMidnightRefresh()
    {
        var cancellation = Interlocked.Exchange(ref _midnightCancellation, null);
        if (cancellation is null)
            return;
        cancellation.Cancel();
        cancellation.Dispose();
    }

    /// <summary>Waits for the next local midnight, refreshes the phase and Today, then reschedules for the next one.</summary>
    private async Task RunMidnightRefreshLoopAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                var now = DateTime.Now;
                var nextMidnight = now.Date.AddDays(1);
                var delay = nextMidnight - now;
                if (delay < TimeSpan.FromSeconds(1))
                    delay = TimeSpan.FromSeconds(1);
                await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
                if (cancellationToken.IsCancellationRequested)
                    return;
                if (DateTime.Now < nextMidnight)
                    continue;
                await MainThread.InvokeOnMainThreadAsync(async () =>
                {
                    await RefreshAdaptivePhaseAsync();
                    await HandleDayChangeAsync();
                });
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"[Startup] Midnight phase refresh failed ({ex.GetType().Name}).");
        }
    }

    /// <summary>Stops the midnight callback when the window is torn down.</summary>
    private void OnWindowDestroying(object? sender, EventArgs e)
    {
        CancelMidnightRefresh();
    }

    /// <summary>Publishes the effective theme to the workout palette, resolving the system default when the</summary>
    /// requested theme is unspecified.</summary>
    private static void SyncActivityTheme(AppTheme? theme = null)
    {
        var resolved = theme ?? Current?.RequestedTheme ?? AppTheme.Unspecified;
        if (resolved == AppTheme.Unspecified)
            resolved = AppInfo.RequestedTheme == AppTheme.Unspecified ? AppTheme.Light : AppInfo.RequestedTheme;

        WorkoutPresentationPalette.IsDarkTheme = resolved == AppTheme.Dark;
    }

    /// <summary>Creates the window that hosts the shell.</summary>
    protected override Window CreateWindow(IActivationState? activationState)
    {
        var window = new Window(_services.GetRequiredService<AppShell>());
        window.Created += OnWindowCreated;
        window.Resumed += OnWindowResumed;
        window.Stopped += OnWindowStopped;
        window.Destroying += OnWindowDestroying;
        return window;
    }

    /// <summary>First window: the app is foreground from now on, and startup routing begins exactly once.</summary>
    private void OnWindowCreated(object? sender, EventArgs e)
    {
        _isForeground = true;
        _foregroundCancellation?.Dispose();
        _foregroundCancellation = new CancellationTokenSource();
        ApplyAdaptiveTheme();
        ScheduleMidnightRefresh();
        BeginStartup();
    }

    /// <summary>Starts startup routing once per launch. A page handed in later still receives the earlier</summary>
    /// failure, so a retry affordance is never lost to a race.</summary>
    internal void BeginStartup(AppStartupPage? startupPage = null)
    {
        if (startupPage is not null)
        {
            _startupPage = startupPage;
            if (_startupFailed)
                startupPage.ShowStartupError(_startupFailedToUnlockData);
            else if (_startupShowsWelcome)
                startupPage.ShowSignedOutWelcome();
            else if (_startupTask is { IsCompleted: true })
                // Opened again after a signed-in launch, such as Back from Log in after logging out: route again.
                Interlocked.Exchange(ref _startupStarted, 0);
        }

        if (Interlocked.Exchange(ref _startupStarted, 1) != 0)
            return;

        _startupTask = InitializeAndRouteAsync();
    }

    /// <summary>Waits for the failed attempt to finish, clears the failure, and starts routing again.</summary>
    internal async Task RetryStartupAsync()
    {
        if (_startupTask is { } previousStartup)
            await previousStartup;

        _startupFailed = false;
        _startupShowsWelcome = false;
        Interlocked.Exchange(ref _startupStarted, 0);
        BeginStartup();
    }

    /// <summary>Reveals the signed-out welcome panel on the existing startup gate without navigating away.</summary>
    private Task ShowSignedOutWelcomeAsync()
    {
        ResetAdaptivePhaseForAccountChange();
        CancelMidnightRefresh();
        _startupFailed = false;
        _startupShowsWelcome = true;
        _ = PrefetchQuizAsync();
        return MainThread.InvokeOnMainThreadAsync(() => _startupPage?.ShowSignedOutWelcome());
    }

    /// <summary>Loads the quiz definition for a signed-out person, so sign-up never waits for it. The store keeps it in
    /// memory; a failure is silent because the page asks again.</summary>
    private async Task PrefetchQuizAsync()
    {
        try
        {
            await _services.GetRequiredService<IOnboardingQuizUseCase>().LoadQuestionsAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"[Startup] Quiz prefetch failed ({ex.GetType().Name}).");
        }
    }

    /// <summary>Signed out: continues a verified sign-up that was closed before Save, otherwise shows Welcome.</summary>
    private async Task ShowSignedOutStartAsync()
    {
        var resume = await _services.GetRequiredService<IPendingRegistrationService>().ResumeAsync();
        switch (resume.Status)
        {
            case RegistrationResumeStatus.Resumed:
                _ = PrefetchQuizAsync();
                await ActivateRootAsync(nameof(ProfileSetupPage));
                break;
            case RegistrationResumeStatus.Expired:
                _services.GetRequiredService<INavigationContextService>()
                    .Set(RegisterPage.ExpiredRegistrationContextKey, resume.Email);
                // Welcome stays underneath, so Back from Create account returns to it.
                await ShowSignedOutWelcomeAsync();
                await OpenRegisterFromWelcomeAsync();
                break;
            default:
                await ShowSignedOutWelcomeAsync();
                break;
        }
    }

    /// <summary>A sign-up whose verification ran out while the app was away starts again from Create account.</summary>
    private async Task HandleExpiredSignUpAsync()
    {
        // The start itself makes the same check.
        if (_startupTask is not { IsCompleted: true })
            return;

        try
        {
            if (!_services.GetRequiredService<IPendingRegistrationService>().TryExpire(out var email))
                return;

            _services.GetRequiredService<INavigationContextService>()
                .Set(RegisterPage.ExpiredRegistrationContextKey, email);
            // Log in becomes the root, so Back from Create account has somewhere to go.
            await ActivateRootAsync("LoginPage");
            await OpenRegisterFromWelcomeAsync();
        }
        catch (Exception exception)
        {
            Trace.WriteLine($"[Registration] Expired sign-up not reopened ({exception.GetType().Name}).");
        }
    }

    /// <summary>Leaves the welcome panel for the existing sign-in root.</summary>
    internal Task OpenLoginFromWelcomeAsync() => ActivateRootAsync("LoginPage");

    /// <summary>Leaves the welcome panel for the existing registration route, so back returns to welcome.</summary>
    internal async Task OpenRegisterFromWelcomeAsync()
    {
        ResetAdaptivePhaseForAccountChange();
        if (Shell.Current is AppShell shell)
        {
            await MainThread.InvokeOnMainThreadAsync(() => shell.GoToAsync(nameof(RegisterPage), false));
            return;
        }

        await ActivateRootAsync("LoginPage");
    }

    /// <summary>Signs out, purges the local account state and photo cache, then retries startup. Cleanup errors are</summary>
    /// logged rather than blocking the restart.</summary>
    internal async Task ResetAndRestartAsync()
    {
        ResetAdaptivePhaseForAccountChange();
        CancelMidnightRefresh();
        try
        {
            using var scope = _services.CreateScope();
            var cloudGateway = scope.ServiceProvider.GetService<MobileJourneyCloudGateway>();
            if (cloudGateway is not null)
            {
                await cloudGateway.LogoutAndPurgeLocalStateAsync().ConfigureAwait(false);
            }

            var photoCache = scope.ServiceProvider.GetService<ILocalPhotoCacheService>();
            if (photoCache is not null)
            {
                await photoCache.ClearAsync().ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"[Startup] ResetAndRestartAsync cleanup exception ({ex.GetType().Name}).");
        }

        await RetryStartupAsync();
    }

    /// <summary>Forgets the startup page once it is gone, so a later failure is not reported to a disposed page.</summary>
    internal void DetachStartupPage(AppStartupPage startupPage)
    {
        if (ReferenceEquals(_startupPage, startupPage))
            _startupPage = null;
    }

    /// <summary>The startup decision: clear stale keychain entries on a fresh install, read the account, then route</summary>
    /// to setup, dashboard or sign-in. A stored session whose state cannot be read is a failed verification, not</summary>
    /// a sign-out.</summary>
    private async Task InitializeAndRouteAsync()
    {
        var unlockingData = false;
        try
        {
            if (!Preferences.Default.ContainsKey("mc_has_run_before"))
            {
                try
                {
                    SecureStorage.Default.RemoveAll();
                }
                catch (Exception ex)
                {
                    Trace.WriteLine($"[Startup] SecureStorage.RemoveAll on fresh install failed ({ex.GetType().Name}).");
                }
                finally
                {
                    Preferences.Default.Set("mc_has_run_before", true);
                }
            }

            using var scope = _services.CreateScope();
            var authService = scope.ServiceProvider.GetRequiredService<IAuthService>();
            var currentUser = await DataLoadScheduler.RunAsync(authService.GetCurrentUserStateAsync);
            if (currentUser is not null)
            {
                await _services.GetRequiredService<IPhotoCacheAccountLifecycle>()
                    .ActivateCurrentAccountAsync();
                var shell = Shell.Current as AppShell ?? _services.GetRequiredService<AppShell>();
                shell.MarkAuthenticationVerified();

                var startupRoute = StartupRoutingRule.Resolve(
                    stateReadFailed: false,
                    hasSession: await authService.IsLoggedInAsync(),
                    onboardingIncomplete: !currentUser.IsOnboardingComplete);
                // A session means that sign-up is over, even when the app closed before it could forget it.
                if (startupRoute != StartupRoute.Login)
                    _services.GetRequiredService<IPendingRegistrationService>().Clear();

                if (startupRoute == StartupRoute.ProfileSetup)
                {
                    await ActivateRootAsync(nameof(ProfileSetupPage));
                    return;
                }
                if (startupRoute == StartupRoute.Dashboard && !currentUser.IsOnboardingComplete)
                {
                    await NavigateToDashboardAsync(currentUser.UserId, preloadTabs: false);
                    return;
                }
                if (startupRoute == StartupRoute.Login)
                {
                    await ShowSignedOutStartAsync();
                    return;
                }

#if DEBUG
                var initialRoute = Environment.GetEnvironmentVariable("MUSCLECUTIES_INITIAL_ROUTE");
                if (!string.IsNullOrWhiteSpace(initialRoute))
                {
                    try
                    {
                        await ResetAndRefreshAdaptivePhaseAsync();
                        await shell.GoToAsync(initialRoute, false);
                        _ = ScheduleNotificationsAsync(currentUser.UserId);
                        return;
                    }
                    catch (Exception ex)
                    {
                        Trace.WriteLine($"[Startup] Failed to navigate to initial route {initialRoute} ({ex.GetType().Name}).");
                    }
                }
#endif

                await NavigateToDashboardAsync(currentUser.UserId);
                return;
            }

            if (await authService.IsLoggedInAsync())
            {
                // A stored session whose state cannot be resolved is a failed verification.
                ResetAdaptivePhaseForAccountChange();
                _startupShowsWelcome = false;
                _startupFailed = true;
                _startupPage?.ShowStartupError(false);
                return;
            }

            await ShowSignedOutStartAsync();
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"[Startup] InitializeAndRouteAsync failed ({ex.GetType().Name}).");
            ResetAdaptivePhaseForAccountChange();
            await MainThread.InvokeOnMainThreadAsync(() =>
            {
                _startupFailed = true;
                _startupFailedToUnlockData = unlockingData;
                _startupShowsWelcome = false;
                _startupPage?.ShowStartupError(unlockingData);
            });
        }
    }

    /// <summary>Activates the dashboard, warms the other screens behind it, then schedules notifications.</summary>
    private async Task NavigateToDashboardAsync(int userId, bool preloadTabs = true)
    {
        // The first load can be the call that finds the session refused; sign-in is then already on its way.
        if (!await OpenDashboardAsync())
            return;

        _ = MauiProgram.PreloadTabsAsync(_services.GetRequiredService<IAppPreloadService>(), hasPlan: preloadTabs);

        _ = ScheduleNotificationsAsync(userId);
    }

    /// <summary>Restores today's phase from the saved Cycle copy, so Today opens with its own artwork.</summary>
    private async Task RestorePhaseAsync()
    {
        if (_services.GetService<AdaptivePhaseContext>() is not { } context)
            return;
        try
        {
            using var limit = new CancellationTokenSource(DashboardViewModel.FirstContentLimit);
            await context.RestoreAsync(_services.GetRequiredService<CycleViewModel>().ReadSavedOverviewAsync, limit.Token)
                .WaitAsync(limit.Token);
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"[Startup] Saved phase unavailable ({ex.GetType().Name}).");
        }
    }

    /// <summary>Builds the other tabs once Today has settled, so the first tap on a tab only shows it.</summary>
    private async Task PrepareTabsAsync()
    {
        try
        {
            await _services.GetRequiredService<DashboardViewModel>().LoadDataCommand.ExecuteAsync(null);
            await Task.Delay(TimeSpan.FromSeconds(1));
            await MainThread.InvokeOnMainThreadAsync(() => (Shell.Current as AppShell)?.PrepareTabsAsync() ?? Task.CompletedTask);
            // Joins the warm-up that is already reading Train; its week names the next session on Today.
            await _services.GetRequiredService<WorkoutViewModel>().LoadDataCommand.ExecuteAsync(null);
            await MainThread.InvokeOnMainThreadAsync(_services.GetRequiredService<DashboardViewModel>().RefreshWeekSessionsAsync);
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"[Preload] Tab preparation failed ({ex.GetType().Name}).");
        }
    }

    /// <summary>Opens Today with its content: clears the previous account first, then holds for the saved copy or the live
    /// answer, then switches the root. Clearing after the hold would blank what was just loaded.</summary>
    internal async Task<bool> OpenDashboardAsync()
    {
        ResetAdaptivePhaseForAccountChange();
        await Task.WhenAll(RestorePhaseAsync(), _services.GetRequiredService<DashboardViewModel>()
            .HoldForFirstContentAsync(DashboardViewModel.FirstContentLimit));
        if (!await ActivateRootAsync(nameof(DashboardPage)))
            return false;
        _ = PrepareTabsAsync();
        return true;
    }

    [SuppressMessage("Performance", "CA1822:Mark members as static",
        Justification = "Exposed as an application navigation operation to page coordinators.")]
    /// <summary>Switches the shell's root. Signing in clears the half-finished workout-preference draft and the</summary>
    /// previous account's check-in state; any other root marks the session as verified and refreshes the</summary>
    /// workout time zone while foregrounded.</summary>
    /// <returns>False when the dashboard was not opened because the session has ended; sign-in is shown instead.</returns>
    internal async Task<bool> ActivateRootAsync(string route)
    {
        // One root change at a time: a dashboard that is still opening must not land on top of sign-in.
        await _rootNavigation.WaitAsync();
        var sessionEnded = false;
        try
        {
            sessionEnded = route == nameof(DashboardPage) && _sessionEnd is not null &&
                           !await _sessionEnd.HasSessionAsync();
            if (!sessionEnded)
                await ShowRootAsync(route);
        }
        finally
        {
            _rootNavigation.Release();
        }

        if (sessionEnded)
        {
            if (!await _sessionEnd!.JoinEndingAsync())
                await ActivateRootAsync("LoginPage");
            return false;
        }

        if (route == "LoginPage")
            return true;
        await RefreshAdaptivePhaseAsync();
        ScheduleMidnightRefresh();
        if (_isForeground)
            _ = UpdateForegroundCalendarAsync();
        return true;
    }

    private async Task ShowRootAsync(string route)
    {
        // OpenDashboardAsync has already cleared the previous account and loaded this one.
        if (route != nameof(DashboardPage))
            ResetAdaptivePhaseForAccountChange();
        if (route == "LoginPage")
        {
            CancelMidnightRefresh();
            _services.GetRequiredService<IAppPreloadService>().CancelPreload();
            _services.GetRequiredService<FirstEntryOffer>().Disarm();
            _ = _services.GetRequiredService<ReminderScheduler>().ClearAsync();
            _ = PrefetchQuizAsync();
            _services.GetRequiredService<INavigationContextService>()
                .TryTake<WorkoutPreferencesDto>(ProfileWorkoutPreferencesViewModel.DraftPreferencesContextKey, out _);
        }
        await MainThread.InvokeOnMainThreadAsync(async () =>
        {
            var shell = Shell.Current as AppShell
                ?? throw new InvalidOperationException("The active app shell is unavailable.");
            if (route == "LoginPage")
            {
                WorkoutAccountDetaching?.Invoke();
                _services.GetRequiredService<IAppPreloadService>().InvalidateAll();
                _services.GetRequiredService<WorkoutViewModel>().ResetForAccountChange();
                _services.GetRequiredService<DashboardViewModel>().ResetCheckInForAccountChange();
                _services.GetRequiredService<ProfileViewModel>().ResetForAccountChange();
                _services.GetRequiredService<CycleViewModel>().ResetForAccountChange();
                _services.GetRequiredService<NutritionViewModel>().ResetForAccountChange();
                _lastDashboardRefreshDate = DateTime.MinValue;
            }
            if (route != "LoginPage")
                shell.MarkAuthenticationVerified();
            await shell.GoToAsync($"//{route}", false);
            if (route == nameof(DashboardPage))
                _lastDashboardRefreshDate = DateTime.Today;
        });
        Trace.WriteLine($"[Navigation] {route} selected as the app root.");
    }

    /// <summary>Waits briefly for the dashboard to become the current page, returning null instead of blocking</summary>
    /// startup when it never does.</summary>
    internal static async Task<DashboardPage?> WaitForDashboardPageAsync()
    {
        var ready = new TaskCompletionSource<DashboardPage?>(TaskCreationOptions.RunContinuationsAsynchronously);
        Shell? shell = null;

        void OnNavigated(object? sender, ShellNavigatedEventArgs args)
        {
            if (Shell.Current?.CurrentPage is DashboardPage dashboard)
                ready.TrySetResult(dashboard);
        }

        var immediate = await MainThread.InvokeOnMainThreadAsync(() =>
        {
            shell = Shell.Current;
            if (shell?.CurrentPage is DashboardPage dashboard)
                return dashboard;

            if (shell is not null)
                shell.Navigated += OnNavigated;
            return null;
        });

        if (immediate is not null || shell is null)
            return immediate;

        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(1));
            await using var registration = timeout.Token.Register(() => ready.TrySetResult(null));
            return await ready.Task;
        }
        finally
        {
            await MainThread.InvokeOnMainThreadAsync(() => shell.Navigated -= OnNavigated);
        }
    }

    /// <summary>Brings the scheduled notifications in line with the reminder switches.</summary>
    private async Task ScheduleNotificationsAsync(int userId)
    {
        try
        {
            await _services.GetRequiredService<ReminderScheduler>().ApplyAsync(userId);
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"[Startup] ScheduleNotificationsAsync failed ({ex.GetType().Name}).");
        }
    }

    /// <summary>Reschedules after a reminder switch or one of its times or days changes.</summary>
    public async Task RescheduleRemindersAsync()
    {
        var userId = await _services.GetRequiredService<ICurrentProfileUserIdProvider>()
            .GetCurrentUserIdAsync(CancellationToken.None);
        if (userId > 0)
            await ScheduleNotificationsAsync(userId);
    }

    /// <summary>Back in the foreground: restarts the foreground cancellation token, refreshes the workout time</summary>
    /// zone, and catches up if the date changed while the app was away.</summary>
    private void OnWindowResumed(object? sender, EventArgs e)
    {
        _isForeground = true;
        _foregroundCancellation?.Cancel();
        _foregroundCancellation?.Dispose();
        _foregroundCancellation = new CancellationTokenSource();
        WorkoutTimingReturning?.Invoke(this, EventArgs.Empty);
        _ = UpdateForegroundCalendarAsync();
        _ = HandleExpiredSignUpAsync();
        _ = HandleDayChangeAsync();
        _ = RefreshAdaptivePhaseAsync();
        ApplyAdaptiveTheme();
        ScheduleMidnightRefresh();
    }

    /// <summary>Leaving the foreground: cancels in-flight foreground work and tells a running workout to checkpoint</summary>
    /// its timer before suspension.</summary>
    private void OnWindowStopped(object? sender, EventArgs e)
    {
        _isForeground = false;
        _foregroundCancellation?.Cancel();
        WorkoutTimingSuspending?.Invoke(this, EventArgs.Empty);
        Backgrounded?.Invoke();
    }

    /// <summary>Sends the device time zone to the server, but only while foregrounded and signed in, so a</summary>
    /// backgrounded app does not write.</summary>
    private async Task UpdateForegroundCalendarAsync()
    {
        try
        {
            var cancellationToken = _foregroundCancellation?.Token ?? CancellationToken.None;
            var tokenStore = _services.GetRequiredService<IBackendSessionTokenStore>();
            var tokens = await tokenStore.ReadTokensAsync(cancellationToken);
            if (!_isForeground || tokens is null)
                return;
            await _services.GetRequiredService<IWorkoutAccountCalendarClient>().UpdateForegroundTimeZoneAsync(cancellationToken);
        }
        catch (Exception exception)
        {
            Trace.WriteLine($"[WorkoutCalendar] Foreground update failed ({exception.GetType().Name}).");
        }
    }

    /// <summary>After midnight, invalidates and reloads the dashboard so the first screen of the day is not</summary>
    /// yesterday's. Does nothing until the initial startup routing has completed.</summary>
    private async Task HandleDayChangeAsync()
    {
        if (_startupTask is not { IsCompleted: true })
            return;

        try
        {
            var preloadService = _services.GetRequiredService<IAppPreloadService>();
            if (DateTime.Today <= _lastDashboardRefreshDate)
                return;

            preloadService.InvalidateAll();
            await preloadService.PreloadDashboardAsync();
            // Today's meal card reads the nutrition plan, so the plan is reloaded for the new day as well.
            await _services.GetRequiredService<MuscleCuties.UI.ViewModels.Nutrition.NutritionViewModel>().LoadDataCommand.ExecuteAsync(null);
            _lastDashboardRefreshDate = DateTime.Today;
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"[Startup] HandleDayChangeAsync failed ({ex.GetType().Name}).");
        }
    }
}
