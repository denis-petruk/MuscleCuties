using MuscleCuties.UI.Models.UI.Nutrition;
using MuscleCuties.UI.ViewModels.Nutrition;
using MuscleCuties.UseCases.Features.Caching;
using MuscleCuties.UseCases.Features.Nutrition.CatalogSearch;
using MuscleCuties.UseCases.Features.Nutrition.CatalogSearch.Contracts;
using MuscleCuties.UseCases.Features.Nutrition.Overview;
using MuscleCuties.UseCases.Features.Nutrition.Overview.Contracts;
using MuscleCuties.UseCases.Features.Nutrition.Recipes;
using Xunit;

namespace MuscleCuties.Mobile.Contracts.Tests
{
    public sealed class NutritionDaySnapshotTests
    {
        private static readonly Guid AccountId = Guid.Parse("6f1d2c3a-4b5e-4f60-9a7b-8c9d0e1f2a3b");

        [Fact]
        public async Task SavedCopyForTodayShowsBeforeTheServerAnswers()
        {
            var cache = new TestSnapshotCache();
            SeedOverview(cache, AccountId, DateOnly.FromDateTime(DateTime.Today), Overview(1400));
            var source = new FakeNutrition();
            using var vm = CreateViewModel(source, cache);

            var load = vm.LoadDataCommand.ExecuteAsync(null);
            await WaitUntilAsync(() => vm.HasNutritionContent);

            Assert.Equal(1400, vm.TargetCalories);
            Assert.False(vm.IsPageLoading);
            Assert.False(load.IsCompleted, "the server answer is still pending");

            source.Pending.SetResult(Overview(1700));
            await load;

            Assert.Equal(1700, vm.TargetCalories);
            Assert.Equal(1, cache.Saves);
        }

        [Fact]
        public async Task WithoutACopyTheCoverStaysUntilTheServerAnswers()
        {
            var cache = new TestSnapshotCache();
            var source = new FakeNutrition();
            using var vm = CreateViewModel(source, cache);

            var load = vm.LoadDataCommand.ExecuteAsync(null);
            await WaitUntilAsync(() => vm.IsPageLoading);

            Assert.False(vm.HasNutritionContent);
            Assert.True(vm.IsPageLoading);

            source.Pending.SetResult(Overview(1800));
            await load;

            Assert.True(vm.HasNutritionContent);
            Assert.False(vm.IsPageLoading);
        }

        [Fact]
        public async Task YesterdaysCopyIsNeverShownAsToday()
        {
            var cache = new TestSnapshotCache();
            SeedOverview(cache, AccountId, DateOnly.FromDateTime(DateTime.Today.AddDays(-1)), Overview(2500));
            var source = new FakeNutrition();
            using var vm = CreateViewModel(source, cache);

            var load = vm.LoadDataCommand.ExecuteAsync(null);
            await WaitUntilAsync(() => vm.IsPageLoading);

            Assert.False(vm.HasNutritionContent);
            Assert.NotEqual(2500, vm.TargetCalories);

            source.Pending.SetResult(Overview(1900));
            await load;
            Assert.Equal(1900, vm.TargetCalories);
        }

        [Fact]
        public async Task AFailedRefreshKeepsTheSavedCopyOnScreen()
        {
            var cache = new TestSnapshotCache();
            SeedOverview(cache, AccountId, DateOnly.FromDateTime(DateTime.Today), Overview(1400));
            var source = new FakeNutrition();
            using var vm = CreateViewModel(source, cache);

            var load = vm.LoadDataCommand.ExecuteAsync(null);
            await WaitUntilAsync(() => vm.HasNutritionContent);
            source.Pending.SetException(new HttpRequestException("offline"));
            await load;

            Assert.True(vm.HasNutritionContent);
            Assert.Equal(1400, vm.TargetCalories);
            Assert.False(vm.IsPageLoading);
        }

        [Fact]
        public async Task ResetForAccountChangeDropsTheSavedCopyOnScreen()
        {
            var cache = new TestSnapshotCache();
            SeedOverview(cache, AccountId, DateOnly.FromDateTime(DateTime.Today), Overview(1400));
            var source = new FakeNutrition();
            using var vm = CreateViewModel(source, cache);

            var load = vm.LoadDataCommand.ExecuteAsync(null);
            await WaitUntilAsync(() => vm.HasNutritionContent);
            vm.ResetForAccountChange();
            source.Pending.SetResult(Overview(1700));
            await load;

            Assert.False(vm.HasNutritionContent);
        }

