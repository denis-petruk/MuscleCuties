using MuscleCuties.Core.Domain.Nutrition.Planning;

namespace MuscleCuties.Core.Tests.Nutrition.Planning;

/// <summary>
/// Strict sides loader. The shipped sides.json comes from the recipe worker; until then these tests use a
/// test-only copy of the 14 feasibility sides in the agreed schema (planner-v2.md point 2).
/// </summary>
public sealed class SideCatalogTests
{
    private const string TestSides = """
[
 {
  "id": "fortified_soy_milk_unsweetened",
  "food": "fortified_soy_milk_unsweetened",
  "name": "Fortified soy milk, unsweetened",
  "nameRu": "Соевое молоко обогащённое, без сахара",
  "slots": [
   "Breakfast",
   "Snack"
  ],
  "min": 170,
  "max": 350,
  "step": 10,
  "unitHint": "up to 350 g",
  "unitHintRu": "до 350 г",
  "group": "Drink"
 },
 {
  "id": "milk_lactose_free_reduced_fat_2",
  "food": "milk_lactose_free_reduced_fat_2",
  "name": "Milk, lactose free, reduced fat (2%)",
  "nameRu": "Молоко безлактозное 2%",
  "slots": [
   "Breakfast",
   "Snack"
  ],
  "min": 150,
  "max": 300,
  "step": 10,
  "unitHint": "up to 300 g",
  "unitHintRu": "до 300 г",
  "group": "Drink"
 },
 {
  "id": "milk_reduced_fat_1_milkfat_with_added_vitamin_a_and_vitamin_d",
  "food": "milk_reduced_fat_1_milkfat_with_added_vitamin_a_and_vitamin_d",
  "name": "Milk, reduced fat, 1% milkfat, with added vitamin A and vitamin D",
  "nameRu": "Молоко 1% с витаминами A и D",
  "slots": [
   "Breakfast",
   "Snack"
  ],
  "min": 150,
  "max": 300,
  "step": 10,
  "unitHint": "up to 300 g",
  "unitHintRu": "до 300 г",
  "group": "Drink"
 },
 {
  "id": "kefir_low_fat_plain",
  "food": "kefir_low_fat_plain",
  "name": "Kefir, low fat, plain",
  "nameRu": "Кефир обезжиренный",
  "slots": [
   "Breakfast",
   "Snack"
  ],
  "min": 150,
  "max": 300,
  "step": 10,
  "unitHint": "up to 300 g",
  "unitHintRu": "до 300 г",
  "group": "Drink"
 },
 {
  "id": "almond_milk_unsweetened_shelf_stable",
  "food": "almond_milk_unsweetened_shelf_stable",
  "name": "Almond milk, unsweetened, shelf stable",
  "nameRu": "Миндальное молоко без сахара",
  "slots": [
   "Breakfast",
   "Snack"
  ],
  "min": 150,
  "max": 300,
  "step": 10,
  "unitHint": "up to 300 g",
  "unitHintRu": "до 300 г",
  "group": "Drink"
 },
 {
  "id": "yogurt_plain_nonfat_closest_usda_match_for_skyr",
  "food": "yogurt_plain_nonfat_closest_usda_match_for_skyr",
  "name": "Yogurt, plain, nonfat (closest USDA match for skyr)",
  "nameRu": "Йогурт натуральный обезжиренный (аналог скыра)",
  "slots": [
   "Breakfast",
   "Snack"
  ],
  "min": 100,
  "max": 200,
  "step": 10,
  "unitHint": "up to 200 g",
  "unitHintRu": "до 200 г",
  "group": "Dairy"
 },
 {
  "id": "whole_wheat_bread",
  "food": "whole_wheat_bread",
  "name": "Whole wheat bread",
  "nameRu": "Хлеб цельнозерновой",
  "slots": [
   "Breakfast",
   "Lunch"
  ],
  "min": 40,
  "max": 80,
  "step": 10,
  "unitHint": "up to 80 g",
  "unitHintRu": "до 80 г",
  "group": "Bread"
 },
 {
  "id": "bread_gluten_free_white",
  "food": "bread_gluten_free_white",
  "name": "Bread, gluten-free, white",
  "nameRu": "Хлеб белый без глютена",
  "slots": [
   "Breakfast",
   "Lunch"
  ],
  "min": 40,
  "max": 80,
  "step": 10,
  "unitHint": "up to 80 g",
  "unitHintRu": "до 80 г",
  "group": "Bread"
 },
 {
  "id": "egg_whole_cooked_hard_boiled",
  "food": "egg_whole_cooked_hard_boiled",
  "name": "Egg, whole, cooked, hard-boiled",
  "nameRu": "Яйцо варёное вкрутую",
  "slots": [
   "Breakfast",
   "Snack"
  ],
  "min": 50,
  "max": 100,
  "step": 50,
  "unitHint": "up to 100 g",
  "unitHintRu": "до 100 г",
  "group": "Protein"
 },
 {
  "id": "nuts_almonds",
  "food": "nuts_almonds",
  "name": "Nuts, almonds",
  "nameRu": "Миндаль",
  "slots": [
   "Snack"
  ],
  "min": 10,
  "max": 30,
  "step": 10,
  "unitHint": "up to 30 g",
  "unitHintRu": "до 30 г",
  "group": "Nuts"
 },
 {
  "id": "mushrooms_uv_exposed_vitamin_d",
  "food": "mushrooms_uv_exposed_vitamin_d",
  "name": "Mushrooms, UV-exposed (vitamin D)",
  "nameRu": "Шампиньоны, обработанные УФ (витамин D)",
  "slots": [
   "Lunch",
   "Dinner"
  ],
  "min": 40,
  "max": 80,
  "step": 10,
  "unitHint": "up to 80 g",
  "unitHintRu": "до 80 г",
  "group": "Vegetable"
 },
 {
  "id": "cheese_feta",
  "food": "cheese_feta",
  "name": "Cheese, feta",
  "nameRu": "Сыр фета",
  "slots": [
   "Lunch",
   "Dinner"
  ],
  "min": 20,
  "max": 40,
  "step": 10,
  "unitHint": "up to 40 g",
  "unitHintRu": "до 40 г",
  "group": "Dairy"
 },
 {
  "id": "sardines_atlantic_canned_in_oil_drained",
  "food": "sardines_atlantic_canned_in_oil_drained",
  "name": "Sardines, Atlantic, canned in oil, drained",
  "nameRu": "Сардины в масле, без жидкости",
  "slots": [
   "Lunch",
   "Dinner"
  ],
  "min": 30,
  "max": 60,
  "step": 10,
  "unitHint": "up to 60 g",
  "unitHintRu": "до 60 г",
  "group": "Protein"
 },
 {
  "id": "trout_rainbow_cooked_dry_heat",
  "food": "trout_rainbow_cooked_dry_heat",
  "name": "Trout, rainbow, cooked, dry heat",
  "nameRu": "Форель радужная, варёная/запечённая",
  "slots": [
   "Lunch",
   "Dinner"
  ],
  "min": 40,
  "max": 80,
  "step": 10,
  "unitHint": "up to 80 g",
  "unitHintRu": "до 80 г",
  "group": "Protein"
 }
]
""";

