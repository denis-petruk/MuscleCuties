using System.Globalization;
using MuscleCuties.Core.Domain.Nutrition;
using Npgsql;

namespace MuscleCuties.Infrastructure.PostgreSql.Nutrition.CatalogSearch;

/// <summary>
/// The shared product database: about a million rows outside the EF model, read through one view. Every query is
/// limited and served by an index.
/// </summary>
public sealed partial class PostgresFoodCatalogStore
{
    private const int MaximumGenericRows = 300;
    private const int MaximumProductRows = 200;
    private const int ProductRowsPerResult = 4;
    private const int PopularRows = 20_000;
    private const int MaximumQueryWords = 8;
    private const int IndexedWordLength = 3;
    private const string TypoThreshold = "0.4";
    private const string OpenFoodFactsCodePrefix = "off:";
    private const string FdcCodePrefix = "fdc:";
    private const string SharedColumns = """
        code, gtin, name, name_ru AS "NameRu", brand, category, kcal, protein, carbs, fat,
        serving, serving_unit AS "ServingUnit", popularity, source
        """;

    private const int FewRows = 10;
    private const string GenericSource = "generic";
    // 1.0 shows nobody another person's food, including rows shared earlier. Sharing returns by reverting that change.
    private const string AllFoods = "(SELECT * FROM catalog.searchable_foods WHERE source <> 'shared')";
    private const string Products = "source NOT IN ('generic', 'shared')";
    private const string GenericFoods = "(SELECT * FROM catalog.searchable_foods WHERE source = 'generic')";
    private const string PopularFoods = """
        (SELECT * FROM catalog.searchable_foods WHERE source = 'generic'
         UNION ALL
         (SELECT * FROM catalog.searchable_foods WHERE source NOT IN ('generic', 'shared') ORDER BY popularity DESC LIMIT 5000))
        """;

    /// <inheritdoc />
    public async Task<IReadOnlyList<FoodCatalogCandidate>> SearchSharedFoodsAsync(
        string query,
        int limit,
        CancellationToken cancellationToken = default)
    {
        var words = SharedFoodSearchRule.Words(query).Take(MaximumQueryWords).ToArray();
        if (words.Length == 0)
            return [];

        var parameters = new List<NpgsqlParameter>();
        var filter = string.Join(" AND ", words.Select(word =>
            // Two letters are too few for the trigram index unless they start a word.
            "(" + string.Join(" OR ", SharedFoodSearchRule.Spellings(word)
                .SelectMany(part => part.Length < IndexedWordLength ? new[] { $"{part}%", $"% {part}%" } : [$"%{part}%"])
                .Select(pattern => $"search_text LIKE {Add(pattern)}")) + ")"));
        // A common word fills the list from the popular products. A rare one is looked up in the whole table by the word
        // index: "popularity + 0" keeps PostgreSQL from walking a million rows in popularity order to find it.
        var productRows = Math.Min(limit * ProductRowsPerResult, MaximumProductRows);
        var rows = await dbContext.Database.SqlQueryRaw<SharedFoodRow>($"""
            WITH popular AS MATERIALIZED (
                SELECT * FROM (SELECT * FROM catalog.searchable_foods WHERE {Products}
                               ORDER BY popularity DESC LIMIT {PopularRows}) AS food
                WHERE {filter} ORDER BY popularity DESC LIMIT {productRows})
            (SELECT {SharedColumns} FROM catalog.searchable_foods
             WHERE source = 'generic' AND {filter} ORDER BY popularity DESC LIMIT {MaximumGenericRows})
            UNION ALL
            (SELECT {SharedColumns} FROM popular WHERE (SELECT count(*) FROM popular) = {productRows})
            UNION ALL
            (SELECT {SharedColumns} FROM catalog.searchable_foods
             WHERE {Products} AND {filter} AND (SELECT count(*) FROM popular) < {productRows}
             ORDER BY popularity + 0 DESC LIMIT {productRows})
            """, [.. parameters]).ToListAsync(cancellationToken).ConfigureAwait(false);

        if (rows.Count is > 0 and < FewRows && rows.All(row => row.Source != GenericSource))
        {
            // Someone's product may be spelled like the mistake: "bananna" still means a banana.
            rows.AddRange(await FindTyposAsync(GenericFoods).ConfigureAwait(false));
        }
        else if (rows.Count == 0)
        {
            // A mistyped common word resembles tens of thousands of products, too many to compare in time. Those words
            // are found among the popular products, and the whole table is searched only for the rare ones.
            foreach (var foods in new[] { PopularFoods, AllFoods })
            {
                rows = await FindTyposAsync(foods).ConfigureAwait(false);
                if (rows.Count > 0)
                    break;
            }
        }

        return SharedFoodSearchRule.Rank(query,
            rows.Select(row => new SharedFoodMatch(ToCandidate(row), row.Source == GenericSource, row.Popularity)), limit);

        async Task<List<SharedFoodRow>> FindTyposAsync(string foods) =>
            (await FindSimilarSharedFoodsAsync(foods, string.Join(' ', words), cancellationToken).ConfigureAwait(false))
            .Where(row => SharedFoodSearchRule.IsLikelyTypo(query, ToCandidate(row))).ToList();

        string Add(string pattern)
        {
            // Words hold letters and digits only, so a pattern needs no escaping.
            var name = $"@word{parameters.Count.ToString(CultureInfo.InvariantCulture)}";
            parameters.Add(new NpgsqlParameter(name, pattern));
            return name;
        }
    }

