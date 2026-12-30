using MuscleCuties.Core.Domain.Nutrition;
using MuscleCuties.UseCases.Features.Nutrition.CatalogSearch;
using MuscleCuties.UseCases.Features.Nutrition.CatalogSearch.Contracts;
using Xunit;

namespace MuscleCuties.Core.Tests.Nutrition;

public sealed class FoodCatalogSearchUseCaseTests
{
    [Fact]
    public async Task A_food_she_shared_is_not_listed_twice()
    {
        var mine = Food("Berry bar", 210) with { Id = 7, IsCustom = true, UserFoodItemId = Guid.NewGuid(), BrandOwner = "Acme" };
        var store = new Store([mine],
        [
            Food("Berry bar, Acme", 210.4f) with { SeedCode = "shared:a" },
            Food("Berry bar", 350) with { SeedCode = "shared:b" },
            Food("Berry bar", 210) with { SeedCode = "off:1" }
        ]);

        var found = await new FoodCatalogSearchUseCase(store).SearchAsync(new FoodCatalogSearchRequest("berry"));

        Assert.Equal([null, "shared:b", "off:1"], found.Items.Select(item => item.SeedCode));
    }

    private static FoodCatalogCandidate Food(string name, float calories) =>
        new(0, name, calories, 5, 20, 5, false, null, null, null, null, null, null, null, null, null);

    private sealed class Store(IReadOnlyList<FoodCatalogCandidate> own, IReadOnlyList<FoodCatalogCandidate> shared) : IFoodCatalogSearchStore
    {
        public Task<IReadOnlyList<FoodCatalogCandidate>> SearchCandidatesAsync(string query, CancellationToken cancellationToken = default) =>
            Task.FromResult(own);

        public Task<IReadOnlyList<FoodCatalogCandidate>> SearchSharedFoodsAsync(string query, int limit, CancellationToken cancellationToken = default) =>
            Task.FromResult(shared);
    }
}
