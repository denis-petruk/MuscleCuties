using MuscleCuties.Core.Domain.Nutrition;
using MuscleCuties.Core.Domain.Nutrition.Planning;
using MuscleCuties.Core.Models.Nutrition.Planning;

namespace MuscleCuties.UseCases.Features.Nutrition.DailyLog;

/// <summary>What typing in a food search shows: her own foods first, then the shared catalog.</summary>
public sealed record DiaryFoodSearchResults(
    IReadOnlyList<QuickFoodItemSnapshot> Logged,
    IReadOnlyList<QuickFoodItemSnapshot> Catalog)
{
    /// <summary>Both groups in display order.</summary>
    public IEnumerable<QuickFoodItemSnapshot> All => Logged.Concat(Catalog);
}

/// <summary>
/// The food search behind every add-food sheet. It runs on the phone over the shipped catalog and the foods the caller
/// already has, so results appear with each letter and without a connection.
/// </summary>
public static class DiaryFoodSearch
{
    /// <summary>Default amount of a catalog food, in grams.</summary>
    public const double DefaultGrams = 100;

    /// <summary>The unit a catalog food is measured in.</summary>
    public const string GramUnit = "g";

    /// <summary>Searches names in English and Russian.</summary>
    /// <param name="query">Two or more letters; anything shorter returns nothing.</param>
    /// <param name="logged">Foods she logged before, newest first.</param>
    /// <param name="russian">True to name catalog foods in Russian.</param>
    /// <param name="maximumLogged">Most logged foods to return.</param>
    /// <param name="maximumCatalog">Most catalog foods to return.</param>
    public static DiaryFoodSearchResults Search(
        string? query,
        IReadOnlyList<QuickFoodItemSnapshot> logged,
        bool russian,
        int maximumLogged = 5,
        int maximumCatalog = 20)
    {
        ArgumentNullException.ThrowIfNull(logged);
        var own = logged
            .Select((food, order) => (Food: food, Order: order, Rank: RankLogged(food, query)))
            .Where(match => match.Rank is not null)
            .OrderBy(match => match.Rank)
            .ThenBy(match => match.Order)
            .Select(match => match.Food)
            .DistinctBy(food => CatalogFoodSearch.Fold(food.Name))
            .Take(maximumLogged)
            .ToList();
        var catalog = CatalogFoodSearch.Search(query, maximumCatalog).Select(food => ToSnapshot(food, russian)).ToList();
        return new DiaryFoodSearchResults(own, catalog);
    }

    /// <summary>A catalog food as a 100 g entry, linked by seed code so its micronutrients count.</summary>
    public static QuickFoodItemSnapshot ToSnapshot(PlanFood food, bool russian)
    {
        ArgumentNullException.ThrowIfNull(food);
        return new QuickFoodItemSnapshot(
            KitchenName(food, russian),
            DefaultGrams, GramUnit, 1,
            Value(food, PlanNutrient.Calories), Value(food, PlanNutrient.Protein),
            Value(food, PlanNutrient.Carbs), Value(food, PlanNutrient.Fats),
            string.Empty, CatalogFoodSeedCode: food.SeedCode);
    }

    /// <summary>What a cook calls the food: "Roast chicken thigh", not "Chicken, thigh, meat only, cooked, roasted".</summary>
    public static string KitchenName(PlanFood food, bool russian)
    {
        ArgumentNullException.ThrowIfNull(food);
        var kitchen = KitchenFoodNames.Find(food.Slug);
        var name = kitchen?.Name ?? food.Name;
        var nameRu = kitchen?.NameRu ?? food.NameRu;
        return russian && nameRu.Length > 0 ? nameRu : name;
    }

    /// <summary>A linked food also matches the catalog's names, so "кур" finds the "Chicken breast" she logged.</summary>
    private static int? RankLogged(QuickFoodItemSnapshot food, string? query)
    {
        var known = CatalogFoodSearch.Find(food.CatalogFoodSeedCode);
        string?[] names = known is null
            ? [food.Name]
            : [food.Name, known.Name, known.NameRu, KitchenName(known, russian: false), KitchenName(known, russian: true)];
        return names.Select(name => CatalogFoodSearch.Rank(name, query)).Min();
    }

    private static double Value(PlanFood food, PlanNutrient nutrient) =>
        Math.Round((double)(food.Per100g[(int)nutrient] ?? 0f), 1);
}
