using System.Text.Json;
using MuscleCuties.UI.Models.UI.Workout;
using MuscleCuties.UI.Services.Api;
using MuscleCuties.UI.Services.Workout;
using MuscleCuties.UseCases.Features.Workout.ActiveSession;
using MuscleCuties.UseCases.Features.Workout.Planning;
using MuscleCuties.UseCases.Features.Workout.Planning.Contracts;
using MuscleCuties.UseCases.Features.Workout.Session.Contracts;
using CyclePhase = MuscleCuties.UseCases.Features.Cycle.Contracts.CyclePhaseDto;

namespace MuscleCuties.UI.ViewModels.Workout;

/// <summary>Opening from a known copy: the page is drawn first, the server confirms it afterwards. Every control that
/// writes waits for that confirmation inside its own command; the server's answer fills only what was not touched.</summary>
public partial class WorkoutSessionViewModel
{
    private readonly WorkoutSessionCopies? _copies;

    // The session shown but not confirmed yet. Null on a page the server has already answered.
    private sealed record Unconfirmed(WorkoutOpening? Start, ReadySessionRoute? Route, bool Resumes);
    private Unconfirmed? _unconfirmed;
    private Task<bool>? _confirming;
    private Task? _filling;
    private bool _localRestored;
    private WorkoutSessionDetailDto? _detail;
    private Guid? _sessionOccurrence;
    // Rows this phone has written or swapped: an older answer never replaces them.
    private readonly HashSet<int> _pinnedRows = [];
    private readonly Dictionary<int, string> _paintedInputs = [];
    private IReadOnlyList<WorkoutExerciseItem> _enteredBeforeRefusal = [];

    /// <summary>True when the page can be drawn at once. A resumed session is drawn only from its own copy: the plan
    /// alone would hide its saved sets.</summary>
    internal bool HasCopyOf(int workoutDayId, ReadySessionRoute? route, WorkoutOpening? opening) =>
        _copies?.Peek(workoutDayId) is not null &&
        (route is null || opening is not null || _copies.Active?.Route.SessionId == route.SessionId);

    /// <summary>Draws the known workout at once. False when this phone has no copy to draw.</summary>
    private bool TryPaint(int workoutDayId, string? activityTag, ReadySessionRoute? route, WorkoutOpening? opening)
    {
        _unconfirmed = null;
        _confirming = null;
        _filling = null;
        _localRestored = false;
        _sessionOccurrence = null;
        _detail = null;
        _pinnedRows.Clear();
        _paintedInputs.Clear();
        _swapReads.Clear();
        if (!HasCopyOf(workoutDayId, route, opening) || _copies!.Peek(workoutDayId) is not { } detail) return false;
        var active = _copies.Active is { } known && known.Route.DayId == workoutDayId ? known : null;
        var resumes = opening is null && active is not null;

        ApplyDetailFacts(detail, isRestByPlan: false);
        ResetSessionClocks();
        _unconfirmed = new Unconfirmed(opening, route ?? (resumes ? active!.Route : null), resumes);
        _plannedSessionId = _unconfirmed.Route?.SessionId;
        _sessionCreated = false;
        _sessionOccurrence = _unconfirmed.Route?.OccurrenceId;
        _confirmedActiveSeconds = resumes ? active!.ConfirmedActiveSeconds : 0;
        IsActivityUnsafe = false;
        ShowDetail(detail);
        SelectActivity(OpeningActivity(activityTag, _plannedSessionId.HasValue));
        // A route comes from a tap on Start or Resume: the exercise opens running, without the paused page between.
        if (_plannedSessionId.HasValue)
            OpenFlow(paused: resumes && (route is null || SelectedActivity?.IsTimedActivity == true));
        SetInitialLoadError(false);
        SetSessionBodyReady(true);
        OnPropertyChanged(nameof(StartButtonText));
        OnPropertyChanged(nameof(CanAbandonPlannedSession));
        OnPropertyChanged(nameof(HasNoActivities));
        OnPropertyChanged(nameof(HasActivityChoices));
        return true;
    }

