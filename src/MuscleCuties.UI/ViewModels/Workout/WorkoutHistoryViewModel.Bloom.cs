using System.Globalization;
using MuscleCuties.UI.Models.UI.Dashboard;
using MuscleCuties.UI.Services.Formatting;
using MuscleCuties.UI.Services.Localization;
using MuscleCuties.UseCases.Features.Workout.Archive;

namespace MuscleCuties.UI.ViewModels.Workout;

/// <summary>One session in the list, with its place inside its month so the rows of a month read as one card.</summary>
public sealed record HistoryRow(WorkoutArchiveSummaryDto Session, bool IsFirstInMonth, bool IsLastInMonth)
{
    private DateTime Date => Session.AccountLocalStartedAt ?? Session.StartedAt;

    /// <summary>The month over its first row; the year is named only when it is not the current one.</summary>
    public string MonthHeading => (Date.Year == DateTime.Today.Year
        ? Date.ToString("MMMM", CultureInfo.CurrentCulture)
        : DisplayFormat.MonthYearFull(Date)).ToUpper(CultureInfo.CurrentCulture);

    public string Weekday => DisplayFormat.DayOfWeekShortUpper(Date);

    public string Day => DisplayFormat.DayNumber(Date);

    /// <summary>The duration and the set count, each only when it was recorded.</summary>
    public string Support => string.Join(" · ", new[]
    {
        Session.TotalDurationSeconds > 0 ? DisplayFormat.CompletedWorkoutDuration(Session.TotalDurationSeconds) : string.Empty,
        Session.HasSetMetrics && Session.TotalSetsCount > 0
            ? UiTextCatalog.FormatPlural("Workout_History_Sets", Session.TotalSetsCount) : string.Empty
    }.Where(part => part.Length > 0));

    public string Position => (IsFirstInMonth, IsLastInMonth) switch
    {
        (true, true) => "only",
        (true, false) => "first",
        (false, true) => "last",
        _ => "middle"
    };
}

/// <summary>B11 Bloom history header: the six-week minutes chart, the trained total and the week streak,
/// all computed from the loaded archive sessions so the numbers match the persisted records.</summary>
public partial class WorkoutHistoryViewModel
{
    private const int BloomChartWeekCount = 6;

    /// <summary>The six weekly points for the minutes chart; rebuilt from the loaded sessions.</summary>
    public ObservableCollection<DashboardTrendPoint> BloomSparkPoints { get; } = [];

    /// <summary>The week-start labels under the chart, in the same order as the points.</summary>
    public ObservableCollection<string> BloomWeekLabels { get; } = [];

    /// <summary>The loaded sessions as list rows, grouped by month.</summary>
    public ObservableCollection<HistoryRow> Rows { get; } = [];

    /// <summary>The chart needs minutes in at least two weeks of a complete, unfiltered six-week window.</summary>
    public bool BloomHasChart => ShowHistorySummary && !IsFilteredByMonth && IsChartWindowLoaded &&
        BloomSparkPoints.Count(point => point.WeightKg is > 0) >= 2;

    private bool IsChartWindowLoaded => !HasMoreSessions || (BloomSparkPoints.Count > 0 &&
        Sessions.Any(session => DateOnly.FromDateTime(session.StartedAt.ToLocalTime()) < BloomSparkPoints[0].Date));

    /// <summary>The chart as one sentence for VoiceOver: each week and its minutes.</summary>
    public string BloomChartSummaryText => UiTextCatalog.Format("Workout_History_Bloom_ChartSummaryFormat",
        string.Join(", ", BloomSparkPoints.Select(point =>
            $"{DisplayFormat.DayMonth(point.Date)}: {DisplayFormat.Minutes(point.WeightKg ?? 0)}")));

    /// <summary>True when every session is loaded, so the total time is known; otherwise the stat is absent.</summary>
    public bool HasBloomTotalTrained => !HasMoreSessions;

    /// <summary>True when the streak is known: every session is loaded and no month is picked.</summary>
    public bool HasBloomStreak => !HasMoreSessions && !IsFilteredByMonth;

    /// <summary>Total time trained across the loaded sessions, shown in the stats row.</summary>
    public string BloomTotalTrainedText => !HasBloomTotalTrained
        ? string.Empty
        : FormatBloomDuration(Sessions.Sum(session => Math.Max(0, session.TotalDurationSeconds)));

