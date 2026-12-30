using MuscleCuties.UI.Services.Auth;
using MuscleCuties.UseCases.Features.Account.Otp.Contracts;

namespace MuscleCuties.UI.ViewModels.Auth;

/// <summary>
///     One-time-code step: input rules, resend timing, and the verification result.
/// </summary>
public partial class OtpVerificationViewModel : ObservableObject, IDisposable
{
    private const string SendingCodeKey = "Auth_Otp_SendingCode";
    private const int OtpLength = 6;
    private const string ResendCodeKey = "Auth_Otp_ResendCode";

    /// <summary>The status line shown while a code is being sent.</summary>
    private static string SendingCodeStatus => UiTextCatalog.Get(SendingCodeKey);
    private readonly ResendCountdownCoordinator _countdownCoordinator;
    private readonly Func<Task> _navigateBackAsync;
    private readonly Func<Task> _navigateToProfileSetupAsync;
    private readonly IRegistrationOtpUseCase _otp;
    private readonly RegistrationOtpSession _session;
    private readonly TimeProvider _timeProvider;
    [ObservableProperty] private bool _canResend;
    private bool _completed;
    private string _autoSubmittedCode = string.Empty;
    [ObservableProperty] private int _countdownSeconds = 60;
    private bool _disposed;
    [ObservableProperty] private string _errorMessage = string.Empty;
    [ObservableProperty] private string _infoMessage = string.Empty;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private bool _isSessionExpired;
    [ObservableProperty] private bool _isVerifying;

    [ObservableProperty] private string _otpCode = string.Empty;
    private CancellationTokenSource? _requestCts;
    [ObservableProperty] private string _resendButtonText = UiTextCatalog.Get(ResendCodeKey);

    /// <summary>Takes the OTP use case and the navigation callbacks.</summary>
    public OtpVerificationViewModel(
        IRegistrationOtpUseCase otp,
        Func<Task> navigateToProfileSetupAsync,
        Func<Task> navigateBackAsync,
        TimeProvider? timeProvider = null)
    {
        _otp = otp ?? throw new ArgumentNullException(nameof(otp));
        _session = otp.OpenSession();
        _navigateToProfileSetupAsync = navigateToProfileSetupAsync;
        _navigateBackAsync = navigateBackAsync;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _countdownCoordinator = new ResendCountdownCoordinator((sec, canResend, text) =>
        {
            CountdownSeconds = sec;
            CanResend = canResend;
            ResendButtonText = text;
        }, UiTextCatalog.Get(ResendCodeKey), seconds => UiTextCatalog.Format("Auth_Otp_ResendInFormat", seconds),
            _timeProvider);

        VerifyCommand = new AsyncRelayCommand(VerifyAsync, () => CanVerify);
        ResendCodeCommand = new AsyncRelayCommand(ResendCodeAsync, () => CanResendNow);
        GoBackCommand = new AsyncRelayCommand(GoBackAsync, () => !IsBusy);
        _countdownCoordinator.StartCountdown(60);
    }

    /// <summary>The email the code was sent to.</summary>
    public string Email => _session.Email;
    /// <summary>The destination shown on the page: the local part is masked and the domain stays readable.</summary>
    public string MaskedDestination => MaskEmail(Email);
    /// <summary>The first visual code slot.</summary>
    public string OtpDigit1 => OtpDigitAt(0);
    /// <summary>The second visual code slot.</summary>
    public string OtpDigit2 => OtpDigitAt(1);
    /// <summary>The third visual code slot.</summary>
    public string OtpDigit3 => OtpDigitAt(2);
    /// <summary>The fourth visual code slot.</summary>
    public string OtpDigit4 => OtpDigitAt(3);
    /// <summary>The fifth visual code slot.</summary>
    public string OtpDigit5 => OtpDigitAt(4);
    /// <summary>The sixth visual code slot.</summary>
    public string OtpDigit6 => OtpDigitAt(5);
    /// <summary>True when the code can be submitted.</summary>
    public bool CanVerify => !IsBusy && !IsSessionExpired;
    /// <summary>True when a new code can be requested now.</summary>
    public bool CanResendNow => CanResend && !IsBusy && !IsSessionExpired;
    /// <summary>True when the resend countdown is shown.</summary>
    public bool ShowCountdownText => !CanResend && !IsSessionExpired;
    /// <summary>Verifies the entered code.</summary>
    public AsyncRelayCommand VerifyCommand { get; }
    /// <summary>Requests a new code.</summary>
    public AsyncRelayCommand ResendCodeCommand { get; }
    /// <summary>Returns to the previous page.</summary>
    public AsyncRelayCommand GoBackCommand { get; }

