using MuscleCuties.Core.Models.Enums.Workout;

namespace MuscleCuties.UI.Models.UI.Workout;

/// <summary>
/// The one tag-to-icon mapping for workout surfaces. Tag values are stable activity codes,
/// not display copy, so the same movement type carries the same visual everywhere.
/// </summary>
public static class WorkoutActivityIcons
{
    /// <summary>The per-activity picture a planned session row shows. Planned activities never share one,
    /// and an activity the app cannot name gets a neutral marker instead of a strength picture, so a
    /// week of different sessions never reads as one repeated picture.</summary>
    public static string ForActivity(int activityTypeId) =>
        Enum.IsDefined(typeof(WorkoutActivityType), activityTypeId)
            ? (WorkoutActivityType)activityTypeId switch
            {
                WorkoutActivityType.StrengthHighIntensity => "activity_strength_intensity.png",
                WorkoutActivityType.HighVolumeStrength => "activity_strength_volume.png",
                WorkoutActivityType.RockClimbing => "activity_climbing.png",
                WorkoutActivityType.Yoga => "activity_yoga.png",
                WorkoutActivityType.Hiit => "activity_hiit.png",
                WorkoutActivityType.Cycling => "activity_cycling.png",
                WorkoutActivityType.Running => "activity_running.png",
                WorkoutActivityType.Swimming => "activity_swimming.png",
                WorkoutActivityType.GeneralStrength => "activity_strength_general.png",
                WorkoutActivityType.Walking => "activity_walking.png",
                WorkoutActivityType.Rowing => "activity_rowing.png",
                WorkoutActivityType.Elliptical => "activity_elliptical.png",
                WorkoutActivityType.Mobility => "activity_mobility.png",
                WorkoutActivityType.GentleRecovery => "activity_gentle_recovery.png",
                WorkoutActivityType.RestDay => "activity_rest_day.png",
                _ => "activity_other.png"
            }
            : "activity_other.png";

    /// <summary>The picture shown for an activity tag.</summary>
    public static string ForTag(string? tag) => (tag ?? string.Empty).Trim().ToUpperInvariant() switch
    {
        "STRENGTH" => "activity_strength_general.png",
        "CARDIO" => "activity_running.png",
        "RECOVERY" => "activity_gentle_recovery.png",
        "REST" => "activity_rest_day.png",
        "CLIMBING" => "activity_climbing.png",
        "YOGA" => "activity_yoga.png",
        _ => "activity_other.png"
    };
}
