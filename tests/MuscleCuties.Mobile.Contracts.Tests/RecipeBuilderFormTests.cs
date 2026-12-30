using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using MuscleCuties.UI.Models.UI.Nutrition;
using MuscleCuties.UI.ViewModels.Nutrition;
using MuscleCuties.UseCases.Features.Nutrition.DailyLog;
using MuscleCuties.UseCases.Features.Nutrition.Recipes;
using MuscleCuties.UseCases.Features.Nutrition.Recipes.Contracts;
using Xunit;

namespace MuscleCuties.Mobile.Contracts.Tests;

/// <summary>A recipe is built from catalog foods by weight: the nutrients follow from the catalog, not from typing.</summary>
public sealed class RecipeBuilderFormTests
{
    private const string Builder = "Controls/Nutrition/FoodLogRecipeBuilderView.xaml";

    private static FoodLogViewModel NewBuilder()
    {
        var vm = new FoodLogViewModel(null!, new RecipePortionUseCase(), new WaterQuickAddDefaults([250]));
        vm.IsRecipeBuilderVisible = true;
        return vm;
    }

    /// <summary>A catalog food as the diary search lists it: its nutrients are per 100 g.</summary>
    private static QuickFoodItemUiModel Oats(string seedCode = "oats-seed") => new(new QuickFood("Oats", 100, "g", 1,
        389, 17, 66, 7, "100 g") { CatalogFoodSeedCode = seedCode });

    private static double Number(string text) => double.Parse(text, CultureInfo.CurrentCulture);

    private sealed class EditorOnlyRecipes : ICreateRecipeUseCase
    {
        public Task<RecipeDetailsDto> PreviewAsync(CreateRecipeRequest request, CancellationToken token) => throw new NotSupportedException();
        public Task<RecipeDetailsDto> ExecuteAsync(CreateRecipeRequest request, CancellationToken token) => throw new NotSupportedException();
        public Task<RecipeDetailsDto> ExecuteAsync(Guid userId, CreateRecipeRequest request, CancellationToken token) => throw new NotSupportedException();
    }

    [Theory]
    [InlineData(false, "80", 1)]
    [InlineData(true, "80", 1)]
    [InlineData(true, "120", 1.5f)]
    public void Editing_a_recipe_keeps_fiber_and_sugar_alcohols_in_the_preview_and_request(bool catalog, string grams, float scale)
    {
        using var vm = new FoodLogViewModel(null!, new RecipePortionUseCase(), new WaterQuickAddDefaults([250]),
            createRecipeUseCase: new EditorOnlyRecipes());
        var ingredient = new RecipeIngredient(Guid.NewGuid(), catalog ? Guid.NewGuid() : null, "Bar", 80, 120, 3, 20, 3, 4, 2, 14);
        vm.LoadSavedRecipeIntoEditor(new RecipeDetailsItem(Guid.NewGuid(), "Snack", null, 1, null,
            80, 120, 3, 20, 14, 3, 120, 3, 20, 14, 3, 80, [ingredient], DateTime.UnixEpoch));
        vm.RecipeName = "Renamed";
        Assert.Single(vm.RecipeEditorIngredients).Grams = grams;

        var sent = Assert.Single(vm.BuildRecipeIngredients());
        Assert.Equal(4 * scale, sent.Fiber);
        Assert.Equal(2 * scale, sent.SugarAlcohols);
        Assert.Equal(14 * scale, vm.RecipeTotals!.PerServingNetCarbs);
    }

    [Fact]
    public void A_catalog_ingredient_takes_its_grams_and_scales_its_nutrients_with_them()
    {
        using var vm = NewBuilder();

        vm.PickRecipeFoodCommand.Execute(Oats());
        var row = Assert.Single(vm.RecipeEditorIngredients);
        Assert.Equal("100", row.Grams);
        row.Grams = "250";

        Assert.Equal(972.5, Number(row.Calories), 1);
        Assert.Equal(42.5, Number(row.Protein), 1);
        Assert.True(row.IsCatalogBacked);
    }

