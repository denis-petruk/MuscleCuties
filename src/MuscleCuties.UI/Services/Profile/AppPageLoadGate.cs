using MuscleCuties.UI.ViewModels.Common;

namespace MuscleCuties.UI.Services.Profile;

/// <summary>Serialises a page's loads and skips a reload that is still fresh, so tab switches and resumed</summary>
/// screens do not duplicate requests.</summary>
internal sealed class AppPageLoadGate : IDisposable
{
    public static readonly TimeSpan PageFreshnessWindow = TimeSpan.FromMinutes(2);

    /// <summary>How long a running load, for example a background warm-up, may keep a later visit waiting. After that
    /// the visit starts its own load and the stalled one can no longer change the page.</summary>
    public static readonly TimeSpan StalledLoadLimit = TimeSpan.FromSeconds(3);

    private readonly TimeSpan _freshnessWindow;
    private readonly TimeSpan _stalledLoadLimit;
    private SemaphoreSlim _semaphore = new(1, 1);
    private long _runningSince;
    private bool _isRunning;
    private bool _keepStale;
    private readonly object _stateLock = new();
    private DateTime _lastLoadedAtUtc = DateTime.MinValue;
    private bool _hasLoaded;
    private int _revision;
    private int _discardRevision;

    /// <summary>Sets how long a completed load counts as fresh.</summary>
    public AppPageLoadGate(TimeSpan freshnessWindow, TimeSpan? stalledLoadLimit = null)
    {
        _freshnessWindow = freshnessWindow;
        _stalledLoadLimit = stalledLoadLimit ?? StalledLoadLimit;
    }

    /// <summary>Whether a load has ever completed, which decides between the first-load indicator and a quiet</summary>
    /// refresh.</summary>
    public bool HasLoaded
    {
        get { lock (_stateLock) return _hasLoaded; }
    }

    /// <summary>Identifies the data version a running request was started for.</summary>
    public int Revision
    {
        get { lock (_stateLock) return _revision; }
    }

    /// <summary>
    /// The one definition of "this page is still on its first load": the full-page indicator belongs
    /// to a busy page that has never completed a load. Eight view models computed this from their own
    /// busy flag plus either this gate's <see cref="HasLoaded"/> or a local flag, so the rule lived in
    /// eight places; a refresh after a successful load must never blank what is already on screen.
    /// </summary>
    public static bool IsLoading(bool isBusy, bool hasLoaded)
    {
        return isBusy && !hasLoaded;
    }

    /// <summary>The same rule applied to this gate's own history.</summary>
    public bool IsLoading(bool isBusy)
    {
        return IsLoading(isBusy, HasLoaded);
    }

    /// <summary>Releases the gate's synchronization.</summary>
    public void Dispose()
    {
        _semaphore.Dispose();
    }

    /// <summary>Forces the next load to run and invalidates any load still in flight.</summary>
    public void MarkStale(bool discardLoadedState = true)
    {
        lock (_stateLock)
        {
            _revision++;
            _lastLoadedAtUtc = DateTime.MinValue;
            if (discardLoadedState)
            {
                _hasLoaded = false;
                _discardRevision++;
            }
        }
    }

    /// <summary>Called by a load that kept a saved copy because the server did not answer: the content stays, but the next
    /// visit asks again instead of treating the old copy as fresh.</summary>
    public void KeepStale()
    {
        lock (_stateLock) _keepStale = true;
    }

    /// <summary>Runs a page's load and reports its failure on the page, so the screen shows a retry affordance rather</summary>
    /// than a blank body.</summary>
    public async Task RunAsync(Func<Task> loadAsync, IPageLoadAware page, bool force = false)
    {
        // This boundary is shared by preloads, page entry and the Retry command.
        // Await on the caller's context so observable state stays on the UI thread.
        try
        {
            await RunCoreAsync(loadAsync, page, force);
        }
        catch (Exception exception)
        {
            Trace.WriteLine(
                $"[PageLoad] {page.GetType().Name} failed ({exception.GetType().Name}).");
        }
    }

