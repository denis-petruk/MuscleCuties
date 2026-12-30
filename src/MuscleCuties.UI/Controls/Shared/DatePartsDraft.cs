namespace MuscleCuties.UI.Controls.Shared;

/// <summary>The three columns of a date.</summary>
public enum DatePart
{
    Day,
    Month,
    Year
}

/// <summary>A date being chosen for the first time. It becomes a date only when day, month and year were all
/// picked, so an untouched part is never filled in for the user.</summary>
public sealed class DatePartsDraft
{
    /// <summary>A leap year, so 29 February stays available until the year is known.</summary>
    private const int YearWhileUnknown = 2000;

    public int? Day { get; private set; }
    public int? Month { get; private set; }
    public int? Year { get; private set; }

    /// <summary>How many days the column offers for the month and year picked so far.</summary>
    public int DaysInMonth => Month is { } month ? DateTime.DaysInMonth(Year ?? YearWhileUnknown, month) : 31;

    /// <summary>The chosen date, or null while a part is missing.</summary>
    public DateTime? Date => Day is { } day && Month is { } month && Year is { } year
        ? new DateTime(year, month, day)
        : null;

    /// <summary>Records one part. A day the new month does not have is dropped, so it is asked for again.</summary>
    public void Pick(DatePart part, int value)
    {
        switch (part)
        {
            case DatePart.Day:
                Day = value;
                break;
            case DatePart.Month:
                Month = value;
                break;
            default:
                Year = value;
                break;
        }

        if (Day > DaysInMonth)
            Day = null;
    }
}
