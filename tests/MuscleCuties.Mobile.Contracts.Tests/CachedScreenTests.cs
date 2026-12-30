using MuscleCuties.UseCases.Features.Caching;
using TestPayload = MuscleCuties.Mobile.Contracts.Tests.ScreenSnapshotCacheTests.TestPayload;
using Xunit;

namespace MuscleCuties.Mobile.Contracts.Tests;

/// <summary>The view-model helper: hydrate, refresh, apply only on change, keep old content on failure, drop superseded
/// results, collapse overlaps, protect optimistic writes, and the bounded prefetcher.</summary>
public sealed class CachedScreenTests
{
    private static readonly Guid AccountA = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid AccountB = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly DateOnly Today = new(2026, 12, 22);
    private static readonly ScreenScope TodayScope = new(AccountA, Today, "en-US");

    [Fact]
    public async Task HydrateIsEmptyBeforeAnyLiveAnswerThenRestoresAfterRestart()
    {
        using var rig = new CacheRig();
        await rig.Cache.ActivateAccountAsync(AccountA);
        var screen = Screen(rig);

        Assert.Null(await screen.HydrateAsync(TodayScope));
        Assert.False(screen.HasLoaded);
        Assert.Equal(ScreenFreshness.Empty, screen.Freshness);

        var applied = new List<TestPayload>();
        var result = await screen.RefreshAsync(TodayScope, _ => Task.FromResult(new TestPayload(2000, "v1")), applied.Add);
        Assert.Equal(ScreenRefreshResult.Applied, result);
        Assert.Single(applied);
        Assert.Equal(ScreenFreshness.Live, screen.Freshness);

        // A new screen object, as after an app restart, shows the saved copy at once.
        var restarted = Screen(rig);
        var cached = await restarted.HydrateAsync(TodayScope);
        Assert.Equal(2000, cached!.Calories);
        Assert.True(restarted.HasLoaded);
        Assert.Equal(ScreenFreshness.Cached, restarted.Freshness);
    }

    [Fact]
    public async Task UnchangedAnswerIsSavedButNotShownAgain()
    {
        using var rig = new CacheRig();
        await rig.Cache.ActivateAccountAsync(AccountA);
        var screen = Screen(rig);
        var applied = new List<TestPayload>();
        await screen.RefreshAsync(TodayScope, _ => Task.FromResult(new TestPayload(2000, "same")), applied.Add);

        var result = await screen.RefreshAsync(TodayScope, _ => Task.FromResult(new TestPayload(2000, "same")), applied.Add);

        Assert.Equal(ScreenRefreshResult.Unchanged, result);
        Assert.Single(applied);
    }

    [Fact]
    public async Task OfflineFailureKeepsOldContentAndReportsStale()
    {
        using var rig = new CacheRig();
        await rig.Cache.ActivateAccountAsync(AccountA);
        var screen = Screen(rig);
        await screen.RefreshAsync(TodayScope, _ => Task.FromResult(new TestPayload(2000, "kept")));

        var result = await screen.RefreshAsync(TodayScope,
            _ => Task.FromException<TestPayload>(new HttpRequestException("offline")));

        Assert.Equal(ScreenRefreshResult.Offline, result);
        Assert.Equal(2000, screen.Current!.Calories);
        Assert.Equal(ScreenFreshness.Stale, screen.Freshness);
    }

    [Fact]
    public async Task OtherFailureKeepsOldContent()
    {
        using var rig = new CacheRig();
        await rig.Cache.ActivateAccountAsync(AccountA);
        var screen = Screen(rig);
        await screen.RefreshAsync(TodayScope, _ => Task.FromResult(new TestPayload(2000, "kept")));

        var result = await screen.RefreshAsync(TodayScope,
            _ => Task.FromException<TestPayload>(new InvalidOperationException("server 500")));

        Assert.Equal(ScreenRefreshResult.Failed, result);
        Assert.Equal(2000, screen.Current!.Calories);
    }

    [Fact]
    public async Task SnapshotOlderThanTheStaleWindowIsShownAsStale()
    {
        using var rig = new CacheRig();
        await rig.Cache.ActivateAccountAsync(AccountA);
        await Screen(rig).RefreshAsync(TodayScope, _ => Task.FromResult(new TestPayload(2000, "old")));

        rig.Clock.Utc = rig.Clock.Utc.AddHours(13);
        var restarted = Screen(rig);
        await restarted.HydrateAsync(TodayScope);

        Assert.Equal(ScreenFreshness.Stale, restarted.Freshness);
    }

    [Fact]
    public async Task ResultForAnotherDayIsDroppedAndYesterdaysTotalsAreNotShown()
    {
        using var rig = new CacheRig();
        await rig.Cache.ActivateAccountAsync(AccountA);
        var screen = Screen(rig);
        await screen.RefreshAsync(TodayScope, _ => Task.FromResult(new TestPayload(2000, "yesterday")));

        var tomorrow = new ScreenScope(AccountA, Today.AddDays(1), "en-US");
        Assert.Null(await screen.HydrateAsync(tomorrow));

        Assert.Null(screen.Current);
        Assert.Equal(ScreenFreshness.Empty, screen.Freshness);
        Assert.False(screen.HasLoaded);
    }

