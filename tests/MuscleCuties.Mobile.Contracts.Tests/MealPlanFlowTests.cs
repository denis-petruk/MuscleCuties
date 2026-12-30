using MuscleCuties.UI.Models.UI.Nutrition;
using MuscleCuties.UI.ViewModels.Nutrition;
using MuscleCuties.UseCases.Features.Nutrition.CatalogSearch;
using MuscleCuties.UseCases.Features.Nutrition.CatalogSearch.Contracts;
using MuscleCuties.UseCases.Features.Nutrition.Overview;
using MuscleCuties.UseCases.Features.Nutrition.Overview.Contracts;
using MuscleCuties.UseCases.Features.Nutrition.Recipes;
using Xunit;
using MealType = MuscleCuties.Core.Models.Enums.Nutrition.MealType;

namespace MuscleCuties.Mobile.Contracts.Tests
{
    public sealed class MealPlanFlowTests
    {
        private static readonly Guid AccountId = Guid.Parse("0b0c7a52-6a0f-4f1c-8a51-3f0f1f0f7a11");
        private static readonly DateOnly Today = DateOnly.FromDateTime(DateTime.Today);

        [Fact]
        public async Task TheNutritionDayFillsThePlanWithoutOpeningASheet()
        {
            var server = new FakeServer();
            var cache = new TestSnapshotCache();
            using var vm = await LoadedAsync(server, cache);

            Assert.Equal([MealType.Breakfast, MealType.Lunch, MealType.Dinner, MealType.Snack], vm.DayPlanMeals.Select(item => item.MealType));
            Assert.All(vm.DayPlanMeals, item => Assert.True(item.CanLog));
            Assert.False(vm.IsSuggestionModalVisible);
            Assert.False(vm.HasDayPlanError);
        }

        [Fact]
        public async Task ASavedPlanShowsWhileTheServerIsStillAnswering()
        {
            var cache = new TestSnapshotCache();
            using (await LoadedAsync(new FakeServer(), cache)) { }
            var server = new FakeServer { PlanGate = new TaskCompletionSource() };
            using var vm = CreateViewModel(server, cache);

            _ = vm.LoadDataCommand.ExecuteAsync(null);
            await WaitUntilAsync(() => vm.DayPlanMeals.Any(item => item.HasSuggestion));

            vm.StartDayPlanCommand.Execute(null);
            Assert.True(vm.IsDaySheetVisible);
            Assert.NotEmpty(vm.DayNutrientRows);
            Assert.False(vm.IsLoadingSuggestions);
            Assert.All(vm.DayPlanMeals, item => Assert.True(item.HasSuggestion));
        }

        [Fact]
        public async Task WithoutACopyTheFourSlotsStandWithoutACover()
        {
            var server = new FakeServer { PlanGate = new TaskCompletionSource() };
            using var vm = CreateViewModel(server, new TestSnapshotCache());

            _ = vm.LoadDataCommand.ExecuteAsync(null);
            await WaitUntilAsync(() => vm.DayPlanMeals.Count == 4);

            Assert.All(vm.DayPlanMeals, item => Assert.True(item.IsPending));
            Assert.All(vm.DayPlanMeals, item => Assert.False(item.CanLog || item.CanRefresh));
            Assert.False(vm.IsLoadingSuggestions);

            server.PlanGate.SetResult();
            await WaitUntilAsync(() => vm.DayPlanMeals.All(item => item.HasSuggestion));
        }

        [Fact]
        public async Task ThePlanOfAnotherAccountOrDayIsNotShown()
        {
            var cache = new TestSnapshotCache();
            var plan = DayPlanSnapshot.Merge(null, FakeServer.FirstPlan());
            cache.SeedScreen(AccountId, "meal-plan-savoury", Today.AddDays(-1), plan);
            var server = new FakeServer { PlanGate = new TaskCompletionSource() };
            using var vm = CreateViewModel(server, cache);
            _ = vm.LoadDataCommand.ExecuteAsync(null);
            await WaitUntilAsync(() => vm.DayPlanMeals.Count == 4);
            Assert.All(vm.DayPlanMeals, item => Assert.False(item.HasSuggestion));

            var otherCache = new TestSnapshotCache();
            otherCache.SeedScreen(Guid.NewGuid(), "meal-plan-savoury", Today, plan);
            using var other = CreateViewModel(new FakeServer { PlanGate = new TaskCompletionSource() }, otherCache);
            _ = other.LoadDataCommand.ExecuteAsync(null);
            await WaitUntilAsync(() => other.DayPlanMeals.Count == 4);
            Assert.All(other.DayPlanMeals, item => Assert.False(item.HasSuggestion));
        }

        [Fact]
        public async Task AFailedPlanSaysSoAndCanBeLoadedAgain()
        {
            var server = new FakeServer { FailPlan = true };
            using var vm = CreateViewModel(server, new TestSnapshotCache());
            await vm.LoadDataCommand.ExecuteAsync(null);
            await WaitUntilAsync(() => vm.HasDayPlanError);

            server.FailPlan = false;
            await vm.LoadDayPlanCommand.ExecuteAsync(null);

            Assert.False(vm.HasDayPlanError);
            Assert.All(vm.DayPlanMeals, item => Assert.True(item.HasSuggestion));
        }

        [Fact]
        public async Task AnotherDishSendsEveryRefusedDishAndNeverRepeatsUntilAllWereSeen()
        {
            var server = new FakeServer();
            using var vm = await LoadedAsync(server, new TestSnapshotCache());

            var seen = new List<string> { Dish(vm, MealType.Lunch) };
            for (var press = 0; press < FakeServer.DishesPerSlot - 1; press++)
            {
                await AnotherAsync(vm, server, MealType.Lunch);
                Assert.DoesNotContain(Dish(vm, MealType.Lunch), seen);
                Assert.Equal(seen, server.RequestBehind(Dish(vm, MealType.Lunch)).RefusedRecipeIds);
                seen.Add(Dish(vm, MealType.Lunch));
            }

            await AnotherAsync(vm, server, MealType.Lunch);
            Assert.Equal(seen[0], Dish(vm, MealType.Lunch));
            await AnotherAsync(vm, server, MealType.Lunch);
            Assert.Equal([seen[0]], server.RequestBehind(Dish(vm, MealType.Lunch)).RefusedRecipeIds);
            Assert.Equal(seen[1], Dish(vm, MealType.Lunch));
        }

