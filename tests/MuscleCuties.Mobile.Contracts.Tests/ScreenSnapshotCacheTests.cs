using System.Security.Cryptography;
using MuscleCuties.Infrastructure.Caching;
using MuscleCuties.UseCases.Features.Caching;
using Xunit;

namespace MuscleCuties.Mobile.Contracts.Tests;

/// <summary>Generic screen snapshots: isolation, wipe, corruption, versions, day guard, prune, lock, bounds, speed.</summary>
public sealed class ScreenSnapshotCacheTests
{
    private static readonly Guid AccountA = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid AccountB = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly DateOnly Today = new(2026, 12, 22);

    [Fact]
    public async Task SaveThenLoadReturnsThePayloadAndMetadata()
    {
        using var rig = new CacheRig();
        await rig.Cache.ActivateAccountAsync(AccountA);
        var key = new ScreenSnapshotKey("dashboard", Today, "en-US");

        Assert.True(await rig.SaveAsync(AccountA, key, new TestPayload(2100, "Tuesday")));

        var loaded = await rig.Cache.LoadScreenSnapshotAsync<TestPayload>(AccountA, key);
        Assert.NotNull(loaded);
        Assert.Equal(new TestPayload(2100, "Tuesday"), loaded.Payload);
        Assert.Equal(rig.Clock.GetUtcNow(), loaded.CapturedAtUtc);
        Assert.Equal(1, loaded.SourceVersion);
    }

    [Fact]
    public async Task AnotherAccountNeverReadsIt()
    {
        using var rig = new CacheRig();
        await rig.Cache.ActivateAccountAsync(AccountA);
        var key = new ScreenSnapshotKey("cycle");
        await rig.SaveAsync(AccountA, key, new TestPayload(1, "A only"));

        // Activating B clears A's files, as sign-in does; A's copy is gone and B sees nothing.
        await rig.Cache.ActivateAccountAsync(AccountB);

        Assert.Null(await rig.Cache.LoadScreenSnapshotAsync<TestPayload>(AccountB, key));
        Assert.Null(await rig.Cache.LoadScreenSnapshotAsync<TestPayload>(AccountA, key));
        Assert.Empty(rig.ScreenFiles());
    }

    [Fact]
    public async Task EntryCopiedToAnotherScreenIsRejectedAndDeleted()
    {
        using var rig = new CacheRig();
        await rig.Cache.ActivateAccountAsync(AccountA);
        var source = new ScreenSnapshotKey("cycle");
        var target = new ScreenSnapshotKey("nutrition");
        await rig.SaveAsync(AccountA, source, new TestPayload(1, "cycle"));

        // A file renamed to another screen's slot must not decrypt: the screen name is bound into the data.
        var files = rig.ScreenFiles();
        Assert.Single(files);
        var forged = Path.Combine(Path.GetDirectoryName(files[0])!, $"{AccountA:N}_screen.nutrition.none.none.mcsnap");
        File.Copy(files[0], forged);

        Assert.Null(await rig.Cache.LoadScreenSnapshotAsync<TestPayload>(AccountA, target));
        Assert.False(File.Exists(forged));
    }

    [Fact]
    public async Task WipeDuringWriteLeavesNothingBehind()
    {
        var keys = new BlockingKeyStore();
        using var rig = new CacheRig(keys);
        await rig.Cache.ActivateAccountAsync(AccountA);
        var key = new ScreenSnapshotKey("dashboard", Today, "en-US");
        var generation = rig.Cache.SnapshotGeneration;

        // The write is inside the gate (blocked on the key read) when the sign-out wipe is requested.
        var save = rig.Cache.SaveScreenSnapshotAsync(AccountA, key, new TestPayload(1, "midwrite"),
            rig.Clock.GetUtcNow(), generation);
        await keys.Entered.Task;
        var wipe = rig.Cache.ClearAsync();
        keys.Release.TrySetResult();

        await Task.WhenAll(save, wipe);
        Assert.Empty(rig.ScreenFiles());
        Assert.Null(await rig.Cache.LoadScreenSnapshotAsync<TestPayload>(AccountA, key));
    }

