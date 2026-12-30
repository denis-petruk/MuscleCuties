namespace MuscleCuties.UseCases.Features.Caching;

/// <summary>Who and which day a screen shows. Any change supersedes work started for the previous scope.</summary>
/// <param name="AccountId">The signed-in account. Results for another account are dropped.</param>
/// <param name="LocalDate">Device-local day, for day-bound screens only.</param>
/// <param name="Culture">App culture, for screens with localised text only.</param>
public sealed record ScreenScope(Guid AccountId, DateOnly? LocalDate = null, string? Culture = null);

/// <summary>Where the content on screen came from.</summary>
public enum ScreenFreshness
{
    /// <summary>Nothing hydrated or fetched for this scope.</summary>
    Empty,

    /// <summary>Hydrated from the encrypted snapshot; the server has not answered yet in this session.</summary>
    Cached,

    /// <summary>The server answered in this session.</summary>
    Live,

    /// <summary>Old content kept after an offline or failed refresh, or a snapshot past its stale window.</summary>
    Stale
}

/// <summary>Outcome of one refresh. Offline and failed results keep the content on screen unchanged.</summary>
public enum ScreenRefreshResult
{
    /// <summary>New content differed and was shown and saved.</summary>
    Applied,

    /// <summary>The server answered with the same content. Nothing was shown again, the snapshot was refreshed.</summary>
    Unchanged,

    /// <summary>No network. Old content kept; report quietly.</summary>
    Offline,

    /// <summary>The server failed for another reason. Old content kept.</summary>
    Failed,

    /// <summary>The scope changed or the account was wiped during the fetch. Result dropped.</summary>
    Superseded,

    /// <summary>A local write happened during the fetch and the retry was also overtaken. Result dropped.</summary>
    Discarded,

    /// <summary>The screen was reset or the caller cancelled. Nothing changed.</summary>
    Cancelled
}

/// <summary>
/// Shared logic for a view model's snapshot-first loading: hydrate from the encrypted cache, refresh in the background,
/// show a result only when it changed, save on success, keep the old content on failure, drop results for a superseded
/// account or day, and never let an earlier fetch overwrite an optimistic local write.
/// Use from the UI thread: <c>onChanged</c> runs on the context that called <see cref="RefreshAsync"/>.
/// </summary>
public sealed class CachedScreen<T> where T : class
{
    private const int MaximumAttempts = 2;

    /// <summary>A running fetch older than this is not joined: the new caller cancels it and asks again.</summary>
    public static readonly TimeSpan JoinLimit = TimeSpan.FromSeconds(2);

    private readonly ILocalCacheService _cache;
    private readonly TimeProvider _time;
    private readonly string _screen;
    private readonly int _schemaVersion;
    private readonly bool _dateBound;
    private readonly bool _cultureBound;
    private readonly IEqualityComparer<T> _comparer;
    private readonly Func<Exception, bool> _isOffline;
    private readonly object _sync = new();

    private ScreenScope? _scope;
    private T? _current;
    private ScreenFreshness _freshness = ScreenFreshness.Empty;
    private bool _loaded;
    private long _scopeVersion;
    private long _writeVersion;
    private Task<ScreenRefreshResult>? _inflight;
    private ScreenScope? _inflightScope;
    private DateTimeOffset _inflightStarted;
    private CancellationTokenSource? _inflightCancellation;

