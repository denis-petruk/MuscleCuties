using MuscleCuties.UI.Models.UI.Common;
using MuscleCuties.UI.Services.Exercise;
using System.Collections.ObjectModel;
using System.Globalization;
using MuscleCuties.UI.Models.UI.Workout;
using MuscleCuties.UI.Services.Formatting;
using MuscleCuties.UI.Services.Localization;
using MuscleCuties.UseCases.Features.Workout.Planning.Contracts;
using MuscleCuties.UseCases.Features.Workout.Overview.Contracts;

namespace MuscleCuties.UI.ViewModels.Workout;

/// <summary>Train (B09) presentation: one ready week, one Start or Resume, and the hold state.</summary>
public partial class WorkoutViewModel
{
    private AsyncRelayCommand? _openPlanCommand;

    /// <summary>Opens the weekly plan setup and preview page only when asked.</summary>
    public AsyncRelayCommand OpenPlanCommand => _openPlanCommand ??= new AsyncRelayCommand(
        () => _navigateAsync(IsTrainFirstSetup ? "ProfileWorkoutPreferencesPage" : "StrengthPlanGenerationPage"));

    /// <summary>True until this account gets its first plan: Train shows the setup card and the chosen days.</summary>
    public bool IsTrainFirstSetup => ReadyWorkout.Kind == ReadyWorkoutKind.FirstSetup;

    /// <summary>The training days she already chose, listed while no session is planned yet.</summary>
    public IReadOnlyList<FirstSetupDay> FirstSetupDays => FirstSetupCopy.Days(ReadyWorkout.Setup);

    /// <summary>True when the setup card can list the chosen days.</summary>
    public bool HasFirstSetupDays => IsTrainFirstSetup && FirstSetupDays.Count > 0;

    /// <summary>Required sessions of the current week, in order.</summary>
    public ObservableCollection<WorkoutItem> TrainRows { get; } = new();

    /// <summary>Optional sessions of the current week, in order.</summary>
    public ObservableCollection<WorkoutItem> OptionalTrainRows { get; } = new();

    /// <summary>True when the week lists a required session.</summary>
    public bool HasTrainRows => TrainRows.Count > 0;

    /// <summary>True when the week lists an optional session.</summary>
    public bool HasOptionalTrainRows => OptionalTrainRows.Count > 0;

    /// <summary>True when the week lists any session row.</summary>
    public bool HasThisWeekRows => HasTrainRows || HasOptionalTrainRows;

    /// <summary>True until the first week or ready state arrives: the hero and the week keep their place, blank.</summary>
    public bool IsTrainPending => !HasTrainContent;

    /// <summary>True when the week section has rows or waits for the first ones.</summary>
    public bool ShowsThisWeek => HasThisWeekRows || IsTrainPending;

    /// <summary>The hero title; blank while it is unknown.</summary>
    public string TrainHeroTitle => IsTrainPending ? BlankLine : ReadySessionTitle;

    /// <summary>A value that has not arrived yet: a no-break space holds the line's height and says nothing.</summary>
    private const string BlankLine = "\u00A0";

    /// <summary>How many sessions the current week holds, formatted with its label.</summary>
    public string ThisWeekCountText => UiTextCatalog.FormatPlural("Workout_Bloom_WeekCount", SessionCount());

    private int SessionCount()
    {
        var count = 0;
        foreach (var item in Workouts)
            if (!item.IsRestDay) count++;
        return count;
    }

    /// <summary>True when today's ready workout is on hold (S46).</summary>
    public bool IsTrainOnHold => ReadyWorkout.Kind == ReadyWorkoutKind.Returning && ReadyWorkout.IsPaused;

    /// <summary>True when the ready card is the B09 hero card.</summary>
    public bool IsTrainReadyHero => IsTrainPending || IsCheckingToday || HasReadyWorkout && !IsTrainOnHold && ReadyWorkout.Kind is
        ReadyWorkoutKind.Verified or ReadyWorkoutKind.Adapted or ReadyWorkoutKind.Returning
        or ReadyWorkoutKind.OneSafeChoice or ReadyWorkoutKind.Missed;

