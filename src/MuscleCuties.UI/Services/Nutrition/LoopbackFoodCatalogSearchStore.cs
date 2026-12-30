#if DEBUG
using System.Diagnostics;
using MuscleCuties.Core.Domain.Nutrition;
using MuscleCuties.Infrastructure.Cloud;
using MuscleCuties.UseCases.Features.Nutrition.CatalogSearch;

namespace MuscleCuties.UI.Services.Nutrition;

/// <summary>
///     A Debug build searches the loopback API. A real API response (including an empty page) is
///     returned as-is; <see cref="DevelopmentFoodCatalog"/> is used only when the local loopback
///     endpoint is unreachable.
/// </summary>
public sealed class LoopbackFoodCatalogSearchStore(CloudFoodCatalogSearchStore inner) : IFoodCatalogSearchStore
{
    /// <summary>Searches the catalog without a user scope.</summary>
    public Task<IReadOnlyList<FoodCatalogCandidate>> SearchCandidatesAsync(
        string query,
        CancellationToken cancellationToken = default) =>
        SearchCandidatesAsync(query, null, cancellationToken);

    /// <summary>Searches the catalog for the given user.</summary>
    public async Task<IReadOnlyList<FoodCatalogCandidate>> SearchCandidatesAsync(
        string query,
        Guid? ownerUserId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(query))
            return [];

        try
        {
            return await inner.SearchCandidatesAsync(query, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is HttpRequestException
            or CloudRequestFailedException
            or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            Trace.WriteLine(
                $"[LoopbackFoodCatalogSearchStore] Loopback search unavailable ({exception.GetType().Name}); using DevelopmentFoodCatalog.");
            return DevelopmentFoodCatalog.Search(query);
        }
    }
}
#endif
