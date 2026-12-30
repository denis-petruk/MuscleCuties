using System.Windows.Input;
using MuscleCuties.Core.Models.Enums.Cycle;
using MuscleCuties.Core.Models.Enums.Nutrition;
using MuscleCuties.UI.Models.UI.Nutrition;
using MuscleCuties.UI.ViewModels.Nutrition;
using MuscleCuties.UseCases.Features.Caching;
using MuscleCuties.UseCases.Features.Nutrition.DailyLog;
using MuscleCuties.UseCases.Features.Nutrition.Overview.Contracts;
using MuscleCuties.UseCases.Features.Nutrition.Recipes;
using MuscleCuties.Core.Services.Auth;
using Xunit;

namespace MuscleCuties.Mobile.Contracts.Tests;

/// <summary>The diary's buttons follow a button's rules: it re-reads CanExecute only when the command says so. Whatever
/// happens to a load, the day and the buttons must end usable.</summary>
public sealed class DiaryStaysUsableTests
{
    private static readonly Guid Account = Guid.NewGuid();

    [Fact]
    public async Task The_buttons_are_never_disabled_while_the_day_loads_or_after_it_loaded()
    {
        var diary = new FakeDiary { Gate = new() };
        using var vm = Create(diary, new TestSnapshotCache());
        var buttons = Buttons(vm);

        var load = vm.InitializeAsync();
        var whileLoading = buttons.Select(button => button.IsEnabled).ToArray();
        diary.Gate.SetResult();
        await load;

        Assert.All(buttons, button => Assert.True(button.IsEnabled));
        Assert.DoesNotContain(false, whileLoading);
        AssertUsable(vm);
    }

    [Fact]
    public async Task A_second_opening_that_overtakes_the_first_still_shows_the_day()
    {
        var diary = new FakeDiary { Gate = new() };
        using var vm = Create(diary, new TestSnapshotCache());
        var first = vm.InitializeAsync();
        vm.Deactivate();
        var second = vm.InitializeAsync();
        diary.Gate.SetResult();
        await Task.WhenAll(first, second);

        AssertUsable(vm);
        Assert.NotEmpty(vm.VisibleMealSections);
    }

    [Fact]
    public async Task A_failed_first_load_offers_retry_and_recovers()
    {
        var diary = new FakeDiary { Failure = new HttpRequestException("Synthetic offline") };
        using var vm = Create(diary, new TestSnapshotCache());
        var buttons = Buttons(vm);
        await vm.InitializeAsync();
        Assert.True(vm.IsLoadError);
        Assert.False(vm.IsLoading);

        diary.Failure = null;
        await vm.RetryLoadCommand.ExecuteAsync(null);

        AssertUsable(vm);
        Assert.All(buttons, button => Assert.True(button.IsEnabled));
    }

    [Fact]
    public async Task A_wiped_cache_during_the_load_does_not_leave_the_day_waiting_for_ever()
    {
        var cache = new TestSnapshotCache();
        var diary = new FakeDiary { Gate = new() };
        using var vm = Create(diary, cache);
        var load = vm.InitializeAsync();
        cache.SnapshotGeneration++;
        diary.Gate.SetResult();
        await load;

        Assert.False(vm.IsLoading);
        Assert.True(!vm.IsDayPending || vm.IsLoadError);
    }

    [Fact]
    public async Task The_first_state_is_loading_and_blank_never_an_error_or_a_dash()
    {
        var diary = new FakeDiary { Gate = new() };
        using var vm = Create(diary, new TestSnapshotCache());
        AssertBlank(vm);

        var load = vm.InitializeAsync();
        AssertBlank(vm);
        diary.Gate.SetResult();
        await load;

        Assert.Contains("62", vm.ProteinSummaryText);
        Assert.Contains("Nutrition_Bloom_MacrosSummaryFormat", vm.DiaryMacrosAccessibilityText);
    }

    [Fact]
    public async Task Another_date_keeps_the_cards_in_place_with_blank_figures()
    {
        var diary = new FakeDiary();
        using var vm = Create(diary, new TestSnapshotCache());
        await vm.InitializeAsync();
        var cards = vm.VisibleMealSections.ToArray();

        diary.Gate = new();
        var load = vm.SelectDateCommand.ExecuteAsync(vm.DateStripDays.First(day => day.Date != vm.SelectedDate));

        AssertBlank(vm);
        Assert.Equal(cards, vm.VisibleMealSections);
        Assert.All(cards, card => Assert.Empty(card.Items));
        Assert.NotEmpty(vm.MealRows);
        Assert.All(vm.MealRows, row => Assert.True(row.Entry is null && string.IsNullOrWhiteSpace(row.Title + row.DetailText)));
        Assert.All(cards, card => Assert.DoesNotContain(card.CaloriesText, char.IsDigit));
        diary.Gate.SetResult();
        await load;
        AssertUsable(vm);
    }

