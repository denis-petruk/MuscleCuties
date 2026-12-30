using MuscleCuties.Infrastructure.PostgreSql.Models.Catalog;

namespace MuscleCuties.Infrastructure.PostgreSql.Nutrition.Overview;

/// <summary>One diary entry linked to a shared catalog food or product, with the grams eaten and its per-100 g values.</summary>
public sealed record LinkedDiaryFood(Guid EntryId, decimal Grams, FoodItem Food, IReadOnlyList<string> Estimated);

/// <summary>
/// Reads the shared catalog foods that a day's diary entries are linked to, so the micronutrient totals and coverage
/// can count them. Only an entry logged in grams has a quantity the per-100 g values apply to. Every other entry (not
/// linked, linked to a food the catalog no longer has, or logged in another unit) is left out and stays uncovered.
/// </summary>
public static class LinkedDiaryNutrientReader
{
    private static readonly string[] GramUnits = ["g", "gram", "grams"];

    /// <summary>The linked entries that can be quantified in grams, read in one catalog query.</summary>
    public static async Task<IReadOnlyList<LinkedDiaryFood>> LoadAsync(
        PostgresDbContext context, IReadOnlyList<FoodItemEntryRecord> entries, CancellationToken cancellationToken)
    {
        var codes = entries.Select(entry => entry.CatalogFoodSeedCode).Where(code => code is not null)
            .Select(code => code!).Distinct(StringComparer.Ordinal).ToArray();
        if (codes.Length == 0)
            return [];

        var foods = await context.CatalogFoodItems.AsNoTracking()
            .Where(food => codes.Contains(food.SeedCode)).ToListAsync(cancellationToken).ConfigureAwait(false);
        var bySeedCode = foods.ToDictionary(food => food.SeedCode, food => new SharedProduct(food, []), StringComparer.Ordinal);
        var products = await SharedProductNutrientReader.LoadAsync(
            context, [.. codes.Where(code => !bySeedCode.ContainsKey(code))], cancellationToken).ConfigureAwait(false);
        foreach (var (code, product) in products)
            bySeedCode[code] = product;

        var linked = new List<LinkedDiaryFood>();
        foreach (var entry in entries)
        {
            if (entry.CatalogFoodSeedCode is null || !bySeedCode.TryGetValue(entry.CatalogFoodSeedCode, out var product))
                continue;
            if (!TryGrams(entry, out var grams))
                continue;
            linked.Add(new LinkedDiaryFood(entry.Id, grams, product.Food, product.Estimated));
        }
        return linked;
    }

    private static bool TryGrams(FoodItemEntryRecord entry, out decimal grams)
    {
        grams = entry.ServingSize * entry.ServingsCount;
        return grams > 0m && GramUnits.Contains(entry.ServingUnit.Trim(), StringComparer.OrdinalIgnoreCase);
    }
}