    [Fact]
    public async Task SupersededFetchForAnotherDayIsNeverApplied()
    {
        using var rig = new CacheRig();
        await rig.Cache.ActivateAccountAsync(AccountA);
        var screen = Screen(rig);
        var server = new TaskCompletionSource<TestPayload>();
        var applied = new List<TestPayload>();

        var refresh = screen.RefreshAsync(TodayScope, _ => server.Task, applied.Add);
        await screen.HydrateAsync(new ScreenScope(AccountA, Today.AddDays(1), "en-US"));
        server.SetResult(new TestPayload(1500, "late answer"));

        Assert.Equal(ScreenRefreshResult.Superseded, await refresh);
        Assert.Empty(applied);
        Assert.Null(screen.Current);
        Assert.Null(await rig.Cache.LoadScreenSnapshotAsync<TestPayload>(AccountA,
            new ScreenSnapshotKey("dashboard", Today, "en-US")));
    }

    [Fact]
    public async Task SupersededFetchForAnotherAccountIsNeverApplied()
    {
        using var rig = new CacheRig();
        await rig.Cache.ActivateAccountAsync(AccountA);
        var screen = Screen(rig);
        var server = new TaskCompletionSource<TestPayload>();
        var applied = new List<TestPayload>();

        var refresh = screen.RefreshAsync(TodayScope, _ => server.Task, applied.Add);
        await screen.HydrateAsync(new ScreenScope(AccountB, Today, "en-US"));
        server.SetResult(new TestPayload(1500, "A's answer"));

        Assert.Equal(ScreenRefreshResult.Superseded, await refresh);
        Assert.Empty(applied);
        Assert.Null(screen.Current);
    }

    [Fact]
    public async Task WipeDuringFetchDropsTheAnswerAndWritesNothing()
    {
        using var rig = new CacheRig();
        await rig.Cache.ActivateAccountAsync(AccountA);
        var screen = Screen(rig);
        var server = new TaskCompletionSource<TestPayload>();
        var applied = new List<TestPayload>();

        var refresh = screen.RefreshAsync(TodayScope, _ => server.Task, applied.Add);
        await rig.Cache.ClearAsync(); // sign-out without a screen reset
        server.SetResult(new TestPayload(1500, "after sign-out"));

        Assert.Equal(ScreenRefreshResult.Superseded, await refresh);
        Assert.Empty(applied);
        Assert.Empty(rig.ScreenFiles());
    }

    [Fact]
    public async Task ResetCancelsTheFetch()
    {
        using var rig = new CacheRig();
        await rig.Cache.ActivateAccountAsync(AccountA);
        var screen = Screen(rig);
        var started = new TaskCompletionSource();

        var refresh = screen.RefreshAsync(TodayScope, async ct =>
        {
            started.TrySetResult();
            await Task.Delay(Timeout.Infinite, ct);
            return new TestPayload(1, "never");
        });
        await started.Task;
        screen.Reset();

        Assert.Equal(ScreenRefreshResult.Cancelled, await refresh);
        Assert.Null(screen.Current);
        Assert.False(screen.HasLoaded);
    }

    [Fact]
    public async Task OverlappingRefreshesCollapseIntoOneFetch()
    {
        using var rig = new CacheRig();
        await rig.Cache.ActivateAccountAsync(AccountA);
        var screen = Screen(rig);
        var server = new TaskCompletionSource<TestPayload>();
        var calls = 0;

        var first = screen.RefreshAsync(TodayScope, _ => { calls++; return server.Task; });
        var second = screen.RefreshAsync(TodayScope, _ => { calls++; return server.Task; });
        server.SetResult(new TestPayload(2000, "once"));

        Assert.Equal(1, calls);
        Assert.Equal(ScreenRefreshResult.Applied, await first);
        Assert.Equal(ScreenRefreshResult.Applied, await second);
    }

    [Fact]
    public async Task OptimisticWriteIsNotOverwrittenByAnEarlierFetch()
    {
        using var rig = new CacheRig();
        await rig.Cache.ActivateAccountAsync(AccountA);
        var screen = Screen(rig);
        var oldServer = new TaskCompletionSource<TestPayload>();
        var applied = new List<TestPayload>();
        var calls = 0;

        var refresh = screen.RefreshAsync(TodayScope, _ =>
        {
            calls++;
            // First answer predates the edit; the retry (after the edit reached the server) is current.
            return calls == 1 ? oldServer.Task : Task.FromResult(new TestPayload(900, "edited"));
        }, applied.Add);

        await screen.ApplyLocalWriteAsync(TodayScope, _ => new TestPayload(800, "edited locally"));
        oldServer.SetResult(new TestPayload(700, "before edit"));

        Assert.Equal(ScreenRefreshResult.Applied, await refresh);
        Assert.Equal(2, calls);
        Assert.DoesNotContain(applied, payload => payload.Calories == 700);
        Assert.Equal(900, screen.Current!.Calories);
    }

