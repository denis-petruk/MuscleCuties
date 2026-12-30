using MuscleCuties.Core.Models.Enums.Nutrition;
using MuscleCuties.UI.Services.Nutrition;
using MuscleCuties.UI.ViewModels.Nutrition;
using MuscleCuties.UseCases.Features.Nutrition.DailyLog;
using MuscleCuties.UseCases.Features.Nutrition.Recipes;
using Xunit;
using FakeDiary = MuscleCuties.Mobile.Contracts.Tests.TodayFlowsWorkflowTests.FakeDiary;

namespace MuscleCuties.Mobile.Contracts.Tests;

/// <summary>"+" on Nutrition and in the diary: one sheet, one-tap foods, and Undo on both pages.</summary>
public sealed class NutritionAddFoodSheetTests
{
    [Fact]
    public async Task The_sheet_opens_with_common_foods_and_more_ways_closed()
    {
        using var vm = Diary(new FakeDiary());
        await vm.OpenAddFoodAsync(MealType.Lunch);

        Assert.True(vm.ShowsCommonFoods);
        Assert.False(vm.ShowsMoreWays);
        vm.ToggleMoreWaysCommand.Execute(null);
        Assert.True(vm.ShowsMoreWays);

        vm.FoodSearchQuery = "carrot";
        Assert.False(vm.ShowsCommonFoods);
        vm.CloseEditModalCommand.Execute(null);
        await vm.OpenAddFoodAsync(MealType.Lunch);
        Assert.False(vm.ShowsMoreWays);
        Assert.True(vm.ShowsCommonFoods);
    }

    [Fact]
    public async Task A_prepared_sheet_shows_her_foods_in_its_first_frame_and_keeps_the_rows()
    {
        var diary = new FakeDiary { RecentHour = 12 };
        diary.Recent.Add(new("Soup", 1, "serving", 1, 200, 9, 20, 6, string.Empty));
        using var vm = Diary(diary);
        await vm.PrepareAddFoodAsync(MealType.Lunch);
        Assert.False(vm.IsEditModalVisible);
        var soup = Assert.Single(vm.RecentIngredients);
        var common = vm.CommonFoods[0];

        var opening = vm.OpenAddFoodAsync(MealType.Lunch);

        Assert.Same(soup, Assert.Single(vm.RecentIngredients));
        await opening;
        Assert.Same(soup, Assert.Single(vm.RecentIngredients));
        Assert.Same(common, vm.CommonFoods[0]);
    }

    [Fact]
    public async Task One_tap_in_the_diary_can_be_undone()
    {
        var diary = new FakeDiary();
        using var vm = Diary(diary);
        await vm.InitializeAsync();
        await vm.OpenAddFoodAsync(MealType.Lunch);
        await vm.QuickLogFoodCommand.ExecuteAsync(vm.CommonFoods[0]);

        var saved = Assert.Single(diary.Items);
        Assert.False(vm.IsEditModalVisible);
        Assert.True(vm.CanUndoLoggedFood);
        await vm.UndoLoggedFoodCommand.ExecuteAsync(null);

        Assert.Equal(saved.Id, Assert.Single(diary.DeletedIds));
        Assert.Empty(diary.Items);
        Assert.False(vm.CanUndoLoggedFood);
    }

    [Fact]
    public async Task One_tap_on_nutrition_closes_the_sheet_at_once_and_can_be_undone()
    {
        var diary = new FakeDiary { SaveGate = new() };
        using var page = await NutritionAsync(diary);
        page.OpenMealEntryCommand.Execute(null);
        var sheet = page.AddFood!;
        Assert.True(sheet.IsEditModalVisible);

        var log = sheet.QuickLogFoodCommand.ExecuteAsync(sheet.CommonFoods[0]);

        Assert.False(sheet.IsEditModalVisible);
        Assert.False(page.IsMealEntryModalVisible);
        Assert.True(page.IsLoggedNoteVisible);
        diary.SaveGate.SetResult();
        await log;
        Assert.Equal((float)Assert.Single(diary.Items).Calories, page.ConsumedCalories, 1f);

        await page.UndoLoggedNoteCommand.ExecuteAsync(null);
        Assert.Empty(diary.Items);
        Assert.Equal(0f, page.ConsumedCalories);
    }

