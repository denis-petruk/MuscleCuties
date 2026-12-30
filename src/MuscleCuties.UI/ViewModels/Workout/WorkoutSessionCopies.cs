using MuscleCuties.UI.Services.Localization;
using MuscleCuties.UseCases.Features.Caching;
using MuscleCuties.UseCases.Features.Workout.ActiveSession;
using MuscleCuties.UseCases.Features.Workout.Session.Contracts;
using ActiveWorkoutSessionSnapshot = MuscleCuties.UseCases.Features.Workout.ActiveSession.ActiveWorkoutSessionSnapshot;

namespace MuscleCuties.UI.ViewModels.Workout;

/// <summary>The workout in progress as this phone last knew it: its identity, its clock and its exercises with every
/// set the server has confirmed. Unsaved inputs live in the protected draft, never here.</summary>
public sealed record ActiveWorkoutCopy(ReadySessionRoute Route, DateTime StartedAtUtc, int ConfirmedActiveSeconds,
    WorkoutSessionDetailDto Detail);

/// <summary>Today's known workouts, plus the one in progress.</summary>
public sealed record WorkoutDetailCopies(IReadOnlyList<WorkoutSessionDetailDto> Days, ActiveWorkoutCopy? Active);

/// <summary>What the session page is opened with: the session identity and the start request already on its way. The
/// page paints first and waits for the answer only inside the buttons that write.</summary>
public sealed class WorkoutOpening
{
    private readonly Func<Task<ActiveWorkoutSessionSnapshot>> _ask;

    /// <summary>Sends the start once. <paramref name="ask"/> must be safe to repeat: it carries one request identity.</summary>
    public WorkoutOpening(ReadySessionRoute route, Func<Task<ActiveWorkoutSessionSnapshot>> ask)
    {
        Route = route;
        _ask = ask;
        Answer = ask();
    }

    /// <summary>The session the start asked for.</summary>
    public ReadySessionRoute Route { get; }

    /// <summary>The server's answer to the latest attempt.</summary>
    public Task<ActiveWorkoutSessionSnapshot> Answer { get; private set; }

    /// <summary>The current answer, or a repeat of the same request after a failed one.</summary>
    public Task<ActiveWorkoutSessionSnapshot> AnswerOrRepeat()
    {
        if (Answer.IsFaulted || Answer.IsCanceled) Answer = _ask();
        return Answer;
    }
}