    /// <summary>Consecutive weeks with a session, counted back from the latest session week.</summary>
    public string BloomStreakWeeksText
    {
        get
        {
            if (!HasBloomStreak)
                return string.Empty;

            var weeks = Sessions
                .Select(session => WeekStart(DateOnly.FromDateTime(session.StartedAt.ToLocalTime())))
                .ToHashSet();
            if (weeks.Count == 0)
                return UiTextCatalog.Get("Workout_History_Bloom_Unknown");

            var streak = 0;
            for (var cursor = weeks.Max(); weeks.Contains(cursor); cursor = cursor.AddDays(-7))
                streak++;

            return streak == 1
                ? UiTextCatalog.Get("Workout_History_Bloom_StreakWeekOne")
                : UiTextCatalog.Format("Workout_History_Bloom_StreakWeeksManyFormat", streak);
        }
    }

    /// <summary>Rebuilds the chart points and derived header texts from the loaded sessions.</summary>
    private void NotifyBloomHistory()
    {
        var latest = Sessions.Count > 0
            ? WeekStart(DateOnly.FromDateTime(Sessions.Max(session => session.StartedAt).ToLocalTime()))
            : WeekStart(DateOnly.FromDateTime(DateTime.Today));
        BloomSparkPoints.Clear();
        BloomWeekLabels.Clear();
        for (var index = BloomChartWeekCount - 1; index >= 0; index--)
        {
            var start = latest.AddDays(-7 * index);
            var end = start.AddDays(7);
            var seconds = Sessions
                .Where(session =>
                {
                    var day = DateOnly.FromDateTime(session.StartedAt.ToLocalTime());
                    return day >= start && day < end;
                })
                .Sum(session => Math.Max(0, session.TotalDurationSeconds));
            BloomSparkPoints.Add(new DashboardTrendPoint(start, Math.Round(seconds / 60d, 1), null));
            BloomWeekLabels.Add(DisplayFormat.DayMonth(start));
        }

        SyncRows();
        OnPropertyChanged(nameof(BloomChartSummaryText));
        NotifyBloomTotals();
    }

    partial void OnHasMoreSessionsChanged(bool value) => NotifyBloomTotals();

    private void NotifyBloomTotals()
    {
        OnPropertyChanged(nameof(BloomHasChart));
        OnPropertyChanged(nameof(HasBloomTotalTrained));
        OnPropertyChanged(nameof(HasBloomStreak));
        OnPropertyChanged(nameof(BloomTotalTrainedText));
        OnPropertyChanged(nameof(BloomStreakWeeksText));
    }

    /// <summary>Updates only the rows that changed, so appending a page keeps the scroll position.</summary>
    private void SyncRows()
    {
        static (int, int) Month(WorkoutArchiveSummaryDto session) =>
            ((session.AccountLocalStartedAt ?? session.StartedAt).Year,
                (session.AccountLocalStartedAt ?? session.StartedAt).Month);

        for (var index = 0; index < Sessions.Count; index++)
        {
            var month = Month(Sessions[index]);
            var row = new HistoryRow(Sessions[index],
                index == 0 || Month(Sessions[index - 1]) != month,
                index == Sessions.Count - 1 || Month(Sessions[index + 1]) != month);
            if (index == Rows.Count)
                Rows.Add(row);
            else if (Rows[index] != row)
                Rows[index] = row;
        }

        while (Rows.Count > Sessions.Count)
            Rows.RemoveAt(Rows.Count - 1);
    }

    private static DateOnly WeekStart(DateOnly day) => day.AddDays(-(((int)day.DayOfWeek + 6) % 7));

    private static string FormatBloomDuration(int totalSeconds)
    {
        if (totalSeconds <= 0)
            return UiTextCatalog.Get("Workout_History_Bloom_Unknown");
        var hours = totalSeconds / 3600;
        var minutes = totalSeconds % 3600 / 60;
        return hours > 0
            ? UiTextCatalog.Format("Workout_History_Bloom_HoursMinutesFormat", hours, minutes)
            : UiTextCatalog.Format("Workout_History_Bloom_MinutesFormat", minutes);
    }
}
