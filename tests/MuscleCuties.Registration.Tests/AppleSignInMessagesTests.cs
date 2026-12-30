using MuscleCuties.Infrastructure.Account.SignIn;
using Xunit;

namespace MuscleCuties.Registration.Tests;

public sealed class AppleSignInMessagesTests
{
    // Every code the server can return for a refused Apple credential.
    private static readonly string[] RejectionCodes =
    [
        "appleTokenExpired",
        "appleWrongAudience",
        "appleInvalidSignature",
        "appleUnknownKey",
        "appleWrongIssuer",
        "appleInvalidNonce",
        "appleNonceExpired",
        "appleMissingEmail",
        "appleEmailAlreadyLinked",
        "appleNotConfigured",
        "appleInvalidToken"
    ];

    [Fact]
    public void EveryRejectionCodeHasItsOwnMessage()
    {
        var messages = RejectionCodes.Select(AppleSignInMessages.ForRejection).ToArray();

        Assert.All(messages, message => Assert.False(string.IsNullOrWhiteSpace(message)));
        Assert.Equal(
            RejectionCodes.Length,
            messages.Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public void AnUnknownCodeFallsBackToTheGenericVerificationMessage()
    {
        var message = AppleSignInMessages.ForRejection("appleSomethingNew");

        Assert.Equal("Apple sign in could not be verified. Try again.", message);
    }
}
