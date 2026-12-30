using MuscleCuties.UI.Models.UI.Workout;
using MuscleCuties.UI.Services.Localization;

namespace MuscleCuties.UI.ViewModels.Workout;

/// <summary>What a tap on a week row does: opens the saved record or the session, or says why neither can open.</summary>
public partial class WorkoutViewModel
{
    private AsyncRelayCommand<WorkoutItem>? _openWeekRowCommand;

    /// <summary>Raised when a tapped week row stayed closed, so the page can bring the action that helps into view.</summary>
    internal event Action? WeekRowRefused;

    /// <summary>Opens a week row's own session, or its saved record when it is done.</summary>
    public AsyncRelayCommand<WorkoutItem> OpenWeekRowCommand => _openWeekRowCommand ??= new AsyncRelayCommand<WorkoutItem>(OpenWeekRowAsync);

    /// <summary>The one rule for opening a session from the week; the rows show it and every open obeys it. Agenda rows are
    /// secondary entry points: an unavailable or held authority cannot be made actionable by opening a different row
    /// through the legacy route.</summary>
    private bool CanOpenSession(int workoutDayId)
    {
        var state = ReadyWorkout;
        return _readyWorkoutTracker is null || !(state.IsOffline ||
            state.PendingWriteId.HasValue && !(state.CanResume && state.LockedSessionDayId == workoutDayId) ||
            state.Kind is ReadyWorkoutKind.Preparing or ReadyWorkoutKind.SafetyBlocked or
                ReadyWorkoutKind.NoFit or ReadyWorkoutKind.ServiceFailure or ReadyWorkoutKind.UnverifiedOffline or
                ReadyWorkoutKind.FirstSetup);
    }

    private bool OpensFromWeek(WorkoutItem row) =>
        row.WorkoutDayId > MissingWorkoutDayId && (row.IsCompleted || CanOpenSession(row.WorkoutDayId));

    private async Task OpenWeekRowAsync(WorkoutItem? row)
    {
        if (row is null) return;
        ClearWeekRowNotes();
        if (!OpensFromWeek(row))
        {
            row.WeekRowNote = ReadyWorkout is { CanResume: true, IsOffline: false } ? UiTextCatalog.Get("Workout_Train_FinishFirst")
                : string.IsNullOrWhiteSpace(ReadyStatusText) ? UiTextCatalog.Get("Workout_Train_RowUnavailable")
                : ReadyStatusText;
            WeekRowRefused?.Invoke();
            return;
        }

        if (row.IsCompleted)
        {
            await OpenCompletedWorkoutAsync(row.WorkoutDayId);
            return;
        }

        CancelPendingCompletedWorkoutOpen();
        await OpenSessionOnceAsync(row.WorkoutDayId);
    }

    /// <summary>Brings every row in line with the current decision; a reason given for the last one no longer holds.</summary>
    private void RefreshWeekRowAccess()
    {
        ClearWeekRowNotes();
        foreach (var row in TrainRows.Concat(OptionalTrainRows))
        {
            row.OpensFromWeek = OpensFromWeek(row);
            row.IsToday = IsTodaySession(row.WorkoutDayId);
            row.IsInProgress = IsTrainInProgress && !row.IsCompleted && ReadyMatchedWorkout?.WorkoutDayId == row.WorkoutDayId;
            row.SpokenDay = WeekdayOf(row.WorkoutDayId) is { Length: > 0 } day ? day : UiTextCatalog.TranslateRuntimeText(row.DayLabel);
            row.WeekRowState = UiTextCatalog.Get(row.IsCompleted ? "Workout_Bloom_Done"
                : row.IsInProgress ? "Workout_Ready_InProgress"
                : row.OpensFromWeek ? "Workout_Train_RowPlanned"
                : ReadyWorkout.Kind == ReadyWorkoutKind.SafetyBlocked ? "Workout_Train_RowOnHold"
                : "Workout_Train_RowUnavailable");
        }
    }

    /// <summary>True for a session done today, or planned for today and not done on another day.</summary>
    private bool IsTodaySession(int workoutDayId) => _completedOn.TryGetValue(workoutDayId, out var done)
        ? done == DateOnly.FromDateTime(DateTime.Today)
        : _datedSchedule.Any(day => day.IsToday &&
            (day.WorkoutDayId == workoutDayId || day.SessionWorkoutDayIds.Contains(workoutDayId)));

    private void ClearWeekRowNotes()
    {
        foreach (var row in TrainRows.Concat(OptionalTrainRows)) row.WeekRowNote = string.Empty;
    }
}
