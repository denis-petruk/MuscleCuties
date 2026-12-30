using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using MuscleCuties.Infrastructure.PostgreSql.Account.Authentication;
using MuscleCuties.Infrastructure.PostgreSql.Account.Registration;
using MuscleCuties.Infrastructure.PostgreSql.Persistence;
using MuscleCuties.UseCases.Features.Account.Authentication;
using Xunit;

namespace MuscleCuties.Registration.Integration.Tests;

/// <summary>
/// Drives Apple sign-in through the path a real identity token takes: the JWKS document is served by a
/// stub handler, the token is signed with the matching private key, and the account and session come
/// from a disposable PostgreSQL copy. No real Apple account or credential is used.
/// </summary>
[Collection(DisposableDatabaseCollection.Name)]
public sealed class AppleSignInJwksPostgresTests(DisposableDatabaseFixture fixture)
{
    private const string AppleAudience = "com.musclecuties.app";
    private const string AppleKeyId = "synthetic-jwks-key";
    private const string SigningKey = "synthetic-apple-signin-key-for-tests-only";
    private const string Issuer = "SyntheticAppleServer";
    private const string Audience = "SyntheticAppleClient";
    private static readonly Uri JwksUri = new("https://appleid.apple.com/auth/keys");

    [PostgresFact]
    public async Task ValidTokenFromThePublishedJwksCreatesAnAccountAndSession()
    {
        if (!fixture.Available)
            return;

        var connection = await fixture.CreateCopyAsync("apple_jwks_valid");
        try
        {
            using var apple = new JwksAppleKey();
            var handler = new JwksHandler(apple);
            await using var db = CreateDbContext(connection);
            var authentication = CreateAuthentication(db, JwksKeySource(handler));
            var (challengeId, nonce) = await authentication.CreateAppleNonceAsync(default);
            var token = apple.CreateToken(nonce, "jwks.member@example.invalid", "synthetic-jwks-subject");

            var result = await authentication.LoginWithAppleAsync(
                new AppleLoginRequest(token, nonce, challengeId), default);

            Assert.Equal(SessionOperationStatus.Succeeded, result.Status);
            Assert.NotNull(result.Tokens);
            Assert.True(handler.RequestCount > 0, "The validator should fetch the JWKS for a key it has not cached.");
            await using var verification = CreateDbContext(connection);
            var user = await verification.Users.AsNoTracking()
                .SingleAsync(candidate => candidate.Id == result.Tokens!.UserId);
            Assert.Equal("synthetic-jwks-subject", user.AppleUserId);
            Assert.Equal("jwks.member@example.invalid", user.Email);
            Assert.Equal("Apple", user.CredentialType);
        }
        finally
        {
            await fixture.DropAsync(connection);
        }
    }

    [PostgresFact]
    public async Task WrongAudienceIsRejectedWithItsOwnCode()
    {
        if (!fixture.Available)
            return;

        var connection = await fixture.CreateCopyAsync("apple_jwks_audience");
        try
        {
            using var apple = new JwksAppleKey();
            await using var db = CreateDbContext(connection);
            var authentication = CreateAuthentication(db, JwksKeySource(new JwksHandler(apple)));
            var (challengeId, nonce) = await authentication.CreateAppleNonceAsync(default);
            var token = apple.CreateToken(nonce, "audience.member@example.invalid", "synthetic-audience-subject",
                audience: "com.example.another-app");

            var result = await authentication.LoginWithAppleAsync(
                new AppleLoginRequest(token, nonce, challengeId), default);

            Assert.Equal(SessionOperationStatus.InvalidAppleIdentity, result.Status);
            Assert.Equal("appleWrongAudience", result.FailureCode);
            await using var verification = CreateDbContext(connection);
            Assert.Equal(0, await verification.Users.AsNoTracking().CountAsync());
        }
        finally
        {
            await fixture.DropAsync(connection);
        }
    }

    [PostgresFact]
    public async Task ExpiredTokenIsRejectedWithItsOwnCode()
    {
        if (!fixture.Available)
            return;

        var connection = await fixture.CreateCopyAsync("apple_jwks_expired");
        try
        {
            using var apple = new JwksAppleKey();
            await using var db = CreateDbContext(connection);
            var authentication = CreateAuthentication(db, JwksKeySource(new JwksHandler(apple)));
            var (challengeId, nonce) = await authentication.CreateAppleNonceAsync(default);
            var token = apple.CreateToken(nonce, "expired.member@example.invalid", "synthetic-expired-subject",
                expiresAt: DateTimeOffset.UtcNow.AddMinutes(-1),
                issuedAt: DateTimeOffset.UtcNow.AddHours(-1));

            var result = await authentication.LoginWithAppleAsync(
                new AppleLoginRequest(token, nonce, challengeId), default);

            Assert.Equal(SessionOperationStatus.InvalidAppleIdentity, result.Status);
            Assert.Equal("appleTokenExpired", result.FailureCode);
        }
        finally
        {
            await fixture.DropAsync(connection);
        }
    }

