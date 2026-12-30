using MuscleCuties.Infrastructure.Services.Workout;
using MuscleCuties.UI.Models.UI.Workout;
using MuscleCuties.UI.Services.Localization;
using MuscleCuties.UseCases.Features.Workout.Session.Contracts;

namespace MuscleCuties.UI.ViewModels.Workout;

/// <summary>The live exercise set by set. A tap completes one set on the phone; the last one saves the exercise.
/// Whatever was completed is what gets saved, also when the exercise is left early.</summary>
public partial class WorkoutSessionViewModel
{
    /// <summary>A second tap this soon after a completed set belongs to the first one.</summary>
    private static readonly TimeSpan RepeatedTapTime = TimeSpan.FromMilliseconds(600);
    private DateTimeOffset? _tapSettledAt;

    // The last set of an exercise while its save is on the way: the screen stays on it until the answer is there.
    private ExerciseSetInputItem? _completingSet;
    private ExerciseSetInputItem? _shownSet;

    // Zero kilograms on a weighted movement: asked once per set, then accepted for the rest of that movement.
    private Guid? _zeroWeightAskedFor;
    private readonly HashSet<(int Row, int Exercise, bool Warmup)> _zeroWeightAccepted = [];

    /// <summary>True while the full table of sets is open; the short list stands in its place otherwise.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsSetList), nameof(ShowsSetTable), nameof(SetTableButtonText))]
    private bool _isSetTableOpen;

    /// <summary>The first set still to do, warm-ups included. A saved exercise has none until one is taken back.</summary>
    private static ExerciseSetInputItem? OpenSet(WorkoutExerciseItem? exercise) =>
        exercise is { UsesStrengthMetrics: true, IsLogged: false }
            ? exercise.Sets.FirstOrDefault(set => !set.IsCompleted) : null;

    /// <summary>The set the button completes, also while its save is still on the way.</summary>
    private ExerciseSetInputItem? CurrentSet => IsCompletingHere ? _completingSet : OpenSet(CurrentExercise);

    /// <summary>True while the last set of the exercise on screen is being saved.</summary>
    private bool IsCompletingHere => _completingSet is { } set && CurrentExercise?.Sets.Contains(set) == true;

    /// <summary>The set that follows the current one in the same exercise.</summary>
    private ExerciseSetInputItem? SetAfterCurrent => OpenSet(CurrentExercise) is null ? null
        : CurrentExercise!.Sets.FirstOrDefault(set => !set.IsCompleted && !ReferenceEquals(set, CurrentSet));

    /// <summary>The set the weight and reps cards show. A single set stays there after it was saved.</summary>
    public ExerciseSetInputItem? ActiveSet => CurrentSet ??
        (CurrentExercise is { UsesStrengthMetrics: true, Sets: [var only] } ? only : null);

    /// <summary>The heading above the cards: which set this is, or how many are done when none is left.</summary>
    public string LiveSetHeading
    {
        get
        {
            var working = CurrentExercise?.Sets.Where(set => !set.IsWarmup).ToArray() ?? [];
            if (CurrentSet is { IsWarmup: true } warmup) return warmup.SetDisplayText;
            if (CurrentSet is null && working.Length > 0 && CurrentExercise!.UsesStrengthMetrics)
                return UiTextCatalog.Format("Workout_Live_SetsDoneFormat",
                    working.Count(set => set.IsCompleted), working.Length);
            return UiTextCatalog.Format("Workout_Bloom_LiveSetFormat", CurrentSetNumber(), Math.Max(1, working.Length));
        }
    }

    /// <summary>The pinned button names exactly what it does: this set, or saving when every set is done.</summary>
    public string LiveCompleteSetText => CurrentExercise is { UsesStrengthMetrics: true } && CurrentSet is null
        ? UiTextCatalog.Get("Workout_Live_SaveSets")
        : UiTextCatalog.Format(CurrentSet?.IsWarmup == true
            ? "Workout_Live_CompleteWarmupFormat" : "Workout_Bloom_LiveCompleteSetFormat", CurrentSetNumber());

    /// <summary>What the button leads to, for a screen reader.</summary>
    public string LiveCompleteSetHint => UiTextCatalog.Get(SetAfterCurrent is null
        ? "Workout_Session_SaveAndNextAccessibility" : "Workout_Live_CompleteSetHint");

    /// <summary>The rest that follows the current set; zero before the last set of the workout.</summary>
    private int PromisedRestSeconds => CurrentExercise is not { } exercise ||
        (exercise.UsesStrengthMetrics && CurrentSet is null) ||
        (SetAfterCurrent is null && NextPendingExercise() is null)
            ? 0
            : CurrentSet?.RestTimeSeconds is > 0 and var rest ? rest : 90;