    /// <summary>Builds the exercises of one workout and remembers how they looked before anyone touched them.</summary>
    private void ShowDetail(WorkoutSessionDetailDto detail)
    {
        _detail = detail;
        DayTitle = detail.Title;
        DoseAdjustmentNote = FormatDoseAdjustmentNote(detail);
        ActivityCards = new ObservableCollection<WorkoutActivitySectionItem>(GetActivities(detail));
        OnPropertyChanged(nameof(ShowsActivityChoices));
        foreach (var item in ActivityCards.SelectMany(activity => activity.Exercises))
        {
            _paintedInputs[item.WorkoutDayExerciseId] = OtherInputs(item);
            if (item.IsLogged) _savedLogs[item.WorkoutDayExerciseId] = BuildLogInput(item);
        }
        if (_enteredBeforeRefusal.Count > 0)
        {
            MergeRows(ActivityCards, _enteredBeforeRefusal);
            _enteredBeforeRefusal = [];
        }
        RefreshActivityCards();
    }

    private WorkoutActivitySectionItem? OpeningActivity(string? activityTag, bool resuming) =>
        (!string.IsNullOrWhiteSpace(activityTag)
            ? ActivityCards.FirstOrDefault(item => string.Equals(item.Tag, activityTag, StringComparison.OrdinalIgnoreCase))
            : resuming || ActivityCards.SelectMany(activity => activity.Exercises).Any(item => item.IsLogged)
                ? ActivityCards.FirstOrDefault(activity => activity.Exercises.Any(IsPending))
                : null) ?? ActivityCards.FirstOrDefault();

    private bool IsPending(WorkoutExerciseItem item) =>
        !item.IsLogged && !_skippedIds.Contains(item.WorkoutDayExerciseId);

    /// <summary>Opens the live surface of the selected activity on its first open exercise.</summary>
    private void OpenFlow(bool paused)
    {
        if (SelectedActivity is not { } activity) return;
        if (activity.IsTimedActivity)
        {
            // The clock stays where the server last confirmed it until the start is accepted.
            IsTimedActivityRunning = !paused;
            IsTimedActivityPaused = paused;
            RefreshTimedActivityDisplay();
            CurrentScreen = SessionScreen.TimedActivity;
            return;
        }
        var index = activity.Exercises.ToList().FindIndex(IsPending);
        if (index < 0)
        {
            if (activity.Exercises.Count > 0) ShowSummary();
            return;
        }
        PausedElapsedText = FormatClock(_confirmedActiveSeconds);
        IsSessionPaused = paused;
        CurrentScreen = SessionScreen.ExerciseFlow;
        SetCurrentExercise(index);
    }

    /// <summary>Waits for the server to know this session, repeating a start that never arrived. False when the page was
    /// left, the start was refused or the connection is still down; the page then says why.</summary>
    private async Task<bool> SessionOpenedAsync()
    {
        if (_unconfirmed is null) return true;
        var version = _loadVersion;
        if (_confirming is null or { IsCompleted: true })
        {
            ErrorText = string.Empty;
            _confirming = ConfirmOpeningAsync(version);
            _filling = FillAfterAsync(_confirming, version);
        }
        return await _confirming && version == _loadVersion && !_disposed;
    }

    private async Task FillAfterAsync(Task<bool> confirming, int version)
    {
        if (!await confirming) return;
        await FillFromServerAsync(version);
        await PrefetchSwapAsync(version);
    }

