using MuscleCuties.UI.Models.UI.Common;
using MuscleCuties.UI.Services.Exercise;

namespace MuscleCuties.UI.Models.UI.Workout;

/// <summary>One exercise the person can exclude from a generated plan.</summary>
/// <param name="exerciseId">The planner definition the exclusion stores.</param>
/// <param name="publicExerciseId">The catalog id of the same exercise, used for its picture only. Null shows the plain figure.</param>
public sealed partial class WorkoutExerciseExclusionOptionItem(int exerciseId, int? publicExerciseId, string name) : ObservableObject
{
    /// <summary>The exercise the option excludes.</summary>
    public int ExerciseId { get; } = exerciseId;
    /// <summary>The muscle map tile of the exercise. An unlinked exercise gets the plain figure, never another exercise's art.</summary>
    public TileArt Picture { get; } = ExerciseTileArt.ForExercise(publicExerciseId ?? 0);
    /// <summary>Exercise name shown beside the checkbox.</summary>
    public string Name { get; } = name;

    [ObservableProperty] private bool _isSelected;

    /// <summary>Toggles the option's selection.</summary>
    [RelayCommand]
    private void Toggle() => IsSelected = !IsSelected;
}