    /// <param name="cache">The encrypted cache, normally the app's <c>ILocalCacheService</c>.</param>
    /// <param name="time">Clock used for the day and the stale window.</param>
    /// <param name="screen">Stable screen name; see <see cref="ScreenSnapshotKey"/>.</param>
    /// <param name="schemaVersion">Bump when the payload shape changes; old entries are then discarded.</param>
    /// <param name="dateBound">True when the numbers are for one local day.</param>
    /// <param name="cultureBound">True when the payload holds localised text.</param>
    /// <param name="comparer">Decides whether a fresh result differs from what is shown. Defaults to record equality.</param>
    /// <param name="isOffline">Classifies a failure as offline. Defaults to HTTP and timeout failures.</param>
    public CachedScreen(
        ILocalCacheService cache,
        TimeProvider time,
        string screen,
        int schemaVersion,
        bool dateBound = false,
        bool cultureBound = false,
        IEqualityComparer<T>? comparer = null,
        Func<Exception, bool>? isOffline = null)
    {
        _cache = cache ?? throw new ArgumentNullException(nameof(cache));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _screen = screen;
        _schemaVersion = schemaVersion;
        _dateBound = dateBound;
        _cultureBound = cultureBound;
        _comparer = comparer ?? EqualityComparer<T>.Default;
        _isOffline = isOffline ?? (static exception => exception is HttpRequestException or TimeoutException);

        if (!new ScreenSnapshotKey(screen, dateBound ? DateOnly.MinValue : null, cultureBound ? "en" : null, schemaVersion).IsValid)
            throw new ArgumentException("The screen snapshot name or version is not allowed.", nameof(screen));
    }

    /// <summary>The content on screen now, or null when there is none for the current scope.</summary>
    public T? Current
    {
        get { lock (_sync) return _current; }
    }

    /// <summary>Where <see cref="Current"/> came from.</summary>
    public ScreenFreshness Freshness
    {
        get { lock (_sync) return _freshness; }
    }

    /// <summary>True once the screen has something to show, or the caller marked it loaded. Use it instead of a
    /// full-page cover: a loaded screen never shows one again, even while it refreshes.</summary>
    public bool HasLoaded
    {
        get { lock (_sync) return _loaded; }
    }

    /// <summary>The scope the screen currently holds.</summary>
    public ScreenScope? Scope
    {
        get { lock (_sync) return _scope; }
    }

    /// <summary>Marks the screen loaded without content, for example when the server has no data for a new account.</summary>
    public void MarkLoaded()
    {
        lock (_sync) _loaded = true;
    }

    /// <summary>
    /// Shows the cached copy for the scope. Returns null when there is no usable copy, including a day-bound copy
    /// from another day, so the caller shows its empty state instead of old totals.
    /// </summary>
    public async Task<T?> HydrateAsync(ScreenScope scope, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(scope);
        long version;
        lock (_sync)
        {
            SetScopeLocked(scope);
            version = _scopeVersion;
        }

        var key = KeyFor(scope);
        CachedSnapshotEnvelope<T>? envelope;
        try
        {
            envelope = await _cache.LoadScreenSnapshotAsync<T>(scope.AccountId, key, cancellationToken).ConfigureAwait(true);
        }
        catch (Exception)
        {
            envelope = null;
        }

        lock (_sync)
        {
            if (version != _scopeVersion)
                return null;
            if (envelope is null || _freshness == ScreenFreshness.Live)
                return _current;

            _current = envelope.Payload;
            _freshness = envelope.IsStale(_time.GetUtcNow()) ? ScreenFreshness.Stale : ScreenFreshness.Cached;
            _loaded = true;
            return _current;
        }
    }

    /// <summary>
    /// Fetches the live content in the background. Overlapping calls for the same scope share one fetch. A fetch that
    /// finishes after a scope change, a wipe, or a local write is dropped or retried once, so it never overwrites newer
    /// state.
    /// </summary>
    public Task<ScreenRefreshResult> RefreshAsync(
        ScreenScope scope,
        Func<CancellationToken, Task<T>> fetch,
        Action<T>? onChanged = null)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(fetch);

        CancellationTokenSource cancellation;
        long scopeVersion;
        lock (_sync)
        {
            if (_inflight is { IsCompleted: false } running && _inflightScope == scope)
            {
                if (_time.GetUtcNow() - _inflightStarted < JoinLimit)
                    return running;
                CancelInflightLocked();
            }

            SetScopeLocked(scope);
            cancellation = new CancellationTokenSource();
            _inflightCancellation = cancellation;
            _inflightScope = scope;
            _inflightStarted = _time.GetUtcNow();
            scopeVersion = _scopeVersion;
        }