    private async Task<bool> ConfirmOpeningAsync(int version)
    {
        if (_unconfirmed is not { } request) return true;
        var generation = Volatile.Read(ref _timingGeneration);
        try
        {
            await RestoreLocalInputsAsync(version, request);
            if (version != _loadVersion) return false;
            var existing = request.Start is { } start ? await start.AnswerOrRepeat()
                : request.Route is { } exact && _finishRecovery is not null
                    ? await _finishRecovery.ReadExactAsync(exact.SessionId)
                    : await _session.GetPlannedSessionAsync(_workoutDayId);
            if (version != _loadVersion || _disposed) return false;
            var live = existing is { IsCompleted: false, IsCanceled: false, CompletedAtUtc: null };
            if (request.Route is { } route)
            {
                if (!live || existing!.OccurrenceId != route.OccurrenceId || existing.PlannedWorkoutDayId != route.DayId ||
                    (request.Start is null && existing.SessionId != route.SessionId))
                    throw new WorkoutSessionStartBlockedException(WorkoutSessionStartBlockCode.SessionNotActive);
                // The server may answer with the session it already had open for this occurrence.
                if (_readyRoute is not null && existing.SessionId != route.SessionId)
                    _readyRoute = route with { SessionId = existing.SessionId };
            }
            _unconfirmed = null;
            if (live)
            {
                _sessionOccurrence = existing!.OccurrenceId;
                _plannedSessionStartedAtUtc = existing.StartedAtUtc;
                AdoptStartedSession(existing);
                if (IsExerciseFlow) PausedElapsedText = FormatClock(_confirmedActiveSeconds);
                // Opened as a plan, but the server already has this workout running: show it paused.
                if (request.Route is null && IsActivityIntro && !StartActivityCommand.IsRunning)
                {
                    await KeepDraftsAsync();
                    await RestoreDraftAsync();
                    if (version != _loadVersion) return false;
                    SelectActivity(OpeningActivity(_requestedActivityTag, resuming: true));
                    OpenFlow(paused: true);
                }
                await StartClockAsync(version, request, generation);
                if (request.Start is not null)
                    await NotifyPlanAdjustedAsync(); // Train and Today must offer Resume when this page closes.
            }
            NotifyTodayAdjustment();
            return version == _loadVersion;
        }
        catch (Exception) when (version != _loadVersion || _disposed)
        {
            return false;
        }
        catch (WorkoutActivityNoLongerSafeException)
        {
            IsActivityUnsafe = true;
            RefuseOpening("Workout_Session_ActivityRestsWithInjury");
        }
        catch (WorkoutSessionStartBlockedException exception)
        {
            RefuseOpening(exception.Code == WorkoutSessionStartBlockCode.SessionNotActive
                ? "Ui_Workout_Error_Load" : StartRefusalTextKey(exception.Code));
        }
        catch (WorkoutHiitHistoryConfirmationRequiredException)
        {
            _unconfirmed = null;
            _readyRoute = null;
            _plannedSessionId = null;
            CurrentScreen = SessionScreen.ActivityIntro;
            await ConfirmHiitHistoryAsync();
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Trace.WriteLine($"[WorkoutSession] Opening not confirmed ({exception.GetType().Name}).");
            // Everything entered stays; the next control that writes repeats the same request. An unanswered Resume
            // waits on the paused page, whose own Resume repeats it.
            if (request.Resumes && IsExerciseFlow) IsSessionPaused = true;
            ApplyFailure(ApiFailurePresenter.FromException(exception, "Workout_Session_ConnectionRetry"));
        }
        return false;
    }

    /// <summary>Counts time only for a page that is still open, running and in front.</summary>
    private async Task StartClockAsync(int version, Unconfirmed request, int generation)
    {
        var timed = IsTimedActivityScreen;
        if (_appSuspended || SelectedActivity is not { } activity || _plannedSessionId is not { } sessionId ||
            !(timed || (request.Start is not null || request.Resumes) && IsExerciseFlow && !IsSessionPaused) ||
            (timed && request.Start is not null && IsTimedActivityPaused)) return;
        try
        {
            if (!await ResumeTimingAsync(sessionId, generation) || version != _loadVersion) return;
            if (!_activityTimers.TryGetValue(SelectedActivity ?? activity, out var timer))
                _activityTimers[SelectedActivity ?? activity] = timer = new Stopwatch();
            timer.Start();
            if (!timed) return;
            IsTimedActivityPaused = false;
            IsTimedActivityRunning = true;
            StartTimedActivityDisplay();
        }
        catch (WorkoutActivityNoLongerSafeException) when (request.Resumes && !timed && version == _loadVersion)
        {
            // What was done can still be saved from the paused page.
            IsActivityUnsafe = true;
            IsSessionPaused = true;
            ErrorText = "Workout_Session_ActivityNoLongerSafe";
        }
        catch (Exception exception) when (exception is not (WorkoutActivityNoLongerSafeException or OutOfMemoryException) &&
                                          version == _loadVersion)
        {
            Trace.WriteLine($"[WorkoutSession] Clock not started ({exception.GetType().Name}).");
            // The session exists but its time is not running: say so on the paused surface, where Resume repeats it.
            if (timed) (IsTimedActivityRunning, IsTimedActivityPaused) = (false, true);
            else IsSessionPaused = true;
            ApplyFailure(ApiFailurePresenter.FromException(exception, "Workout_Session_ConnectionRetry"));
        }
    }

