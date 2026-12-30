using Amazon.Runtime;
using Amazon.SimpleEmailV2;
using Amazon.SimpleEmailV2.Model;
using Microsoft.Extensions.Logging;
using MuscleCuties.UseCases.Features.Account.EmailChallenge;

namespace MuscleCuties.Infrastructure.PostgreSql.Account.EmailChallenge;

/// <summary>
/// Narrow seam over the SES v2 client so the request composition can be verified without network calls
/// and without faking the entire AWS SDK surface.
/// </summary>
public interface ISesEmailTransport
{
    Task SendAsync(SendEmailRequest request, CancellationToken cancellationToken);
}

/// <summary>The SES transport for verification codes: sends one message and reports the provider's receipt.</summary>
public sealed class AmazonSesEmailTransport(IAmazonSimpleEmailServiceV2 client) : ISesEmailTransport
{
    /// <summary>Sends a prepared email through SES.</summary>
    public Task SendAsync(SendEmailRequest request, CancellationToken cancellationToken) =>
        client.SendEmailAsync(request, cancellationToken);
}

/// <summary>
/// Delivers verification codes through AWS SES v2 using the Lambda execution role's credentials.
/// No long-lived provider API key is stored or read: authorization is the IAM permission granted to
/// the function role, and the sender identity is the SES-verified domain.
/// </summary>
public sealed class SesEmailChallengeDelivery(
    ISesEmailTransport transport,
    string? fromAddress,
    string? configurationSetName = null,
    ILogger<SesEmailChallengeDelivery>? logger = null) : IEmailChallengeDelivery
{
    private const int RegistrationPurpose = 1;
    private const int PasswordRecoveryPurpose = 2;
    private const int RequiredCodeLength = 6;
    private const string Utf8 = "UTF-8";

    /// <summary>Sends a challenge code to the address.</summary>
    public async Task<bool> SendAsync(
        string normalizedEmail,
        string code,
        int purpose,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(fromAddress) ||
            !IsPlausibleEmail(normalizedEmail) ||
            string.IsNullOrWhiteSpace(code) ||
            code.Length != RequiredCodeLength ||
            !code.All(char.IsAsciiDigit))
        {
            return false;
        }

        string subject;
        string textBody;
        string htmlBody;

        switch (purpose)
        {
            case RegistrationPurpose:
                subject = "MuscleCuties — Verify your email";
                textBody = BuildRegistrationText(code);
                htmlBody = BuildHtml(code, "Confirm", "your email",
                    "Enter this code in the MuscleCuties app to finish signing up.",
                    "If you didn’t sign up for MuscleCuties, you can ignore this email.");
                break;

            case PasswordRecoveryPurpose:
                subject = "MuscleCuties — Password Reset";
                textBody = BuildPasswordResetText(code);
                htmlBody = BuildHtml(code, "Reset", "your password",
                    "Enter this code in the MuscleCuties app to reset your password.",
                    "If you did not request a password reset, please secure your account immediately.");
                break;

            default:
                return false;
        }

        var request = new SendEmailRequest
        {
            FromEmailAddress = fromAddress,
            Destination = new Destination { ToAddresses = [normalizedEmail] },
            Content = new EmailContent
            {
                Simple = new Message
                {
                    Subject = new Content { Data = subject, Charset = Utf8 },
                    Body = new Body
                    {
                        Html = new Content { Data = htmlBody, Charset = Utf8 },
                        Text = new Content { Data = textBody, Charset = Utf8 }
                    }
                }
            }
        };

        if (!string.IsNullOrWhiteSpace(configurationSetName))
            request.ConfigurationSetName = configurationSetName;

        try
        {
            await transport.SendAsync(request, cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (Exception exception) when (
            exception is AmazonServiceException or AmazonClientException or HttpRequestException ||
            (exception is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            // Service rejections (e.g. sandbox refusing an unverified recipient), SDK client failures
            // (missing/unreachable credentials, endpoint resolution), network errors and timeouts must
            // degrade to "delivery unavailable", not a 500.
            LogFailure(exception);
            return false;
        }
    }

    /// <summary>
    /// Records why a code could not be delivered. Deliberately logs only the failure shape: the
    /// recipient address, the code and the message body stay out of logs.
    /// </summary>
    private void LogFailure(Exception exception)
    {
        logger?.LogWarning(
            "SES verification email was not sent ({ExceptionType}, error code {ErrorCode}).",
            exception.GetType().Name,
            exception is AmazonServiceException serviceException ? serviceException.ErrorCode : "none");
    }

    /// <summary>A cheap shape check before a send, so a malformed address is not handed to the provider.</summary>
    private static bool IsPlausibleEmail(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 254)
            return false;
        var at = value.IndexOf('@');
        return at > 0 && at < value.Length - 1 && value.IndexOf('@', at + 1) < 0 &&
               !value.Any(char.IsWhiteSpace);
    }

    /// <summary>Plain-text body of the registration email.</summary>
    private static string BuildRegistrationText(string code) =>
        $"""
        Welcome to MuscleCuties!

        Your 6-digit verification code is: {code}

        This code expires in 10 minutes. Enter it in the app to complete your registration.
        If you did not create a MuscleCuties account, you can safely ignore this email.
        """;

    /// <summary>Plain-text body of the password reset email.</summary>
    private static string BuildPasswordResetText(string code) =>
        $"""
        MuscleCuties Password Reset

        Your 6-digit recovery code is: {code}

        This code expires in 10 minutes. Enter it in the app to reset your password.
        If you did not request a password reset, please secure your account immediately.
        """;

    private static string BuildHtml(string code, string verb, string target, string instruction, string notice) =>
        $$"""
        <!doctype html>
        <html lang="en">
        <head>
          <meta charset="utf-8">
          <meta name="viewport" content="width=device-width, initial-scale=1">
          <meta name="color-scheme" content="light dark">
          <title>{{verb}} {{target}}</title>
          <style>
            @font-face { font-family: Literata; font-weight: 600; src: url(https://musclecuties.app/assets/Literata-SemiBold.woff2) format('woff2'); }
            @font-face { font-family: Nunito; src: url(https://musclecuties.app/assets/Nunito-Regular.woff2) format('woff2'); }
            @media (prefers-color-scheme: dark) {
              .page { background-color: #241e28 !important; }
              .card { background-color: #362a3b !important; }
              .brand { filter: brightness(0) invert(1); }
              .code { color: #ffb3c9 !important; }
              .note { color: #d4b6c1 !important; border-color: #574455 !important; }
            }
          </style>
        </head>
        <body class="page" style="margin:0;background-color:#eee8e5">
          <table role="presentation" width="100%" cellpadding="0" cellspacing="0" class="page" style="background-color:#eee8e5">
            <tr><td align="center" style="padding:20px 8px">
              <table role="presentation" width="100%" cellpadding="0" cellspacing="0" class="card"
                     style="max-width:480px;background-color:#fffaf6;border-radius:20px;text-align:left;font-family:Nunito,Arial,sans-serif">
                <tr><td style="padding:21px 7%">
                  <img class="brand" src="https://musclecuties.app/assets/email-wordmark.png" alt="MuscleCuties"
                       width="174" height="26" style="display:block;color:#422437;font:bold 22px Arial,sans-serif">
                </td></tr>
                <tr><td bgcolor="#8e2a4f" style="padding:26px 7%;color:#fff4ee">
                  <h1 style="margin:0;font:600 42px/1.06 Literata,Georgia,serif;letter-spacing:-1.5px">{{verb}}<br><span style="color:#ffb3c9">{{target}}</span></h1>
                  <p style="margin:18px 0 0;font-size:17px;line-height:1.4">{{instruction}}</p>
                </td></tr>
                <tr><td style="padding:26px 7% 20px">
                  <div class="code" style="color:#982f55;font:600 42px/1.1 Literata,Georgia,serif;letter-spacing:5px;white-space:nowrap">{{code}}</div>
                  <p class="note" style="margin:12px 0 0;color:#785864;font-size:14px;line-height:1.4">Expires in 10 minutes</p>
                  <p class="note" style="margin:26px 0 0;padding-top:16px;border-top:1px solid #eddbd9;color:#785864;font-size:14px;line-height:1.4">{{notice}}</p>
                </td></tr>
              </table>
            </td></tr>
          </table>
        </body>
        </html>
        """;
}
