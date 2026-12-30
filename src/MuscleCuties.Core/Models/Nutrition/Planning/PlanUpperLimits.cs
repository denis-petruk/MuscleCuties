using MuscleCuties.Core.Models.Enums.Nutrition;

namespace MuscleCuties.Core.Models.Nutrition.Planning;

/// <summary>What the planner keeps below an adult upper limit.</summary>
public enum PlanLimitedNutrient
{
    Calcium, Iron, Zinc, VitaminD, VitaminB6, Sodium, Selenium, PreformedVitaminA
}

/// <summary>The most an adult should get in a day, from everything she eats. A soft limit is only a preference.</summary>
/// <param name="Nutrient">The nutrient.</param>
/// <param name="Index">Where the planner keeps its running total: a <see cref="PlanNutrient"/>, or one of the slots after them.</param>
/// <param name="Amount">Milligrams; micrograms for vitamin D, selenium and vitamin A.</param>
/// <param name="IsSoft">Whether a day above it is still a good day.</param>
public sealed record PlanUpperLimit(PlanLimitedNutrient Nutrient, int Index, float Amount, bool IsSoft = false);

/// <summary>An amount above its limit in a planned day.</summary>
public sealed record PlanLimitExcess(PlanLimitedNutrient Nutrient, float Amount, float Limit, bool IsSoft);

/// <summary>
/// Adult upper limits. Source unless noted: EFSA, "Overview on Tolerable Upper Intake Levels", version 11 (August 2025),
/// column "Adults", which counts all dietary sources. Magnesium, folate and niacin have limits there only for added forms,
/// not for food, so they are not limited here.
/// </summary>
public static class PlanUpperLimits
{
    /// <summary>Running totals after the sixteen of <see cref="PlanNutrient"/>: sodium, selenium, preformed vitamin A.</summary>
    public const int ExtraCount = 3;

    private const int FirstExtra = 16;

    public static IReadOnlyList<PlanUpperLimit> All { get; } =
    [
        new(PlanLimitedNutrient.Calcium, (int)PlanNutrient.Calcium, 2500f),          // table 1, mg
        new(PlanLimitedNutrient.Iron, (int)PlanNutrient.Iron, 40f),                  // table 2, mg: a "safe level of intake", EFSA has no upper limit for iron
        new(PlanLimitedNutrient.Zinc, (int)PlanNutrient.Zinc, 25f),                  // table 1, mg
        new(PlanLimitedNutrient.VitaminD, (int)PlanNutrient.VitaminD, 100f),         // table 3, mcg
        new(PlanLimitedNutrient.VitaminB6, (int)PlanNutrient.VitaminB6, 12f),        // table 3, mg
        new(PlanLimitedNutrient.Selenium, FirstExtra + 1, 255f),                     // table 1, mcg
        new(PlanLimitedNutrient.PreformedVitaminA, FirstExtra + 2, 3000f),           // table 3, mcg RE, retinol and its esters only
        // US National Academies 2019, "Dietary Reference Intakes for Sodium and Potassium": reduce intakes above 2300 mg.
        // Counts the sodium in the foods, not salt added while cooking.
        new(PlanLimitedNutrient.Sodium, FirstExtra, 2300f, IsSoft: true)
    ];
}
