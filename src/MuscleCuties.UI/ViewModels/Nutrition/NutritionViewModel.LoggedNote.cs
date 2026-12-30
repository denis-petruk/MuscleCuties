// "Roast chicken breast, 100 g · 120 kcal. Undo" after a meal goes into the diary.

using MuscleCuties.Core.Models.Enums.Nutrition;
using MuscleCuties.UI.Models.UI.Nutrition;
using MuscleCuties.UI.Services.Localization;

namespace MuscleCuties.UI.ViewModels.Nutrition;

/// <summary>A short note that a meal went into the diary, with one tap to take it out again.</summary>
public partial class NutritionViewModel
{
    private static readonly TimeSpan LoggedNoteTime = TimeSpan.FromSeconds(4);

    private LoggedNote? _loggedNote;
    // Added foods that did not reach the diary, oldest first. Each keeps its own ids, so trying again cannot store one twice.
    private readonly List<FailedLog> _failedLogs = [];

    /// <summary>True for four seconds after a meal is logged, and until she answers when it could not be saved.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LoggedNoteText), nameof(LoggedNoteActionText), nameof(IsFailedNoteVisible))]
    private bool _isLoggedNoteVisible;

    /// <summary>True once the meal the note names is in the diary; the note's check draws itself then.</summary>
    [ObservableProperty] private bool _isLoggedNoteSaved;

    /// <summary>What was logged and its calories; empty while the note is hidden, so the screen reader says it each time.</summary>
    public string LoggedNoteText => IsLoggedNoteVisible ? _loggedNote?.Text ?? string.Empty : string.Empty;

    /// <summary>True while the note names meals that were not saved; only that note can be put away by hand.</summary>
    public bool IsFailedNoteVisible => IsLoggedNoteVisible && _loggedNote is { IsFailed: true };

    /// <summary>What the note's button does: "Undo", or "Try again" when the meal could not be saved.</summary>
    public string LoggedNoteActionText =>
        UiTextCatalog.Get(_loggedNote is { IsFailed: true } ? "Common_TryAgain" : "Nutrition_DayMenu_UndoLogged");

    /// <summary>Shows the note for <paramref name="name"/>, a name in the app language. Undo waits for the save, then runs <paramref name="undo"/>; it is not run for another account.</summary>
    private LoggedNote ShowLoggedNote(string name, float calories, Task save, Func<Task> undo, MealType? planSlot = null)
    {
        // A planned dish is named by its meal ("Breakfast logged"), so the note stays one line.
        var text = planSlot is { } slot
            ? UiTextCatalog.Format("Nutrition_LoggedNote_MealFormat", UiTextCatalog.Get(MealNameKey(slot)))
            : UiTextCatalog.Format("Nutrition_LoggedNote_Format", name, DisplayFormat.WholeNumber(calories));
        var note = new LoggedNote(text, save, undo, planSlot);
        ShowNote(note);
        HideFailedLoggedNote();
        _ = HideLoggedNoteLaterAsync(note);
        _ = ConfirmLoggedNoteAsync(note);
        return note;
    }

    /// <summary>Keeps added food that did not reach the diary until she tries again. A planned dish says it in its own row
    /// instead. A note about another meal only covers it.</summary>
    /// <param name="key">What names the meal: a new failure of the same one replaces the earlier entry.</param>
    private void AddFailedLog(object key, string name, Func<Task> retry)
    {
        _failedLogs.RemoveAll(failed => failed.Key.Equals(key));
        _failedLogs.Add(new FailedLog(key, name, retry));
        ShowFailedLogs();
    }

    /// <summary>One meal by its name, several by their number.</summary>
    private void ShowFailedLogs() => ShowNote(new LoggedNote(UiTextCatalog.Format("Nutrition_LoggedNote_FailedFormat",
        _failedLogs is [var only] ? only.Name : UiTextCatalog.FormatPlural("Nutrition_LoggedNote_Meals", _failedLogs.Count)),
        Task.CompletedTask, RetryFailedLogsAsync, null) { IsFailed = true });

