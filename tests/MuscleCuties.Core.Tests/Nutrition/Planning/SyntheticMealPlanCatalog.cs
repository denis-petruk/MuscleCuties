using MuscleCuties.Core.Domain.Nutrition.Planning;
using MuscleCuties.Core.Models.Nutrition.Planning;

namespace MuscleCuties.Core.Tests.Nutrition.Planning;

/// <summary>A small in-code catalog that exercises the planner's rules without depending on the shipped data.</summary>
internal static class SyntheticMealPlanCatalog
{
    private const int NutrientSlots = 16;

    public static MealPlanCatalog Build()
    {
        var foods = new List<PlanFood>
        {
            Food("chicken", meat: true, animal: true, gluten: false, lactose: false, kcal: 165, p: 31, c: 0, f: 3.6f, iron: 1f, b12: 0.3f),
            Food("salmon", meat: true, animal: true, gluten: false, lactose: false, kcal: 208, p: 20, c: 0, f: 13, iron: 0.3f, b12: 3.2f, vitD: 11f),
            Food("eggs", meat: false, animal: true, gluten: false, lactose: false, kcal: 143, p: 13, c: 0.7f, f: 9.5f, iron: 1.2f, b12: 0.9f, vitD: 2f),
            Food("tofu", meat: false, animal: false, gluten: false, lactose: false, kcal: 144, p: 15.8f, c: 3f, f: 8.7f, iron: 2.7f, b12: null, calcium: 350f),
            Food("lentils", meat: false, animal: false, gluten: false, lactose: false, kcal: 116, p: 9, c: 20, f: 0.4f, iron: 3.3f, fiber: 7.9f),
            Food("brown_rice", meat: false, animal: false, gluten: false, lactose: false, kcal: 123, p: 2.7f, c: 25.6f, f: 1f, fiber: 1.6f),
            Food("potato", meat: false, animal: false, gluten: false, lactose: false, kcal: 87, p: 1.9f, c: 20f, f: 0.1f, vitC: 9.6f, potassium: 421f),
            Food("wholewheat_bread", meat: false, animal: false, gluten: true, lactose: false, kcal: 247, p: 13f, c: 41f, f: 3.4f, fiber: 6.8f),
            Food("spinach", meat: false, animal: false, gluten: false, lactose: false, kcal: 23, p: 2.9f, c: 3.6f, f: 0.4f, iron: 2.7f, vitA: 469f, folate: 194f, magnesium: 79f),
            Food("broccoli", meat: false, animal: false, gluten: false, lactose: false, kcal: 34, p: 2.8f, c: 6.6f, f: 0.4f, vitC: 89f, calcium: 47f),
            Food("bell_pepper", meat: false, animal: false, gluten: false, lactose: false, kcal: 31, p: 1f, c: 6f, f: 0.3f, vitC: 80f, vitA: 157f),
            Food("carrot", meat: false, animal: false, gluten: false, lactose: false, kcal: 41, p: 0.9f, c: 9.6f, f: 0.2f, vitA: 835f, fiber: 2.8f),
            Food("olive_oil", meat: false, animal: false, gluten: false, lactose: false, kcal: 884, p: 0, c: 0, f: 100f),
            Food("milk_lactose_free", meat: false, animal: true, gluten: false, lactose: false, kcal: 42, p: 3.4f, c: 5f, f: 1f, calcium: 120f, vitD: 1.2f, b12: 0.5f),
            Food("milk", meat: false, animal: true, gluten: false, lactose: true, kcal: 42, p: 3.4f, c: 5f, f: 1f, calcium: 125f, vitD: 1.2f, b12: 0.5f),
            Food("oats_gf", meat: false, animal: false, gluten: false, lactose: false, kcal: 389, p: 16.9f, c: 66f, f: 6.9f, fiber: 10.6f, iron: 4.7f, magnesium: 177f),
            Food("berries", meat: false, animal: false, gluten: false, lactose: false, kcal: 57, p: 0.7f, c: 14f, f: 0.3f, vitC: 58f, fiber: 2.4f),
            Food("banana", meat: false, animal: false, gluten: false, lactose: false, kcal: 89, p: 1.1f, c: 23f, f: 0.3f, potassium: 358f, vitC: 8.7f),
            Food("almonds", meat: false, animal: false, gluten: false, lactose: false, kcal: 579, p: 21f, c: 22f, f: 50f, calcium: 269f, magnesium: 270f),
            Food("unknown_micro_food", meat: false, animal: false, gluten: false, lactose: false, kcal: 100, p: 5, c: 15, f: 2, iron: null),
        };
        var recipes = new List<PlanRecipe>();
        var proteins = new[] { "chicken", "salmon", "eggs", "tofu", "lentils" };
        var carbs = new[] { "brown_rice", "potato", "wholewheat_bread", "oats_gf" };
        var vegetables = new[] { "spinach", "broccoli", "bell_pepper", "carrot" };
        foreach (var meal in new[] { "Lunch", "Dinner" })
            foreach (var protein in proteins)
                foreach (var carb in carbs)
                    for (var v = 0; v < 2; v++)
                        recipes.Add(Dish(meal, null, protein, carb, vegetables[(v + proteins.ToList().IndexOf(protein)) % vegetables.Length]));
        foreach (var style in new[] { "Savoury", "Sweet" })
            foreach (var carb in carbs)
                for (var v = 0; v < 2; v++)
                    recipes.Add(Breakfast(style, carb, v == 0 ? "eggs" : "milk_lactose_free"));
        foreach (var fruit in new[] { "berries", "banana", "almonds", "milk", "milk_lactose_free", "carrot" })
            recipes.Add(Snack(fruit));
        return MealPlanCatalog.Create(foods, recipes);
    }