    /// <summary>True while the plan is read again and today still has a workout: its card keeps its place, without Start.</summary>
    private bool IsCheckingToday => ReadyWorkout.Kind == ReadyWorkoutKind.Preparing && !IsTrainDoneToday &&
        _datedSchedule.FirstOrDefault(day => day.IsToday) is { IsRestDay: false, IsCompleted: false };

    /// <summary>The day each finished session of the shown week was really done, which can differ from its planned day.</summary>
    private readonly Dictionary<int, DateOnly> _completedOn = [];

    private WorkoutItem? DoneToday
    {
        get
        {
            var today = DateOnly.FromDateTime(DateTime.Today);
            return _allWorkouts.LastOrDefault(item => item.IsCompleted && !item.IsRestDay &&
                       _completedOn.TryGetValue(item.WorkoutDayId, out var day) && day == today)
                   ?? (ReadyWorkout.Kind == ReadyWorkoutKind.Completed
                       ? _allWorkouts.LastOrDefault(item => item.IsCompleted && !item.IsRestDay &&
                           !_completedOn.ContainsKey(item.WorkoutDayId) &&
                           item.DayLabel == FormatDayLabel(DateTime.Today.DayOfWeek))
                       : null);
        }
    }

    /// <summary>True when today's training is finished and nothing else is open: the "Done for today" card shows. A hold
    /// that starts afterwards does not take the finished day back; it is one line under the week.</summary>
    public bool IsTrainDoneToday => DoneToday is not null && ReadyWorkout.Kind is ReadyWorkoutKind.Preparing
        or ReadyWorkoutKind.Rest or ReadyWorkoutKind.Completed or ReadyWorkoutKind.Unscheduled
        or ReadyWorkoutKind.SafetyBlocked;

    /// <summary>The workout finished today.</summary>
    public string TrainDoneTitle => DoneToday?.Title ?? string.Empty;

    /// <summary>What was really done on each finished day: seconds and exercises with a saved set.</summary>
    private readonly Dictionary<int, (int Seconds, int Exercises)> _doneSummaries = [];

    /// <summary>What was done: the length and the number of exercises. The plan's own numbers stand in only when the
    /// finished session cannot be read at all.</summary>
    public string TrainDoneDetails
    {
        get
        {
            if (DoneToday is not { } done) return string.Empty;
            if (_doneSummaries.TryGetValue(done.WorkoutDayId, out var saved))
                return DoneText(DoneDuration(saved.Seconds), saved.Exercises);
            return _readSessionAsync is null ? DoneText(UiTextCatalog.TranslateRuntimeText(done.Duration), done.ExerciseCount) : string.Empty;
        }
    }

    private static string DoneDuration(int seconds) => seconds > 0 ? DisplayFormat.CompletedWorkoutDuration(seconds) : string.Empty;

    /// <summary>The recorded length for a finished week row; nothing while it is unread, so the plan never stands in for it.</summary>
    private string? RecordedDuration(WorkoutItem item) => !item.IsCompleted || _readSessionAsync is null ? null
        : _doneSummaries.TryGetValue(item.WorkoutDayId, out var saved) ? DoneDuration(saved.Seconds) : string.Empty;

    private static string DoneText(string duration, int exercises) => string.Join(" · ", new[]
    {
        duration,
        exercises > 0
            ? $"{exercises.ToString(CultureInfo.CurrentCulture)}\u00A0{UiTextCatalog.FormatPlural("Workout_Label_Exercises", exercises)}"
            : string.Empty
    }.Where(part => !string.IsNullOrWhiteSpace(part)));

    /// <summary>Reads what a finished session recorded, for its week row and the "Done for today" card.</summary>
    private async Task ReadDoneSummaryAsync(int workoutDayId, Guid sessionId, int accountRevision)
    {
        if (_readSessionAsync is null || _doneSummaries.ContainsKey(workoutDayId)) return;
        var session = await _readSessionAsync(sessionId);
        if (session is null || accountRevision != _accountRevision) return;
        _doneSummaries[workoutDayId] = (session.TotalDurationSeconds,
            session.Sets.Select(set => set.ExerciseId ?? set.ExerciseName).Distinct().Count());
        RefreshTrainRows();
        OnPropertyChanged(nameof(TrainDoneDetails));
    }

