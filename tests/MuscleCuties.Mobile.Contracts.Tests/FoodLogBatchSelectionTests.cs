using System.Text.Json;
using MuscleCuties.Core.Models.Enums.Cycle;
using MuscleCuties.Core.Models.Enums.Nutrition;
using MuscleCuties.Core.Services.Auth;
using MuscleCuties.UI.ViewModels.Nutrition;
using MuscleCuties.UseCases.Features.Nutrition.DailyLog;
using MuscleCuties.UseCases.Features.Nutrition.Recipes;
using Xunit;

namespace MuscleCuties.Mobile.Contracts.Tests
{
    public sealed class FoodLogBatchSelectionTests
    {
        [Fact]
        public async Task FailedBatchLeavesTheSelectedDraftAndItsCountVisible()
        {
            var diary = new FakeDiary { FailWrite = true };
            using var viewModel = await OpenSelectedBatchAsync(diary);

            await viewModel.BatchLogSelectedFoodsCommand.ExecuteAsync(null);

            Assert.Equal(1, diary.WriteAttempts);
            Assert.Empty(diary.Saved);
            Assert.True(viewModel.IsEditModalVisible);
            Assert.True(viewModel.IsFastLoggingVisible);
            Assert.True(viewModel.HasSelectedQuickFoods);
            Assert.Equal(2, viewModel.SelectedQuickFoodsCount);
            Assert.Equal(160, viewModel.SelectedQuickFoodsCalories);
            Assert.All(viewModel.RecentIngredients, food => Assert.True(food.IsSelected));
            Assert.True(viewModel.IsStatusVisible);
            Assert.Equal("Nutrition_FoodLog_BatchUnconfirmed", viewModel.StatusMessage);
            Assert.False(viewModel.IsWriting);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task ConfirmedBatchClearsSelectionEvenWhenTheReadBackFails(bool failReadBack)
        {
            var diary = new FakeDiary { FailRead = failReadBack };
            using var viewModel = await OpenSelectedBatchAsync(diary);

            await viewModel.BatchLogSelectedFoodsCommand.ExecuteAsync(null);

            Assert.Equal(1, diary.WriteAttempts);
            Assert.Equal(new[] { "Synthetic oats", "Synthetic yogurt" }, diary.Saved.Select(item => item.Name));
            Assert.False(viewModel.IsEditModalVisible);
            Assert.False(viewModel.IsFastLoggingVisible);
            Assert.False(viewModel.HasSelectedQuickFoods);
            Assert.Equal(0, viewModel.SelectedQuickFoodsCount);
            Assert.All(viewModel.RecentIngredients, food => Assert.False(food.IsSelected));
            Assert.Equal(failReadBack
                ? "Nutrition_FoodLog_SavedButRefreshFailed"
                : "Nutrition_FoodLog_LoggedItemsFormat:2", viewModel.StatusMessage);
        }

        [Fact]
        public async Task ExplicitRetryAfterLostAcknowledgmentUsesOriginalPayloadAndDoesNotDoubleLog()
        {
            var diary = new FakeDiary { LoseFirstAcknowledgment = true };
            using var viewModel = await OpenSelectedBatchAsync(diary);

            await viewModel.BatchLogSelectedFoodsCommand.ExecuteAsync(null);

            Assert.Equal(1, diary.WriteAttempts);
            Assert.Equal(2, diary.Saved.Count);
            Assert.Equal(2, viewModel.SelectedQuickFoodsCount);
            Assert.True(viewModel.IsEditModalVisible);

            // Reopening the meal reloads its shelves. The same selection is still the same intent.
            viewModel.CloseEditModal();
            diary.ReturnReversedShelf = true;
            await viewModel.OpenAddFoodCommand.ExecuteAsync(MealType.Breakfast);
            foreach (var food in viewModel.RecentIngredients)
                viewModel.ToggleQuickFoodSelectionCommand.Execute(food);
            Assert.Equal(1, diary.WriteAttempts);

            await viewModel.BatchLogSelectedFoodsCommand.ExecuteAsync(null);

            Assert.Equal(2, diary.WriteAttempts);
            Assert.Equal(diary.RequestBodies[0], diary.RequestBodies[1]);
            Assert.Equal(2, diary.Saved.Count);
            Assert.False(viewModel.HasSelectedQuickFoods);
        }

        [Fact]
        public async Task ChangedSelectionCannotStartAnotherWriteWhilePreviousOutcomeIsUnknown()
        {
            var diary = new FakeDiary { LoseFirstAcknowledgment = true };
            using var viewModel = await OpenSelectedBatchAsync(diary);

            await viewModel.BatchLogSelectedFoodsCommand.ExecuteAsync(null);
            viewModel.ToggleQuickFoodSelectionCommand.Execute(viewModel.RecentIngredients[0]);
            await viewModel.BatchLogSelectedFoodsCommand.ExecuteAsync(null);

            Assert.Equal(1, diary.WriteAttempts);
            Assert.Equal(2, diary.Saved.Count);
            Assert.Equal(1, viewModel.SelectedQuickFoodsCount);
            Assert.True(viewModel.IsEditModalVisible);
            Assert.Equal("Nutrition_FoodLog_BatchResolvePreviousSelection", viewModel.StatusMessage);
        }

        [Fact]
        public async Task ChangingTheAccountSessionCannotReplayAnOldBatch()
        {
            var diary = new FakeDiary { LoseFirstAcknowledgment = true };
            var accountSessionGate = new AccountSessionGate();
            using var viewModel = await OpenSelectedBatchAsync(diary, accountSessionGate);

            await viewModel.BatchLogSelectedFoodsCommand.ExecuteAsync(null);
            accountSessionGate.MarkChanged();
            await viewModel.BatchLogSelectedFoodsCommand.ExecuteAsync(null);

            Assert.Equal(1, diary.WriteAttempts);
            Assert.Equal(2, diary.Saved.Count);
            Assert.Equal("Ui_Common_Error_SessionExpired", viewModel.StatusMessage);
        }

        [Fact]
        public async Task RejectedBeforeDispatchAllowsACorrectedSelectionToSave()
        {
            var diary = new FakeDiary { RejectFirstAttempt = true };
            using var viewModel = await OpenSelectedBatchAsync(diary);

            await viewModel.BatchLogSelectedFoodsCommand.ExecuteAsync(null);
            Assert.Empty(diary.RequestBodies);
            Assert.Equal("Nutrition_FoodLog_InvalidNutritionValues", viewModel.StatusMessage);
            viewModel.ToggleQuickFoodSelectionCommand.Execute(viewModel.RecentIngredients[0]);
            await viewModel.BatchLogSelectedFoodsCommand.ExecuteAsync(null);

            Assert.Equal(2, diary.WriteAttempts);
            Assert.Single(diary.RequestBodies);
            Assert.Equal("Synthetic yogurt", Assert.Single(diary.Saved).Name);
            Assert.False(viewModel.HasSelectedQuickFoods);
        }

        private static async Task<FoodLogViewModel> OpenSelectedBatchAsync(FakeDiary diary,
            AccountSessionGate? accountSessionGate = null)
        {
            var viewModel = new FoodLogViewModel(diary, new RecipePortionUseCase(), new WaterQuickAddDefaults([250]),
                accountSessionGate: accountSessionGate);
            await viewModel.OpenAddFoodCommand.ExecuteAsync(MealType.Breakfast);
            Assert.Equal(2, viewModel.RecentIngredients.Count);
            foreach (var food in viewModel.RecentIngredients)
                viewModel.ToggleQuickFoodSelectionCommand.Execute(food);
            return viewModel;
        }

        private sealed class FakeDiary : INutritionDailyLogUseCase
        {
            public bool FailWrite { get; init; }
            public bool FailRead { get; init; }
            public bool LoseFirstAcknowledgment { get; init; }
            public bool RejectFirstAttempt { get; init; }
            public bool ReturnReversedShelf { get; set; }
            public List<string> RequestBodies { get; } = [];
            private readonly HashSet<string> _committedBodies = new(StringComparer.Ordinal);
            public int WriteAttempts { get; private set; }
            public IReadOnlyList<LoggedFoodItemDto> Saved { get; private set; } = [];

            public Task BatchSaveFoodItemsAsync(DateOnly date, IReadOnlyList<LoggedFoodItemDto> items,
                CancellationToken cancellationToken = default)
            {
                WriteAttempts++;
                if (RejectFirstAttempt && WriteAttempts == 1)
                    return Task.FromException(new ArgumentException("Synthetic preflight rejection"));
                if (FailWrite) return Task.FromException(new IOException("Synthetic write failure"));
                var body = $"{date:yyyy-MM-dd}:{JsonSerializer.Serialize(items)}";
                RequestBodies.Add(body);
                if (_committedBodies.Add(body))
                    Saved = Saved.Concat(items).ToArray();
                if (LoseFirstAcknowledgment && WriteAttempts == 1)
                    return Task.FromException(new IOException("Synthetic lost acknowledgment after commit"));
                return Task.CompletedTask;
            }

            public Task<DailyNutritionLogSnapshot> GetLogForDateAsync(DateOnly date, CancellationToken cancellationToken = default) =>
                FailRead
                    ? Task.FromException<DailyNutritionLogSnapshot>(new IOException("Synthetic read-back failure"))
                    : Task.FromResult(new DailyNutritionLogSnapshot(Guid.NewGuid(), date, 0, 2000, 110, 220, 60,
                        160, 12, 24, 4, null, default, default, Saved));

            public Task<IReadOnlyList<LoggedFoodItemDto>> GetRecentFoodsAsync(DateOnly date, CancellationToken cancellationToken = default)
            {
                LoggedFoodItemDto[] shelf =
                [
                    new(Guid.NewGuid(), Guid.Empty, MealType.Breakfast, "Synthetic oats", 100, "g", 1, 100, 5, 15, 2, default,
                        [new(101, "Synthetic oat flakes", 80)]),
                    new(Guid.NewGuid(), Guid.Empty, MealType.Breakfast, "Synthetic yogurt", 100, "g", 1, 60, 7, 9, 2, default, [])
                ];
                if (ReturnReversedShelf) Array.Reverse(shelf);
                return Task.FromResult<IReadOnlyList<LoggedFoodItemDto>>(shelf);
            }

            public Task<IReadOnlyList<QuickFoodItemSnapshot>> GetRecentIngredientsAsync(DateOnly date, MealType? mealType,
                CancellationToken cancellationToken = default) => throw Unexpected();

            public Task<IReadOnlyList<QuickFoodItemSnapshot>> GetRecentAcceptedSuggestionsAsync(DateOnly date,
                MealType mealType, CyclePhase phase, CancellationToken cancellationToken = default) =>
                Task.FromResult<IReadOnlyList<QuickFoodItemSnapshot>>([]);

            public Task<CyclePhase> GetPhaseForDateAsync(DateOnly date, CancellationToken cancellationToken = default) =>
                Task.FromResult(default(CyclePhase));

            public Task<LoggedFoodItemDto?> GetFoodItemAsync(Guid id, CancellationToken cancellationToken = default) => throw Unexpected();
            public Task SaveFoodItemAsync(DateOnly date, LoggedFoodItemDto item, bool requireExisting = false,
                CancellationToken cancellationToken = default) => throw Unexpected();
            public Task DeleteFoodItemAsync(Guid itemId, CancellationToken cancellationToken = default) => throw Unexpected();
            public Task<int> CopyPreviousMealAsync(DateOnly sourceDate, DateOnly targetDate, MealType mealType,
                CancellationToken cancellationToken = default) => throw Unexpected();
            public Task<int> CopyEntireDayAsync(DateOnly sourceDate, DateOnly targetDate,
                CancellationToken cancellationToken = default) => throw Unexpected();
            public Task ReLogFoodAsync(DateOnly date, MealType mealType, QuickFoodItemSnapshot quickItem,
                LoggedFoodItemDto draft, CancellationToken cancellationToken = default) => throw Unexpected();
            public Task UpdateWaterIntakeAsync(DateOnly date, int waterIntakeMl, CancellationToken cancellationToken = default) => throw Unexpected();
            public Task UpdateNotesAsync(DateOnly date, string? notes, CancellationToken cancellationToken = default) => throw Unexpected();
            public Task<IReadOnlyList<FastLookupFoodItemDto>> SearchLocalFoodsAsync(string query, int maxResults = 12,
                CancellationToken cancellationToken = default) => throw Unexpected();
            public Task<IReadOnlyList<FastLookupFoodItemDto>> SearchOnlineFoodsAsync(string query, int maxResults = 12,
                CancellationToken cancellationToken = default) => throw Unexpected();
            public GenericFoodSearchQueryValidationDto ValidateOnlineFoodSearchQuery(string? query) => throw Unexpected();

            private static InvalidOperationException Unexpected() => new("The batch flow called an unexpected operation.");
        }
    }
}

namespace MuscleCuties.UI.ViewModels.Nutrition
{
    internal static class MainThread
    {
        public static Task InvokeOnMainThreadAsync(Action action)
        {
            action();
            return Task.CompletedTask;
        }
    }
}
