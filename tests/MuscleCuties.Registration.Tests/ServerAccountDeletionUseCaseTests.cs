using MuscleCuties.UseCases.Features.Account.Deletion;
using MuscleCuties.UseCases.Features.Account.Deletion.Contracts;
using Xunit;

namespace MuscleCuties.Registration.Tests;

public sealed class ServerAccountDeletionUseCaseTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public async Task ManualRevocationRequiresExplicitConsent(bool consent, bool shouldPurge)
    {
        var user = Guid.NewGuid();
        var store = new PurgeStore();
        var audit = new AuditStore();
        var revoker = new Revoker(new(false, true,
            "No usable Apple token", AccountDeletionFailureCode.AppleAuthorizationRequired, CanUseManualRevocation: true));
        var result = await new ServerAccountDeletionUseCase(store, TimeProvider.System, audit, revoker)
            .DeleteAccountAsync(user, default, new AccountDeletionRequest(AllowManualAppleRevocation: consent, ExpectedAccountId: user));

        Assert.Equal(shouldPurge, result.Succeeded);
        Assert.Equal(shouldPurge ? user : null, store.PurgedUser);
        Assert.Equal(shouldPurge ? AppleAccountRevocationStatus.ManualActionRequired : null, result.AppleRevocationStatus);
        Assert.Equal(shouldPurge ? null : AccountDeletionFailureCode.AppleAuthorizationRequired, result.FailureCode);
        Assert.Equal(shouldPurge ? "UserRequested:AppleManualActionRequired" : null, audit.Entry?.Reason);
    }

    [Fact]
    public async Task TransientProviderFailureDoesNotPurgeEvenWithManualConsent()
    {
        var store = new PurgeStore();
        var user = Guid.NewGuid();
        var outcome = await new ServerAccountDeletionUseCase(store, TimeProvider.System, appleTokenRevoker:
                new Revoker(new(false, true, "Provider unavailable", AccountDeletionFailureCode.AppleRevocationFailed)))
            .DeleteAccountAsync(user, default, new AccountDeletionRequest(AllowManualAppleRevocation: true, ExpectedAccountId: user));

        Assert.False(outcome.Succeeded);
        Assert.Equal(AccountDeletionFailureCode.AppleRevocationFailed, outcome.FailureCode);
        Assert.Null(store.PurgedUser);
    }

    [Theory]
    [InlineData(true, AppleAccountRevocationStatus.Revoked)]
    [InlineData(false, AppleAccountRevocationStatus.NotApplicable)]
    public async Task ProviderOutcomeIsReportedAfterActuallyPurging(bool isApple, string status)
    {
        var store = new PurgeStore();
        var user = Guid.NewGuid();
        var result = await new ServerAccountDeletionUseCase(store, TimeProvider.System, appleTokenRevoker:
                new Revoker(new(true, isApple)))
            .DeleteAccountAsync(user, default, new AccountDeletionRequest());

        Assert.True(result.Succeeded);
        Assert.Equal(user, store.PurgedUser);
        Assert.Equal(status, result.AppleRevocationStatus);
    }

    [Fact]
    public async Task ChangedAccountIsRejectedBeforeProviderAndPurge()
    {
        var store = new PurgeStore();
        var revoker = new Revoker(new(true, true));
        var result = await new ServerAccountDeletionUseCase(store, TimeProvider.System, appleTokenRevoker: revoker)
            .DeleteAccountAsync(Guid.NewGuid(), default,
                new AccountDeletionRequest(ExpectedAccountId: Guid.NewGuid()));

        Assert.False(result.Succeeded);
        Assert.Equal(AccountDeletionFailureCode.AccountIdentityChanged, result.FailureCode);
        Assert.Null(store.PurgedUser);
        Assert.Equal(0, revoker.Calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NewManualOrProofRequestWithoutBoundIdentityIsRejected(bool manual)
    {
        var store = new PurgeStore();
        var revoker = new Revoker(new(true, true));
        var useCase = new ServerAccountDeletionUseCase(store, TimeProvider.System, appleTokenRevoker: revoker);
        var user = Guid.NewGuid();

        foreach (var expected in new Guid?[] { null, Guid.Empty })
        {
            var request = manual
                ? new AccountDeletionRequest(AllowManualAppleRevocation: true, ExpectedAccountId: expected)
                : new AccountDeletionRequest("synthetic-code", "synthetic-id-token", "synthetic-nonce",
                    Guid.NewGuid().ToString(), ExpectedAccountId: expected);
            var result = await useCase.DeleteAccountAsync(user, default, request);
            Assert.False(result.Succeeded);
            Assert.Equal(AccountDeletionFailureCode.AccountIdentityChanged, result.FailureCode);
        }
        Assert.Equal(0, revoker.Calls);
        Assert.Null(store.PurgedUser);
    }

    [Fact]
    public async Task FailedPurgeIsNeverReportedAsAccountDeletion()
    {
        var store = new PurgeStore(false);
        var result = await new ServerAccountDeletionUseCase(store, TimeProvider.System, appleTokenRevoker:
                new Revoker(new(true, true)))
            .DeleteAccountAsync(Guid.NewGuid(), default, new AccountDeletionRequest());

        Assert.False(result.Succeeded);
        Assert.Null(result.AppleRevocationStatus);
    }

    private sealed class PurgeStore(bool succeeded = true) : IServerAccountPurgeStore
    {
        public Guid? PurgedUser { get; private set; }
        public Task<AccountDeletionResult> PurgeAccountDataAsync(Guid userId, CancellationToken cancellationToken = default)
        {
            PurgedUser = userId;
            return Task.FromResult(new AccountDeletionResult(succeeded, succeeded ? 1 : 0, [], "Synthetic purge"));
        }
    }

    private sealed class AuditStore : IAccountDeletionAuditStore
    {
        public AccountDeletionAuditEntry? Entry { get; private set; }
        public Task RecordDeletionAuditAsync(AccountDeletionAuditEntry entry, CancellationToken cancellationToken = default)
        {
            Entry = entry;
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<AccountDeletionAuditEntry>> GetDeletionAuditsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<AccountDeletionAuditEntry>>([]);
    }

    private sealed class Revoker(AppleTokenRevocationResult result) : IAppleAccountTokenRevoker
    {
        public Task<string?> ExchangeAuthorizationCodeForRefreshTokenAsync(string? code, string expectedAppleUserId,
            string nonce, CancellationToken cancellationToken = default) => Task.FromResult<string?>(null);
        public int Calls { get; private set; }
        public Task<AppleTokenRevocationResult> RevokeAccountTokenAsync(Guid userId, AccountDeletionRequest request,
            CancellationToken cancellationToken = default)
        {
            Calls++;
            return Task.FromResult(result);
        }
    }
}
