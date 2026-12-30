
namespace MuscleCuties.UI.Models.UI.Nutrition;

/// <summary>One micronutrient row: intake and goal.</summary>
public class DailyMicronutrientItem
{
    /// <summary>Nutrient name, which also selects its glyph.</summary>
    public string Name { get; set; } = string.Empty;
    /// <summary>Unit the amount and goal are expressed in.</summary>
    public string Unit { get; set; } = string.Empty;
    /// <summary>Intake so far today, in <c>Unit</c>.</summary>
    public float Amount { get; set; }
    /// <summary>Daily target; zero means no target is set, which the row shows instead of an empty bar.</summary>
    public float Goal { get; set; }

    /// <summary>True once intake reaches a positive goal.</summary>
    public bool IsGoalHit => Goal > 0f && Amount >= Goal;
}