    /// <summary>Runs one load at a time, re-checking freshness once the semaphore is held so a load queued behind a</summary>
    /// finishing one does not duplicate it.</summary>
    public Task RunAsync(Func<Task> loadAsync, bool force = false) => RunCoreAsync(loadAsync, null, force);

    private async Task RunCoreAsync(Func<Task> loadAsync, IPageLoadAware? page, bool force)
    {
        int discardRevision;
        lock (_stateLock) discardRevision = _discardRevision;

        var held = await EnterAsync();

        try
        {
            int revision;
            lock (_stateLock)
            {
                if (discardRevision != _discardRevision)
                    return;
                if (!force && page?.IsLoadError != true && IsFresh())
                    return;
                revision = _revision;
                _keepStale = false;
            }

            if (page is not null)
                page.IsLoadError = false;

            try
            {
                await loadAsync();
            }
            catch
            {
                lock (_stateLock)
                {
                    if (revision == _revision)
                        _lastLoadedAtUtc = DateTime.MinValue;
                }
                if (page is not null && revision == Revision)
                    page.IsLoadError = true;
                throw;
            }

            lock (_stateLock)
            {
                if (revision != _revision)
                    return;
                if (page?.IsLoadError == true)
                {
                    _lastLoadedAtUtc = DateTime.MinValue;
                    Trace.WriteLine($"[PageLoad] {page.GetType().Name} reported a load error.");
                    return;
                }
                _hasLoaded = true;
                _lastLoadedAtUtc = _keepStale ? DateTime.MinValue : DateTime.UtcNow;
            }
        }
        finally
        {
            lock (_stateLock)
            {
                if (ReferenceEquals(held, _semaphore))
                    _isRunning = false;
            }

            held.Release();
        }
    }

    /// <summary>Waits for the running load, but not for a stalled one: that load loses the gate and its revision, so a
    /// late answer from it is dropped.</summary>
    private async Task<SemaphoreSlim> EnterAsync()
    {
        while (true)
        {
            SemaphoreSlim current;
            TimeSpan wait;
            lock (_stateLock)
            {
                current = _semaphore;
                wait = _isRunning ? _stalledLoadLimit - Stopwatch.GetElapsedTime(_runningSince) : _stalledLoadLimit;
                if (wait < TimeSpan.Zero) wait = TimeSpan.Zero;
            }

            var entered = await current.WaitAsync(wait);
            lock (_stateLock)
            {
                if (ReferenceEquals(current, _semaphore))
                {
                    if (!entered)
                    {
                        if (!_isRunning || Stopwatch.GetElapsedTime(_runningSince) < _stalledLoadLimit)
                            continue;
                        current = _semaphore = new SemaphoreSlim(0, 1);
                        _revision++;
                    }

                    _isRunning = true;
                    _runningSince = Stopwatch.GetTimestamp();
                    return current;
                }
            }

            if (entered)
                current.Release();
        }
    }

    /// <summary>
    /// The single injury-change refresh path: publish the state the injury log now reports, mark the
    /// page stale, then reload it once, forced. Both the dashboard and the train page ran their own
    /// copy of this sequence.
    /// </summary>
    public Task RefreshAfterInjuryChangeAsync(
        bool hasActiveInjuries,
        Action<bool> applyHasActiveInjuries,
        Func<Task> loadAsync,
        IPageLoadAware page,
        bool discardLoadedState = true)
    {
        applyHasActiveInjuries(hasActiveInjuries);
        MarkStale(discardLoadedState);
        return RunAsync(loadAsync, page, true);
    }

    /// <summary>Marks the data stale and reloads only when the change concerns today, so a change to a past day</summary>
    /// does not disturb the current one.</summary>
    public void InvalidateAndReloadIfToday(DateOnly changedDate, Func<Task> loadAsync, IPageLoadAware page,
        bool discardLoadedState = true)
    {
        MarkStale(discardLoadedState);
        if (changedDate == DateOnly.FromDateTime(DateTime.Today)) _ = RunAsync(loadAsync, page, true);
    }

    /// <summary>True when a load has completed inside the freshness window.</summary>
    private bool IsFresh()
    {
        return HasLoaded &&
               DateTime.UtcNow - _lastLoadedAtUtc <= _freshnessWindow;
    }
}
