using MuscleCuties.UseCases.Features.Nutrition.CatalogSearch.Contracts;

namespace MuscleCuties.UseCases.Features.Nutrition.CatalogSearch;

/// <summary>The catalog search.</summary>
public interface IFoodCatalogSearchUseCase
{
    Task<FoodCatalogSearchResponse> SearchAsync(
        FoodCatalogSearchRequest request,
        CancellationToken cancellationToken = default);

    Task<FoodCatalogSearchResponse> SearchAsync(
        FoodCatalogSearchRequest request,
        Guid? ownerUserId,
        CancellationToken cancellationToken = default) => SearchAsync(request, cancellationToken);

    /// <summary>The best food for a name, or null when nothing fits. Only the server answers it.</summary>
    Task<FoodCatalogItemDto?> MatchAsync(
        string name,
        Guid? ownerUserId,
        CancellationToken cancellationToken = default) =>
        Task.FromException<FoodCatalogItemDto?>(new NotSupportedException("This food search does not match spoken names."));
}