    /// <summary>What follows the set, in one line: the rest, then the next set or the next movement.</summary>
    public string LiveRestAfterSetText
    {
        get
        {
            if (PromisedRestSeconds is not (> 0 and var seconds)) return string.Empty;
            if (SetAfterCurrent is { } next)
                return UiTextCatalog.Format(next.IsWarmup ? "Workout_Live_RestThenWarmupFormat"
                    : "Workout_Live_RestThenSetFormat", seconds, SetNumber(next));
            return UiTextCatalog.Format("Workout_Bloom_LiveRestThenFormat", seconds,
                UiTextCatalog.TranslateRuntimeText(NextPendingExercise()!.Name));
        }
    }

    /// <summary>Advice for choosing a first weight leaves once a working set is done; other advice stays.</summary>
    public bool ShowsRecommendation => CurrentExercise is { HasRecommendationText: true } exercise &&
        (!exercise.IsStartingWeightAdvice || !HasDoneWorkingSet(exercise));
    /// <summary>The same for the request to find a starting weight.</summary>
    public bool ShowsCalibrationPrompt => CurrentExercise is { CalibrationPromptText.Length: > 0 } exercise && !HasDoneWorkingSet(exercise);
    private static bool HasDoneWorkingSet(WorkoutExerciseItem exercise) =>
        exercise.Sets.Any(set => set is { IsWarmup: false, IsCompleted: true });

    /// <summary>True when the short list of sets is shown: more than one set and the full table closed.</summary>
    public bool ShowsSetList => !IsSetTableOpen && CurrentExercise is { UsesStrengthMetrics: true, Sets.Count: > 1 };
    /// <summary>True when the full table of sets is shown.</summary>
    public bool ShowsSetTable => IsSetTableOpen && CurrentExercise?.UsesStrengthMetrics == true;
    /// <summary>Opens or closes the full table.</summary>
    public string SetTableButtonText => UiTextCatalog.Get(IsSetTableOpen ? "Workout_Live_HideSetTable" : "Workout_Live_EditSets");

    // The set whose load is being chosen. Its hint keeps its place until the set is done: a hint that left with the
    // first tap on "+" moved the button up from under the finger, and the next taps missed.
    private ExerciseSetInputItem? _weightHintSet;

    /// <summary>How to choose a load that is not set yet: one she could lift about top reps plus reps left times. Empty
    /// when the set came with a load.</summary>
    public string LiveWeightHintText
    {
        get
        {
            if (CurrentExercise is not { } exercise || ActiveSet is not { } set) return string.Empty;
            if (!exercise.NeedsLoadPrompt || !set.ShowWeight || exercise.RepsToFail <= 0) return string.Empty;
            if (string.IsNullOrWhiteSpace(set.WeightFieldText) || set.WeightFieldText == "0") _weightHintSet = set;
            else if (!ReferenceEquals(_weightHintSet, set)) return string.Empty;
            return UiTextCatalog.Format("Workout_Live_PickWeightHintFormat", exercise.RepsToFail);
        }
    }

    /// <summary>True once a load is in the field: the hint is no longer shown, only its place is kept.</summary>
    public bool IsWeightHintAnswered => ActiveSet is { WeightFieldText: { } weight } &&
        !string.IsNullOrWhiteSpace(weight) && weight != "0";

    /// <summary>The one sentence that says what to do now: "10 reps with 12 kg". Empty when there is no set to do.</summary>
    public string LiveDoNowText
    {
        get
        {
            if (CurrentExercise is not { UsesStrengthMetrics: true } || ActiveSet is not { } set) return string.Empty;
            if (string.IsNullOrWhiteSpace(set.RepsInput)) return string.Empty;
            // No weight in the plan yet: say what to pick, instead of leaving the field empty and silent.
            if (set.ShowWeight && string.IsNullOrWhiteSpace(set.WeightFieldText))
                return UiTextCatalog.Format("Workout_Live_DoNowPickWeightFormat", set.RepsInput);
            return set.ShowWeight && !string.IsNullOrWhiteSpace(set.WeightFieldText) && set.WeightFieldText != "0"
                ? UiTextCatalog.Format("Workout_Live_DoNowWeightFormat", set.RepsInput, set.WeightFieldText)
                : UiTextCatalog.Format("Workout_Live_DoNowRepsFormat", set.RepsInput);
        }
    }

