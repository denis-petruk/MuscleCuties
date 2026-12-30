using MuscleCuties.Core.Domain.Nutrition;
using MuscleCuties.Infrastructure.PostgreSql.Nutrition.Overview;
using MuscleCuties.UseCases.Features.Nutrition.Barcode;
using MuscleCuties.UseCases.Features.Nutrition.CatalogSearch;

namespace MuscleCuties.Infrastructure.PostgreSql.Nutrition.CatalogSearch;

/// <summary>Read-only adapters for the globally shared canonical nutrition catalog.</summary>
public sealed partial class PostgresFoodCatalogStore(PostgresDbContext dbContext)
    : IFoodCatalogSearchStore, IBarcodeFoodLookupStore
{
    private const int MinimumSearchTokenLength = 2;

    /// <summary>Searches the catalog for the query.</summary>
    public async Task<IReadOnlyList<FoodCatalogCandidate>> SearchCandidatesAsync(
        string query,
        CancellationToken cancellationToken = default) =>
        await SearchCandidatesAsync(query, null, cancellationToken).ConfigureAwait(false);

    /// <summary>Searches the catalog with a result limit.</summary>
    public async Task<IReadOnlyList<FoodCatalogCandidate>> SearchCandidatesAsync(
        string query,
        Guid? ownerUserId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(query))
            return [];

        var tokens = FoodCatalogRankingRule.Tokenize(query)
            .Where(token => token.Length >= MinimumSearchTokenLength)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (tokens.Length == 0)
            return [];

        IQueryable<Models.Catalog.FoodItem> foods = dbContext.CatalogFoodItems.AsNoTracking();
        foreach (var token in tokens)
        {
            var pattern = LikePattern(token);
            // The catalog row holds the English name only; the shipped foods file adds the Russian one by seed code.
            var russianMatches = CatalogFoodSearch.SeedCodesWithRussianName(token);
            foods = foods.Where(food =>
                (food.SeedCode != null && russianMatches.Contains(food.SeedCode)) ||
                EF.Functions.ILike(food.Name, pattern, "\\") ||
                (food.BrandName != null && EF.Functions.ILike(food.BrandName, pattern, "\\")) ||
                (food.BrandOwner != null && EF.Functions.ILike(food.BrandOwner, pattern, "\\")) ||
                (food.GtinUpc != null && EF.Functions.ILike(food.GtinUpc, pattern, "\\")) ||
                (food.Ingredients != null && EF.Functions.ILike(food.Ingredients, pattern, "\\")));
        }

        var records = await foods
            .OrderBy(food => food.Name)
            .ThenBy(food => food.Id)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var candidates = records.Select(ToCandidate).ToList();
        if (ownerUserId is not null)
        {
            var strategy = dbContext.Database.CreateExecutionStrategy();
            var customRecords = await strategy.ExecuteAsync<List<Models.App.UserFoodItemRecord>>(async strategyCancellationToken =>
            {
                await using var transaction = await dbContext.Database.BeginTransactionAsync(strategyCancellationToken)
                    .ConfigureAwait(false);
                await PostgresTenantContext.SetForCurrentTransactionAsync(
                    dbContext, ownerUserId.Value, strategyCancellationToken).ConfigureAwait(false);
                IQueryable<Models.App.UserFoodItemRecord> customFoods = dbContext.UserFoodItems.AsNoTracking()
                    .Where(food => food.UserId == ownerUserId.Value && food.DataType != GeneratedMealSnapshotMetadata.DataType);
                foreach (var token in tokens)
                {
                    var pattern = LikePattern(token);
                    customFoods = customFoods.Where(food =>
                        EF.Functions.ILike(food.Name, pattern, "\\") ||
                        (food.BrandName != null && EF.Functions.ILike(food.BrandName, pattern, "\\")) ||
                        (food.BrandOwner != null && EF.Functions.ILike(food.BrandOwner, pattern, "\\")) ||
                        (food.GtinUpc != null && EF.Functions.ILike(food.GtinUpc, pattern, "\\")) ||
                        (food.Ingredients != null && EF.Functions.ILike(food.Ingredients, pattern, "\\")));
                }
                var found = await customFoods
                    .OrderBy(food => food.Name)
                    .ThenBy(food => food.Id)
                    .ToListAsync(strategyCancellationToken)
                    .ConfigureAwait(false);
                await transaction.CommitAsync(strategyCancellationToken).ConfigureAwait(false);
                return found;
            }, cancellationToken).ConfigureAwait(false);
            candidates.AddRange(customRecords.Select(ToCandidate));
        }
        return candidates;
    }

    /// <summary>Looks up a catalog food by barcode.</summary>
    public async Task<FoodCatalogCandidate?> FindFoodByBarcodeAsync(
        IReadOnlyList<string> exactValues,
        CancellationToken cancellationToken = default) =>
        await FindFoodByBarcodeAsync(exactValues, null, cancellationToken).ConfigureAwait(false);

    /// <summary>Looks up a food by barcode with its format.</summary>
    public async Task<FoodCatalogCandidate?> FindFoodByBarcodeAsync(
        IReadOnlyList<string> exactValues,
        Guid? ownerUserId,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(exactValues);
        var values = exactValues
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        if (values.Length == 0)
            return null;

        var matches = await dbContext.CatalogFoodItems.AsNoTracking()
            .Where(food => food.GtinUpc != null && values.Contains(food.GtinUpc))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var canonicalMatch = matches
            .OrderBy(food => Array.IndexOf(values, food.GtinUpc!))
            .ThenBy(food => food.Id)
            .FirstOrDefault();
        if (ownerUserId is not null)
        {
            var strategy = dbContext.Database.CreateExecutionStrategy();
            var customMatch = await strategy.ExecuteAsync<List<Models.App.UserFoodItemRecord>>(async strategyCancellationToken =>
            {
                await using var transaction = await dbContext.Database.BeginTransactionAsync(strategyCancellationToken)
                    .ConfigureAwait(false);
                await PostgresTenantContext.SetForCurrentTransactionAsync(
                    dbContext, ownerUserId.Value, strategyCancellationToken).ConfigureAwait(false);
                var found = await dbContext.UserFoodItems.AsNoTracking()
                    .Where(food => food.UserId == ownerUserId.Value && food.DataType != GeneratedMealSnapshotMetadata.DataType &&
                        food.GtinUpc != null && values.Contains(food.GtinUpc))
                    .ToListAsync(strategyCancellationToken)
                    .ConfigureAwait(false);
                await transaction.CommitAsync(strategyCancellationToken).ConfigureAwait(false);
                return found;
            }, cancellationToken).ConfigureAwait(false);
            var preferredCustom = customMatch
                .OrderBy(food => Array.IndexOf(values, food.GtinUpc!))
                .ThenBy(food => food.Id)
                .FirstOrDefault();
            if (preferredCustom is not null)
                return ToCandidate(preferredCustom);
        }
        return canonicalMatch is null
            ? await FindSharedFoodByBarcodeAsync(values[0], cancellationToken).ConfigureAwait(false)
            : ToCandidate(canonicalMatch);
    }

    /// <summary>Maps a catalog row onto a search candidate.</summary>
    private static FoodCatalogCandidate ToCandidate(Models.Catalog.FoodItem food) => new(
        food.Id,
        FoodCatalogRankingRule.FormatFoodName(food.Name),
        food.Calories is null ? null : (float)food.Calories.Value,
        food.Protein is null ? null : (float)food.Protein.Value,
        food.Carbs is null ? null : (float)food.Carbs.Value,
        food.Fats is null ? null : (float)food.Fats.Value,
        false,
        food.FdcId,
        food.DataType,
        food.BrandName,
        food.BrandOwner,
        food.GtinUpc,
        food.Ingredients,
        food.ServingSize is null ? null : (float)food.ServingSize.Value,
        food.ServingSizeUnit,
        food.ServingOptionsJson,
        SeedCode: food.SeedCode,
        NameRu: CatalogFoodSearch.RussianName(food.SeedCode));

    /// <summary>Maps a user food row onto a search candidate.</summary>
    internal static FoodCatalogCandidate ToCandidate(Models.App.UserFoodItemRecord food) => new(
        LegacyCustomNumericId(food.Id),
        FoodCatalogRankingRule.FormatFoodName(food.Name),
        food.Calories is null ? null : (float)food.Calories.Value,
        food.Protein is null ? null : (float)food.Protein.Value,
        food.Carbs is null ? null : (float)food.Carbs.Value,
        food.Fats is null ? null : (float)food.Fats.Value,
        true,
        food.FdcId,
        food.DataType,
        food.BrandName,
        food.BrandOwner,
        food.GtinUpc,
        food.Ingredients,
        food.ServingSize is null ? null : (float)food.ServingSize.Value,
        food.ServingSizeUnit,
        food.ServingOptionsJson,
        food.Id);

    /// <summary>A stable numeric id for a custom food, because clients that predate the GUID keys still need one.</summary>
    private static int LegacyCustomNumericId(Guid id)
    {
        var bytes = id.ToByteArray();
        return BitConverter.ToInt32(bytes, 0) ^ BitConverter.ToInt32(bytes, sizeof(int));
    }

    /// <summary>The substring pattern for one token. The search folds ё to е, so е also matches a stored ё.</summary>
    private static string LikePattern(string token) =>
        $"%{EscapeLike(FoodCatalogRankingRule.SearchPrefilterStem(token)).Replace('е', '_')}%";

    /// <summary>Escapes the wildcards a LIKE search would otherwise treat as syntax.</summary>
    private static string EscapeLike(string value) => value
        .Replace("\\", "\\\\", StringComparison.Ordinal)
        .Replace("%", "\\%", StringComparison.Ordinal)
        .Replace("_", "\\_", StringComparison.Ordinal);
}
