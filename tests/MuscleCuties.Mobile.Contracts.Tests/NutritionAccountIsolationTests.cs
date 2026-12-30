using MuscleCuties.UI.ViewModels.Nutrition;
using MuscleCuties.UseCases.Features.Nutrition.CatalogSearch;
using MuscleCuties.UseCases.Features.Nutrition.CatalogSearch.Contracts;
using MuscleCuties.UseCases.Features.Nutrition.Overview;
using MuscleCuties.UseCases.Features.Nutrition.Overview.Contracts;
using MuscleCuties.UseCases.Features.Nutrition.Recipes;
using Xunit;

namespace MuscleCuties.UI.ViewModels.Nutrition
{
    // The headless host does not show native confirmation dialogs.
    internal sealed class Shell
    {
        public static Shell Current { get; } = new();
        /// <summary>The answer for the running test only; other tests keep "cancel".</summary>
        public static System.Threading.AsyncLocal<bool> Accepts { get; } = new();
        public Task<bool> DisplayAlertAsync(string title, string message, string accept, string cancel) => Task.FromResult(Accepts.Value);
    }
}

namespace MuscleCuties.Mobile.Contracts.Tests
{
    public sealed class NutritionAccountIsolationTests
    {
        [Fact]
        public async Task AccountChangeDiscardsLateOverviewAndLoadsNextAccount()
        {
            var source = new FakeNutrition();
            using var vm = new NutritionViewModel(source, new FakeSearch(), new RecipePortionUseCase());

            var initial = vm.LoadDataCommand.ExecuteAsync(null);
            source.Pending.SetResult(Overview(1400));
            await initial;
            Assert.True(vm.HasNutritionContent);
            Assert.Equal(1400, vm.TargetCalories);

            vm.Invalidate();
            source.Pending = NewPending();
            var oldLoad = vm.LoadDataCommand.ExecuteAsync(null);
            vm.IsMealEditorVisible = true;
            vm.SearchQuery = "private search";
            vm.ResetForAccountChange();
            source.Pending.SetResult(Overview(1700));
            await oldLoad;

            Assert.False(vm.HasNutritionContent);
            Assert.False(vm.IsMealEditorVisible);
            Assert.Equal(string.Empty, vm.SearchQuery);
            Assert.Empty(vm.Meals);

            source.Pending = NewPending();
            var nextLoad = vm.LoadDataCommand.ExecuteAsync(null);
            source.Pending.SetResult(Overview(2100));
            await nextLoad;
            Assert.True(vm.HasNutritionContent);
            Assert.Equal(2100, vm.TargetCalories);
        }

        [Fact]
        public async Task LateMealSaveDoesNotRefreshNextAccount()
        {
            var source = new FakeNutrition();
            using var vm = new NutritionViewModel(source, new FakeSearch(), new RecipePortionUseCase());
            vm.MealIngredients.Add(new MealIngredientItem { FoodItemId = 1, Name = "Test food", Grams = 100, Amount = 100 });
            var save = vm.LogMealCommand.ExecuteAsync(null);
            Assert.Equal(1, source.LogCalls);

            vm.ResetForAccountChange();
            source.LogResult.SetResult();
            await save;

            Assert.Equal(0, source.OverviewCalls);
            Assert.False(vm.HasNutritionContent);
            Assert.Empty(vm.MealIngredients);
            Assert.Equal(string.Empty, vm.AddFoodMessage);
        }

