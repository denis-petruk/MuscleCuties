using MuscleCuties.UI.ViewModels.Auth;
using MuscleCuties.UseCases.Features.Account.Otp.Contracts;
using Xunit;

namespace MuscleCuties.Mobile.Contracts.Tests;

public sealed class OtpVerificationViewModelTests
{
    [Fact]
    public async Task EditingCodeDoesNotClearExpiredSessionMessage()
    {
        var otp = new ExpiredOtpUseCase();
        using var viewModel = new OtpVerificationViewModel(otp, () => Task.CompletedTask,
            () => Task.CompletedTask);

        viewModel.OtpCode = "123456";
        await viewModel.VerifyCommand.ExecuteAsync(null);

        Assert.True(viewModel.IsSessionExpired);
        Assert.Equal("Ui_Auth_Error_SessionExpired", viewModel.ErrorMessage);
        Assert.False(viewModel.CanVerify);
        Assert.False(viewModel.CanResendNow);

        viewModel.OtpCode = "654321";

        Assert.Equal("Ui_Auth_Error_SessionExpired", viewModel.ErrorMessage);
    }

    [Fact]
    public void MaskedDestinationHidesTheLocalPartAndKeepsTheDomain()
    {
        var otp = new ExpiredOtpUseCase();
        using var viewModel = new OtpVerificationViewModel(otp, () => Task.CompletedTask,
            () => Task.CompletedTask);

        Assert.Equal("t***@example.com", viewModel.MaskedDestination);
        Assert.DoesNotContain("test@", viewModel.MaskedDestination, StringComparison.Ordinal);
    }

    [Fact]
    public void DigitsProjectIntoTheSixVisualSlots()
    {
        var otp = new ExpiredOtpUseCase();
        using var viewModel = new OtpVerificationViewModel(otp, () => Task.CompletedTask,
            () => Task.CompletedTask);

        viewModel.OtpCode = "12 34-56";

        Assert.Equal("1", viewModel.OtpDigit1);
        Assert.Equal("2", viewModel.OtpDigit2);
        Assert.Equal("3", viewModel.OtpDigit3);
        Assert.Equal("4", viewModel.OtpDigit4);
        Assert.Equal("5", viewModel.OtpDigit5);
        Assert.Equal("6", viewModel.OtpDigit6);

        viewModel.OtpCode = "12";

        Assert.Equal("1", viewModel.OtpDigit1);
        Assert.Equal("2", viewModel.OtpDigit2);
        Assert.Equal(string.Empty, viewModel.OtpDigit3);
        Assert.Equal(string.Empty, viewModel.OtpDigit6);
    }

    [Fact]
    public async Task DoubleVerifySubmitsAndNavigatesOnce()
    {
        var otp = new PendingVerifyOtpUseCase();
        var navigations = 0;
        using var viewModel = new OtpVerificationViewModel(otp, () =>
        {
            navigations++;
            return Task.CompletedTask;
        }, () => Task.CompletedTask);
        viewModel.OtpCode = "123456";

        var first = viewModel.VerifyCommand.ExecuteAsync(null);
        Assert.True(otp.Started.Task.IsCompleted);
        var second = viewModel.VerifyCommand.ExecuteAsync(null);
        otp.Complete(new VerifyRegistrationOtpResult(true, false));
        await first;
        await second;

        Assert.Equal(1, otp.VerifyCalls);
        Assert.Equal(1, otp.ConfirmCalls);
        Assert.Equal(1, navigations);
    }

    [Fact]
    public async Task CompleteCodeIsSubmittedOnceByItselfAndTheButtonRetries()
    {
        var otp = new PendingVerifyOtpUseCase();
        using var viewModel = new OtpVerificationViewModel(otp, () => Task.CompletedTask,
            () => Task.CompletedTask);

        viewModel.OtpCode = "12345";
        await viewModel.SubmitCompleteCodeAsync();
        Assert.Equal(0, otp.VerifyCalls);

        viewModel.OtpCode = "123456";
        var first = viewModel.SubmitCompleteCodeAsync();
        await viewModel.SubmitCompleteCodeAsync();
        Assert.True(viewModel.IsVerifying);
        otp.Complete(new VerifyRegistrationOtpResult(false, false));
        await first;
        await viewModel.SubmitCompleteCodeAsync();

        Assert.Equal(1, otp.VerifyCalls);
        Assert.Equal("Ui_Auth_Error_IncorrectVerificationCode", viewModel.ErrorMessage);
        Assert.True(viewModel.VerifyCommand.CanExecute(null));

        await viewModel.VerifyCommand.ExecuteAsync(null);
        Assert.Equal(2, otp.VerifyCalls);

        viewModel.OtpCode = "654321";
        await viewModel.SubmitCompleteCodeAsync();
        Assert.Equal(3, otp.VerifyCalls);
    }

    private sealed class ExpiredOtpUseCase : IRegistrationOtpUseCase
    {
        private static readonly Guid SessionId = Guid.NewGuid();

        public RegistrationOtpSession OpenSession() => new(SessionId, "test@example.com", true);

        public Task<VerifyRegistrationOtpResult> VerifyAsync(
            VerifyRegistrationOtpRequest request, CancellationToken cancellationToken = default) =>
            Task.FromResult(new VerifyRegistrationOtpResult(false, true));

        public bool ConfirmSession(Guid sessionId) => false;

        public Task<ResendRegistrationOtpResult> ResendAsync(
            ResendRegistrationOtpRequest request, CancellationToken cancellationToken = default) =>
            Task.FromResult(new ResendRegistrationOtpResult(false, true));

                public void CancelSession(Guid sessionId) { }
        public void HandOffSession(Guid sessionId) { }
    }

    private sealed class PendingVerifyOtpUseCase : IRegistrationOtpUseCase
    {
        private static readonly Guid SessionId = Guid.NewGuid();
        private readonly TaskCompletionSource<VerifyRegistrationOtpResult> _verification =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int VerifyCalls { get; private set; }
        public int ConfirmCalls { get; private set; }

        public void Complete(VerifyRegistrationOtpResult result) => _verification.SetResult(result);

        public RegistrationOtpSession OpenSession() => new(SessionId, "test@example.com", true);

        public Task<VerifyRegistrationOtpResult> VerifyAsync(
            VerifyRegistrationOtpRequest request, CancellationToken cancellationToken = default)
        {
            VerifyCalls++;
            Started.TrySetResult();
            return _verification.Task;
        }

        public bool ConfirmSession(Guid sessionId)
        {
            ConfirmCalls++;
            return true;
        }

        public Task<ResendRegistrationOtpResult> ResendAsync(
            ResendRegistrationOtpRequest request, CancellationToken cancellationToken = default) =>
            Task.FromResult(new ResendRegistrationOtpResult(false, false));

        public void CancelSession(Guid sessionId) { }
        public void HandOffSession(Guid sessionId) { }
    }
}
