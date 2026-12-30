using MuscleCuties.UI.Models.UI.Workout;

namespace MuscleCuties.Core.Tests;

public sealed class WorkoutWeekGeometryTests
{
    [Theory]
    [InlineData(375)]
    [InlineData(390)]
    [InlineData(430)]
    [InlineData(640)]
    public void Reading_sizes_use_seven_equal_targets(double width)
    {
        var dayStrip = WorkoutWeekGeometry.Measure(width, 44, false);
        Assert.False(dayStrip.IsStacked);
        Assert.Equal(7, dayStrip.Columns);
        Assert.Equal(1, dayStrip.Rows);
        Assert.Equal(1, dayStrip.ColumnSpan);
        Assert.True(dayStrip.CellWidth >= 44);
        Assert.Equal(dayStrip.Width, dayStrip.CellWidth * 7, 6);
        Assert.Equal((0, 0), dayStrip.Place(0));
        Assert.Equal((0, 6), dayStrip.Place(6));
    }

    [Theory]
    [InlineData(320, false)]
    [InlineData(349, false)]
    [InlineData(375, true)]
    public void Narrow_and_accessibility_layouts_keep_equal_targets_and_centered_second_row(double width, bool accessibilityText)
    {
        var dayStrip = WorkoutWeekGeometry.Measure(width, 44, accessibilityText);
        Assert.True(dayStrip.IsStacked);
        Assert.Equal(2, dayStrip.Rows);
        Assert.Equal(2, dayStrip.ColumnSpan);
        Assert.True(dayStrip.CellWidth >= 44);
        Assert.Equal((0, 0), dayStrip.Place(0));
        Assert.Equal((0, 6), dayStrip.Place(3));
        Assert.Equal((1, 1), dayStrip.Place(4));
        Assert.Equal((1, 5), dayStrip.Place(6));
    }
}
