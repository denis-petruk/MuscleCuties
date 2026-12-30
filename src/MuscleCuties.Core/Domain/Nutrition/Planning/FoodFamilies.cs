using MuscleCuties.Core.Models.Nutrition.Planning;

namespace MuscleCuties.Core.Domain.Nutrition.Planning;

/// <summary>The foods that alone carry most of a day's vitamin D.</summary>
[Flags]
public enum VitaminDSource
{
    None = 0,
    UvMushrooms = 1,
    OilyFish = 2,
    FortifiedTofu = 4,
    Any = UvMushrooms | OilyFish | FortifiedTofu
}

/// <summary>Main ingredients that would be dull twice in one day, and the few foods with their own weekly rules.</summary>
public static class FoodFamilies
{
    // The first match wins, so the specific names stand before the general ones.
    private static readonly (string Part, string? Family)[] Parts =
    [
        ("soy_sauce", null), ("beans_snap", null), ("soy_milk", null), ("soy_protein", "soy protein"), ("whey", "whey"),
        ("lentils", "lentils"), ("edamame", "edamame"), ("tofu", "tofu"), ("tempeh", "tempeh"),
        ("chickpeas", "chickpeas"), ("hummus", "chickpeas"), ("lupin", "lupin"), ("wheat_gluten", "seitan"),
        ("beans", "beans"), ("chicken", "chicken"), ("turkey", "turkey"), ("beef", "beef"), ("pork", "pork"), ("lamb", "lamb"),
        ("salmon", "salmon"), ("trout", "trout"), ("sardines", "sardines"), ("tuna", "tuna"), ("cod_", "cod"),
        ("tilapia", "tilapia"), ("shrimp", "shrimp"), ("mussels", "mussels"), ("clams", "clams")
    ];

    private static readonly HashSet<string> Fish = new(StringComparer.Ordinal)
    {
        "salmon", "trout", "sardines", "tuna", "cod", "tilapia", "shrimp", "mussels", "clams"
    };

    /// <summary>The family of a food, or null for everything that may appear several times a day.</summary>
    public static string? Of(string food)
    {
        foreach (var (part, family) in Parts)
            if (food.Contains(part, StringComparison.Ordinal))
                return family;
        return null;
    }

    /// <summary>The families a dish is built on. Small amounts for flavour do not count.</summary>
    public static IReadOnlySet<string> Main(PlanRecipe recipe) => recipe.Ingredients
        .Where(ingredient => ingredient.Typical >= 40f || Of(ingredient.Food) is "soy protein" or "whey" or "seitan")
        .Select(ingredient => Of(ingredient.Food))
        .OfType<string>()
        .ToHashSet(StringComparer.Ordinal);

    /// <summary>Whether a food is fish or seafood.</summary>
    public static bool IsFish(string food) => Of(food) is { } family && Fish.Contains(family);

    /// <summary>The strong source of vitamin D a food is, if any.</summary>
    public static VitaminDSource VitaminDSourceOf(string food) =>
        IsUvMushroom(food) ? VitaminDSource.UvMushrooms
        : Of(food) is "salmon" or "trout" ? VitaminDSource.OilyFish
        : food.Contains("tofu_fortified", StringComparison.Ordinal) ? VitaminDSource.FortifiedTofu
        : VitaminDSource.None;

    /// <summary>Families that usually stand in for meat.</summary>
    public static IReadOnlySet<string> MeatSubstitutes { get; } =
        new HashSet<string>(StringComparer.Ordinal) { "tofu", "tempeh", "seitan", "lupin", "soy protein" };

    /// <summary>Whether a side of this food is a protein shake.</summary>
    public static bool IsShake(string food) => Of(food) is "soy protein" or "whey";

    /// <summary>Mushrooms grown or treated under UV light, the only ones with much vitamin D.</summary>
    public static bool IsUvMushroom(string food) =>
        food.Contains("mushrooms", StringComparison.Ordinal) && food.Contains("uv_exposed", StringComparison.Ordinal);
}
