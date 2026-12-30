using System.Data.Common;
using MuscleCuties.Core.Domain.Nutrition;
using MuscleCuties.UseCases.Features.Nutrition.Barcode;
using MuscleCuties.UseCases.Features.Nutrition.Barcode.Contracts;
using MuscleCuties.UseCases.Features.Nutrition.CatalogSearch;
using MuscleCuties.UseCases.Features.Nutrition.CatalogSearch.Contracts;
using MuscleCuties.UseCases.Features.Nutrition.SharedFoods;

namespace MuscleCuties.Server.Nutrition;

/// <summary>Maps authenticated nutrition catalog lookup and owner-scoped custom-food endpoints.</summary>
public static class FoodCatalogEndpointMappings
{
    private const string CatalogRoute = "/api/v1/nutrition/catalog";

    /// <summary>Registers the food-catalog search and detail endpoints.</summary>
    public static IEndpointRouteBuilder MapFoodCatalogEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup(CatalogRoute).RequireAuthorization();
        group.MapGet("/search", async (
            string query,
            int? pageSize,
            int? pageNumber,
            HttpContext context,
            IFoodCatalogSearchUseCase search,
            CancellationToken cancellationToken) =>
        {
            if (!ApiApplication.TryGetUserId(context.User, out var ownerUserId))
                return Results.Forbid();
            var response = await search.SearchAsync(new FoodCatalogSearchRequest(
                query,
                pageSize ?? FoodCatalogSearchDefaults.DefaultPageSize,
                pageNumber ?? FoodCatalogSearchDefaults.FirstPageNumber), ownerUserId, cancellationToken).ConfigureAwait(false);
            return Results.Ok(response);
        });
        group.MapPost("/barcode", async (
            BarcodeLookupRequest request,
            HttpContext context,
            ILookupBarcodeUseCase lookup,
            ISharedFoodStore sharedFoods,
            ILoggerFactory loggers,
            CancellationToken cancellationToken) =>
        {
            if (!ApiApplication.TryGetUserId(context.User, out var ownerUserId))
                return Results.Forbid();
            var response = await lookup.ExecuteAsync(request, ownerUserId, cancellationToken).ConfigureAwait(false);
            if (response.IsValidBarcode && response.FoodItem is not null)
                return Results.Ok(response);
            if (response.IsValidBarcode && request.Symbology != BarcodeSymbologyDto.Code128)
            {
                try
                {
                    await sharedFoods.CountBarcodeMissAsync(
                        Barcode.Create(request.BarcodeText), cancellationToken).ConfigureAwait(false);
                }
                catch (DbException exception)
                {
                    // The count is only a hint for us; losing one must not fail her scan.
                    loggers.CreateLogger(nameof(FoodCatalogEndpointMappings))
                        .LogWarning("Barcode miss was not counted ({Error}).", exception.GetType().Name);
                }
            }

            return Results.NotFound(response);
        });
        group.MapPost("/report", async (
            ReportSharedFoodRequest request,
            HttpContext context,
            ISharedFoodStore sharedFoods,
            CancellationToken cancellationToken) =>
        {
            if (!ApiApplication.TryGetUserId(context.User, out var userId))
                return Results.Forbid();
            return await sharedFoods.ReportAsync(userId, request.FoodKey, cancellationToken).ConfigureAwait(false)
                ? Results.NoContent()
                : Results.NotFound();
        });
        return endpoints;
    }

}
