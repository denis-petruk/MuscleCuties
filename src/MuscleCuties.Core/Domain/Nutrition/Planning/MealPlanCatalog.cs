using System.Reflection;
using System.Text.Json;
using MuscleCuties.Core.Models.Nutrition.Planning;

namespace MuscleCuties.Core.Domain.Nutrition.Planning;

/// <summary>
/// The immutable food and recipe catalog the planner reads. Parsed once from the embedded JSON files and
/// validated, so a malformed catalog fails at first use instead of producing a silently wrong plan.
/// </summary>
public sealed class MealPlanCatalog
{
    private static readonly Lazy<MealPlanCatalog> EmbeddedLazy = new(LoadEmbedded);
    private static readonly Lazy<IReadOnlyList<PlanFood>> EmbeddedFoodsLazy = new(() => ParseFoods(ReadResource("foods.json")));

    private MealPlanCatalog(IReadOnlyList<PlanFood> foods, IReadOnlyList<PlanRecipe> recipes,
        IReadOnlyList<string> rejected)
    {
        Foods = foods;
        Recipes = recipes;
        Rejected = rejected;
        FoodsBySlug = foods.ToDictionary(f => f.Slug, StringComparer.Ordinal);
        RecipesById = recipes.ToDictionary(r => r.Id, StringComparer.Ordinal);
    }

    /// <summary>Recipes set aside at load because they break a rule, with the reason. Must be empty for the shipped data.</summary>
    public IReadOnlyList<string> Rejected { get; }

    /// <summary>Every food, in file order.</summary>
    public IReadOnlyList<PlanFood> Foods { get; }

    /// <summary>Every recipe, in file order.</summary>
    public IReadOnlyList<PlanRecipe> Recipes { get; }

    /// <summary>The ordinary additions the planner may put next to a dish. Empty for catalogs without them.</summary>
    public IReadOnlyList<PlanSide> Sides { get; private init; } = [];

    /// <summary>The same catalog with these sides.</summary>
    public MealPlanCatalog WithSides(IReadOnlyList<PlanSide> sides) => new(Foods, Recipes, Rejected) { Sides = sides };

    /// <summary>Foods keyed by slug.</summary>
    public IReadOnlyDictionary<string, PlanFood> FoodsBySlug { get; }

    /// <summary>Recipes keyed by id.</summary>
    public IReadOnlyDictionary<string, PlanRecipe> RecipesById { get; }

    /// <summary>The catalog shipped inside the Core assembly.</summary>
    public static MealPlanCatalog Embedded => EmbeddedLazy.Value;

    /// <summary>The shipped foods alone, without the cost of loading the recipes. Same data the server seeds.</summary>
    public static IReadOnlyList<PlanFood> EmbeddedFoods => EmbeddedFoodsLazy.Value;

    /// <summary>Parses and validates the two JSON documents.</summary>
    public static MealPlanCatalog Parse(string foodsJson, string recipesJson) =>
        Create(ParseFoods(foodsJson), ParseRecipes(recipesJson));

