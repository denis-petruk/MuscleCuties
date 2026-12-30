using MuscleCuties.UI.Pages.Profile;
using MuscleCuties.UI.Services.Navigation;
using MuscleCuties.UI.ViewModels.Auth;

namespace MuscleCuties.UI.Pages.Auth;

/// <summary>
///     Account creation page: email, username, password, and the acceptance notice.
/// </summary>
public partial class RegisterPage : ContentPage
{
    internal const string ExpiredRegistrationContextKey = "register_expired_email";
    private readonly INavigationContextService _navigationContext;
    private readonly RegisterViewModel _viewModel;

    /// <summary>Initializes the page and its view model.</summary>
    public RegisterPage(RegisterViewModel vm, INavigationContextService navigationContext)
    {
        var started = Stopwatch.GetTimestamp();
        this.InitializeWithTiming(InitializeComponent);
        this.BindWithTiming(vm, started);
        _viewModel = vm;
        _navigationContext = navigationContext;
    }

    /// <summary>Watches for an error line while the page is visible.</summary>
    protected override void OnAppearing()
    {
        base.OnAppearing();
        if (_navigationContext.TryTake<string>(ExpiredRegistrationContextKey, out var email) && email is not null)
            _viewModel.PrepareForExpiredRegistration(email);
    }

    /// <summary>Pauses the view model when the page goes away.</summary>
    protected override void OnDisappearing()
    {
        ResetPasswordMasks();
        _viewModel.CancelPendingRequest();
        base.OnDisappearing();
    }

    /// <summary>Moves to the username field.</summary>
    private void OnRegisterEmailCompleted(object? sender, EventArgs e)
    {
        RegisterUsername.Focus();
    }

    /// <summary>Moves to the password field.</summary>
    private void OnUsernameCompleted(object? sender, EventArgs e)
    {
        RegisterPassword.Focus();
    }

    /// <summary>Moves to the confirmation field.</summary>
    private void OnPasswordCompleted(object? sender, EventArgs e)
    {
        RegisterConfirmPassword.Focus();
    }

    /// <summary>Opens the terms of use.</summary>
    private async void OnTermsTapped(object? sender, EventArgs e)
    {
        try
        {
            await ProfilePrivacyPage.OpenTermsOfUseAsync();
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"[RegisterPage] Terms open failed ({ex.GetType().Name}).");
        }
    }

    /// <summary>Masks both password fields when the page is left.</summary>
    private void ResetPasswordMasks()
    {
        RegisterPassword.IsPassword = true;
        RegisterConfirmPassword.IsPassword = true;
    }
}
