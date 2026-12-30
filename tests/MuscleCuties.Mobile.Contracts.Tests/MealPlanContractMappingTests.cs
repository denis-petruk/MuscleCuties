using MuscleCuties.UI.Models.UI.Nutrition;
using MuscleCuties.UI.Services.Nutrition;
using MuscleCuties.UseCases.Features.Nutrition.Overview.Contracts;
using Xunit;

namespace MuscleCuties.Mobile.Contracts.Tests
{
    /// <summary>The planner's day plan fields must reach the screen: Russian text, numbered steps, minutes, the day's
    /// coverage and each meal's micronutrients. Fixture data lives in these tests only.</summary>
    public sealed class MealPlanContractMappingTests
    {
        [Fact]
        public void PlannedDishKeepsItsRussianTextStepsMinutesAndMicronutrients()
        {
            var dish = Dish();

            var mapped = NutritionPresentationMapper.FromSuggestion(dish);

            Assert.Equal("Омлет с сыром", mapped.ConceptNameRu);
            Assert.Equal("1. Взбить яйца. 2. Жарить 3 минуты при 180 °C.", mapped.DirectionsTextRu);
            Assert.Equal(12, mapped.Minutes);
            Assert.Equal("recipe-omelette", mapped.RecipeId);
            Assert.Single(mapped.Micronutrients!);
            Assert.Equal(0.4f, mapped.Micronutrients![0].Amount);
        }

        [Fact]
        public void DayPlanCarriesTheLowestCoverageAndTheMissingNutrients()
        {
            var plan = new DayMealPlanItemDto("Breakfast", 500, 30, 50, 15, 2000, false, Dish(),
                DayMicronutrients: [new DailyMicronutrientDto("Vitamins", "Vitamin C", "mg", 60, 75)],
                MinimumMicronutrientRatio: 0.8f,
                DayMeetsMicronutrientFloor: false,
                UnknownMicronutrientNames: ["Vitamin D"]);

            var mapped = NutritionPresentationMapper.FromDayMealPlan(plan);

            Assert.Equal(0.8f, mapped.MinimumMicronutrientRatio);
            Assert.False(mapped.DayMeetsMicronutrientFloor);
            Assert.Equal(["Vitamin D"], mapped.UnknownMicronutrientNames);
            Assert.Single(mapped.DayMicronutrients!);
        }

        [Fact]
        public void ServerStepsReplaceTheGeneratedStepsWhenTheyArePresent()
        {
            var withServerSteps = new MealSuggestionItem { ServerDirectionsText = "1. Fry at 180 °C for 3 min." };
            var withoutServerSteps = new MealSuggestionItem();

            Assert.Equal("1. Fry at 180 °C for 3 min.", withServerSteps.DirectionsText);
            Assert.False(string.IsNullOrWhiteSpace(withoutServerSteps.DirectionsText));
        }

        [Fact]
        public void MinutesAreHiddenWhenTheTimeIsUnknown()
        {
            Assert.Equal(string.Empty, new MealSuggestionItem { Minutes = 0 }.MinutesText);
            Assert.Contains("25", new MealSuggestionItem { Minutes = 25 }.MinutesText);
        }

        [Fact]
        public void PlannedSidesKeepTheirCatalogIdsAndShowAsAQuietLine()
        {
            var dish = Dish() with
            {
                Sides = [new MealSideDto("kefir", 61, "Kefir", "Кефир", "Dairy", 250, "1 glass (250 ml)",
                    "1 стакан (250 мл)", 150, 8, 12, 8, null)]
            };

            var mapped = NutritionPresentationMapper.FromSuggestion(dish);
            var item = new MealSuggestionItem { Sides = mapped.Sides!.ToList() };

            var side = Assert.Single(mapped.Sides!);
            Assert.Equal(61, side.FoodItemId);
            Assert.Equal("Кефир", side.NameRu);
            Assert.True(item.HasSides);
            Assert.Contains("Kefir", item.SidesLineText);
            Assert.Contains("1 glass (250 ml)", item.SidesLineText);
        }

        [Fact]
        public void NoSidesMeansNoSidesLine()
        {
            var mapped = NutritionPresentationMapper.FromSuggestion(Dish());
            var item = new MealSuggestionItem { Sides = mapped.Sides?.ToList() ?? [] };

            Assert.False(item.HasSides);
            Assert.Equal(string.Empty, item.SidesLineText);
        }

        private static MealSuggestionDto Dish() => new(
            "Cheese omelette", "Eggs set gently with cheese.", ["Black pepper"], [], [],
            420, 28, 4, 30, 0.9f, "Plated", "Food24", "1. Whisk the eggs. 2. Cook 3 min at 180 °C.",
            RecipeId: "recipe-omelette", Minutes: 12, ConceptNameRu: "Омлет с сыром",
            ConceptDescriptionRu: "Яйца с сыром на медленном огне.", SpiceBlendNamesRu: ["Чёрный перец"],
            DirectionsTextRu: "1. Взбить яйца. 2. Жарить 3 минуты при 180 °C.",
            Micronutrients: [new DailyMicronutrientDto("Minerals", "Calcium", "mg", 0.4f, 1000)]);
    }
}
