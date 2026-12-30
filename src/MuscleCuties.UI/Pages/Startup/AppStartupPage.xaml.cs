using Microsoft.Maui.Controls;

namespace MuscleCuties.UI.Pages.Startup;

/// <summary>
///     Launch page that resolves the session and routes to login, onboarding, or the app.
/// </summary>
public partial class AppStartupPage : ContentPage
{
    private bool _isActionInProgress;
    private bool _isThemeHandlerAttached;

    /// <summary>Initializes the startup page declared in its XAML.</summary>
    public AppStartupPage()
    {
        this.InitializeWithTiming(InitializeComponent);
        ApplyTheme();
    }

    /// <summary>Shows the startup failure with the wording that matches it: an unlock problem is recoverable by unlocking,
    /// anything else by retrying or resetting.</summary>
    internal void ShowStartupError(bool unableToUnlockData)
    {
        StartupWelcomeContent.IsVisible = false;
        StartupLogo.IsVisible = false;
        StartupLoadingContent.IsVisible = true;
        StartupErrorLabel.Text = unableToUnlockData ? UiTextCatalog.Get("Dashboard_Startup_UnlockFailedTitle") : UiTextCatalog.Get("Startup_UnableToStart");
        StartupRecoveryLabel.Text = unableToUnlockData
            ? UiTextCatalog.Get("Startup_UnlockRecovery")
            : UiTextCatalog.Get("Startup_StartRecovery");
        StartupActivityIndicator.IsVisible = false;
        StartupActivityIndicator.IsRunning = false;
        StartupStatusLabel.IsVisible = false;
        StartupErrorLabel.IsVisible = true;
        StartupRecoveryLabel.IsVisible = true;
        StartupErrorFooter.IsVisible = true;
        RetryButton.IsVisible = true;
        RetryButton.IsEnabled = true;
        ResetButton.IsVisible = true;
        ResetButton.IsEnabled = true;
    }

    /// <summary>Shows the illustrated introduction only when startup resolved a signed-out session with no route
    /// error; the loading gate and launch artwork stay hidden behind this read-only panel.</summary>
    internal void ShowSignedOutWelcome()
    {
        StartupErrorLabel.IsVisible = false;
        StartupRecoveryLabel.IsVisible = false;
        StartupErrorFooter.IsVisible = false;
        RetryButton.IsVisible = false;
        ResetButton.IsVisible = false;
        StartupActivityIndicator.IsRunning = false;
        StartupActivityIndicator.IsVisible = false;
        StartupStatusLabel.IsVisible = false;
        StartupLogo.IsVisible = false;
        StartupLoadingContent.IsVisible = false;
        StartupWelcomeContent.IsVisible = true;
    }

    /// <summary>Puts the page back on the loading artwork while a retry or reset is being verified.</summary>
    private void ShowLoadingState()
    {
        StartupWelcomeContent.IsVisible = false;
        StartupLogo.IsVisible = false;
        StartupLoadingContent.IsVisible = true;
        StartupErrorFooter.IsVisible = false;
        StartupErrorLabel.IsVisible = false;
        StartupRecoveryLabel.IsVisible = false;
        RetryButton.IsVisible = false;
        ResetButton.IsVisible = false;
        StartupActivityIndicator.IsVisible = true;
        StartupActivityIndicator.IsRunning = true;
        StartupStatusLabel.IsVisible = true;
    }