    [Fact]
    public void TestSidesLoadWholeAgainstTheShippedFoods()
    {
        var sides = SideCatalog.Parse(TestSides, MealPlanCatalog.Embedded);

        Assert.Equal(14, sides.Count);
        Assert.All(sides, side => Assert.Contains(side.Group, SideCatalog.Groups));
        Assert.All(sides, side => Assert.True(side.Step > 0f && side.Min >= 0f && side.Max >= side.Min));
    }

    [Fact]
    public void UnknownFoodFailsTheWholeLoad()
    {
        var json = Entry(food: "no_such_food");
        var error = Assert.Throws<InvalidDataException>(() => SideCatalog.Parse(json, MealPlanCatalog.Embedded));
        Assert.Contains("unknown food 'no_such_food'", error.Message);
    }

    [Fact]
    public void UnknownGroupFails()
    {
        var error = Assert.Throws<InvalidDataException>(() => SideCatalog.Parse(Entry(group: "Dessert"), MealPlanCatalog.Embedded));
        Assert.Contains("unknown group 'Dessert'", error.Message);
    }

    [Fact]
    public void UnknownPairingFails()
    {
        var json = Entry().Replace("\"group\":", "\"pairs\":\"Sour\",\"group\":", StringComparison.Ordinal);
        var error = Assert.Throws<InvalidDataException>(() => SideCatalog.Parse(json, MealPlanCatalog.Embedded));
        Assert.Contains("unknown pairs 'Sour'", error.Message);
    }