    private async Task RetryFailedLogsAsync()
    {
        var accountRevision = _accountRevision;
        List<FailedLog> tried = [.. _failedLogs];
        _failedLogs.Clear();
        HideLoggedNote();
        foreach (var failed in tried)
        {
            await failed.Retry();
            if (accountRevision != _accountRevision) return;
        }
    }

    /// <summary>Forgets the meals the failed note names. Nothing is sent, and a save that is already running is left alone.</summary>
    [RelayCommand]
    private void DismissFailedLogs()
    {
        if (IsFailedNoteVisible) ClearLoggedNotes();
    }

    private void ClearLoggedNotes()
    {
        _failedLogs.Clear();
        HideLoggedNote();
    }

    private void ShowNote(LoggedNote note)
    {
        _loggedNote = note;
        IsLoggedNoteSaved = false;
        IsLoggedNoteVisible = true;
        // A second note within the four seconds changes the words of the one that is already shown.
        OnPropertyChanged(nameof(LoggedNoteText));
        OnPropertyChanged(nameof(LoggedNoteActionText));
        OnPropertyChanged(nameof(IsFailedNoteVisible));
    }

    private void LogFromMenu(DayMealPlanItem? plan, Task? save = null)
    {
        if (plan is null) return;
        var slot = plan.MealType;
        ShowLoggedNote(LoggedMealName.Display(plan.MealTitle), plan.Suggestion?.Macros.Calories ?? 0f, save ?? LogPlannedMealCommand.ExecuteAsync(plan),
            () => PlanCard(slot) is { CanUndoLog: true } card ? UndoPlannedMealCommand.ExecuteAsync(card) : Task.CompletedTask, slot);
    }

    /// <summary>Takes the meal out again, or saves every meal again whose save had failed. A meal that is still being saved goes as soon as its save ends.</summary>
    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task UndoLoggedNoteAsync()
    {
        if (_loggedNote is not { } note) return;
        if (note.IsFailed)
        {
            await note.Action();
            return;
        }

        var accountRevision = _accountRevision;
        note.IsUndone = true;
        HideLoggedNote();
        await note.Save;
        if (accountRevision == _accountRevision) await note.Action();
    }

    /// <summary>Takes the note away; meals that still wait to be saved are named again.</summary>
    private void HideLoggedNote()
    {
        _loggedNote = null;
        if (_failedLogs.Count > 0) ShowFailedLogs();
        else IsLoggedNoteVisible = false;
    }

    /// <summary>Hides the note of a planned dish whose save failed; the row then says so itself.</summary>
    private void HideFailedLoggedNote()
    {
        if (_loggedNote?.PlanSlot is { } slot && PlanCard(slot) is not { IsAlreadyLogged: true }) HideLoggedNote();
    }

    /// <summary>Marks the note as saved when its save ended well and the note is still the one on screen.</summary>
    private async Task ConfirmLoggedNoteAsync(LoggedNote note)
    {
        await note.Save;
        if (!ReferenceEquals(_loggedNote, note) || note.Save is Task<bool> { Result: false }) return;
        IsLoggedNoteSaved = true;
    }

    private static string MealNameKey(MealType slot) => slot switch
    {
        MealType.Breakfast => "Nutrition_MealType_Breakfast",
        MealType.Lunch => "Nutrition_MealType_Lunch",
        MealType.Dinner => "Nutrition_MealType_Dinner",
        _ => "Nutrition_MealType_Snack"
    };

    private DayMealPlanItem? PlanCard(MealType slot) => DayPlanMeals.FirstOrDefault(item => item.MealType == slot);

    private async Task HideLoggedNoteLaterAsync(LoggedNote note)
    {
        await Task.Delay(LoggedNoteTime);
        if (ReferenceEquals(_loggedNote, note)) HideLoggedNote();
    }

    private sealed record FailedLog(object Key, string Name, Func<Task> Retry);

    private sealed record LoggedNote(string Text, Task Save, Func<Task> Action, MealType? PlanSlot)
    {
        /// <summary>The meal is not in the diary, so the action saves it again.</summary>
        public bool IsFailed { get; init; }

        /// <summary>She answered the note while its save was still running.</summary>
        public bool IsUndone { get; set; }
    }
}
