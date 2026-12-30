using MuscleCuties.UseCases.Features.Nutrition.CatalogSearch;
using MuscleCuties.UseCases.Features.Nutrition.CatalogSearch.Contracts;

namespace MuscleCuties.Server.Nutrition;

/// <summary>Maps the lookup of several spoken food names in one request.</summary>
public static class FoodMatchEndpointMappings
{
    private const int MaximumNameLength = 200;
    // Each lookup holds one database connection, and one server instance has five of them.
    private const int MaximumParallelLookups = 3;

    /// <summary>Registers the food match endpoint.</summary>
    public static IEndpointRouteBuilder MapFoodMatchEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapPost("/api/v1/nutrition/catalog/match", async (
            FoodMatchRequest request,
            HttpContext context,
            IServiceScopeFactory scopes,
            CancellationToken cancellationToken) =>
        {
            if (!ApiApplication.TryGetUserId(context.User, out var ownerUserId))
                return Results.Forbid();
            if (request.Names is not { Count: > 0 and <= FoodCatalogSearchUseCase.MaximumMatchNames } names ||
                names.Any(name => name is null || name.Length > MaximumNameLength))
                return Results.BadRequest();

            var items = new FoodCatalogItemDto?[names.Count];
            await Parallel.ForAsync(0, names.Count,
                new ParallelOptions { MaxDegreeOfParallelism = MaximumParallelLookups, CancellationToken = cancellationToken },
                async (index, token) =>
                {
                    // A database context serves one query at a time, so every lookup gets its own.
                    await using var scope = scopes.CreateAsyncScope();
                    items[index] = await scope.ServiceProvider.GetRequiredService<IFoodCatalogSearchUseCase>()
                        .MatchAsync(names[index], ownerUserId, token).ConfigureAwait(false);
                }).ConfigureAwait(false);
            return Results.Ok(new FoodMatchResponse(items));
        }).RequireAuthorization();
        return endpoints;
    }
}