    /// <summary>The exercise the rest leads to: this one while it has a set left, else the next movement.</summary>
    private WorkoutExerciseItem? RestUpExercise => OpenSet(CurrentExercise) is not null ? CurrentExercise : NextPendingExercise();

    /// <summary>The rest bar's picture follows the rest's own visibility.</summary>
    partial void OnIsRestTimerVisibleChanged(bool value)
    {
        OnPropertyChanged("RestPicture");
        OnPropertyChanged(nameof(ShowsRestUpNext));
    }

    /// <summary>The name of what comes after the rest, for the rest bar.</summary>
    public string RestUpName => RestUpExercise is { } exercise ? UiTextCatalog.TranslateRuntimeText(exercise.Name) : string.Empty;

    /// <summary>True only when the rest leads to another exercise than the one on screen: its name is not said twice.</summary>
    public bool ShowsRestUpNext => IsRestTimerVisible && RestUpExercise is { } next && !ReferenceEquals(next, CurrentExercise);

    /// <summary>The preview's muscle map and "Adjust today" stay folded until "More" is tapped.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PreviewDetailsText))]
    private bool _isPreviewDetailsOpen;

    /// <summary>"More" or "Less", for the preview row that opens the folded details.</summary>
    public string PreviewDetailsText => UiTextCatalog.Get(IsPreviewDetailsOpen ? "Workout_Live_LessTools" : "Workout_Live_MoreTools");

    [RelayCommand]
    private void TogglePreviewDetails() => IsPreviewDetailsOpen = !IsPreviewDetailsOpen;

    /// <summary>The tips, notes, rest starter and swap or skip stay folded until "More" is tapped.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LiveMoreText))]
    private bool _isLiveMoreOpen;

    /// <summary>"More" or "Less", for the row that opens the folded tools.</summary>
    public string LiveMoreText => UiTextCatalog.Get(IsLiveMoreOpen ? "Workout_Live_LessTools" : "Workout_Live_MoreTools");

    [RelayCommand]
    private void ToggleLiveMore() => IsLiveMoreOpen = !IsLiveMoreOpen;

    /// <summary>Opens or closes the table with reps left, form, remove and add.</summary>
    [RelayCommand]
    private void ToggleSetTable() => IsSetTableOpen = !IsSetTableOpen;

    /// <summary>Takes a completed set back, so it is the one to do again. The exercise is open until it is redone.</summary>
    [RelayCommand]
    private void ReopenSet(ExerciseSetInputItem? set)
    {
        if (set is null || !CanChangeExercise() || IsCompletingHere ||
            CurrentExercise is not { } exercise || !exercise.Sets.Contains(set)) return;
        if (!set.IsCompleted && !exercise.IsLogged) return;
        if (set is { IsCompleted: true, IsWarmup: false } && _savedLogs.ContainsKey(exercise.WorkoutDayExerciseId) &&
            exercise.Sets.Count(row => row is { IsCompleted: true, IsWarmup: false }) == 1)
        {
            // The server keeps at least one set of a saved exercise, so taking back the last one would not be true.
            ShowInputHint("Workout_Live_KeepOneSavedSet");
            return;
        }
        ErrorText = string.Empty;
        Celebration = CelebrationType.None;
        ResetRestClock();
        exercise.IsLogged = false;
        set.IsCompleted = false;
        RefreshActivityCards();
        RefreshProgress();
        NotifyLiveSets();
        _ = SaveDraftAsync();
    }

    /// <summary>Completes a set that is not the last one: nothing is sent, the next set is ready at once.</summary>
    private CancellationTokenSource? _setAnswerHold;

    /// <summary>How long the drawn check stays on the button after "Set N done". The save and the rest never wait for it.</summary>
    internal const int SetAnswerMilliseconds = 450;

    /// <summary>False under Reduce Motion: the button comes back at once and no check is held.</summary>
    public bool AnswerWithMotion { get; set; } = true;

    /// <summary>True for the moment after "Set N done", while the drawn check takes the button's place.</summary>
    public bool IsSetAnswering { get; private set; }

    private void CompleteSetOnPhone(WorkoutExerciseItem exercise, ExerciseSetInputItem set)
    {
        var rest = PromisedRestSeconds;
        FillNextSet(exercise, set);
        set.IsCompleted = true;
        _restStartedFor = null;
        _tapSettledAt = _clock.GetUtcNow();
        ClickHaptic();
        _ = StartRestTimerAsync(rest);
        NotifyLiveSets();
        BeginSetAnswer();
        // A start or resume that never arrived is repeated with the next tap, so the clock runs again.
        if (_unconfirmed is not null) _ = SessionOpenedAsync();
    }

