using MuscleCuties.UseCases.Features.Caching;
using Xunit;

namespace MuscleCuties.Mobile.Contracts.Tests;

/// <summary>The warm-up after sign-in: the first screen first, two at a time, nothing for another account, nothing after
/// sign-out, nothing that was refreshed a moment ago.</summary>
public sealed class SessionPrefetchTests
{
    private static readonly Guid Account = Guid.Parse("55555555-5555-5555-5555-555555555555");
    private static readonly Guid Other = Guid.Parse("66666666-6666-6666-6666-666666666666");
    private readonly MovableClock _clock = new() { Utc = new DateTimeOffset(2026, 12, 22, 10, 0, 0, TimeSpan.Zero) };
    private readonly List<string> _started = [];
    private Guid? _account = Account;

    [Fact]
    public async Task TheDashboardFinishesBeforeTheOtherScreensStartAndTheyKeepTheirOrder()
    {
        var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var prefetch = Build();

        var run = prefetch.RunAsync(Job("dashboard", () => gate.Task), [Job("cycle"), Job("train"), Job("nutrition")]);
        await Task.Delay(50);
        Assert.Equal(["dashboard"], Started());

        gate.SetResult(true);
        var fresh = await run;
        Assert.Equal(["dashboard", "cycle", "train", "nutrition"], Started());
        Assert.Equal(4, fresh.Count);
    }

    [Fact]
    public async Task AtMostTwoRunAtOnce()
    {
        int running = 0, peak = 0;
        async Task<bool> Work()
        {
            var now = Interlocked.Increment(ref running);
            lock (_started) peak = Math.Max(peak, now);
            await Task.Delay(20);
            Interlocked.Decrement(ref running);
            return true;
        }

        await Build().RunAsync(Job("dashboard", Work), Enumerable.Range(0, 6).Select(index => Job($"page-{index}", Work)));

        Assert.Equal(2, peak);
    }

    [Fact]
    public async Task AScreenRefreshedLessThanAMinuteAgoIsSkipped()
    {
        var prefetch = Build();
        await prefetch.RunAsync(Job("dashboard"), [Job("cycle")]);
        _clock.Utc += TimeSpan.FromSeconds(59);
        Assert.Contains("cycle", await prefetch.RunAsync(Job("dashboard"), [Job("cycle")]));
        Assert.Equal(["dashboard", "cycle"], Started());

        prefetch.Forget("cycle");
        await prefetch.RunAsync(Job("dashboard"), [Job("cycle")]);
        Assert.Equal(["dashboard", "cycle", "cycle"], Started());

        _clock.Utc += TimeSpan.FromSeconds(61);
        await prefetch.RunAsync(Job("dashboard"), [Job("cycle")]);
        Assert.Equal(5, Started().Length);
    }

    [Fact]
    public async Task WorkQueuedForOneAccountNeverRunsForAnother()
    {
        var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var run = Build().RunAsync(Job("dashboard", () => gate.Task), [Job("cycle"), Job("train")]);
        await Task.Delay(30);
        _account = Other;
        gate.SetResult(true);
        await run;
        Assert.Equal(["dashboard"], Started());
    }

    [Fact]
    public async Task SignOutCancelsWhatIsQueued()
    {
        var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var prefetch = Build();
        var run = prefetch.RunAsync(Job("dashboard", () => gate.Task), [Job("cycle"), Job("train")]);
        await Task.Delay(30);

        prefetch.Cancel();
        Assert.Empty(await run.WaitAsync(TimeSpan.FromSeconds(5)));
        gate.SetResult(true);
        await Task.Delay(30);
        Assert.Equal(["dashboard"], Started());
    }

    [Fact]
    public async Task NobodySignedInLoadsNothing()
    {
        _account = null;
        Assert.Empty(await Build().RunAsync(Job("dashboard"), [Job("cycle")]));
        Assert.Empty(Started());
    }

    [Fact]
    public async Task AFailureIsSilentAndDoesNotStopTheRest()
    {
        var fresh = await Build().RunAsync(
            Job("dashboard", () => throw new HttpRequestException("offline")),
            [Job("cycle", () => Task.FromResult(false)), Job("train")]);
        Assert.Equal(["train"], fresh);
        Assert.Equal(["dashboard", "cycle", "train"], Started());
    }

    private SessionPrefetch Build() => new(new ScreenPrefetcher(2), _clock, _ => Task.FromResult(_account));

    private string[] Started()
    {
        lock (_started) return [.. _started];
    }

    private PrefetchJob Job(string key, Func<Task<bool>>? work = null) => new(key, _ =>
    {
        lock (_started) _started.Add(key);
        return work?.Invoke() ?? Task.FromResult(true);
    });
}