    /// <summary>Foods spelled like the query, for a word the database does not hold as typed.</summary>
    private async Task<List<SharedFoodRow>> FindSimilarSharedFoodsAsync(string foods, string query, CancellationToken cancellationToken)
    {
        var strategy = dbContext.Database.CreateExecutionStrategy();
        return await strategy.ExecuteAsync<List<SharedFoodRow>>(async strategyCancellationToken =>
        {
            await using var transaction = await dbContext.Database.BeginTransactionAsync(strategyCancellationToken)
                .ConfigureAwait(false);
            await dbContext.Database.ExecuteSqlAsync(
                $"SELECT set_config('pg_trgm.word_similarity_threshold', {TypoThreshold}, true)",
                strategyCancellationToken).ConfigureAwait(false);
            var rows = await dbContext.Database.SqlQueryRaw<SharedFoodRow>($"""
                SELECT {SharedColumns} FROM {foods} AS food
                WHERE @query <% search_text
                ORDER BY word_similarity(@query, search_text) DESC, popularity DESC LIMIT {MaximumProductRows}
                """, new NpgsqlParameter("@query", query)).ToListAsync(strategyCancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(strategyCancellationToken).ConfigureAwait(false);
            return rows;
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>A shared product by its retail number. UPC and EAN forms of one code are the same number.</summary>
    private async Task<FoodCatalogCandidate?> FindSharedFoodByBarcodeAsync(string barcode, CancellationToken cancellationToken)
    {
        if (!barcode.All(char.IsAsciiDigit) ||
            !long.TryParse(barcode, NumberStyles.None, CultureInfo.InvariantCulture, out var gtin) || gtin == 0)
            return null;

        // The maker's own data wins over what a shopper typed from the label.
        var row = await dbContext.Database.SqlQueryRaw<SharedFoodRow>($"""
            SELECT {SharedColumns} FROM catalog.searchable_foods WHERE gtin = @gtin AND source <> 'shared'
            ORDER BY CASE source WHEN 'brand' THEN 0 WHEN 'off' THEN 1 ELSE 2 END, popularity DESC, code LIMIT 1
            """, new NpgsqlParameter("@gtin", gtin)).ToListAsync(cancellationToken).ConfigureAwait(false);
        if (row.Count == 0)
            return null;
        var food = ToCandidate(row[0]);
        return food with { Name = SharedFoodSearchRule.DisplayName(food), GtinUpc = barcode };
    }

    /// <summary>Maps a shared product. It has no integer id, so nothing can take it for a catalog food.</summary>
    private static FoodCatalogCandidate ToCandidate(SharedFoodRow food) => new(
        0,
        FoodCatalogRankingRule.FormatFoodName(food.Name),
        food.Kcal,
        food.Protein,
        food.Carbs,
        food.Fat,
        false,
        food.Code.StartsWith(FdcCodePrefix, StringComparison.Ordinal) &&
        int.TryParse(food.Code.AsSpan(FdcCodePrefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out var fdcId) ? fdcId : null,
        food.Code.StartsWith(OpenFoodFactsCodePrefix, StringComparison.Ordinal) ? FoodCatalogProvenanceRule.OpenFoodFactsDataType : null,
        food.Brand,
        null,
        null,
        null,
        food.Serving,
        food.ServingUnit,
        null,
        SeedCode: food.Code,
        NameRu: food.NameRu,
        Category: food.Category);
}

/// <summary>One row of <c>catalog.searchable_foods</c>, nutrients per 100 g.</summary>
internal sealed record SharedFoodRow(
    string Code,
    long? Gtin,
    string Name,
    string? NameRu,
    string? Brand,
    string? Category,
    float? Kcal,
    float? Protein,
    float? Carbs,
    float? Fat,
    float? Serving,
    string? ServingUnit,
    int Popularity,
    string Source);