    [Fact]
    public async Task OptimisticWriteSurvivesWhenTheRetryIsAlsoStale()
    {
        using var rig = new CacheRig();
        await rig.Cache.ActivateAccountAsync(AccountA);
        var screen = Screen(rig);
        var applied = new List<TestPayload>();
        var calls = 0;

        // An edit lands during every attempt, so no answer can be shown without overwriting it.
        var refresh = screen.RefreshAsync(TodayScope, ct =>
        {
            calls++;
            _ = screen.ApplyLocalWriteAsync(TodayScope, _ => new TestPayload(800 + calls, "edited locally"));
            return Task.FromResult(new TestPayload(700, "before edit"));
        }, applied.Add);

        Assert.Equal(ScreenRefreshResult.Discarded, await refresh);
        Assert.Equal(2, calls);
        Assert.Equal(802, screen.Current!.Calories);
        Assert.Empty(applied);
    }

    [Fact]
    public async Task OptimisticWriteIsSavedAsTheSnapshot()
    {
        using var rig = new CacheRig();
        await rig.Cache.ActivateAccountAsync(AccountA);
        var screen = Screen(rig);
        await screen.HydrateAsync(TodayScope); // a write needs the screen's scope first
        await screen.ApplyLocalWriteAsync(TodayScope, _ => new TestPayload(640, "logged"));

        var restarted = Screen(rig);
        Assert.Equal(640, (await restarted.HydrateAsync(TodayScope))!.Calories);
    }

    [Fact]
    public async Task LocalWriteForAnotherScopeIsRefused()
    {
        using var rig = new CacheRig();
        await rig.Cache.ActivateAccountAsync(AccountA);
        var screen = Screen(rig);
        await screen.HydrateAsync(TodayScope);

        var written = await screen.ApplyLocalWriteAsync(new ScreenScope(AccountA, Today.AddDays(1), "en-US"),
            _ => new TestPayload(1, "wrong day"));

        Assert.Null(written);
        Assert.Null(screen.Current);
    }

    [Fact]
    public void PhotoAndCapitalisedScreenNamesAreRefusedByTheHelper()
    {
        using var rig = new CacheRig();
        Assert.Throws<ArgumentException>(() =>
            new CachedScreen<TestPayload>(rig.Cache, rig.Clock, "photo-vault", 1));
        Assert.Throws<ArgumentException>(() =>
            new CachedScreen<TestPayload>(rig.Cache, rig.Clock, "Dashboard", 1));
    }

    [Fact]
    public async Task MarkLoadedWithoutContentStopsTheCover()
    {
        using var rig = new CacheRig();
        await rig.Cache.ActivateAccountAsync(AccountA);
        var screen = Screen(rig);

        screen.MarkLoaded();

        Assert.True(screen.HasLoaded);
        Assert.Null(screen.Current);
    }

    [Fact]
    public async Task PrefetchRunsWithTheConcurrencyLimit()
    {
        var prefetcher = new ScreenPrefetcher(2);
        var gate = new object();
        var running = 0;
        var highest = 0;
        var jobs = Enumerable.Range(0, 6).Select<int, Func<CancellationToken, Task>>(_ => async ct =>
        {
            lock (gate)
            {
                running++;
                highest = Math.Max(highest, running);
            }

            await Task.Delay(20, ct);
            lock (gate) running--;
        }).ToList();

        var result = await prefetcher.PrefetchAsync(jobs);

        Assert.Equal(new ScreenPrefetchResult(6, 0, 0), result);
        Assert.Equal(2, highest);
    }

    [Fact]
    public async Task PrefetchFailuresAreCountedNotThrown()
    {
        var prefetcher = new ScreenPrefetcher(3);
        var jobs = new Func<CancellationToken, Task>[]
        {
            _ => Task.CompletedTask,
            _ => throw new InvalidOperationException("boom"),
            _ => Task.CompletedTask
        };

        var result = await prefetcher.PrefetchAsync(jobs);

        Assert.Equal(new ScreenPrefetchResult(2, 1, 0), result);
    }

    [Fact]
    public async Task CancelAllStopsRunningAndWaitingPrefetches()
    {
        var prefetcher = new ScreenPrefetcher(1);
        var jobs = Enumerable.Range(0, 4)
            .Select<int, Func<CancellationToken, Task>>(_ => ct => Task.Delay(Timeout.Infinite, ct))
            .ToList();

        var run = prefetcher.PrefetchAsync(jobs);
        await Task.Delay(30);
        prefetcher.CancelAll();

        var result = await run;
        Assert.Equal(0, result.Completed);
        Assert.Equal(4, result.Cancelled);

        // A later prefetch is not affected by the earlier sign-out.
        var later = await prefetcher.PrefetchAsync([_ => Task.CompletedTask]);
        Assert.Equal(1, later.Completed);
    }

    private static CachedScreen<TestPayload> Screen(CacheRig rig) =>
        new(rig.Cache, rig.Clock, "dashboard", 1, dateBound: true, cultureBound: true);
}
