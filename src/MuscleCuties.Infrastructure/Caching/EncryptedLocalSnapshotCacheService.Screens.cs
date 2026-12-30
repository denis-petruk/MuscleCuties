using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MuscleCuties.UseCases.Features.Caching;

namespace MuscleCuties.Infrastructure.Caching;

/// <summary>Generic screen snapshots. Same file format, key, protection and wipe as the typed snapshots above, with
/// the screen, day, culture and schema version bound into the authenticated data.</summary>
public sealed partial class EncryptedLocalSnapshotCacheService
{
    private const int ScreenNonceSizeBytes = 12;
    private const int ScreenTagSizeBytes = 16;
    private const string ScreenFileInfix = "_screen.";
    private const string NoneText = "none";

    /// <summary>Number of wipes so far. Read it before starting a fetch and pass it to the save.</summary>
    public long SnapshotGeneration => Volatile.Read(ref _generation);

    /// <summary>
    /// Reads a screen payload for the active account. Never throws. Returns null, and deletes the file when it is
    /// damaged, foreign or from another schema version.
    /// </summary>
    public async Task<CachedSnapshotEnvelope<T>?> LoadScreenSnapshotAsync<T>(
        Guid accountId,
        ScreenSnapshotKey key,
        CancellationToken cancellationToken = default) where T : class
    {
        try
        {
            if (accountId == Guid.Empty || !key.IsValid)
                return null;

            // Stale-day guard: a day-bound screen only ever reads its own day, so yesterday's totals never come back
            // as today's.
            if (key.LocalDate is { } day && day != TodayLocal())
                return null;

            // Fail closed: without a gate that says the owner has passed the lock, nothing is shown.
            if (_screenAccessGate is null ||
                !await _screenAccessGate.IsUnlockedAsync(accountId, cancellationToken).ConfigureAwait(false))
                return null;

            // First read of a new process: the stored session has just been confirmed as this account's, so its saved
            // copies open now instead of after the first network call. After any wipe only a sign-in activates again.
            if (_activeAccountId is null && SnapshotGeneration == 0)
                await ActivateAccountAsync(accountId, cancellationToken).ConfigureAwait(false);

            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (_activeAccountId != accountId)
                    return null;

                var directory = Path.Combine(appDataDirectory, _cacheDirectoryName);
                var path = ScreenPath(directory, accountId, key);
                if (!File.Exists(path))
                    return null;

                var keyBytes = await ReadScreenKeyAsync(cancellationToken).ConfigureAwait(false);
                if (keyBytes is null)
                    return null;

                return ReadScreenFile<T>(path, accountId, key, keyBytes);
            }
            finally
            {
                _gate.Release();
            }
        }
        catch (Exception exception)
        {
            Trace.WriteLine($"[EncryptedLocalSnapshotCacheService] Screen read skipped ({exception.GetType().Name}).");
            return null;
        }
    }

    /// <summary>
    /// Deletes one stored screen copy for the active account. Never throws.
    /// </summary>
    public async Task<bool> RemoveScreenSnapshotAsync(
        Guid accountId,
        ScreenSnapshotKey key,
        CancellationToken cancellationToken = default)
    {
        try
        {
            if (accountId == Guid.Empty || !key.IsValid)
                return false;

            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (_activeAccountId != accountId)
                    return false;

                var directory = Path.Combine(appDataDirectory, _cacheDirectoryName);
                var path = ScreenPath(directory, accountId, key);
                if (!File.Exists(path))
                    return false;

                File.Delete(path);
                return true;
            }
            finally
            {
                _gate.Release();
            }
        }
        catch (Exception exception)
        {
            Trace.WriteLine($"[EncryptedLocalSnapshotCacheService] Screen remove skipped ({exception.GetType().Name}).");
            return false;
        }
    }

    /// <summary>
    /// Writes a screen payload. Returns false and writes nothing when the account is not active, the generation moved
    /// (a wipe happened), the key is invalid, or the payload is over the bound. Never throws.
    /// </summary>
    public async Task<bool> SaveScreenSnapshotAsync<T>(
        Guid accountId,
        ScreenSnapshotKey key,
        T payload,
        DateTimeOffset capturedAtUtc,
        long expectedGeneration,
        CancellationToken cancellationToken = default) where T : class
    {
        try
        {
            if (accountId == Guid.Empty || payload is null || !key.IsValid)
                return false;

            // A day outside the kept window is never written, so it cannot be shown later.
            if (key.LocalDate is { } day && day < TodayLocal().AddDays(-ScreenSnapshotPolicy.KeptDayBoundDays))
                return false;

            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (_activeAccountId != accountId || expectedGeneration != _generation)
                    return false;

                var keyBytes = await GetOrCreateScreenKeyAsync(cancellationToken).ConfigureAwait(false);
                var record = new ScreenSnapshotRecord<T>(
                    key.Screen,
                    DayText(key),
                    key.NormalizedCulture,
                    key.SchemaVersion,
                    capturedAtUtc,
                    payload);
                var plaintext = JsonSerializer.SerializeToUtf8Bytes(record, SerializerOptions);
                try
                {
                    if (plaintext.Length > ScreenSnapshotPolicy.MaximumPayloadBytes)
                        return false;

                    var nonce = RandomNumberGenerator.GetBytes(ScreenNonceSizeBytes);
                    var tag = new byte[ScreenTagSizeBytes];
                    var ciphertext = new byte[plaintext.Length];
                    using (var aes = new AesGcm(keyBytes, ScreenTagSizeBytes))
                    {
                        aes.Encrypt(nonce, plaintext, ciphertext, tag, ScreenAssociatedData(accountId, key, _environmentName));
                    }

                    var blob = new byte[ScreenNonceSizeBytes + ScreenTagSizeBytes + ciphertext.Length];
                    nonce.CopyTo(blob, 0);
                    tag.CopyTo(blob, ScreenNonceSizeBytes);
                    ciphertext.CopyTo(blob, ScreenNonceSizeBytes + ScreenTagSizeBytes);

                    var directory = Path.Combine(appDataDirectory, _cacheDirectoryName);
                    Directory.CreateDirectory(directory);
                    protectPath?.Invoke(directory);
                    var target = ScreenPath(directory, accountId, key);
                    var temporary = Path.Combine(directory, $"{Guid.NewGuid():N}.tmp");
                    try
                    {
                        await File.WriteAllBytesAsync(temporary, blob, cancellationToken).ConfigureAwait(false);
                        protectPath?.Invoke(temporary);
                        File.Move(temporary, target, overwrite: true);
                        protectPath?.Invoke(target);
                    }
                    finally
                    {
                        if (File.Exists(temporary))
                            File.Delete(temporary);
                    }

                    PruneScreenFiles(directory, accountId);
                    return true;
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(plaintext);
                }
            }
            finally
            {
                _gate.Release();
            }
        }
        catch (Exception exception)
        {
            Trace.WriteLine($"[EncryptedLocalSnapshotCacheService] Screen write skipped ({exception.GetType().Name}).");
            return false;
        }
    }

    /// <summary>Reads one screen file under the gate. Deletes it when it cannot be decrypted, parsed or matched.</summary>
    private CachedSnapshotEnvelope<T>? ReadScreenFile<T>(string path, Guid accountId, ScreenSnapshotKey key, byte[] keyBytes)
        where T : class
    {
        byte[] blob;
        try
        {
            blob = File.ReadAllBytes(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }

        var ciphertextLength = blob.Length - ScreenNonceSizeBytes - ScreenTagSizeBytes;
        if (ciphertextLength < 1 || ciphertextLength > ScreenSnapshotPolicy.MaximumPayloadBytes)
        {
            DiscardScreenFile(path, "size");
            return null;
        }

        var plaintext = new byte[ciphertextLength];
        try
        {
            using (var aes = new AesGcm(keyBytes, ScreenTagSizeBytes))
            {
                // Wrong account, screen, day, culture, schema version or environment all fail here.
                aes.Decrypt(
                    blob.AsSpan(0, ScreenNonceSizeBytes),
                    blob.AsSpan(ScreenNonceSizeBytes + ScreenTagSizeBytes),
                    blob.AsSpan(ScreenNonceSizeBytes, ScreenTagSizeBytes),
                    plaintext,
                    ScreenAssociatedData(accountId, key, _environmentName));
            }

            var record = JsonSerializer.Deserialize<ScreenSnapshotRecord<T>>(plaintext, SerializerOptions);
            if (record is null || record.Payload is null ||
                record.Screen != key.Screen ||
                record.LocalDate != DayText(key) ||
                record.Culture != key.NormalizedCulture ||
                record.SchemaVersion != key.SchemaVersion)
            {
                DiscardScreenFile(path, "identity");
                return null;
            }

            var now = _timeProvider.GetUtcNow();
            if (record.CapturedAtUtc < now - ScreenSnapshotPolicy.MaximumAge ||
                record.CapturedAtUtc > now + TimeSpan.FromMinutes(5))
            {
                DiscardScreenFile(path, "age");
                return null;
            }

            return new CachedSnapshotEnvelope<T>(
                record.Payload,
                record.CapturedAtUtc,
                record.CapturedAtUtc.Add(ScreenSnapshotPolicy.StaleAfter),
                record.SchemaVersion);
        }
        catch (Exception exception) when (exception is CryptographicException or JsonException or InvalidDataException or NotSupportedException or ArgumentException)
        {
            DiscardScreenFile(path, exception.GetType().Name);
            return null;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plaintext);
        }
    }

    private void DiscardScreenFile(string path, string reason)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Nothing else can be done; the file stays unreadable and is removed on the next wipe or prune.
        }

        Trace.WriteLine($"[EncryptedLocalSnapshotCacheService] Discarded screen snapshot ({reason}).");
    }

    /// <summary>Deletes screen files from other days beyond the kept window, files past the age limit, and the oldest
    /// files above the total size bound. Runs under the gate.</summary>
    private void PruneScreenFiles(string directory, Guid accountId)
    {
        var today = TodayLocal();
        var now = _timeProvider.GetUtcNow();
        var files = new DirectoryInfo(directory)
            .EnumerateFiles($"{accountId:N}{ScreenFileInfix}*{SnapshotFileExtension}")
            .ToList();

        var kept = new List<FileInfo>(files.Count);
        foreach (var file in files)
        {
            // Name: <account>_screen.<screen>.<yyyy-MM-dd|none>.<culture|none>.mcsnap
            var parts = file.Name.Split('.');
            var expiredDay = parts.Length == 5 &&
                             DateOnly.TryParseExact(parts[2], "yyyy-MM-dd", CultureInfo.InvariantCulture,
                                 DateTimeStyles.None, out var fileDay) &&
                             fileDay < today.AddDays(-ScreenSnapshotPolicy.KeptDayBoundDays);
            var tooOld = now - file.LastWriteTimeUtc > ScreenSnapshotPolicy.MaximumAge;
            if (expiredDay || tooOld)
            {
                TryDelete(file);
                continue;
            }

            kept.Add(file);
        }

        long total = 0;
        foreach (var file in kept.OrderByDescending(file => file.LastWriteTimeUtc))
        {
            total += file.Length;
            if (total > ScreenSnapshotPolicy.MaximumTotalBytes)
                TryDelete(file);
        }
    }

    private void PruneScreenSnapshots(Guid accountId)
    {
        try
        {
            var directory = Path.Combine(appDataDirectory, _cacheDirectoryName);
            if (Directory.Exists(directory))
                PruneScreenFiles(directory, accountId);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Trace.WriteLine($"[EncryptedLocalSnapshotCacheService] Screen prune skipped ({exception.GetType().Name}).");
        }
    }

    private static void TryDelete(FileInfo file)
    {
        try
        {
            file.Delete();
        }
        catch (IOException)
        {
            // Pruning is best effort; the next save retries.
        }
    }

    /// <summary>The key for screen payloads, kept in memory while its account is active.</summary>
    private async Task<byte[]> GetOrCreateScreenKeyAsync(CancellationToken cancellationToken)
    {
        if (_screenKeyBytes is { } cached)
            return cached;

        var created = await SnapshotCacheKeyMaterial
            .GetOrCreateAsync(keyStore, "Invalid snapshot cache key length.", cancellationToken)
            .ConfigureAwait(false);
        _screenKeyBytes = created;
        return created;
    }

    private async Task<byte[]?> ReadScreenKeyAsync(CancellationToken cancellationToken)
    {
        if (_screenKeyBytes is { } cached)
            return cached;

        var stored = await keyStore.ReadAsync(cancellationToken).ConfigureAwait(false);
        if (stored is not { Length: SnapshotCacheKeyMaterial.KeySizeBytes })
            return null;

        _screenKeyBytes = stored;
        return stored;
    }

    private DateOnly TodayLocal() => DateOnly.FromDateTime(_timeProvider.GetLocalNow().DateTime);

    private static string? DayText(ScreenSnapshotKey key) =>
        key.LocalDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static string ScreenPath(string directory, Guid accountId, ScreenSnapshotKey key) =>
        Path.Combine(directory,
            $"{accountId:N}{ScreenFileInfix}{key.Screen}.{DayText(key) ?? NoneText}.{key.NormalizedCulture ?? NoneText}{SnapshotFileExtension}");

    /// <summary>Binds a screen payload to its account, screen, day, culture, schema version and environment.</summary>
    private static byte[] ScreenAssociatedData(Guid accountId, ScreenSnapshotKey key, string environment) =>
        Encoding.ASCII.GetBytes(
            $"{accountId:N}:screen:{key.Screen}:{DayText(key) ?? NoneText}:{key.NormalizedCulture ?? NoneText}:{key.SchemaVersion}:{environment}:v3");

    /// <summary>Serialized form of one screen payload. The metadata is repeated inside the ciphertext so a file cannot
    /// be read back under a different key.</summary>
    private sealed record ScreenSnapshotRecord<T>(
        string Screen,
        string? LocalDate,
        string? Culture,
        int SchemaVersion,
        DateTimeOffset CapturedAtUtc,
        T Payload) where T : class;
}
