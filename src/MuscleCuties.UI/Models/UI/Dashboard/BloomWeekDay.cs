namespace MuscleCuties.UI.Models.UI.Dashboard;

/// <summary>One day in a flat Bloom week strip.</summary>
public sealed record BloomWeekDay(string DayLabel, string DayNumber, bool IsSelected, bool IsOccupied,
    string AccessibilityText);
