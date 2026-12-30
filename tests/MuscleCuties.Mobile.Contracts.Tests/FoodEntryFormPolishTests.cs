using System.Globalization;
using MuscleCuties.Core.Models.Enums.Nutrition;
using MuscleCuties.UI.Models.UI.Nutrition;
using MuscleCuties.UI.Services.Formatting;
using MuscleCuties.UI.ViewModels.Nutrition;
using MuscleCuties.UseCases.Features.Nutrition.Recipes;
using Xunit;

namespace MuscleCuties.Mobile.Contracts.Tests;

/// <summary>A food entry is written only from numbers she typed: no form starts with invented nutrition.</summary>
public sealed class FoodEntryFormPolishTests
{
    private static FoodLogViewModel NewDiary(DiaryFoodSearchViewModelTests.FakeDiary diary) =>
        new(diary, new RecipePortionUseCase(), new WaterQuickAddDefaults([250]));

    [Fact]
    public async Task An_untouched_manual_form_holds_no_nutrition_and_cannot_save()
    {
        var diary = new DiaryFoodSearchViewModelTests.FakeDiary();
        using var vm = NewDiary(diary);
        await vm.OpenAddFoodCommand.ExecuteAsync(MealType.Breakfast);

        vm.UseManualFoodCommand.Execute(null);

        Assert.Equal(string.Empty, vm.PlainCaloriesText);
        Assert.Equal(string.Empty, vm.PlainProteinText);
        Assert.Equal(string.Empty, vm.PlainCarbsText);
        Assert.Equal(string.Empty, vm.PlainFatText);

        await vm.SaveFoodItemCommand.ExecuteAsync(null);

        Assert.Equal("Nutrition_FoodLog_EnterFoodName", vm.StatusMessage);
        Assert.Empty(diary.Saved);
    }

    [Fact]
    public async Task A_name_without_calories_is_not_saved()
    {
        var diary = new DiaryFoodSearchViewModelTests.FakeDiary();
        using var vm = NewDiary(diary);
        await vm.OpenAddFoodCommand.ExecuteAsync(MealType.Breakfast);
        vm.UseManualFoodCommand.Execute(null);
        vm.EditingItemName = "Oats";

        await vm.SaveFoodItemCommand.ExecuteAsync(null);

        Assert.Equal("Nutrition_FoodLog_EnterCalories", vm.StatusMessage);
        Assert.Empty(diary.Saved);
    }

    [Fact]
    public async Task Calories_with_empty_macros_are_sent_as_zero_because_the_contract_has_no_blank()
    {
        var diary = new DiaryFoodSearchViewModelTests.FakeDiary();
        using var vm = NewDiary(diary);
        await vm.OpenAddFoodCommand.ExecuteAsync(MealType.Breakfast);
        vm.UseManualFoodCommand.Execute(null);
        vm.EditingItemName = "Oats";
        vm.PlainCaloriesText = "250";

        await vm.SaveFoodItemCommand.ExecuteAsync(null);

        var saved = Assert.Single(diary.Saved);
        Assert.Equal(250, saved.Calories);
        Assert.Equal(0, saved.Protein);
        Assert.Equal(0, saved.Carbs);
        Assert.Equal(0, saved.Fat);
    }

    [Fact]
    public async Task Editing_an_entry_shows_its_saved_values()
    {
        var diary = new DiaryFoodSearchViewModelTests.FakeDiary();
        using var vm = NewDiary(diary);
        var entry = new FoodLogEntry(Guid.NewGuid(), Guid.Empty, MealType.Lunch, "Salmon", 100, "g", 1, 321, 12.5, 4, 17,
            DateTime.Today.AddHours(12));

        await vm.OpenEditFoodAsync(entry);

        Assert.Equal("321", vm.PlainCaloriesText);
        Assert.Equal(12.5, double.Parse(vm.PlainProteinText, CultureInfo.CurrentCulture));
    }

