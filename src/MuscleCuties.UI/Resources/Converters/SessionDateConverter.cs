using MuscleCuties.UseCases.Features.Workout.Archive;

namespace MuscleCuties.UI.Resources.Converters;

/// <summary>
///     Formats the account-local session date from the whole summary, not its <c>StartedAt</c>: the day
///     tile and the date line beside it must agree, and the account-local date is the one the owner saw.
///     <c>ConverterParameter=day</c> gives the two-digit day for the tile.
/// </summary>
public sealed class SessionDateConverter : IValueConverter
{
    /// <summary>Formats the session date, or its two-digit day, for display.</summary>
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is not WorkoutArchiveSummaryDto session)
            return string.Empty;

        var date = session.AccountLocalStartedAt ?? session.StartedAt;
        return parameter as string == "day"
            ? date.ToString("dd", CultureInfo.InvariantCulture)
            : DisplayFormat.DateWithWeekday(date);
    }

    /// <summary>Rejects the back conversion; the date only formats for display.</summary>
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
