using System.Collections.Concurrent;
using MuscleCuties.Core.Domain.Nutrition;
using MuscleCuties.Core.Models.Enums.Cycle;
using MuscleCuties.Core.Models.Enums.Nutrition;
using MuscleCuties.UI.Models.UI.Nutrition;
using MuscleCuties.UI.ViewModels.Nutrition;
using MuscleCuties.UseCases.Features.Nutrition.DailyLog;
using MuscleCuties.UseCases.Features.Nutrition.Recipes;
using Xunit;

namespace MuscleCuties.Mobile.Contracts.Tests;

/// <summary>The add-food sheet: it opens without waiting for the day, searches with each letter, and saves a picked
/// catalog food with its amount and its seed code.</summary>
public sealed class DiaryFoodSearchViewModelTests
{
    [Fact]
    public async Task Typing_two_letters_lists_catalog_foods_at_once_for_a_person_who_logged_nothing()
    {
        var diary = new FakeDiary();
        using var vm = await OpenAsync(diary);
        Assert.False(vm.ShowsRecentIngredients);
        Assert.False(vm.ShowsRecentSuggestions);
        Assert.False(vm.HasFoodSearchStatus);

        vm.FoodSearchQuery = "c";
        Assert.Empty(vm.FoodSearchResults);
        vm.FoodSearchQuery = "chick";

        Assert.Contains(vm.FoodSearchResults, food => food.Name == "Raw chicken breast");
        Assert.Contains(vm.FoodSearchResults, food => food.Name == "Cooked chickpeas");
        Assert.False(vm.IsSearchingFood);
        Assert.Equal(0, diary.SearchCalls);

        vm.FoodSearchQuery = "кур";
        Assert.Contains(vm.FoodSearchResults, food => food.Name == "Raw chicken breast");
    }

    [Fact]
    public async Task Her_own_foods_come_first_and_the_shelf_is_read_once()
    {
        var diary = new FakeDiary { Recent = [Entry("Home chicken soup", MealType.Dinner), Entry("Oat porridge", MealType.Lunch)] };
        using var vm = await OpenAsync(diary);

        Assert.Equal("Oat porridge", Assert.Single(vm.RecentIngredients).Name);
        Assert.Equal(1, diary.RecentCalls);
        Assert.Equal(0, diary.PhaseCalls);

        vm.FoodSearchQuery = "chick";
        Assert.Equal("Home chicken soup", vm.FoodSearchResults[0].Name);
        Assert.False(vm.ShowsRecentIngredients);
        vm.FoodSearchQuery = string.Empty;
        Assert.True(vm.ShowsRecentIngredients);
        Assert.Empty(vm.FoodSearchResults);
    }

    [Fact]
    public async Task The_sheet_opens_before_the_day_and_the_recent_foods_answer()
    {
        var diary = new FakeDiary { DayGate = new(), RecentGate = new() };
        using var vm = Create(diary);

        var opening = vm.OpenAddFoodAsync(MealType.Lunch);
        var day = vm.InitializeAsync();

        Assert.True(vm.IsEditModalVisible);
        Assert.True(vm.IsLoading);
        vm.FoodSearchQuery = "honey";
        Assert.Equal("Honey", vm.FoodSearchResults[0].Name);

        diary.RecentGate.SetResult();
        diary.DayGate.SetResult();
        await Task.WhenAll(opening, day);
        Assert.True(vm.IsEditModalVisible);
        Assert.Equal("honey", vm.FoodSearchQuery);
    }

