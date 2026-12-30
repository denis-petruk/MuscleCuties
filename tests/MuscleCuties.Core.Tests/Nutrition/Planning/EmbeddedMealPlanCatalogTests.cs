using MuscleCuties.Core.Domain.Nutrition.Planning;
using MuscleCuties.Core.Models.Nutrition.Planning;

namespace MuscleCuties.Core.Tests.Nutrition.Planning;

/// <summary>The shipped foods and recipes must load whole: no recipe set aside, every food with its tracked nutrients.</summary>
public sealed class EmbeddedMealPlanCatalogTests
{
    [Fact]
    public void ShippedCatalogLoadsWithoutRejectedRecipes()
    {
        var catalog = MealPlanCatalog.Embedded;

        Assert.Empty(catalog.Rejected);
        Assert.True(catalog.Foods.Count >= 150, $"Only {catalog.Foods.Count} foods.");
    }

    [Fact]
    public void EveryFoodHasItsMacrosAndEveryDishHasEachMealType()
    {
        var catalog = MealPlanCatalog.Embedded;

        Assert.All(catalog.Foods, food =>
        {
            Assert.NotNull(food.Per100g[(int)PlanNutrient.Calories]);
            Assert.NotNull(food.Per100g[(int)PlanNutrient.Protein]);
            Assert.NotNull(food.Per100g[(int)PlanNutrient.Carbs]);
            Assert.NotNull(food.Per100g[(int)PlanNutrient.Fats]);
        });
        foreach (var meal in new[] { "Breakfast", "Lunch", "Dinner", "Snack" })
            Assert.True(catalog.Recipes.Any(r => r.MealType == meal), $"No {meal} dish.");
    }

    [Fact]
    public void EveryDishAndSideWithUvMushroomsSaysSoAndTellsWhatToBuy()
    {
        var catalog = MealPlanCatalog.Embedded;
        foreach (var food in catalog.Foods.Where(food => FoodFamilies.IsUvMushroom(food.Slug)))
        {
            Assert.Contains("UV-exposed (vitamin D)", food.Name);
            Assert.Contains("обработанные УФ (витамин D)", food.NameRu);
        }
        var dishes = catalog.Recipes.Where(recipe => recipe.Ingredients.Any(i => FoodFamilies.IsUvMushroom(i.Food))).ToList();
        Assert.NotEmpty(dishes);
        Assert.All(dishes, recipe =>
        {
            Assert.Contains(recipe.Steps, step => step.StartsWith("Buy mushrooms", StringComparison.Ordinal));
            Assert.Contains(recipe.StepsRu, step => step.StartsWith("Покупайте шампиньоны", StringComparison.Ordinal));
        });
        Assert.All(catalog.Sides.Where(side => FoodFamilies.IsUvMushroom(side.Food)), side =>
        {
            Assert.Contains("UV-exposed (vitamin D)", side.Name);
            Assert.Contains("обработанные УФ (витамин D)", side.NameRu);
        });
    }

    [Fact]
    public void SnacksHaveATasteAndRawEggsComeWhole()
    {
        var recipes = MealPlanCatalog.Embedded.Recipes;
        Assert.All(recipes.Where(recipe => recipe.MealType == "Snack"), recipe => Assert.Contains(recipe.Taste, new[] { "Sweet", "Savoury" }));
        Assert.All(recipes.SelectMany(recipe => recipe.Ingredients).Where(i => i.Food == "eggs_whole_raw"), egg =>
        {
            Assert.Equal(50f, egg.Step);
            Assert.Equal(0f, egg.Typical % 50f);
        });
    }
}
