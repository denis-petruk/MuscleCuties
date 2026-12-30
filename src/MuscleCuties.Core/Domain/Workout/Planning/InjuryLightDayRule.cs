using MuscleCuties.Core.Models.Enums.Workout;

namespace MuscleCuties.Core.Domain.Workout.Planning;

/// <summary>What a strength day becomes when every exercise of it loads an injured area: an easy walk when nothing below
/// the shoulders hurts, otherwise a short gentle recovery (easy breathing and rest). The day is never withheld.</summary>
public static class InjuryLightDayRule
{
    private const InjuryFlag WalkingLoads = InjuryFlag.Metatarsal | InjuryFlag.Knee | InjuryFlag.Ankle |
        InjuryFlag.LowBack | InjuryFlag.Hip;

    /// <summary>True when walking loads one of these areas.</summary>
    public static bool LoadsWalking(InjuryFlag sites) => (sites & WalkingLoads) != InjuryFlag.None;

    /// <summary>The light activity with its reviewed duration. A blocked movement or an unknown area never gets the walk.</summary>
    public static ActivitySessionPrescription Choose(InjuryFlag sites, bool hasBlockedMovements)
    {
        return sites == InjuryFlag.None || hasBlockedMovements || LoadsWalking(sites)
            ? Session(WorkoutActivityType.GentleRecovery) : Walk;
    }

    /// <summary>The easy walk with its reviewed duration.</summary>
    public static ActivitySessionPrescription Walk => Session(WorkoutActivityType.Walking);

    private static ActivitySessionPrescription Session(WorkoutActivityType activity) =>
        ActivityPrescriptionRule.Evaluate(new(activity, ActivityExperience.Beginner, null, false, true,
            false, 0, false, false)).Sessions.Single();
}