        var task = RunRefreshAsync(scope, scopeVersion, fetch, onChanged, cancellation.Token);
        lock (_sync)
        {
            if (_inflightCancellation == cancellation)
                _inflight = task;
        }

        return task;
    }

    /// <summary>
    /// Applies a local edit at once and saves the result as the snapshot. Any refresh that started before this call will
    /// not overwrite it. The caller must refresh again after a server failure to restore the server copy.
    /// Returns null when the scope is not the current one. <paramref name="change"/> must be pure.
    /// </summary>
    public async Task<T?> ApplyLocalWriteAsync(
        ScreenScope scope,
        Func<T?, T> change,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(change);

        T updated;
        long generation;
        lock (_sync)
        {
            if (_scope != scope)
                return null;

            _writeVersion++;
            updated = change(_current);
            _current = updated;
            _freshness = ScreenFreshness.Live;
            _loaded = true;
            generation = _cache.SnapshotGeneration;
        }

        await _cache.SaveScreenSnapshotAsync(scope.AccountId, KeyFor(scope), updated, _time.GetUtcNow(), generation,
            cancellationToken).ConfigureAwait(true);
        return updated;
    }

    /// <summary>
    /// Deletes the stored copy for the scope, so a later start cannot paint it. The content on screen is kept. Call it
    /// before a refresh that follows a local change the server has not yet confirmed.
    /// </summary>
    public async Task<bool> DiscardStoredCopyAsync(ScreenScope scope, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(scope);
        try
        {
            return await _cache.RemoveScreenSnapshotAsync(scope.AccountId, KeyFor(scope), cancellationToken)
                .ConfigureAwait(true);
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>Drops everything on screen and cancels any fetch. Call on sign-out and on account change.</summary>
    public void Reset()
    {
        lock (_sync)
        {
            _scopeVersion++;
            _scope = null;
            _current = null;
            _freshness = ScreenFreshness.Empty;
            _loaded = false;
            CancelInflightLocked();
        }
    }

    private async Task<ScreenRefreshResult> RunRefreshAsync(
        ScreenScope scope,
        long scopeVersion,
        Func<CancellationToken, Task<T>> fetch,
        Action<T>? onChanged,
        CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            var generation = _cache.SnapshotGeneration;
            long writeVersion;
            lock (_sync) writeVersion = _writeVersion;

            T payload;
            try
            {
                payload = await fetch(cancellationToken).ConfigureAwait(true);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return ScreenRefreshResult.Cancelled;
            }
            catch (Exception exception)
            {
                lock (_sync)
                {
                    if (!IsCurrentLocked(scopeVersion, generation))
                        return ScreenRefreshResult.Superseded;
                    if (cancellationToken.IsCancellationRequested)
                        return ScreenRefreshResult.Cancelled;
                    if (_current is not null)
                        _freshness = ScreenFreshness.Stale;
                }

                return _isOffline(exception) ? ScreenRefreshResult.Offline : ScreenRefreshResult.Failed;
            }

            bool changed;
            lock (_sync)
            {
                if (!IsCurrentLocked(scopeVersion, generation))
                    return ScreenRefreshResult.Superseded;
                if (cancellationToken.IsCancellationRequested)
                    return ScreenRefreshResult.Cancelled;

                if (writeVersion != _writeVersion)
                {
                    // A local edit landed while this fetch was running. Its answer may predate that edit.
                    if (attempt < MaximumAttempts)
                        continue;
                    return ScreenRefreshResult.Discarded;
                }

                changed = _current is null || !_comparer.Equals(_current, payload);
                _current = payload;
                _freshness = ScreenFreshness.Live;
                _loaded = true;
                // Only the save is left. A caller that comes now may follow a newer local write, so it asks again.
                if (_inflightCancellation?.Token == cancellationToken)
                    ForgetInflightLocked();
            }

            await _cache.SaveScreenSnapshotAsync(scope.AccountId, KeyFor(scope), payload, _time.GetUtcNow(), generation,
                CancellationToken.None).ConfigureAwait(true);

            if (changed)
            {
                lock (_sync)
                {
                    if (!IsCurrentLocked(scopeVersion, generation))
                        return ScreenRefreshResult.Superseded;
                }

                onChanged?.Invoke(payload);
                return ScreenRefreshResult.Applied;
            }

            return ScreenRefreshResult.Unchanged;
        }
    }

    /// <summary>Must be called under the lock.</summary>
    private bool IsCurrentLocked(long scopeVersion, long generation) =>
        scopeVersion == _scopeVersion && generation == _cache.SnapshotGeneration;

    /// <summary>Must be called under the lock. A different scope drops the content of the previous one.</summary>
    private void SetScopeLocked(ScreenScope scope)
    {
        if (_scope == scope)
            return;

        _scope = scope;
        _scopeVersion++;
        _current = null;
        _freshness = ScreenFreshness.Empty;
        _loaded = false;
        CancelInflightLocked();
    }

    private void CancelInflightLocked()
    {
        _inflightCancellation?.Cancel();
        ForgetInflightLocked();
    }

    private void ForgetInflightLocked()
    {
        _inflightCancellation = null;
        _inflight = null;
        _inflightScope = null;
    }

    private ScreenSnapshotKey KeyFor(ScreenScope scope)
    {
        if (_dateBound && scope.LocalDate is null)
            throw new ArgumentException("A day-bound screen needs a local date in its scope.", nameof(scope));
        return new ScreenSnapshotKey(
            _screen,
            _dateBound ? scope.LocalDate : null,
            _cultureBound ? scope.Culture : null,
            _schemaVersion);
    }
}

