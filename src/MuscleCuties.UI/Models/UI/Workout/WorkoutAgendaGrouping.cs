using System.Globalization;

namespace MuscleCuties.UI.Models.UI.Workout;

/// <summary>The session-shaped input of the weekly agenda grouping: no MAUI types, so the rules are testable.</summary>
public interface IWorkoutAgendaSession
{
    /// <summary>The planned day this session opens.</summary>
    int WorkoutDayId { get; }
    /// <summary>The short weekday label the API supplied.</summary>
    string DayLabel { get; }
    /// <summary>True when the session itself is complete.</summary>
    bool IsCompleted { get; }
    /// <summary>The session's status resource key, used to distinguish an unlogged session.</summary>
    string SessionProgressText { get; }
}

/// <summary>The dated schedule day the agenda groups sessions under.</summary>
public interface IWorkoutAgendaScheduleDay
{
    /// <summary>The primary session for the day.</summary>
    int WorkoutDayId { get; }
    /// <summary>The companion half of a two-a-day, when one exists.</summary>
    int? CompanionWorkoutDayId { get; }
    /// <summary>Every session planned on the date.</summary>
    IReadOnlyList<int> SessionWorkoutDayIds { get; }
    /// <summary>The calendar date.</summary>
    DateTime LocalDate { get; }
    /// <summary>True when the date is today.</summary>
    bool IsToday { get; }
    /// <summary>Unclassified weeks or legacy callers never acquire a rest label by default.</summary>
    bool IsRestDay => false;
    /// <summary>The short weekday label supplied for the date.</summary>
    string DayLabel { get; }
}

/// <summary>One grouped weekday before the page adds localized labels and colours.</summary>
public sealed record WorkoutAgendaGroupPlan(
    IWorkoutAgendaScheduleDay? Day,
    string FallbackDayLabel,
    IReadOnlyList<IWorkoutAgendaSession> Sessions,
    bool AllCompleted,
    int CompletedCount,
    int SessionCount,
    string StatusKey);

/// <summary>Display projections used by the single week agenda; the original schedule and sessions stay untouched.</summary>
public sealed record WorkoutAgendaRowPlan(
    IWorkoutAgendaScheduleDay? Day, string FallbackDayLabel, IReadOnlyList<IWorkoutAgendaSession> Sessions,
    IWorkoutAgendaSession? InlineWorkout, string StatusKey, bool IsSelected, bool ShowsOtherResume,
    bool IsExplicitRest);

/// <summary>
///     Groups visible sessions by the dated weekly schedule. A two-a-day stays one weekday
///     group, a session with no matching schedule entry keeps its own fallback group, and the
///     group order follows the calendar rather than the API's session order.
/// </summary>
public static class WorkoutAgendaGrouping
{
    /// <summary>Builds the ordered weekday groups for the sessions currently visible in the week.</summary>
    public static IReadOnlyList<WorkoutAgendaGroupPlan> Build(
        IReadOnlyList<IWorkoutAgendaSession> sessions,
        IReadOnlyList<IWorkoutAgendaScheduleDay> schedule)
    {
        var buckets = new List<WorkoutDayBucket>();
        foreach (var session in sessions)
        {
            var day = schedule.FirstOrDefault(candidate => IsOnScheduleDay(session, candidate));
            var bucket = day is not null
                ? buckets.FirstOrDefault(candidate => candidate.Day?.LocalDate == day.LocalDate)
                : buckets.FirstOrDefault(candidate =>
                    candidate.Day is null &&
                    string.Equals(candidate.FallbackDayLabel, session.DayLabel, StringComparison.OrdinalIgnoreCase));

            if (bucket is null)
            {
                bucket = new WorkoutDayBucket(day, session.DayLabel);
                buckets.Add(bucket);
            }

            bucket.Sessions.Add(session);
        }

        return buckets
            .OrderBy(bucket => bucket.Day?.LocalDate ?? DateTime.MaxValue)
            .Select(bucket => new WorkoutAgendaGroupPlan(
                bucket.Day,
                bucket.FallbackDayLabel,
                bucket.Sessions.ToList(),
                bucket.Sessions.Count > 0 && bucket.Sessions.All(session => session.IsCompleted),
                bucket.Sessions.Count(session => session.IsCompleted),
                bucket.Sessions.Count,
                ResolveStatusKey(bucket.Day, bucket.Sessions)))
            .ToList();
    }

