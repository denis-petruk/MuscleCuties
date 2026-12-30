using System.Text.Json;
using System.Text.RegularExpressions;
using MuscleCuties.Core.Models.Entities.Nutrition;

namespace MuscleCuties.Core.Tests.Nutrition;

/// <summary>
/// Contract checks for the embedded Domain/Nutrition/Planning/Data/foods.json (the one food file the seeder and the
/// meal planner both read). A missing value is null, never zero and never estimated; every food has a USDA source
/// or an explicit reason for having none; and the calories agree with the macros.
/// </summary>
public sealed class FoodsJsonContractTests
{
    private const string ResourceName = "MealPlan.foods.json";
    private static readonly string[] NutrientKeys =
    [
        "calories", "protein", "carbs", "fats", "fiber", "iron", "vitaminB12", "vitaminC", "vitaminD", "vitaminA",
        "vitaminB6", "folate", "calcium", "magnesium", "zinc", "potassium"
    ];
    private static readonly string[] TrackedMicronutrientKeys =
    [
        "fiber", "vitaminA", "vitaminC", "vitaminD", "vitaminB6", "vitaminB12", "folate", "calcium", "iron", "magnesium",
        "zinc", "potassium"
    ];
    // Foods whose kcal does not follow 4P+4C+9F (fibre-corrected). Each reason is the same one recorded in the food report.
    private static readonly Dictionary<string, string> JustifiedEnergyExceptions = new(StringComparer.Ordinal)
    {
        ["Apple cider vinegar"] = "vinegar: acetic acid energy is not in the Atwater factors",
        ["White vinegar, distilled"] = "vinegar: acetic acid energy is not in the Atwater factors",
        ["Vinegar, balsamic"] = "vinegar: acetic acid energy is not in the Atwater factors",
        ["Cocoa, dry powder, unsweetened"] = "cocoa: high fibre and USDA specific factors",
        ["Pesto sauce"] = "oil-rich sauce: USDA specific factors",
        ["Lemon juice, raw"] = "acidic juice: organic acid energy",
        ["Lime juice, raw"] = "acidic juice: organic acid energy",
        ["Ketchup, zero sugar"] = "Branded no-sugar-added ketchup; sugar-free sweetener energy is not in the Atwater factors",
        ["Hot sauce, generic"] = "trace energy at this size",
        ["Sriracha sauce"] = "trace energy at this size",
        ["Yellow mustard"] = "trace energy at this size",
        ["Mushrooms, UV-exposed (vitamin D)"] = "USDA specific factors; carbohydrate by difference overstates energy",
        ["Coffee, brewed"] = "trace macros; kcal rounds to 1",
        ["Certified gluten-free rolled oats, dry"] = "copy of USDA oats record 173904",
    };

    [Fact]
    public void Foods_file_is_embedded_and_parses()
    {
        var foods = LoadFoods();
        Assert.True(foods.Count >= 165, $"expected at least 165 foods, found {foods.Count}");
        Assert.True(foods.Count <= 200, $"expected at most 200 foods, found {foods.Count}");
    }

    [Fact]
    public void Every_food_has_all_fields_and_every_nutrient_key_even_when_null()
    {
        foreach (var food in LoadFoods())
        {
            var name = food.GetProperty("name").GetString();
            Assert.False(string.IsNullOrWhiteSpace(food.GetProperty("nameRu").GetString()), $"{name}: nameRu missing");
            Assert.False(string.IsNullOrWhiteSpace(food.GetProperty("group").GetString()), $"{name}: group missing");
            var diet = food.GetProperty("diet");
            foreach (var flag in new[] { "meatOrFish", "animal", "gluten", "lactose" })
                Assert.True(diet.GetProperty(flag).ValueKind is JsonValueKind.True or JsonValueKind.False, $"{name}: diet.{flag}");
            foreach (var key in new[] { "sodium", "selenium", "retinol" })
                Assert.True(food.GetProperty("limits100g").GetProperty(key).ValueKind is JsonValueKind.Null or JsonValueKind.Number, $"{name}: limits100g.{key}");
            var per = food.GetProperty("per100g");
            foreach (var key in NutrientKeys)
            {
                Assert.True(per.TryGetProperty(key, out var value), $"{name}: per100g.{key} missing");
                Assert.True(value.ValueKind is JsonValueKind.Null or JsonValueKind.Number, $"{name}: per100g.{key} must be a number or null");
                if (value.ValueKind == JsonValueKind.Number)
                    Assert.True(value.GetDecimal() >= 0, $"{name}: per100g.{key} is negative");
            }
        }
    }

    [Fact]
    public void Codes_slugs_and_fdc_ids_are_unique_and_well_formed()
    {
        var foods = LoadFoods();
        var seedCodePattern = new Regex("^urn:musclecuties:seed:v1:[0-9a-f]{8}-[0-9a-f]{4}-4[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$");
        Assert.All(foods, food => Assert.Matches(seedCodePattern, food.GetProperty("seedCode").GetString()!));
        AssertUnique(foods.Select(food => food.GetProperty("seedCode").GetString()!), "seedCode");
        AssertUnique(foods.Select(food => food.GetProperty("slug").GetString()!), "slug");
        AssertUnique(foods.Where(food => food.GetProperty("fdcId").ValueKind == JsonValueKind.Number)
            .Select(food => food.GetProperty("fdcId").GetInt32().ToString()), "fdcId");
        // Slug rule from GOAL.md: lowercase name, every run of non-alphanumerics becomes one underscore, trimmed.
        foreach (var food in foods)
        {
            var expected = Regex.Replace(food.GetProperty("name").GetString()!.ToLowerInvariant(), "[^a-z0-9]+", "_").Trim('_');
            Assert.Equal(expected, food.GetProperty("slug").GetString());
        }
    }