    [Fact]
    public async Task An_online_answer_for_older_text_is_dropped_and_current_results_stay_on_screen_meanwhile()
    {
        var diary = new FakeDiary();
        using var vm = await OpenAsync(diary);
        vm.FoodSearchQuery = "chicken";
        var shown = vm.FoodSearchResults.Select(food => food.Name).ToArray();
        var slow = diary.NextSearch();
        var search = vm.SearchMoreFoodsCommand.ExecuteAsync(null);
        Assert.True(vm.IsSearchingFood);
        Assert.Equal(shown, vm.FoodSearchResults.Select(food => food.Name));

        vm.FoodSearchQuery = "honey";
        slow.SetResult([new FastLookupFoodItemDto("Late chicken pie", 250, 10, 20, 12, true)]);
        await search;

        Assert.DoesNotContain(vm.FoodSearchResults, food => food.Name == "Late chicken pie");
        Assert.Equal("Honey", vm.FoodSearchResults[0].Name);
        Assert.False(vm.IsSearchingFood);

        var current = diary.NextSearch();
        search = vm.SearchMoreFoodsCommand.ExecuteAsync(null);
        current.SetResult([new FastLookupFoodItemDto("Honey cake", 300, 5, 50, 9, true)]);
        await search;
        Assert.Equal("Honey", vm.FoodSearchResults[0].Name);
        Assert.Equal("Honey cake", vm.FoodSearchResults[^1].Name);
    }

    [Fact]
    public async Task A_word_the_phone_does_not_know_is_looked_up_without_another_tap()
    {
        var diary = new FakeDiary();
        using var vm = await OpenAsync(diary);
        diary.NextSearch().SetResult([new FastLookupFoodItemDto("Persimmon, raw", 70, 0.6, 18.6, 0.2, true)]);

        vm.FoodSearchQuery = "persimm";
        Assert.Empty(vm.FoodSearchResults);
        vm.FoodSearchQuery = "persimmon";
        for (var i = 0; i < 100 && vm.FoodSearchResults.Count == 0; i++) await Task.Delay(50);

        Assert.Equal("Persimmon, raw", Assert.Single(vm.FoodSearchResults).Name);
        Assert.Equal(string.Empty, vm.FoodSearchStatus);
    }

    [Fact]
    public async Task A_failed_online_search_keeps_the_results()
    {
        var diary = new FakeDiary();
        using var vm = await OpenAsync(diary);
        vm.FoodSearchQuery = "honey";
        diary.NextSearch().SetException(new HttpRequestException("Synthetic offline"));

        await vm.SearchMoreFoodsCommand.ExecuteAsync(null);

        Assert.Equal("Honey", vm.FoodSearchResults[0].Name);
        Assert.Equal("Nutrition_FoodSearch_Offline", vm.FoodSearchStatus);
    }

    [Fact]
    public async Task A_picked_catalog_food_scales_with_the_grams_and_saves_its_seed_code()
    {
        var diary = new FakeDiary();
        using var vm = await OpenAsync(diary);
        vm.FoodSearchQuery = "honey";
        var honey = vm.FoodSearchResults[0];
        vm.SelectQuickFoodCommand.Execute(honey);

        Assert.True(vm.IsPortionEditor);
        Assert.Equal("100", vm.PortionGramsText);
        Assert.Equal(honey.Calories, vm.EditingCalories);

        vm.PortionGramsText = "150";
        Assert.Equal(Math.Round(honey.Calories * 1.5, 1), vm.EditingCalories);
        Assert.Equal(Math.Round(honey.Carbs * 1.5, 1), vm.EditingCarbs);

        vm.PortionGramsText = "";
        Assert.True(vm.HasPortionError);
        await vm.SaveFoodItemCommand.ExecuteAsync(null);
        Assert.Empty(diary.Saved);

        vm.PortionGramsText = "12,5";
        await vm.SaveFoodItemCommand.ExecuteAsync(null);
        var saved = Assert.Single(diary.Saved);
        Assert.Equal((12.5, "g", 1d), (saved.ServingSize, saved.ServingUnit, saved.ServingsCount));
        Assert.Equal(Math.Round(honey.Calories * 0.125, 1), saved.Calories);
        Assert.Equal(CatalogFoodSearch.Search("honey", 1)[0].SeedCode, saved.CatalogFoodSeedCode);
    }

