namespace MuscleCuties.Core.Models.Nutrition.Planning;

/// <summary>
/// Which restrictions a food breaks. A food with no flag set is allowed on every diet. A product that usually contains
/// something is flagged even if some brands do without it. MeatOrFish also covers animal rennet and lard.
/// </summary>
public sealed record PlanFoodDiet(bool MeatOrFish, bool Animal, bool Gluten, bool Lactose);

/// <summary>One food from the embedded catalog. Nutrients are per 100 g; null means the source did not report it.</summary>
public sealed record PlanFood(
    string Slug,
    string Name,
    string NameRu,
    string SeedCode,
    int? FdcId,
    string Group,
    PlanFoodDiet Diet,
    float?[] Per100g,
    float? CookedYield)
{
    /// <summary>Sodium (mg), selenium (mcg) and preformed vitamin A (mcg) per 100 g, only for <see cref="PlanUpperLimits"/>.</summary>
    public float?[] Limits100g { get; init; } = new float?[PlanUpperLimits.ExtraCount];
}

/// <summary>One ingredient of a dish with the grams it may take. Grams always sit on <see cref="Step"/>.</summary>
public sealed record PlanIngredient(
    string Food,
    string Role,
    float Min,
    float Typical,
    float Max,
    float Step);

/// <summary>A dish the planner can place into one meal slot.</summary>
public sealed record PlanRecipe(
    string Id,
    string MealType,
    string? BreakfastStyle,
    string Name,
    string NameRu,
    string Description,
    string DescriptionRu,
    string Cuisine,
    int Minutes,
    IReadOnlyList<PlanIngredient> Ingredients,
    IReadOnlyList<string> Spices,
    IReadOnlyList<string> SpicesRu,
    IReadOnlyList<string> Steps,
    IReadOnlyList<string> StepsRu,
    string? Taste = null,
    string? ShortName = null,
    string? ShortNameRu = null)
{
    /// <summary>Whether the dish is sweet, so that only sweet or neutral sides go next to it. Mains are savoury.</summary>
    public bool IsSweet => string.Equals(Taste ?? BreakfastStyle, "Sweet", StringComparison.OrdinalIgnoreCase);
}