    public static PlanRecipe Dish(string meal, string? style, string protein, string carb, string vegetable) =>
        new($"{meal.ToLowerInvariant()}-{protein}-{carb}-{vegetable}", meal, style,
            $"{protein} {carb} {vegetable}", $"{protein} {carb} {vegetable} ru",
            "d", "d ru", "Test", 25,
            [
                new PlanIngredient(protein, "Protein", 100f, 150f, 220f, 5f),
                new PlanIngredient(carb, "Carb", 60f, 120f, 200f, 10f),
                new PlanIngredient(vegetable, "Vegetable", 80f, 150f, 250f, 10f),
                new PlanIngredient("olive_oil", "Fat", 0f, 5f, 15f, 1f)
            ],
            [], [], ["Cook."], ["Cook."]);

    private static PlanRecipe Breakfast(string style, string carb, string dairy) =>
        new($"breakfast-{style}-{carb}-{dairy}", "Breakfast", style, $"{style} {carb}", "b ru",
            "d", "d ru", "Test", 10,
            [
                new PlanIngredient(carb, "Carb", 40f, 70f, 120f, 5f),
                new PlanIngredient(dairy, "Dairy", 100f, 200f, 300f, 10f),
                new PlanIngredient("berries", "Fruit", 50f, 100f, 150f, 10f)
            ],
            [], [], ["Mix."], ["Mix."]);

    private static PlanRecipe Snack(string food) =>
        new($"snack-{food}", "Snack", null, $"Snack {food}", "s ru", "d", "d ru", "Test", 3,
            [new PlanIngredient(food, "Fruit", 50f, 100f, 200f, 10f)], [], [], ["Serve."], ["Serve."]);

    private static PlanFood Food(string slug, bool meat, bool animal, bool gluten, bool lactose, float kcal, float p, float c, float f,
        float? fiber = 0f, float? iron = 0f, float? b12 = 0f, float? vitC = 0f, float? vitD = 0f, float? vitA = 0f,
        float? calcium = 0f, float? magnesium = 0f, float? potassium = 0f, float? folate = 0f)
    {
        var values = new float?[NutrientSlots];
        values[(int)Models.Nutrition.Planning.PlanNutrient.Calories] = kcal;
        values[(int)Models.Nutrition.Planning.PlanNutrient.Protein] = p;
        values[(int)Models.Nutrition.Planning.PlanNutrient.Carbs] = c;
        values[(int)Models.Nutrition.Planning.PlanNutrient.Fats] = f;
        values[(int)Models.Nutrition.Planning.PlanNutrient.Fiber] = fiber;
        values[(int)Models.Nutrition.Planning.PlanNutrient.Iron] = iron;
        values[(int)Models.Nutrition.Planning.PlanNutrient.VitaminB12] = b12;
        values[(int)Models.Nutrition.Planning.PlanNutrient.VitaminC] = vitC;
        values[(int)Models.Nutrition.Planning.PlanNutrient.VitaminD] = vitD;
        values[(int)Models.Nutrition.Planning.PlanNutrient.VitaminA] = vitA;
        values[(int)Models.Nutrition.Planning.PlanNutrient.Calcium] = calcium;
        values[(int)Models.Nutrition.Planning.PlanNutrient.Magnesium] = magnesium;
        values[(int)Models.Nutrition.Planning.PlanNutrient.Potassium] = potassium;
        values[(int)Models.Nutrition.Planning.PlanNutrient.Folate] = folate;
        values[(int)Models.Nutrition.Planning.PlanNutrient.Zinc] = 0f;
        return new PlanFood(slug, slug, slug, $"seed_{slug}", null, "Test",
            new PlanFoodDiet(meat, animal, gluten, lactose), values, null);
    }
}