    [Fact]
    public async Task The_same_food_picked_again_starts_from_its_own_amount_and_values()
    {
        var diary = new FakeDiary();
        using var vm = await OpenAsync(diary);
        vm.FoodSearchQuery = "honey";
        var honey = vm.FoodSearchResults[0];
        vm.SelectQuickFoodCommand.Execute(honey);
        vm.PortionGramsText = "200";
        vm.BackToFoodResultsCommand.Execute(null);

        vm.SelectQuickFoodCommand.Execute(honey);
        Assert.Equal("100", vm.PortionGramsText);
        await vm.SaveFoodItemCommand.ExecuteAsync(null);

        var saved = Assert.Single(diary.Saved);
        Assert.Equal((100d, (double)honey.Calories, (double)honey.Carbs), (saved.ServingSize, saved.Calories, saved.Carbs));
    }

    [Fact]
    public async Task A_changed_amount_of_a_saved_food_shows_the_values_it_saves()
    {
        var diary = new FakeDiary();
        using var vm = await OpenAsync(diary);
        var entry = new FoodLogEntry(Guid.NewGuid(), Guid.Empty, MealType.Lunch, "Honey", 100, "g", 1, 300, 1, 80, 2,
            DateTime.Today.AddHours(12)) { CatalogFoodSeedCode = "synthetic" };
        await vm.OpenEditFoodAsync(entry);

        vm.EditingServingSize = 50;
        Assert.Equal((150d, 40d, 1d), (vm.EditingCalories, vm.EditingCarbs, vm.EditingFat));
        Assert.Equal(("150", "40", "1"), (vm.PlainCaloriesText, vm.PlainCarbsText, vm.PlainFatText));

        vm.CloseEditModal();
        await vm.OpenEditFoodAsync(entry);
        Assert.Equal((300d, "300"), (vm.EditingCalories, vm.PlainCaloriesText));
    }

    [Fact]
    public async Task A_renamed_food_is_saved_without_the_catalog_link()
    {
        var diary = new FakeDiary();
        using var vm = await OpenAsync(diary);
        vm.FoodSearchQuery = "honey";
        vm.SelectQuickFoodCommand.Execute(vm.FoodSearchResults[0]);
        vm.EditFoodDetailsCommand.Execute(null);
        vm.EditingItemName = "Honey mustard dressing";
        vm.EditingCalories = 200;
        vm.EditingServingSize = 50;

        await vm.SaveFoodItemCommand.ExecuteAsync(null);

        var saved = Assert.Single(diary.Saved);
        Assert.Null(saved.CatalogFoodSeedCode);
        Assert.Equal(200, saved.Calories);
    }

    [Fact]
    public async Task Ticked_foods_stay_while_she_searches_for_the_next_one()
    {
        var diary = new FakeDiary();
        using var vm = await OpenAsync(diary);
        vm.FoodSearchQuery = "honey";
        vm.ToggleQuickFoodSelectionCommand.Execute(vm.FoodSearchResults[0]);
        vm.FoodSearchQuery = "banana";

        Assert.Equal(1, vm.SelectedQuickFoodsCount);
        Assert.True(vm.FoodSearchResults[0].IsSelected);
        Assert.Equal("Honey", vm.FoodSearchResults[0].Name);
        Assert.Contains(vm.FoodSearchResults, food => food.Name == "Banana");
    }

    private static FoodLogViewModel Create(FakeDiary diary) =>
        new(diary, new RecipePortionUseCase(), new WaterQuickAddDefaults([250]));

    private static async Task<FoodLogViewModel> OpenAsync(FakeDiary diary)
    {
        var vm = Create(diary);
        await vm.OpenAddFoodAsync(MealType.Lunch);
        return vm;
    }

    private static LoggedFoodItemDto Entry(string name, MealType meal) =>
        new(Guid.NewGuid(), Guid.Empty, meal, name, 200, "g", 1, 150, 8, 20, 4, default, []);

    internal sealed class FakeDiary : INutritionDailyLogUseCase
    {
        private readonly ConcurrentQueue<TaskCompletionSource<IReadOnlyList<FastLookupFoodItemDto>>> _searches = new();

        public IReadOnlyList<LoggedFoodItemDto> Recent { get; init; } = [];
        public TaskCompletionSource? DayGate { get; init; }
        public TaskCompletionSource? RecentGate { get; init; }
        public List<LoggedFoodItemDto> Saved { get; } = [];
        public int SearchCalls { get; private set; }
        public int RecentCalls { get; private set; }
        public int PhaseCalls { get; private set; }

