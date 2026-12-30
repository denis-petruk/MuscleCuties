using System.Text.Json;
using MuscleCuties.Core.Services.Auth;
using MuscleCuties.UI.Models.UI.Workout;
using MuscleCuties.UseCases.Features.Workout.ActiveSession;

namespace MuscleCuties.UI.ViewModels.Workout;

public partial class WorkoutSessionViewModel
{
    private readonly ITokenStorage? _protectedRecovery;
    private readonly WorkoutFinishRecovery? _finishRecovery;
    private readonly TimeProvider _clock;
    private Guid? _recoveryOwner;
    private DateTimeOffset? _restSample, _restDeadline;
    private bool _restoring;

    private sealed record SetDraft(Guid Id, int Number, bool Warmup, string Weight, string Reps,
        string Rir, string Rpe, string Left, string Right, int Rest, bool Technique, bool Edited,
        bool Done = false, bool? Typed = null, bool ZeroGiven = false); // These are absent in checkpoints of older versions.
    private sealed record SlotInputs(int Slot, int Exercise, SetDraft[] Sets);
    private sealed record ExerciseDraft(int Version, Guid Owner, ReadySessionRoute Route, int Slot, int Exercise,
        DateTimeOffset Saved, int Total, int? Paused, DateTimeOffset? Deadline, bool Edited, SetDraft[] Sets, SlotInputs[]? OtherSlots = null);

    // A sign-out disarms this transient view immediately; an already-issued mutation stays with its original owner.
    internal void DetachWorkoutAccount()
    {
        _loadVersion++;
        Interlocked.Increment(ref _timingGeneration);
        _appSuspended = true;
        _recoveryOwner = null;
        _readyRoute = null;
        _rollingAccountId = null;
        _plannedSessionId = null;
        _sessionCreated = false;
        _hasLoadedSession = false;
        _timingLoopCancellation?.Cancel();
        _plannedSessionTimer.Reset();
        StopTimedActivityDisplay();
        ResetRestClock();
        _savedLogs.Clear();
        _activityTimers.Clear();
        ActivityCards = []; ActivityMovements = []; ExerciseProgress = [];
        CurrentExercise = null; SelectedActivity = null;
        CurrentScreen = SessionScreen.ActivityIntro;
        IsSessionPaused = false;
        IsPainReportVisible = false;
        IsActivityUnsafe = true;
        SetInitialLoadError(true);
        ErrorText = "Workout_Session_AccountChanged";
    }

    private static string DraftKey(Guid owner, ReadySessionRoute route) =>
        $"workout.recovery.v1.{owner:N}.{route.SessionId:N}.{route.OccurrenceId:N}";

    // Every page instance uses the same protected envelope for this owner/session/occurrence.
    // Register turns at event capture, not after an asynchronous owner or storage read. Only
    // in-flight turns are retained; unrelated envelopes never wait on storage for this one.
    private static readonly Dictionary<string, Task> DraftTails = [];
    private static async Task InDraftOrderAsync(string key, Func<Task> action)
    {
        var turn = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task? prior;
        lock (DraftTails)
        {
            DraftTails.TryGetValue(key, out prior);
            DraftTails[key] = turn.Task;
        }
        try
        {
            if (prior is not null) await prior;
            await action();
        }
        finally
        {
            lock (DraftTails)
                if (DraftTails[key] == turn.Task) DraftTails.Remove(key);
            turn.SetResult(); // A failed storage operation must not strand a later page.
        }
    }

    // A movement skipped after pain stays skipped after a restart, so it is kept beside the session.
    private static string PainKey(Guid sessionId) => $"workout.pain.v1.{sessionId:N}";

    private async Task<bool> SavePainSkipsAsync()
    {
        if (_protectedRecovery is null || _plannedSessionId is not { } sessionId) return true;
        try
        {
            await _protectedRecovery.SetAsync(PainKey(sessionId), JsonSerializer.Serialize(_painReportedIds));
            return true;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return false;
        }
    }