    [Fact]
    public async Task WriteStartedBeforeAWipeIsRefusedAfterIt()
    {
        using var rig = new CacheRig();
        await rig.Cache.ActivateAccountAsync(AccountA);
        var generation = rig.Cache.SnapshotGeneration;

        await rig.Cache.ClearAsync();
        // Same account is active again, but the write was prepared before the wipe.
        await rig.Cache.ActivateAccountAsync(AccountA);
        var saved = await rig.Cache.SaveScreenSnapshotAsync(AccountA, new ScreenSnapshotKey("cycle"),
            new TestPayload(1, "late"), rig.Clock.GetUtcNow(), generation);

        Assert.False(saved);
        Assert.Empty(rig.ScreenFiles());
    }

    [Fact]
    public async Task CorruptFileIsDeletedAndTreatedAsAbsent()
    {
        using var rig = new CacheRig();
        await rig.Cache.ActivateAccountAsync(AccountA);
        var key = new ScreenSnapshotKey("workout");
        await rig.SaveAsync(AccountA, key, new TestPayload(1, "good"));
        var file = rig.ScreenFiles().Single();

        var bytes = File.ReadAllBytes(file);
        bytes[bytes.Length / 2] ^= 0xFF;
        File.WriteAllBytes(file, bytes);

        Assert.Null(await rig.Cache.LoadScreenSnapshotAsync<TestPayload>(AccountA, key));
        Assert.False(File.Exists(file));
    }

    [Fact]
    public async Task TruncatedAndEmptyFilesAreDeleted()
    {
        using var rig = new CacheRig();
        await rig.Cache.ActivateAccountAsync(AccountA);
        var key = new ScreenSnapshotKey("workout");
        await rig.SaveAsync(AccountA, key, new TestPayload(1, "good"));
        var file = rig.ScreenFiles().Single();

        File.WriteAllBytes(file, new byte[5]);
        Assert.Null(await rig.Cache.LoadScreenSnapshotAsync<TestPayload>(AccountA, key));
        Assert.False(File.Exists(file));

        File.WriteAllBytes(file, Array.Empty<byte>());
        Assert.Null(await rig.Cache.LoadScreenSnapshotAsync<TestPayload>(AccountA, key));
        Assert.False(File.Exists(file));
    }

    [Fact]
    public async Task OlderSchemaVersionIsDeletedOnRead()
    {
        using var rig = new CacheRig();
        await rig.Cache.ActivateAccountAsync(AccountA);
        await rig.SaveAsync(AccountA, new ScreenSnapshotKey("profile", SchemaVersion: 1), new TestPayload(1, "v1"));
        var file = rig.ScreenFiles().Single();

        Assert.Null(await rig.Cache.LoadScreenSnapshotAsync<TestPayload>(AccountA,
            new ScreenSnapshotKey("profile", SchemaVersion: 2)));
        Assert.False(File.Exists(file));
    }

    [Fact]
    public async Task NewerSchemaVersionIsReplacedNotShown()
    {
        using var rig = new CacheRig();
        await rig.Cache.ActivateAccountAsync(AccountA);
        await rig.SaveAsync(AccountA, new ScreenSnapshotKey("profile", SchemaVersion: 2), new TestPayload(2, "v2"));

        Assert.Null(await rig.Cache.LoadScreenSnapshotAsync<TestPayload>(AccountA,
            new ScreenSnapshotKey("profile", SchemaVersion: 1)));
        Assert.Empty(rig.ScreenFiles());
    }

    [Fact]
    public async Task DayBoundScreenNeverReturnsAnotherDaysTotals()
    {
        using var rig = new CacheRig();
        await rig.Cache.ActivateAccountAsync(AccountA);
        await rig.SaveAsync(AccountA, new ScreenSnapshotKey("dashboard", Today.AddDays(-1), "en-US"),
            new TestPayload(1800, "yesterday"));

        // Same account and screen, asked for today: the file is for yesterday, so nothing comes back.
        Assert.Null(await rig.Cache.LoadScreenSnapshotAsync<TestPayload>(AccountA,
            new ScreenSnapshotKey("dashboard", Today, "en-US")));

        // The device clock moves past midnight while the caller still asks with yesterday's key: refused by the guard.
        rig.Clock.Utc = rig.Clock.Utc.AddDays(1);
        Assert.Null(await rig.Cache.LoadScreenSnapshotAsync<TestPayload>(AccountA,
            new ScreenSnapshotKey("dashboard", Today.AddDays(-1), "en-US")));
    }

