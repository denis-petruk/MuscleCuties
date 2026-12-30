namespace MuscleCuties.UseCases.Features.Account.Deletion.Contracts;

/// <summary>The stable codes a refused deletion returns, so the client can act without parsing text.</summary>
public static class AccountDeletionFailureCode
{
    public const string AppleAuthorizationRequired = "appleAuthorizationRequired";
    public const string AppleAuthorizationInvalid = "appleAuthorizationInvalid";
    public const string AppleRevocationFailed = "appleRevocationFailed";
    public const string AccountIdentityChanged = "accountIdentityChanged";
}

/// <summary>Apple access status, separate from successful deletion of the application's account.</summary>
public static class AppleAccountRevocationStatus
{
    public const string NotApplicable = "notApplicable";
    public const string Revoked = "revoked";
    public const string ManualActionRequired = "manualActionRequired";
}

/// <summary>A deletion request carrying the confirmation the server demands.</summary>
public sealed record AccountDeletionRequest(
    string? AuthorizationCode = null,
    string? IdentityToken = null,
    string? Nonce = null,
    string? NonceChallengeId = null,
    bool AllowManualAppleRevocation = false,
    Guid? ExpectedAccountId = null);

/// <summary>What a deletion did, including the separate state of Apple access.</summary>
public sealed record AccountDeletionResult(
    bool Succeeded,
    int PurgedRecordCount,
    IReadOnlyList<string> CleanedMediaKeys,
    string Message,
    string? FailureCode = null,
    string? AppleRevocationStatus = null);