    /// <summary>The refusal takes the place of the page. The entered rows are kept for the reload.</summary>
    private void RefuseOpening(string textKey)
    {
        _enteredBeforeRefusal = _unconfirmed?.Resumes == true ? []
            : ActivityCards.SelectMany(activity => activity.Exercises).Where(WasTouched).ToArray();
        _unconfirmed = null;
        _readyRoute = null;
        _recoveryOwner = null;
        _plannedSessionId = null;
        _sessionCreated = false;
        _unacknowledgedStart = null;
        ResetRestClock();
        ResetSwapPanel();
        IsAbandonConfirmationVisible = false;
        IsPainReportVisible = false;
        IsMovementNoteOpen = false;
        IsSessionPaused = false;
        IsTimedActivityRunning = false;
        IsTimedActivityPaused = false;
        StopTimedActivityDisplay();
        CurrentScreen = SessionScreen.ActivityIntro;
        _ = _copies?.ForgetAsync(_workoutDayId);
        SetInitialLoadError(true);
        ErrorText = textKey;
        OnPropertyChanged(nameof(CanRetryLoad));
    }

    /// <summary>Puts back what this phone alone knows: movements skipped after pain and the protected draft.</summary>
    private async Task RestoreLocalInputsAsync(int version, Unconfirmed request)
    {
        if (_localRestored) return;
        await RestorePainSkipsAsync();
        if (version != _loadVersion) return;
        // After a pain report nothing resumes by itself; she decides on the paused page.
        if (request.Resumes && HasPainReports && IsExerciseFlow) IsSessionPaused = true;
        if (request.Route is not null && _readyRoute is not null && _rollingAccountIdProvider is not null &&
            await _rollingAccountIdProvider(default) is Guid owner && owner != Guid.Empty && version == _loadVersion)
        {
            _recoveryOwner = owner;
            if (request.Resumes && IsExerciseFlow)
            {
                await RestoreDraftAsync();
                if (version != _loadVersion) return;
                // Selecting the drafted activity returns to its introduction; the workout is still open.
                if (CurrentExercise is not null) CurrentScreen = SessionScreen.ExerciseFlow;
            }
        }
        _localRestored = true;
        if (IsSessionPaused && CurrentExercise is { } current && IsPainSkipped(current) &&
            SelectedActivity!.Exercises.ToList().FindIndex(IsPending) is >= 0 and var next)
            SetCurrentExercise(next);
    }

    /// <summary>Reads the late parts and lets each appear in its place. A failed part keeps what is on screen.</summary>
    private async Task FillFromServerAsync(int version)
    {
        var plan = ReadLateAsync(async () =>
        {
            if (_rollingGateway is null) return;
            var rolling = await ResolveRollingPlanAsync();
            if (version != _loadVersion || _disposed) return;
            await RefreshDayPrescriptionAsync(version);
            if (version != _loadVersion || _disposed || rolling is null) return;
            _isRestDay = _detail?.IsRestDay == true ||
                string.Equals(rolling.Outcome, RollingPlanResolutionOutcome.Rest, StringComparison.Ordinal);
            OnPropertyChanged(nameof(CanStartActivity));
            OnPropertyChanged(nameof(IsRestDaySession));
            OnPropertyChanged(nameof(ShowStartButton));
            if (!IsActivityIntro || rolling.Outcome is not (RollingPlanResolutionOutcome.Unsolved
                or RollingPlanResolutionOutcome.ServiceUnavailable)) return;
            ErrorText = RollingStatusText;
            IsActivityUnsafe = rolling.RequiresSafetyReview ||
                string.Equals(rolling.NextAction, "ReviewSafety", StringComparison.Ordinal);
        });
        await ReadLateAsync(async () =>
        {
            var detail = await _session.GetDetailAsync(_workoutDayId);
            if (version != _loadVersion || _disposed || detail is null) return;
            MergeDetail(detail);
            await RememberAsync();
        });
        await plan;
    }