    [PostgresFact]
    public async Task TokenSignedByAnotherKeyIsRejectedWithItsOwnCode()
    {
        if (!fixture.Available)
            return;

        var connection = await fixture.CreateCopyAsync("apple_jwks_signature");
        try
        {
            using var apple = new JwksAppleKey();
            using var impostor = RSA.Create(2048);
            await using var db = CreateDbContext(connection);
            var authentication = CreateAuthentication(db, JwksKeySource(new JwksHandler(apple)));
            var (challengeId, nonce) = await authentication.CreateAppleNonceAsync(default);
            var token = apple.CreateToken(nonce, "signature.member@example.invalid", "synthetic-signature-subject",
                signer: impostor);

            var result = await authentication.LoginWithAppleAsync(
                new AppleLoginRequest(token, nonce, challengeId), default);

            Assert.Equal(SessionOperationStatus.InvalidAppleIdentity, result.Status);
            Assert.Equal("appleInvalidSignature", result.FailureCode);
        }
        finally
        {
            await fixture.DropAsync(connection);
        }
    }

    [PostgresFact]
    public async Task KeyIdOutsideThePublishedSetIsRejectedWithItsOwnCode()
    {
        if (!fixture.Available)
            return;

        var connection = await fixture.CreateCopyAsync("apple_jwks_unknown_key");
        try
        {
            using var apple = new JwksAppleKey();
            await using var db = CreateDbContext(connection);
            var authentication = CreateAuthentication(db, JwksKeySource(new JwksHandler(apple)));
            var (challengeId, nonce) = await authentication.CreateAppleNonceAsync(default);
            var token = apple.CreateToken(nonce, "unknown.key@example.invalid", "synthetic-unknown-key-subject",
                keyId: "rotated-out-key");

            var result = await authentication.LoginWithAppleAsync(
                new AppleLoginRequest(token, nonce, challengeId), default);

            Assert.Equal(SessionOperationStatus.InvalidAppleIdentity, result.Status);
            Assert.Equal("appleUnknownKey", result.FailureCode);
        }
        finally
        {
            await fixture.DropAsync(connection);
        }
    }

    [PostgresFact]
    public async Task NewAccountWithoutAReleasedEmailIsRejectedWithItsOwnCode()
    {
        if (!fixture.Available)
            return;

        var connection = await fixture.CreateCopyAsync("apple_jwks_no_email");
        try
        {
            using var apple = new JwksAppleKey();
            await using var db = CreateDbContext(connection);
            var authentication = CreateAuthentication(db, JwksKeySource(new JwksHandler(apple)));
            var (challengeId, nonce) = await authentication.CreateAppleNonceAsync(default);
            var token = apple.CreateToken(nonce, email: null, "synthetic-no-email-subject");

            var result = await authentication.LoginWithAppleAsync(
                new AppleLoginRequest(token, nonce, challengeId), default);

            Assert.Equal(SessionOperationStatus.InvalidAppleIdentity, result.Status);
            Assert.Equal("appleMissingEmail", result.FailureCode);
            await using var verification = CreateDbContext(connection);
            Assert.Equal(0, await verification.Users.AsNoTracking().CountAsync());
        }
        finally
        {
            await fixture.DropAsync(connection);
        }
    }

