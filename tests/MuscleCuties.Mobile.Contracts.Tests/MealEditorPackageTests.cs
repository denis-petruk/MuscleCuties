using MuscleCuties.Core.Domain.Nutrition;
using MuscleCuties.UI.ViewModels.Nutrition;
using MuscleCuties.UseCases.Features.Nutrition.Barcode;
using MuscleCuties.UseCases.Features.Nutrition.Barcode.Contracts;
using MuscleCuties.UseCases.Features.Nutrition.CatalogSearch.Contracts;
using MuscleCuties.UseCases.Features.Nutrition.Recipes;
using Xunit;

namespace MuscleCuties.Mobile.Contracts.Tests;

/// <summary>Scanned packages in the meal editor: separate rows, and her foods only once the meal is saved.</summary>
public sealed class MealEditorPackageTests
{
    private const string FirstCode = "3017620422003";
    private const string SecondCode = "5449000000996";

    [Theory]
    [InlineData(false, 71, 72)]
    [InlineData(true, 0, 0)]
    public async Task Two_packages_stay_two_rows_and_are_kept_when_the_meal_is_saved(bool failKeeping, int firstId, int secondId)
    {
        var (vm, overview) = await OpenEditorAsync();
        overview.FailKeepingFoods = failKeeping;
        await ScanAndAddAsync(vm, FirstCode, "50");
        await ScanAndAddAsync(vm, SecondCode, "30");
        await ScanAndAddAsync(vm, FirstCode, "10");

        Assert.Equal([60f, 30f], vm.MealIngredients.Select(item => item.Grams));
        Assert.Empty(overview.KeptFoods);
        await vm.LogMealCommand.ExecuteAsync(null);

        Assert.Equal([FirstCode, SecondCode], overview.KeptFoods.Select(food => food.GtinUpc));
        Assert.Equal([firstId, secondId], Assert.Single(overview.LoggedMeals).Ingredients.Select(item => item.FoodItemId));
    }

    [Fact]
    public async Task A_package_removed_from_the_meal_is_not_kept()
    {
        var (vm, overview) = await OpenEditorAsync();
        await ScanAndAddAsync(vm, FirstCode, "50");
        await ScanAndAddAsync(vm, SecondCode, "30");
        vm.RemoveIngredientCommand.Execute(vm.MealIngredients[0]);
        await vm.LogMealCommand.ExecuteAsync(null);

        Assert.Equal(SecondCode, Assert.Single(overview.KeptFoods).GtinUpc);
    }

    private static async Task ScanAndAddAsync(NutritionViewModel vm, string code, string grams)
    {
        vm.OpenFoodFinderCommand.Execute(null);
        vm.SelectBarcodeFoodSourceCommand.Execute(null);
        await vm.LookupBarcodeCommand.ExecuteAsync(code);
        Assert.Equal(code, vm.SelectedFoodResult?.Package?.GtinUpc);
        vm.SelectedServingOption = vm.ServingOptions.First(option => option.Label == "g");
        vm.FoodGrams = grams;
        vm.AddIngredientCommand.Execute(null);
    }

    private static async Task<(NutritionViewModel, TodayFlowsWorkflowTests.FakeOverview)> OpenEditorAsync()
    {
        var diary = new TodayFlowsWorkflowTests.FakeDiary();
        var overview = new TodayFlowsWorkflowTests.FakeOverview(diary);
        var vm = new NutritionViewModel(overview, new TodayFlowsWorkflowTests.FakeSearch(), new RecipePortionUseCase(),
            dailyLogUseCase: diary, barcodeUseCase: new Lookup());
        await vm.LoadDataCommand.ExecuteAsync(null);
        vm.OpenMealEditorCommand.Execute(null);
        return (vm, overview);
    }

    private sealed class Lookup : ILookupBarcodeUseCase
    {
        public Task<BarcodeLookupResult> ExecuteAsync(BarcodeLookupRequest request, CancellationToken cancellationToken = default) =>
            Task.FromResult(new BarcodeLookupResult(true, true, request.BarcodeText,
                new FoodCatalogItemDto(0, "Food " + request.BarcodeText, 200, 5, 20, 10, 100, "g", null,
                    FoodCatalogProvenanceRule.OpenFoodFactsSourceKey, "", true), null)
            {
                KnownLabel = new PackagedFoodLabel("Food " + request.BarcodeText, null) { Calories = 200, Protein = 5, Carbs = 20, Fats = 10 }
            });

        public Task<BarcodeLookupResult> ExecuteAsync(BarcodeLookupRequest request, Guid? ownerUserId, CancellationToken cancellationToken = default) =>
            ExecuteAsync(request, cancellationToken);
    }
}
