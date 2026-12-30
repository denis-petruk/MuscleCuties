using System.Text.RegularExpressions;
using MuscleCuties.Core.Domain.Nutrition.Planning;
using MuscleCuties.Core.Models.Nutrition.Planning;

namespace MuscleCuties.Core.Tests.Nutrition;

/// <summary>
/// A product that usually contains milk, egg, gluten, meat or fish says so in its flags, unless the name she reads asks for
/// the kind without it. The planner trusts these flags for allergies and diets.
/// </summary>
public sealed class FoodDietFlagsTests
{
    private const string MeatOrFish = "MeatOrFish", Animal = "Animal", Gluten = "Gluten", Lactose = "Lactose";

    /// <summary>Name pattern, the flags it needs, and the words in the shown name that make an exception.</summary>
    public static TheoryData<string, string[], string?> Rules => new()
    {
        { "chocolate", [Animal, Lactose], "dairy-free" },
        { @"\b(milk|kefir|yogurt|skyr|whey|sour cream|cottage|cheese|mozzarella|parmesan|feta|paneer|ricotta|cheddar)\b", [Animal], "soy milk|almond milk|coconut milk" },
        { @"\b(milk|kefir|yogurt|skyr|whey|sour cream|cottage|cheese|mozzarella|parmesan|feta|paneer|ricotta|cheddar)\b", [Lactose], "soy milk|almond milk|coconut milk|lactose.free" },
        { "^butter", [Animal, Lactose], null },
        { "parmesan|pecorino|grana", [MeatOrFish], "vegetarian" },
        { "pesto", [MeatOrFish, Animal, Lactose], "vegan" },
        { @"\beggs?\b|honey|gelatin|mayonnaise", [Animal], "no egg" },
        { @"\b(oats?|granola|muesli)\b", [Gluten], "gluten-free" },
        { @"\b(wheat|barley|rye|bulgur|couscous|pasta|noodles|flour|bran|seitan|panko|farro|spelt|semolina|miso|pita|sourdough)\b", [Gluten], "gluten-free" },
        { @"\b(bread|rolls?|buns?|crumbs)\b", [Gluten], "gluten-free" },
        { @"\b(bread|rolls?|buns?|crumbs)\b", [Animal, Lactose], @"no egg or milk|pita|french" },
        { "tortilla.*flour|flour.*tortilla", [MeatOrFish, Animal, Gluten], null },
        { "soy sauce|teriyaki|hoisin", [Gluten], "gluten-free" },
        { "tempeh", [Gluten], "gluten-free" },
        { "sausage|pepperoni|ham, sliced|turkey ham|salami|bacon|meatball", [MeatOrFish, Animal, Gluten, Lactose], null },
        { "worcestershire|fish sauce|oyster sauce|anchov|sriracha", [MeatOrFish, Animal], "without fish sauce" },
        { "stock|broth|bouillon", [MeatOrFish, Animal, Gluten], "vegetable" },
        { @"\b(chicken|turkey|beef|pork|lamb|salmon|tuna|trout|sardines?|cod|tilapia|shrimp|mussels|clams|liver)\b", [MeatOrFish, Animal], null },
        { "juice.*vitamin d|cereal.*fortified", [Animal], "vegan" }
    };

    [Theory]
    [MemberData(nameof(Rules))]
    public void AFoodCarriesTheFlagsItsNameAsksFor(string pattern, string[] flags, string? safeWords)
    {
        var wrong = MealPlanCatalog.EmbeddedFoods
            .Where(food => Regex.IsMatch(food.Name, pattern, RegexOptions.IgnoreCase))
            .Where(food => safeWords is null ||
                !Regex.IsMatch($"{food.Name} | {KitchenFoodNames.Find(food.Slug)?.Name}", safeWords, RegexOptions.IgnoreCase))
            .SelectMany(food => flags.Where(flag => !Has(food.Diet, flag)).Select(flag => $"{food.Name}: {flag}"));

        Assert.Empty(wrong);
    }

    [Fact]
    public void AnythingFromMeatOrWithLactoseIsAlsoAnAnimalProduct() =>
        Assert.Empty(MealPlanCatalog.EmbeddedFoods.Where(food => (food.Diet.MeatOrFish || food.Diet.Lactose) && !food.Diet.Animal)
            .Select(food => food.Name));

    private static bool Has(PlanFoodDiet diet, string flag) => flag switch
    {
        MeatOrFish => diet.MeatOrFish,
        Animal => diet.Animal,
        Gluten => diet.Gluten,
        _ => diet.Lactose
    };
}
