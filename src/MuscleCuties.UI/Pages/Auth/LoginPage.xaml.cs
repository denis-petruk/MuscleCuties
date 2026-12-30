using System.ComponentModel;
using MuscleCuties.UI.Services.Navigation;
using MuscleCuties.UI.ViewModels.Auth;

namespace MuscleCuties.UI.Pages.Auth;

/// <summary>
///     Sign-in page: email and password, Apple sign-in, and the links to registration and password recovery.
/// </summary>
public partial class LoginPage : ContentPage
{
    internal const string ExistingEmailContextKey = "login_existing_email";
    internal const string PasswordUpdatedEmailContextKey = "login_password_updated_email";
    internal const string SessionEndedContextKey = "login_session_ended";
    internal const string AccountDeletedContextKey = "login_account_deleted";
    private readonly INavigationContextService _navigationContext;

    private readonly LoginViewModel _viewModel;
    private bool _hasPlayedEntry;
    private bool _isSubscribed;

    /// <summary>Initializes the page with its view model and navigation context.</summary>
    public LoginPage(LoginViewModel vm, INavigationContextService navigationContext)
    {
        var started = Stopwatch.GetTimestamp();
        this.InitializeWithTiming(InitializeComponent);
        _viewModel = vm;
        WelcomeBackLink.Command = new Command(async () => await GoToWelcomeAsync());
        _navigationContext = navigationContext;
        this.BindWithTiming(vm, started);
    }

    /// <summary>Starts the view model's work when the page appears.</summary>
    protected override void OnAppearing()
    {
        base.OnAppearing();
        if (!_isSubscribed)
        {
            _viewModel.PropertyChanged += OnViewModelPropertyChanged;
            _isSubscribed = true;
        }
        if (!_hasPlayedEntry)
        {
            _hasPlayedEntry = true;
            _ = PageEntryMotion.PlayAsync(PageRoot);
        }

        if (_navigationContext.TryTake<bool>(AccountDeletedContextKey, out var manualAppleRevocationRequired))
        {
            ResetPasswordMask();
            _viewModel.PrepareForAccountDeleted(manualAppleRevocationRequired);
            return;
        }

        if (_navigationContext.TryTake<string>(SessionEndedContextKey, out var endedIdentifier))
        {
            ResetPasswordMask();
            _viewModel.PrepareForSessionEnded(endedIdentifier);
            return;
        }

        // Consumes one-time email handoffs from PasswordRecoveryPage or RegisterPage,
        // then delays focus by 75ms so the Shell transition completes before invoking the soft keyboard.
        if (_navigationContext.TryTake<string>(PasswordUpdatedEmailContextKey, out var recoveredEmail) &&
            !string.IsNullOrWhiteSpace(recoveredEmail))
        {
            ResetPasswordMask();
            _viewModel.PrepareForPasswordUpdated(recoveredEmail);
            Dispatcher.DispatchDelayed(TimeSpan.FromMilliseconds(75), () => LoginPassword.Focus());
            return;
        }

        if (_navigationContext.TryTake<string>(ExistingEmailContextKey, out var email) &&
            !string.IsNullOrWhiteSpace(email))
        {
            ResetPasswordMask();
            _viewModel.PrepareForExistingAccount(email);
            Dispatcher.DispatchDelayed(TimeSpan.FromMilliseconds(75), () => LoginPassword.Focus());
        }
    }

    /// <summary>Pauses the view model when the page goes away.</summary>
    protected override void OnDisappearing()
    {
        ResetPasswordMask();
        if (_isSubscribed)
        {
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
            _isSubscribed = false;
        }
        base.OnDisappearing();
    }

    /// <summary>Keeps the invalid field focused after local validation, so the keyboard lands on the answer to
    /// fix instead of leaving focus behind on the action button.</summary>
    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(LoginViewModel.ErrorMessage))
            return;

        var error = _viewModel.ErrorMessage;
        var target = error switch
        {
            "Ui_Auth_Error_IdentifierRequired" or "Ui_Auth_Error_IdentifierAndPasswordRequired" => LoginEmail,
            "Ui_Auth_Error_PasswordRequired" => LoginPassword,
            _ => null
        };
        if (target is null || target.IsFocused)
            return;

        Dispatcher.DispatchDelayed(TimeSpan.FromMilliseconds(75), () =>
        {
            if (Handler is null || _viewModel.ErrorMessage != error)
                return;
            target.Focus();
            _ = ScrollToFieldAsync(target);
        });
    }

    /// <summary>Brings the focused field into view above the keyboard.</summary>
    private async Task ScrollToFieldAsync(Element target)
    {
        try
        {
            await LoginScroll.ScrollToAsync(target, ScrollToPosition.Center, true);
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"[LoginPage] Scroll to field failed ({ex.GetType().Name}).");
        }
    }

    /// <summary>Moves to the password field once the address is entered, so the keyboard does not have to be</summary>
    /// dismissed between fields.</summary>
    private void OnLoginEmailCompleted(object? sender, EventArgs e)
    {
        LoginPassword.Focus();
    }

    /// <summary>Returns from sign-in to the welcome screen.</summary>
    private async Task GoToWelcomeAsync()
    {
        if (_viewModel.IsBusy)
            return;

        try
        {
            if (Shell.Current is not null)
                await Shell.Current.GoToAsync("//AppStartupPage");
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"[LoginPage] Back navigation failed ({ex.GetType().Name}).");
        }
    }

    /// <summary>Returns the field to its masked state and its label to "show", so a returning visitor never finds a</summary>
    /// password on screen.</summary>
    private void ResetPasswordMask()
    {
        LoginPassword.IsPassword = true;
    }
}
