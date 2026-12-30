using System.Security.Cryptography;

namespace MuscleCuties.UseCases.Features.Caching;

/// <summary>The per-account AES-256 key both encrypted on-device caches share.</summary>
public static class SnapshotCacheKeyMaterial
{
    public const int KeySizeBytes = 32;

    public static async Task<byte[]> GetOrCreateAsync(
        ISnapshotCacheKeyStore keyStore,
        string invalidLengthMessage,
        CancellationToken cancellationToken)
    {
        var key = await keyStore.ReadAsync(cancellationToken).ConfigureAwait(false);
        if (key is { Length: KeySizeBytes })
            return key;
        if (key is not null)
            throw new CryptographicException(invalidLengthMessage);

        key = RandomNumberGenerator.GetBytes(KeySizeBytes);
        await keyStore.WriteAsync(key, cancellationToken).ConfigureAwait(false);
        return key;
    }
}