    [Fact]
    public async Task A_failed_one_tap_on_nutrition_is_tried_again_with_the_same_row()
    {
        var diary = new FakeDiary { FailNextSave = true };
        using var page = await NutritionAsync(diary);
        page.OpenMealEntryCommand.Execute(null);
        await page.AddFood!.QuickLogFoodCommand.ExecuteAsync(page.AddFood.CommonFoods[0]);
        Assert.True(page.IsFailedNoteVisible);

        await page.UndoLoggedNoteCommand.ExecuteAsync(null);

        Assert.Equal(diary.SaveAttempts[0].Item.Id, diary.SaveAttempts[1].Item.Id);
        Assert.Single(diary.Items);
        Assert.False(page.IsFailedNoteVisible);
    }

    [Fact]
    public async Task Several_foods_on_nutrition_are_saved_once_each_and_undone_together()
    {
        var diary = new FakeDiary();
        using var page = await NutritionAsync(diary);
        page.OpenMealEntryCommand.Execute(null);
        var sheet = page.AddFood!;
        sheet.ToggleQuickFoodSelectionCommand.Execute(sheet.CommonFoods[0]);
        sheet.ToggleQuickFoodSelectionCommand.Execute(sheet.CommonFoods[1]);
        await sheet.BatchLogSelectedFoodsCommand.ExecuteAsync(null);

        Assert.Equal(2, diary.Items.Select(item => item.Id).Distinct().Count());
        await page.UndoLoggedNoteCommand.ExecuteAsync(null);
        Assert.Empty(diary.Items);
    }

    [Fact]
    public async Task A_form_on_nutrition_keeps_what_she_typed_until_it_is_saved()
    {
        var diary = new FakeDiary { FailNextSave = true };
        using var page = await NutritionAsync(diary);
        page.OpenMealEntryCommand.Execute(null);
        var sheet = page.AddFood!;
        sheet.UseManualFoodCommand.Execute(null);
        sheet.EditingItemName = "Village jam";
        sheet.PlainCaloriesText = "250";

        await sheet.SaveFoodItemCommand.ExecuteAsync(null);
        Assert.True(sheet.IsEditModalVisible);
        Assert.False(page.IsLoggedNoteVisible);

        await sheet.SaveFoodItemCommand.ExecuteAsync(null);
        Assert.False(page.IsMealEntryModalVisible);
        Assert.True(page.IsLoggedNoteVisible);
        Assert.Equal(250f, page.ConsumedCalories);
        Assert.Single(diary.Items);
    }

    [Fact]
    public async Task Closing_either_side_closes_both_and_another_account_gets_a_new_sheet()
    {
        using var page = await NutritionAsync(new FakeDiary());
        page.OpenMealEntryCommand.Execute(null);
        var sheet = page.AddFood!;
        sheet.CloseEditModalCommand.Execute(null);
        Assert.False(page.IsMealEntryModalVisible);
        page.OpenMealEntryCommand.Execute(null);
        Assert.Same(sheet, page.AddFood);
        page.CloseMealEntryCommand.Execute(null);
        Assert.False(sheet.IsEditModalVisible);

        page.ResetForAccountChange();
        Assert.Null(page.AddFood);
        page.OpenMealEntryCommand.Execute(null);
        Assert.NotSame(sheet, page.AddFood);
    }

    [Fact]
    public async Task Without_a_camera_the_barcode_form_asks_for_the_digits()
    {
        using var vm = Diary(new FakeDiary());
        await vm.OpenAddFoodAsync(MealType.Lunch);
        await vm.OpenBarcodeScannerAsync();

        Assert.False(vm.HasCamera);
        Assert.False(vm.IsCameraDenied);
        Assert.True(vm.IsTypingBarcode); // The number keyboard opens; the title already says what to type.
        Assert.Empty(vm.BarcodeScanStatus);

        vm.CloseEditModal(); // The number keyboard must not come back with the page.
        Assert.False(vm.IsTypingBarcode);
    }

    [Fact]
    public async Task A_food_is_added_without_any_barcode()
    {
        using var vm = Diary(new FakeDiary());
        await vm.OpenAddFoodAsync(MealType.Lunch);
        await vm.OpenBarcodeScannerAsync();

        vm.EnterScannedFoodByHandCommand.Execute(null);

        Assert.False(vm.IsBarcodeScannerVisible);
        Assert.True(vm.IsManualEditorVisible);
    }

    private static FoodLogViewModel Diary(FakeDiary diary) => new(diary, new RecipePortionUseCase(), new WaterQuickAddDefaults([250]));

    private static async Task<NutritionViewModel> NutritionAsync(FakeDiary diary)
    {
        var page = new NutritionViewModel(new TodayFlowsWorkflowTests.FakeOverview(diary), new TodayFlowsWorkflowTests.FakeSearch(),
            new RecipePortionUseCase(), dailyLogUseCase: diary, createAddFood: () => Diary(diary));
        await page.LoadDataCommand.ExecuteAsync(null);
        return page;
    }
}