    /// <summary>The next session, or that the week has none left.</summary>
    public string TrainDoneNext => NextSessionText is { } next
        ? UiTextCatalog.Format("Workout_Bloom_RestNextFormat", next)
        : UiTextCatalog.Get("Workout_Train_WeekFinished");

    /// <summary>The next unstarted session after today, once the plan has answered.</summary>
    private RollingPlanOccurrenceDto? NextSession => ReadyWorkout.Kind is not (ReadyWorkoutKind.Rest or ReadyWorkoutKind.Completed
            or ReadyWorkoutKind.ServiceFailure)
        ? null
        : ReadyWorkout.Occurrences
            .Where(item => !item.IsRest && !item.IsStarted && item.LocalDate > DateOnly.FromDateTime(DateTime.Today))
            .OrderBy(item => item.LocalDate)
            .FirstOrDefault();

    /// <summary>The next session's day and name, from the plan or from the week already on screen.</summary>
    private string? NextSessionText
    {
        get
        {
            if (NextSession is { } planned) return DayAndTitle(planned.LocalDate, OccurrenceTitle(planned.OccurrenceId));
            var day = _datedSchedule.Where(item => !item.IsRestDay && !item.IsCompleted && item.Date.Date > DateTime.Today)
                .MinBy(item => item.Date);
            return day is null ? null : DayAndTitle(DateOnly.FromDateTime(day.Date),
                _allWorkouts.FirstOrDefault(item => item.WorkoutDayId == day.WorkoutDayId)?.Title);
        }
    }

    private static string DayAndTitle(DateOnly date, string? title)
    {
        var day = date.ToDateTime(TimeOnly.MinValue).ToString("dddd", CultureInfo.CurrentCulture);
        return string.IsNullOrWhiteSpace(title) ? day : $"{day} · {UiTextCatalog.TranslateRuntimeText(title)}";
    }

    /// <summary>True when the plan can be changed from here at all; a row that cannot act now says why.</summary>
    public bool ShowsPlanChangeRows => CanListPlanChanges && !IsPlanBlocked;

    /// <summary>True when the plan is on hold, so one line stands for the rows that could not act.</summary>
    public bool ShowsPlanOnHoldLine => CanListPlanChanges && IsPlanBlocked;

    /// <summary>True when the hold line carries the action that can lift it; the hold card has its own.</summary>
    public bool ShowsPlanOnHoldAction => ShowsPlanOnHoldLine && IsTrainDoneToday && ReadyHasAction;

    private bool CanListPlanChanges => PlanChanges is not null && HasThisWeekRows && !IsTrainFirstSetup;

    private bool IsPlanBlocked => ReadyWorkout.Kind == ReadyWorkoutKind.SafetyBlocked && !HasActivePlanWork;

    /// <summary>True when a workout can be moved, or could be once the reason under the row is gone.</summary>
    public bool ShowsMoveRow => ShowsPlanChangeRows && MoveRowDetail.Length > 0;

    /// <summary>Which workout would move, or what stands in the way. Empty when there is nothing to move.</summary>
    public string MoveRowDetail
    {
        get
        {
            if (!CanMoveReadyWorkout)
                return IsReadingPlan ? KnownNextWorkoutText ?? string.Empty : PlanChangeBlockedText(null);
            var id = MovableOccurrenceId;
            var date = ReadyWorkout.Occurrences.FirstOrDefault(item => item.OccurrenceId == id)?.LocalDate
                       ?? DateOnly.FromDateTime(DateTime.Today);
            return DayAndTitle(date, OccurrenceTitle(id));
        }
    }

    /// <summary>What a different plan means, or why it cannot be asked for now.</summary>
    public string ReplaceRowDetail => CanRequestReplacement || IsReadingPlan
        ? UiTextCatalog.Get("Workout_Train_ReplaceDetail")
        : PlanChangeBlockedText("Workout_Train_ReplaceUnavailable");

    /// <summary>True while the first decision of this visit is on its way: the rows already say what they will do.</summary>
    private bool IsReadingPlan => ReadyWorkout.Kind == ReadyWorkoutKind.Preparing || IsTrainDoneToday && HasActivePlanWork;

