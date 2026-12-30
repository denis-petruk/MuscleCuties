using MuscleCuties.Core.Domain.Workout;
using MuscleCuties.Core.Models.Enums.Workout;

namespace MuscleCuties.Core.Tests;

public class SessionNameRuleTests
{
    [Theory]
    [InlineData(new[] { MuscleGroup.Glutes, MuscleGroup.Quads, MuscleGroup.Chest }, "Full body")]
    [InlineData(new[] { MuscleGroup.Glutes, MuscleGroup.Quads, MuscleGroup.Core }, "Lower body")]
    [InlineData(new[] { MuscleGroup.Lats, MuscleGroup.Biceps }, "Upper body")]
    [InlineData(new[] { MuscleGroup.Abs, MuscleGroup.Obliques }, "Core")]
    [InlineData(new MuscleGroup[0], "Strength")]
    public void The_stored_plan_placeholder_is_shown_as_the_body_area_it_trains(MuscleGroup[] muscles, string expected) =>
        Assert.Equal(expected, SessionNameRule.Display("Rolling plan", muscles));

    [Fact]
    public void A_real_session_name_is_kept() =>
        Assert.Equal("Glutes & hamstrings", SessionNameRule.Display("Glutes & hamstrings", [MuscleGroup.Chest]));
}