    [Fact]
    public async Task Quick_add_starts_empty_and_needs_calories()
    {
        var diary = new DiaryFoodSearchViewModelTests.FakeDiary();
        using var vm = NewDiary(diary);
        await vm.OpenAddFoodCommand.ExecuteAsync(MealType.Breakfast);

        vm.OpenQuickAddCaloriesCommand.Execute(null);
        Assert.Equal(string.Empty, vm.QuickCaloriesText);

        await vm.SaveQuickCaloriesCommand.ExecuteAsync(null);

        Assert.Equal("Nutrition_FoodLog_EnterCalories", vm.StatusMessage);
        Assert.Empty(diary.Saved);
    }

    [Theory]
    [InlineData("2 шт.", "155 ккал", "", "2 шт. · 155 ккал")]
    [InlineData("", "155 ккал", "12 г белка", "155 ккал · 12 г белка")]
    [InlineData(null, "155 ккал", null, "155 ккал")]
    public void A_detail_line_leaves_out_an_empty_part_and_its_dot(string? first, string? second, string? third, string expected) =>
        Assert.Equal(expected, DisplayFormat.Joined(first, second, third));

    [Fact]
    public void A_single_food_with_no_amount_has_no_dangling_dot()
    {
        var food = new MealIngredientItem { Name = "Bread", Grams = 45f, Amount = 1.5f, ServingLabel = "slice" };

        Assert.DoesNotContain("·  ", food.AmountSummary, StringComparison.Ordinal);
        Assert.False(food.AmountSummary.TrimEnd().EndsWith('·'));
    }

    [Theory]
    [InlineData("Fish, salmon, NFS", "Fish, salmon")]
    [InlineData("Beef, ground, NS as to fat content", "Beef, ground")]
    [InlineData("Fish oil, salmon", "Fish oil, salmon")]
    public void USDA_tails_are_hidden_on_screen(string source, string shown) =>
        Assert.Equal(shown, PlanFoodLookup.DisplayFoodName(source));

    [Fact]
    public void The_logged_name_keeps_its_tail()
    {
        var row = new QuickFoodItemUiModel(new QuickFood("Fish, salmon, NFS", 100, "g", 1, 208, 20, 0, 13, "Per 100 g"));

        Assert.Equal("Fish, salmon, NFS", row.Item.Name);
        Assert.Equal("Fish, salmon", row.DisplayName);
    }

    [Fact]
    public void A_recent_serving_is_worded_by_the_app_and_a_weight_stays_as_sent()
    {
        var serving = new QuickFoodItemUiModel(new QuickFood("Quick calories", 1, "serving", 1, 250, 0, 0, 0, "1 serving"));
        var weight = new QuickFoodItemUiModel(new QuickFood("Oats", 40, "g", 1, 152, 5, 27, 3, "40 g"));

        Assert.NotEqual("1 serving", serving.Detail);
        Assert.Equal("40 g", weight.Detail);
    }

    [Fact]
    public void An_outside_food_takes_a_drawing_only_when_one_drawn_food_has_the_same_words()
    {
        var salmon = PlanFoodLookup.ExternalPictureSeedCode("Fish, salmon, NFS");

        Assert.NotNull(salmon);
        Assert.Equal(PlanFoodLookup.PictureSeedCode(PlanFoodLookup.Find("Salmon, cooked")), salmon);
        Assert.NotSame(FoodTileArt.Bowl, FoodTileArt.ForExternalFood("Fish, salmon, NFS"));
    }

    [Theory]
    [InlineData("Fish oil, salmon")]
    [InlineData("Salmon salad")]
    [InlineData("Dragon fruit juice")]
    public void A_different_food_that_names_the_same_thing_keeps_the_bowl(string name)
    {
        Assert.Null(PlanFoodLookup.ExternalPictureSeedCode(name));
        Assert.Same(FoodTileArt.Bowl, FoodTileArt.ForExternalFood(name));
    }
}