    /// <summary>
    /// Validates in-memory records. A recipe that breaks a rule (unknown food, invalid grams, no ingredients) is set
    /// aside and reported in <see cref="Rejected"/>, so one bad dish never takes the whole planner down.
    /// </summary>
    public static MealPlanCatalog Create(IReadOnlyList<PlanFood> foods, IReadOnlyList<PlanRecipe> recipes)
    {
        ArgumentNullException.ThrowIfNull(foods);
        ArgumentNullException.ThrowIfNull(recipes);
        if (foods.Any(f => f.Per100g.Length != Enum.GetValues<PlanNutrient>().Length))
            throw new InvalidDataException("Every food needs all sixteen nutrient slots.");
        if (foods.Select(f => f.Slug).Distinct(StringComparer.Ordinal).Count() != foods.Count)
            throw new InvalidDataException("Food slugs must be unique.");
        var bySlug = foods.ToDictionary(f => f.Slug, StringComparer.Ordinal);
        var rejected = new List<string>();
        var accepted = new List<PlanRecipe>(recipes.Count);
        var seenIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var recipe in recipes)
        {
            var problem = RecipeProblem(recipe, bySlug);
            if (problem is null && !seenIds.Add(recipe.Id))
                problem = "duplicate id";
            if (problem is null)
                accepted.Add(recipe);
            else
                rejected.Add($"{recipe.Id}: {problem}");
        }
        return new MealPlanCatalog(foods, accepted, rejected);
    }

    private static string? RecipeProblem(PlanRecipe recipe, IReadOnlyDictionary<string, PlanFood> bySlug)
    {
        if (recipe.Ingredients.Count == 0)
            return "no ingredients";
        foreach (var ingredient in recipe.Ingredients)
        {
            if (!bySlug.ContainsKey(ingredient.Food))
                return $"unknown food '{ingredient.Food}'";
            if (!(ingredient.Step > 0f) || !(ingredient.Min >= 0f) || ingredient.Max < ingredient.Min ||
                ingredient.Typical < ingredient.Min || ingredient.Typical > ingredient.Max)
                return $"invalid grams for '{ingredient.Food}'";
        }
        return null;
    }

    private static MealPlanCatalog LoadEmbedded()
    {
        var catalog = Create(EmbeddedFoods, ParseRecipes(ReadResource("recipes.json")));
        return catalog.WithSides(SideCatalog.Embedded(catalog));
    }

    /// <summary>The text of a data file embedded beside the catalog.</summary>
    internal static string ReadResource(string fileName)
    {
        var assembly = typeof(MealPlanCatalog).Assembly;
        using var stream = assembly.GetManifestResourceStream($"MealPlan.{fileName}")
            ?? throw new InvalidDataException($"Embedded meal plan file '{fileName}' is missing.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    private static List<PlanFood> ParseFoods(string json)
    {
        using var document = JsonDocument.Parse(json);
        var result = new List<PlanFood>();
        foreach (var element in document.RootElement.EnumerateArray())
        {
            var slug = element.GetProperty("slug").GetString()!;
            var diet = element.GetProperty("diet");
            var per100 = element.GetProperty("per100g");
            var nutrients = new float?[Enum.GetValues<PlanNutrient>().Length];
            foreach (var nutrient in Enum.GetValues<PlanNutrient>())
                nutrients[(int)nutrient] = ReadNullable(per100, NutrientJsonName(nutrient));
            result.Add(new PlanFood(
                slug,
                element.GetProperty("name").GetString()!,
                element.GetProperty("nameRu").GetString() ?? string.Empty,
                element.GetProperty("seedCode").GetString()!,
                element.TryGetProperty("fdcId", out var fdc) && fdc.ValueKind == JsonValueKind.Number ? fdc.GetInt32() : null,
                element.GetProperty("group").GetString() ?? string.Empty,
                new PlanFoodDiet(
                    diet.GetProperty("meatOrFish").GetBoolean(),
                    diet.GetProperty("animal").GetBoolean(),
                    diet.GetProperty("gluten").GetBoolean(),
                    diet.GetProperty("lactose").GetBoolean()),
                nutrients,
                ReadNullable(element, "cookedYield"))
            {
                Limits100g = element.TryGetProperty("limits100g", out var limits)
                    ? [ReadNullable(limits, "sodium"), ReadNullable(limits, "selenium"), ReadNullable(limits, "retinol")]
                    : new float?[PlanUpperLimits.ExtraCount]
            });
        }
        return result;
    }

    private static List<PlanRecipe> ParseRecipes(string json)
    {
        using var document = JsonDocument.Parse(json);
        var result = new List<PlanRecipe>();
        foreach (var element in document.RootElement.EnumerateArray())
        {
            var id = element.GetProperty("id").ValueKind == JsonValueKind.Number
                ? element.GetProperty("id").GetInt64().ToString(System.Globalization.CultureInfo.InvariantCulture)
                : element.GetProperty("id").GetString()!;
            var ingredients = element.GetProperty("ingredients").EnumerateArray().Select(item => new PlanIngredient(
                item.GetProperty("food").GetString()!,
                item.GetProperty("role").GetString()!,
                (float)item.GetProperty("min").GetDouble(),
                (float)item.GetProperty("typical").GetDouble(),
                (float)item.GetProperty("max").GetDouble(),
                (float)item.GetProperty("step").GetDouble())).ToList();
            result.Add(new PlanRecipe(
                id,
                element.GetProperty("mealType").GetString()!,
                element.TryGetProperty("breakfastStyle", out var style) && style.ValueKind == JsonValueKind.String ? style.GetString() : null,
                element.GetProperty("name").GetString()!,
                element.GetProperty("nameRu").GetString() ?? string.Empty,
                element.GetProperty("description").GetString() ?? string.Empty,
                element.GetProperty("descriptionRu").GetString() ?? string.Empty,
                element.GetProperty("cuisine").GetString() ?? string.Empty,
                element.GetProperty("minutes").GetInt32(),
                ingredients,
                StringList(element, "spices"),
                StringList(element, "spicesRu"),
                StringList(element, "steps"),
                StringList(element, "stepsRu"),
                element.TryGetProperty("taste", out var taste) && taste.ValueKind == JsonValueKind.String ? taste.GetString() : null,
                element.TryGetProperty("short", out var shortName) ? shortName.GetString() : null,
                element.TryGetProperty("shortRu", out var shortNameRu) ? shortNameRu.GetString() : null));
        }
        return result;
    }

    private static List<string> StringList(JsonElement element, string property) =>
        element.TryGetProperty(property, out var list) && list.ValueKind == JsonValueKind.Array
            ? list.EnumerateArray().Select(item => item.GetString() ?? string.Empty).ToList()
            : [];

    private static float? ReadNullable(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.Number
            ? (float)value.GetDouble()
            : null;

    /// <summary>The JSON key of each nutrient in per100g.</summary>
    public static string NutrientJsonName(PlanNutrient nutrient) => nutrient switch
    {
        PlanNutrient.Calories => "calories",
        PlanNutrient.Protein => "protein",
        PlanNutrient.Carbs => "carbs",
        PlanNutrient.Fats => "fats",
        PlanNutrient.Fiber => "fiber",
        PlanNutrient.VitaminA => "vitaminA",
        PlanNutrient.VitaminC => "vitaminC",
        PlanNutrient.VitaminD => "vitaminD",
        PlanNutrient.VitaminB6 => "vitaminB6",
        PlanNutrient.VitaminB12 => "vitaminB12",
        PlanNutrient.Folate => "folate",
        PlanNutrient.Calcium => "calcium",
        PlanNutrient.Iron => "iron",
        PlanNutrient.Magnesium => "magnesium",
        PlanNutrient.Zinc => "zinc",
        PlanNutrient.Potassium => "potassium",
        _ => throw new ArgumentOutOfRangeException(nameof(nutrient))
    };
}