        [Fact]
        public async Task AFailedWarmUpShowsRetryAndTheNextVisitAsksAgain()
        {
            var source = new FakeNutrition();
            using var vm = Snapshotted(source, new MovableClock { Utc = DateTimeOffset.UtcNow });
            source.Pending.SetException(new HttpRequestException("offline"));
            await vm.LoadDataCommand.ExecuteAsync(null);
            Assert.False(vm.HasNutritionContent);
            Assert.True(vm.IsLoadError);

            source.Pending = NewPending();
            source.Pending.SetResult(Overview(1900));
            await vm.LoadDataCommand.ExecuteAsync(null);
            Assert.Equal(2, source.OverviewCalls);
            Assert.False(vm.IsLoadError);
            Assert.Equal(1900, vm.TargetCalories);

            // Fresh now, so another visit is quiet; after a failed refresh the copy stays and the next visit asks again.
            await vm.LoadDataCommand.ExecuteAsync(null);
            Assert.Equal(2, source.OverviewCalls);
            vm.Invalidate();
            source.Pending = NewPending();
            source.Pending.SetException(new HttpRequestException("offline"));
            await vm.LoadDataCommand.ExecuteAsync(null);
            Assert.False(vm.IsLoadError);
            Assert.True(vm.HasNutritionContent);
            await vm.LoadDataCommand.ExecuteAsync(null);
            Assert.Equal(4, source.OverviewCalls);
        }

        [Fact]
        public async Task AHungWarmUpDoesNotHoldThePageAndItsLateAnswerIsDropped()
        {
            var source = new FakeNutrition();
            var clock = new MovableClock { Utc = DateTimeOffset.UtcNow };
            using var vm = Snapshotted(source, clock);
            var hung = source.Pending;
            var warmUp = vm.LoadDataCommand.ExecuteAsync(null);
            clock.Utc += TimeSpan.FromSeconds(3);

            source.Pending = NewPending();
            source.Pending.SetResult(Overview(1900));
            await vm.LoadDataCommand.ExecuteAsync(null).WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(1900, vm.TargetCalories);

            hung.SetResult(Overview(1200));
            await warmUp.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(1900, vm.TargetCalories);
            Assert.False(vm.IsLoadError);
        }

        private static NutritionViewModel Snapshotted(FakeNutrition source, TimeProvider clock) =>
            new(source, new FakeSearch(), new RecipePortionUseCase(), clock: clock, snapshotCache: new TestSnapshotCache(),
                accountIdProvider: _ => Task.FromResult<Guid?>(Guid.Parse("88888888-8888-8888-8888-888888888888")));

        private static TaskCompletionSource<NutritionOverviewResponse> NewPending() =>
            new(TaskCreationOptions.RunContinuationsAsynchronously);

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
            public TaskCompletionSource LogResult { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
            public int LogCalls { get; private set; }
            public int OverviewCalls { get; private set; }
            public Task<NutritionOverviewResponse> GetOverviewAsync(NutritionOverviewRequest request, CancellationToken cancellationToken = default)
            {
                OverviewCalls++;
                return Pending.Task;
            }
            public Task<NutritionTargetMacrosDto> GetPlanTargetsAsync(string preference, CancellationToken cancellationToken = default) => throw new NotSupportedException();
            public Task LogMealAsync(LogMealRequest request, CancellationToken cancellationToken = default)
            {
                LogCalls++;
                return LogResult.Task;
            }
            public Task DeleteMealAsync(Guid requestId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
            public Task UpdateMealAsync(UpdateMealRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
            public Task<IReadOnlyList<MealIngredientInputDto>> GetMealIngredientsAsync(int mealId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
            public Task<CustomFoodResultDto> CreateCustomFoodAsync(CreateCustomFoodRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
            public Task<IReadOnlyList<MealSuggestionDto>> GetMealSuggestionsAsync(string mealType, string preference, IReadOnlySet<string>? exclude, CancellationToken cancellationToken = default) => throw new NotSupportedException();
            public Task<IReadOnlyList<DayMealPlanItemDto>> GetDayMealPlanAsync(string preference, CancellationToken cancellationToken = default) => throw new NotSupportedException();
            public Task<DayMealPlanItemDto> RefreshDayMealAsync(DayMealPlanItemDto item, string preference, CancellationToken cancellationToken = default) => throw new NotSupportedException();
            public Task EnsureReferenceDataReadyAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
        }
    }
}
