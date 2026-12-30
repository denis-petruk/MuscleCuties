using System.Diagnostics;
using MuscleCuties.Infrastructure.PostgreSql.Nutrition.CatalogSearch;
using MuscleCuties.Infrastructure.PostgreSql.Persistence;
using MuscleCuties.UseCases.Features.Nutrition.Barcode;
using MuscleCuties.UseCases.Features.Nutrition.Barcode.Contracts;
using MuscleCuties.UseCases.Features.Nutrition.CatalogSearch;
using MuscleCuties.UseCases.Features.Nutrition.CatalogSearch.Contracts;

namespace MuscleCuties.DbMaintenance;

/// <summary>One food lookup: the first result, how many there were and how long it took.</summary>
public sealed record FoodCheckResult(string Query, bool Passed, string? First, int Count, long Milliseconds);

/// <summary>
/// Runs a fixed list of searches and barcodes through the same code the API uses, so a release can prove the imported
/// catalog answers before people see it. Reads only.
/// </summary>
public static class FoodCatalogCheck
{
    private static readonly string[] FoundQueries =
    [
        // Plain foods.
        "гречка", "buckwheat", "творог", "йогурт", "yogurt", "молоко", "milk", "яйцо", "egg", "курица", "chicken breast",
        "рис", "rice", "овсянка", "oats", "яблоко", "apple", "банан", "banana", "сыр", "cheese", "хлеб", "bread",
        "лосось", "salmon", "говядина", "beef", "кефир", "груша", "мед", "мёд", "картошка", "огурец", "макароны",
        // Brands.
        "chobani", "chobani vanilla", "oikos", "liberte", "Liberté", "fitparad", "вкусвилл", "bombbar", "простоквашино",
        "рахат", "фудмастер", "чобани", "фитпарад", "кока кола", "coca-cola", "quest",
        // Misspelled.
        "chobanni", "bananna", "йогрут", "творок", "chocolatte", "chocolate yogrt"
    ];

    // One letter, nonsense and SQL wildcards.
    private static readonly string[] EmptyQueries = ["a", "я", "qwzxvkj", "ъъъъъъ", "%", "_", "%%%", "'; --"];

    // Nutella and Chobani; the second pair is one package as UPC and as EAN.
    private static readonly string[] FoundBarcodes = ["3017620425035", "894700010137", "0894700010137"];
    private const string UnknownBarcode = "2000000000008";

    /// <summary>Runs every lookup, one after another.</summary>
    public static async Task<IReadOnlyList<FoodCheckResult>> RunAsync(PostgresDbContext context, CancellationToken cancellationToken)
    {
        var store = new PostgresFoodCatalogStore(context);
        var search = new FoodCatalogSearchUseCase(store);
        var barcodes = new LookupBarcodeUseCase(store);
        var results = new List<FoodCheckResult>();
        // The first query opens the connection and compiles the plans; it is not what a warm API would measure.
        await search.SearchAsync(new FoodCatalogSearchRequest(FoundQueries[0]), cancellationToken);
        foreach (var query in FoundQueries)
            results.Add(await SearchAsync(query, shouldFind: true));
        foreach (var query in EmptyQueries)
            results.Add(await SearchAsync(query, shouldFind: false));
        foreach (var barcode in FoundBarcodes)
            results.Add(await ScanAsync(barcode, shouldFind: true));
        results.Add(await ScanAsync(UnknownBarcode, shouldFind: false));
        return results;

        async Task<FoodCheckResult> SearchAsync(string query, bool shouldFind)
        {
            var watch = Stopwatch.StartNew();
            var found = await search.SearchAsync(
                new FoodCatalogSearchRequest(query, FoodCatalogSearchUseCase.MaximumResults), cancellationToken);
            return new FoodCheckResult(query, found.Items.Count > 0 == shouldFind, found.Items.FirstOrDefault()?.Name,
                found.Items.Count, watch.ElapsedMilliseconds);
        }

        async Task<FoodCheckResult> ScanAsync(string barcode, bool shouldFind)
        {
            var watch = Stopwatch.StartNew();
            var found = await barcodes.ExecuteAsync(new BarcodeLookupRequest(barcode), cancellationToken);
            return new FoodCheckResult(barcode, found.IsValidBarcode && found.IsFound == shouldFind, found.FoodItem?.Name,
                found.IsFound ? 1 : 0, watch.ElapsedMilliseconds);
        }
    }
}
