using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using MuscleCuties.Core.Services;
using MuscleCuties.Core.Services.Auth;
using MuscleCuties.Core.Services.Profile;
using MuscleCuties.Infrastructure.ApiClient;
using MuscleCuties.UI.Services.Localization;
using MuscleCuties.UseCases.Features.Account.Deletion.Contracts;
using MuscleCuties.UseCases.Features.Profile.Overview;

namespace MuscleCuties.UI.Services.Profile;

/// <summary>Deletes the account on the server and then everything it left on the device: local state, cached</summary>
/// photos and keys.</summary>
public sealed class AppAccountPurgeService : IAppAccountPurgeService
{
    private const string DeleteAccountRoute = "/api/v1/accounts/me";
    private readonly Lazy<IAppPreloadService> _preloadService;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly AccountSessionGate _sessionGate;
    private readonly ILocalPhotoCacheService _photoCache;
    private readonly IBackendSessionLostSignal? _sessionLostSignal;
    private readonly Func<Task<bool>>? _confirmManualAppleRevocation;
    private readonly ConcurrentDictionary<Guid, bool> _acknowledgedServerDeletions = new();

    /// <summary>Takes the services the purge needs.</summary>
    public AppAccountPurgeService(
        IServiceScopeFactory scopeFactory,
        Lazy<IAppPreloadService> preloadService,
        AccountSessionGate sessionGate,
        ILocalPhotoCacheService photoCache,
        IBackendSessionLostSignal? sessionLostSignal = null,
        Func<Task<bool>>? confirmManualAppleRevocation = null)
    {
        _sessionLostSignal = sessionLostSignal;
        _confirmManualAppleRevocation = confirmManualAppleRevocation;
        _scopeFactory = scopeFactory;
        _preloadService = preloadService;
        _sessionGate = sessionGate;
        _photoCache = photoCache;
    }

