namespace MuscleCuties.UI.Models.UI.Workout;

/// <summary>
///     One day of the Train tab's weekly agenda. The day owns the header and the sessions that
///     share that weekday, so a paired day is read as one part of the week rather than as two
///     unrelated cards.
/// </summary>
public sealed class WorkoutDayGroup
{
    /// <summary>Short weekday label shown in the day tile (MON, TUE, …).</summary>
    public required string DayLabel { get; init; }

    /// <summary>Full weekday label shown beside the tile (Monday, …).</summary>
    public required string DayName { get; init; }

    /// <summary>Two-digit day of the month, or empty when the schedule did not carry a date.</summary>
    public string DayNumberText { get; init; } = string.Empty;

    /// <summary>Calendar date of this group, when it came from the dated schedule.</summary>
    public DateTime? Date { get; init; }

    /// <summary>True when this group is today's schedule day.</summary>
    public bool IsToday { get; init; }

    /// <summary>True when every session in the group is complete.</summary>
    public bool IsCompleted { get; init; }

    /// <summary>Localized count of the sessions in this day, such as “2 activities”.</summary>
    public required string ActivityCountText { get; init; }

    /// <summary>Localized day state: Completed, Today, Not logged, Upcoming, or a completed count for a partly done day.</summary>
    public required string StatusText { get; init; }

    /// <summary>The count and state on one line, which is the header's supporting text.</summary>
    public string MetaText => $"{ActivityCountText} · {StatusText}";

    /// <summary>The full VoiceOver label for the day header.</summary>
    public required string AccessibilityDescription { get; init; }

    /// <summary>The selected date reads first, with its one featured session expanded inline.</summary>
    public bool IsSelected { get; init; }
    public bool HasDatedHeader => !string.IsNullOrWhiteSpace(DayName);
    public bool HasSupportingText => !string.IsNullOrWhiteSpace(StatusText);
    public string SupportingText => IsSelected || IsExplicitRest ? StatusText : MetaText;
    public bool IsExplicitRest { get; init; }
    public bool ShowsOtherResume { get; init; }
    public WorkoutItem? InlineWorkout { get; init; }
    public bool HasInlineWorkout => InlineWorkout is not null;
    public bool HasInlineActions => InlineWorkout is { CanMarkOptional: true } or { CanReschedule: true };

    /// <summary>The other sessions scheduled on this day, in plan order.</summary>
    public required IReadOnlyList<WorkoutItem> Items { get; init; }
}