        [Fact]
        public async Task TheDayOnScreenIsHandedToTheDiaryUntilAMealOrTheAccountChanges()
        {
            var today = DateOnly.FromDateTime(DateTime.Today);
            var loadedDay = new MuscleCuties.UI.Models.UI.Nutrition.LoadedNutritionDay();
            var source = new FakeNutrition();
            source.Pending.SetResult(Overview(1700));
            using var vm = CreateViewModel(source, new TestSnapshotCache(), loadedDay);
            Assert.Null(loadedDay.Find(today));

            await vm.LoadDataCommand.ExecuteAsync(null);
            var found = Assert.NotNull(loadedDay.Find(today));
            Assert.Equal(AccountId, found.AccountId);
            Assert.Equal(1700, found.Log.TargetCalories);
            Assert.Null(loadedDay.Find(today.AddDays(-1)));

            vm.Invalidate();
            Assert.Null(loadedDay.Find(today));

            loadedDay.Set(AccountId, today, Overview(1700));
            vm.ResetForAccountChange();
            Assert.Null(loadedDay.Find(today));
        }

        private static NutritionViewModel CreateViewModel(FakeNutrition source, TestSnapshotCache cache,
            MuscleCuties.UI.Models.UI.Nutrition.LoadedNutritionDay? loadedDay = null) =>
            new(source, new FakeSearch(), new RecipePortionUseCase(),
                snapshotCache: cache,
                accountIdProvider: _ => Task.FromResult<Guid?>(AccountId), loadedDay: loadedDay);

        private static async Task WaitUntilAsync(Func<bool> condition)
        {
            for (var attempt = 0; attempt < 200 && !condition(); attempt++)
                await Task.Delay(5);
            Assert.True(condition(), "the condition was not reached");
        }

        private static NutritionOverviewResponse Overview(float calories) => new(
            new NutritionTargetMacrosDto(calories, 100, 200, 50),
            new NutritionConsumedMacrosDto(0, 0, 0, 0),
            "Unknown", "", "", "", [], [], "Savoury");

        private sealed class FakeSearch : IFoodCatalogSearchUseCase
        {
            public Task<FoodCatalogSearchResponse> SearchAsync(FoodCatalogSearchRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        }

        private sealed class FakeNutrition : INutritionOverviewUseCase
        {
            public TaskCompletionSource<NutritionOverviewResponse> Pending { get; set; } = NewPending();
            public Task<NutritionOverviewResponse> GetOverviewAsync(NutritionOverviewRequest request, CancellationToken cancellationToken = default) => Pending.Task;
            public Task<NutritionTargetMacrosDto> GetPlanTargetsAsync(string preference, CancellationToken cancellationToken = default) => throw new NotSupportedException();
            public Task LogMealAsync(LogMealRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
            public Task DeleteMealAsync(Guid requestId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
            public Task UpdateMealAsync(UpdateMealRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
            public Task<IReadOnlyList<MealIngredientInputDto>> GetMealIngredientsAsync(int mealId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
            public Task<CustomFoodResultDto> CreateCustomFoodAsync(CreateCustomFoodRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
            public Task<IReadOnlyList<MealSuggestionDto>> GetMealSuggestionsAsync(string mealType, string preference, IReadOnlySet<string>? exclude, CancellationToken cancellationToken = default) => throw new NotSupportedException();
            public Task<IReadOnlyList<DayMealPlanItemDto>> GetDayMealPlanAsync(string preference, CancellationToken cancellationToken = default) => throw new NotSupportedException();
            public Task<DayMealPlanItemDto> RefreshDayMealAsync(DayMealPlanItemDto item, string preference, CancellationToken cancellationToken = default) => throw new NotSupportedException();
            public Task EnsureReferenceDataReadyAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();

            private static TaskCompletionSource<NutritionOverviewResponse> NewPending() =>
                new(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        private static void SeedOverview(TestSnapshotCache cache, Guid accountId, DateOnly day, NutritionOverviewResponse overview) =>
            cache.SeedScreen(accountId, "nutrition-day", day, new NutritionDaySnapshot(overview, 0f));
    }
}
