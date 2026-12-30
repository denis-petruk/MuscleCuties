using MuscleCuties.UseCases.Features.Account.Authentication;

namespace MuscleCuties.Server.Tests;

/// <summary>Answers the token check without a database; every other session operation is out of scope.</summary>
internal sealed class UnrevokedAuthentication : IAccountAuthenticationUseCase
{
    public Task<bool> IsAccessTokenRevokedAsync(string tokenId, string sessionId, CancellationToken cancellationToken) =>
        Task.FromResult(false);

    public Task<(string ChallengeId, string Nonce)> CreateAppleNonceAsync(CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<SessionOperationResult> LoginWithAppleAsync(
        AppleLoginRequest request,
        CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<SessionOperationResult> LoginWithPasswordAsync(
        PasswordLoginRequest request,
        string? trustedSourceAddress,
        CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<SessionOperationResult> RefreshAsync(
        RefreshSessionRequest request,
        CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<bool> RevokeAsync(RevokeSessionRequest request, CancellationToken cancellationToken) =>
        throw new NotSupportedException();
}
