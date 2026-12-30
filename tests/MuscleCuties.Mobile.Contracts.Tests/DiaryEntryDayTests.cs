using MuscleCuties.Core.Models.Enums.Nutrition;
using MuscleCuties.UI.ViewModels.Nutrition;
using MuscleCuties.UseCases.Features.Nutrition.DailyLog;
using MuscleCuties.UseCases.Features.Nutrition.Recipes;
using Xunit;

namespace MuscleCuties.Mobile.Contracts.Tests;

/// <summary>An entry belongs to the diary day it is stored under, even when its timestamp falls on another date, as an
/// evening entry does in UTC.</summary>
public sealed class DiaryEntryDayTests
{
    private static readonly DateOnly Today = DateOnly.FromDateTime(DateTime.Today);

    [Fact]
    public async Task Saving_an_edit_keeps_the_entry_on_its_day_and_at_its_time()
    {
        var (diary, entry) = Diary();
        using var vm = await OpenAsync(diary);

        await vm.OpenEditFoodAsync(Assert.Single(vm.BreakfastSection.Items));
        await vm.SaveFoodItemAsync();

        var save = Assert.Single(diary.SaveAttempts);
        Assert.Equal((Today, entry.LoggedAtTimestamp), (save.Date, save.Item.LoggedAtTimestamp));
    }

    [Fact]
    public async Task Editing_a_food_drops_the_line_about_the_save_before()
    {
        var (diary, _) = Diary();
        using var vm = await OpenAsync(diary);
        vm.IsStatusVisible = true;

        await vm.OpenEditFoodAsync(Assert.Single(vm.BreakfastSection.Items));

        Assert.False(vm.IsStatusVisible);
    }

    [Fact]
    public async Task Deleting_an_entry_closes_its_sheet()
    {
        var (diary, entry) = Diary();
        using var vm = await OpenAsync(diary);

        await vm.OpenEditFoodAsync(Assert.Single(vm.BreakfastSection.Items));
        MuscleCuties.UI.ViewModels.Nutrition.Shell.Accepts.Value = true;
        await vm.DeleteFoodItemAsync();

        Assert.Equal(entry.Id, Assert.Single(diary.DeletedIds));
        Assert.False(vm.IsEditModalVisible);
    }

    [Fact]
    public async Task A_record_opens_on_the_day_it_is_stored_under()
    {
        var (diary, entry) = Diary();
        diary.Items[0] = entry with { LocalDate = Today.AddDays(-3) };
        using var vm = await OpenAsync(diary);

        await vm.OpenRecordAsync(entry.Id);

        Assert.Equal(Today.AddDays(-3), vm.SelectedDate);
        Assert.True(vm.IsEditModalVisible);
    }

    private static (TodayFlowsWorkflowTests.FakeDiary, LoggedFoodItemDto) Diary()
    {
        // 02:30 UTC on the next date: the evening of today in Toronto.
        var entry = new LoggedFoodItemDto(Guid.NewGuid(), Guid.NewGuid(), MealType.Breakfast, "Oats", 40, "g", 1, 150, 5, 27, 3,
            Today.AddDays(1).ToDateTime(new TimeOnly(2, 30), DateTimeKind.Utc), []);
        var diary = new TodayFlowsWorkflowTests.FakeDiary();
        diary.Items.Add(entry);
        return (diary, entry);
    }

    private static async Task<FoodLogViewModel> OpenAsync(TodayFlowsWorkflowTests.FakeDiary diary)
    {
        var vm = new FoodLogViewModel(diary, new RecipePortionUseCase(), new WaterQuickAddDefaults([250]));
        await vm.InitializeAsync();
        return vm;
    }
}
