
namespace MuscleCuties.UI.Models.UI.Workout;

/// <summary>
///     Observable model for inline editing of weight and reps for a set in WorkoutHistoryPage.
/// </summary>
public partial class EditableExerciseSetItem : ObservableObject
{
    [ObservableProperty] private bool _isSaved;

    /// <summary>
    ///     Whether this row is showing its weight and reps fields. The archive shows a logged set as a
    ///     recorded value and only turns the row into an editor when the reader asks for it.
    /// </summary>
    [ObservableProperty] private bool _isEditing;

    [ObservableProperty] private bool _isSaving;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ValueText), nameof(AccessibilityText))]
    private int _repsCompleted;

    [ObservableProperty] private string _repsInput = string.Empty;

    [ObservableProperty] private string _weightInput = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ValueText), nameof(AccessibilityText))]
    private double _weightKg;

    /// <summary>The recorded set as one phrase; a set done with body weight only reads "8 reps" instead of "0 kg".</summary>
    public string ValueText => WeightKg > 0
        ? UiTextCatalog.Format("Workout_Bloom_ReviewSetValueFormat",
            ExerciseSetInputItem.FormatWeightAndReps(WeightKg, RepsCompleted).WeightInput, RepsCompleted)
        : UiTextCatalog.FormatPlural("Workout_Session_Reps", RepsCompleted);

    /// <summary>What the row is called: the warm-up, or the working set's place among the working sets.</summary>
    public string SetLabel => IsWarmup
        ? UiTextCatalog.Get("Workout_History_WarmupSet")
        : UiTextCatalog.Format("Workout_Bloom_ReviewSetFormat", WorkingSetNumber);

    /// <summary>The whole row for the screen reader.</summary>
    public string AccessibilityText => $"{SetLabel}, {ValueText}";

    /// <summary>Creates the editable set from a saved set.</summary>
    public EditableExerciseSetItem(
        Guid id,
        Guid workoutSessionLogId,
        string exerciseName,
        int setNumber,
        double weightKg,
        int repsCompleted,
        bool isWarmup,
        int restTimeSeconds)
    {
        Id = id;
        WorkoutSessionLogId = workoutSessionLogId;
        ExerciseName = exerciseName;
        SetNumber = setNumber;
        WeightKg = weightKg;
        RepsCompleted = repsCompleted;
        IsWarmup = isWarmup;
        RestTimeSeconds = restTimeSeconds;
        var formatted = ExerciseSetInputItem.FormatWeightAndReps(weightKg, repsCompleted);
        WeightInput = formatted.WeightInput;
        RepsInput = formatted.RepsInput;
    }

    /// <summary>Identity of the logged set being edited.</summary>
    public Guid Id { get; init; }
    /// <summary>Session the set belongs to, needed to address the update.</summary>
    public Guid WorkoutSessionLogId { get; init; }
    /// <summary>Exercise the set belongs to, shown in the group header.</summary>
    public string ExerciseName { get; init; } = string.Empty;
    /// <summary>Set number as originally logged.</summary>
    public int SetNumber { get; init; }
    /// <summary>Place among the working sets of the exercise, which is the number the row shows.</summary>
    public int WorkingSetNumber { get; init; }
    /// <summary>Warm-up sets count towards neither working volume nor set totals.</summary>
    public bool IsWarmup { get; init; }
    /// <summary>Rest the session recorded for this set, preserved when only load or reps change.</summary>
    public int RestTimeSeconds { get; init; }

    /// <summary>Reveals the weight and reps fields for this set.</summary>
    [RelayCommand]
    private void BeginEdit() => IsEditing = true;

    /// <summary>Closes the row without keeping a typed change the reader abandoned.</summary>
    [RelayCommand]
    private void CancelEdit()
    {
        var formatted = ExerciseSetInputItem.FormatWeightAndReps(WeightKg, RepsCompleted);
        WeightInput = formatted.WeightInput;
        RepsInput = formatted.RepsInput;
        IsEditing = false;
    }

    /// <summary>Re-reads the typed load and reps, so a save stores what the fields show.</summary>
    public void SyncFromInputs()
    {
        var parsed = ExerciseSetInputItem.ParseWeightAndReps(WeightInput, RepsInput, WeightKg, RepsCompleted);
        WeightKg = parsed.WeightKg;
        RepsCompleted = parsed.RepsCompleted;
    }
}
