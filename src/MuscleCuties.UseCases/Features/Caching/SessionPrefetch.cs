namespace MuscleCuties.UseCases.Features.Caching;

/// <summary>One screen to warm up. The job returns false when its load failed.</summary>
public sealed record PrefetchJob(string Key, Func<CancellationToken, Task<bool>> RunAsync);

/// <summary>Warms the saved copies after sign-in: the first screen, then the rest in order through the shared pool. Every
/// job checks the signed-in account again before it starts, so work queued for one account never runs for another.
/// Failures are silent: the page loads itself when it is opened.</summary>
public sealed class SessionPrefetch(
    ScreenPrefetcher pool,
    TimeProvider clock,
    Func<CancellationToken, Task<Guid?>> accountIdProvider,
    Func<Func<Task>, Task>? dispatch = null)
{
    /// <summary>A screen refreshed more recently than this is skipped.</summary>
    public static readonly TimeSpan MinimumAge = TimeSpan.FromMinutes(1);

    /// <summary>How long the other screens wait for the first one.</summary>
    public static readonly TimeSpan FirstScreenLimit = TimeSpan.FromSeconds(4);

    private readonly object _sync = new();
    private readonly Dictionary<(Guid Account, string Key), DateTimeOffset> _refreshedAt = [];
    private CancellationTokenSource _session = new();

    /// <summary>Runs the first job, then the others. Returns the keys that are fresh for the account that started
    /// the run; it is empty when nobody is signed in or the run was cancelled.</summary>
    public async Task<IReadOnlySet<string>> RunAsync(PrefetchJob first, IEnumerable<PrefetchJob> others)
    {
        ArgumentNullException.ThrowIfNull(first);
        ArgumentNullException.ThrowIfNull(others);

        CancellationToken token;
        lock (_sync) token = _session.Token;
        var fresh = new HashSet<string>(StringComparer.Ordinal);
        try
        {
            if (await accountIdProvider(token).ConfigureAwait(false) is not { } account || account == Guid.Empty)
                return fresh;

            var firstRun = pool.PrefetchAsync([Guarded(first, account, fresh)], token);
            await Task.WhenAny(firstRun, Task.Delay(FirstScreenLimit, clock, token)).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            await pool.PrefetchAsync(others.Select(job => Guarded(job, account, fresh)), token).ConfigureAwait(false);
            await firstRun.ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            return new HashSet<string>();
        }

        lock (_sync) return token.IsCancellationRequested ? new HashSet<string>() : fresh;
    }

    /// <summary>Stops everything queued or running and forgets what was refreshed. Called at sign-out.</summary>
    public void Cancel()
    {
        CancellationTokenSource previous;
        lock (_sync)
        {
            previous = _session;
            _session = new CancellationTokenSource();
            _refreshedAt.Clear();
        }

        previous.Cancel();
    }

    /// <summary>Forgets that a screen was refreshed, after its data changed. No key means every screen.</summary>
    public void Forget(string? key = null)
    {
        lock (_sync)
        {
            foreach (var entry in _refreshedAt.Keys.Where(entry => key is null || entry.Key == key).ToArray())
                _refreshedAt.Remove(entry);
        }
    }

    private Func<CancellationToken, Task> Guarded(PrefetchJob job, Guid account, HashSet<string> fresh) =>
        async token =>
        {
            if (await accountIdProvider(token).ConfigureAwait(false) != account)
                return;

            lock (_sync)
            {
                token.ThrowIfCancellationRequested();
                if (_refreshedAt.TryGetValue((account, job.Key), out var at) && clock.GetUtcNow() - at < MinimumAge)
                {
                    fresh.Add(job.Key);
                    return;
                }
            }

            var succeeded = false;
            Func<Task> run = async () => succeeded = await job.RunAsync(token);
            // Only waiting stops on cancellation: a request already sent finishes, and the cache drops its answer.
            await (dispatch is null ? run() : dispatch(run)).WaitAsync(token).ConfigureAwait(false);

            lock (_sync)
            {
                if (!succeeded || token.IsCancellationRequested)
                    return;
                _refreshedAt[(account, job.Key)] = clock.GetUtcNow();
                fresh.Add(job.Key);
            }
        };
}
