namespace MuscleCuties.UI.Controls.Shared;

/// <summary>The row arithmetic of a picker column. Every row has one height, so positions are exact and only
/// the rows on screen need to exist.</summary>
public static class OptionColumnMath
{
    public const double RowHeight = 44;
    public const double ViewportHeight = 220;

    /// <summary>Rows kept alive above and below the viewport, so a fast scroll never shows an empty band.</summary>
    private const int BufferRows = 2;

    /// <summary>How many rows cover the viewport at any offset, buffer included.</summary>
    public const int PoolSize = (int)(ViewportHeight / RowHeight) + 1 + BufferRows * 2;

    /// <summary>The scroll offset that puts a row in the middle, kept inside the scrollable range.</summary>
    public static double CentredOffset(int index, int count)
    {
        var limit = Math.Max(0, count * RowHeight - ViewportHeight);
        return Math.Clamp(index * RowHeight - (ViewportHeight - RowHeight) / 2, 0, limit);
    }

    /// <summary>The first row the pool shows at an offset.</summary>
    public static int FirstRow(double offset, int count)
    {
        var first = (int)Math.Floor(offset / RowHeight) - BufferRows;
        return Math.Clamp(first, 0, Math.Max(0, count - PoolSize));
    }

    /// <summary>The row whose value is closest to the wanted one, or -1 for an empty column.</summary>
    public static int NearestIndex(IReadOnlyList<int> values, int wanted)
    {
        var nearest = -1;
        for (var index = 0; index < values.Count; index++)
        {
            if (nearest < 0 || Math.Abs(values[index] - wanted) < Math.Abs(values[nearest] - wanted))
                nearest = index;
        }

        return nearest;
    }
}