        [Fact]
        public async Task DinnerIsPlannedAroundTheLunchOnScreen()
        {
            var server = new FakeServer();
            using var vm = await LoadedAsync(server, new TestSnapshotCache());

            await AnotherAsync(vm, server, MealType.Lunch);
            var lunch = Dish(vm, MealType.Lunch);
            await AnotherAsync(vm, server, MealType.Dinner);

            var request = server.RequestBehind(Dish(vm, MealType.Dinner));
            Assert.Equal(3, request.OtherMeals!.Count);
            var sent = request.OtherMeals.Single(meal => meal.MealType == "Lunch");
            Assert.Equal(lunch, sent.RecipeId);
            Assert.Equal([new PlannedPortionDto(12, 150f), new PlannedPortionDto(13, 80f)], sent.Ingredients);
            Assert.Equal([new PlannedSidePortionDto("side-milk", 99, 250f)], sent.Sides!);
        }

        [Fact]
        public async Task TheAnswerUpdatesTheDayOnEveryCard()
        {
            var server = new FakeServer();
            using var vm = await LoadedAsync(server, new TestSnapshotCache());
            var before = (vm.DayMenuTruthText, vm.DayMenuTotalText, vm.DayNutrientRows);
            var snack = vm.DayPlanMeals.Single(item => item.MealType == MealType.Snack);

            await AnotherAsync(vm, server, MealType.Lunch);

            Assert.NotEqual(before.DayMenuTruthText, vm.DayMenuTruthText);
            Assert.NotEqual(before.DayMenuTotalText, vm.DayMenuTotalText);
            Assert.NotEqual(before.DayNutrientRows, vm.DayNutrientRows);
            Assert.All(vm.DayPlanMeals, item => Assert.Equal(1990f, item.DailyCaloriesTarget));
            Assert.Same(snack.Suggestion, vm.DayPlanMeals.Single(item => item.MealType == MealType.Snack).Suggestion);
        }

        [Fact]
        public async Task ASilentRefreshKeepsTheDishSheChose()
        {
            var server = new FakeServer();
            using var vm = await LoadedAsync(server, new TestSnapshotCache());
            await AnotherAsync(vm, server, MealType.Lunch);
            var chosen = Dish(vm, MealType.Lunch);
            var coverage = vm.DayMenuTruthText;

            await vm.LoadDayPlanCommand.ExecuteAsync(null);

            Assert.Equal(chosen, Dish(vm, MealType.Lunch));
            Assert.Equal(coverage, vm.DayMenuTruthText);
        }

        [Fact]
        public async Task AFailedReplacementKeepsTheDishAndSaysSo()
        {
            var server = new FakeServer { FailRefresh = true };
            using var vm = await LoadedAsync(server, new TestSnapshotCache());
            var dish = Dish(vm, MealType.Lunch);

            vm.RefreshDayMealCommand.Execute(Card(vm, MealType.Lunch));
            await WaitUntilAsync(() => Card(vm, MealType.Lunch).HasNote);

            Assert.Equal(dish, Dish(vm, MealType.Lunch));
            Assert.Equal("Ui_Nutrition_Error_RefreshMeal", Card(vm, MealType.Lunch).NoteText);
            Assert.True(Card(vm, MealType.Lunch).CanRefresh);
        }

        [Fact]
        public async Task ThePreparedDishAppearsWithTheTapAndTheNextOnesFollowTheNewScreen()
        {
            var server = new FakeServer();
            using var vm = await LoadedAsync(server, new TestSnapshotCache());
            await WaitUntilAsync(() => server.Requests.Count == 4);
            server.RefreshGate = new TaskCompletionSource();

            vm.RefreshDayMealCommand.Execute(Card(vm, MealType.Lunch));

            // The server is held, so the dish can only be the prepared one.
            Assert.Equal("lunch-1", Dish(vm, MealType.Lunch));
            Assert.True(Card(vm, MealType.Lunch).CanRefresh);
            server.RefreshGate.SetResult();
            await WaitUntilAsync(() => server.Requests.Count == 8);
            Assert.All(server.Requests.Skip(4).Where(request => request.MealType != "Lunch"), request =>
                Assert.Equal("lunch-1", request.OtherMeals!.Single(meal => meal.MealType == "Lunch").RecipeId));
        }

        [Fact]
        public async Task ATapDuringThePreparationWaitsForItAndAsksOnce()
        {
            var server = new FakeServer { RefreshGate = new TaskCompletionSource() };
            using var vm = await LoadedAsync(server, new TestSnapshotCache());
            await WaitUntilAsync(() => server.Requests.Count == 1);

            vm.RefreshDayMealCommand.Execute(Card(vm, MealType.Breakfast));
            Assert.Single(server.Requests);
            Assert.False(Card(vm, MealType.Breakfast).CanRefresh);

            server.RefreshGate.SetResult();
            await WaitUntilAsync(() => Dish(vm, MealType.Breakfast) == "breakfast-1" && Card(vm, MealType.Breakfast).CanRefresh);
        }

        [Fact]
        public async Task AFailedPreparationIsSilentAndTheTapAsksAgain()
        {
            var server = new FakeServer { FailRefresh = true };
            using var vm = await LoadedAsync(server, new TestSnapshotCache());
            Assert.All(vm.DayPlanMeals, item => Assert.False(item.HasNote));

            server.FailRefresh = false;
            await AnotherAsync(vm, server, MealType.Dinner);

            Assert.Equal("dinner-1", Dish(vm, MealType.Dinner));
        }

