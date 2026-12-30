using MuscleCuties.UI.Models.UI.Common;
using MuscleCuties.UI.Services.Exercise;
using MuscleCuties.UseCases.Features.Workout.Archive;

namespace MuscleCuties.UI.Models.UI.Workout;

/// <summary>The sets of one exercise in a finished session, grouped so the history page can expand them.</summary>
public partial class ExerciseSetsUiGroup : ObservableObject
{
    [ObservableProperty] private string _volumeSummary = string.Empty;

    /// <summary>Creates the group for a movement; the sets are added afterwards, in order.</summary>
    /// <param name="publicExerciseId">The proven public catalog id from the server; null draws the plain figure.</param>
    public ExerciseSetsUiGroup(string exerciseName, int? publicExerciseId = null)
    {
        ExerciseName = exerciseName;
        Picture = ExerciseTileArt.ForExercise(publicExerciseId ?? 0);
    }

    /// <summary>The exercise's name.</summary>
    public string ExerciseName { get; }

    /// <summary>The muscle map tile of the exercise.</summary>
    public TileArt Picture { get; }

    /// <summary>The saved sets of the exercise.</summary>
    public ObservableCollection<WorkoutExerciseSetDto> Sets { get; } = [];
    /// <summary>The editable sets of the exercise.</summary>
    public ObservableCollection<EditableExerciseSetItem> EditableSets { get; } = [];

    /// <summary>The line under the exercise name; empty when only warm-up sets were recorded.</summary>
    private static string FormatVolumeSummary(int workingSetCount, double totalVolumeKg)
    {
        if (workingSetCount <= 0) return string.Empty;
        var sets = UiTextCatalog.FormatPlural("Workout_History_Sets", workingSetCount);
        return totalVolumeKg <= 0
            ? sets
            : UiTextCatalog.Format("Workout_History_VolumeSummaryFormat", sets, DisplayFormat.WholeNumber(totalVolumeKg));
    }

    /// <summary>Recomputes the volume line from whichever set collection is in use (read-only or editable),</summary>
    /// counting working sets only.</summary>
    public void RefreshSummary()
    {
        if (EditableSets.Count > 0)
        {
            var working = EditableSets.Where(s => !s.IsWarmup).ToList();
            var totalVol = working.Sum(s => s.WeightKg * s.RepsCompleted);
            VolumeSummary = FormatVolumeSummary(working.Count, totalVol);
        }
        else
        {
            var workingSets = Sets.Where(s => !s.IsWarmup).ToList();
            var totalVol = Sets.Where(s => !s.IsWarmup).Sum(s => s.WeightKg * s.RepsCompleted);
            VolumeSummary = FormatVolumeSummary(workingSets.Count, totalVol);
        }
    }
}
