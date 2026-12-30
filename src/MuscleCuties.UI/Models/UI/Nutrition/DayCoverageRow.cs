using MuscleCuties.UI.Services.Localization;

namespace MuscleCuties.UI.Models.UI.Nutrition;

/// <summary>How far one nutrient or macro gets today: what is eaten, and what the open dishes of the plan add.</summary>
/// <param name="ValueText">The percent of the goal, or grams of grams for a macro.</param>
/// <param name="EatenShare">The eaten part of the bar, 0 to 1.</param>
/// <param name="PlannedShare">The planned part of the bar after the eaten one; both together never pass 1.</param>
public sealed record DayCoverageRow(string Name, string ValueText, float EatenShare, float PlannedShare)
{
    /// <summary>True when there is a goal to draw the bar against.</summary>
    public bool HasGoal { get; init; } = true;
    /// <summary>The row as one phrase for the screen reader.</summary>
    public string AccessibilityText => HasGoal
        ? UiTextCatalog.Format("Nutrition_DaySheet_RowA11yFormat", Name, ValueText, (int)MathF.Floor(EatenShare * 100f))
        : $"{Name}: {ValueText}";

    /// <summary>A row for amounts against a goal; the bar stops at the goal.</summary>
    public static DayCoverageRow Create(string name, string valueText, float eaten, float planned, float goal)
    {
        if (goal <= 0f) return new DayCoverageRow(name, valueText, 0f, 0f) { HasGoal = false };
        var eatenShare = Math.Clamp(eaten / goal, 0f, 1f);
        return new DayCoverageRow(name, valueText, eatenShare, Math.Clamp(planned / goal, 0f, 1f - eatenShare));
    }
}

/// <summary>One tracked nutrient of today: the eaten and the still planned amount against the goal.</summary>
public sealed record DayNutrient(string Name, float Eaten, float Planned, float Goal)
{
    /// <summary>Eaten and planned together as a share of the goal.</summary>
    public float Ratio => (Eaten + Planned) / Goal;
    /// <summary>The share as a whole percent, rounded down so that a goal is never claimed early.</summary>
    public int Percent => (int)MathF.Floor(Math.Max(0f, Ratio) * 100f);
}
