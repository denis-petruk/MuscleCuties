using System.Globalization;
using MuscleCuties.Core.Domain.Nutrition;
using MuscleCuties.Core.Domain.Nutrition.Planning;
using MuscleCuties.Core.Models.Enums.Nutrition;
using MuscleCuties.Core.Models.Nutrition.Planning;
using MuscleCuties.UseCases.Features.Nutrition.Overview.Contracts;

namespace MuscleCuties.UseCases.Features.Nutrition.Overview;

/// <summary>Maps planner output onto the overview contracts. Names come from the catalog, so no copy is hard-coded here.</summary>
public static class MealPlanContractMapper
{
    /// <summary>Group, display name and unit of each tracked micronutrient, in <see cref="PlanNutrientGoals.Tracked"/> order.</summary>
    public static readonly (string Group, string Name, string Unit)[] Labels =
    [
        ("Fiber", "Fiber", "g"),
        ("Vitamins", "Vitamin A", "mcg"),
        ("Vitamins", "Vitamin C", "mg"),
        ("Vitamins", "Vitamin D", "mcg"),
        ("Vitamins", "Vitamin B6", "mg"),
        ("Vitamins", "Vitamin B12", "mcg"),
        ("Vitamins", "Folate", "mcg"),
        ("Minerals", "Calcium", "mg"),
        ("Minerals", "Iron", "mg"),
        ("Minerals", "Magnesium", "mg"),
        ("Minerals", "Zinc", "mg"),
        ("Minerals", "Potassium", "mg")
    ];

    /// <summary>The day's plan as one item per slot, each carrying the day's coverage so every screen shows the same truth.</summary>
    public static IReadOnlyList<DayMealPlanItemDto> ToDayItems(
        DayPlanResult plan,
        MealPlanCatalog catalog,
        float[] goals,
        float calories,
        float protein,
        float carbs,
        float fats,
        BreakfastPreference style,
        Func<PlanFood, int> foodItemIdOf)
    {
        var shares = MealDistributionRule.GetShares(style);
        var dayMicronutrients = DayMicronutrients(plan.Totals, goals);
        var unknown = plan.Coverage.Where(c => c.Unknown).Select(c => LabelOf(c.Nutrient)).ToList();
        var items = new List<DayMealPlanItemDto>(4);
        foreach (var slot in new[] { MealType.Breakfast, MealType.Lunch, MealType.Dinner, MealType.Snack })
        {
            var share = slot switch
            {
                MealType.Breakfast => shares.Breakfast,
                MealType.Lunch => shares.Lunch,
                MealType.Dinner => shares.Dinner,
                _ => shares.Snack
            };
            var meal = plan.Meals.FirstOrDefault(m => m.MealType == slot);
            items.Add(new DayMealPlanItemDto(
                slot.ToString(),
                calories * share,
                protein * share,
                carbs * share,
                fats * share,
                calories,
                false,
                meal is null ? null : ToSuggestion(meal, catalog, goals, foodItemIdOf),
                meal is null ? "No dish fits this day's diet and targets." : string.Empty,
                dayMicronutrients,
                plan.MinimumCoverageRatio,
                plan.MeetsCoverageFloor,
                unknown));
        }
        return items;
    }

    /// <summary>One dish as a suggestion, with its real catalog ids and its own micronutrient totals.</summary>
    public static MealSuggestionDto ToSuggestion(PlannedMeal meal, MealPlanCatalog catalog, float[] goals, Func<PlanFood, int> foodItemIdOf)
    {
        var components = meal.Ingredients.Select(ingredient =>
        {
            var food = catalog.FoodsBySlug[ingredient.Food];
            var isFat = string.Equals(ingredient.Role, "Fat", StringComparison.OrdinalIgnoreCase);
            return new MealSuggestionComponentDto(
                foodItemIdOf(food),
                food.Name,
                isFat ? "Sauce" : "Ingredient",
                isFat ? "SauceOnSide" : "Base",
                ingredient.Grams,
                false,
                Per100(food, PlanNutrient.Calories),
                Per100(food, PlanNutrient.Protein),
                Per100(food, PlanNutrient.Carbs),
                Per100(food, PlanNutrient.Fats),
                food.NameRu);
        }).ToList();
        var recipe = meal.Recipe;
        return new MealSuggestionDto(
            recipe.Name,
            recipe.Description,
            recipe.Spices,
            components,
            [new MealSuggestionComponentGroupDto("Ingredients", "Food24", components)],
            meal.Nutrients[(int)PlanNutrient.Calories],
            meal.Nutrients[(int)PlanNutrient.Protein],
            meal.Nutrients[(int)PlanNutrient.Carbs],
            meal.Nutrients[(int)PlanNutrient.Fats],
            1.0f,
            "Balanced",
            "Food24",
            Numbered(recipe.Steps),
            recipe.Id,
            recipe.Minutes,
            recipe.NameRu,
            recipe.DescriptionRu,
            recipe.SpicesRu,
            Numbered(recipe.StepsRu),
            DayMicronutrients(meal.Nutrients, goals),
            meal.Sides.Select(side => ToSide(side, catalog, goals, foodItemIdOf)).ToList());
    }

