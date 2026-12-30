using Microsoft.Maui.Graphics;


namespace MuscleCuties.UI.Models.UI.Workout;

/// <summary>
///     Represents an individual session indicator chip rendered inside a schedule day column.
/// </summary>
public sealed record ScheduleSessionChip(
    int WorkoutDayId,
    string Tag,
    Color AccentColor,
    bool IsCompleted,
    int? DayOrder = null,
    string Title = "",
    bool HasReviewFlag = false);

/// <summary>
///     Represents one day in the 7-day Mon–Sun cycle-synced schedule strip
///     shown on the WorkoutPage.
/// </summary>
public sealed partial class ScheduleDayItem : ObservableObject, IWorkoutAgendaScheduleDay
{
    /// <summary>True when this is the day whose featured workout is open.</summary>
    [ObservableProperty] private bool _isSelected;

    /// <summary>Short day label (MON, TUE, … SUN).</summary>
    public string DayLabel { get; init; } = string.Empty;

    /// <summary>Calendar date for this schedule slot.</summary>
    public DateTime Date { get; init; }

    /// <summary>The calendar date as the grouping contract sees it.</summary>
    DateTime IWorkoutAgendaScheduleDay.LocalDate => Date;

    /// <summary>Day number rendered through the shared value formatter.</summary>
    public string DayNumberText => DisplayFormat.DayNumberPadded(Date);

    /// <summary>0-indexed week within the multi-week schedule (0..3).</summary>
    public int WeekIndex { get; init; }

    /// <summary>Workout type tag (STRENGTH, CARDIO, RECOVERY, REST).</summary>
    public string WorkoutTag { get; init; } = string.Empty;

    /// <summary>Workout name for the tooltip / accessibility (e.g. "Upper body push").</summary>
    public string WorkoutTitle { get; init; } = string.Empty;

    /// <summary>Full VoiceOver label: weekday, date, workout and today's marker.</summary>
    public string AccessibilityDescription { get; init; } = string.Empty;

    /// <summary>WorkoutDayId for navigation. 0 for rest/unassigned days.</summary>
    public int WorkoutDayId { get; init; }

    /// <summary>Second session on a safely paired strength day, when present.</summary>
    public int? CompanionWorkoutDayId { get; init; }

    /// <summary>All session IDs scheduled on this day (ordered by DayOrder).</summary>
    public IReadOnlyList<int> SessionWorkoutDayIds { get; init; } = [];

    /// <summary>Ordered session indicator chips scheduled on this day.</summary>
    public IReadOnlyList<ScheduleSessionChip> Sessions { get; set; } = [];

    /// <summary>True when this day or any session on it requires user review (e.g. injury adjustment or easier alternative).</summary>
    public bool HasReviewFlag { get; set; }

    /// <summary>True when this day is today's date.</summary>
    public bool IsToday { get; init; }

    /// <summary>True when today's workout has been completed.</summary>
    public bool IsCompleted { get; set; }

    /// <summary>True for rest days (no workout).</summary>
    public bool IsRestDay { get; init; }

    private const int DaysPerWeek = 7;

    /// <summary>Sunday is day zero in <see cref="DayOfWeek"/>; a Monday-first bar shifts it to the end.</summary>
    private const int MondayOffsetFromSunday = 6;

    /// <summary>Monday-first column (0..6) this day occupies in the seven-column week bar.</summary>
    public int Column => ((int)Date.DayOfWeek + MondayOffsetFromSunday) % DaysPerWeek;

    /// <summary>Accent color matching the workout type.</summary>
    public Color AccentColor { get; init; } = AppThemeResources.GetRequired<Color>("Transparent");

    /// <summary>Text color matching the workout type.</summary>
    public Color AccentTextColor { get; init; } = AppThemeResources.GetRequired<Color>("TextPrimary");
}