    /// <summary>Purges the account, reporting per step whether it succeeded. Local data is only cleared for the</summary>
    /// account the server confirmed deleting.</summary>
    public async Task<AccountPurgeResult> PurgeAccountDataAsync(int userId, ConfirmedAccountDeletion confirmation, CancellationToken ct = default)
    {
        await using var scope = _scopeFactory.CreateAsyncScope();
        var authService = scope.ServiceProvider.GetRequiredService<IAuthService>();
        var apiClient = scope.ServiceProvider.GetRequiredService<IMuscleCutiesBackendApiClient>();
        var cloudGateway = scope.ServiceProvider.GetRequiredService<MobileJourneyCloudGateway>();

        ct.ThrowIfCancellationRequested();
        var tokenStore = scope.ServiceProvider.GetRequiredService<IBackendSessionTokenStore>();
        var sessionVersion = confirmation.SessionVersion;
        var accountId = confirmation.AccountId;
        if (accountId == Guid.Empty || userId <= 0 || await authService.GetCurrentUserIdAsync() != userId)
            return Failed(UiTextCatalog.Get("Profile_DeleteAccount_ActiveAccountChanged"));

        using (await _sessionGate.EnterAsync(ct).ConfigureAwait(false))
        {
            // The account may have changed while this operation waited for the gate.
            if (!await IsSameSessionAsync().ConfigureAwait(false))
                return Failed(UiTextCatalog.Get("Profile_DeleteAccount_ActiveAccountChanged"));

            var deleted = false;
            // The server refuses this session once the account is gone; that is not a "session ended".
            _sessionLostSignal?.Hold();
            try
            {
                if (!_acknowledgedServerDeletions.TryGetValue(accountId, out var manualAppleRevocationRequired))
                {
                    var deletion = await RequestServerDeletionAsync(apiClient, new AccountDeletionRequest(ExpectedAccountId: accountId), ct)
                        .ConfigureAwait(false);
                    if (deletion.Data?.FailureCode == AccountDeletionFailureCode.AppleAuthorizationRequired)
                    {
                        var appleSignIn = scope.ServiceProvider.GetService<IAppleSignInService>();
                        PlatformSignInResult? credential = null;
                        try
                        {
                            if (appleSignIn is not null)
                                credential = await appleSignIn.SignInAsync(ct).ConfigureAwait(false);
                        }
                        catch (OperationCanceledException) when (ct.IsCancellationRequested)
                        {
                            throw;
                        }
                        catch (Exception ex)
                        {
                            Trace.WriteLine($"[AccountPurge] Apple re-authorization failed ({ex.GetType().Name}).");
                        }

                        if (!await IsSameSessionAsync().ConfigureAwait(false))
                            return Failed(UiTextCatalog.Get("Profile_DeleteAccount_ActiveAccountChanged"));

                        if (!string.IsNullOrWhiteSpace(credential?.AuthorizationCode) &&
                            !string.IsNullOrWhiteSpace(credential.IdentityToken) &&
                            !string.IsNullOrWhiteSpace(credential.Nonce) &&
                            Guid.TryParse(credential.NonceChallengeId, out _))
                        {
                            deletion = await RequestServerDeletionAsync(apiClient,
                                new AccountDeletionRequest(credential.AuthorizationCode, credential.IdentityToken,
                                    credential.Nonce, credential.NonceChallengeId, ExpectedAccountId: accountId), ct)
                                .ConfigureAwait(false);
                        }

                        // Only the server's no-usable-token result permits this alternative.
                        // Invalid proof or a provider failure must not be treated as manual revocation.
                        if (deletion.Data?.FailureCode == AccountDeletionFailureCode.AppleAuthorizationRequired)
                        {
                            if (_confirmManualAppleRevocation is null || !await _confirmManualAppleRevocation().ConfigureAwait(false))
                                return Failed(UiTextCatalog.Get("Profile_DeleteAccount_AppleAuthorizationCanceled"));

                            ct.ThrowIfCancellationRequested();
                            if (!await IsSameSessionAsync().ConfigureAwait(false))
                                return Failed(UiTextCatalog.Get("Profile_DeleteAccount_ActiveAccountChanged"));

                            deletion = await RequestServerDeletionAsync(apiClient,
                                new AccountDeletionRequest(AllowManualAppleRevocation: true, ExpectedAccountId: accountId), ct)
                                .ConfigureAwait(false);
                        }
                    }

                    var failureMessage = GetDeletionFailureMessage(deletion);
                    if (failureMessage is not null)
                        return Failed(failureMessage);

                    manualAppleRevocationRequired = deletion.Data?.AppleRevocationStatus == AppleAccountRevocationStatus.ManualActionRequired;
                    _acknowledgedServerDeletions[accountId] = manualAppleRevocationRequired;
                }

                if (!await cloudGateway.CompleteDeletedAccountLocalCleanupUnderAccountGateAsync(accountId, sessionVersion).ConfigureAwait(false))
                    return Failed(UiTextCatalog.Get("Profile_DeleteAccount_ActiveAccountChanged"));

                await _photoCache.ClearAsync(CancellationToken.None).ConfigureAwait(false);
                _acknowledgedServerDeletions.TryRemove(accountId, out _);
                deleted = true;
                _preloadService.Value.InvalidateAll();

                return new AccountPurgeResult(true, true, true, [], manualAppleRevocationRequired);
            }
            finally
            {
                _sessionLostSignal?.Release(accountDeleted: _acknowledgedServerDeletions.ContainsKey(accountId) || deleted);
            }
        }

        async Task<bool> IsSameSessionAsync()
        {
            var currentAccountId = (await tokenStore.ReadTokensAsync(ct).ConfigureAwait(false))?.AccountId;
            return currentAccountId == accountId && _sessionGate.Version == sessionVersion;
        }
    }

