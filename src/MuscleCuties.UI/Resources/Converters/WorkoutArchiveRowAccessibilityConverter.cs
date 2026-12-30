using MuscleCuties.UseCases.Features.Workout.Archive;

namespace MuscleCuties.UI.Resources.Converters;

/// <summary>Reads the same facts as the archive card as one accessible workout-history action.</summary>
public sealed class WorkoutArchiveRowAccessibilityConverter : IValueConverter
{
    private static readonly LocalizedStringConverter LocalizedText = new();
    private static readonly SessionDateConverter Dates = new();

    /// <summary>Speaks the account-local date, the duration, and only the optional facts the card displays.</summary>
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is not WorkoutArchiveSummaryDto session)
            return string.Empty;

        var name = Translate(session.WorkoutName, culture);
        var parts = new List<string>
        {
            string.IsNullOrWhiteSpace(name) ? UiTextCatalog.Get("Workout_History_PastSessionsTitle") : name,
            (string)Dates.Convert(session, typeof(string), null, culture),
        };

        // Only what was recorded: a missing number is silent, as it is on the card.
        if (session.TotalDurationSeconds > 0)
            parts.Add(DisplayFormat.CompletedWorkoutDuration(session.TotalDurationSeconds));

        if (session.RpeRating is { } rpe)
            parts.Add(UiTextCatalog.Format("Workout_History_RpeFormat", rpe));

        if (session.HasSetMetrics)
        {
            if (session.TotalVolumeKg > 0)
                parts.Add($"{UiTextCatalog.Get("Workout_History_VolumeHeader")}: {DisplayFormat.WeightKg(session.TotalVolumeKg)}");

            if (session.TotalSetsCount > 0)
                parts.Add(UiTextCatalog.FormatPlural("Workout_History_Sets", session.TotalSetsCount));
        }

        if (session.PrimaryExercises.Count > 0)
            parts.Add(string.Join(", ", session.PrimaryExercises.Select(exercise => Translate(exercise, culture))));

        return string.Join(". ", parts);
    }

    /// <summary>The accessibility label never writes back to the archive record.</summary>
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();

    private static string Translate(string value, CultureInfo culture) =>
        (string?)LocalizedText.Convert(value, typeof(string), null, culture) ?? string.Empty;
}
