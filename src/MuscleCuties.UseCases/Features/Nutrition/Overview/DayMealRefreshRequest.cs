using MuscleCuties.Core.Domain.Nutrition.Planning;
using MuscleCuties.Core.Models.Enums.Nutrition;
using MuscleCuties.Core.Models.Nutrition.Planning;
using MuscleCuties.UseCases.Features.Nutrition.Overview.Contracts;

namespace MuscleCuties.UseCases.Features.Nutrition.Overview;

/// <summary>
/// Reads the client's part of a "another dish" request: the refused dishes and what the other slots show. Sizes and grams
/// are bounded; ids the catalog does not know are ignored, so an old plan on screen never fails the request.
/// </summary>
public static class DayMealRefreshRequest
{
    /// <summary>Most refused dishes one request may carry. The catalog has fewer dishes per slot.</summary>
    public const int MaximumRefusedDishes = 200;

    private const int MaximumOtherMeals = 4;
    private const int MaximumIngredients = 40;
    private const int MaximumSides = 6;
    private const int MaximumIdLength = 120;
    private const float MaximumGrams = 2000f;

    /// <summary>Refuses lists and grams outside the bounds.</summary>
    public static void Validate(DayMealPlanItemDto item)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (item.RefusedRecipeIds is { } refused &&
            (refused.Count > MaximumRefusedDishes || refused.Any(id => !IsId(id))))
            throw new ArgumentOutOfRangeException(nameof(item), "The refused dishes are out of bounds.");
        if (item.OtherMeals is { } others)
            Validate(others);
    }

    /// <summary>Refuses a screen outside the bounds.</summary>
    public static void Validate(DayPlanScreenDto screen)
    {
        ArgumentNullException.ThrowIfNull(screen);
        if (screen.Picked is null || screen.Shown is null || screen.FirstDishes is null || screen.FirstDishes.Count > MaximumOtherMeals ||
            screen.Refused is { } refused && (refused.Count > MaximumOtherMeals ||
                refused.Values.Any(ids => ids is null || ids.Count > MaximumRefusedDishes || ids.Any(id => !IsId(id)))))
            throw new ArgumentOutOfRangeException(nameof(screen), "The plan on screen is out of bounds.");
        Validate(screen.Picked);
        Validate(screen.Shown);
    }

    private static void Validate(IReadOnlyList<PlannedSlotDto> others)
    {
        if (others.Count > MaximumOtherMeals || others.Any(meal => meal is null || !IsId(meal.RecipeId) ||
                meal.Ingredients is null || meal.Ingredients.Count > MaximumIngredients ||
                meal.Ingredients.Any(portion => portion is null || !IsGrams(portion.Grams)) ||
                meal.Sides is { } sides && (sides.Count > MaximumSides ||
                    sides.Any(side => side is null || !IsId(side.SideId) || !IsGrams(side.Grams)))))
            throw new ArgumentOutOfRangeException(nameof(others), "The meals on screen are out of bounds.");
    }

    /// <summary>The refused dishes the catalog knows, in the order they were refused.</summary>
    public static IReadOnlyList<string> Refused(DayMealPlanItemDto item, MealPlanCatalog catalog) =>
        (item.RefusedRecipeIds ?? []).Append(item.Suggestion?.RecipeId ?? string.Empty)
        .Where(catalog.RecipesById.ContainsKey).Distinct(StringComparer.Ordinal).ToList();

    /// <summary>The other slots as they are on screen. A slot with an unknown dish is left out.</summary>
    public static Dictionary<MealType, PlanLockedMeal> OnScreen(
        DayMealPlanItemDto item, MealType slot, MealPlanCatalog catalog, Func<PlanFood, int?> foodItemIdOf)
    {
        var locked = Meals(item.OtherMeals, catalog, foodItemIdOf);
        locked.Remove(slot);
        return locked;
    }

    /// <summary>Meals of a screen with their grams. A slot with an unknown dish is left out.</summary>
    public static Dictionary<MealType, PlanLockedMeal> Meals(
        IReadOnlyList<PlannedSlotDto>? meals, MealPlanCatalog catalog, Func<PlanFood, int?> foodItemIdOf)
    {
        var locked = new Dictionary<MealType, PlanLockedMeal>();
        foreach (var meal in meals ?? [])
        {
            if (!Enum.TryParse<MealType>(meal.MealType, true, out var other) || !Enum.IsDefined(other) ||
                !catalog.RecipesById.TryGetValue(meal.RecipeId, out var recipe) ||
                !string.Equals(recipe.MealType, other.ToString(), StringComparison.OrdinalIgnoreCase))
                continue;
            var grams = new Dictionary<string, float>(StringComparer.Ordinal);
            foreach (var ingredient in recipe.Ingredients)
            {
                var id = foodItemIdOf(catalog.FoodsBySlug[ingredient.Food]);
                if (meal.Ingredients.FirstOrDefault(portion => portion.FoodItemId == id) is { } portion)
                    grams[ingredient.Food] = portion.Grams;
            }
            var sides = (meal.Sides ?? [])
                .Select(side => (Known: catalog.Sides.FirstOrDefault(known => known.Id == side.SideId), side.Grams))
                .Where(side => side.Known is not null)
                .Select(side => new PlanLockedSide(side.Known!, side.Grams))
                .ToList();
            locked[other] = new PlanLockedMeal(recipe.Id, grams.Count > 0 ? grams : null, sides);
        }
        return locked;
    }

    private static bool IsId(string? id) => !string.IsNullOrWhiteSpace(id) && id.Length <= MaximumIdLength;

    private static bool IsGrams(float grams) => float.IsFinite(grams) && grams is > 0f and <= MaximumGrams;
}