    /// <summary>Clears everything this device holds for the signed-in account and signs out, used when the account is</summary>
    /// already gone on the server.</summary>
    public async Task PurgeAllAccountDataAndKeysAsync()
    {
        await using var scope = _scopeFactory.CreateAsyncScope();
        var authService = scope.ServiceProvider.GetRequiredService<IAuthService>();
        var sessionVersion = _sessionGate.Version;
        var currentUserId = await authService.GetCurrentUserIdAsync();
        if (currentUserId > 0)
        {
            var tokenStore = scope.ServiceProvider.GetRequiredService<IBackendSessionTokenStore>();
            var accountId = (await tokenStore.ReadTokensAsync().ConfigureAwait(false))?.AccountId ?? Guid.Empty;
            var result = await PurgeAccountDataAsync(currentUserId, new ConfirmedAccountDeletion(accountId, sessionVersion));
            if (!result.Succeeded)
                throw new InvalidOperationException("Local account deletion is incomplete.");
        }
        else
        {
            using var accountLease = await _sessionGate.EnterAsync().ConfigureAwait(false);
            if (await authService.GetCurrentUserIdAsync() > 0 || _sessionGate.Version != sessionVersion)
                throw new InvalidOperationException("Local account changed before cleanup.");

            var cloudGateway = scope.ServiceProvider.GetRequiredService<MobileJourneyCloudGateway>();
            await cloudGateway.LogoutAndPurgeLocalStateUnderAccountGateAsync().ConfigureAwait(false);
            await _photoCache.ClearAsync().ConfigureAwait(false);
            _preloadService.Value.InvalidateAll();
        }
    }

    /// <summary>The message for a failed deletion: offline and expired sessions get their own wording, because both</summary>
    /// leave the account intact.</summary>
    private static string? GetDeletionFailureMessage(BackendApiResponse<AccountDeletionResult> response)
    {
        if (response.Status == BackendApiStatus.OfflineRejected)
            return UiTextCatalog.Get("Profile_DeleteAccount_Offline");

        if (response.Status == BackendApiStatus.Unauthorized)
            return UiTextCatalog.Get("Profile_DeleteAccount_SignInExpired");

        if (response.Status is BackendApiStatus.Timeout or BackendApiStatus.ServerError ||
            response.Status == BackendApiStatus.Success && response.Data is null)
            return UiTextCatalog.Get("Profile_DeleteAccount_UnknownOutcome");

        if (response.Status != BackendApiStatus.Success || response.Data is null)
            return UiTextCatalog.Get("Profile_DeleteAccount_Failed");

        if (response.Data.Succeeded)
            return null;

        if (response.Data.FailureCode == AccountDeletionFailureCode.AccountIdentityChanged)
            return UiTextCatalog.Get("Profile_DeleteAccount_ActiveAccountChanged");

        if (response.Data.FailureCode == AccountDeletionFailureCode.AppleAuthorizationInvalid)
            return UiTextCatalog.Get("Profile_DeleteAccount_AppleAuthorizationFailed");

        if (response.Data.FailureCode == AccountDeletionFailureCode.AppleAuthorizationRequired)
            return UiTextCatalog.Get("Profile_DeleteAccount_AppleAuthorizationRequired");

        return response.Data.FailureCode == AccountDeletionFailureCode.AppleRevocationFailed
            ? UiTextCatalog.Get("Profile_DeleteAccount_AppleRevocationFailed")
            : UiTextCatalog.Get("Profile_DeleteAccount_Failed");
    }

    /// <summary>Asks the server to delete the account.</summary>
    private static async Task<BackendApiResponse<AccountDeletionResult>> RequestServerDeletionAsync(
        IMuscleCutiesBackendApiClient apiClient,
        AccountDeletionRequest request,
        CancellationToken cancellationToken)
    {
        try
        {
            return await apiClient.SendMutationAsync<AccountDeletionRequest, AccountDeletionResult>(
                HttpMethod.Delete, DeleteAccountRoute, request, cancellationToken: cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException or JsonException ||
            exception is OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            // The server may have committed before the connection failed. Never replay an ambiguous DELETE.
            return new BackendApiResponse<AccountDeletionResult>(BackendApiStatus.Timeout, null, "deletionOutcomeUnknown");
        }
    }

    /// <summary>The result that reports a failed purge.</summary>
    private static AccountPurgeResult Failed(string message) =>
        new(false, false, false, [message]);
}
