using MuscleCuties.UseCases.Features.Account.Deletion.Contracts;

namespace MuscleCuties.UseCases.Features.Account.Deletion;

/// <summary>The server-side deletion: purge the rows, revoke the Apple tokens, record the outcome.</summary>
public sealed class ServerAccountDeletionUseCase(
    IServerAccountPurgeStore purgeStore,
    TimeProvider timeProvider,
    IAccountDeletionAuditStore? auditStore = null,
    IAppleAccountTokenRevoker? appleTokenRevoker = null)
{
    /// <summary>Deletes the account and everything it owns for the calling user.</summary>
    public async Task<AccountDeletionResult> DeleteAccountAsync(
        Guid userId,
        CancellationToken cancellationToken = default,
        AccountDeletionRequest? request = null)
    {
        if (userId == Guid.Empty)
            throw new ArgumentException("User ID cannot be empty.", nameof(userId));

        request ??= new AccountDeletionRequest();
        var requiresBoundAccount = request.AllowManualAppleRevocation || request.AuthorizationCode is not null ||
                                   request.IdentityToken is not null || request.Nonce is not null ||
                                   request.NonceChallengeId is not null;
        if ((requiresBoundAccount && request.ExpectedAccountId is null) ||
            (request.ExpectedAccountId is { } expectedAccountId && expectedAccountId != userId))
            return new AccountDeletionResult(false, 0, [], "The active account has changed.",
                AccountDeletionFailureCode.AccountIdentityChanged);

        string? appleStatus = null;
        if (appleTokenRevoker is not null)
        {
            var revocation = await appleTokenRevoker
                .RevokeAccountTokenAsync(userId, request, cancellationToken)
                .ConfigureAwait(false);
            if (!revocation.Succeeded &&
                !(revocation.WasAppleAccount && revocation.CanUseManualRevocation && request.AllowManualAppleRevocation))
            {
                return new AccountDeletionResult(
                    Succeeded: false,
                    PurgedRecordCount: 0,
                    CleanedMediaKeys: [],
                    Message: revocation.FailureReason ?? "Apple Sign-In token revocation failed; account was not purged.",
                    FailureCode: revocation.FailureCode);
            }
            appleStatus = !revocation.WasAppleAccount
                ? AppleAccountRevocationStatus.NotApplicable
                : revocation.Succeeded
                    ? AppleAccountRevocationStatus.Revoked
                    : AppleAccountRevocationStatus.ManualActionRequired;
        }

        var result = await purgeStore.PurgeAccountDataAsync(userId, cancellationToken).ConfigureAwait(false);

        if (result.Succeeded && auditStore != null)
        {
            var tombstone = new AccountDeletionAuditEntry(
                TombstoneId: Guid.NewGuid(),
                UserId: userId,
                PurgedAtUtc: timeProvider.GetUtcNow().UtcDateTime,
                Reason: appleStatus == AppleAccountRevocationStatus.ManualActionRequired
                    ? "UserRequested:AppleManualActionRequired"
                    : "UserRequested",
                PurgedRecordCount: result.PurgedRecordCount,
                CleanedMediaKeys: result.CleanedMediaKeys);

            await auditStore.RecordDeletionAuditAsync(tombstone, cancellationToken).ConfigureAwait(false);
        }

        return result.Succeeded ? result with { AppleRevocationStatus = appleStatus } : result;
    }
}
