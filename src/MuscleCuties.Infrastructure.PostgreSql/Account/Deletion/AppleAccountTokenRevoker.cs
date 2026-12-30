using System.Text;
using MuscleCuties.Infrastructure.PostgreSql.Account.Authentication;
using MuscleCuties.UseCases.Features.Account.Deletion;
using MuscleCuties.UseCases.Features.Account.Deletion.Contracts;

namespace MuscleCuties.Infrastructure.PostgreSql.Account.Deletion;

/// <summary>Revokes the Apple tokens of a deleted account, which is the part of deletion only Apple can confirm.</summary>
public sealed class AppleAccountTokenRevoker(
    PostgresDbContext dbContext,
    HttpClient httpClient,
    TimeProvider timeProvider,
    string clientId,
    string? teamId,
    string? keyId,
    string? privateKeyPem,
    AppleIdentityTokenValidator identityValidator) : IAppleAccountTokenRevoker
{
    public const string StoredRefreshTokenPrefix = "apple-rt:";
    public const string StoredAuthCodePrefix = "apple-code:";
    private const string AppleIssuerAudience = "https://appleid.apple.com";
    private const string AppleTokenEndpoint = "https://appleid.apple.com/auth/token";
    private const string AppleRevokeEndpoint = "https://appleid.apple.com/auth/revoke";
    private const int ClientSecretLifetimeSeconds = 300;

    /// <summary>True when the revoker has the credentials Apple requires.</summary>
    public bool IsConfigured =>
        !string.IsNullOrWhiteSpace(clientId) &&
        !string.IsNullOrWhiteSpace(teamId) &&
        !string.IsNullOrWhiteSpace(keyId) &&
        !string.IsNullOrWhiteSpace(privateKeyPem);

    private enum GrantOutcome { Success, InvalidGrant, Unavailable }

    private sealed record GrantResult(
        GrantOutcome Outcome, string? RefreshToken = null, string? AccessToken = null, string? IdentityToken = null);

    /// <summary>Stores only a refresh token issued for the verified Apple identity and nonce, never a short-lived code.</summary>
    public async Task<string?> ExchangeAuthorizationCodeForRefreshTokenAsync(
        string? authorizationCode,
        string expectedAppleUserId,
        string nonce,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(authorizationCode) || authorizationCode.Length > 4096 ||
            string.IsNullOrWhiteSpace(expectedAppleUserId) || string.IsNullOrWhiteSpace(nonce) || !IsConfigured)
            return null;

        var grant = await RequestGrantAsync("authorization_code", "code", authorizationCode.Trim(), cancellationToken)
            .ConfigureAwait(false);
        if (grant.Outcome != GrantOutcome.Success || string.IsNullOrWhiteSpace(grant.RefreshToken))
            return null;

        var identity = await identityValidator.ValidateAsync(grant.IdentityToken, nonce, cancellationToken).ConfigureAwait(false);
        return identity.IsValid && identity.Identity?.AppleUserId == expectedAppleUserId
            ? grant.RefreshToken
            : null;
    }

    /// <summary>Revokes only an Apple token cryptographically bound to the authenticated account's Apple subject.</summary>
    public async Task<AppleTokenRevocationResult> RevokeAccountTokenAsync(
        Guid userId,
        AccountDeletionRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (userId == Guid.Empty)
            return new(false, false, "A valid user ID is required.");

        var user = await dbContext.Users.AsNoTracking()
            .SingleOrDefaultAsync(u => u.Id == userId, cancellationToken).ConfigureAwait(false);
        if (user is null)
            return new(false, false, "The account could not be found.");

        var isAppleAccount = !string.IsNullOrWhiteSpace(user.AppleUserId) ||
                             string.Equals(user.CredentialType, "Apple", StringComparison.OrdinalIgnoreCase);
        var hasProof = request.AuthorizationCode is not null || request.IdentityToken is not null ||
                       request.Nonce is not null || request.NonceChallengeId is not null;
        if (!isAppleAccount)
            return hasProof
                ? InvalidProof()
                : new AppleTokenRevocationResult(true, false);

        if (hasProof && (request.AllowManualAppleRevocation || string.IsNullOrWhiteSpace(user.AppleUserId) ||
                         !await RedeemProofAsync(request, user.AppleUserId, cancellationToken).ConfigureAwait(false)))
            return InvalidProof();

        // Verify legacy stored tokens against Apple's signed refresh-grant response before revoking them.
        // A saved authorization code from a previous sign-in expires within five minutes and is not durable.
        var stored = user.PasswordHash;
        var storedRefreshToken = stored?.StartsWith(StoredRefreshTokenPrefix, StringComparison.Ordinal) == true
            ? stored[StoredRefreshTokenPrefix.Length..].Trim()
            : null;
        if (!string.IsNullOrWhiteSpace(storedRefreshToken) && !string.IsNullOrWhiteSpace(user.AppleUserId))
        {
            if (!IsConfigured)
                return ProviderFailure();

            var grant = await RequestGrantAsync("refresh_token", "refresh_token", storedRefreshToken, cancellationToken)
                .ConfigureAwait(false);
            if (grant.Outcome == GrantOutcome.Unavailable)
                return ProviderFailure();

            if (grant.Outcome == GrantOutcome.Success)
            {
                var identity = await identityValidator.ValidateRefreshGrantTokenAsync(grant.IdentityToken, cancellationToken)
                    .ConfigureAwait(false);
                if (!identity.IsValid)
                    return ProviderFailure();
                if (identity.Identity?.AppleUserId == user.AppleUserId)
                    return await RevokeTokenAsync(storedRefreshToken, "refresh_token", cancellationToken).ConfigureAwait(false);

                // This credential belongs to a different subject. Never revoke it.
                Console.WriteLine("AppleAccountTokenRevoker: stored token subject mismatch.");
            }
        }

        if (!hasProof)
            return NoUsableToken();

        // Proof was verified and its single-use challenge consumed. The token returned by Apple must
        // prove the same subject and nonce too: a valid proof alone does not bind an unrelated code.
        if (!IsConfigured)
            return ProviderFailure();

        var freshGrant = await RequestGrantAsync("authorization_code", "code", request.AuthorizationCode!.Trim(), cancellationToken)
            .ConfigureAwait(false);
        if (freshGrant.Outcome == GrantOutcome.InvalidGrant)
            return NoUsableToken();
        if (freshGrant.Outcome != GrantOutcome.Success)
            return ProviderFailure();

        var freshIdentity = await identityValidator
            .ValidateAsync(freshGrant.IdentityToken, request.Nonce, cancellationToken).ConfigureAwait(false);
        if (!freshIdentity.IsValid || freshIdentity.Identity?.AppleUserId != user.AppleUserId)
            return InvalidProof();

        if (!string.IsNullOrWhiteSpace(freshGrant.RefreshToken))
            return await RevokeTokenAsync(freshGrant.RefreshToken, "refresh_token", cancellationToken).ConfigureAwait(false);
        if (!string.IsNullOrWhiteSpace(freshGrant.AccessToken))
            return await RevokeTokenAsync(freshGrant.AccessToken, "access_token", cancellationToken).ConfigureAwait(false);

        return NoUsableToken();
    }

    private async Task<bool> RedeemProofAsync(
        AccountDeletionRequest request, string subject, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.AuthorizationCode) || request.AuthorizationCode.Length > 4096 ||
            string.IsNullOrWhiteSpace(request.Nonce) || request.Nonce.Length > 512 ||
            !Guid.TryParse(request.NonceChallengeId, out var nonceId))
            return false;

        var identity = await identityValidator.ValidateAsync(request.IdentityToken, request.Nonce, cancellationToken)
            .ConfigureAwait(false);
        if (!identity.IsValid || identity.Identity?.AppleUserId != subject)
            return false;

        var now = timeProvider.GetUtcNow().UtcDateTime;
        // The ordinary sign-in and deletion paths compete for the same single-use nonce.
        var hash = AppleIdentityTokenValidator.Hash(request.Nonce);
        var redeemed = await dbContext.AppleSignInNonces
            .Where(item => item.Id == nonceId && item.NonceHash == hash &&
                           item.RedeemedAtUtc == null && item.ExpiresAtUtc > now)
            .ExecuteUpdateAsync(update => update.SetProperty(item => item.RedeemedAtUtc, now), cancellationToken)
            .ConfigureAwait(false);
        return redeemed == 1;
    }

    private async Task<GrantResult> RequestGrantAsync(
        string grantType, string valueName, string value, CancellationToken cancellationToken)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, AppleTokenEndpoint)
            {
                Content = new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["client_id"] = clientId,
                    ["client_secret"] = CreateClientSecretJwt(),
                    [valueName] = value,
                    ["grant_type"] = grantType
                })
            };
            using var response = await httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                var error = ReadString(doc.RootElement, "error");
                var known = error is "invalid_grant" or "invalid_client" or "invalid_request" or "unsupported_grant_type"
                    ? error : "other";
                Console.WriteLine($"AppleAccountTokenRevoker: /auth/token answered {(int)response.StatusCode} ({known}).");
                return new GrantResult(response.StatusCode == System.Net.HttpStatusCode.BadRequest && error == "invalid_grant"
                    ? GrantOutcome.InvalidGrant : GrantOutcome.Unavailable);
            }

            return new GrantResult(GrantOutcome.Success,
                ReadString(doc.RootElement, "refresh_token"), ReadString(doc.RootElement, "access_token"),
                ReadString(doc.RootElement, "id_token"));
        }
        catch (Exception exception) when (IsProviderException(exception, cancellationToken))
        {
            Console.WriteLine($"AppleAccountTokenRevoker: auth token request failed ({exception.GetType().Name}).");
            return new GrantResult(GrantOutcome.Unavailable);
        }
    }

    private async Task<AppleTokenRevocationResult> RevokeTokenAsync(
        string token, string hint, CancellationToken cancellationToken)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, AppleRevokeEndpoint)
            {
                Content = new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["client_id"] = clientId,
                    ["client_secret"] = CreateClientSecretJwt(),
                    ["token"] = token,
                    ["token_type_hint"] = hint
                })
            };
            using var response = await httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (response.StatusCode == System.Net.HttpStatusCode.OK)
                return new AppleTokenRevocationResult(true, true);

            Console.WriteLine($"AppleAccountTokenRevoker: /auth/revoke answered {(int)response.StatusCode}.");
            return ProviderFailure();
        }
        catch (Exception exception) when (IsProviderException(exception, cancellationToken))
        {
            Console.WriteLine($"AppleAccountTokenRevoker: revocation failed ({exception.GetType().Name}).");
            return ProviderFailure();
        }
    }

    private static string? ReadString(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var property) &&
        property.ValueKind == JsonValueKind.String ? property.GetString() : null;

    private static bool IsProviderException(Exception ex, CancellationToken ct) =>
        ex is HttpRequestException or JsonException or CryptographicException or ArgumentException or InvalidOperationException ||
        (ex is OperationCanceledException && !ct.IsCancellationRequested);

    private static AppleTokenRevocationResult InvalidProof() =>
        new(false, true, "Apple authorization could not be tied to the authenticated account.",
            AccountDeletionFailureCode.AppleAuthorizationInvalid);

    private static AppleTokenRevocationResult NoUsableToken() =>
        new(false, true, "No usable Apple token. A fresh authorization or manual revocation is required.",
            AccountDeletionFailureCode.AppleAuthorizationRequired, CanUseManualRevocation: true);

    private static AppleTokenRevocationResult ProviderFailure() =>
        new(false, true, "Apple revocation could not be confirmed. The account has not been purged.",
            AccountDeletionFailureCode.AppleRevocationFailed);

    /// <summary>Builds the short-lived client secret Apple requires, signed with the account's key and expiring quickly so a leaked secret is worthless.</summary>
    public string CreateClientSecretJwt()
    {
        if (!IsConfigured)
            throw new InvalidOperationException("Apple Sign-In client secret credentials are not configured.");

        var now = timeProvider.GetUtcNow().ToUnixTimeSeconds();
        var headerJson = JsonSerializer.SerializeToUtf8Bytes(new
        {
            alg = "ES256",
            kid = keyId!.Trim(),
            typ = "JWT"
        });
        var payloadJson = JsonSerializer.SerializeToUtf8Bytes(new
        {
            iss = teamId!.Trim(),
            iat = now,
            exp = now + ClientSecretLifetimeSeconds,
            aud = AppleIssuerAudience,
            sub = clientId.Trim()
        });

        var unsignedToken = $"{Base64UrlEncode(headerJson)}.{Base64UrlEncode(payloadJson)}";
        using var ecdsa = ECDsa.Create();
        ecdsa.ImportFromPem(privateKeyPem!.Replace("\\n", "\n", StringComparison.Ordinal));
        var signature = ecdsa.SignData(
            Encoding.ASCII.GetBytes(unsignedToken),
            HashAlgorithmName.SHA256,
            DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        return $"{unsignedToken}.{Base64UrlEncode(signature)}";
    }

    /// <summary>Base64url encoding without padding.</summary>
    private static string Base64UrlEncode(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