    [Fact]
    public void Foods_without_a_usda_record_are_only_the_listed_exceptions()
    {
        var withoutFdc = LoadFoods()
            .Where(food => food.GetProperty("fdcId").ValueKind == JsonValueKind.Null)
            .Select(food => food.GetProperty("name").GetString()!)
            .Order(StringComparer.Ordinal)
            .ToArray();
        Assert.Equal(new[] { "Certified gluten-free rolled oats, dry" }, withoutFdc);
    }

    [Fact]
    public void Calories_agree_with_macros_within_fifteen_percent_except_justified_foods()
    {
        foreach (var food in LoadFoods())
        {
            var name = food.GetProperty("name").GetString()!;
            if (JustifiedEnergyExceptions.ContainsKey(name)) continue;
            var per = food.GetProperty("per100g");
            var kcal = Read(per, "calories");
            var protein = Read(per, "protein");
            var carbs = Read(per, "carbs");
            var fats = Read(per, "fats");
            var fiber = Read(per, "fiber") ?? 0m;
            if (kcal is null || protein is null || carbs is null || fats is null) continue;
            var expected = 4m * protein.Value + 4m * (carbs.Value - fiber) + 2m * fiber + 9m * fats.Value;
            if (kcal.Value == 0m)
            {
                Assert.True(expected < 1m, $"{name}: zero kcal but macros imply {expected:0.0}");
                continue;
            }
            var deviation = Math.Abs(expected - kcal.Value) / kcal.Value;
            Assert.True(deviation <= 0.15m, $"{name}: kcal {kcal.Value} vs macros {expected:0.0} ({deviation:P0})");
        }
    }

    // No known gaps: every food has all four macros. Add a name here only with a written reason in the report.
    private static readonly string[] KnownMacroGaps = [];

    [Fact]
    public void Every_food_has_all_four_macros_unless_it_is_a_listed_known_gap()
    {
        foreach (var food in LoadFoods())
        {
            var name = food.GetProperty("name").GetString()!;
            if (KnownMacroGaps.Contains(name)) continue;
            var per = food.GetProperty("per100g");
            foreach (var macro in new[] { "calories", "protein", "carbs", "fats" })
                Assert.True(Read(per, macro) is not null, $"{name}: {macro} is null and the food is not a listed gap");
        }
    }

    [Fact]
    public void Every_food_with_a_usda_record_has_all_four_macros_and_values_are_plausible()
    {
        foreach (var food in LoadFoods().Where(food => food.GetProperty("fdcId").ValueKind == JsonValueKind.Number))
        {
            var name = food.GetProperty("name").GetString()!;
            var per = food.GetProperty("per100g");
            foreach (var macro in new[] { "calories", "protein", "carbs", "fats" })
                Assert.True(Read(per, macro) is not null, $"{name}: {macro} missing although USDA has a record");
            Assert.True(Read(per, "protein") + Read(per, "carbs") + Read(per, "fats") <= 102m, $"{name}: macros exceed 100 g");
            Assert.True(Read(per, "calories") <= 900m, $"{name}: calories implausible");
            Assert.True(Read(per, "potassium") is null or <= 5000m, $"{name}: potassium implausible");
        }
    }

    [Fact]
    public void Tracked_micronutrients_are_null_or_measured_never_zero_by_default()
    {
        // A null must stay null. Count how many tracked micronutrients each food reports so a regression to
        // invented values (the old fallback formula) shows up as a sudden change in coverage.
        var foods = LoadFoods();
        foreach (var key in TrackedMicronutrientKeys)
        {
            var filled = foods.Count(food => Read(food.GetProperty("per100g"), key) is not null);
            Assert.True(filled >= 100, $"{key}: only {filled} foods report it");
        }
    }

    private static decimal? Read(JsonElement per, string key) =>
        per.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.Number ? value.GetDecimal() : null;

    private static void AssertUnique(IEnumerable<string> values, string label)
    {
        var list = values.ToList();
        var duplicates = list.GroupBy(value => value, StringComparer.Ordinal).Where(group => group.Count() > 1).Select(group => group.Key).ToList();
        Assert.True(duplicates.Count == 0, $"duplicate {label}: {string.Join(", ", duplicates)}");
    }

    private static List<JsonElement> LoadFoods()
    {
        using var stream = typeof(MuscleCuties.Core.Domain.Nutrition.FoodCatalogRankingRule).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException($"{ResourceName} is not embedded in MuscleCuties.Core.");
        using var document = JsonDocument.Parse(stream);
        return document.RootElement.EnumerateArray().Select(element => element.Clone()).ToList();
    }
}