        [Fact]
        public async Task FoodFromOutsideThePlanCountsInTheDayOnScreen()
        {
            var server = new FakeServer();
            using var vm = await LoadedAsync(server, new TestSnapshotCache());
            var before = vm.DayMenuTotalText;
            server.EatenLunch = FakeServer.Item("Lunch", 0).Suggestion! with
            {
                Calories = 900f, Micronutrients = [new DailyMicronutrientDto("Minerals", "Iron", "mg", 9, 18)]
            };

            await vm.LoadDayPlanCommand.ExecuteAsync(null);

            Assert.True(Card(vm, MealType.Lunch).IsAlreadyLogged);
            Assert.NotEqual(string.Empty, vm.DayMenuTotalText);
            Assert.NotEqual(before, vm.DayMenuTotalText);
            var plan = DayPlanSnapshot.Merge(null, await server.GetDayMealPlanAsync("Savoury"));
            // Three planned dishes with 3 mg each and the 9 mg she ate, of 18 mg.
            Assert.All(plan.Items, item => Assert.Equal(1f, item.MinimumMicronutrientRatio, 0.001f));
            Assert.All(plan.Items, item => Assert.True(item.DayMeetsMicronutrientFloor));

            server.EatenLunch = null;
            var reopened = DayPlanSnapshot.Merge(plan, await server.GetDayMealPlanAsync("Savoury"));
            Assert.Equal(12f / 18f, reopened.Items[0].MinimumMicronutrientRatio, 0.001f);
        }

        [Fact]
        public async Task ASmallExtraKeepsTheDishAndTheReloadCarriesHerChoice()
        {
            var server = new FakeServer { IsFitting = true };
            using var vm = await LoadedAsync(server, new TestSnapshotCache());
            await AnotherAsync(vm, server, MealType.Dinner);
            var totals = vm.DayMenuTotalText;
            var dinner = Card(vm, MealType.Dinner).Suggestion;
            server.Extra = new LoggedSlotDto(120f, 22f, 0f, 3f, [new DailyMicronutrientDto("Minerals", "Iron", "mg", 1, 18)]);

            await vm.LoadDayPlanCommand.ExecuteAsync(null);

            var sent = server.Screens[^1];
            Assert.Equal("dinner-1", Assert.Single(sent.Picked).RecipeId);
            Assert.Equal(4, sent.Shown.Count);
            Assert.Equal("first-Dinner", sent.FirstDishes["Dinner"]);
            Assert.True(Card(vm, MealType.Breakfast).CanLog);
            // The server's fitted dish is shown, the untouched card stays as it was, and the extra is in the total.
            Assert.Equal("breakfast-2", Dish(vm, MealType.Breakfast));
            Assert.Same(dinner, Card(vm, MealType.Dinner).Suggestion);
            Assert.NotEqual(totals, vm.DayMenuTotalText);

            server.Extra = null;
            await vm.LoadDayPlanCommand.ExecuteAsync(null);
            Assert.Equal("breakfast-0", Dish(vm, MealType.Breakfast));
            Assert.Equal("dinner-1", Dish(vm, MealType.Dinner));
        }

        [Fact]
        public void AnotherFirstPlanDropsHerChoices()
        {
            var shown = DayPlanSnapshot.Merge(null, FakeServer.FirstPlan().Select(item => item with { FirstDish = "a" }).ToList())
                .WithReplacement(FakeServer.Item("Lunch", 1));
            Assert.Single(shown.Screen().Picked);

            var merged = DayPlanSnapshot.Merge(shown, FakeServer.FirstPlan().Select(item => item with { FirstDish = "b" }).ToList());

            Assert.Empty(merged.Screen().Picked);
            Assert.Equal("lunch-0", merged.Items.Single(item => item.MealType == "Lunch").Suggestion!.RecipeId);
        }

        [Fact]
        public async Task OneTapLogsTheDishWithItsSidesAndShowsItBeforeTheServerAnswers()
        {
            var server = new FakeServer { LogGate = new TaskCompletionSource() };
            using var vm = await LoadedAsync(server, new TestSnapshotCache());
            var card = Card(vm, MealType.Lunch);

            var save = vm.LogPlannedMealCommand.ExecuteAsync(card);

            Assert.False(save.IsCompleted);
            Assert.True(Card(vm, MealType.Lunch).IsAlreadyLogged);
            Assert.False(Card(vm, MealType.Lunch).CanLog);
            Assert.Equal(card.Suggestion!.Macros.Calories, vm.ConsumedCalories, 0.5f);
            Assert.Single(vm.Meals);

            server.LogGate.SetResult();
            await save;

            var request = Assert.Single(server.Logs);
            Assert.NotNull(request.RequestId);
            Assert.Equal([12, 13, 99], request.Ingredients.Select(food => food.FoodItemId));
            Assert.Equal(card.Suggestion.Macros.Calories, request.Ingredients.Sum(food => food.Calories * food.Grams / 100f), 0.5f);
            Assert.True(Card(vm, MealType.Lunch).CanUndoLog);
            Assert.Single(vm.Meals);
        }

        [Fact]
        public async Task UndoRemovesTheWholeMealAndOpensTheSlot()
        {
            var server = new FakeServer();
            using var vm = await LoadedAsync(server, new TestSnapshotCache());
            var dish = Dish(vm, MealType.Lunch);
            await vm.LogPlannedMealCommand.ExecuteAsync(Card(vm, MealType.Lunch));

            await vm.UndoPlannedMealCommand.ExecuteAsync(Card(vm, MealType.Lunch));

            Assert.Equal(server.Logs[0].RequestId, Assert.Single(server.Deleted));
            Assert.True(Card(vm, MealType.Lunch).CanLog);
            Assert.Equal(dish, Dish(vm, MealType.Lunch));
            Assert.Empty(vm.Meals);
            Assert.Equal(0f, vm.ConsumedCalories);
        }

        [Fact]
        public async Task AFailedUndoKeepsTheMealAndSaysSo()
        {
            var server = new FakeServer();
            using var vm = await LoadedAsync(server, new TestSnapshotCache());
            await vm.LogPlannedMealCommand.ExecuteAsync(Card(vm, MealType.Lunch));
            server.FailDelete = true;

            await vm.UndoPlannedMealCommand.ExecuteAsync(Card(vm, MealType.Lunch));

            Assert.True(Card(vm, MealType.Lunch).CanUndoLog);
            Assert.Equal("Nutrition_DayPlan_UndoFailed", Card(vm, MealType.Lunch).NoteText);
            Assert.Single(vm.Meals);
        }

