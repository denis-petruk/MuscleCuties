using MuscleCuties.Core.Models.Enums.Nutrition;
using MuscleCuties.UI.Models.UI.Nutrition;
using MuscleCuties.UI.Services.Nutrition;
using MuscleCuties.UseCases.Features.Nutrition.DailyLog;
using Xunit;

namespace MuscleCuties.Mobile.Contracts.Tests
{
    /// <summary>The catalog seed code of a logged food must survive the mapping in both directions, so an edit sends it
    /// back and a quick add keeps the food icon and the micronutrients.</summary>
    public sealed class FoodCatalogLinkPassThroughTests
    {
        [Fact]
        public void LinkedDiaryEntryKeepsItsSeedCodeWhenItIsSavedAndRead()
        {
            var entry = new FoodLogEntry(Guid.NewGuid(), Guid.NewGuid(), MealType.Lunch, "Eggs", 50, "g", 1, 70, 6, 0.5, 5,
                DateTime.UtcNow)
            {
                CatalogFoodSeedCode = "usda-egg-whole"
            };

            var request = NutritionPresentationMapper.ToLoggedFood(entry);
            Assert.Equal("usda-egg-whole", request.CatalogFoodSeedCode);

            var readBack = NutritionPresentationMapper.FromLoggedFood(request);
            Assert.Equal("usda-egg-whole", readBack.CatalogFoodSeedCode);
        }

        [Fact]
        public void CustomDiaryEntryCarriesNoSeedCode()
        {
            var entry = new FoodLogEntry(Guid.NewGuid(), Guid.NewGuid(), MealType.Dinner, "Grandma soup", 300, "g", 1, 200, 10, 20, 8,
                DateTime.UtcNow);

            Assert.Null(NutritionPresentationMapper.ToLoggedFood(entry).CatalogFoodSeedCode);
        }

        [Fact]
        public void FastLookupResultKeepsTheSeedCodeOfTheCatalogFood()
        {
            var linked = new FastLookupFoodItemDto("Eggs", 143, 13, 1, 10, false, "usda-egg-whole");
            var custom = new FastLookupFoodItemDto("Grandma soup", 200, 10, 20, 8, true);

            Assert.Equal("usda-egg-whole", NutritionPresentationMapper.FromFastLookup(linked).CatalogFoodSeedCode);
            Assert.Null(NutritionPresentationMapper.FromFastLookup(custom).CatalogFoodSeedCode);
        }

        [Fact]
        public void QuickAddSnapshotKeepsItsSeedCodeBothWays()
        {
            var snapshot = new QuickFoodItemSnapshot("Oats", 40, "g", 1, 150, 5, 27, 3, "Per 40 g",
                CatalogFoodSeedCode: "usda-oats-rolled", Category: "oats");

            var quick = NutritionPresentationMapper.FromQuickSnapshot(snapshot);
            Assert.Equal("usda-oats-rolled", quick.CatalogFoodSeedCode);

            var stored = NutritionPresentationMapper.ToQuickSnapshot(quick);
            Assert.Equal("usda-oats-rolled", stored.CatalogFoodSeedCode);
            Assert.Equal("oats", stored.Category);
        }
    }
}
