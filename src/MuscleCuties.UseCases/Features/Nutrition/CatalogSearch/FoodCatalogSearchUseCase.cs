using MuscleCuties.Core.Domain.Nutrition;
using MuscleCuties.UseCases.Features.Nutrition.CatalogSearch.Contracts;

namespace MuscleCuties.UseCases.Features.Nutrition.CatalogSearch;

/// <summary>Searches her own foods and the catalog first, then the shared product database.</summary>
public sealed class FoodCatalogSearchUseCase(IFoodCatalogSearchStore store) : IFoodCatalogSearchUseCase
{
    /// <summary>The most foods one query returns over all pages, because the app reads every page.</summary>
    public const int MaximumResults = 50;
    /// <summary>The most names one match request may carry.</summary>
    public const int MaximumMatchNames = 10;
    private const string SharedCodePrefix = "shared:";
    // Some shared rows repeat a food already listed.
    private const int SpareResults = 9;
    private const float CalorieRounding = 1f;
    private const int MinPageSize = FoodCatalogSearchDefaults.FirstPageNumber;
    private const int MaxPageSize = 50;
    private const int DefaultPageSize = FoodCatalogSearchDefaults.DefaultPageSize;

    /// <summary>Searches the catalog for the query.</summary>
    public async Task<FoodCatalogSearchResponse> SearchAsync(
        FoodCatalogSearchRequest request,
        CancellationToken cancellationToken = default) =>
        await SearchAsync(request, null, cancellationToken).ConfigureAwait(false);

    /// <summary>Searches the catalog with a result limit and paging token.</summary>
    public async Task<FoodCatalogSearchResponse> SearchAsync(
        FoodCatalogSearchRequest request,
        Guid? ownerUserId,
        CancellationToken cancellationToken = default)
    {
        if (request is null || string.IsNullOrWhiteSpace(request.Query))
            return new FoodCatalogSearchResponse([], MinPageSize, DefaultPageSize, false);

        var clampedPageSize = Math.Clamp(request.PageSize, MinPageSize, MaxPageSize);
        var safePageNumber = Math.Max(MinPageSize, request.PageNumber);
        var ranked = await FindAsync(request.Query, ownerUserId, MaximumResults, cancellationToken).ConfigureAwait(false);

        var skip = ((long)safePageNumber - MinPageSize) * clampedPageSize;
        if (skip >= ranked.Count)
            return new FoodCatalogSearchResponse([], safePageNumber, clampedPageSize, false);

        var items = ranked.Skip((int)skip).Take(clampedPageSize).Select(FoodCatalogItemMapper.Map).ToList();
        return new FoodCatalogSearchResponse(items, safePageNumber, clampedPageSize, ranked.Count > skip + items.Count);
    }

    /// <summary>The best food for a name, or null when nothing fits.</summary>
    public async Task<FoodCatalogItemDto?> MatchAsync(
        string name,
        Guid? ownerUserId,
        CancellationToken cancellationToken = default)
    {
        var found = await FindAsync(name, ownerUserId, 1, cancellationToken).ConfigureAwait(false);
        return found.Count == 0 ? null : FoodCatalogItemMapper.Map(found[0]);
    }

    /// <summary>Her foods and the catalog foods, then as many shared products as the limit leaves room for.</summary>
    private async Task<IReadOnlyList<FoodCatalogCandidate>> FindAsync(
        string query,
        Guid? ownerUserId,
        int limit,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(query))
            return [];

        var candidates = await store.SearchCandidatesAsync(query.Trim(), ownerUserId, cancellationToken)
            .ConfigureAwait(false);
        var ranked = FoodCatalogRankingRule.Rank(query, candidates).Take(limit).ToList();
        if (ranked.Count == limit)
            return ranked;

        // A catalog food that came from USDA is in the shared database too.
        var knownFdcIds = ranked.Where(food => food.FdcId.HasValue).Select(food => food.FdcId).ToHashSet();
        var own = ranked.Where(food => food.IsCustom).ToList();
        var shared = await store.SearchSharedFoodsAsync(query.Trim(), Math.Min(limit + SpareResults, MaximumResults), cancellationToken)
            .ConfigureAwait(false);
        ranked.AddRange(shared
            .Where(food => food.FdcId is null || !knownFdcIds.Contains(food.FdcId))
            .Where(food => !own.Any(mine => IsSharedCopy(food, mine)))
            .Take(limit - ranked.Count));
        return ranked;
    }

    /// <summary>Whether a food people shared is the one she shared herself, which her own list already shows.</summary>
    private static bool IsSharedCopy(FoodCatalogCandidate shared, FoodCatalogCandidate mine)
    {
        if (shared.SeedCode?.StartsWith(SharedCodePrefix, StringComparison.Ordinal) != true ||
            Math.Abs((shared.Calories ?? 0f) - (mine.Calories ?? 0f)) > CalorieRounding)
            return false;
        var name = SharedFoodSearchRule.Fold(shared.Name);
        return name == SharedFoodSearchRule.Fold(mine.Name) ||
               name == SharedFoodSearchRule.Fold(SharedFoodSearchRule.DisplayName(
                   mine with { BrandName = mine.BrandName ?? mine.BrandOwner }));
    }
}