        [Fact]
        public async Task AFailedSavePutsThePlanBackAndTheRetryUsesTheSameId()
        {
            var server = new FakeServer { FailLog = true };
            using var vm = await LoadedAsync(server, new TestSnapshotCache());

            await vm.LogPlannedMealCommand.ExecuteAsync(Card(vm, MealType.Lunch));

            Assert.True(Card(vm, MealType.Lunch).CanLog);
            AssertUnsavedRow(vm, MealType.Lunch);
            Assert.Empty(vm.Meals);
            Assert.Equal(0f, vm.ConsumedCalories);

            server.FailLog = false;
            await vm.LogPlannedMealCommand.ExecuteAsync(Card(vm, MealType.Lunch));

            Assert.Equal(server.Logs[0].RequestId, server.Logs[1].RequestId);
            Assert.True(Card(vm, MealType.Lunch).CanUndoLog);
            Assert.False(Card(vm, MealType.Lunch).HasNote);
        }

        [Fact]
        public async Task ALostSaveIsRemovedBeforeAnotherDishIsStored()
        {
            // The first save arrives, its answer and the reload do not.
            var server = new FakeServer { FailLog = true, StoreBeforeFailing = true };
            using var vm = await LoadedAsync(server, new TestSnapshotCache());
            server.FailDay = server.FailPlan = true;
            await vm.LogPlannedMealCommand.ExecuteAsync(Card(vm, MealType.Lunch));
            Assert.True(Card(vm, MealType.Lunch).CanLog);

            await AnotherAsync(vm, server, MealType.Lunch);
            var dish = Dish(vm, MealType.Lunch);
            server.FailDelete = true;
            await vm.LogPlannedMealCommand.ExecuteAsync(Card(vm, MealType.Lunch));
            Assert.Single(server.Logs);
            AssertUnsavedRow(vm, MealType.Lunch);

            server.FailDelete = server.FailLog = server.FailDay = server.FailPlan = false;
            await vm.LogPlannedMealCommand.ExecuteAsync(Card(vm, MealType.Lunch));

            Assert.Contains(server.Logs[0].RequestId!.Value, server.Deleted);
            Assert.NotEqual(server.Logs[0].RequestId, server.Logs[^1].RequestId);
            Assert.Equal(dish, Dish(vm, MealType.Lunch));
            Assert.Equal(server.Logs[^1].RequestId, Assert.Single(vm.Meals).HistoryId);
            Assert.True(Card(vm, MealType.Lunch).CanUndoLog);
        }

        [Fact]
        public async Task ANewDietDropsEveryPlannedDishAtOnceAndForGoodWithoutAConnection()
        {
            var cache = new TestSnapshotCache();
            var server = new FakeServer();
            using (var vm = await LoadedAsync(server, cache))
            {
                await vm.LogPlannedMealCommand.ExecuteAsync(Card(vm, MealType.Breakfast));
                vm.StartSuggestedMealCommand.Execute(null);
                await WaitUntilAsync(() => vm.HasMealSuggestions && !vm.IsLoadingSuggestions);
                vm.CloseSuggestionModalCommand.Execute(null);
                server.FailDay = server.FailPlan = server.FailRefresh = server.FailIdeas = true;

                vm.ApplySavedNutritionSettings("Vegan");
                AssertNoOldDish(vm);
                vm.Invalidate();
                await vm.LoadDataCommand.ExecuteAsync(null);
                await vm.LoadDayPlanCommand.ExecuteAsync(null);
                AssertNoOldDish(vm);
                Assert.True(vm.HasDayPlanError);
            }

            using var restarted = CreateViewModel(server, cache);
            await restarted.LoadDataCommand.ExecuteAsync(null);
            await WaitUntilAsync(() => restarted.HasDayPlanError);
            AssertNoOldDish(restarted);
            restarted.StartSuggestedMealCommand.Execute(null);
            await WaitUntilAsync(() => !restarted.IsLoadingSuggestions);
            Assert.False(restarted.HasMealSuggestions);
            restarted.CloseSuggestionModalCommand.Execute(null);

            server.DietaryTags = "Vegan";
            server.FailDay = server.FailPlan = server.FailRefresh = server.FailIdeas = false;
            await restarted.LoadDayPlanCommand.ExecuteAsync(null);
            Assert.True(Card(restarted, MealType.Lunch).CanLog);
            // What she already ate can still be taken out, and its slot then gets a dish for the new diet only.
            Assert.True(Card(restarted, MealType.Breakfast).CanUndoLog);
        }

        private static void AssertNoOldDish(NutritionViewModel vm)
        {
            Assert.Equal(4, vm.DayPlanMeals.Count);
            Assert.All(vm.DayPlanMeals.Where(item => item.MealType != MealType.Breakfast),
                item => Assert.True(item is { IsPending: true, HasSuggestion: false, CanLog: false, CanRefresh: false }));
            Assert.False(vm.HasMealSuggestions);
            Assert.Null(vm.SelectedMealDetail);
        }

        [Fact]
        public async Task ADishAskedForBeforeTheDietChangedIsNotShownAfterIt()
        {
            var server = new FakeServer();
            using var vm = await LoadedAsync(server, new TestSnapshotCache());
            await AnotherAsync(vm, server, MealType.Lunch);
            await WaitUntilAsync(() => server.Requests.Count >= 5);
            server.RefreshGate = new TaskCompletionSource();
            await AnotherAsync(vm, server, MealType.Lunch);
            vm.RefreshDayMealCommand.Execute(Card(vm, MealType.Lunch));

            vm.ApplySavedNutritionSettings("Vegan");
            server.RefreshGate.SetResult();
            await Task.Delay(50);

            AssertNoOldDish(vm);
            Assert.False(Card(vm, MealType.Lunch).HasSuggestion);
        }

        [Fact]
        public async Task ADietChangedElsewhereReplacesTheOpenDishes()
        {
            var server = new FakeServer();
            using var vm = await LoadedAsync(server, new TestSnapshotCache());
            await AnotherAsync(vm, server, MealType.Lunch);
            var old = Dish(vm, MealType.Lunch);

            server.DietaryTags = "Vegan";
            vm.Invalidate();
            await vm.LoadDataCommand.ExecuteAsync(null);

            await WaitUntilAsync(() => vm.DayPlanMeals.All(item => item.HasSuggestion) && Dish(vm, MealType.Lunch) != old);
            Assert.Equal("lunch-0", Dish(vm, MealType.Lunch));
        }