    private void BeginSetAnswer()
    {
        if (!AnswerWithMotion) return;
        _setAnswerHold?.Cancel();
        var hold = new CancellationTokenSource();
        _setAnswerHold = hold;
        IsSetAnswering = true;
        OnPropertyChanged(nameof(IsSetAnswering));
        _ = EndSetAnswerAsync(hold.Token);
    }

    private async Task EndSetAnswerAsync(CancellationToken token)
    {
        try
        {
            await Task.Delay(SetAnswerMilliseconds, token);
        }
        catch (OperationCanceledException)
        {
            // A newer set owns the button now.
            return;
        }

        IsSetAnswering = false;
        OnPropertyChanged(nameof(IsSetAnswering));
    }

    /// <summary>The next set starts with the weight and reps just used. Values she typed there stay, and a warm-up
    /// gives a working set its load only when that set has none.</summary>
    private static void FillNextSet(WorkoutExerciseItem exercise, ExerciseSetInputItem done)
    {
        if (exercise.Sets.FirstOrDefault(set => !set.IsCompleted && !ReferenceEquals(set, done)) is not { } next) return;
        var weightOnly = next.ValuesWereTyped || next.IsWarmup != done.IsWarmup;
        if (weightOnly && (next.EnteredWeightKg.HasValue || next.HasInvalidWeight)) return;
        next.TakeValuesOf(done, weightOnly);
    }

    private bool IsRepeatedTap() => _tapSettledAt is { } settled &&
        _clock.GetUtcNow() - settled is { Ticks: >= 0 } since && since < RepeatedTapTime;

    /// <summary>Asks for the weight on the first tap; the second tap on the same zero accepts it.</summary>
    private bool AsksForWeight(WorkoutExerciseItem exercise, ExerciseSetInputItem set)
    {
        if (!LacksWeight(exercise, set)) return false;
        if (_zeroWeightAskedFor == set.Id)
        {
            _zeroWeightAccepted.Add((exercise.WorkoutDayExerciseId, exercise.ExerciseId, set.IsWarmup));
            // An empty field accepted as zero is saved as zero, not as the weight of another set.
            if (!set.IsWarmup || set.EnteredWeightKg is not null) set.AcceptZeroWeight();
            return false;
        }
        _zeroWeightAskedFor = set.Id;
        _tapSettledAt = _clock.GetUtcNow();
        ShowInputHint("Workout_Live_AddWeightFirst");
        return true;
    }

    private bool LacksWeight(WorkoutExerciseItem exercise, ExerciseSetInputItem set) =>
        exercise.NeedsLoadPrompt && set.EnteredWeightKg is null or 0m &&
        !_zeroWeightAccepted.Contains((exercise.WorkoutDayExerciseId, exercise.ExerciseId, set.IsWarmup));

    /// <summary>The message for the next tap, or null when it can go ahead. A set in the middle is checked alone; the
    /// last one is checked with everything the save will send.</summary>
    private string? NextTapMessage(WorkoutExerciseItem exercise)
    {
        var set = OpenSet(exercise);
        if (set is null || exercise.Sets.Count(row => !row.IsCompleted) == 1) return InputValidationMessage(exercise, set);
        if (set.IsWarmup) return null; // Warm-ups are never saved.
        if (!set.HasEnteredReps)
            return exercise.IsUnilateral ? "Workout_Session_SideRepsRequired" : "Ui_Workout_Error_SetsReps";
        return exercise.UsesWeight && (set.HasInvalidWeight || !WorkoutWeightEntryRule.IsAcceptable(exercise.ResolveEnteredWeight()))
            ? "Ui_Workout_Error_Weight" : null;
    }

    private void ShowInputHint(string key)
    {
        _inputValidationKey = key;
        ErrorText = key;
    }

    /// <summary>The share of an exercise's sets that is done, 0 to 1.</summary>
    private static double DoneShare(WorkoutExerciseItem exercise) => exercise.IsLogged ? 1
        : exercise.Sets.Count == 0 ? 0 : (double)exercise.Sets.Count(set => set.IsCompleted) / exercise.Sets.Count;

    /// <summary>Moves the current exercise's part of the progress strip to its completed sets.</summary>
    private void ShowSetsDone()
    {
        if (CurrentExercise is not { } exercise || ExerciseProgress.ElementAtOrDefault(CurrentExerciseIndex) is not { IsCurrent: true } part)
            return;
        var moved = part with { SetsDone = DoneShare(exercise) };
        if (moved != part) ExerciseProgress[CurrentExerciseIndex] = moved;
    }

