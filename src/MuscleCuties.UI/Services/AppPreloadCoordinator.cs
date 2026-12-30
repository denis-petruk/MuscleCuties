using MuscleCuties.Core.Services;
using MuscleCuties.UI.ViewModels.Common;
using MuscleCuties.UI.ViewModels.Cycle;
using MuscleCuties.UI.ViewModels.Dashboard;
using MuscleCuties.UI.ViewModels.Nutrition;
using MuscleCuties.UI.ViewModels.Profile;
using MuscleCuties.UI.ViewModels.Workout;
using MuscleCuties.UseCases.Features.Caching;

namespace MuscleCuties.UI.Services;

/// <summary>Loads the dashboard, then warms the other tabs and the pages behind them, at most two at a time, so the first
/// tap on a page already has content.</summary>
public sealed class AppPreloadCoordinator : IAppPreloadService, IDisposable
{
    private readonly CycleViewModel _cycle;
    private readonly DashboardViewModel _dashboard;
    private readonly NutritionViewModel _nutrition;
    private readonly ProfileViewModel _profile;
    private readonly WorkoutViewModel _workout;
    private readonly SemaphoreSlim _preloadGate = new(1, 1);
    private readonly SessionPrefetch _prefetch;
    private readonly IReadOnlyList<PrefetchJob> _subPages;
    private readonly object _stateLock = new();
    private int _revision;
    private bool? _sessionHasPlan;
    private DateTime _lastLoadedDate = DateTime.MinValue;

    private const string DashboardKey = "dashboard";
    private const string TrainKey = "train";
    private const string HistoryKey = "workout-history";

    /// <summary>Takes the tab view models, the prefetch runner and the jobs for the pages behind the tabs.</summary>
    public AppPreloadCoordinator(
        DashboardViewModel dashboard,
        CycleViewModel cycle,
        WorkoutViewModel workout,
        NutritionViewModel nutrition,
        ProfileViewModel profile,
        SessionPrefetch prefetch,
        IReadOnlyList<PrefetchJob> subPages)
    {
        _prefetch = prefetch;
        _subPages = subPages;
        _dashboard = dashboard;
        _cycle = cycle;
        _workout = workout;
        _nutrition = nutrition;
        _profile = profile;
    }

    /// <summary>The day the last full preload finished, or the minimum when any tab failed; the day-change</summary>
    /// check compares against it.</summary>
    public DateTime LastLoadedDate
    {
        get { lock (_stateLock) return _lastLoadedDate; }
    }

    public int DataRevision
    {
        get { lock (_stateLock) return _revision; }
    }

    public void Dispose()
    {
        _preloadGate.Dispose();
    }

    /// <summary>Marks every tab stale, so the next visit reloads instead of showing yesterday's data.</summary>
    public void InvalidateAll()
    {
        lock (_stateLock)
        {
            _dashboard.Invalidate();
            _cycle.Invalidate();
            _workout.Invalidate();
            _nutrition.Invalidate();
            _profile.Invalidate();
            _prefetch.Forget();
            InvalidatePreload();
        }
    }

    /// <summary>Drops every meal planned for the previous diet and marks every tab stale.</summary>
    public void NutritionSettingsSaved(string dietaryTags)
    {
        InvalidateAll();
        _nutrition.ApplySavedNutritionSettings(dietaryTags);
    }

    /// <summary>Marks only the dashboard stale, after an edit that changes nothing else.</summary>
    public void InvalidateDashboard()
    {
        lock (_stateLock)
        {
            _dashboard.Invalidate();
            _prefetch.Forget(DashboardKey);
            InvalidatePreload();
        }
    }

    /// <summary>Marks only the workout tab stale.</summary>
    public void InvalidateWorkout()
    {
        lock (_stateLock)
        {
            _workout.Invalidate();
            _prefetch.Forget(TrainKey);
            _prefetch.Forget(HistoryKey);
            InvalidatePreload();
        }
    }

    private void InvalidatePreload()
    {
        _revision++;
        _lastLoadedDate = DateTime.MinValue;
    }

    /// <summary>Loads the dashboard and then every other screen.</summary>
    public Task PreloadAllAsync() => PreloadRemainingAsync();

    /// <summary>Loads the visible tab first, because that is what the person is looking at.</summary>
    public Task PreloadDashboardAsync()
    {
        return ExecuteAsync(_dashboard);
    }

    /// <summary>Loads the dashboard first and the other screens after it. Each tab has its own load gate, so a page the
    /// person already opened is not loaded twice. The day is recorded only when every tab succeeded for the same data
    /// revision and day.</summary>
    public async Task PreloadRemainingAsync(bool hasPlan = true)
    {
        var day = DateTime.Today;
        int revision;
        lock (_stateLock)
        {
            revision = _revision;
            _sessionHasPlan = hasPlan;
        }

        await _preloadGate.WaitAsync();
        try
        {
            lock (_stateLock)
            {
                if (revision != _revision || day != DateTime.Today)
                    return;
            }

            var tabs = new[]
            {
                TabJob(DashboardKey, _dashboard), TabJob("cycle", _cycle), TabJob(TrainKey, _workout),
                TabJob("nutrition", _nutrition), TabJob("profile", _profile)
            };
            var others = tabs.Skip(1).Concat(_subPages)
                .Where(job => hasPlan || job.Key is not (TrainKey or HistoryKey));
            var fresh = await _prefetch.RunAsync(tabs[0], others);
            var allLoaded = tabs.All(tab => fresh.Contains(tab.Key));

            lock (_stateLock)
            {
                if (revision == _revision)
                    _lastLoadedDate = allLoaded && day == DateTime.Today ? day : DateTime.MinValue;
            }
        }
        finally
        {
            _preloadGate.Release();
        }
    }

    /// <summary>Stops the warm-up at sign-out, so nothing queued for the previous account starts.</summary>
    public void CancelPreload()
    {
        lock (_stateLock) _sessionHasPlan = null;
        _prefetch.Cancel();
    }

    /// <summary>Runs the warm-up again. Each tab's gate skips what is fresh, so only failed or old screens ask.</summary>
    public Task RetryAfterReconnectAsync()
    {
        bool? hasPlan;
        lock (_stateLock) hasPlan = _sessionHasPlan;
        if (hasPlan is null)
            return Task.CompletedTask;
        _prefetch.Forget();
        return PreloadRemainingAsync(hasPlan.Value);
    }

    private static PrefetchJob TabJob(string key, IPageLoadAware page) => new(key, _ => ExecuteAsync(page));

    /// <summary>Discards everything and loads it again, for pull-to-refresh and post-sign-in recovery.</summary>
    public async Task RefreshAllAsync()
    {
        InvalidateAll();
        await PreloadAllAsync();
    }

    /// <summary>Runs one page's load and reports whether it succeeded. A failure is recorded on the page and</summary>
    /// logged by type only, so preloading never throws into the startup path.</summary>
    private static async Task<bool> ExecuteAsync(IPageLoadAware page)
    {
        try
        {
            await page.LoadDataCommand.ExecuteAsync(null);
            return !page.IsLoadError;
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"[Preload] {page.GetType().Name} failed ({ex.GetType().Name}).");
            page.IsLoadError = true;
            return false;
        }
    }
}