    [Fact]
    public async Task OldDayFilesArePrunedOnNextWrite()
    {
        using var rig = new CacheRig();
        await rig.Cache.ActivateAccountAsync(AccountA);
        rig.Clock.Utc = new DateTimeOffset(2026, 12, 20, 10, 0, 0, TimeSpan.Zero);
        await rig.SaveAsync(AccountA, new ScreenSnapshotKey("nutrition", Today.AddDays(-2)), new TestPayload(1, "d-2"));
        await rig.SaveAsync(AccountA, new ScreenSnapshotKey("nutrition", Today.AddDays(-1)), new TestPayload(1, "d-1"));
        Assert.Equal(2, rig.ScreenFiles().Count);

        // Two days later the 20th is outside the kept window; the 21st is still kept.
        rig.Clock.Utc = new DateTimeOffset(2026, 12, 22, 10, 0, 0, TimeSpan.Zero);
        await rig.SaveAsync(AccountA, new ScreenSnapshotKey("nutrition", Today), new TestPayload(1, "today"));

        var names = rig.ScreenFiles().Select(Path.GetFileName).ToList();
        Assert.DoesNotContain(names, name => name!.Contains("2026-12-20"));
        Assert.Contains(names, name => name!.Contains("2026-12-21")); // yesterday is kept
        Assert.Contains(names, name => name!.Contains("2026-12-22"));
    }

    [Fact]
    public async Task WritingAnOldDayIsRefused()
    {
        using var rig = new CacheRig();
        await rig.Cache.ActivateAccountAsync(AccountA);

        Assert.False(await rig.SaveAsync(AccountA, new ScreenSnapshotKey("nutrition", Today.AddDays(-2)),
            new TestPayload(1, "too old")));
        Assert.Empty(rig.ScreenFiles());
    }

    [Fact]
    public async Task EntriesOlderThanTheAgeLimitAreDeleted()
    {
        using var rig = new CacheRig();
        await rig.Cache.ActivateAccountAsync(AccountA);
        var key = new ScreenSnapshotKey("progress");
        await rig.SaveAsync(AccountA, key, new TestPayload(1, "old"));

        rig.Clock.Utc = rig.Clock.Utc.Add(ScreenSnapshotPolicy.MaximumAge).AddHours(1);
        Assert.Null(await rig.Cache.LoadScreenSnapshotAsync<TestPayload>(AccountA, key));
        Assert.Empty(rig.ScreenFiles());
    }

    [Fact]
    public async Task TotalSizeIsBoundedByDeletingTheOldestFiles()
    {
        using var rig = new CacheRig();
        await rig.Cache.ActivateAccountAsync(AccountA);
        var blob = new string('x', 480 * 1024);
        for (var i = 0; i < 12; i++)
        {
            rig.Clock.Utc = rig.Clock.Utc.AddSeconds(1);
            await rig.SaveAsync(AccountA, new ScreenSnapshotKey($"screen-{i:00}"), new TestPayload(i, blob));
        }

        var total = rig.ScreenFiles().Sum(path => new FileInfo(path).Length);
        Assert.True(total <= ScreenSnapshotPolicy.MaximumTotalBytes, $"total {total} bytes");
        Assert.NotEmpty(rig.ScreenFiles());
        Assert.NotNull(await rig.Cache.LoadScreenSnapshotAsync<TestPayload>(AccountA, new ScreenSnapshotKey("screen-11")));
    }

    [Fact]
    public async Task OversizedPayloadIsRefused()
    {
        using var rig = new CacheRig();
        await rig.Cache.ActivateAccountAsync(AccountA);
        var huge = new TestPayload(1, new string('x', ScreenSnapshotPolicy.MaximumPayloadBytes + 1));

        Assert.False(await rig.SaveAsync(AccountA, new ScreenSnapshotKey("cycle"), huge));
        Assert.Empty(rig.ScreenFiles());
    }