    /// <summary>Raises everything that depends on which set is current.</summary>
    private void NotifyLiveSets()
    {
        ShowSetsDone();
        var current = CurrentSet;
        foreach (var set in CurrentExercise?.Sets ?? []) set.IsActive = !set.IsCompleted && ReferenceEquals(set, current);
        if (!ReferenceEquals(_shownSet, ActiveSet))
        {
            _shownSet = ActiveSet;
            OnPropertyChanged(nameof(ActiveSet));
        }
        OnPropertyChanged(nameof(HasLiveStrengthCards));
        OnPropertyChanged(nameof(LiveSetHeading));
        OnPropertyChanged(nameof(LiveDoNowText));
        OnPropertyChanged(nameof(LiveWeightHintText));
        OnPropertyChanged(nameof(IsWeightHintAnswered));
        OnPropertyChanged("RestPicture");
        OnPropertyChanged(nameof(RestUpName));
        OnPropertyChanged(nameof(ShowsRestUpNext));
        OnPropertyChanged(nameof(LiveCompleteSetText));
        OnPropertyChanged(nameof(LiveCompleteSetHint));
        OnPropertyChanged(nameof(LiveRestAfterSetText));
        OnPropertyChanged(nameof(ShowsRestPromise));
        OnPropertyChanged(nameof(ShowsSetList));
        OnPropertyChanged(nameof(ShowsSetTable));
        OnPropertyChanged(nameof(ShowsRecommendation));
        OnPropertyChanged(nameof(ShowsCalibrationPrompt));
    }

    // ---- What is recorded, and exercises left early ----

    /// <summary>The working sets a save sends: the completed ones. In an exercise that is already saved, a row typed
    /// into the table counts too.</summary>
    private static ExerciseSetInputItem[] WorkingSetsToSave(WorkoutExerciseItem exercise,
        ExerciseSetInputItem? completing = null) =>
        exercise.Sets.Where(set => !set.IsWarmup && (set.IsCompleted || ReferenceEquals(set, completing) ||
            (exercise.IsLogged && (set.IsObserved || set.WasEdited)))).ToArray();

    /// <summary>True when completed sets of this exercise exist only on the phone.</summary>
    private static bool HasUnsavedSets(WorkoutExerciseItem exercise) => exercise is { UsesStrengthMetrics: true, IsLogged: false } &&
        exercise.Sets.Any(set => set is { IsWarmup: false, IsCompleted: true, EffectiveReps: > 0 });

    private WorkoutExerciseItem[] ExercisesWithUnsavedSets() =>
        ActivityCards.SelectMany(activity => activity.Exercises).Where(HasUnsavedSets).ToArray();

    /// <summary>Everything done in this workout: the saved exercises and the sets still only on the phone.</summary>
    private Dictionary<int, WorkoutExerciseLogDto> RecordedLogs()
    {
        var logs = new Dictionary<int, WorkoutExerciseLogDto>(_savedLogs);
        foreach (var exercise in ExercisesWithUnsavedSets()) logs[exercise.WorkoutDayExerciseId] = BuildLogInput(exercise);
        return logs;
    }

    /// <summary>Saves the completed sets of exercises that were left before their last set, and only those sets. False
    /// when they did not arrive; they then stay on the phone, completed, for the next attempt.</summary>
    private async Task<bool> SaveUnsavedSetsAsync(WorkoutExerciseItem[] exercises)
    {
        if (exercises.Length == 0) return true;
        if (!await SessionOpenedAsync() || IsBusy || !await EnsureRollingAccountCurrentAsync()) return false;
        var version = _loadVersion;
        IsBusy = true;
        try
        {
            var logs = exercises.Select(BuildLogInput).ToArray();
            await _session.LogAsync(new LogWorkoutSessionRequest(
                _workoutDayId, DateOnly.FromDateTime(DateTime.Today), logs, _plannedSessionId));
            if (version != _loadVersion) return false;
            foreach (var (exercise, log) in exercises.Zip(logs)) MarkSaved(exercise, log);
            RefreshActivityCards();
            RefreshProgress();
            return true;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Trace.WriteLine($"[WorkoutSession] Save completed sets failed ({exception.GetType().Name}).");
            return false;
        }
        finally
        {
            if (version == _loadVersion) IsBusy = false;
        }
    }

    private void MarkSaved(WorkoutExerciseItem exercise, WorkoutExerciseLogDto log)
    {
        _savedLogs[exercise.WorkoutDayExerciseId] = log;
        exercise.IsLogged = true;
        _skippedIds.Remove(exercise.WorkoutDayExerciseId);
        RememberLog(log, exercise);
    }
}
