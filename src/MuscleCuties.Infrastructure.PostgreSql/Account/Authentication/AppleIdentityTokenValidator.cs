using System.Diagnostics;
using System.Text;

namespace MuscleCuties.Infrastructure.PostgreSql.Account.Authentication;

/// <summary>What a verified Apple identity token asserts: the subject, the email when Apple released one, and whether that email is private.</summary>
public sealed record AppleVerifiedIdentity(string AppleUserId, string? Email);

/// <summary>The verification answer: the outcome, and the identity only when the token was accepted.</summary>
public sealed record AppleIdentityValidationResult(
    AppleIdentityValidationOutcome Outcome,
    AppleVerifiedIdentity? Identity = null)
{
    /// <summary>True when the token proved an identity.</summary>
    public bool IsValid => Outcome == AppleIdentityValidationOutcome.Valid && Identity is not null;
}

/// <summary>Why a token was rejected, kept as distinct values so the API can answer invalid-token separately from expired.</summary>
public enum AppleIdentityValidationOutcome
{
    Valid,
    MissingToken,
    MissingConfiguration,
    InvalidFormat,
    UnsupportedAlgorithm,
    UnknownKey,
    InvalidSignature,
    WrongIssuer,
    WrongAudience,
    MissingSubject,
    InvalidNonce,
    Expired,
    InvalidIssuedAt,
    LifetimeTooLong
}

