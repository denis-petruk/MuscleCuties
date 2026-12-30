using MuscleCuties.Core.Domain.Nutrition.Planning;
using MuscleCuties.Core.Models.Enums.Nutrition;
using MuscleCuties.Core.Models.Enums.Users;

namespace MuscleCuties.Core.Models.Nutrition.Planning;

/// <summary>A meal already fixed for a plan: its dish, and optionally its exact grams per food slug.</summary>
public sealed record PlanLockedMeal(
    string RecipeId,
    IReadOnlyDictionary<string, float>? FixedGrams = null,
    IReadOnlyList<PlanLockedSide>? FixedSides = null)
{
    /// <summary>Keeps a planned meal exactly as it is, sides included.</summary>
    public static PlanLockedMeal From(PlannedMeal meal) => new(meal.Recipe.Id,
        meal.Ingredients.ToDictionary(i => i.Food, i => i.Grams, StringComparer.Ordinal),
        meal.Sides.Select(side => new PlanLockedSide(side.Side, side.Portion.Grams)).ToList());
}

/// <summary>A side that keeps its grams while another meal is planned again.</summary>
public sealed record PlanLockedSide(PlanSide Side, float Grams);

/// <summary>A side next to a planned dish, sized.</summary>
public sealed record PlannedSide(PlanSide Side, PlannedIngredient Portion);

/// <summary>Everything one planning call needs. The same inputs always give the same plan.</summary>
public sealed record DayPlanRequest(
    DateOnly Date,
    ulong UserSeed,
    float Calories,
    float Protein,
    float Carbs,
    float Fats,
    IReadOnlyList<float> NutrientGoals,
    IReadOnlySet<DietaryTag> Diet,
    BreakfastPreference Style,
    IReadOnlyCollection<MealType> Slots,
    IReadOnlyDictionary<MealType, PlanLockedMeal>? Locked = null,
    IReadOnlyDictionary<MealType, IReadOnlySet<string>>? ExcludedRecipeIds = null,
    IReadOnlySet<string>? AvailableFoods = null);

/// <summary>One food placed in a meal, with the grams the planner chose and what they contribute.</summary>
public sealed record PlannedIngredient(string Food, string Role, float Grams, float[] Nutrients, bool[] Unknown);

/// <summary>One meal of the plan. Nutrients are totals for the meal in <see cref="PlanNutrient"/> order.</summary>
public sealed record PlannedMeal(
    MealType MealType,
    PlanRecipe Recipe,
    IReadOnlyList<PlannedIngredient> Ingredients,
    float[] Nutrients,
    bool[] Unknown)
{
    /// <summary>What is served next to the dish. Its nutrients are part of <see cref="Nutrients"/>.</summary>
    public IReadOnlyList<PlannedSide> Sides { get; init; } = [];

    /// <summary>Total grams on the plate.</summary>
    public float TotalGrams => Ingredients.Sum(i => i.Grams);
}

/// <summary>Coverage of one tracked micronutrient over the day.</summary>
public sealed record NutrientCoverage(PlanNutrient Nutrient, float Amount, float Goal, float Ratio, bool Unknown);

/// <summary>The planner's output: the meals, the day totals and the honest coverage.</summary>
public sealed record DayPlanResult(
    DateOnly Date,
    IReadOnlyList<PlannedMeal> Meals,
    IReadOnlyList<MealType> MissingSlots,
    float[] Totals,
    IReadOnlyList<NutrientCoverage> Coverage,
    float MinimumCoverageRatio,
    float Penalty)
{
    /// <summary>Whether every tracked nutrient reaches 95% of its goal.</summary>
    public bool MeetsCoverageFloor => MinimumCoverageRatio >= DayMealPlanner.CoverageFloor;

    /// <summary>What this day holds above an adult upper limit, the diary included. Empty for a day within all of them.</summary>
    public IReadOnlyList<PlanLimitExcess> OverLimits { get; init; } = [];
}