    // A failed read fails the load: opening without it could offer the painful movement again.
    private async Task RestorePainSkipsAsync()
    {
        if (_protectedRecovery is null || _plannedSessionId is not { } sessionId ||
            await _protectedRecovery.GetAsync(PainKey(sessionId)) is not { } stored) return;
        var version = _loadVersion;
        var ids = JsonSerializer.Deserialize<int[]>(stored) ?? [];
        if (version != _loadVersion || sessionId != _plannedSessionId) return;
        _painReportedIds.UnionWith(ids);
        _skippedIds.UnionWith(ActivityCards.SelectMany(activity => activity.Exercises)
            .Where(item => !item.IsLogged && _painReportedIds.Contains(item.WorkoutDayExerciseId))
            .Select(item => item.WorkoutDayExerciseId));
        OnPropertyChanged(nameof(HasPainReports));
        OnPropertyChanged(nameof(CanLeavePaused));
    }

    private async Task SaveDraftAsync()
    {
        if (_restoring || _disposed || _protectedRecovery is null || _recoveryOwner is not Guid owner ||
            _readyRoute is not { } route || _plannedSessionId != route.SessionId ||
            CurrentExercise is not { IsLogged: false } exercise || _rollingAccountIdProvider is null) return;
        var draft = new ExerciseDraft(1, owner, route, exercise.WorkoutDayExerciseId, exercise.ExerciseId,
            _clock.GetUtcNow(), RestTimerTotalSeconds,
            IsRestTimerVisible && !IsRestTimerRunning ? RestTimerRemainingSeconds : null,
            IsRestTimerRunning ? _restDeadline : null, exercise.SetsWereEdited,
            CaptureSets(exercise), ActivityCards.SelectMany(a => a.Exercises)
                .Where(e => e != exercise && !e.IsLogged && e.SetsWereEdited && e.UsesStrengthMetrics)
                .Select(e => new SlotInputs(e.WorkoutDayExerciseId, e.ExerciseId, CaptureSets(e))).ToArray());
        var key = DraftKey(owner, route);
        try
        {
            await InDraftOrderAsync(key, async () =>
            {
                if (await _rollingAccountIdProvider(default) != owner) return;
                try { await _protectedRecovery.SetAsync(key, JsonSerializer.Serialize(draft)); }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    // Do not present an older selection as the latest one after a failed write.
                    // This is only a presentation checkpoint; pending mutations have separate keys.
                    _protectedRecovery.Remove(key);
                    throw;
                }
            });
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (!_disposed && _recoveryOwner == owner && _readyRoute == route)
                ErrorText = "Workout_Session_ConnectionRetry";
        }
    }

    private static SetDraft[] CaptureSets(WorkoutExerciseItem item) =>
        item.Sets.Select(s => new SetDraft(s.Id, s.SetNumber, s.IsWarmup, s.WeightInput, s.RepsInput,
            s.RirInput, s.RpeInput, s.LeftSideRepsInput, s.RightSideRepsInput, s.RestTimeSeconds,
            s.TechniqueAcceptable, s.WasEdited, s.IsCompleted, s.ValuesWereTyped, s.ZeroWasGiven)).ToArray();

    private static bool ValidSets(SetDraft[] sets) =>
        sets.Length <= 100 && sets.All(s => s is not null && s.Id != Guid.Empty && s.Number > 0 &&
            s.Rest is >= 0 and <= 3600 && new[]{s.Weight,s.Reps,s.Rir,s.Rpe,s.Left,s.Right}.All(t => t is { Length: <= 64 })) &&
        sets.Select(s => s.Id).Distinct().Count() == sets.Length &&
        sets.Select(s => s.Number).SequenceEqual(Enumerable.Range(1, sets.Length));

    private static void RestoreSets(WorkoutExerciseItem item, SetDraft[] sets, ReadySessionRoute route)
    {
        // Server observations are authoritative. A draft may restore private inputs, never overwrite saved work.
        if (sets.Length > 0 && ValidSets(sets) && item.UsesStrengthMetrics && !item.Sets.Any(s => s.IsObserved))
        {
            item.Sets.Clear();
            foreach (var s in sets)
            {
                var row = new ExerciseSetInputItem(s.Id, route.SessionId, item.ExerciseId.ToString(System.Globalization.CultureInfo.InvariantCulture), item.Name,
                    s.Number, 0, 0, null, s.Warmup, s.Rest) { ShowWeight = item.ShowsWeight, ShowPerSideReps = item.IsUnilateral,
                    WeightInput = s.Weight, RepsInput = s.Reps, RirInput = s.Rir, RpeInput = s.Rpe,
                    LeftSideRepsInput = s.Left, RightSideRepsInput = s.Right, TechniqueAcceptable = s.Technique,
                    WasEdited = s.Edited, ValuesWereTyped = s.Typed ?? s.Edited,
                    ZeroWasGiven = s.ZeroGiven, IsCompleted = s.Done, RemoveCommand = item.RemoveSetCommand,
                    OnChanged = () => item.UpdateAggregatesFromSets(fromUser: true) };
                item.Sets.Add(row);
            }
            item.UpdateAggregatesFromSets(fromUser: true);
        }
    }

    private async Task RestoreDraftAsync()
    {
        if (_protectedRecovery is null || _recoveryOwner is not Guid owner || _readyRoute is not { } route ||
            _plannedSessionId != route.SessionId || _rollingAccountIdProvider is null) return;
        var key = DraftKey(owner, route);
        await InDraftOrderAsync(key, () => RestoreFromStorageAsync(key, owner, route));
    }

    private async Task RestoreFromStorageAsync(string key, Guid owner, ReadySessionRoute route)
    {
        string? encoded;
        try
        {
            encoded = await _protectedRecovery!.GetAsync(key);
            if (encoded is null || await _rollingAccountIdProvider!(default) != owner || _recoveryOwner != owner ||
                _plannedSessionId != route.SessionId || _readyRoute != route || _disposed) return;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (!_disposed && _recoveryOwner == owner && _readyRoute == route)
                ErrorText = "Workout_Session_ConnectionRetry";
            return;
        }
        try
        {
            var draft = JsonSerializer.Deserialize<ExerciseDraft>(encoded);
            if (draft is not { Version: 1, Sets: { Length: <= 100 } } || draft.Owner != owner || draft.Route != route ||
                !ValidSets(draft.Sets)) return;
            var roster = ActivityCards.SelectMany(activity => activity.Exercises.Select((exercise,index) =>
                (activity, exercise, index))).Where(x => !x.exercise.IsLogged).ToLookup(x =>
                    (x.exercise.WorkoutDayExerciseId, x.exercise.ExerciseId));
            _restoring = true;
            // Only currently prescribed, uniquely bound, not-yet-recorded slots can receive private input.
            // Older protected checkpoints have no OtherSlots and still restore their original cursor.
            foreach (var group in (draft.OtherSlots ?? []).Where(input => input is not null)
                .GroupBy(input => (input.Slot, input.Exercise)))
            {
                if (group.Key == (draft.Slot, draft.Exercise) || group.Take(2).ToArray() is not [var input] ||
                    input.Sets is not { Length: > 0 and <= 100 } || roster[group.Key].Take(2).ToArray() is not [var row]) continue;
                RestoreSets(row.exercise, input.Sets, route);
            }
            var matching = roster[(draft.Slot, draft.Exercise)].Take(2).ToArray();
            if (matching is not [var match]) return;
            if (_painReportedIds.Contains(match.exercise.WorkoutDayExerciseId))
            {
                // The sets done before the pain are kept for the save, but the movement is not opened again.
                if (draft.Edited) RestoreSets(match.exercise, draft.Sets, route);
                return;
            }
            SelectActivity(match.activity);
            SetCurrentExercise(match.index);
            var item = match.exercise;
            if (draft.Edited) RestoreSets(item, draft.Sets, route);
            if (draft.Total is <= 0 or > 3600 || (draft.Deadline.HasValue == draft.Paused.HasValue)) return;
            var now = _clock.GetUtcNow();
            if (draft.Deadline is { } deadline && (now < draft.Saved || deadline < draft.Saved ||
                (deadline - draft.Saved).TotalSeconds > draft.Total)) return;
            var seconds = draft.Paused ?? (int)Math.Clamp(Math.Ceiling((draft.Deadline!.Value - now).TotalSeconds), 0, draft.Total);
            if (seconds <= 0 || seconds > draft.Total) return;
            RestTimerTotalSeconds = draft.Total;
            RestTimerRemainingSeconds = seconds;
            IsRestTimerVisible = true;
            if (draft.Deadline.HasValue) { RunRestClock(); _restDeadline = draft.Deadline; }
        }
        catch (JsonException) { /* Ignore an unreadable presentation draft, never a pending mutation. */ }
        finally { _restoring = false; }
    }
}