    /// <summary>The next workout of the week on screen, today included.</summary>
    private string? KnownNextWorkoutText => _datedSchedule
        .Where(item => !item.IsRestDay && !item.IsCompleted && item.Date.Date >= DateTime.Today)
        .MinBy(item => item.Date) is { } day
        ? DayAndTitle(DateOnly.FromDateTime(day.Date),
            _allWorkouts.FirstOrDefault(item => item.WorkoutDayId == day.WorkoutDayId)?.Title)
        : null;

    private string PlanChangeBlockedText(string? otherwise)
    {
        var key = HasActivePlanWork ? "Workout_Train_FinishFirst"
            : ReadyWorkout.Kind == ReadyWorkoutKind.ServiceFailure ? "Workout_Rolling_Outcome_Retry"
            : otherwise;
        return key is null ? string.Empty : UiTextCatalog.Get(key);
    }

    /// <summary>Remembers the day a session was really done and shows it in the week.</summary>
    private void RememberCompletedDay(int workoutDayId, DateOnly day)
    {
        if (_completedOn.TryGetValue(workoutDayId, out var known) && known == day) return;
        _completedOn[workoutDayId] = day;
        RefreshTrainRows();
        NotifyTrainPresentation();
    }

    /// <summary>True when the ready state needs the safe state card instead of the hero card.</summary>
    public bool IsTrainSafeState => !IsTrainDoneToday && HasReadyWorkout && !IsTrainOnHold && !IsTrainReadyHero && !IsTrainFirstSetup;

    /// <summary>True when the state line says something the card's title and body do not.</summary>
    public bool HasTrainSafeStatus => ReadyWorkout.Kind != ReadyWorkoutKind.Rest && ReadyStatusText != TrainSafeTitle && ReadyStatusText != TrainSafeBody;

    /// <summary>The small line above the ready title: today and weekday, or the state's own label.</summary>
    public string TrainEyebrow => IsTrainPending || ReadyWorkout.Kind is ReadyWorkoutKind.Verified or ReadyWorkoutKind.Adapted
        or ReadyWorkoutKind.OneSafeChoice || ShowTrainSymptomNotice
        ? UiTextCatalog.Format("Workout_Bloom_TodayFormat", TodayWeekday())
        : ReadyStatusText;

    /// <summary>True when the hero card warns about a symptom logged today; the workout can still be started.</summary>
    public bool ShowTrainSymptomNotice => IsTrainReadyHero && ReadyWorkout is { CanStart: true, SymptomNotice: true };

    /// <summary>The duration number shown large on the hero card.</summary>
    public string TrainDurationValue => IsTrainPending ? BlankLine : SplitDuration().Value;

    /// <summary>The duration unit shown beside the number.</summary>
    public string TrainDurationUnit => SplitDuration().Unit;

    /// <summary>True when the hero card has a duration number to show.</summary>
    public bool HasTrainDuration => !string.IsNullOrWhiteSpace(TrainDurationValue);

    /// <summary>True when the hero's workout is started and not finished: the card says so with a badge.</summary>
    public bool IsTrainInProgress => ReadyWorkout.CanResume && !ReadyWorkout.IsOffline && !IsPendingSession;

    /// <summary>The session details line under the duration: how far a workout in progress is, or what is planned.</summary>
    public string TrainHeroDetails => IsTrainPending ? BlankLine
        : IsTrainInProgress && _sessionCopies?.Progress(ReadyWorkout.ActiveSessionId) is { } progress
            ? $"{UiTextCatalog.Get("Dashboard_Workout_CountExercises")}: {UiTextCatalog.Format("Dashboard_Today_ExercisesOfFormat", progress.Done, progress.Total)}"
            : ReadyEmphasisText;

