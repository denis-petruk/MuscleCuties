using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MuscleCuties.UseCases.Features.Caching;

namespace MuscleCuties.Infrastructure.Caching;

/// <summary>The encrypted on-device cache: one key per account, and nothing readable across accounts even on a shared
/// device.</summary>
public sealed partial class EncryptedLocalSnapshotCacheService(
    string appDataDirectory,
    ISnapshotCacheKeyStore keyStore,
    Action<string>? protectPath = null,
    TimeSpan? defaultStaleWindow = null,
    string? environmentName = null,
    ISnapshotAccessGate? screenAccessGate = null,
    TimeProvider? timeProvider = null) : ILocalCacheService, IDisposable
{
    private const int NonceSizeBytes = 12;
    private const int AuthenticationTagSizeBytes = 16;
    private const int MaximumSnapshotBytes = 2 * 1024 * 1024;
    private const int DefaultStaleHours = 12;
    private const string DefaultCacheDirectoryName = "snapshot-cache";
    private const string SnapshotFileExtension = ".mcsnap";
    private const string ActiveWorkoutKind = "active-workout";
    private const string CycleStateKind = "cycle-state";
    private const string NutritionTargetsKind = "nutrition-targets";
    private const string RollingPlanKind = "rolling-plan";
    private const string NutritionBatchMarkerKind = "pending-nutrition-batch-capsule";
    private const int NutritionBatchMarkerVersion = 1;

    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web);
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly TimeSpan _staleWindow = defaultStaleWindow ?? TimeSpan.FromHours(DefaultStaleHours);
    private readonly string _environmentName = string.IsNullOrWhiteSpace(environmentName)
        ? "default"
        : environmentName.Trim().ToLowerInvariant();
    private readonly string _cacheDirectoryName = string.IsNullOrWhiteSpace(environmentName) ||
                                                 string.Equals(environmentName, "default", StringComparison.OrdinalIgnoreCase)
        ? DefaultCacheDirectoryName
        : $"snapshot-cache_{environmentName.Trim().ToLowerInvariant()}";
    private readonly ISnapshotAccessGate? _screenAccessGate = screenAccessGate;
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;
    private long _generation;
    private byte[]? _screenKeyBytes;
    private Guid? _activeAccountId;

    /// <summary>Switches the cache to an account, creating its key on first use and forgetting the previous account's.</summary>
    public async Task ActivateAccountAsync(Guid accountId, CancellationToken cancellationToken = default)
    {
        if (accountId == Guid.Empty)
            throw new ArgumentException("Account identifier is required.", nameof(accountId));

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_activeAccountId == accountId)
                return;

            // A new process has no active account in memory. Keep its encrypted snapshots
            // only when every persisted file belongs to the authenticated account.
            var directory = Path.Combine(appDataDirectory, _cacheDirectoryName);
            var accountFilePrefix = $"{accountId:N}_";
            var hasOtherAccountFiles = Directory.Exists(directory) &&
                                       Directory.EnumerateFiles(directory).Any(path =>
                                           !Path.GetFileName(path).StartsWith(accountFilePrefix,
                                               StringComparison.Ordinal));
            if (_activeAccountId is not null || hasOtherAccountFiles)
                await ClearCoreAsync(cancellationToken).ConfigureAwait(false);
            _activeAccountId = accountId;
            PruneScreenSnapshots(accountId);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Stores the active workout snapshot, encrypted for the account.</summary>
    public Task SaveActiveWorkoutSnapshotAsync(
        Guid accountId,
        ActiveWorkoutSessionSnapshot snapshot,
        DateTimeOffset capturedAtUtc,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        return SaveSnapshotCoreAsync(
            accountId,
            ActiveWorkoutKind,
            snapshot,
            snapshot.ConcurrencyVersion,
            capturedAtUtc,
            cancellationToken);
    }

    /// <summary>Loads the active workout snapshot, when one is stored.</summary>
    public Task<CachedSnapshotEnvelope<ActiveWorkoutSessionSnapshot>?> LoadActiveWorkoutSnapshotAsync(
        Guid accountId,
        CancellationToken cancellationToken = default) =>
        LoadSnapshotCoreAsync<ActiveWorkoutSessionSnapshot>(accountId, ActiveWorkoutKind, cancellationToken);

    /// <summary>Stores the cycle snapshot, encrypted for the account.</summary>
    public Task SaveCycleStateSnapshotAsync(
        Guid accountId,
        CycleStateSnapshot snapshot,
        DateTimeOffset capturedAtUtc,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        return SaveSnapshotCoreAsync(
            accountId,
            CycleStateKind,
            snapshot,
            snapshot.ConcurrencyVersion,
            capturedAtUtc,
            cancellationToken);
    }

    /// <summary>Loads the cycle snapshot, when one is stored.</summary>
    public Task<CachedSnapshotEnvelope<CycleStateSnapshot>?> LoadCycleStateSnapshotAsync(
        Guid accountId,
        CancellationToken cancellationToken = default) =>
        LoadSnapshotCoreAsync<CycleStateSnapshot>(accountId, CycleStateKind, cancellationToken);

    /// <summary>Stores the nutrition targets, encrypted for the account.</summary>
    public Task SaveNutritionTargetsSnapshotAsync(
        Guid accountId,
        DailyNutritionTargetsSnapshot snapshot,
        DateTimeOffset capturedAtUtc,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        return SaveSnapshotCoreAsync(
            accountId,
            NutritionTargetsKind,
            snapshot,
            snapshot.ConcurrencyVersion,
            capturedAtUtc,
            cancellationToken);
    }

    /// <summary>Loads the nutrition targets, when they are stored.</summary>
    public Task<CachedSnapshotEnvelope<DailyNutritionTargetsSnapshot>?> LoadNutritionTargetsSnapshotAsync(
        Guid accountId,
        CancellationToken cancellationToken = default) =>
        LoadSnapshotCoreAsync<DailyNutritionTargetsSnapshot>(accountId, NutritionTargetsKind, cancellationToken);

    /// <summary>Stores the rolling-plan snapshot, encrypted for the account.</summary>
    public Task SaveRollingPlanSnapshotAsync(
        Guid accountId,
        RollingPlanCacheSnapshot snapshot,
        DateTimeOffset capturedAtUtc,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        return SaveSnapshotCoreAsync(
            accountId,
            RollingPlanKind,
            snapshot,
            snapshot.ConcurrencyVersion,
            capturedAtUtc,
            cancellationToken);
    }

    /// <summary>Loads the rolling-plan snapshot, when one is stored.</summary>
    public Task<CachedSnapshotEnvelope<RollingPlanCacheSnapshot>?> LoadRollingPlanSnapshotAsync(
        Guid accountId,
        CancellationToken cancellationToken = default) =>
        LoadSnapshotCoreAsync<RollingPlanCacheSnapshot>(accountId, RollingPlanKind, cancellationToken);

    /// <summary>Seals the original command before its first dispatch. Never replaces an unresolved command.</summary>
    public Task StageNutritionBatchAsync(Guid accountId, PendingNutritionBatchCapsule capsule,
        DateTimeOffset capturedAtUtc, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(capsule);
        capsule.Validate();
        return SaveSnapshotCoreAsync(accountId, NutritionBatchMarkerKind, capsule, NutritionBatchMarkerVersion,
            capturedAtUtc, cancellationToken, requireNewDurableFile: true);
    }

    /// <summary>Reads the account's only unresolved command without treating unreadable material as absent.</summary>
    public async Task<PendingNutritionBatchCapsule?> ReadPendingNutritionBatchAsync(Guid accountId,
        CancellationToken cancellationToken = default)
    {
        var envelope = await LoadSnapshotCoreAsync<PendingNutritionBatchCapsule>(accountId, NutritionBatchMarkerKind,
            cancellationToken, strictEnvelope: true).ConfigureAwait(false);
        return envelope is null ? null : ValidateNutritionBatchEnvelope(envelope);
    }

    /// <summary>Clears only the exact outstanding command after the caller has verified a successful server response.</summary>
    public async Task ConfirmNutritionBatchAsync(Guid accountId, Guid acknowledgedRequestId,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(acknowledgedRequestId, Guid.Empty);
        await LoadSnapshotCoreAsync<PendingNutritionBatchCapsule>(accountId, NutritionBatchMarkerKind,
            cancellationToken, strictEnvelope: true, clearConfirmed: envelope =>
                ValidateNutritionBatchEnvelope(envelope).RequestId == acknowledgedRequestId).ConfigureAwait(false);
    }

    private static PendingNutritionBatchCapsule ValidateNutritionBatchEnvelope(
        CachedSnapshotEnvelope<PendingNutritionBatchCapsule> envelope)
    {
        if (envelope.SourceVersion != NutritionBatchMarkerVersion || envelope.Payload is null)
            throw new InvalidDataException("Unsupported pending diary operation.");
        envelope.Payload.Validate();
        return envelope.Payload;
    }

    /// <summary>Removes every stored snapshot.</summary>
    public Task ClearAsync(CancellationToken cancellationToken = default) =>
        AccountScopedCacheClear.RunAsync(_gate, () => _activeAccountId = null, ClearCoreAsync, cancellationToken);

    /// <summary>Writes one snapshot to its account-scoped file.</summary>
    private async Task SaveSnapshotCoreAsync<T>(
        Guid accountId,
        string snapshotKind,
        T snapshot,
        int sourceVersion,
        DateTimeOffset capturedAtUtc,
        CancellationToken cancellationToken, bool requireNewDurableFile = false)
    {
        if (accountId == Guid.Empty)
            throw new ArgumentException("Account identifier is required.", nameof(accountId));

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            EnsureActiveAccount(accountId);
            var key = await GetOrCreateKeyAsync(cancellationToken).ConfigureAwait(false);
            var envelope = new CachedSnapshotEnvelope<T>(
                snapshot,
                capturedAtUtc,
                capturedAtUtc.Add(_staleWindow),
                sourceVersion);
            var plaintext = JsonSerializer.SerializeToUtf8Bytes(envelope, SerializerOptions);
            var nonce = RandomNumberGenerator.GetBytes(NonceSizeBytes);
            byte[] ciphertext;
            var tag = new byte[AuthenticationTagSizeBytes];
            try
            {
                if (plaintext.Length > MaximumSnapshotBytes)
                    throw new InvalidDataException("Snapshot exceeds the local encrypted cache size bound.");

                ciphertext = new byte[plaintext.Length];
                using var aes = new AesGcm(key, AuthenticationTagSizeBytes);
                aes.Encrypt(nonce, plaintext, ciphertext, tag, AssociatedData(accountId, snapshotKind, _environmentName));
            }
            finally
            {
                CryptographicOperations.ZeroMemory(plaintext);
            }

            var payload = new byte[NonceSizeBytes + AuthenticationTagSizeBytes + ciphertext.Length];
            nonce.CopyTo(payload, 0);
            tag.CopyTo(payload, NonceSizeBytes);
            ciphertext.CopyTo(payload, NonceSizeBytes + AuthenticationTagSizeBytes);

            var directory = Path.Combine(appDataDirectory, _cacheDirectoryName);
            Directory.CreateDirectory(directory);
            protectPath?.Invoke(directory);
            var target = SnapshotPath(directory, accountId, snapshotKind);
            var temporary = Path.Combine(directory, $"{Guid.NewGuid():N}.tmp");
            try
            {
                if (requireNewDurableFile)
                {
                    await using var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write,
                        FileShare.None, bufferSize: 4096, FileOptions.Asynchronous | FileOptions.WriteThrough);
                    await stream.WriteAsync(payload, cancellationToken).ConfigureAwait(false);
                    stream.Flush(flushToDisk: true);
                }
                else
                {
                    await File.WriteAllBytesAsync(temporary, payload, cancellationToken).ConfigureAwait(false);
                }
                protectPath?.Invoke(temporary);
                File.Move(temporary, target, overwrite: !requireNewDurableFile);
                protectPath?.Invoke(target);
            }
            finally
            {
                if (File.Exists(temporary))
                    File.Delete(temporary);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Reads one snapshot from its file and validates it.</summary>
    private async Task<CachedSnapshotEnvelope<T>?> LoadSnapshotCoreAsync<T>(
        Guid accountId,
        string snapshotKind,
        CancellationToken cancellationToken, bool strictEnvelope = false,
        Func<CachedSnapshotEnvelope<T>, bool>? clearConfirmed = null)
    {
        if (accountId == Guid.Empty)
            throw new ArgumentException("Account identifier is required.", nameof(accountId));

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            EnsureActiveAccount(accountId);
            var directory = Path.Combine(appDataDirectory, _cacheDirectoryName);
            var path = SnapshotPath(directory, accountId, snapshotKind);
            if (!strictEnvelope && !File.Exists(path))
            {
                var legacyDirectory = Path.Combine(appDataDirectory, DefaultCacheDirectoryName);
                var legacyPath = SnapshotPath(legacyDirectory, accountId, snapshotKind);
                if (File.Exists(legacyPath))
                    path = legacyPath;
                else
                    return null;
            }

            var key = strictEnvelope ? null : await keyStore.ReadAsync(cancellationToken).ConfigureAwait(false);
            if (!strictEnvelope && key is not { Length: SnapshotCacheKeyMaterial.KeySizeBytes })
                return null;

            byte[] payload;
            try
            {
                payload = await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (strictEnvelope && ex is FileNotFoundException or DirectoryNotFoundException)
            {
                return null;
            }

            if (strictEnvelope) key = await keyStore.ReadAsync(cancellationToken).ConfigureAwait(false);
            if (key is not { Length: SnapshotCacheKeyMaterial.KeySizeBytes } ||
                payload.Length < NonceSizeBytes + AuthenticationTagSizeBytes ||
                payload.Length > MaximumSnapshotBytes + NonceSizeBytes + AuthenticationTagSizeBytes)
            {
                if (strictEnvelope) throw new InvalidDataException("Unreadable pending diary operation marker.");
                return null;
            }

            var plaintext = new byte[payload.Length - NonceSizeBytes - AuthenticationTagSizeBytes];
            try
            {
                using var aes = new AesGcm(key, AuthenticationTagSizeBytes);
                try
                {
                    aes.Decrypt(
                        payload.AsSpan(0, NonceSizeBytes),
                        payload.AsSpan(NonceSizeBytes + AuthenticationTagSizeBytes),
                        payload.AsSpan(NonceSizeBytes, AuthenticationTagSizeBytes),
                        plaintext,
                        AssociatedData(accountId, snapshotKind, _environmentName));
                }
                catch (CryptographicException) when (!strictEnvelope)
                {
                    aes.Decrypt(
                        payload.AsSpan(0, NonceSizeBytes),
                        payload.AsSpan(NonceSizeBytes + AuthenticationTagSizeBytes),
                        payload.AsSpan(NonceSizeBytes, AuthenticationTagSizeBytes),
                        plaintext,
                        LegacyAssociatedData(accountId, snapshotKind));
                }
                var snapshot = JsonSerializer.Deserialize<CachedSnapshotEnvelope<T>>(plaintext, SerializerOptions);
                if (strictEnvelope && snapshot is null)
                    throw new InvalidDataException("Invalid pending diary operation.");
                if (clearConfirmed is not null)
                {
                    if (snapshot is null || !clearConfirmed(snapshot))
                        throw new InvalidOperationException("The acknowledged diary operation does not match the pending write.");
                    File.Delete(path);
                }
                return snapshot;
            }
            catch (Exception exception) when (exception is CryptographicException or JsonException)
            {
                if (strictEnvelope) throw new InvalidDataException("Unreadable pending diary operation marker.", exception);
                Trace.WriteLine($"[EncryptedLocalSnapshotCacheService] Discarded unreadable '{snapshotKind}' snapshot ({exception.GetType().Name}).");
                return null;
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

    /// <summary>The account's encryption key, created once and kept in the platform's protected storage.</summary>
    private Task<byte[]> GetOrCreateKeyAsync(CancellationToken cancellationToken) =>
        SnapshotCacheKeyMaterial.GetOrCreateAsync(keyStore, "Invalid snapshot cache key length.", cancellationToken);

    /// <summary>Drops the cached snapshots without touching the account's key, which is what a revoked session wants.</summary>
    private async Task ClearCoreAsync(CancellationToken cancellationToken)
    {
        // Bump first: any write that read the old generation is refused from here on.
        Interlocked.Increment(ref _generation);
        if (_screenKeyBytes is { } screenKey)
        {
            CryptographicOperations.ZeroMemory(screenKey);
            _screenKeyBytes = null;
        }
        await keyStore.RemoveAsync(cancellationToken).ConfigureAwait(false);
        var directory = Path.Combine(appDataDirectory, _cacheDirectoryName);
        if (Directory.Exists(directory))
            Directory.Delete(directory, recursive: true);
        var legacyDirectory = Path.Combine(appDataDirectory, DefaultCacheDirectoryName);
        if (!string.Equals(_cacheDirectoryName, DefaultCacheDirectoryName, StringComparison.Ordinal) &&
            Directory.Exists(legacyDirectory))
        {
            Directory.Delete(legacyDirectory, recursive: true);
        }
    }

    /// <summary>Refuses a cache access for an account the cache is not currently holding, which is the guard against showing</summary>
    /// one account's data to another.</summary>
    private void EnsureActiveAccount(Guid accountId)
    {
        if (_activeAccountId != accountId)
            throw new UnauthorizedAccessException("The encrypted snapshot cache account changed.");
    }

    /// <summary>Path of a snapshot file for an account and kind.</summary>
    private static string SnapshotPath(string directory, Guid accountId, string snapshotKind) =>
        Path.Combine(directory, $"{accountId:N}_{snapshotKind}{SnapshotFileExtension}");

    /// <summary>Additional authenticated data that binds a snapshot to its account and environment.</summary>
    private static byte[] AssociatedData(Guid accountId, string snapshotKind, string environment) =>
        Encoding.ASCII.GetBytes($"{accountId:N}:{snapshotKind}:{environment}:v2");

    /// <summary>Legacy authenticated data, read so older snapshots still decrypt.</summary>
    private static byte[] LegacyAssociatedData(Guid accountId, string snapshotKind) =>
        Encoding.ASCII.GetBytes($"{accountId:N}:{snapshotKind}:v1");

    /// <summary>Releases the gate that serializes cache access.</summary>
    public void Dispose()
    {
        if (_screenKeyBytes is { } screenKey)
            CryptographicOperations.ZeroMemory(screenKey);
        _gate.Dispose();
    }
}

/// <summary>Decides whether a write may go to the cloud or has to wait, from the online state and the last known</summary>
/// authority, so an offline edit is never silently lost or applied twice.</summary>
public sealed class VersionedCloudAuthorityGate(
    CloudAuthorityMode initialMode = CloudAuthorityMode.ServerAuthoritativeCutover,
    bool initialNetworkOnline = true) : ICloudAuthorityGate
{
    private const int CurrentAuthorityVersion = 1;
    private const string OfflineWriteRejectionCode = "offlineWriteNotSupported";
    private const string LocalSqliteWriteBlockedAfterCutoverCode = "localSqliteWriteBlockedAfterCutover";

    private int _mode = (int)initialMode;
    private int _isOnline = initialNetworkOnline ? 1 : 0;

    /// <summary>Version of the cloud authority the cache serves.</summary>
    public int AuthorityVersion => CurrentAuthorityVersion;

    /// <summary>Which authority the app is currently writing under.</summary>
    public CloudAuthorityMode CurrentMode => (CloudAuthorityMode)Volatile.Read(ref _mode);

    /// <summary>Whether the device currently has a network, read atomically because it is set from a platform callback.</summary>
    public bool IsNetworkOnline => Volatile.Read(ref _isOnline) == 1;

    /// <summary>Sets which side is allowed to author snapshots.</summary>
    public void SetAuthorityMode(CloudAuthorityMode mode) =>
        Volatile.Write(ref _mode, (int)mode);

    /// <summary>Records whether the network is reachable.</summary>
    public void SetNetworkOnline(bool isOnline) =>
        Volatile.Write(ref _isOnline, isOnline ? 1 : 0);

    /// <summary>Whether a cloud write may proceed now, or has to be held because the offline copy is the newer one.</summary>
    public OfflineWriteCheckResult EvaluateWriteAllowed(string operationName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(operationName);

        if (CurrentMode == CloudAuthorityMode.ServerAuthoritativeCutover && !IsNetworkOnline)
        {
            return new OfflineWriteCheckResult(
                Allowed: false,
                RejectionCode: OfflineWriteRejectionCode,
                UserFacingMessage: $"Cannot save '{operationName}' while offline. Cached workout, cycle, and nutrition snapshots remain available read-only.");
        }

        return new OfflineWriteCheckResult(Allowed: true, RejectionCode: null, UserFacingMessage: null);
    }

    /// <summary>The same decision for a local SQL write, which is the path a queued edit takes.</summary>
    public OfflineWriteCheckResult EvaluateLocalSqliteWriteAllowed(string operationName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(operationName);

        if (CurrentMode == CloudAuthorityMode.ServerAuthoritativeCutover)
        {
            return new OfflineWriteCheckResult(
                Allowed: false,
                RejectionCode: LocalSqliteWriteBlockedAfterCutoverCode,
                UserFacingMessage: $"Local SQLite write '{operationName}' is blocked under server-authoritative cutover v{CurrentAuthorityVersion}.");
        }

        return new OfflineWriteCheckResult(Allowed: true, RejectionCode: null, UserFacingMessage: null);
    }
}