    [PostgresFact]
    public async Task EmailAlreadyLinkedToAnotherAppleIdentityIsRejectedWithItsOwnCode()
    {
        if (!fixture.Available)
            return;

        var connection = await fixture.CreateCopyAsync("apple_jwks_duplicate");
        try
        {
            using var apple = new JwksAppleKey();
            await using var db = CreateDbContext(connection);
            var authentication = CreateAuthentication(db, JwksKeySource(new JwksHandler(apple)));

            var (firstChallenge, firstNonce) = await authentication.CreateAppleNonceAsync(default);
            var first = await authentication.LoginWithAppleAsync(
                new AppleLoginRequest(
                    apple.CreateToken(firstNonce, "duplicate.member@example.invalid", "synthetic-duplicate-one"),
                    firstNonce,
                    firstChallenge),
                default);
            Assert.Equal(SessionOperationStatus.Succeeded, first.Status);

            var (secondChallenge, secondNonce) = await authentication.CreateAppleNonceAsync(default);
            var second = await authentication.LoginWithAppleAsync(
                new AppleLoginRequest(
                    apple.CreateToken(secondNonce, "duplicate.member@example.invalid", "synthetic-duplicate-two"),
                    secondNonce,
                    secondChallenge),
                default);

            Assert.Equal(SessionOperationStatus.InvalidAppleIdentity, second.Status);
            Assert.Equal("appleEmailAlreadyLinked", second.FailureCode);
            await using var verification = CreateDbContext(connection);
            Assert.Equal(1, await verification.Users.AsNoTracking().CountAsync());
        }
        finally
        {
            await fixture.DropAsync(connection);
        }
    }

    /// <summary>A public key source over the stub JWKS handler, with no configured fallback keys.</summary>
    private static IApplePublicKeySource JwksKeySource(JwksHandler handler) =>
        new AppleJwksPublicKeySource(
            new HttpClient(handler),
            JwksUri,
            new Dictionary<string, string>(StringComparer.Ordinal),
            TimeProvider.System);

    private static PostgresDbContext CreateDbContext(string connection)
    {
        var options = new DbContextOptionsBuilder<PostgresDbContext>().UseNpgsql(connection).Options;
        return new PostgresDbContext(options);
    }

    private static PostgresAccountAuthenticationUseCase CreateAuthentication(
        PostgresDbContext db,
        IApplePublicKeySource keys) =>
        new(db,
            new Pbkdf2RegistrationPasswordHasher(),
            TimeProvider.System,
            SigningKey,
            Issuer,
            Audience,
            AppleAudience,
            keys);

    /// <summary>Serves one JWKS document and counts how often the validator asked for it.</summary>
    private sealed class JwksHandler(JwksAppleKey key) : HttpMessageHandler
    {
        public int RequestCount { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            RequestCount++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(key.JwksDocument(), Encoding.UTF8, "application/json")
            });
        }
    }

    /// <summary>A synthetic RSA key that publishes itself as Apple's JWK set and signs test tokens.</summary>
    private sealed class JwksAppleKey : IDisposable
    {
        private const string DefaultKeyId = "synthetic-jwks-key";
        private readonly RSA rsa = RSA.Create(2048);

        /// <summary>The JWKS document Apple would publish for this key.</summary>
        public string JwksDocument()
        {
            var parameters = rsa.ExportParameters(false);
            var n = Encode(parameters.Modulus!);
            var e = Encode(parameters.Exponent!);
            return JsonSerializer.Serialize(new
            {
                keys = new[]
                {
                    new { kty = "RSA", kid = DefaultKeyId, use = "sig", alg = "RS256", n, e }
                }
            });
        }

        /// <summary>A signed identity token; every claim a test needs to vary is a parameter.</summary>
        public string CreateToken(
            string rawNonce,
            string? email,
            string subject,
            string keyId = DefaultKeyId,
            string audience = AppleAudience,
            DateTimeOffset? issuedAt = null,
            DateTimeOffset? expiresAt = null,
            RSA? signer = null)
        {
            var issued = issuedAt ?? DateTimeOffset.UtcNow;
            var header = Encode(JsonSerializer.SerializeToUtf8Bytes(new { alg = "RS256", kid = keyId }));
            var claims = new Dictionary<string, object?>
            {
                ["iss"] = "https://appleid.apple.com",
                ["aud"] = audience,
                ["sub"] = subject,
                ["nonce"] = AppleIdentityTokenValidator.Hash(rawNonce),
                ["iat"] = issued.ToUnixTimeSeconds(),
                ["exp"] = (expiresAt ?? issued.AddMinutes(5)).ToUnixTimeSeconds()
            };
            if (!string.IsNullOrWhiteSpace(email))
                claims["email"] = email;
            var payload = Encode(JsonSerializer.SerializeToUtf8Bytes(claims));
            var signature = (signer ?? rsa).SignData(
                Encoding.ASCII.GetBytes($"{header}.{payload}"),
                HashAlgorithmName.SHA256,
                RSASignaturePadding.Pkcs1);
            return $"{header}.{payload}.{Encode(signature)}";
        }

        public void Dispose() => rsa.Dispose();

        private static string Encode(byte[] value) =>
            Convert.ToBase64String(value).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }
}
