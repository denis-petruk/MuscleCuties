using MuscleCuties.Core.Models.Enums.Workout;

namespace MuscleCuties.Core.Domain.Workout;

/// <summary>The name a session is shown with. The rolling planner stores one placeholder for every day, so the
/// shown name comes from the muscles that day's exercises train. Stored records keep their value.</summary>
public static class SessionNameRule
{
    public const string PlaceholderName = "Rolling plan";

    public static string Display(string storedName, IEnumerable<MuscleGroup> muscles)
    {
        if (storedName != PlaceholderName) return storedName;
        bool lower = false, upper = false, trunk = false;
        foreach (var muscle in muscles)
        {
            if (muscle is MuscleGroup.Glutes or MuscleGroup.GluteMax or MuscleGroup.GluteMed or MuscleGroup.Quads or
                MuscleGroup.Hamstrings or MuscleGroup.Calves or MuscleGroup.HipFlexors or MuscleGroup.Adductors)
                lower = true;
            else if (muscle is MuscleGroup.Abs or MuscleGroup.Obliques or MuscleGroup.Core or MuscleGroup.LowerBack or
                     MuscleGroup.Erectors)
                trunk = true;
            else
                upper = true;
        }

        return (lower, upper) switch
        {
            (true, true) => "Full body",
            (true, false) => "Lower body",
            (false, true) => "Upper body",
            _ => trunk ? "Core" : "Strength"
        };
    }
}