    /// <summary>Stops the resend countdown.</summary>
    public void Dispose()
    {
        _disposed = true;
        _countdownCoordinator.Dispose();
        CancelPendingRequest();
        _otp.HandOffSession(_session.SessionId);
        GC.SuppressFinalize(this);
    }

    /// <summary>Refreshes the verify state when the code changes.</summary>
    partial void OnOtpCodeChanged(string value)
    {
        if (!IsSessionExpired)
            ErrorMessage = string.Empty;
        if (OtpCodeRules.RewriteToDigits(value) is { } digits)
            OtpCode = digits;
        NotifyOtpDigitsChanged();
    }

    private string OtpDigitAt(int index) => index < OtpCode.Length ? OtpCode[index].ToString() : string.Empty;

    private void NotifyOtpDigitsChanged()
    {
        OnPropertyChanged(nameof(OtpDigit1));
        OnPropertyChanged(nameof(OtpDigit2));
        OnPropertyChanged(nameof(OtpDigit3));
        OnPropertyChanged(nameof(OtpDigit4));
        OnPropertyChanged(nameof(OtpDigit5));
        OnPropertyChanged(nameof(OtpDigit6));
    }

    private static string MaskEmail(string? email)
    {
        if (string.IsNullOrWhiteSpace(email))
            return string.Empty;

        var value = email.Trim();
        var at = value.LastIndexOf('@');
        if (at <= 0 || at == value.Length - 1)
            return value.Length <= 1 ? "*" : $"{value[0]}***";

        var local = value[..at];
        var domain = value[(at + 1)..];
        return $"{(local.Length <= 1 ? "*" : local[..1] + "***")}@{domain}";
    }

    /// <summary>Refreshes the resend state when the countdown ends.</summary>
    partial void OnCanResendChanged(bool value)
    {
        OnPropertyChanged(nameof(CanResendNow));
        OnPropertyChanged(nameof(ShowCountdownText));
        ResendCodeCommand.NotifyCanExecuteChanged();
    }

    /// <summary>Refreshes the page state when the session expires.</summary>
    partial void OnIsSessionExpiredChanged(bool value)
    {
        OnPropertyChanged(nameof(CanVerify));
        OnPropertyChanged(nameof(CanResendNow));
        OnPropertyChanged(nameof(ShowCountdownText));
        VerifyCommand.NotifyCanExecuteChanged();
        ResendCodeCommand.NotifyCanExecuteChanged();
    }

    /// <summary>Refreshes the command states when busy changes.</summary>
    partial void OnIsBusyChanged(bool value)
    {
        OnPropertyChanged(nameof(CanVerify));
        OnPropertyChanged(nameof(CanResendNow));
        VerifyCommand.NotifyCanExecuteChanged();
        ResendCodeCommand.NotifyCanExecuteChanged();
        GoBackCommand.NotifyCanExecuteChanged();
    }

    /// <summary>Submits a complete code without a tap, once per entered code: a refused or failed code is not sent again
    /// by itself, the button is there for that.</summary>
    public Task SubmitCompleteCodeAsync()
    {
        if (OtpCode.Length != OtpLength || OtpCode == _autoSubmittedCode || !VerifyCommand.CanExecute(null))
            return Task.CompletedTask;

        _autoSubmittedCode = OtpCode;
        return VerifyCommand.ExecuteAsync(null);
    }

