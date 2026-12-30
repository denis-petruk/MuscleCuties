using System.Text.Json;
using MuscleCuties.Core.Services.Auth;
using MuscleCuties.UseCases.Features.Workout.ActiveSession;

namespace MuscleCuties.UI.ViewModels.Workout;

public sealed record ReadySessionRoute(int DayId, Guid SessionId, Guid OccurrenceId);


/// <summary>One explicit start or resume at a time, shared by Today and Workout. A second tap on either tab while an
/// open is in flight sends nothing, so two pages or two sessions can never come from one intent.</summary>
public sealed class WorkoutStartIntent(
    Func<Guid, Task<ActiveWorkoutSessionSnapshot?>>? read = null,
    Func<StartWorkoutSessionCommand, Task<ActiveWorkoutSessionSnapshot>>? start = null,
    Func<ReadySessionRoute, Task>? navigate = null, ITokenStorage? securePending = null,
    WorkoutSessionCopies? copies = null, Func<ReadySessionRoute, WorkoutOpening?, Task>? openNow = null)
{
    private readonly object _gate = new();
    private string? _inFlightKey;
    private (Guid Account, StartWorkoutSessionCommand Command)? _pending;

    /// <summary>Persists an explicit root action before navigation. An unacknowledged request keeps its identity;
    /// a resume only reads. Neither a cached decision nor a guessed day may authorize a write.</summary>
    public async Task<bool> OpenReadyAsync(ReadyWorkoutState state, int displayedDay,
        Func<CancellationToken, Task<Guid?>>? currentAccount, Func<bool> stillCurrent)
    {
        if (read is null || navigate is null || currentAccount is null || !stillCurrent() ||
            state.IsOffline || displayedDay <= 0 ||
            state.OccurrenceId is not Guid occurrence || occurrence == Guid.Empty ||
            !(state.CanStart ^ state.CanResume)) return false;
        if (state.CanResume)
        {
            // The locked session can outlive the candidate menu. Ask for that exact session only;
            // the authenticated snapshot must agree on both identities and the displayed day.
            if (state.ActiveSessionId is not Guid exact || exact == Guid.Empty ||
                state.LockedSessionDayId != displayedDay)
                return false;
            var resumed = false;
            var acquiredResume = await RunAsync(KeyFor(occurrence, displayedDay), async () =>
            {
                if (await currentAccount(default) is not Guid owner || owner == Guid.Empty || !stillCurrent()) return;
                if (openNow is not null && copies?.Active?.Route == new ReadySessionRoute(displayedDay, exact, occurrence))
                {
                    // The phone holds this very session. The page shows it and does the same exact read itself.
                    await openNow(new(displayedDay, exact, occurrence), null);
                    resumed = true;
                    return;
                }
                var active = await read(exact);
                if (active is not { IsCompleted: false, IsCanceled: false, CompletedAtUtc: null } ||
                    active.SessionId != exact || active.OccurrenceId != occurrence || active.PlannedWorkoutDayId != displayedDay ||
                    await currentAccount(default) != owner || !stillCurrent()) return;
                await navigate(new(displayedDay, exact, occurrence));
                resumed = true;
            });
            return !acquiredResume || resumed;
        }
        // A pending write blocks only a new Start. Resume above just reads the exact locked session, and the
        // server reports that session's open timing interval (always left by a process kill) as its pending write.
        if (start is null || state.PendingWriteId.HasValue || state.ActiveSessionId is not null ||
            state.PlanId is not Guid plan || plan == Guid.Empty ||
            state.RevisionId is not Guid revision || revision == Guid.Empty || state.PlanVersion is not > 0 ||
            state.BoundDayId != displayedDay) return false;
        var ok = false;
        var acquired = await RunAsync(KeyFor(occurrence, displayedDay), async () =>
        {
            if (await currentAccount(default) is not Guid account || account == Guid.Empty || !stillCurrent()) return;
            var storageKey = $"workout.ready.start.{account:N}";
            if (_pending?.Account != account)
            {
                _pending = null;
                if (securePending is not null && await securePending.GetAsync(storageKey) is { } saved)
                {
                    try
                    {
                        var old = JsonSerializer.Deserialize<StartWorkoutSessionCommand>(saved);
                        if (old?.ReadyBinding is not null) _pending = (account, old);
                    }
                    catch (JsonException) { return; }
                }
            }
            var binding = new ReadySessionBinding(plan, revision, state.PlanVersion.Value, occurrence,
                state.InspectedStamp);
            var retry = _pending is { } pending && pending.Command.ReadyBinding == binding &&
                pending.Command.PlannedWorkoutDayId == displayedDay;
            var id = Guid.NewGuid();
            var command = retry ? _pending!.Value.Command : new StartWorkoutSessionCommand(
                id.ToString("N"), id, "Workout", DateTime.UtcNow, PlannedWorkoutDayId: displayedDay, ReadyBinding: binding);
            if (!retry && _pending is { } prior && await read(prior.Command.SessionId) is
                { IsCompleted: false, IsCanceled: false, CompletedAtUtc: null }) return;
            if (!retry && securePending is not null)
                await securePending.SetAsync(storageKey, JsonSerializer.Serialize(command));
            _pending = (account, command);
            if (openNow is not null && copies?.Peek(displayedDay) is not null)
            {
                if (!stillCurrent() || await currentAccount(default) != account) return;
                var asked = retry;
                var opening = new WorkoutOpening(new(displayedDay, command.SessionId, occurrence), AskAsync);
                ok = true;
                await openNow(opening.Route, opening);
                // The page owns the answer and its failure. The gate stays closed until it is known, so a second
                // tap cannot send another start.
                try { await opening.Answer; }
                catch (Exception exception) when (exception is not OutOfMemoryException) { }
                return;

                async Task<ActiveWorkoutSessionSnapshot> AskAsync()
                {
                    var repeated = asked;
                    asked = true;
                    // An attempt that may have reached the server is read before it is sent again.
                    var known = repeated ? await read(command.SessionId) : null;
                    if (await currentAccount(default) != account)
                        throw new InvalidOperationException("Workout account changed.");
                    known ??= await start(command);
                    if (known is not { IsCanceled: false, IsCompleted: false, CompletedAtUtc: null } ||
                        known.SessionId == Guid.Empty || known.OccurrenceId != occurrence ||
                        known.PlannedWorkoutDayId != displayedDay)
                        throw new WorkoutSessionStartBlockedException(WorkoutSessionStartBlockCode.SessionNotActive);
                    securePending?.Remove(storageKey);
                    if (_pending?.Command == command) _pending = null;
                    return known;
                }
            }
            var active = retry ? await read(command.SessionId) : null;
            if (!stillCurrent() || await currentAccount(default) != account) return;
            active ??= await start(command);
            if (active is not { IsCanceled: false, IsCompleted: false, CompletedAtUtc: null } ||
                active.SessionId == Guid.Empty || active.OccurrenceId != occurrence ||
                active.PlannedWorkoutDayId != displayedDay ||
                !stillCurrent() || await currentAccount(default) != account) return;
            await navigate(new(displayedDay, active.SessionId, occurrence));
            securePending?.Remove(storageKey);
            _pending = null;
            ok = true;
        });
        return !acquired || ok; // The other tab is already handling the user's tap.
    }


    /// <summary>The intent being opened, or nothing when no open is in flight.</summary>
    public string? InFlightKey
    {
        get { lock (_gate) return _inFlightKey; }
    }

    /// <summary>The key of an intent: the verified occurrence when the plan names one, otherwise the planned day.</summary>
    public static string KeyFor(Guid? occurrenceId, int workoutDayId) =>
        occurrenceId is { } id && id != Guid.Empty ? $"occurrence:{id:N}" : $"day:{workoutDayId}";

    /// <summary>Runs the open once. Returns false, without running it, when another open is still in flight.</summary>
    public async Task<bool> RunAsync(string key, Func<Task> open)
    {
        lock (_gate)
        {
            if (_inFlightKey is not null) return false;
            _inFlightKey = key;
        }
        try
        {
            await open();
            return true;
        }
        finally
        {
            lock (_gate) _inFlightKey = null;
        }
    }
}