    [Fact]
    public async Task PrivacyGateClosedShowsNothingAndKeepsTheFile()
    {
        using var rig = new CacheRig();
        await rig.Cache.ActivateAccountAsync(AccountA);
        var key = new ScreenSnapshotKey("dashboard", Today, "en-US");
        await rig.SaveAsync(AccountA, key, new TestPayload(1, "locked"));

        rig.Gate.Open = false;
        Assert.Null(await rig.Cache.LoadScreenSnapshotAsync<TestPayload>(AccountA, key));
        Assert.Single(rig.ScreenFiles());

        rig.Gate.Open = true;
        Assert.NotNull(await rig.Cache.LoadScreenSnapshotAsync<TestPayload>(AccountA, key));
    }

    [Fact]
    public async Task NoGateRegisteredMeansNothingIsShown()
    {
        using var rig = new CacheRig(withGate: false);
        await rig.Cache.ActivateAccountAsync(AccountA);
        var key = new ScreenSnapshotKey("dashboard");
        Assert.True(await rig.SaveAsync(AccountA, key, new TestPayload(1, "x")));

        Assert.Null(await rig.Cache.LoadScreenSnapshotAsync<TestPayload>(AccountA, key));
    }

    [Theory]
    [InlineData("photo-vault")]
    [InlineData("vault")]
    [InlineData("photos")]
    [InlineData("Dashboard")]
    [InlineData("bad name")]
    public async Task PhotoAndInvalidScreenNamesAreNeverStored(string screen)
    {
        using var rig = new CacheRig();
        await rig.Cache.ActivateAccountAsync(AccountA);
        var key = new ScreenSnapshotKey(screen);

        Assert.False(key.IsValid);
        Assert.False(await rig.SaveAsync(AccountA, key, new TestPayload(1, "p")));
        Assert.Null(await rig.Cache.LoadScreenSnapshotAsync<TestPayload>(AccountA, key));
        Assert.Empty(rig.ScreenFiles());
    }

    [Fact]
    public async Task FilesAreProtectedAsTheTypedSnapshotsAre()
    {
        using var rig = new CacheRig();
        await rig.Cache.ActivateAccountAsync(AccountA);
        await rig.SaveAsync(AccountA, new ScreenSnapshotKey("cycle"), new TestPayload(1, "p"));

        Assert.Contains(rig.Protected, path => path == rig.ScreenFiles().Single());
    }

    [Fact]
    public async Task ReadStaysUnderTwentyMillisecondsForATypicalPayload()
    {
        using var rig = new CacheRig();
        await rig.Cache.ActivateAccountAsync(AccountA);
        var key = new ScreenSnapshotKey("dashboard", Today, "en-US");
        var items = Enumerable.Range(0, 400).Select(i => $"exercise-{i}-{new string('a', 60)}").ToArray();
        await rig.SaveAsync(AccountA, key, new TestPayload(2100, string.Join('|', items)));
        Assert.NotNull(await rig.Cache.LoadScreenSnapshotAsync<TestPayload>(AccountA, key)); // key now in memory

        const int runs = 200;
        var watch = System.Diagnostics.Stopwatch.StartNew();
        for (var i = 0; i < runs; i++)
            Assert.NotNull(await rig.Cache.LoadScreenSnapshotAsync<TestPayload>(AccountA, key));
        watch.Stop();

        var averageMs = watch.Elapsed.TotalMilliseconds / runs;
        var payloadBytes = new FileInfo(rig.ScreenFiles().Single()).Length;
        Console.WriteLine($"[ScreenSnapshotCache] read average {averageMs:F3} ms over {runs} runs, file {payloadBytes} bytes");
        Assert.True(averageMs < 20, $"average read {averageMs:F3} ms");
    }

