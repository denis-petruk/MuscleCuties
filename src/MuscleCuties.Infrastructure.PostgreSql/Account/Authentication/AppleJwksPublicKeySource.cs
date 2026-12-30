using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace MuscleCuties.Infrastructure.PostgreSql.Account.Authentication;

/// <summary>Resolves the RSA public key Apple signed an identity token with, by its key id.</summary>
public interface IApplePublicKeySource
{
    /// <summary>The public key in PEM form, or null when Apple does not publish that key id.</summary>
    Task<string?> FindPublicKeyPemAsync(string keyId, CancellationToken cancellationToken = default);
}

/// <summary>
/// Fetches Apple's published signing keys and caches them, so a rotated key is picked up without a deploy.
/// Configured keys are tried first as an offline fallback; they are the same keys Apple publishes, and a
/// configured key that Apple has retired only matters until the next fetch.
/// </summary>
public sealed class AppleJwksPublicKeySource(
    HttpClient httpClient,
    Uri jwksUri,
    IReadOnlyDictionary<string, string> configuredKeys,
    TimeProvider timeProvider) : IApplePublicKeySource, IDisposable
{
    private const int MaximumJwksBytes = 128 * 1024;
    private static readonly TimeSpan CacheLifetime = TimeSpan.FromHours(12);
    private static readonly TimeSpan MinimumRefreshInterval = TimeSpan.FromMinutes(1);
    private readonly SemaphoreSlim refreshGate = new(1, 1);
    private Dictionary<string, string> cachedKeys = new(StringComparer.Ordinal);
    private DateTimeOffset? cachedUntil;
    private DateTimeOffset? lastFetchAttempt;

    /// <summary>Looks the key up in the configured set, then in the cached JWKS, refreshing once when needed.</summary>
    public async Task<string?> FindPublicKeyPemAsync(string keyId, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(keyId))
            return null;
        if (configuredKeys.TryGetValue(keyId, out var configuredKey))
            return configuredKey;

        var now = timeProvider.GetUtcNow();
        if (cachedUntil is { } freshUntil && now < freshUntil &&
            cachedKeys.TryGetValue(keyId, out var cachedKey))
            return cachedKey;

        // An unknown key id means Apple rotated its set: refresh now, unless a refresh just failed.
        if (lastFetchAttempt is { } lastAttempt && now - lastAttempt < MinimumRefreshInterval)
            return cachedKeys.GetValueOrDefault(keyId);

        await refreshGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            now = timeProvider.GetUtcNow();
            if (cachedUntil is { } lockedUntil && now < lockedUntil &&
                cachedKeys.TryGetValue(keyId, out var lockedKey))
                return lockedKey;
            if (lastFetchAttempt is { } lockedAttempt && now - lockedAttempt < MinimumRefreshInterval)
                return cachedKeys.GetValueOrDefault(keyId);

            lastFetchAttempt = now;
            var fetched = await FetchAsync(cancellationToken).ConfigureAwait(false);
            if (fetched is null)
                return cachedKeys.GetValueOrDefault(keyId);

            cachedKeys = fetched;
            cachedUntil = now + CacheLifetime;
            return cachedKeys.GetValueOrDefault(keyId);
        }
        finally
        {
            refreshGate.Release();
        }
    }

    /// <summary>Downloads the JWK set and turns each RSA signing key into PEM; null when the answer is unusable.</summary>
    private async Task<Dictionary<string, string>?> FetchAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, jwksUri);
            using var response = await httpClient
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                .ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                Trace.WriteLine($"[AppleJwksPublicKeySource] JWKS fetch returned HTTP {(int)response.StatusCode}.");
                return null;
            }

            if (response.Content.Headers.ContentLength is > MaximumJwksBytes)
            {
                Trace.WriteLine("[AppleJwksPublicKeySource] JWKS response exceeded maximum allowed size.");
                return null;
            }

            var payload = await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
            if (payload.Length is 0 or > MaximumJwksBytes)
                return null;

            using var document = JsonDocument.Parse(payload);
            if (!document.RootElement.TryGetProperty("keys", out var keys) ||
                keys.ValueKind != JsonValueKind.Array)
                return null;

            var result = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var key in keys.EnumerateArray())
            {
                if (!TryReadRsaKey(key, out var keyId, out var pem))
                    continue;
                result[keyId] = pem;
            }

            return result.Count == 0 ? null : result;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is HttpRequestException or OperationCanceledException or
                                             JsonException or CryptographicException or FormatException)
        {
            Trace.WriteLine($"[AppleJwksPublicKeySource] JWKS fetch failed ({exception.GetType().Name}).");
            return null;
        }
    }

    public void Dispose() => refreshGate.Dispose();

    /// <summary>Reads one JWK entry, accepting only an RSA signing key with a key id and both public numbers.</summary>
    private static bool TryReadRsaKey(JsonElement key, out string keyId, out string pem)
    {
        keyId = string.Empty;
        pem = string.Empty;
        if (key.ValueKind != JsonValueKind.Object)
            return false;
        if (!key.TryGetProperty("kty", out var keyType) || keyType.GetString() != "RSA")
            return false;
        if (key.TryGetProperty("use", out var use) && use.GetString() is not (null or "sig"))
            return false;
        if (!key.TryGetProperty("kid", out var kidElement) || kidElement.GetString() is not { Length: > 0 } kid)
            return false;
        if (!key.TryGetProperty("n", out var modulusElement) || modulusElement.GetString() is not { Length: > 0 } modulus)
            return false;
        if (!key.TryGetProperty("e", out var exponentElement) || exponentElement.GetString() is not { Length: > 0 } exponent)
            return false;

        try
        {
            using var rsa = RSA.Create();
            rsa.ImportParameters(new RSAParameters
            {
                Modulus = DecodeBase64Url(modulus),
                Exponent = DecodeBase64Url(exponent)
            });
            keyId = kid;
            pem = rsa.ExportSubjectPublicKeyInfoPem();
            return true;
        }
        catch (Exception exception) when (exception is CryptographicException or FormatException)
        {
            return false;
        }
    }

    /// <summary>Decodes a base64url value, which JWKs use for their key material.</summary>
    private static byte[] DecodeBase64Url(string value) =>
        Convert.FromBase64String(value.Replace('-', '+').Replace('_', '/')
            .PadRight((value.Length + 3) / 4 * 4, '='));
}