    private static async Task ReadLateAsync(Func<Task> part)
    {
        try { await part(); }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Trace.WriteLine($"[WorkoutSession] Late part unavailable ({exception.GetType().Name}).");
        }
    }

    // ---- Merge by exercise and set identity ----

    /// <summary>Endurance fields and the optional choice, which carry no edit flag of their own.</summary>
    private static string OtherInputs(WorkoutExerciseItem item) => string.Join('\u001f', item.LoggedDurationMinutesText,
        item.LoggedDistanceKmText, item.LoggedPaceText, item.LoggedHeartRateText, item.LoggedPowerWattsText,
        item.LoggedCadenceRpmText, item.LoggedEffortText, item.IsOptional, item.OptionalSets);

    private bool WasTouched(WorkoutExerciseItem item) =>
        item.SetsWereEdited || item.Sets.Any(set => set.WasEdited) || _pinnedRows.Contains(item.WorkoutDayExerciseId) ||
        (_paintedInputs.TryGetValue(item.WorkoutDayExerciseId, out var painted) && painted != OtherInputs(item));

    private void MergeDetail(WorkoutSessionDetailDto detail)
    {
        var shown = _detail;
        // A row written or swapped here is newer than this answer.
        var newer = shown?.Exercises.Where(row => _pinnedRows.Contains(row.WorkoutDayExerciseId))
            .ToDictionary(row => row.WorkoutDayExerciseId) ?? [];
        if (newer.Count > 0)
            detail = detail with { Exercises = detail.Exercises.Select(row =>
                newer.GetValueOrDefault(row.WorkoutDayExerciseId, row)).ToArray() };
        ApplyDetailFacts(detail, _isRestDay && !detail.IsRestDay);
        _detail = detail;
        DayTitle = detail.Title;
        DoseAdjustmentNote = FormatDoseAdjustmentNote(detail);
        if (shown is not null && SameRows(shown, detail)) return;

        var before = ActivityCards.SelectMany(activity => activity.Exercises).ToArray();
        var current = CurrentExercise;
        var selected = SelectedActivity;
        var cards = GetActivities(detail);
        MergeRows(cards, before.Where(item => WasTouched(item) || Unchanged(shown, detail, item)).ToArray());
        foreach (var item in cards.SelectMany(activity => activity.Exercises).Where(item => !before.Contains(item)))
        {
            _paintedInputs[item.WorkoutDayExerciseId] = OtherInputs(item);
            if (item.IsLogged) _savedLogs[item.WorkoutDayExerciseId] = BuildLogInput(item);
            else _savedLogs.Remove(item.WorkoutDayExerciseId);
        }
        ActivityCards = new ObservableCollection<WorkoutActivitySectionItem>(cards);
        RefreshActivityCards();
        OnPropertyChanged(nameof(ShowsActivityChoices));

        var next = ActivityCards.FirstOrDefault(card => card.Tag == selected?.Tag && card.OrderIndex == selected.OrderIndex) ??
            ActivityCards.FirstOrDefault();
        if (next is null) return;
        if (selected is not null && _activityTimers.Remove(selected, out var timer)) _activityTimers[next] = timer;
        foreach (var card in ActivityCards) card.IsSelected = ReferenceEquals(card, next);
        SelectedActivity = next;
        TotalExercisesInActivity = next.Exercises.Count;
        RefreshActivityIntro();
        if (current is null || next.Exercises.Count == 0) return;
        var index = next.Exercises.ToList().FindIndex(item => item.WorkoutDayExerciseId == current.WorkoutDayExerciseId);
        if (index < 0) index = Math.Clamp(CurrentExerciseIndex, 0, next.Exercises.Count - 1);
        // Moves neither the rest timer nor the message: the person stays exactly where they were.
        CurrentExerciseIndex = index;
        CurrentExercise = next.Exercises[index];
        RefreshProgress();
        NotifyLiveBloom();
    }

    /// <summary>Puts the kept rows in place of the fresh ones; their untouched sets take the fresh values.</summary>
    private void MergeRows(IReadOnlyList<WorkoutActivitySectionItem> cards, IReadOnlyList<WorkoutExerciseItem> kept)
    {
        var left = kept.ToDictionary(item => item.WorkoutDayExerciseId);
        foreach (var card in cards)
            for (var index = 0; index < card.Exercises.Count; index++)
            {
                var fresh = card.Exercises[index];
                if (!left.Remove(fresh.WorkoutDayExerciseId, out var mine)) continue;
                if (mine.ExerciseId == fresh.ExerciseId)
                {
                    // After a completed set the open ones carry its weight and reps; a late answer keeps them.
                    foreach (var set in mine.Sets.Where(set => !set.WasEdited && !set.IsObserved &&
                                 !mine.Sets.Any(row => row.IsCompleted) &&
                                 !_pinnedRows.Contains(mine.WorkoutDayExerciseId)))
                        if (fresh.Sets.FirstOrDefault(other => other.SetNumber == set.SetNumber &&
                                other.IsWarmup == set.IsWarmup) is { } source)
                            set.FillFrom(source);
                    // A saved exercise she opened again to redo a set stays open.
                    if (fresh.IsLogged && !mine.IsLogged && !_savedLogs.ContainsKey(mine.WorkoutDayExerciseId))
                    {
                        mine.IsLogged = true;
                        _savedLogs[mine.WorkoutDayExerciseId] = BuildLogInput(fresh);
                    }
                }
                card.Exercises[index] = mine;
            }
        // A row the plan no longer holds stays when something was entered in it.
        foreach (var mine in left.Values.Where(WasTouched))
            cards.FirstOrDefault(card => card.Tag == mine.ActivityTag)?.Exercises.Add(mine);
    }

    private static bool SameRows(WorkoutSessionDetailDto left, WorkoutSessionDetailDto right) =>
        JsonSerializer.Serialize(left with { Title = string.Empty }) ==
        JsonSerializer.Serialize(right with { Title = string.Empty });

    private static bool Unchanged(WorkoutSessionDetailDto? shown, WorkoutSessionDetailDto detail, WorkoutExerciseItem item)
    {
        var old = shown?.Exercises.FirstOrDefault(row => row.WorkoutDayExerciseId == item.WorkoutDayExerciseId);
        var now = detail.Exercises.FirstOrDefault(row => row.WorkoutDayExerciseId == item.WorkoutDayExerciseId);
        return old is not null && now is not null && JsonSerializer.Serialize(old) == JsonSerializer.Serialize(now);
    }

    // ---- Keeping the copy current ----

    /// <summary>Records a set the server accepted, so the copy of the workout in progress never falls behind it.</summary>
    private void RememberLog(WorkoutExerciseLogDto log, WorkoutExerciseItem? item = null)
    {
        _pinnedRows.Add(log.WorkoutDayExerciseId);
        RememberRows(row => row.WorkoutDayExerciseId != log.WorkoutDayExerciseId ? row : row with
        {
            IsLogged = true,
            Sets = log.ObservedSets is not { Count: > 0 } sets ? row.Sets : row.Sets.Where(set => set.IsWarmup).Concat(
                sets.Select(set => new WorkoutSetDetailDto(set.SetIndex, (double)set.LoadKg, set.RepsCompleted,
                    set.RirActual is { } rir ? 10 - rir : null, false,
                    row.Sets.FirstOrDefault(old => !old.IsWarmup)?.RestTimeSeconds ?? row.RestSeconds,
                    set.LeftSideReps, set.RightSideReps)
                { IsObserved = true, TechniqueAcceptable = set.TechniqueAcceptable })).ToArray(),
            LoggedSetsText = item is null ? row.LoggedSetsText : item.UsesStrengthMetrics
                ? log.CompletedSets.ToString(CultureInfo.InvariantCulture) : item.LoggedSetsText,
            LoggedRepsText = item is null ? row.LoggedRepsText : item.UsesStrengthMetrics
                ? log.CompletedReps.ToString(CultureInfo.InvariantCulture) : item.LoggedRepsText,
            LoggedWeightText = item?.LoggedWeightText ?? row.LoggedWeightText,
            LoggedDurationMinutesText = item?.LoggedDurationMinutesText ?? row.LoggedDurationMinutesText,
            LoggedDistanceKmText = item?.LoggedDistanceKmText ?? row.LoggedDistanceKmText,
            LoggedPaceText = item?.LoggedPaceText ?? row.LoggedPaceText,
            LoggedHeartRateText = item?.LoggedHeartRateText ?? row.LoggedHeartRateText,
            LoggedPowerWattsText = item?.LoggedPowerWattsText ?? row.LoggedPowerWattsText,
            LoggedCadenceRpmText = item?.LoggedCadenceRpmText ?? row.LoggedCadenceRpmText,
            LoggedEffortText = item?.LoggedEffortText ?? row.LoggedEffortText
        });
    }

    private void RememberRows(Func<WorkoutExerciseDetailDto, WorkoutExerciseDetailDto> change)
    {
        if (_detail is not { } detail) return;
        _detail = detail with { Exercises = detail.Exercises.Select(change).ToArray() };
        _ = RememberAsync();
    }

    private Task RememberAsync()
    {
        if (_copies is null || _detail is not { } detail) return Task.CompletedTask;
        return _sessionCreated && _plannedSessionId is { } sessionId && _sessionOccurrence is Guid occurrence
            ? _copies.KeepActiveAsync(new ActiveWorkoutCopy(new ReadySessionRoute(_workoutDayId, sessionId, occurrence),
                _plannedSessionStartedAtUtc, _confirmedActiveSeconds, detail))
            : _copies.KeepAsync(detail);
    }
}
