using MuscleCuties.UI.Models.UI.Common;
using MuscleCuties.UI.Services.Exercise;

namespace MuscleCuties.UI.Models.UI.Workout;

/// <summary>One movement in the pre-session plan preview: its place in the session, its display name, the
/// prescribed target and rest, and either comparable history or light first-load guidance. Reading it never
/// starts a session.</summary>
public sealed record ActivityMovementRow(int Order, string Name)
{
    /// <summary>The prescribed working sets, reps and effort.</summary>
    public string TargetText { get; init; } = string.Empty;
    /// <summary>The prescribed rest between working sets.</summary>
    public string RestText { get; init; } = string.Empty;
    /// <summary>Comparable history when it exists; otherwise the approved light first-load guidance.</summary>
    public string GuidanceText { get; init; } = string.Empty;
    /// <summary>The cues for the B37 technique sheet, empty when none are written.</summary>
    public IReadOnlyList<string> Cues { get; init; } = [];
    /// <summary>Verified target muscles for the technique sheet, empty when the plan names none.</summary>
    public string MuscleText { get; init; } = string.Empty;
    /// <summary>The prescribed row this movement belongs to.</summary>
    public int WorkoutDayExerciseId { get; init; }
    /// <summary>Reviewed catalog exercise id, used to resolve this exercise's muscle map.</summary>
    public int ExerciseId { get; init; }
    /// <summary>The muscle map tile, the same kind of picture in every row.</summary>
    public TileArt Picture => ExerciseTileArt.ForExercise(ExerciseId);
    /// <summary>Whether a reviewed one-day swap can be previewed for this row.</summary>
    public bool CanSwap { get; init; }
    /// <summary>The spoken name of the swap action, naming the movement it changes.</summary>
    public string SwapAccessibilityText { get; init; } = string.Empty;

    public bool HasTarget => !string.IsNullOrWhiteSpace(TargetText);
    public bool HasRest => !string.IsNullOrWhiteSpace(RestText);
    public bool HasGuidance => !string.IsNullOrWhiteSpace(GuidanceText);
}
