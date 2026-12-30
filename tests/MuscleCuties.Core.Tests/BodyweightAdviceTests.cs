using MuscleCuties.Core.Domain.Workout.Planning;

namespace MuscleCuties.Core.Tests;

public class BodyweightAdviceTests
{
    [Theory]
    [InlineData("Workout_Recommendation_StartingWeight", true, null, "Workout_Recommendation_Bodyweight")]
    [InlineData("Workout_Recommendation_Calibration", true, null, "Workout_Recommendation_Bodyweight")]
    [InlineData("Workout_Recommendation_StartingWeight", false, null, "Workout_Recommendation_StartingWeight")]
    [InlineData("Workout_Recommendation_Calibration", true, 5, "Workout_Recommendation_Calibration")]
    [InlineData("Workout_Recommendation_Hold", true, null, "Workout_Recommendation_Hold")]
    public void A_movement_without_added_weight_is_never_asked_to_pick_one(
        string code, bool bodyweight, int? addedKg, string expected)
    {
        var advice = new StrengthProgressionAdvice(code, addedKg, LoadIncreased: false);
        Assert.Equal(expected, StrengthProgressionAdviceRule.ForAddedWeight(advice, bodyweight).RecommendationCode);
    }
}