    [Fact]
    public async Task The_diary_starts_from_the_day_Nutrition_had_loaded_and_then_shows_its_own()
    {
        var diary = new FakeDiary { Gate = new() };
        using var vm = Create(diary, new TestSnapshotCache(), Loaded(Account, DateOnly.FromDateTime(DateTime.Today)));

        Assert.False(vm.IsDayPending);
        Assert.Contains("640", vm.CaloriesSummaryText);
        var row = Assert.Single(vm.VisibleMealSections.SelectMany(section => section.Items));
        Assert.Empty(row.AmountText);
        vm.NotesText = "typed early";
        Assert.False(vm.CanSaveNotes);

        var load = vm.InitializeAsync();
        Assert.Contains("640", vm.CaloriesSummaryText);
        diary.Gate.SetResult();
        await load;

        AssertUsable(vm);
        Assert.Contains("665", vm.CaloriesSummaryText);
        Assert.All(vm.VisibleMealSections.SelectMany(section => section.Items), item => Assert.NotEmpty(item.AmountText));
    }

    [Fact]
    public async Task A_loaded_day_of_another_account_date_or_session_is_not_used()
    {
        var today = DateOnly.FromDateTime(DateTime.Today);
        using var otherDate = Create(new FakeDiary(), new TestSnapshotCache(), Loaded(Account, today.AddDays(-1)));
        AssertBlank(otherDate);

        var session = new AccountSessionGate();
        var switched = Loaded(Account, today, session);
        session.MarkChanged();
        using var otherSession = Create(new FakeDiary(), new TestSnapshotCache(), switched);
        AssertBlank(otherSession);

        var cleared = Loaded(Account, today);
        cleared.Clear();
        Assert.Null(cleared.Find(today));

        var diary = new FakeDiary { Gate = new() };
        using var otherAccount = Create(diary, new TestSnapshotCache(), Loaded(Guid.NewGuid(), today));
        var load = otherAccount.InitializeAsync();
        AssertBlank(otherAccount);
        diary.Gate.SetResult();
        await load;
        AssertUsable(otherAccount);
    }

    [Fact]
    public async Task A_failed_answer_after_Nutritions_day_offers_retry()
    {
        var diary = new FakeDiary { Failure = new HttpRequestException("Synthetic offline") };
        using var vm = Create(diary, new TestSnapshotCache(), Loaded(Account, DateOnly.FromDateTime(DateTime.Today)));

        await vm.InitializeAsync();

        Assert.True(vm.IsLoadError);
        Assert.Empty(vm.VisibleMealSections);
    }

    [Fact]
    public void A_planned_dish_is_named_in_the_app_language_in_the_row_and_on_the_card()
    {
        var dish = MuscleCuties.Core.Domain.Nutrition.Planning.MealPlanCatalog.Embedded.Recipes[0];
        var culture = System.Globalization.CultureInfo.CurrentUICulture;
        try
        {
            System.Globalization.CultureInfo.CurrentUICulture = new("ru-RU");
            var entry = new FoodLogEntry(Guid.NewGuid(), Guid.Empty, MealType.Lunch, dish.Name, 0, "", 1, 400, 20, 30, 10, default)
                { LoggedMealId = 7 };
            var card = new MealSectionUiGroup(MealType.Lunch, "Lunch");
            card.Items.Add(entry);
            card.RefreshSummary();

            Assert.Equal(LoggedMealName.Display(dish.Name), entry.DisplayName);
            Assert.NotEqual(dish.Name, entry.DisplayName);
            Assert.Equal(entry.DisplayName, card.CardName);
            Assert.Equal("My own soup", (entry with { Name = "My own soup" }).DisplayName);
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentUICulture = culture;
        }
    }

    private static void AssertBlank(FoodLogViewModel vm)
    {
        Assert.False(vm.IsLoadError);
        foreach (var text in new[] { vm.CaloriesSummaryText, vm.ProteinSummaryText, vm.CarbsSummaryText, vm.FatSummaryText })
            Assert.True(string.IsNullOrWhiteSpace(text) && text.Length > 0, text);
        Assert.Equal("Dashboard_Shared_LoadingYourData", vm.DiaryMacrosAccessibilityText);
        Assert.Equal(0d, vm.ProteinProgressRatio);
    }

    private static LoadedNutritionDay Loaded(Guid account, DateOnly date, AccountSessionGate? session = null)
    {
        var loaded = new LoadedNutritionDay(session);
        loaded.Set(account, date, new NutritionOverviewResponse(new NutritionTargetMacrosDto(2000, 100, 200, 50),
            new NutritionConsumedMacrosDto(640, 60, 80, 13), "Unknown", string.Empty, string.Empty, string.Empty,
            [new MealSummaryDto(Guid.NewGuid(), 0, "8:15 AM", "Breakfast", "Oats", "", "", "", "", 640, 60, 80, 13, [], [])], [], "Savoury"));
        return loaded;
    }