    /// <summary>A side with its real catalog id and its own nutrients, which the meal totals already include.</summary>
    private static MealSideDto ToSide(PlannedSide side, MealPlanCatalog catalog, float[] goals, Func<PlanFood, int> foodItemIdOf) =>
        new(side.Side.Id, foodItemIdOf(catalog.FoodsBySlug[side.Side.Food]), side.Side.Name, side.Side.NameRu, side.Side.Group,
            side.Portion.Grams, side.Side.UnitHint, side.Side.UnitHintRu,
            side.Portion.Nutrients[(int)PlanNutrient.Calories], side.Portion.Nutrients[(int)PlanNutrient.Protein],
            side.Portion.Nutrients[(int)PlanNutrient.Carbs], side.Portion.Nutrients[(int)PlanNutrient.Fats],
            DayMicronutrients(side.Portion.Nutrients, goals));

    /// <summary>The planner's ranked dishes for a slot, as suggestions.</summary>
    public static IReadOnlyList<MealSuggestionDto> ToSuggestions(
        IReadOnlyList<PlannedMeal> dishes,
        MealPlanCatalog catalog,
        float[] goals,
        Func<PlanFood, int> foodItemIdOf) =>
        dishes.Select(dish => ToSuggestion(dish, catalog, goals, foodItemIdOf)).ToList();

    /// <summary>Names the dish of a slot in the day's first plan. Another target or diet gives another name.</summary>
    public static string DishKey(DayMealPlanItemDto item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return item.Suggestion is { } dish
            ? string.Create(CultureInfo.InvariantCulture, $"{dish.RecipeId}|{Math.Round(dish.Calories)}|{Math.Round(item.TargetCalories)}")
            : string.Empty;
    }

    /// <summary>What the diary holds for a slot.</summary>
    public static LoggedSlotDto ToLogged(PlanLoggedMeal meal, float[] goals)
    {
        ArgumentNullException.ThrowIfNull(meal);
        return new LoggedSlotDto(meal.Nutrients[(int)PlanNutrient.Calories], meal.Nutrients[(int)PlanNutrient.Protein],
            meal.Nutrients[(int)PlanNutrient.Carbs], meal.Nutrients[(int)PlanNutrient.Fats], DayMicronutrients(meal.Nutrients, goals));
    }

    private static IReadOnlyList<DailyMicronutrientDto> DayMicronutrients(float[] totals, float[] goals)
    {
        var result = new List<DailyMicronutrientDto>(PlanNutrientGoals.TrackedCount);
        for (var i = 0; i < PlanNutrientGoals.TrackedCount; i++)
        {
            var (group, name, unit) = Labels[i];
            result.Add(new DailyMicronutrientDto(group, name, unit, totals[(int)PlanNutrientGoals.Tracked[i]], goals[i]));
        }
        return result;
    }

    private static string LabelOf(PlanNutrient nutrient) =>
        Labels[Array.IndexOf(PlanNutrientGoals.Tracked, nutrient)].Name;

    private static float Per100(PlanFood food, PlanNutrient nutrient) => food.Per100g[(int)nutrient] ?? 0f;

    private static string Numbered(IReadOnlyList<string> steps) =>
        string.Join("\n", steps.Select((step, index) => $"{index + 1}. {step}"));
}