    /// <summary>Opens registration without changing the startup routing decision or session gate.</summary>
    private async void OnWelcomeCreateAccountClicked(object? sender, EventArgs e)
    {
        if (_isActionInProgress)
            return;

        _isActionInProgress = true;
        try
        {
            if (Application.Current is App app)
                await app.OpenRegisterFromWelcomeAsync();
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"[AppStartupPage] Welcome registration navigation failed ({ex.GetType().Name}).");
        }
        finally
        {
            _isActionInProgress = false;
        }
    }

    /// <summary>Opens sign-in without changing the startup routing decision or session gate.</summary>
    private async void OnWelcomeLoginClicked(object? sender, EventArgs e)
    {
        if (_isActionInProgress)
            return;

        _isActionInProgress = true;
        try
        {
            if (Application.Current is App app)
                await app.OpenLoginFromWelcomeAsync();
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"[AppStartupPage] Welcome login navigation failed ({ex.GetType().Name}).");
        }
        finally
        {
            _isActionInProgress = false;
        }
    }

    /// <summary>Retries startup with the buttons disabled, so a slow retry cannot be started twice.</summary>
    private async void OnRetryClicked(object? sender, EventArgs e)
    {
        if (_isActionInProgress)
            return;

        _isActionInProgress = true;
        RetryButton.IsEnabled = false;
        ResetButton.IsEnabled = false;
        ShowLoadingState();
        StartupStatusLabel.Text = UiTextCatalog.Get("Startup_Starting");
        try
        {
            if (Application.Current is App app)
                await app.RetryStartupAsync();
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"[AppStartupPage] Startup retry failed ({ex.GetType().Name}).");
            ShowStartupError(false);
        }
        finally
        {
            _isActionInProgress = false;
        }
    }

    /// <summary>Resets local state and restarts startup, guarded like the retry.</summary>
    private async void OnResetClicked(object? sender, EventArgs e)
    {
        if (_isActionInProgress)
            return;

        _isActionInProgress = true;
        RetryButton.IsEnabled = false;
        ResetButton.IsEnabled = false;
        try
        {
            var confirmed = await DisplayAlertAsync(
                UiTextCatalog.Get("Startup_ResetConfirmationTitle"),
                UiTextCatalog.Get("Startup_ResetConfirmationBody"),
                UiTextCatalog.Get("Startup_ResetAndRepopulate"),
                UiTextCatalog.Get("Common_Cancel"));

            if (!confirmed)
            {
                RetryButton.IsEnabled = true;
                ResetButton.IsEnabled = true;
                return;
            }

            ShowLoadingState();
            StartupStatusLabel.Text = UiTextCatalog.Get("Startup_Reinitializing");

            if (Application.Current is App app)
                await app.ResetAndRestartAsync();
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"[AppStartupPage] Startup reset failed ({ex.GetType().Name}).");
            ShowStartupError(false);
        }
        finally
        {
            _isActionInProgress = false;
        }
    }

    /// <summary>Starts the app setup when the page appears.</summary>
    protected override void OnAppearing()
    {
        base.OnAppearing();
        ApplyTheme();

        if (Application.Current is App app)
            app.BeginStartup(this);

        if (!_isThemeHandlerAttached && Application.Current is not null)
        {
            Application.Current.RequestedThemeChanged += OnRequestedThemeChanged;
            _isThemeHandlerAttached = true;
        }
    }

    /// <summary>Stops the setup animation when the page goes away.</summary>
    protected override void OnDisappearing()
    {
        if (Application.Current is App app)
            app.DetachStartupPage(this);

        if (_isThemeHandlerAttached && Application.Current is not null)
        {
            Application.Current.RequestedThemeChanged -= OnRequestedThemeChanged;
            _isThemeHandlerAttached = false;
        }

        base.OnDisappearing();
    }

    /// <summary>Applies the new theme's artwork.</summary>
    private void OnRequestedThemeChanged(object? sender, AppThemeChangedEventArgs e)
    {
        ApplyTheme(e.RequestedTheme);
    }

    /// <summary>Applies the page's light or dark resources, resolving the system default when the app has not chosen
    /// one.</summary>
    private void ApplyTheme(AppTheme? requestedTheme = null)
    {
        var theme = requestedTheme ?? Application.Current?.RequestedTheme ?? AppTheme.Unspecified;
        if (theme == AppTheme.Unspecified)
            theme = AppInfo.RequestedTheme;

        var isDark = theme == AppTheme.Dark;

        // The same canvas as the native launch screen (LaunchCanvas) and Today, so no hand-over changes colour.
        var background = AppThemeResources.GetAdaptiveTokens(
            isDark ? AdaptiveAppearance.Dusk : AdaptiveAppearance.Day).Canvas;
        BackgroundColor = background;
        StartupCanvas.BackgroundColor = background;
        StartupLogo.Source = StartupStateLogo.Source = ImageSource.FromFile(isDark
            ? "brand_wordmark_dusk.png"
            : "brand_wordmark_day.png");
    }
}