        [Fact]
        public async Task NewTargetsThatArriveWhileThePlanIsBeingSavedStillFillTheMenu()
        {
            var server = new FakeServer();
            var cache = new TestSnapshotCache();
            using var vm = await LoadedAsync(server, cache);
            server.Calories = 2200f;
            server.PlanGate = new TaskCompletionSource();
            server.DayGate = new TaskCompletionSource();
            vm.ApplySavedNutritionSettings("");
            vm.Invalidate();
            var load = vm.LoadDataCommand.ExecuteAsync(null);
            await WaitUntilAsync(() => server.WaitingDays == 1);

            cache.PlanSaveGate = new TaskCompletionSource();
            server.PlanGate.SetResult();
            await WaitUntilAsync(() => cache.WaitingPlanSaves == 1);
            server.DayGate.SetResult();
            await load;
            cache.PlanSaveGate.SetResult();

            await WaitUntilAsync(() => vm.DayPlanMeals.All(item => item.HasSuggestion));
        }

        [Fact]
        public async Task APlanOvertakenTwiceOffersToTryAgain()
        {
            var server = new FakeServer();
            using var vm = await LoadedAsync(server, new TestSnapshotCache());
            var first = server.PlanGate = new TaskCompletionSource();
            var load = vm.LoadDayPlanCommand.ExecuteAsync(null);
            vm.ApplySavedNutritionSettings("Vegan");
            var second = server.PlanGate = new TaskCompletionSource();
            first.SetResult();
            await WaitUntilAsync(() => server.PlanRequests == 3);
            vm.ApplySavedNutritionSettings("Vegetarian");
            second.SetResult();
            await load;

            Assert.True(vm.HasDayPlanError);
            await vm.LoadDayPlanCommand.ExecuteAsync(null);
            Assert.False(vm.HasDayPlanError);
            Assert.All(vm.DayPlanMeals, item => Assert.True(item.HasSuggestion));
        }

        [Fact]
        public void SettingsMatchWhateverTheOrderOfTheTags()
        {
            var saved = MealPlanSettings.From("Vegan, GlutenFree", 2000f);
            Assert.True(saved.Matches(MealPlanSettings.From("glutenfree,Vegan", 2000.4f)));
            Assert.False(saved.Matches(MealPlanSettings.From("Vegan", 2000f)));
            Assert.False(saved.Matches(MealPlanSettings.From("Vegan,GlutenFree", 1800f)));
            Assert.False(saved.Matches(null));
        }

        [Fact]
        public async Task ALostAnswerIsNotReportedAsAFailure()
        {
            var server = new FakeServer { FailLog = true, StoreBeforeFailing = true };
            using var vm = await LoadedAsync(server, new TestSnapshotCache());

            await vm.LogPlannedMealCommand.ExecuteAsync(Card(vm, MealType.Lunch));

            Assert.True(Card(vm, MealType.Lunch).CanUndoLog);
            Assert.False(Card(vm, MealType.Lunch).HasNote);
            Assert.Single(vm.Meals);
        }

        [Fact]
        public async Task ALoggedMealStaysLoggedAndCanBeUndoneAfterARestart()
        {
            var server = new FakeServer();
            var cache = new TestSnapshotCache();
            using (var first = await LoadedAsync(server, cache))
                await first.LogPlannedMealCommand.ExecuteAsync(Card(first, MealType.Lunch));

            using var vm = await LoadedAsync(server, cache);

            Assert.True(Card(vm, MealType.Lunch).CanUndoLog);
            Assert.True(Card(vm, MealType.Lunch).HasSuggestion);
        }

        [Fact]
        public async Task AcceptingAPlannedMealKeepsTheCaloriesOfItsCard()
        {
            using var vm = await LoadedAsync(new FakeServer(), new TestSnapshotCache());
            var card = Card(vm, MealType.Lunch);

            vm.UsePlannedMealCommand.Execute(card);

            Assert.True(vm.IsMealEditorVisible);
            Assert.Equal(card.Suggestion!.Macros.Calories, vm.MealIngredients.Sum(food => food.MacrosForAmount.Calories), 0.5f);
            Assert.Equal(card.Suggestion.Macros.Calories, vm.MealIngredients.Sum(food => food.Calories * food.Grams / 100f), 0.5f);
            Assert.Equal([12, 13, 99], vm.MealIngredients.Select(food => food.FoodItemId));
        }

        [Fact]
        public async Task IdeasSkipTheDishesAlreadyShownAndOpenFromTheSavedCopy()
        {
            var server = new FakeServer();
            var cache = new TestSnapshotCache();
            using var vm = await LoadedAsync(server, cache);
            vm.StartSuggestedMealCommand.Execute(null);
            await WaitUntilAsync(() => vm.HasMealSuggestions && !vm.IsLoadingSuggestions);
            var first = vm.MealSuggestions.Select(idea => idea.RecipeId).ToList();

            vm.RefreshSuggestionsCommand.Execute(null);
            Assert.True(vm.HasMealSuggestions);
            await WaitUntilAsync(() => vm.MealSuggestions.All(idea => !first.Contains(idea.RecipeId)));
            Assert.Equal(first.Order(), server.Excluded[^1]!.Order());

            vm.CloseSuggestionModalCommand.Execute(null);
            server.IdeasGate = new TaskCompletionSource();
            vm.StartSuggestedMealCommand.Execute(null);
            await WaitUntilAsync(() => vm.HasMealSuggestions);
            Assert.Equal(first, vm.MealSuggestions.Select(idea => idea.RecipeId));
        }

        [Fact]
        public void ANewServerPlanReplacesTheOneOnScreen()
        {
            var shown = DayPlanSnapshot.Merge(null, FakeServer.FirstPlan());
            shown = shown.WithReplacement(FakeServer.Item("Lunch", 1, 0.8f));
            var fetched = FakeServer.FirstPlan().Select(item => item.MealType == "Dinner" ? FakeServer.Item("Dinner", 2) : item).ToList();

            var merged = DayPlanSnapshot.Merge(shown, fetched);

            Assert.Equal("lunch-0", merged.Items.Single(item => item.MealType == "Lunch").Suggestion!.RecipeId);
            Assert.Empty(merged.Refused);
        }

