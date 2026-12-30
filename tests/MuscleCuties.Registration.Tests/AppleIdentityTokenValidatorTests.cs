using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MuscleCuties.Infrastructure.PostgreSql.Account.Authentication;
using Xunit;

namespace MuscleCuties.Registration.Tests;

public sealed class AppleIdentityTokenValidatorTests
{
    private const string Audience = "com.musclecuties.app";
    private const string KeyId = "syntheticAppleKey";
    private const string RawNonce = "synthetic-raw-nonce";

    [Fact]
    public async Task ValidTokenReturnsIdentityAndEmail()
    {
        using var keys = new SyntheticAppleKeys();
        var validator = keys.CreateValidator();
        var token = keys.CreateToken(rawNonce: RawNonce, email: "member@example.invalid");

        var result = await validator.ValidateAsync(token, RawNonce);

        Assert.Equal(AppleIdentityValidationOutcome.Valid, result.Outcome);
        Assert.NotNull(result.Identity);
        Assert.Equal("synthetic-apple-subject", result.Identity!.AppleUserId);
        Assert.Equal("member@example.invalid", result.Identity.Email);
    }

    [Fact]
    public async Task DifferentNonceIsRejected()
    {
        using var keys = new SyntheticAppleKeys();
        var validator = keys.CreateValidator();
        var token = keys.CreateToken(rawNonce: "another-nonce");

        var result = await validator.ValidateAsync(token, RawNonce);

        Assert.Equal(AppleIdentityValidationOutcome.InvalidNonce, result.Outcome);
        Assert.Null(result.Identity);
        Assert.Equal("appleInvalidNonce", AppleIdentityTokenValidator.FailureCode(result.Outcome));
    }

    [Fact]
    public async Task DifferentAudienceIsRejectedWithItsOwnCode()
    {
        using var keys = new SyntheticAppleKeys();
        var validator = keys.CreateValidator();
        var token = keys.CreateToken(rawNonce: RawNonce, audience: "com.example.other");

        var result = await validator.ValidateAsync(token, RawNonce);

        Assert.Equal(AppleIdentityValidationOutcome.WrongAudience, result.Outcome);
        Assert.Equal("appleWrongAudience", AppleIdentityTokenValidator.FailureCode(result.Outcome));
    }

    [Fact]
    public async Task DifferentIssuerIsRejected()
    {
        using var keys = new SyntheticAppleKeys();
        var validator = keys.CreateValidator();
        var token = keys.CreateToken(rawNonce: RawNonce, issuer: "https://example.invalid");

        var result = await validator.ValidateAsync(token, RawNonce);

        Assert.Equal(AppleIdentityValidationOutcome.WrongIssuer, result.Outcome);
        Assert.Equal("appleWrongIssuer", AppleIdentityTokenValidator.FailureCode(result.Outcome));
    }

    [Fact]
    public async Task UnknownKeyIdentifierIsRejected()
    {
        using var keys = new SyntheticAppleKeys();
        var validator = keys.CreateValidator();
        var token = keys.CreateToken(rawNonce: RawNonce, keyId: "notApple");

        var result = await validator.ValidateAsync(token, RawNonce);

        Assert.Equal(AppleIdentityValidationOutcome.UnknownKey, result.Outcome);
        Assert.Equal("appleUnknownKey", AppleIdentityTokenValidator.FailureCode(result.Outcome));
    }

    [Fact]
    public async Task TokenSignedByAnotherKeyIsRejectedWithItsOwnCode()
    {
        using var keys = new SyntheticAppleKeys();
        using var impostor = RSA.Create(2048);
        var validator = keys.CreateValidator();
        var token = keys.CreateToken(rawNonce: RawNonce, signer: impostor);

        var result = await validator.ValidateAsync(token, RawNonce);

        Assert.Equal(AppleIdentityValidationOutcome.InvalidSignature, result.Outcome);
        Assert.Equal("appleInvalidSignature", AppleIdentityTokenValidator.FailureCode(result.Outcome));
    }

