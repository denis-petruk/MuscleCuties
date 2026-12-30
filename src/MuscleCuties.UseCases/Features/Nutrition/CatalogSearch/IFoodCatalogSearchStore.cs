using MuscleCuties.Core.Domain.Nutrition;

namespace MuscleCuties.UseCases.Features.Nutrition.CatalogSearch;

/// <summary>The search query the catalog needs.</summary>
public interface IFoodCatalogSearchStore
{
    Task<IReadOnlyList<FoodCatalogCandidate>> SearchCandidatesAsync(
        string query,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<FoodCatalogCandidate>> SearchCandidatesAsync(
        string query,
        Guid? ownerUserId,
        CancellationToken cancellationToken = default) => SearchCandidatesAsync(query, cancellationToken);

    /// <summary>
    /// The shared product database, best first and at most <paramref name="limit"/> rows. Only the server has one.
    /// </summary>
    Task<IReadOnlyList<FoodCatalogCandidate>> SearchSharedFoodsAsync(
        string query,
        int limit,
        CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<FoodCatalogCandidate>>([]);
}