        public TaskCompletionSource<IReadOnlyList<FastLookupFoodItemDto>> NextSearch()
        {
            var search = new TaskCompletionSource<IReadOnlyList<FastLookupFoodItemDto>>();
            _searches.Enqueue(search);
            return search;
        }

        public async Task<DailyNutritionLogSnapshot> GetLogForDateAsync(DateOnly date, CancellationToken cancellationToken = default)
        {
            if (DayGate is not null) await DayGate.Task;
            return new DailyNutritionLogSnapshot(Guid.NewGuid(), date, 0, 2000, 100, 200, 50, 0, 0, 0, 0, null, default, default, Saved);
        }

        public async Task<IReadOnlyList<LoggedFoodItemDto>> GetRecentFoodsAsync(DateOnly date, CancellationToken cancellationToken = default)
        {
            RecentCalls++;
            if (RecentGate is not null) await RecentGate.Task;
            return Recent;
        }

        public Task<CyclePhase> GetPhaseForDateAsync(DateOnly date, CancellationToken cancellationToken = default)
        {
            PhaseCalls++;
            return Task.FromResult(default(CyclePhase));
        }

        public Task<IReadOnlyList<FastLookupFoodItemDto>> SearchLocalFoodsAsync(string query, int maxResults = 12,
            CancellationToken cancellationToken = default) => Search();
        public Task<IReadOnlyList<FastLookupFoodItemDto>> SearchOnlineFoodsAsync(string query, int maxResults = 12,
            CancellationToken cancellationToken = default) => Search();
        public GenericFoodSearchQueryValidationDto ValidateOnlineFoodSearchQuery(string? query) => new(true, query ?? string.Empty);

        private Task<IReadOnlyList<FastLookupFoodItemDto>> Search()
        {
            SearchCalls++;
            Assert.True(_searches.TryDequeue(out var search), "An unexpected online search was sent.");
            return search.Task;
        }

        public Task SaveFoodItemAsync(DateOnly date, LoggedFoodItemDto item, bool requireExisting = false,
            CancellationToken cancellationToken = default)
        {
            Saved.Add(item);
            return Task.CompletedTask;
        }

        public Task ReLogFoodAsync(DateOnly date, MealType mealType, QuickFoodItemSnapshot quickItem, LoggedFoodItemDto draft,
            CancellationToken cancellationToken = default) => SaveFoodItemAsync(date, draft, false, cancellationToken);

        public Task<IReadOnlyList<QuickFoodItemSnapshot>> GetRecentIngredientsAsync(DateOnly date, MealType? mealType,
            CancellationToken cancellationToken = default) => throw Unexpected();
        public Task<IReadOnlyList<QuickFoodItemSnapshot>> GetRecentAcceptedSuggestionsAsync(DateOnly date, MealType mealType,
            CyclePhase phase, CancellationToken cancellationToken = default) => throw Unexpected();
        public Task<LoggedFoodItemDto?> GetFoodItemAsync(Guid id, CancellationToken cancellationToken = default) => throw Unexpected();
        public Task BatchSaveFoodItemsAsync(DateOnly date, IReadOnlyList<LoggedFoodItemDto> items,
            CancellationToken cancellationToken = default) => throw Unexpected();
        public Task DeleteFoodItemAsync(Guid itemId, CancellationToken cancellationToken = default) => throw Unexpected();
        public Task<int> CopyPreviousMealAsync(DateOnly sourceDate, DateOnly targetDate, MealType mealType,
            CancellationToken cancellationToken = default) => throw Unexpected();
        public Task<int> CopyEntireDayAsync(DateOnly sourceDate, DateOnly targetDate,
            CancellationToken cancellationToken = default) => throw Unexpected();
        public Task UpdateWaterIntakeAsync(DateOnly date, int waterIntakeMl, CancellationToken cancellationToken = default) => throw Unexpected();
        public Task UpdateNotesAsync(DateOnly date, string? notes, CancellationToken cancellationToken = default) => throw Unexpected();

        private static InvalidOperationException Unexpected() => new("The add-food sheet called an unexpected operation.");
    }
}
