using MuscleCuties.UseCases.Features.Account.Deletion.Contracts;

namespace MuscleCuties.UseCases.Features.Account.Deletion;

/// <summary>Whether Apple confirmed revocation, and whether the absence of usable tokens permits manual revocation.</summary>
public sealed record AppleTokenRevocationResult(
    bool Succeeded,
    bool WasAppleAccount,
    string? FailureReason = null,
    string? FailureCode = null,
    bool CanUseManualRevocation = false);

/// <summary>Revokes the Apple tokens of a deleted account.</summary>
public interface IAppleAccountTokenRevoker
{
    Task<string?> ExchangeAuthorizationCodeForRefreshTokenAsync(
        string? authorizationCode,
        string expectedAppleUserId,
        string nonce,
        CancellationToken cancellationToken = default);

    Task<AppleTokenRevocationResult> RevokeAccountTokenAsync(
        Guid userId,
        AccountDeletionRequest request,
        CancellationToken cancellationToken = default);
}
