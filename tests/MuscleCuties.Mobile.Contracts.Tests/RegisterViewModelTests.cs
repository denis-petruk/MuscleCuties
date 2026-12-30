using MuscleCuties.Contracts.Account;
using MuscleCuties.UI.Services.Auth;
using MuscleCuties.UI.ViewModels.Auth;
using MuscleCuties.UseCases.Features.Account.Registration.Contracts;
using MuscleCuties.UseCases.Features.Account.SignIn.Contracts;
using Xunit;

namespace MuscleCuties.Mobile.Contracts.Tests;

public sealed class RegisterViewModelTests
{
    [Fact]
    public async Task PrivacyPolicyRoundTripKeepsTheDraft()
    {
        var registration = new RecordingRegistrationUseCase();
        var policyOpened = 0;
        var viewModel = Create(registration, () => { policyOpened++; return Task.CompletedTask; });
        FillDraft(viewModel);

        await viewModel.GoToPrivacyPolicyCommand.ExecuteAsync(null);

        Assert.Equal(1, policyOpened);
        Assert.Equal("synthetic@example.test", viewModel.Email);
        Assert.Equal("synthetic_user", viewModel.Username);
        Assert.Equal("Synthetic-Password1!", viewModel.Password);
        Assert.Equal("Synthetic-Password1!", viewModel.ConfirmPassword);
        Assert.Equal(0, registration.Starts);
    }

    [Fact]
    public async Task RegistrationFailureKeepsErrorOnFormWithoutNavigating()
    {
        var registration = new RecordingRegistrationUseCase
        {
            Result = new StartAccountRegistrationResult(
                AccountRegistrationStatus.InvalidPassword,
                "Password confirmation does not match.")
        };
        var profileSetupNavigations = 0;
        var otpNavigations = 0;
        var pendingLoginEmails = new List<string>();
        var viewModel = Create(registration,
            navigateToProfileSetup: () => { profileSetupNavigations++; return Task.CompletedTask; },
            navigateToOtp: () => { otpNavigations++; return Task.CompletedTask; },
            navigateToExistingLogin: email => { pendingLoginEmails.Add(email); return Task.CompletedTask; });
        FillDraft(viewModel);

        await viewModel.RegisterCommand.ExecuteAsync(null);

        Assert.Equal(1, registration.Starts);
        Assert.Equal("Password confirmation does not match.", viewModel.ErrorMessage);
        Assert.Equal(0, profileSetupNavigations);
        Assert.Equal(0, otpNavigations);
        Assert.Empty(pendingLoginEmails);
    }

    [Theory]
    [InlineData(typeof(TaskCanceledException), "Ui_Common_Error_Timeout")]
    [InlineData(typeof(HttpRequestException), "Ui_Common_Error_ConnectionRetry")]
    public async Task UnreachableServerSaysSoAndKeepsTheForm(Type failure, string message)
    {
        var viewModel = Create(new RecordingRegistrationUseCase
        {
            Failure = (Exception)Activator.CreateInstance(failure)!
        });
        FillDraft(viewModel);

        await viewModel.RegisterCommand.ExecuteAsync(null);

        Assert.Equal(message, viewModel.ErrorMessage);
        Assert.False(viewModel.IsBusy);
    }

    [Fact]
    public async Task SuccessfulRegistrationHandsOffOnceAndNavigatesToChallenge()
    {
        var attemptId = Guid.NewGuid();
        var registration = new RecordingRegistrationUseCase
        {
            Result = new StartAccountRegistrationResult(AccountRegistrationStatus.Started, AttemptId: attemptId)
        };
        var otpNavigations = 0;
        var viewModel = Create(registration,
            navigateToOtp: () => { otpNavigations++; return Task.CompletedTask; });
        FillDraft(viewModel);

        await viewModel.RegisterCommand.ExecuteAsync(null);

        Assert.Equal(1, registration.Starts);
        Assert.Equal(1, registration.HandOffs);
        Assert.Equal(attemptId, registration.HandedOffAttemptId);
        Assert.Equal(1, otpNavigations);
        Assert.True(registration.LastRequest?.PrivacyConsent?.Accepted);
    }