internal sealed class FinishTimingRejectedException(int confirmedSeconds) : InvalidOperationException
{
    public int ConfirmedSeconds { get; } = confirmedSeconds;
}

public sealed record FinishTimingStep(Guid Operation, Guid Interval, int Seconds, bool Pause);

/// <summary>An explicit Finish survives process death. Reconnect never creates a new intent. Only the
/// receipt for this exact request can retire it; looking up the session is not a receipt.</summary>
public sealed class WorkoutFinishRecovery(ITokenStorage storage,
    Func<CancellationToken, Task<Guid?>> currentOwner,
    Func<Guid, Task<MuscleCuties.UseCases.Features.Workout.ActiveSession.ActiveWorkoutSessionSnapshot?>> read,
    MuscleCuties.UseCases.Features.Workout.Session.IWorkoutSessionActionUseCase actions) : IDisposable
{
    // V1 may already have reached the server, even when storage contains no timing steps.
    // V2 is a protected, pre-dispatch intent: older clients reject it rather than sending it.
    private const int Dispatchable = 1, NeedsInitialTime = 2;
    private sealed record Pending(int Version, Guid Owner, ReadySessionRoute Route, DateTime End, int Seconds,
        int? Effort, decimal? Distance, FinishTimingStep[] Steps);
    private readonly SemaphoreSlim _gate = new(1);

    private static string RejectedKey(Guid owner, ReadySessionRoute route) =>
        $"workout.finish-draft.v1.{owner:N}.{route.SessionId:N}.{route.OccurrenceId:N}";

    // This key holds editable user input, never a command. Root recovery must not send it.
    internal async Task<(int? Effort, decimal? Distance)?> ReadRejectedDraftAsync(Guid owner, ReadySessionRoute route)
    {
        if (owner == Guid.Empty || await currentOwner(default) != owner ||
            await storage.GetAsync(RejectedKey(owner, route)) is not { } raw) return null;
        Pending? draft;
        try { draft = JsonSerializer.Deserialize<Pending>(raw); }
        catch (JsonException) { return null; } // This is presentation only, never an outstanding mutation.
        return draft is { Version: 1 } && draft.Owner == owner && draft.Route == route &&
            draft.Effort is not (< 1 or > 10) && draft.Distance is not < 0 && await currentOwner(default) == owner
            ? (draft.Effort, draft.Distance) : null;
    }

    public void Dispose() => _gate.Dispose();

    internal Task<MuscleCuties.UseCases.Features.Workout.ActiveSession.ActiveWorkoutSessionSnapshot?> ReadExactAsync(Guid id) => read(id);

    public Task RecoverAsync(Guid owner, CancellationToken ct) => ProcessAsync(owner, null, ct);

    internal Task FinishAsync(Guid owner, ReadySessionRoute route, DateTime end, int seconds,
        int? effort, decimal? distance, FinishTimingStep[] steps) =>
        ProcessAsync(owner, new(steps.Length == 0 ? NeedsInitialTime : Dispatchable, owner, route,
            end, seconds, effort, distance, steps), default);

    private async Task ProcessAsync(Guid owner, Pending? selected, CancellationToken ct)
    {
        var key = $"workout.finish.v1.{owner:N}";
        async Task CheckOwner()
        {
            ct.ThrowIfCancellationRequested();
            if (owner == Guid.Empty || await currentOwner(ct) != owner)
                throw new InvalidOperationException("Workout account changed.");
        }
        await _gate.WaitAsync(ct);
        try
        {
            await CheckOwner();
            var raw = await storage.GetAsync(key);
            if (raw is null && selected is null) return;
            var item = raw is null ? selected : JsonSerializer.Deserialize<Pending>(raw);
            if (item is not { Version: Dispatchable or NeedsInitialTime, Route: { DayId: > 0 }, Steps: { Length: <= 2 } } ||
                item.Version == NeedsInitialTime && item.Steps.Length != 0 ||
                item.Owner != owner || item.Route.SessionId == Guid.Empty || item.Route.OccurrenceId == Guid.Empty ||
                item.End == default || item.End.Kind != DateTimeKind.Utc || item.Seconds < 0 ||
                item.Effort is < 1 or > 10 || item.Distance is < 0 ||
                item.Steps.Any(s => s is null || s.Operation == Guid.Empty || s.Interval == Guid.Empty || s.Seconds < 0) ||
                (selected is not null && item.Route != selected.Route))
                throw new InvalidOperationException("Unverified pending workout.");
            if (raw is null) await storage.SetAsync(key, JsonSerializer.Serialize(item));
            await CheckOwner();
            var route = item.Route;
            var exact = await read(route.SessionId);
            if (exact is null || exact.IsCanceled || exact.SessionId != route.SessionId ||
                exact.PlannedWorkoutDayId != route.DayId || exact.OccurrenceId != route.OccurrenceId ||
                exact.IsCompleted != exact.CompletedAtUtc.HasValue || exact.IsCompleted && item.Steps.Length != 0)
                throw new InvalidOperationException("Pending workout identity could not be confirmed.");
            var banked = exact.ConfirmedActiveSeconds;
            if (item.Version == NeedsInitialTime)
            {
                // Freeze before transport. An interrupted initial GET can still bind on reopen;
                // after this durable write even an ambiguous failure must replay the exact bytes.
                await CheckOwner();
                item = item with { Version = Dispatchable, Seconds = exact.IsCompleted ? item.Seconds : banked };
                await storage.SetAsync(key, JsonSerializer.Serialize(item));
            }
            while (item.Steps is [var step, ..])
            {
                await CheckOwner();
                ActiveWorkoutSessionSnapshot measured;
                try
                {
                    measured = await actions.CheckpointPlannedTimingAsync(route.SessionId, step.Operation, step.Interval,
                        step.Seconds, step.Pause, ct);
                }
                catch (WorkoutTimingIntervalExpiredException)
                {
                    // Typed rejection before mutation. A nonempty persisted prefix proves this intent has
                    // never sent Finish. Do not infer the missing time, or finish after other server activity.
                    // Archive the entire unsent intent before releasing the queue; a crash can repeat only
                    // the rejected checkpoint. A fresh explicit Finish can use the current confirmed time.
                    await CheckOwner();
                    await storage.SetAsync(RejectedKey(owner, route), JsonSerializer.Serialize(item));
                    storage.Remove(key);
                    if (selected is not null) throw new FinishTimingRejectedException(banked);
                    return;
                }
                if (measured.SessionId != route.SessionId || measured.OccurrenceId != route.OccurrenceId ||
                    measured.PlannedWorkoutDayId != route.DayId || measured.IsCanceled || measured.IsCompleted ||
                    step.Pause && measured.TimingIntervalId.HasValue)
                    throw new InvalidOperationException("Workout timing was not confirmed.");
                // Exact same-session GET and checkpoint receipts both report server-confirmed,
                // cumulative seconds. A historical replay may precede that GET. Never replace
                // an already-dispatched Finish payload: only a nonempty prefix reaches here.
                banked = Math.Max(banked, measured.ConfirmedActiveSeconds);
                item = item with { Seconds = banked, Steps = item.Steps[1..] };
                await storage.SetAsync(key, JsonSerializer.Serialize(item));
            }
            await CheckOwner();
            if (item.Seconds <= 0)
            {
                storage.Remove(key); // No Finish POST is legal or outstanding; all timing steps were acknowledged.
                throw new InvalidOperationException("Workout has no measured activity.");
            }
            var receipt = await actions.FinishPlannedSessionAsync(route.SessionId, item.End, item.Seconds,
                item.Effort, item.Distance, ct);
            if (!receipt.FinishReceipt || !receipt.IsCompleted || receipt.IsCanceled || !receipt.CompletedAtUtc.HasValue ||
                receipt.SessionId != route.SessionId || receipt.OccurrenceId != route.OccurrenceId ||
                receipt.PlannedWorkoutDayId != route.DayId || receipt.TotalDurationSeconds != item.Seconds ||
                receipt.RpeRating != item.Effort || receipt.DistanceKm != item.Distance)
                throw new InvalidOperationException("Workout completion receipt does not match.");
            await CheckOwner();
            storage.Remove(key);
            storage.Remove(RejectedKey(owner, route));
        }
        catch (MuscleCuties.UseCases.Features.Workout.ActiveSession.WorkoutActivityNoLongerSafeException)
        {
            // This authenticated command was rejected, not ambiguously committed. Permit an explicit safe exit.
            storage.Remove(key);
            throw;
        }
        catch (WorkoutFinishRefusedException)
        {
            // Sending the same command again cannot succeed, and keeping it blocks the plan from loading.
            storage.Remove(key);
            if (selected is not null) throw;
        }
        finally { _gate.Release(); }
    }
}