    /// <summary>Checks the entered code once, and stops entirely once the page is closed or the code has already been
    /// accepted, so a late tap cannot verify twice.</summary>
    private async Task VerifyAsync()
    {
        if (IsBusy || _disposed || _completed)
            return;
        if (!_session.IsActive)
        {
            IsSessionExpired = true;
            ErrorMessage = "Ui_Auth_Error_SessionExpired";
            return;
        }

        var cleanCode = OtpCode.Trim().Replace(" ", "", StringComparison.Ordinal);
        if (cleanCode.Length != OtpLength || !cleanCode.All(char.IsDigit))
        {
            ErrorMessage = "Ui_Auth_Error_InvalidVerificationCode";
            return;
        }

        IsBusy = true;
        IsVerifying = true;
        ErrorMessage = string.Empty;
        InfoMessage = string.Empty;
        using var cts = new CancellationTokenSource();
        _requestCts = cts;
        try
        {
            var result = await _otp.VerifyAsync(
                new VerifyRegistrationOtpRequest(_session.SessionId, cleanCode), cts.Token);
            if (_disposed)
                return;
            if (result.Expired)
            {
                IsSessionExpired = true;
                _countdownCoordinator.StopCountdown();
                ErrorMessage = "Ui_Auth_Error_SessionExpired";
                return;
            }

            if (!result.Verified)
            {
                ErrorMessage = "Ui_Auth_Error_IncorrectVerificationCode";
                return;
            }

            if (!_otp.ConfirmSession(_session.SessionId))
            {
                IsSessionExpired = true;
                _countdownCoordinator.StopCountdown();
                ErrorMessage = "Ui_Auth_Error_SessionExpired";
                return;
            }

            _completed = true;
            _countdownCoordinator.StopCountdown();
            _otp.HandOffSession(_session.SessionId);
            await _navigateToProfileSetupAsync();
        }
        catch (OperationCanceledException) when (_disposed)
        {
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"[OtpVerificationViewModel] Verification failed ({ex.GetType().Name}).");
            if (!_disposed)
                ErrorMessage = "Ui_Auth_Error_VerifyCode";
        }
        finally
        {
            if (ReferenceEquals(_requestCts, cts))
                _requestCts = null;
            IsVerifying = false;
            IsBusy = false;
        }
    }

    /// <summary>Sends a new code only when the countdown has expired, and starts the countdown again so the button cannot be
    /// hammered.</summary>
    private async Task ResendCodeAsync()
    {
        if (IsBusy || !CanResend || _disposed || _completed)
            return;
        if (!_session.IsActive)
        {
            IsSessionExpired = true;
            _countdownCoordinator.StopCountdown();
            ErrorMessage = "Ui_Auth_Error_SessionExpired";
            return;
        }

        IsBusy = true;
        CanResend = false;
        ResendButtonText = SendingCodeStatus;
        ErrorMessage = string.Empty;
        InfoMessage = string.Empty;
        using var cts = new CancellationTokenSource();
        _requestCts = cts;
        try
        {
            var result = await _otp.ResendAsync(new ResendRegistrationOtpRequest(_session.SessionId), cts.Token);
            if (_disposed)
                return;
            if (result.Expired)
            {
                IsSessionExpired = true;
                _countdownCoordinator.StopCountdown();
                ErrorMessage = "Ui_Auth_Error_SessionExpired";
                return;
            }

            if (!result.Resent)
            {
                ErrorMessage = "Ui_Auth_Error_ResendCode";
                return;
            }

            OtpCode = string.Empty;
            _autoSubmittedCode = string.Empty;
            InfoMessage = "Ui_Auth_Info_CodeSent";
            _countdownCoordinator.StartCountdown(result.ResendCooldownSeconds > 0 ? result.ResendCooldownSeconds : 60);
        }
        catch (OperationCanceledException) when (_disposed)
        {
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"[OtpVerificationViewModel] Resend failed ({ex.GetType().Name}).");
            if (!_disposed)
                ErrorMessage = "Ui_Auth_Error_ResendCode";
        }
        finally
        {
            if (ReferenceEquals(_requestCts, cts))
                _requestCts = null;
            if (!_disposed && ResendButtonText == SendingCodeStatus)
            {
                ResendButtonText = UiTextCatalog.Get(ResendCodeKey);
                CanResend = true;
            }
            IsBusy = false;
        }
    }

    /// <summary>Abandons verification: marks the page disposed so pending answers are ignored, stops the countdown and
    /// leaves.</summary>
    private async Task GoBackAsync()
    {
        _disposed = true;
        _countdownCoordinator.StopCountdown();
        CancelPendingRequest();
        if (!_completed)
            _otp.CancelSession(_session.SessionId);
        await _navigateBackAsync();
    }

    private void CancelPendingRequest()
    {
        var cts = _requestCts;
        _requestCts = null;
        try
        {
            cts?.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
    }


}