    /// <summary>The hold card's second line.</summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1822:Mark members as static",
        Justification = "Bound view-model property.")]
    public string TrainHoldMeta => UiTextCatalog.Get("Workout_Bloom_HoldMeta");

    /// <summary>The hold card's secondary action label.</summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1822:Mark members as static",
        Justification = "Bound view-model property.")]
    public string TrainHoldSecondaryText => UiTextCatalog.Get("Workout_Bloom_EndAndSave");

    /// <summary>True when the hold card offers the end action beside Resume.</summary>
    public bool CanEndHold => IsTrainOnHold;

    /// <summary>The caption that dims the week while a workout is on hold.</summary>
    public string TrainWeekCaption => IsTrainPending ? BlankLine : IsTrainOnHold
        ? UiTextCatalog.Get("Workout_Bloom_StartsAfter")
        : ThisWeekCountText;

    /// <summary>The safe state card's body when it differs from its title.</summary>
    public string TrainSafeBody => RestNextSessionText ??
        (string.IsNullOrWhiteSpace(ReadySessionTitle) ? string.Empty : ReadyStatusText);

    /// <summary>The next planned session, only while Train shows a rest day.</summary>
    private RollingPlanOccurrenceDto? RestNextSession => ReadyWorkout.Kind != ReadyWorkoutKind.Rest
        ? null
        : ReadyWorkout.Occurrences
            .Where(item => !item.IsRest && !item.IsStarted && item.LocalDate > DateOnly.FromDateTime(DateTime.Today))
            .OrderBy(item => item.LocalDate)
            .FirstOrDefault();

    /// <summary>This week's sessions from the phone's saved copy, or null. Nothing on Train changes.</summary>
    public async Task<WorkoutOverviewResponse?> ReadSavedWeekAsync(CancellationToken cancellationToken)
    {
        if (_overviewScreen is null || await ResolveOverviewScopeAsync(DateOnly.FromDateTime(DateTime.Today)).ConfigureAwait(false) is not { } scope)
            return null;
        return await _overviewScreen.HydrateAsync(scope, cancellationToken).ConfigureAwait(false);
    }

    private string? RestNextSessionText
    {
        get
        {
            if (RestNextSession is not { } next) return null;
            var day = next.LocalDate.ToDateTime(TimeOnly.MinValue).ToString("dddd", CultureInfo.CurrentCulture);
            var title = OccurrenceTitle(next.OccurrenceId);
            return UiTextCatalog.Format("Workout_Bloom_RestNextFormat", string.IsNullOrWhiteSpace(title)
                ? day
                : $"{day} · {UiTextCatalog.TranslateRuntimeText(title)}");
        }
    }

    /// <summary>The loaded week's name for one planned session, or null when the week does not list it.</summary>
    private string? OccurrenceTitle(Guid? occurrenceId)
    {
        if (occurrenceId is not { } id) return null;
        var dayId = MuscleCuties.Core.Domain.Workout.WorkoutSessionActionRule.ToLegacyIdentifier(id);
        return _allWorkouts.FirstOrDefault(item => item.WorkoutDayId == dayId)?.Title;
    }

    /// <summary>True when the safe state card shows the separate status body.</summary>
    public bool HasTrainSafeBody => !string.IsNullOrWhiteSpace(TrainSafeBody) &&
        !string.Equals(TrainSafeBody, TrainSafeTitle, StringComparison.Ordinal);

    /// <summary>The safe state card's title.</summary>
    public string TrainSafeTitle => ReadyWorkout.Kind == ReadyWorkoutKind.Rest
        ? UiTextCatalog.Get("Dashboard_Workout_RestDay")
        : string.IsNullOrWhiteSpace(ReadySessionTitle)
            ? ReadyStatusText
            : ReadySessionTitle;

    /// <summary>True when the pinned footer shows the one primary action.</summary>
    public bool ShowTrainFooter => !IsTrainPending && IsTrainReadyHero && ReadyHasAction;

    /// <summary>True when the featured section shows the single action for a hold or safe state.</summary>
    public bool ShowFeaturedPrimaryAction => ReadyHasAction && (IsTrainOnHold || IsTrainSafeState) && !ShowsSafetyHoldAction;

    /// <summary>True when a safety hold offers a quiet way to what caused it; a hold never asks with a filled button.</summary>
    public bool ShowsSafetyHoldAction => ReadyHasAction && IsTrainSafeState && ReadyWorkout.Kind == ReadyWorkoutKind.SafetyBlocked;

    /// <summary>The pinned footer's action label.</summary>
    public string TrainFooterActionText => ReadyPrimaryActionText;

    /// <summary>The day the session is on now, under its name; empty when the plan does not say.</summary>
    public string RescheduleCurrentDayText => _movingFromDate is { } date
        ? new RescheduleDateOption(date, string.Empty, string.Empty).SummaryText
        : string.Empty;

    /// <summary>The month and date range over the week grid.</summary>
    public string RescheduleWeekText
    {
        get
        {
            if (AvailableRescheduleDates.Count == 0) return string.Empty;
            var first = AvailableRescheduleDates[0].Date;
            var last = AvailableRescheduleDates[^1].Date;
            var culture = CultureInfo.CurrentCulture;
            var range = first.Month == last.Month
                ? $"{first.ToString("MMMM", culture)} · {first.Day}–{last.Day}"
                : $"{DisplayFormat.DayMonth(first)} – {DisplayFormat.DayMonth(last)}";
            return range.ToUpper(culture);
        }
    }

    /// <summary>The primary move button names the chosen day.</summary>
    public string ReschedulePrimaryText => SelectedRescheduleDate is { } day
        ? UiTextCatalog.Format("Workout_Bloom_MoveToFormat", day.SummaryText)
        : UiTextCatalog.Get("Workout_Reschedule_ConfirmButton");

    /// <summary>The quiet way back that keeps the original day.</summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1822:Mark members as static",
        Justification = "Bound view-model property.")]
    public string RescheduleKeepText => UiTextCatalog.Get("Workout_Bloom_KeepOriginal");

    partial void OnSelectedRescheduleDateChanged(RescheduleDateOption? value)
    {
        OnPropertyChanged(nameof(ReschedulePrimaryText));
    }

    private static string TodayWeekday() => DateTime.Today.ToString("dddd", CultureInfo.CurrentCulture);

    private (string Value, string Unit) SplitDuration()
    {
        var text = UiTextCatalog.TranslateRuntimeText(ReadyEstimateText);
        if (string.IsNullOrWhiteSpace(text)) return (string.Empty, string.Empty);
        var index = 0;
        while (index < text.Length && (char.IsDigit(text[index]) || text[index] is '.' or ',')) index++;
        return index == 0 ? (text, string.Empty) : (text[..index], text[index..].Trim());
    }

    /// <summary>The picture of each session by workout day, chosen from its own exercises, never those of another session.</summary>
    private static Dictionary<int, TileArt?> TrainPictures(WorkoutOverviewResponse summary)
    {
        var days = summary.Workouts.Where(item => !item.IsRestDay).Select(item => item.WorkoutDayId).Distinct().ToList();
        var pictures = ExerciseTileArt.ForWeek(days.Select(day =>
            summary.ExercisePreviews.FirstOrDefault(preview => preview.WorkoutDayId == day)?.ExerciseIds ?? []).ToList());
        return days.Zip(pictures).ToDictionary(pair => pair.First, pair => pair.Second);
    }

    /// <summary>Rebuilds the two week row groups from the current week's sessions.</summary>
    private void RefreshTrainRows()
    {
        TrainRows.Clear();
        OptionalTrainRows.Clear();
        NameWhatDiffers(Workouts.Where(item => !item.IsRestDay).ToList());
        foreach (var item in Workouts)
        {
            if (item.IsRestDay) continue;
            item.CompletedDayLabel = _completedOn.TryGetValue(item.WorkoutDayId, out var done) && item.IsCompleted
                ? done.ToString("ddd", CultureInfo.CurrentCulture)
                : string.Empty;
            item.RecordedDuration = RecordedDuration(item);
            item.ShowTrainDivider = (item.IsOptional ? OptionalTrainRows : TrainRows).Count > 0;
            if (item.IsOptional) OptionalTrainRows.Add(item);
            else TrainRows.Add(item);
        }

        RefreshWeekRowAccess();
        OnPropertyChanged(nameof(HasTrainRows));
        OnPropertyChanged(nameof(HasOptionalTrainRows));
        OnPropertyChanged(nameof(HasThisWeekRows));
        OnPropertyChanged(nameof(ShowsPlanChangeRows));
        OnPropertyChanged(nameof(ShowsMoveRow));
        OnPropertyChanged(nameof(ShowsPlanOnHoldLine));
        OnPropertyChanged(nameof(ShowsPlanOnHoldAction));
        OnPropertyChanged(nameof(ShowsThisWeek));
        OnPropertyChanged(nameof(ThisWeekCountText));
        OnPropertyChanged(nameof(TrainWeekCaption));
    }

    /// <summary>Sessions that share a name are told apart by their first exercises, the ones the others do not have, when
    /// the week is read out; on screen the day and the picture do it.</summary>
    private void NameWhatDiffers(IReadOnlyList<WorkoutItem> sessions)
    {
        foreach (var group in sessions.GroupBy(item => item.Title, StringComparer.OrdinalIgnoreCase))
        {
            var names = group.ToDictionary(item => item, item => _dayPreviews
                .FirstOrDefault(preview => preview.WorkoutDayId == item.WorkoutDayId)?.Names ?? []);
            foreach (var (item, own) in names)
            {
                item.DistinctFocus = string.Empty;
                if (names.Count < 2) continue;
                var others = names.Where(other => other.Key != item).SelectMany(other => other.Value)
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                var unique = own.Where(name => !others.Contains(name)).ToList();
                item.DistinctFocus = string.Join(", ", (unique.Count > 0 ? unique : own)
                    .Distinct(StringComparer.OrdinalIgnoreCase).Take(2).Select(UiTextCatalog.TranslateRuntimeText));
            }
        }
    }

    /// <summary>The full weekday a session was done on or is planned for; empty when the week does not say.</summary>
    private string WeekdayOf(int workoutDayId)
    {
        var date = _completedOn.TryGetValue(workoutDayId, out var done)
            ? done.ToDateTime(TimeOnly.MinValue)
            : _datedSchedule.FirstOrDefault(day => day.WorkoutDayId == workoutDayId)?.Date;
        if (date is not { } known) return string.Empty;
        var name = known.ToString("dddd", CultureInfo.CurrentCulture);
        return char.ToUpper(name[0], CultureInfo.CurrentCulture) + name[1..];
    }

    /// <summary>Raises the Train properties that depend on the ready state.</summary>
    private void NotifyTrainPresentation()
    {
        OnPropertyChanged(nameof(IsTrainPending));
        OnPropertyChanged(nameof(ShowsThisWeek));
        OnPropertyChanged(nameof(TrainHeroTitle));
        OnPropertyChanged(nameof(IsTrainOnHold));
        OnPropertyChanged(nameof(IsTrainReadyHero));
        OnPropertyChanged(nameof(IsTrainSafeState));
        OnPropertyChanged(nameof(IsTrainDoneToday));
        OnPropertyChanged(nameof(TrainDoneTitle));
        OnPropertyChanged(nameof(TrainDoneDetails));
        OnPropertyChanged(nameof(TrainDoneNext));
        OnPropertyChanged(nameof(ShowsPlanChangeRows));
        OnPropertyChanged(nameof(ShowsPlanOnHoldLine));
        OnPropertyChanged(nameof(ShowsPlanOnHoldAction));
        OnPropertyChanged(nameof(MoveRowDetail));
        OnPropertyChanged(nameof(ShowsMoveRow));
        OnPropertyChanged(nameof(ReplaceRowDetail));
        OnPropertyChanged(nameof(HasTrainSafeStatus));
        OnPropertyChanged(nameof(IsTrainFirstSetup));
        OnPropertyChanged(nameof(FirstSetupDays));
        OnPropertyChanged(nameof(HasFirstSetupDays));
        OnPropertyChanged(nameof(TrainEyebrow));
        OnPropertyChanged(nameof(ShowTrainSymptomNotice));
        OnPropertyChanged(nameof(TrainDurationValue));
        OnPropertyChanged(nameof(TrainDurationUnit));
        OnPropertyChanged(nameof(HasTrainDuration));
        OnPropertyChanged(nameof(IsTrainInProgress));
        OnPropertyChanged(nameof(TrainHeroDetails));
        OnPropertyChanged(nameof(TrainHoldMeta));
        OnPropertyChanged(nameof(TrainHoldSecondaryText));
        OnPropertyChanged(nameof(CanEndHold));
        OnPropertyChanged(nameof(TrainWeekCaption));
        OnPropertyChanged(nameof(TrainSafeTitle));
        OnPropertyChanged(nameof(TrainSafeBody));
        OnPropertyChanged(nameof(HasTrainSafeBody));
        OnPropertyChanged(nameof(ShowTrainFooter));
        OnPropertyChanged(nameof(ShowFeaturedPrimaryAction));
        OnPropertyChanged(nameof(ShowsSafetyHoldAction));
        OnPropertyChanged(nameof(TrainFooterActionText));
    }
}
