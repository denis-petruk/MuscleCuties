using MuscleCuties.Core.Models.Enums.Users;

namespace MuscleCuties.Core.Domain.Workout.Planning.V2;

// Intent guides selection among legal options. It is not permission to progress load,
// prescribe cardio or override a reviewed floor, restriction or readiness decision.
internal enum GoalTrainingIntent { RetainPerformance, ProgressiveTension, StableMainLifts, BalancedPractice }
internal enum GoalActivityIntent { SustainableActivity, PreserveSelectedActivities, CreditCompletedActivity }

internal sealed record GoalProgrammingPreference(
    StrengthStylePrescriptionSpec PreferredDose,
    GoalTrainingIntent TrainingIntent,
    GoalActivityIntent ActivityIntent,
    string ReasonCode)
{
    // An exact reviewed role/slot is a constraint, not a starting point to rewrite.
    internal StrengthStylePrescriptionSpec DoseForSlot(StrengthStylePrescriptionSpec? fixedPrescription)
    {
        if (fixedPrescription is not null && fixedPrescription.Style != PreferredDose.Style)
            throw new ArgumentException("The slot belongs to another strength style.", nameof(fixedPrescription));
        return fixedPrescription ?? PreferredDose;
    }
}

internal static class GoalProgrammingRule
{
    // Product preferences for straight sets only. No weight, performed RIR, eligibility
    // or observed activity is inferred from the primary goal.
    internal static GoalProgrammingPreference Resolve(UserGoal goal, StrengthStyleV2 style,
        TrainingExperienceLevel effectiveExperience, bool familiarWithMovement, bool isReturnCalibration = false)
    {
        var baseline = WorkoutPolicyV2.GetStyleSpec(style);
        var competent = familiarWithMovement && !isReturnCalibration &&
            effectiveExperience is TrainingExperienceLevel.Intermediate or TrainingExperienceLevel.Advanced;
        var initialSets = competent ? baseline.DefaultWorkingSets : Math.Min(2, baseline.DefaultWorkingSets);
        var conservativeRir = !competent && style == StrengthStyleV2.HighVolumeStrength
            ? ActivityPrescriptionRule.HighVolumeStartingRepetitionsInReserve : 3;
        var dose = baseline with { DefaultWorkingSets = initialSets };
        return goal switch
        {
            UserGoal.FatLoss => new(dose with {
                CompoundMinReps = 6, CompoundMaxReps = 12, IsolationMinReps = 10, IsolationMaxReps = 20,
                TargetRir = competent ? 2 : conservativeRir
            }, GoalTrainingIntent.RetainPerformance, GoalActivityIntent.SustainableActivity, "GoalFatLoss"),
            UserGoal.MuscleTone => new(dose with {
                CompoundMinReps = 6, CompoundMaxReps = 15, IsolationMinReps = 10, IsolationMaxReps = 20,
                TargetRir = competent ? 2 : conservativeRir
            }, GoalTrainingIntent.ProgressiveTension, GoalActivityIntent.PreserveSelectedActivities, "GoalMuscleTone"),
            UserGoal.Strength => new(dose with {
                CompoundMinReps = competent ? 3 : 6, CompoundMaxReps = competent ? 6 : 10,
                IsolationMinReps = 6, IsolationMaxReps = 15, TargetRir = competent ? 2 : conservativeRir,
                CompoundRestSeconds = competent ? ActivityPrescriptionRule.StrengthHighIntensityMainRestSeconds
                    : Math.Max(120, baseline.CompoundRestSeconds)
            }, GoalTrainingIntent.StableMainLifts, GoalActivityIntent.PreserveSelectedActivities, "GoalStrength"),
            UserGoal.MaintainHealth => new(dose with {
                DefaultWorkingSets = competent ? Math.Min(2, initialSets) : 1,
                CompoundMinReps = 8, CompoundMaxReps = 15, IsolationMinReps = 10, IsolationMaxReps = 20,
                TargetRir = competent ? 3 : 4
            }, GoalTrainingIntent.BalancedPractice, GoalActivityIntent.CreditCompletedActivity, "GoalMaintainHealth"),
            _ => throw new ArgumentOutOfRangeException(nameof(goal), goal, "Unsupported training goal.")
        };
    }
}
