using MuscleCuties.Core.Domain.Workout;

namespace MuscleCuties.Core.Tests;

public class WorkoutCountTextTests
{
    [Theory]
    [InlineData(0, "0 sets")]
    [InlineData(1, "1 set")]
    [InlineData(2, "2 sets")]
    public void Only_one_item_is_singular(int count, string expected) =>
        Assert.Equal(expected, WorkoutCountText.Of(count, "set"));
}