/// <summary>Counts from one prefetch run.</summary>
public sealed record ScreenPrefetchResult(int Completed, int Failed, int Cancelled);

/// <summary>Runs prefetch jobs in parallel with a fixed limit. Each job's failure is counted, not thrown. Everything
/// in flight is cancelled by <see cref="CancelAll"/>, which the app calls on sign-out.</summary>
public sealed class ScreenPrefetcher(int maximumConcurrency = 3)
{
    private readonly SemaphoreSlim _slots = new(
        maximumConcurrency >= 1 ? maximumConcurrency : throw new ArgumentOutOfRangeException(nameof(maximumConcurrency)),
        maximumConcurrency);
    private readonly object _sync = new();
    private CancellationTokenSource _session = new();

    /// <summary>Runs the jobs, at most the configured number at a time, and waits for all of them.</summary>
    public async Task<ScreenPrefetchResult> PrefetchAsync(
        IEnumerable<Func<CancellationToken, Task>> jobs,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(jobs);

        CancellationToken sessionToken;
        lock (_sync) sessionToken = _session.Token;
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, sessionToken);

        int completed = 0, failed = 0, cancelled = 0;
        var tasks = jobs.Select(job => RunOneAsync(job)).ToArray();
        await Task.WhenAll(tasks).ConfigureAwait(false);
        return new ScreenPrefetchResult(completed, failed, cancelled);

        async Task RunOneAsync(Func<CancellationToken, Task> job)
        {
            try
            {
                await _slots.WaitAsync(linked.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                Interlocked.Increment(ref cancelled);
                return;
            }

            try
            {
                await job(linked.Token).ConfigureAwait(false);
                Interlocked.Increment(ref completed);
            }
            catch (OperationCanceledException) when (linked.IsCancellationRequested)
            {
                Interlocked.Increment(ref cancelled);
            }
            catch (Exception)
            {
                Interlocked.Increment(ref failed);
            }
            finally
            {
                _slots.Release();
            }
        }
    }

    /// <summary>Cancels every prefetch that is running or waiting. Later prefetches use a fresh session.</summary>
    public void CancelAll()
    {
        CancellationTokenSource previous;
        lock (_sync)
        {
            previous = _session;
            _session = new CancellationTokenSource();
        }

        previous.Cancel();
    }
}
