using MuscleCuties.Core.Domain.Workout.Planning.V2;
using MuscleCuties.Core.Models.Enums.Users;

namespace MuscleCuties.Core.Tests.V2;

public sealed class GoalProgrammingRuleTests
{
    [Theory]
    [InlineData(UserGoal.FatLoss, 6, 12, 10, 20, 2, "GoalFatLoss")]
    [InlineData(UserGoal.MuscleTone, 6, 15, 10, 20, 2, "GoalMuscleTone")]
    [InlineData(UserGoal.Strength, 3, 6, 6, 15, 2, "GoalStrength")]
    [InlineData(UserGoal.MaintainHealth, 8, 15, 10, 20, 3, "GoalMaintainHealth")]
    public void Familiar_preferences_are_distinct_and_role_specific(UserGoal goal, int mainMin,
        int mainMax, int accessoryMin, int accessoryMax, int target, string reason)
    {
        var p = GoalProgrammingRule.Resolve(goal, StrengthStyleV2.GeneralStrength,
            TrainingExperienceLevel.Intermediate, true);
        var dose = p.DoseForSlot(null);
        Assert.Equal((mainMin, mainMax, accessoryMin, accessoryMax),
            (dose.CompoundMinReps, dose.CompoundMaxReps, dose.IsolationMinReps, dose.IsolationMaxReps));
        Assert.Equal(target, dose.TargetRir);
        Assert.Equal(reason, p.ReasonCode);
        Assert.Equal(2, dose.DefaultWorkingSets);
        Assert.Equal(goal == UserGoal.Strength ? 180 : 120, dose.CompoundRestSeconds);
        Assert.Equal(90, dose.IsolationRestSeconds);
    }

    [Theory]
    [InlineData(TrainingExperienceLevel.Unknown, true, false)]
    [InlineData(TrainingExperienceLevel.Beginner, true, false)]
    [InlineData(TrainingExperienceLevel.Advanced, false, false)]
    [InlineData(TrainingExperienceLevel.Advanced, true, true)]
    public void Neither_goal_nor_past_familiarity_proves_current_competence(
        TrainingExperienceLevel experience, bool familiar, bool returning)
    {
        var p = GoalProgrammingRule.Resolve(UserGoal.Strength, StrengthStyleV2.GeneralStrength,
            experience, familiar, returning).PreferredDose;
        Assert.Equal((6, 10, 3, 120), (p.CompoundMinReps, p.CompoundMaxReps, p.TargetRir, p.CompoundRestSeconds));
        foreach (var goal in Enum.GetValues<UserGoal>())
        {
            var dose = GoalProgrammingRule.Resolve(goal, StrengthStyleV2.GeneralStrength,
                experience, familiar, returning).PreferredDose;
            Assert.Equal(goal == UserGoal.MaintainHealth ? 4 : 3, dose.TargetRir);
            Assert.Equal(goal == UserGoal.MaintainHealth ? 1 : 2, dose.DefaultWorkingSets);
        }
    }

    [Fact]
    public void Activity_and_progression_express_priorities_not_completed_work()
    {
        var profiles = Enum.GetValues<UserGoal>().ToDictionary(g => g, g =>
            GoalProgrammingRule.Resolve(g, StrengthStyleV2.GeneralStrength, TrainingExperienceLevel.Unknown, false));
        Assert.Equal((GoalTrainingIntent.RetainPerformance, GoalActivityIntent.SustainableActivity),
            (profiles[UserGoal.FatLoss].TrainingIntent, profiles[UserGoal.FatLoss].ActivityIntent));
        Assert.Equal((GoalTrainingIntent.ProgressiveTension, GoalActivityIntent.PreserveSelectedActivities),
            (profiles[UserGoal.MuscleTone].TrainingIntent, profiles[UserGoal.MuscleTone].ActivityIntent));
        Assert.Equal((GoalTrainingIntent.StableMainLifts, GoalActivityIntent.PreserveSelectedActivities),
            (profiles[UserGoal.Strength].TrainingIntent, profiles[UserGoal.Strength].ActivityIntent));
        Assert.Equal((GoalTrainingIntent.BalancedPractice, GoalActivityIntent.CreditCompletedActivity),
            (profiles[UserGoal.MaintainHealth].TrainingIntent, profiles[UserGoal.MaintainHealth].ActivityIntent));
    }

    [Fact]
    public void Fixed_reviewed_slot_has_precedence_over_every_goal()
    {
        var fixedDose = WorkoutPolicyV2.GetStyleSpec(StrengthStyleV2.HighVolumeStrength) with
        { DefaultWorkingSets = 2, TargetRir = 4 };
        foreach (var goal in Enum.GetValues<UserGoal>())
        {
            var preference = GoalProgrammingRule.Resolve(goal, fixedDose.Style, TrainingExperienceLevel.Unknown, false);
            Assert.Equal(4, preference.PreferredDose.TargetRir);
            Assert.Same(fixedDose, preference.DoseForSlot(fixedDose));
            Assert.Throws<ArgumentException>(() => preference.DoseForSlot(
                WorkoutPolicyV2.GetStyleSpec(StrengthStyleV2.GeneralStrength)));
        }
    }

    [Fact]
    public void Unsupported_goal_or_style_is_not_a_fallback_plan()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => GoalProgrammingRule.Resolve(
            (UserGoal)999, StrengthStyleV2.GeneralStrength, TrainingExperienceLevel.Unknown, false));
        Assert.Throws<ArgumentOutOfRangeException>(() => GoalProgrammingRule.Resolve(
            UserGoal.MaintainHealth, (StrengthStyleV2)999, TrainingExperienceLevel.Unknown, false));
    }
}