    /// <summary>Selected date first, then the dated week and its undated fallback rows exactly once.</summary>
    public static IReadOnlyList<WorkoutAgendaRowPlan> ProjectWeek(
        IReadOnlyList<IWorkoutAgendaSession> visible, IReadOnlyList<IWorkoutAgendaScheduleDay> schedule,
        IWorkoutAgendaScheduleDay? selected, IWorkoutAgendaSession? dateFocus, int? activeId,
        bool includeOtherRestDays)
    {
        var visibleGroups = Build(visible, schedule);
        // The calendar chooses its focus from the unfiltered plan; a category only filters
        // the other agenda rows. Still require the exact, non-rest scheduled identity here.
        var inline = selected is { IsRestDay: false } && dateFocus is { WorkoutDayId: > 0 } &&
            IsOnScheduleDay(dateFocus, selected) ? dateFocus : null;
        var otherResume = activeId is > 0 && inline?.WorkoutDayId != activeId;
        var rows = new List<WorkoutAgendaRowPlan>();
        if (selected is not null || otherResume)
            TryAdd(selected, null, true);
        foreach (var day in schedule.OrderBy(day => selected is not null && day.LocalDate < selected.LocalDate)
                     .ThenBy(day => day.LocalDate))
            if (day.LocalDate != selected?.LocalDate)
                TryAdd(day, null, false);
        foreach (var fallback in visibleGroups.Where(group => group.Day is null))
            TryAdd(null, fallback, false);
        return rows;

        void TryAdd(IWorkoutAgendaScheduleDay? day, WorkoutAgendaGroupPlan? fallback, bool isSelected)
        {
            var group = fallback ?? (day is null ? null :
                visibleGroups.FirstOrDefault(candidate => candidate.Day?.LocalDate == day.LocalDate));
            IReadOnlyList<IWorkoutAgendaSession> sessions = group?.Sessions ?? [];
            var inlineForRow = isSelected ? inline : null;
            // Match strictly by positive workout identity on the dated row. Never use the title,
            // weekday label, or remove a companion that has its own identity.
            var remainder = sessions.Where(session =>
                !(inlineForRow is not null && day is not null &&
                    IsOnScheduleDay(session, day) && session.WorkoutDayId == inlineForRow.WorkoutDayId) &&
                !(otherResume && session.WorkoutDayId == activeId &&
                    (day is null || IsOnScheduleDay(session, day)))).ToArray();
            var rest = day?.IsRestDay == true;
            if (!isSelected && remainder.Length == 0 && !(rest && includeOtherRestDays)) return;
            rows.Add(new WorkoutAgendaRowPlan(day, group?.FallbackDayLabel ?? string.Empty,
                remainder, inlineForRow, group?.StatusKey ?? string.Empty,
                isSelected, isSelected && otherResume, rest));
        }
    }

    /// <summary>Uses the dates the schedule supplies, with no invented range for an undated week.</summary>
    public static string? FormatWeekRange(IEnumerable<DateTime> suppliedDates, CultureInfo culture)
    {
        var dates = suppliedDates.Order().ToArray();
        if (dates.Length == 0) return null;
        var first = dates[0];
        var last = dates[^1];
        if (first.Date == last.Date)
            return first.ToString("M", culture);
        if (first.Year != last.Year)
            return $"{first.ToString("d MMM yyyy", culture)}–{last.ToString("d MMM yyyy", culture)}";
        var monthFirst = culture.DateTimeFormat.MonthDayPattern.TrimStart().StartsWith('M');
        if (first.Month != last.Month)
            return $"{first.ToString("M", culture)}–{last.ToString("M", culture)}";
        return monthFirst
            ? $"{first.ToString("MMM d", culture)}–{last.Day.ToString(culture)}"
            : $"{first.Day.ToString(culture)}–{last.ToString("d MMM", culture)}";
    }

    /// <summary>True when the session belongs to the scheduled day, including either half of a two-a-day.</summary>
    public static bool IsOnScheduleDay(IWorkoutAgendaSession session, IWorkoutAgendaScheduleDay day) =>
        day.WorkoutDayId == session.WorkoutDayId ||
        day.CompanionWorkoutDayId == session.WorkoutDayId ||
        day.SessionWorkoutDayIds.Contains(session.WorkoutDayId);

    /// <summary>Features only a workout whose positive ID belongs to the selected calendar day.</summary>
    public static TSession? FeaturedSession<TSession>(IReadOnlyList<TSession> sessions,
        IWorkoutAgendaScheduleDay? day, bool isRestDay, int? inProgressWorkoutDayId)
        where TSession : class, IWorkoutAgendaSession
    {
        if (day is null || isRestDay)
            return null;

        var matching = sessions.Where(session =>
            session.WorkoutDayId > 0 && IsOnScheduleDay(session, day)).ToList();
        // An in-progress companion is the current workout, but a different date never takes this card.
        return matching.Find(session => session.WorkoutDayId == inProgressWorkoutDayId)
               ?? matching.Find(session => session.WorkoutDayId == day.WorkoutDayId)
               ?? matching.FirstOrDefault();
    }

    /// <summary>The localized resource key for a group's state.</summary>
    private static string ResolveStatusKey(
        IWorkoutAgendaScheduleDay? day,
        List<IWorkoutAgendaSession> sessions)
    {
        if (sessions.Count > 0 && sessions.All(session => session.IsCompleted))
            return "Workout_Overview_Status_Completed";

        if (sessions.Any(session =>
                session.SessionProgressText == "Workout_Overview_Status_NotLogged"))
            return "Workout_Overview_Status_NotLogged";

        return day?.IsToday == true
            ? "Workout_Overview_Status_Today"
            : "Workout_Overview_Status_Upcoming";
    }

    /// <summary>A weekday bucket while sessions are being grouped.</summary>
    private sealed class WorkoutDayBucket(IWorkoutAgendaScheduleDay? day, string fallbackDayLabel)
    {
        public IWorkoutAgendaScheduleDay? Day { get; } = day;
        public string FallbackDayLabel { get; } = fallbackDayLabel;
        public List<IWorkoutAgendaSession> Sessions { get; } = [];
    }
}