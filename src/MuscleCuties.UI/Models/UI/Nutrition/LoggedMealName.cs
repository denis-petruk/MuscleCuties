using System.Text.RegularExpressions;
using MuscleCuties.Core.Domain.Nutrition.Planning;
using MuscleCuties.Core.Models.Nutrition.Planning;

namespace MuscleCuties.UI.Models.UI.Nutrition;

/// <summary>Names a diary entry in the app language. The diary keeps the name a meal was logged under, so a planned dish or a
/// catalog food logged in English would stay English on a Russian screen. Only whole known names are replaced; words the
/// person typed are never touched.</summary>
public static partial class LoggedMealName
{
    private static readonly Lazy<IReadOnlyDictionary<string, PlanRecipe>> Dishes = new(() =>
    {
        var dishes = new Dictionary<string, PlanRecipe>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var recipe in MealPlanCatalog.Embedded.Recipes)
            {
                dishes.TryAdd(recipe.Name, recipe);
                dishes.TryAdd(recipe.NameRu, recipe);
            }
        }
        catch (Exception ex)
        {
            // Without the catalog a meal keeps the name it was logged under.
            Trace.WriteLine($"[Nutrition] The dish names could not be read ({ex.GetType().Name}).");
        }
        return dishes;
    });

    /// <summary>The dish or food behind a stored name in the app language, with its portion; any other text as it was typed.</summary>
    /// <param name="seedCode">The catalog food's seed code, when the entry carries one.</param>
    public static string Display(string storedName, string? seedCode = null)
    {
        if (string.IsNullOrWhiteSpace(storedName)) return storedName ?? string.Empty;
        var name = storedName.Trim();
        if (Dishes.Value.TryGetValue(name, out var dish)) return PlainName.Dish(PlanFoodLookup.DisplayName(dish.Name, dish.NameRu));
        var portion = Portion().Match(name);
        var bare = portion.Success ? name[..portion.Index] : name;
        var food = PlanFoodLookup.Find(bare) ?? FoodBySeedCode(seedCode);
        if (food is null) return storedName;
        var shown = PlanFoodLookup.KitchenName(food);
        return portion.Success ? $"{shown}, {Amount(portion)}" : shown;
    }

    /// <summary>A planned dish's short name for a list row, in the app language; any other name as it is. The full name
    /// stays on the dish page, in the diary and for the screen reader.</summary>
    public static string Short(string name) =>
        Dishes.Value.TryGetValue(name.Trim(), out var dish) && PlanFoodLookup.DisplayName(dish.ShortName ?? string.Empty,
            dish.ShortNameRu ?? string.Empty) is { Length: > 0 } brief
            ? PlainName.Dish(brief)
            : name;

    /// <summary>The English name of a planned dish given in either language, so it has one picture in both; any other name
    /// as it is.</summary>
    internal static string EnglishTitle(string name) =>
        Dishes.Value.TryGetValue(name.Trim(), out var dish) ? dish.Name : name;

    /// <summary>The picture of a diary meal: a dish shows its main foods, a food itself. Empty when nothing is drawn.</summary>
    public static IReadOnlyList<string> PictureSeedCodes(string storedName)
    {
        if (string.IsNullOrWhiteSpace(storedName)) return [];
        return Dishes.Value.TryGetValue(storedName.Trim(), out var dish)
            ? PlanFoodLookup.PictureSeedCodes(dish)
            : PlanFoodLookup.MealSeedCode(storedName) is { } food ? [food] : [];
    }

    private static PlanFood? FoodBySeedCode(string? seedCode) => string.IsNullOrEmpty(seedCode) ? null
        : MealPlanCatalog.EmbeddedFoods.FirstOrDefault(food => string.Equals(food.SeedCode, seedCode, StringComparison.Ordinal));

    private static string Amount(Match portion) => double.TryParse(
        portion.Groups["amount"].Value.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var grams)
        ? DisplayFormat.GramsWholeShort(grams)
        : $"{portion.Groups["amount"].Value} {portion.Groups["unit"].Value}";

    /// <summary>", 100 g" or ", 100 г" at the end of a name.</summary>
    [GeneratedRegex(@",\s*(?<amount>\d+(?:[.,]\d+)?)\s*(?<unit>g|г)$", RegexOptions.CultureInvariant)]
    private static partial Regex Portion();
}