    [Fact]
    public async Task ClearAsyncRemovesEveryScreenEntry()
    {
        using var rig = new CacheRig();
        await rig.Cache.ActivateAccountAsync(AccountA);
        await rig.SaveAsync(AccountA, new ScreenSnapshotKey("cycle"), new TestPayload(1, "a"));
        await rig.SaveAsync(AccountA, new ScreenSnapshotKey("nutrition", Today), new TestPayload(1, "b"));

        await rig.Cache.ClearAsync();

        Assert.Empty(rig.ScreenFiles());
    }

    /// <summary>A minimal payload with what a real screen payload has: a number, text and an optional field.</summary>
    public sealed record TestPayload(int Calories, string Title, string? Note = null);

    /// <summary>Holds the first key read until released, so a test can act while a write is inside the gate.</summary>
    private sealed class BlockingKeyStore : MemoryKeyStore
    {
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private bool _blocked;

        public override async Task<byte[]?> ReadAsync(CancellationToken cancellationToken = default)
        {
            if (!_blocked)
            {
                _blocked = true;
                Entered.TrySetResult();
                await Release.Task;
            }

            return await base.ReadAsync(cancellationToken);
        }
    }
}

/// <summary>Shared rig for the cache and screen tests: a temporary folder, an in-memory key, a movable clock, a
/// switchable privacy gate.</summary>
internal sealed class CacheRig : IDisposable
{
    private readonly string _root = Path.Combine(AppContext.BaseDirectory, "screen-cache-tests", Guid.NewGuid().ToString("N"));
    private readonly EncryptedLocalSnapshotCacheService _cache;
    private readonly ISnapshotCacheKeyStore _keys;

    public CacheRig(ISnapshotCacheKeyStore? keys = null, bool withGate = true)
    {
        Gate = new GateStub { Open = true };
        Clock = new MovableClock { Utc = new DateTimeOffset(2026, 12, 22, 10, 0, 0, TimeSpan.Zero) };
        _keys = keys ?? new MemoryKeyStore();
        _cache = Open(withGate);
    }

    /// <summary>The same folder and key as a new process sees them: no account is active in memory yet.</summary>
    public EncryptedLocalSnapshotCacheService Restart() => Open(withGate: true);

    private EncryptedLocalSnapshotCacheService Open(bool withGate) => new(
        _root,
        _keys,
        path => Protected.Add(path),
        TimeSpan.FromHours(12),
        "test",
        withGate ? Gate : null,
        Clock);

    public EncryptedLocalSnapshotCacheService Cache => _cache;
    public GateStub Gate { get; }
    public MovableClock Clock { get; }
    public List<string> Protected { get; } = [];

    public Task<bool> SaveAsync<T>(Guid accountId, ScreenSnapshotKey key, T payload) where T : class =>
        _cache.SaveScreenSnapshotAsync(accountId, key, payload, Clock.GetUtcNow(), _cache.SnapshotGeneration);

    public List<string> ScreenFiles()
    {
        var directory = Path.Combine(_root, "snapshot-cache_test");
        if (!Directory.Exists(directory))
            return [];
        return Directory.EnumerateFiles(directory, "*_screen.*").OrderBy(path => path, StringComparer.Ordinal).ToList();
    }

    public void Dispose()
    {
        _cache.Dispose();
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
            // Temporary folder; the OS cleans it up.
        }
    }
}

internal class MemoryKeyStore : ISnapshotCacheKeyStore
{
    private byte[]? _key;

    public virtual Task<byte[]?> ReadAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(_key is null ? null : _key.ToArray());

    public Task WriteAsync(byte[] key, CancellationToken cancellationToken = default)
    {
        _key = key.ToArray();
        return Task.CompletedTask;
    }

    public Task RemoveAsync(CancellationToken cancellationToken = default)
    {
        _key = null;
        return Task.CompletedTask;
    }
}

internal sealed class GateStub : ISnapshotAccessGate
{
    public bool Open { get; set; }

    public Task<bool> IsUnlockedAsync(Guid accountId, CancellationToken cancellationToken = default) =>
        Task.FromResult(Open);
}

internal sealed class MovableClock : TimeProvider
{
    public DateTimeOffset Utc { get; set; }

    public override DateTimeOffset GetUtcNow() => Utc;

    public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
}
