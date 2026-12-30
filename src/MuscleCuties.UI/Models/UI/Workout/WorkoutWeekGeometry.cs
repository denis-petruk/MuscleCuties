namespace MuscleCuties.UI.Models.UI.Workout;

/// <summary>Layout only: seven equal tap targets, or centered 4 + 3 rows of equal size.</summary>
internal readonly record struct WorkoutWeekGeometry(
    bool IsStacked, double Width, int Columns, int Rows, double ColumnSpacing, double CellWidth)
{
    private const double MaxContentWidth = 640;
    private const double PageInset = 40;
    private const double OuterStrokeAllowance = 2;
    private const double StackedInset = 16;
    private const int DayCount = 7;
    private const int FirstStackedRowDayCount = 4;
    private const int StackedTrackCount = FirstStackedRowDayCount * 2;
    private const double StackedTrackSpacing = 4;

    public int ColumnSpan => IsStacked ? 2 : 1;

    public static WorkoutWeekGeometry Measure(double pageWidth, double minimumTouchWidth, bool accessibilityText)
    {
        var readingWidth = Math.Max(0, Math.Min(pageWidth, MaxContentWidth) - PageInset - OuterStrokeAllowance);
        if (!accessibilityText && readingWidth >= DayCount * minimumTouchWidth)
            return new(false, readingWidth, DayCount, 1, 0, readingWidth / DayCount);

        var width = Math.Max(0, readingWidth - StackedInset);
        var trackWidth = Math.Max(0, (width - StackedTrackSpacing * (StackedTrackCount - 1)) / StackedTrackCount);
        return new(true, width, StackedTrackCount, 2, StackedTrackSpacing, trackWidth * 2 + StackedTrackSpacing);
    }

    public (int Row, int Column) Place(int index) => !IsStacked
        ? (0, index)
        : index < FirstStackedRowDayCount
            ? (0, index * ColumnSpan)
            : (1, (index - FirstStackedRowDayCount) * ColumnSpan + 1);
}
