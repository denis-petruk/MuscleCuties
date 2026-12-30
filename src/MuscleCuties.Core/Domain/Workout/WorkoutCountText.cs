namespace MuscleCuties.Core.Domain.Workout;

/// <summary>English count text for server-composed lines, so one item never reads as "1 exercises".</summary>
public static class WorkoutCountText
{
    /// <summary>The count followed by the noun, plural unless the count is exactly one.</summary>
    public static string Of(int count, string noun) => $"{count} {noun}{(count == 1 ? string.Empty : "s")}";
}