    private static void FillDraft(RegisterViewModel viewModel)
    {
        viewModel.Email = "synthetic@example.test";
        viewModel.Username = "synthetic_user";
        viewModel.Password = "Synthetic-Password1!";
        viewModel.ConfirmPassword = "Synthetic-Password1!";
    }

    [Fact]
    public void ExpiredSignUpKeepsTheEmailAndExplainsItself()
    {
        var viewModel = Create(new RecordingRegistrationUseCase());

        viewModel.PrepareForExpiredRegistration("synthetic@example.test");

        Assert.Equal("synthetic@example.test", viewModel.Email);
        Assert.Equal("Auth_Register_SignUpExpired", viewModel.InfoMessage);
        Assert.Equal(string.Empty, viewModel.ErrorMessage);
    }

    [Fact]
    public async Task LogInLinkOpensLogInInsteadOfGoingBack()
    {
        var registration = new RecordingRegistrationUseCase();
        var opened = new List<string>();
        var viewModel = new RegisterViewModel(
            registration,
            new StubSignInUseCase(),
            new StubPlatformSignInAdapter(),
            () => Task.CompletedTask,
            () => { opened.Add("back"); return Task.CompletedTask; },
            navigateToLoginAsync: () => { opened.Add("login"); return Task.CompletedTask; });

        await viewModel.OpenLoginCommand.ExecuteAsync(null);

        Assert.Equal(new[] { "login" }, opened);
    }

    private static RegisterViewModel Create(
        RecordingRegistrationUseCase registration,
        Func<Task>? navigateToPrivacyPolicy = null,
        Func<Task>? navigateToProfileSetup = null,
        Func<Task>? navigateToOtp = null,
        Func<string, Task>? navigateToExistingLogin = null) =>
        new(registration,
            new StubSignInUseCase(),
            new StubPlatformSignInAdapter(),
            navigateToProfileSetup ?? (() => Task.CompletedTask),
            () => Task.CompletedTask,
            navigateToOtpVerificationAsync: navigateToOtp,
            navigateToExistingLoginAsync: navigateToExistingLogin,
            navigateToPrivacyPolicyAsync: navigateToPrivacyPolicy);

    private sealed class RecordingRegistrationUseCase : IAccountRegistrationUseCase
    {
        public int Starts { get; private set; }
        public int HandOffs { get; private set; }
        public Guid? HandedOffAttemptId { get; private set; }
        public StartAccountRegistrationRequest? LastRequest { get; private set; }
        public StartAccountRegistrationResult Result { get; init; } =
            new(AccountRegistrationStatus.ChallengeFailed, "Ui_Auth_Error_CreateAccount");

        public Exception? Failure { get; init; }

        public Task<StartAccountRegistrationResult> StartAsync(
            StartAccountRegistrationRequest request, CancellationToken cancellationToken = default)
        {
            Starts++;
            LastRequest = request;
            return Failure is null ? Task.FromResult(Result) : Task.FromException<StartAccountRegistrationResult>(Failure);
        }

        public void CancelAttempt(Guid attemptId) { }

        public void HandOffAttempt(Guid attemptId)
        {
            HandOffs++;
            HandedOffAttemptId = attemptId;
        }
    }

    private sealed class StubSignInUseCase : IAccountSignInUseCase
    {
        public Task<AccountSignInResult> SignInWithPasswordAsync(
            PasswordSignInRequest request, CancellationToken cancellationToken = default) =>
            Task.FromResult(new AccountSignInResult(true));

        public Task<AccountSignInResult> SignInWithPlatformAsync(
            PlatformSignInRequest request, CancellationToken cancellationToken = default) =>
            Task.FromResult(new AccountSignInResult(true));
    }

    private sealed class StubPlatformSignInAdapter : IPlatformAccountSignInAdapter
    {
        public bool IsAvailable => true;
        public string ProviderName => "Apple";
        public string LoginButtonText => "Sign in with Apple";
        public string RegisterButtonText => "Sign up with Apple";
        public Task<PlatformSignInRequest?> SignInAsync() => Task.FromResult<PlatformSignInRequest?>(null);
    }
}