/// <summary>
/// Verifies a Sign in with Apple identity token against Apple's published keys and the
/// server-issued nonce challenge. Kept separate from the database-backed authentication
/// use case so the token contract can be tested without Postgres.
/// </summary>
public sealed class AppleIdentityTokenValidator(
    string appleAudience,
    IApplePublicKeySource applePublicKeySource,
    TimeProvider timeProvider)
{
    private const int MaximumIdentityTokenCharacters = 16_384;
    private const int MinimumRsaKeyBits = 2_048;
    // Apple Sign in with Apple issues iOS identityToken JWTs with a 24-hour (86,400 s) exp-iat window.
    // Replay protection is independently bounded to 5 minutes by the single-use server nonce challenge.
    private const long MaximumIdentityLifetimeSeconds = 86_400;
    private const long AllowedIssueTimeFutureSeconds = 60;
    private const string AppleIssuer = "https://appleid.apple.com";

    /// <summary>The stable code the API returns for a rejected token, so each failure has its own message.</summary>
    public static string FailureCode(AppleIdentityValidationOutcome outcome) => outcome switch
    {
        AppleIdentityValidationOutcome.Expired => "appleTokenExpired",
        AppleIdentityValidationOutcome.WrongAudience => "appleWrongAudience",
        AppleIdentityValidationOutcome.InvalidSignature => "appleInvalidSignature",
        AppleIdentityValidationOutcome.UnknownKey => "appleUnknownKey",
        AppleIdentityValidationOutcome.WrongIssuer => "appleWrongIssuer",
        AppleIdentityValidationOutcome.InvalidNonce => "appleInvalidNonce",
        AppleIdentityValidationOutcome.MissingConfiguration => "appleNotConfigured",
        _ => "appleInvalidToken"
    };

    /// <summary>Validates an Apple identity token and returns the outcome with the subject it proves.</summary>
    public Task<AppleIdentityValidationResult> ValidateAsync(
        string? token, string? nonce, CancellationToken cancellationToken = default) =>
        ValidateCoreAsync(token, nonce, requireNonce: true, cancellationToken);

    /// <summary>Validates a token received directly from Apple's refresh-grant response, which has no new nonce.</summary>
    internal Task<AppleIdentityValidationResult> ValidateRefreshGrantTokenAsync(
        string? token, CancellationToken cancellationToken = default) =>
        ValidateCoreAsync(token, null, requireNonce: false, cancellationToken);

    private async Task<AppleIdentityValidationResult> ValidateCoreAsync(
        string? token, string? nonce, bool requireNonce, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(token) || token.Length > MaximumIdentityTokenCharacters ||
            (requireNonce && string.IsNullOrWhiteSpace(nonce)))
            return new(AppleIdentityValidationOutcome.MissingToken);
        if (string.IsNullOrWhiteSpace(appleAudience))
            return new(AppleIdentityValidationOutcome.MissingConfiguration);

        var pieces = token.Split('.');
        if (pieces.Length != 3)
            return new(AppleIdentityValidationOutcome.InvalidFormat);

        try
        {
            using var headerDoc = JsonDocument.Parse(Decode(pieces[0]));
            var header = headerDoc.RootElement;
            if (!header.TryGetProperty("alg", out var alg) || alg.GetString() != "RS256")
                return new(AppleIdentityValidationOutcome.UnsupportedAlgorithm);
            if (!header.TryGetProperty("kid", out var kid) || kid.GetString() is not { } keyId ||
                string.IsNullOrWhiteSpace(keyId))
                return new(AppleIdentityValidationOutcome.UnknownKey);

            var publicKeyPem = await applePublicKeySource
                .FindPublicKeyPemAsync(keyId, cancellationToken)
                .ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(publicKeyPem))
                return new(AppleIdentityValidationOutcome.UnknownKey);

            using var rsa = RSA.Create();
            rsa.ImportFromPem(publicKeyPem);
            if (rsa.KeySize < MinimumRsaKeyBits || !rsa.VerifyData(
                    Encoding.ASCII.GetBytes($"{pieces[0]}.{pieces[1]}"), Decode(pieces[2]),
                    HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1))
                return new(AppleIdentityValidationOutcome.InvalidSignature);

            using var claimsDoc = JsonDocument.Parse(Decode(pieces[1]));
            var claims = claimsDoc.RootElement;
            var now = timeProvider.GetUtcNow().ToUnixTimeSeconds();
            if (!ReadString(claims, "iss", out var tokenIssuer) || tokenIssuer != AppleIssuer)
                return new(AppleIdentityValidationOutcome.WrongIssuer);
            if (!ReadString(claims, "aud", out var tokenAudience) || tokenAudience != appleAudience)
                return new(AppleIdentityValidationOutcome.WrongAudience);
            if (!ReadString(claims, "sub", out var appleUserId))
                return new(AppleIdentityValidationOutcome.MissingSubject);
            if (requireNonce && (!ReadString(claims, "nonce", out var tokenNonce) || tokenNonce != Hash(nonce!)))
                return new(AppleIdentityValidationOutcome.InvalidNonce);
            if (!claims.TryGetProperty("exp", out var exp) || !exp.TryGetInt64(out var expiresAt) ||
                expiresAt <= now)
                return new(AppleIdentityValidationOutcome.Expired);
            if (!claims.TryGetProperty("iat", out var iat) || !iat.TryGetInt64(out var issuedAt) ||
                issuedAt > now + AllowedIssueTimeFutureSeconds || expiresAt <= issuedAt)
                return new(AppleIdentityValidationOutcome.InvalidIssuedAt);
            if (expiresAt - issuedAt > MaximumIdentityLifetimeSeconds)
                return new(AppleIdentityValidationOutcome.LifetimeTooLong);

            var email = ReadString(claims, "email", out var tokenEmail) ? tokenEmail : null;
            return new(
                AppleIdentityValidationOutcome.Valid,
                new AppleVerifiedIdentity(appleUserId, email));
        }
        catch (Exception exception) when (exception is FormatException or JsonException or
                                             CryptographicException or ArgumentException)
        {
            Trace.WriteLine($"AppleIdentityTokenValidator: token validation failed ({exception.GetType().Name}).");
            return new(AppleIdentityValidationOutcome.InvalidFormat);
        }
    }

    /// <summary>SHA-256 hash of a value, hex encoded, so a token subject is stored without the raw value.</summary>
    public static string Hash(string value) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant();

    /// <summary>Reads a required string claim, answering false rather than throwing when the claim is missing or not a string.</summary>
    private static bool ReadString(JsonElement element, string name, out string value)
    {
        value = string.Empty;
        if (!element.TryGetProperty(name, out var property) || property.ValueKind != JsonValueKind.String)
            return false;
        value = property.GetString() ?? string.Empty;
        return value.Length > 0;
    }

    /// <summary>Decodes a base64url segment of the token.</summary>
    private static byte[] Decode(string value) =>
        Convert.FromBase64String(value.Replace('-', '+').Replace('_', '/')
            .PadRight((value.Length + 3) / 4 * 4, '='));
}