        [Fact]
        public void ASlotFilledFromTheDiaryIsNotClaimedForThePlan()
        {
            var shown = DayPlanSnapshot.Merge(null, FakeServer.FirstPlan()).WithLogged("Lunch", Guid.NewGuid(), false).WithFailedLog("Lunch");
            var fetched = FakeServer.FirstPlan().Select(item => item.MealType == "Lunch"
                ? item with { Suggestion = null, IsAlreadyLogged = true } : item).ToList();

            var merged = DayPlanSnapshot.Merge(shown, fetched);

            Assert.Null(merged.LoggedIn("Lunch"));
            Assert.True(merged.Items.Single(item => item.MealType == "Lunch").IsAlreadyLogged);
        }

        [Fact]
        public void TheServerBoundsWhatTheRequestCarries()
        {
            var item = FakeServer.Item("Lunch", 0);
            PlannedSlotDto Meal(float grams) => new("Dinner", "x", [new PlannedPortionDto(1, grams)]);
            DayMealRefreshRequest.Validate(item with { RefusedRecipeIds = ["a"], OtherMeals = [Meal(100f)] });

            Assert.Throws<ArgumentOutOfRangeException>(() => DayMealRefreshRequest.Validate(item with { RefusedRecipeIds = Enumerable.Repeat("a", 201).ToList() }));
            Assert.Throws<ArgumentOutOfRangeException>(() => DayMealRefreshRequest.Validate(item with { OtherMeals = Enumerable.Repeat(Meal(1f), 5).ToList() }));
            Assert.Throws<ArgumentOutOfRangeException>(() => DayMealRefreshRequest.Validate(item with { OtherMeals = [Meal(float.NaN)] }));
            Assert.Throws<ArgumentOutOfRangeException>(() => DayMealRefreshRequest.Validate(item with { OtherMeals = [Meal(0f)] }));
            Assert.Throws<ArgumentOutOfRangeException>(() => DayMealRefreshRequest.Validate(item with { OtherMeals = [Meal(2001f)] }));
        }