/// <summary>Holds the workouts Today and Train already know, so the session page opens with its exercises. Kept in
/// memory and in the encrypted per-account screen cache, for the local day only.</summary>
public sealed class WorkoutSessionCopies(
    Func<int, CancellationToken, Task<WorkoutSessionDetailDto>> read,
    CachedScreen<WorkoutDetailCopies> screen,
    Func<CancellationToken, Task<Guid?>> account,
    TimeProvider clock)
{
    private const int MaximumDays = 10;
    private readonly SemaphoreSlim _writes = new(1, 1);
    private readonly object _gate = new();
    private readonly Dictionary<int, Task> _reading = [];
    private readonly Dictionary<int, (string Stamp, DateTimeOffset At)> _fresh = [];
    private static readonly TimeSpan FreshFor = TimeSpan.FromMinutes(5);
    private int _revision;

    /// <summary>The workout in progress, or null.</summary>
    public ActiveWorkoutCopy? Active => screen.Current?.Active;

    /// <summary>Raised when the workout in progress, or how far it is, changed.</summary>
    public event Action? ActiveChanged;

    /// <summary>How far the workout in progress is and how long it was planned to take, or null when this phone does
    /// not know that session.</summary>
    public (int Done, int Total, decimal? Minutes)? Progress(Guid? sessionId) =>
        Active is { } active && sessionId == active.Route.SessionId && active.Detail.Exercises.Count > 0
            ? (active.Detail.Exercises.Count(exercise => exercise.IsLogged), active.Detail.Exercises.Count,
                active.Detail.EstimatedTotalMinutes)
            : null;

    /// <summary>The status line Today and Train share for a workout in progress.</summary>
    public static string ProgressText((int Done, int Total, decimal? Minutes)? progress) => progress is { } known
        ? UiTextCatalog.Format("Workout_Ready_InProgressFormat", known.Done, known.Total)
        : UiTextCatalog.Get("Workout_Ready_InProgress");

    /// <summary>The action for a workout in progress: once every exercise is done, only review and save is left.</summary>
    public static string ResumeText((int Done, int Total, decimal? Minutes)? progress) => UiTextCatalog.Get(
        progress is { } known && known.Done == known.Total
            ? "Workout_Overview_ReviewSave"
            : "Workout_Overview_ResumeWorkout");

    /// <summary>The known workout for a day. A workout in progress is the only source for its own day.</summary>
    public WorkoutSessionDetailDto? Peek(int workoutDayId) => screen.Current is not { } copies ? null
        : copies.Active is { } active && active.Route.DayId == workoutDayId ? active.Detail
        : copies.Days.FirstOrDefault(day => day.WorkoutDayId == workoutDayId);

    /// <summary>Keeps the workout Today and Train offer ready to open: its plan for a Start, the session itself for a
    /// Resume. Only reads; an unchanged offer is read again after a few minutes.</summary>
    public async Task FollowAsync(ReadyWorkoutState state, Func<Guid, Task<ActiveWorkoutSessionSnapshot?>> readSession)
    {
        try
        {
            await ChangeAsync(null);
            if (state.IsOffline) return;
            if (state.CanStart && state.BoundDayId is int day)
            {
                if (Active is not null) await KeepActiveAsync(null); // Finished or stopped on another device.
                var stamp = $"{state.PlanVersion}:{state.InspectedStamp}";
                lock (_gate)
                {
                    if (Peek(day) is not null && _fresh.TryGetValue(day, out var last) && last.Stamp == stamp &&
                        clock.GetUtcNow() - last.At < FreshFor) return;
                    _fresh[day] = (stamp, clock.GetUtcNow());
                }
                await WarmAsync([day]);
            }
            else if (state.CanResume && state.LockedSessionDayId is int lockedDay && state.ActiveSessionId is Guid id &&
                     state.OccurrenceId is Guid occurrence && Active?.Route.SessionId != id)
            {
                var revision = Volatile.Read(ref _revision);
                var session = await readSession(id);
                if (session is not { IsCompleted: false, IsCanceled: false, CompletedAtUtc: null } ||
                    session.SessionId != id || session.OccurrenceId != occurrence ||
                    session.PlannedWorkoutDayId != lockedDay) return;
                var detail = await read(lockedDay, CancellationToken.None);
                if (revision == Volatile.Read(ref _revision) && Active?.Route.SessionId != id)
                    await KeepActiveAsync(new ActiveWorkoutCopy(new ReadySessionRoute(lockedDay, id, occurrence),
                        session.StartedAtUtc, session.ConfirmedActiveSeconds, detail));
            }
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Trace.WriteLine($"[WorkoutCopies] Follow failed ({exception.GetType().Name}).");
        }
    }

    /// <summary>Reads these days in the background; a failed read keeps the copy already held.</summary>
    public async Task WarmAsync(IEnumerable<int> workoutDayIds, bool onlyMissing = false)
    {
        try
        {
            await ChangeAsync(null);
            foreach (var day in workoutDayIds.Where(id => id > 0).Distinct().Take(MaximumDays).ToArray())
            {
                if (onlyMissing && Peek(day) is not null) continue;
                Task reading;
                lock (_gate)
                {
                    if (!_reading.TryGetValue(day, out reading!))
                        _reading[day] = reading = ReadDayAsync(day);
                }
                await reading;
            }
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Trace.WriteLine($"[WorkoutCopies] Warm failed ({exception.GetType().Name}).");
        }
    }

    private async Task ReadDayAsync(int day)
    {
        await Task.Yield();
        try
        {
            var revision = Volatile.Read(ref _revision);
            var detail = await read(day, CancellationToken.None);
            if (revision == Volatile.Read(ref _revision) && detail.WorkoutDayId == day) await KeepAsync(detail);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Trace.WriteLine($"[WorkoutCopies] Day unavailable ({exception.GetType().Name}).");
        }
        finally
        {
            lock (_gate) _reading.Remove(day);
        }
    }

    /// <summary>Keeps the latest answer for one day.</summary>
    public Task KeepAsync(WorkoutSessionDetailDto detail) => ChangeAsync(copies => copies with
    {
        Days = [detail, .. copies.Days.Where(day => day.WorkoutDayId != detail.WorkoutDayId).Take(MaximumDays - 1)]
    });

    /// <summary>Keeps the workout in progress, or drops it with null once it is finished or stopped.</summary>
    public Task KeepActiveAsync(ActiveWorkoutCopy? active) => ChangeAsync(copies => copies with { Active = active });

    /// <summary>Forgets a day whose prescription the server no longer accepts.</summary>
    public Task ForgetAsync(int workoutDayId)
    {
        lock (_gate) _fresh.Remove(workoutDayId);
        return ChangeAsync(copies => new WorkoutDetailCopies(
            copies.Days.Where(day => day.WorkoutDayId != workoutDayId).ToArray(),
            copies.Active?.Route.DayId == workoutDayId ? null : copies.Active));
    }

    /// <summary>Drops everything in memory on sign-out; the encrypted store is wiped by the sign-out path.</summary>
    public void Reset()
    {
        Interlocked.Increment(ref _revision);
        lock (_gate) _fresh.Clear();
        screen.Reset();
    }

    private async Task ChangeAsync(Func<WorkoutDetailCopies, WorkoutDetailCopies>? change)
    {
        var revision = Volatile.Read(ref _revision);
        await _writes.WaitAsync();
        var before = Active;
        try
        {
            if (await account(CancellationToken.None) is not Guid owner || owner == Guid.Empty ||
                revision != Volatile.Read(ref _revision)) return;
            var scope = new ScreenScope(owner, DateOnly.FromDateTime(clock.GetLocalNow().DateTime));
            if (screen.Scope != scope) await screen.HydrateAsync(scope);
            if (change is null || revision != Volatile.Read(ref _revision)) return;
            await screen.ApplyLocalWriteAsync(scope, current => change(current ?? new WorkoutDetailCopies([], null)));
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Trace.WriteLine($"[WorkoutCopies] Update failed ({exception.GetType().Name}).");
        }
        finally
        {
            _writes.Release();
        }
        if (!ReferenceEquals(before, Active)) ActiveChanged?.Invoke();
    }
}