    private static void AssertUsable(FoodLogViewModel vm)
    {
        Assert.False(vm.IsLoading);
        Assert.False(vm.IsLoadError);
        Assert.False(vm.IsDayPending);
        Assert.Equal(2, vm.VisibleMealSections.Sum(section => section.Items.Count));
        Assert.Equal(2, vm.MealRows.Count);
        Assert.All(vm.MealRows, row => Assert.False(string.IsNullOrWhiteSpace(row.Title) || string.IsNullOrWhiteSpace(row.DetailText)));
        Assert.False(vm.HasNoMeals);
    }

    private static Button[] Buttons(FoodLogViewModel vm) =>
    [
        new(vm.OpenAddFoodCommand, MealType.Lunch), new(vm.OpenBreakdownCommand, null), new(vm.CopyYesterdayDiaryCommand, null)
    ];

    private static FoodLogViewModel Create(FakeDiary diary, ILocalCacheService cache, LoadedNutritionDay? loadedDay = null) =>
        new(diary, new RecipePortionUseCase(), new WaterQuickAddDefaults([250]), snapshotCache: cache,
            accountIdProvider: _ => Task.FromResult<Guid?>(Account), loadedDay: loadedDay);

    /// <summary>Enabled state as a MAUI button keeps it.</summary>
    private sealed class Button
    {
        public Button(ICommand command, object? parameter)
        {
            IsEnabled = command.CanExecute(parameter);
            command.CanExecuteChanged += (_, _) => IsEnabled = command.CanExecute(parameter);
        }

        public bool IsEnabled { get; private set; }
    }

    private sealed class FakeDiary : INutritionDailyLogUseCase
    {
        public TaskCompletionSource? Gate { get; set; }
        public Exception? Failure { get; set; }

        public async Task<DailyNutritionLogSnapshot> GetLogForDateAsync(DateOnly date, CancellationToken cancellationToken = default)
        {
            if (Gate is not null) await Gate.Task;
            if (Failure is not null) throw Failure;
            return new DailyNutritionLogSnapshot(Guid.NewGuid(), date, 0, 2000, 100, 200, 50, 665, 62, 80, 13, null, default, default,
                [Entry("Chicken breast"), Entry("Oats")]);
        }

        private static LoggedFoodItemDto Entry(string name) =>
            new(Guid.NewGuid(), Guid.Empty, MealType.Breakfast, name, 100, "g", 1, 120, 22, 0, 2, default, []);

        public Task<IReadOnlyList<LoggedFoodItemDto>> GetRecentFoodsAsync(DateOnly date, CancellationToken cancellationToken = default) => throw Unexpected();
        public Task<CyclePhase> GetPhaseForDateAsync(DateOnly date, CancellationToken cancellationToken = default) => throw Unexpected();
        public Task<IReadOnlyList<FastLookupFoodItemDto>> SearchLocalFoodsAsync(string query, int maxResults = 12, CancellationToken cancellationToken = default) => throw Unexpected();
        public Task<IReadOnlyList<FastLookupFoodItemDto>> SearchOnlineFoodsAsync(string query, int maxResults = 12, CancellationToken cancellationToken = default) => throw Unexpected();
        public GenericFoodSearchQueryValidationDto ValidateOnlineFoodSearchQuery(string? query) => throw Unexpected();
        public Task SaveFoodItemAsync(DateOnly date, LoggedFoodItemDto item, bool requireExisting = false, CancellationToken cancellationToken = default) => throw Unexpected();
        public Task ReLogFoodAsync(DateOnly date, MealType mealType, QuickFoodItemSnapshot quickItem, LoggedFoodItemDto draft, CancellationToken cancellationToken = default) => throw Unexpected();
        public Task<IReadOnlyList<QuickFoodItemSnapshot>> GetRecentIngredientsAsync(DateOnly date, MealType? mealType, CancellationToken cancellationToken = default) => throw Unexpected();
        public Task<IReadOnlyList<QuickFoodItemSnapshot>> GetRecentAcceptedSuggestionsAsync(DateOnly date, MealType mealType, CyclePhase phase, CancellationToken cancellationToken = default) => throw Unexpected();
        public Task<LoggedFoodItemDto?> GetFoodItemAsync(Guid id, CancellationToken cancellationToken = default) => throw Unexpected();
        public Task BatchSaveFoodItemsAsync(DateOnly date, IReadOnlyList<LoggedFoodItemDto> items, CancellationToken cancellationToken = default) => throw Unexpected();
        public Task DeleteFoodItemAsync(Guid itemId, CancellationToken cancellationToken = default) => throw Unexpected();
        public Task<int> CopyPreviousMealAsync(DateOnly sourceDate, DateOnly targetDate, MealType mealType, CancellationToken cancellationToken = default) => throw Unexpected();
        public Task<int> CopyEntireDayAsync(DateOnly sourceDate, DateOnly targetDate, CancellationToken cancellationToken = default) => throw Unexpected();
        public Task UpdateWaterIntakeAsync(DateOnly date, int waterIntakeMl, CancellationToken cancellationToken = default) => throw Unexpected();
        public Task UpdateNotesAsync(DateOnly date, string? notes, CancellationToken cancellationToken = default) => throw Unexpected();

        private static InvalidOperationException Unexpected() => new("The diary called an unexpected operation.");
    }
}