        [Fact]
        public async Task AFailedLogFromTheMenuOffersATryAgainInItsRowThatKeepsTheId()
        {
            var server = new FakeServer { FailLog = true };
            using var vm = await LoadedAsync(server, new TestSnapshotCache());
            vm.ToggleDayMenuRowCommand.Execute(vm.DayMenuRows.Single(row => row.MealType == MealType.Lunch));
            await WaitUntilAsync(() => Card(vm, MealType.Lunch).CanRetryLog);
            AssertUnsavedRow(vm, MealType.Lunch);

            vm.ToggleDayMenuRowCommand.Execute(vm.DayMenuRows.Single(row => row.MealType == MealType.Lunch));
            await WaitUntilAsync(() => server.Logs.Count == 2 && Card(vm, MealType.Lunch).CanRetryLog);
            AssertUnsavedRow(vm, MealType.Lunch);

            server.FailLog = false;
            vm.ToggleDayMenuRowCommand.Execute(vm.DayMenuRows.Single(row => row.MealType == MealType.Lunch));
            await WaitUntilAsync(() => Card(vm, MealType.Lunch).CanUndoLog);
            Assert.Single(server.Logs.Select(log => log.RequestId).Distinct());
            Assert.Equal(3, server.Logs.Count);
            Assert.True(vm.IsLoggedNoteVisible);
            Assert.Equal("Nutrition_LoggedNote_MealFormat:Nutrition_MealType_Lunch", vm.LoggedNoteText);
            Assert.Equal("Nutrition_DayMenu_UndoLogged", vm.LoggedNoteActionText);
            Assert.False(Card(vm, MealType.Lunch).HasNote);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task ADayReadThatBeganBeforeTheSaveNeverHidesTheMeal(bool readAnswersFirst)
        {
            var server = new FakeServer { LogGate = new TaskCompletionSource() };
            using var vm = await LoadedAsync(server, new TestSnapshotCache());
            var log = vm.LogPlannedMealCommand.ExecuteAsync(Card(vm, MealType.Lunch));
            Assert.Single(vm.Meals);
            var wasHidden = false;
            vm.PropertyChanged += (_, change) => wasHidden |= change.PropertyName == nameof(vm.Meals) && vm.Meals.Count == 0;

            server.DayGate = new TaskCompletionSource();
            vm.Invalidate();
            var read = vm.LoadDataCommand.ExecuteAsync(null);
            await WaitUntilAsync(() => server.WaitingDays == 1);
            if (readAnswersFirst)
            {
                server.DayGate.SetResult();
                await read;
                server.LogGate.SetResult();
            }
            else
            {
                server.LogGate.SetResult();
                await WaitUntilAsync(() => !Card(vm, MealType.Lunch).IsSaving);
                server.DayGate.SetResult();
            }
            await log;

            Assert.False(wasHidden);
            Assert.Single(vm.Meals);
        }

        [Fact]
        public async Task EachFailedDishIsSavedOnceByItsOwnTryAgain()
        {
            var server = new FakeServer { FailLog = true };
            using var vm = await LoadedAsync(server, new TestSnapshotCache());
            await vm.LogPlannedMealCommand.ExecuteAsync(Card(vm, MealType.Lunch));
            await vm.LogPlannedMealCommand.ExecuteAsync(Card(vm, MealType.Dinner));
            AssertUnsavedRow(vm, MealType.Lunch);
            AssertUnsavedRow(vm, MealType.Dinner);

            server.FailLog = false;
            vm.ToggleDayMenuRowCommand.Execute(vm.DayMenuRows.Single(row => row.MealType == MealType.Lunch));
            await WaitUntilAsync(() => Card(vm, MealType.Lunch).CanUndoLog);
            Assert.Equal(3, server.Logs.Count);
            Assert.True(Card(vm, MealType.Dinner).CanRetryLog);

            vm.ToggleDayMenuRowCommand.Execute(vm.DayMenuRows.Single(row => row.MealType == MealType.Dinner));
            await WaitUntilAsync(() => Card(vm, MealType.Dinner).CanUndoLog);

            Assert.Equal(4, server.Logs.Count);
            Assert.Equal(server.Logs.Take(2).Select(log => log.RequestId).Order(), server.Logs.Skip(2).Select(log => log.RequestId).Order());
        }

        [Fact]
        public async Task TheFailedNoteGoesWithItsDish()
        {
            var server = new FakeServer { FailLog = true };
            using var vm = await LoadedAsync(server, new TestSnapshotCache());
            await vm.LogPlannedMealCommand.ExecuteAsync(Card(vm, MealType.Lunch));
            AssertUnsavedRow(vm, MealType.Lunch);

            await AnotherAsync(vm, server, MealType.Lunch);

            Assert.False(Card(vm, MealType.Lunch).CanRetryLog);
            Assert.False(Card(vm, MealType.Lunch).HasNote);
        }

        [Fact]
        public async Task TheNextAccountSeesNothingOfAnUnsavedDish()
        {
            var server = new FakeServer { FailLog = true };
            using var vm = await LoadedAsync(server, new TestSnapshotCache());
            await vm.LogPlannedMealCommand.ExecuteAsync(Card(vm, MealType.Lunch));
            AssertUnsavedRow(vm, MealType.Lunch);

            vm.ResetForAccountChange();
            await vm.LoadDataCommand.ExecuteAsync(null);
            await WaitUntilAsync(() => vm.DayPlanMeals.Count == 4 && vm.DayPlanMeals.All(item => !item.IsPending));

            Assert.All(vm.DayPlanMeals, item => Assert.False(item.CanRetryLog || item.HasNote));
            Assert.Single(server.Logs);
        }

        /// <summary>The dish that was not saved says so in its own row, with the way to try again; no note floats.</summary>
        private static void AssertUnsavedRow(NutritionViewModel vm, MealType slot)
        {
            Assert.False(vm.IsLoggedNoteVisible);
            Assert.True(Card(vm, slot).CanLog);
            Assert.True(Card(vm, slot).CanRetryLog);
            Assert.Equal("Nutrition_DayMenu_NotSaved", Card(vm, slot).NoteText);
            Assert.True(vm.DayMenuRows.Single(row => row.MealType == slot).CanRetry);
        }

        private static DayMealPlanItem Card(NutritionViewModel vm, MealType slot) => vm.DayPlanMeals.Single(item => item.MealType == slot);

        private static string Dish(NutritionViewModel vm, MealType slot) => Card(vm, slot).Suggestion!.RecipeId;

        private static async Task AnotherAsync(NutritionViewModel vm, FakeServer server, MealType slot)
        {
            var dish = Dish(vm, slot);
            vm.RefreshDayMealCommand.Execute(Card(vm, slot));
            await WaitUntilAsync(() => Dish(vm, slot) != dish && Card(vm, slot).CanRefresh);
        }

        private static async Task<NutritionViewModel> LoadedAsync(FakeServer server, TestSnapshotCache cache)
        {
            var vm = CreateViewModel(server, cache);
            await vm.LoadDataCommand.ExecuteAsync(null);
            await WaitUntilAsync(() => vm.DayPlanMeals.Count == 4 && vm.DayPlanMeals.All(item => !item.IsPending));
            return vm;
        }

        private static NutritionViewModel CreateViewModel(FakeServer server, TestSnapshotCache cache) =>
            new(server, new FakeSearch(), new RecipePortionUseCase(), snapshotCache: cache,
                accountIdProvider: _ => Task.FromResult<Guid?>(AccountId));

        private static async Task WaitUntilAsync(Func<bool> condition)
        {
            for (var attempt = 0; attempt < 200 && !condition(); attempt++)
                await Task.Delay(5);
            Assert.True(condition(), "the condition was not reached");
        }

        private sealed class FakeSearch : IFoodCatalogSearchUseCase
        {
            public Task<FoodCatalogSearchResponse> SearchAsync(FoodCatalogSearchRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        }

        /// <summary>A server with a diary: it answers the day and the plan from what was logged and removed.</summary>
        private sealed class FakeServer : INutritionOverviewUseCase
        {
            public const int DishesPerSlot = 4;
            private static readonly string[] Slots = ["Breakfast", "Lunch", "Dinner", "Snack"];
            private readonly Dictionary<Guid, LogMealRequest> _diary = [];

            public TaskCompletionSource? PlanGate { get; set; }
            public int PlanRequests { get; private set; }
            public float Calories { get; set; } = 2000f;
            public TaskCompletionSource? LogGate { get; init; }
            public TaskCompletionSource? IdeasGate { get; set; }
            public bool FailPlan { get; set; }
            public bool FailDay { get; set; }
            public TaskCompletionSource? DayGate { get; set; }
            public int WaitingDays { get; private set; }
            public bool FailIdeas { get; set; }
            public string DietaryTags { get; set; } = "";
            public bool FailRefresh { get; set; }
            public bool FailLog { get; set; }
            public bool FailDelete { get; set; }
            public bool StoreBeforeFailing { get; init; }
            public TaskCompletionSource? RefreshGate { get; set; }
            public MealSuggestionDto? EatenLunch { get; set; }
            public bool IsFitting { get; init; }
            public LoggedSlotDto? Extra { get; set; }
            public List<DayPlanScreenDto> Screens { get; } = [];
            public List<DayMealPlanItemDto> Requests { get; } = [];
            private readonly Dictionary<string, DayMealPlanItemDto> _requestOf = [];

            /// <summary>The latest request that was answered with this dish.</summary>
            public DayMealPlanItemDto RequestBehind(string recipeId) => _requestOf[recipeId];
            public List<LogMealRequest> Logs { get; } = [];
            public List<Guid> Deleted { get; } = [];
            public List<IReadOnlySet<string>?> Excluded { get; } = [];

            public static IReadOnlyList<DayMealPlanItemDto> FirstPlan() => Slots.Select(slot => Item(slot, 0)).ToList();

            public static DayMealPlanItemDto Item(string slot, int dish, float coverage = 0.9f, float day = 2000f) => new(
                slot, 500, 30, 60, 15, day, false, Dish(slot, dish), DayMicronutrients: [new DailyMicronutrientDto("Minerals", "Iron", "mg", 18f * coverage, 18)],
                MinimumMicronutrientRatio: coverage);

            // The dish holds 150 g and 80 g of food and a 250 ml side; the total includes the side.
            private static MealSuggestionDto Dish(string slot, int dish)
            {
                var id = $"{slot.ToLowerInvariant()}-{dish}";
                var first = 100f + dish * 10f;
                return new MealSuggestionDto(id, "", [],
                    [
                        new MealSuggestionComponentDto(12, "Rice", "Ingredient", "CarbBase", 150f, false, first, 3, 25, 1),
                        new MealSuggestionComponentDto(13, "Chicken", "Ingredient", "CarbBase", 80f, false, 165f, 31, 0, 4)
                    ], [], first * 1.5f + 165f * 0.8f + 150f, 40, 50, 14, 1, "Plated", "Food24", "", RecipeId: id,
                    Micronutrients: [new DailyMicronutrientDto("Minerals", "Iron", "mg", 3, 18)],
                    Sides: [new MealSideDto("side-milk", 99, "Whole milk", "Цельное молоко", "Drink", 250f, "1 glass", "1 стакан", 150f, 8, 12, 8)]);
            }

            public async Task<NutritionOverviewResponse> GetOverviewAsync(NutritionOverviewRequest request, CancellationToken cancellationToken = default)
            {
                if (FailDay) throw new HttpRequestException("offline");
                var meals = _diary.Select(entry =>
                {
                    float Sum(Func<MealIngredientInputDto, float> value) => entry.Value.Ingredients.Sum(food => value(food) * food.Grams / 100f);
                    return new MealSummaryDto(entry.Key, 1, "", entry.Value.MealType, entry.Value.AcceptedSuggestionName ?? "", "", "", "", "",
                        Sum(food => food.Calories), Sum(food => food.Protein), Sum(food => food.Carbs), Sum(food => food.Fats), [], []);
                }).ToList();
                WaitingDays++;
                if (DayGate is not null) await DayGate.Task;
                WaitingDays--;
                return new NutritionOverviewResponse(new NutritionTargetMacrosDto(Calories, 100, 200, 50),
                    new NutritionConsumedMacrosDto(meals.Sum(meal => meal.Calories), 0, 0, 0), "Unknown", "", "", "", meals, [], "Savoury", DietaryTags: DietaryTags);
            }

            public async Task<IReadOnlyList<DayMealPlanItemDto>> GetDayMealPlanAsync(string preference, CancellationToken cancellationToken = default)
            {
                PlanRequests++;
                if (PlanGate is not null) await PlanGate.Task;
                if (FailPlan) throw new HttpRequestException("offline");
                return FirstPlan().Select(item => item with { DailyCaloriesTarget = Calories, FirstDish = IsFitting ? "first-" + item.MealType : null }).Select(item => item.MealType == "Lunch" && EatenLunch is { } eaten
                    ? item with { IsAlreadyLogged = true, Suggestion = null, Logged = new LoggedSlotDto(eaten.Calories, eaten.Protein, eaten.Carbs, eaten.Fats, eaten.Micronutrients!) }
                    : _diary.Values.Any(meal => meal.MealType == item.MealType)
                    ? item with { IsAlreadyLogged = true, Suggestion = null } : item).ToList();
            }

            // A fitting server keeps the dishes she picked and answers a breakfast extra with another portion.
            public async Task<IReadOnlyList<DayMealPlanItemDto>> GetDayMealPlanAsync(DayPlanScreenDto screen, string preference, CancellationToken cancellationToken = default)
            {
                Screens.Add(screen);
                var plan = await GetDayMealPlanAsync(preference, cancellationToken);
                return !IsFitting ? plan : plan.Select(item => screen.Picked.FirstOrDefault(meal => meal.MealType == item.MealType) is { } picked
                    ? item with { Suggestion = Item(item.MealType, int.Parse(picked.RecipeId.Split('-')[1])).Suggestion }
                    : item.MealType == "Breakfast" && Extra is not null ? item with { Suggestion = Item("Breakfast", 2).Suggestion, Logged = Extra } : item).ToList();
            }

            public async Task<DayMealPlanItemDto> RefreshDayMealAsync(DayMealPlanItemDto item, string preference, CancellationToken cancellationToken = default)
            {
                if (FailRefresh) throw new HttpRequestException("offline");
                Requests.Add(item);
                if (RefreshGate is not null) await RefreshGate.Task;
                var refused = item.RefusedRecipeIds!;
                var next = Enumerable.Range(0, DishesPerSlot).Cast<int?>()
                    .FirstOrDefault(dish => !refused.Contains($"{item.MealType.ToLowerInvariant()}-{dish}")) ?? 0;
                _requestOf[$"{item.MealType.ToLowerInvariant()}-{next}"] = item;
                return Item(item.MealType, next, 0.8f - Requests.Count * 0.01f, 1990f);
            }

            public async Task<IReadOnlyList<MealSuggestionDto>> GetMealSuggestionsAsync(string mealType, string preference, IReadOnlySet<string>? exclude, CancellationToken cancellationToken = default)
            {
                if (FailIdeas) throw new HttpRequestException("offline");
                if (IdeasGate is not null) await IdeasGate.Task;
                Excluded.Add(exclude?.ToHashSet());
                return Enumerable.Range(0, DishesPerSlot).Select(dish => Dish(mealType, dish))
                    .Where(dish => exclude?.Contains(dish.RecipeId) != true).Take(2).ToList();
            }

            public async Task LogMealAsync(LogMealRequest request, CancellationToken cancellationToken = default)
            {
                Logs.Add(request);
                if (LogGate is not null) await LogGate.Task;
                if (!FailLog || StoreBeforeFailing) _diary[request.RequestId!.Value] = request;
                if (FailLog) throw new HttpRequestException("offline");
            }

            public Task DeleteMealAsync(Guid requestId, CancellationToken cancellationToken = default)
            {
                if (FailDelete) throw new HttpRequestException("offline");
                Deleted.Add(requestId);
                _diary.Remove(requestId);
                return Task.CompletedTask;
            }

            public Task<NutritionTargetMacrosDto> GetPlanTargetsAsync(string preference, CancellationToken cancellationToken = default) => throw new NotSupportedException();
            public Task UpdateMealAsync(UpdateMealRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
            public Task<IReadOnlyList<MealIngredientInputDto>> GetMealIngredientsAsync(int mealId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
            public Task<CustomFoodResultDto> CreateCustomFoodAsync(CreateCustomFoodRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
            public Task EnsureReferenceDataReadyAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
        }
    }
}