    [Fact]
    public void UnknownSlotFails()
    {
        var error = Assert.Throws<InvalidDataException>(() => SideCatalog.Parse(Entry(slots: "\"Brunch\""), MealPlanCatalog.Embedded));
        Assert.Contains("unknown slot 'Brunch'", error.Message);
    }

    [Fact]
    public void MaxBelowMinFails()
    {
        var error = Assert.Throws<InvalidDataException>(() => SideCatalog.Parse(Entry(min: 200, max: 100), MealPlanCatalog.Embedded));
        Assert.Contains("max below min", error.Message);
    }

    [Fact]
    public void NonPositiveStepFails()
    {
        var error = Assert.Throws<InvalidDataException>(() => SideCatalog.Parse(Entry(step: 0), MealPlanCatalog.Embedded));
        Assert.Contains("step > 0", error.Message);
    }

    [Fact]
    public void DuplicateIdFails()
    {
        var one = Entry();
        var json = "[" + one.Trim('[', ']') + "," + one.Trim('[', ']') + "]";
        var error = Assert.Throws<InvalidDataException>(() => SideCatalog.Parse(json, MealPlanCatalog.Embedded));
        Assert.Contains("duplicate id", error.Message);
    }

    [Fact]
    public void MissingFieldFails()
    {
        const string json = """[{"id":"x","food":"nuts_almonds","name":"Almonds","slots":["Snack"],"min":10,"max":30,"step":10,"unitHint":"g","unitHintRu":"г","group":"Nuts"}]""";
        var error = Assert.Throws<InvalidDataException>(() => SideCatalog.Parse(json, MealPlanCatalog.Embedded));
        Assert.Contains("'nameRu' must be non-empty text", error.Message);
    }

    [Fact]
    public void AllProblemsAreReportedAtOnce()
    {
        const string json = """[{"id":"a","food":"zzz","name":"A","nameRu":"А","slots":["Snack"],"min":1,"max":2,"step":1,"unitHint":"g","unitHintRu":"г","group":"Nope"}]""";
        var error = Assert.Throws<InvalidDataException>(() => SideCatalog.Parse(json, MealPlanCatalog.Embedded));
        Assert.Contains("unknown group", error.Message);
        Assert.Contains("unknown food", error.Message);
    }

    [Fact]
    public void NonArrayRootFails()
    {
        Assert.Throws<InvalidDataException>(() => SideCatalog.Parse("{}", MealPlanCatalog.Embedded));
    }

    /// <summary>One valid side as JSON, with any field overridden to test a single rule.</summary>
    private static string Entry(string food = "nuts_almonds", string group = "Nuts", string slots = "\"Snack\"",
        int min = 10, int max = 30, int step = 10)
    {
        return "[{\"id\":\"test-side\",\"food\":\"" + food + "\",\"name\":\"Almonds\",\"nameRu\":\"Миндаль\"," +
            "\"slots\":[" + slots + "],\"min\":" + min + ",\"max\":" + max + ",\"step\":" + step + "," +
            "\"unitHint\":\"30 g\",\"unitHintRu\":\"30 г\",\"group\":\"" + group + "\"}]";
    }
}
