namespace MuscleCuties.Infrastructure.Account.SignIn;

/// <summary>
/// Names each refused Apple credential in words a person can act on. The server sends a stable code, so
/// an expired token, a wrong audience and a conflicting email never share one generic line.
/// </summary>
public static class AppleSignInMessages
{
    /// <summary>The message for one refusal code, with a safe answer for a code this build does not know.</summary>
    public static string ForRejection(string? code) => code switch
    {
        "appleTokenExpired" => "This Apple sign in has expired. Tap Sign in with Apple again.",
        "appleWrongAudience" => "This Apple sign in was issued for a different app. Update the app and try again.",
        "appleInvalidSignature" => "This Apple sign in could not be verified. Try again.",
        "appleUnknownKey" => "This Apple sign in could not be verified with Apple's current keys. Try again.",
        "appleWrongIssuer" => "This Apple sign in did not come from Apple. Try again.",
        "appleInvalidNonce" => "This Apple sign in is no longer valid. Tap Sign in with Apple again.",
        "appleNonceExpired" => "Apple sign in took too long. Tap Sign in with Apple again.",
        "appleMissingEmail" => "Apple did not share an email address. Choose Share My Email, then try again.",
        "appleEmailAlreadyLinked" =>
            "This email is already used by another account. Sign in with email, or use a different Apple Account.",
        "appleNotConfigured" => "Apple sign in is not available right now. Try again later.",
        _ => "Apple sign in could not be verified. Try again."
    };
}