    [Fact]
    public void The_request_names_the_food_and_its_totals_the_way_the_server_expects()
    {
        using var vm = NewBuilder();
        vm.PickRecipeFoodCommand.Execute(Oats());
        var again = NewBuilder();
        again.PickRecipeFoodCommand.Execute(Oats());

        var sent = Assert.Single(vm.BuildRecipeIngredients());

        Assert.NotEqual(Guid.Empty, sent.FoodItemId);
        Assert.Equal(sent.FoodItemId, Assert.Single(again.BuildRecipeIngredients()).FoodItemId);
        Assert.Equal("Oats", sent.Name);
        Assert.Equal(100f, sent.Grams);
        Assert.Equal(389f, sent.Calories);
        Assert.Equal("Catalog", sent.SourceKind);
        Assert.Equal("oats-seed", sent.SourceVersion);
    }

    [Fact]
    public void Per_serving_totals_come_from_the_same_rule_the_server_uses()
    {
        using var vm = NewBuilder();
        vm.RecipeServingsText = "2";
        vm.PickRecipeFoodCommand.Execute(Oats());
        vm.EnterRecipeIngredientByHandCommand.Execute(null);
        var manual = vm.RecipeEditorIngredients[1];
        manual.Name = "Milk";
        manual.Grams = "100";
        manual.Calories = "211";

        Assert.NotNull(vm.RecipeTotals);
        Assert.Equal(300, vm.RecipeTotals!.PerServingCalories);
        Assert.Equal(100, vm.RecipeTotals.PerServingGrams);
    }

    [Fact]
    public void The_manual_row_is_offered_quietly_and_is_not_a_catalog_food()
    {
        using var vm = NewBuilder();

        vm.EnterRecipeIngredientByHandCommand.Execute(null);

        var row = Assert.Single(vm.RecipeEditorIngredients);
        Assert.False(row.IsCatalogBacked);
        Assert.Null(vm.RecipeTotals);
    }

    [Fact]
    public void Search_lists_catalog_foods_with_their_nutrients_per_100_grams()
    {
        using var vm = NewBuilder();

        vm.RecipeIngredientQuery = "salmon";

        Assert.NotEmpty(vm.RecipeIngredientResults);
        Assert.All(vm.RecipeIngredientResults, row => Assert.True(row.Item.Calories >= 0));
    }

    [Fact]
    public void The_builder_has_one_filled_button_and_no_preview_or_cancel_button()
    {
        var xaml = Read(Builder);

        Assert.Single(Regex.Matches(xaml, "ButtonPrimary"));
        Assert.DoesNotContain("PreviewRecipeCommand", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("CancelRecipeBuilderCommand", xaml, StringComparison.Ordinal);
    }

    [Fact]
    public void Manual_fields_use_short_labels_in_one_row_that_stacks_at_large_text()
    {
        var xaml = Read(Builder);

        foreach (var key in new[] { "Nutrition_Recipe_ManualWeight", "Nutrition_Recipe_ManualCalories",
                     "Nutrition_Recipe_ManualProtein", "Nutrition_Recipe_ManualCarbs", "Nutrition_Recipe_ManualFat" })
            Assert.Contains(key, xaml, StringComparison.Ordinal);
        Assert.Contains("AdaptiveRow Columns=\"2\" StackAtXXL=\"True\"", xaml, StringComparison.Ordinal);
        Assert.Contains("AdaptiveRow Columns=\"3\" StackAtXXL=\"True\"", xaml, StringComparison.Ordinal);
    }

    private static string Read(string path, [CallerFilePath] string testFile = "") =>
        File.ReadAllText(Path.Combine(Path.GetDirectoryName(testFile)!, "..", "..", "src", "MuscleCuties.UI", path))
            .Replace("\r\n", "\n", StringComparison.Ordinal);
}