    [Fact]
    public async Task ExpiredTokenIsRejectedWithItsOwnCode()
    {
        using var keys = new SyntheticAppleKeys();
        var validator = keys.CreateValidator();
        var now = DateTimeOffset.UtcNow;
        var token = keys.CreateToken(rawNonce: RawNonce, issuedAt: now.AddHours(-2), expiresAt: now.AddHours(-1));

        var result = await validator.ValidateAsync(token, RawNonce);

        Assert.Equal(AppleIdentityValidationOutcome.Expired, result.Outcome);
        Assert.Equal("appleTokenExpired", AppleIdentityTokenValidator.FailureCode(result.Outcome));
    }

    [Fact]
    public async Task TwentyFourHourAppleIdentityTokenIsAccepted()
    {
        using var keys = new SyntheticAppleKeys();
        var validator = keys.CreateValidator();
        var now = DateTimeOffset.UtcNow;
        var token = keys.CreateToken(rawNonce: RawNonce, email: "member@example.invalid",
            issuedAt: now, expiresAt: now.AddHours(24));

        var result = await validator.ValidateAsync(token, RawNonce);

        Assert.Equal(AppleIdentityValidationOutcome.Valid, result.Outcome);
        Assert.NotNull(result.Identity);
        Assert.Equal("synthetic-apple-subject", result.Identity!.AppleUserId);
    }

    [Fact]
    public async Task TokenLifetimeBeyondTwentyFourHoursIsRejected()
    {
        using var keys = new SyntheticAppleKeys();
        var validator = keys.CreateValidator();
        var now = DateTimeOffset.UtcNow;
        var token = keys.CreateToken(rawNonce: RawNonce, issuedAt: now, expiresAt: now.AddHours(25));

        var result = await validator.ValidateAsync(token, RawNonce);

        Assert.Equal(AppleIdentityValidationOutcome.LifetimeTooLong, result.Outcome);
    }

    private sealed class SyntheticAppleKeys : IDisposable
    {
        private readonly RSA _rsa = RSA.Create(2048);

        public AppleIdentityTokenValidator CreateValidator() =>
            new(Audience,
                new StaticApplePublicKeySource(new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    [KeyId] = _rsa.ExportSubjectPublicKeyInfoPem()
                }),
                TimeProvider.System);

        public string CreateToken(
            string rawNonce,
            string? email = null,
            string audience = Audience,
            string issuer = "https://appleid.apple.com",
            string keyId = KeyId,
            DateTimeOffset? issuedAt = null,
            DateTimeOffset? expiresAt = null,
            RSA? signer = null)
        {
            var issued = issuedAt ?? DateTimeOffset.UtcNow;
            var expires = expiresAt ?? issued.AddMinutes(5);
            var header = Encode(JsonSerializer.SerializeToUtf8Bytes(new { alg = "RS256", kid = keyId }));
            var payload = Encode(JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, object?>
            {
                ["iss"] = issuer,
                ["aud"] = audience,
                ["sub"] = "synthetic-apple-subject",
                ["nonce"] = AppleIdentityTokenValidator.Hash(rawNonce),
                ["iat"] = issued.ToUnixTimeSeconds(),
                ["exp"] = expires.ToUnixTimeSeconds(),
                ["email"] = email
            }));
            var signature = (signer ?? _rsa).SignData(
                Encoding.ASCII.GetBytes($"{header}.{payload}"),
                HashAlgorithmName.SHA256,
                RSASignaturePadding.Pkcs1);
            return $"{header}.{payload}.{Encode(signature)}";
        }

        public void Dispose() => _rsa.Dispose();

        private static string Encode(byte[] value) =>
            Convert.ToBase64String(value).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    /// <summary>A key source over a fixed map, for tests that do not exercise the JWKS fetch.</summary>
    private sealed class StaticApplePublicKeySource(IReadOnlyDictionary<string, string> keys)
        : IApplePublicKeySource
    {
        public Task<string?> FindPublicKeyPemAsync(
            string keyId,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(keys.TryGetValue(keyId, out var pem) ? pem : null);
    }
}
