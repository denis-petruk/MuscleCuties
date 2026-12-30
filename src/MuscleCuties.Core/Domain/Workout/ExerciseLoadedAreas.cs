using MuscleCuties.Core.Models.Enums.Workout;

namespace MuscleCuties.Core.Domain.Workout;

/// <summary>
///     Which body areas an exercise loads, by its reviewed catalog name. The phone needs it when something hurts during a
///     workout, where the server cannot be asked. A test keeps it equal to the reviewed catalog.
/// </summary>
public static class ExerciseLoadedAreas
{
    /// <summary>The reviewed catalog, name by name.</summary>
    public static IReadOnlyDictionary<string, InjuryFlag> Reviewed { get; } = new Dictionary<string, InjuryFlag>
    {
        ["Barbell Hip Thrust"] = InjuryFlag.None,
        ["Machine Hip Thrust"] = InjuryFlag.None,
        ["B-Stance Hip Thrust"] = InjuryFlag.None,
        ["Single-Leg Glute Bridge"] = InjuryFlag.None,
        ["Cable Pull-Through"] = InjuryFlag.LowBack,
        ["45 Degree Back Extension"] = InjuryFlag.LowBack,
        ["Kneeling Cable Kickback"] = InjuryFlag.Knee,
        ["Floor Glute Bridge"] = InjuryFlag.None,
        ["Romanian Deadlift"] = InjuryFlag.LowBack,
        ["Deficit RDL"] = InjuryFlag.LowBack,
        ["Dumbbell RDL"] = InjuryFlag.LowBack,
        ["Single-Leg RDL"] = InjuryFlag.Ankle,
        ["Seated Leg Curl"] = InjuryFlag.Knee,
        ["Lying Leg Curl"] = InjuryFlag.Knee,
        ["Nordic Curl"] = InjuryFlag.Knee,
        ["Good Morning"] = InjuryFlag.LowBack,
        ["Slider Leg Curl"] = InjuryFlag.Knee,
        ["Back Squat"] = InjuryFlag.Knee | InjuryFlag.LowBack,
        ["Hack Squat"] = InjuryFlag.Knee,
        ["Leg Press"] = InjuryFlag.Knee,
        ["Goblet Squat"] = InjuryFlag.Knee,
        ["Bulgarian Split Squat"] = InjuryFlag.Knee | InjuryFlag.Ankle,
        ["Walking Lunge"] = InjuryFlag.Metatarsal | InjuryFlag.Knee,
        ["Step-Up"] = InjuryFlag.Knee,
        ["Reverse Lunge"] = InjuryFlag.Knee,
        ["Bodyweight Squat"] = InjuryFlag.Knee,
        ["Bodyweight Reverse Lunge"] = InjuryFlag.Knee,
        ["Seated Hip Abduction Lean"] = InjuryFlag.None,
        ["Seated Hip Abduction Upright"] = InjuryFlag.None,
        ["Standing Cable Abduction"] = InjuryFlag.None,
        ["Banded Lateral Walk"] = InjuryFlag.None,
        ["Side-Lying Abduction"] = InjuryFlag.None,
        ["Copenhagen Plank"] = InjuryFlag.Hip,
        ["Seated Adduction Machine"] = InjuryFlag.None,
        ["Bodyweight Split Squat"] = InjuryFlag.Knee | InjuryFlag.Ankle,
        ["Pull-Up"] = InjuryFlag.Shoulder,
        ["Lat Pulldown"] = InjuryFlag.None,
        ["Chest-Supported Row"] = InjuryFlag.None,
        ["Seated Cable Row"] = InjuryFlag.LowBack,
        ["Single-Arm DB Row"] = InjuryFlag.LowBack,
        ["Straight-Arm Pulldown"] = InjuryFlag.Shoulder,
        ["Face Pull"] = InjuryFlag.None,
        ["Resistance Band Row"] = InjuryFlag.LowBack,
        ["DB Shoulder Press"] = InjuryFlag.Shoulder,
        ["Machine Shoulder Press"] = InjuryFlag.Shoulder,
        ["Incline DB Press"] = InjuryFlag.Shoulder,
        ["Machine Chest Press"] = InjuryFlag.Shoulder,
        ["Push-Up"] = InjuryFlag.Shoulder | InjuryFlag.Wrist,
        ["Cable Lateral Raise"] = InjuryFlag.Shoulder,
        ["DB Lateral Raise"] = InjuryFlag.Shoulder,
        ["Reverse Pec Deck"] = InjuryFlag.None,
        ["Resistance Band Chest Press"] = InjuryFlag.Shoulder,
        ["Incline DB Curl"] = InjuryFlag.None,
        ["Cable Curl"] = InjuryFlag.None,
        ["Overhead Cable Extension"] = InjuryFlag.Shoulder,
        ["Rope Pushdown"] = InjuryFlag.None,
        ["Resistance Band Biceps Curl"] = InjuryFlag.None,
        ["Dead Bug"] = InjuryFlag.None,
        ["Ab Wheel Rollout"] = InjuryFlag.Shoulder | InjuryFlag.LowBack,
        ["Hollow Hold"] = InjuryFlag.Neck,
        ["Cable Crunch"] = InjuryFlag.Neck,
        ["Pallof Press"] = InjuryFlag.None,
        ["Bird Dog"] = InjuryFlag.None,
        ["Side Plank"] = InjuryFlag.Shoulder,
        ["Suitcase Carry"] = InjuryFlag.None,
        ["Standing Calf Raise"] = InjuryFlag.Metatarsal | InjuryFlag.Ankle,
        ["Seated Calf Raise"] = InjuryFlag.Metatarsal,
        ["Rock Climbing"] = InjuryFlag.Shoulder | InjuryFlag.Wrist,
    };

    // Older plans use a shorter name for the same movement.
    private static readonly Dictionary<string, string> OtherNames = new()
    {
        ["Hip Thrust"] = "Barbell Hip Thrust",
        ["Glute Bridge"] = "Floor Glute Bridge",
        ["Single-Leg Romanian Deadlift"] = "Single-Leg RDL",
        ["Cable Hip Abduction"] = "Standing Cable Abduction",
        ["Back Extension"] = "45 Degree Back Extension",
        ["Calf Raise"] = "Standing Calf Raise",
        ["Incline Push-Up"] = "Push-Up",
        ["Incline Dumbbell Press"] = "Incline DB Press",
        ["Dumbbell Row"] = "Single-Arm DB Row",
        ["Assisted Pull-Up"] = "Pull-Up",
        ["Overhead Press"] = "DB Shoulder Press",
        ["Lateral Raise"] = "DB Lateral Raise",
        ["Triceps Pressdown"] = "Rope Pushdown",
        ["Copenhagen Side Plank"] = "Copenhagen Plank"
    };

    private static readonly Dictionary<string, InjuryFlag> ByName = Reviewed
        .Concat(OtherNames.Select(pair => KeyValuePair.Create(pair.Key, Reviewed[pair.Value])))
        .ToDictionary(pair => Key(pair.Key), pair => pair.Value);

    /// <summary>True when the exercise loads one of the areas. A name nobody reviewed counts as loading every area.</summary>
    public static bool Loads(string name, InjuryFlag areas) =>
        areas != InjuryFlag.None && (!ByName.TryGetValue(Key(name), out var loaded) || (loaded & areas) != InjuryFlag.None);

    private static string Key(string name) => string.Concat(name.Where(char.IsLetterOrDigit)).ToUpperInvariant();
}
