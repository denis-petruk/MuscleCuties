using MuscleCuties.Core.Models.Enums.Nutrition;
using MuscleCuties.UI.Models.UI.Nutrition;
using MuscleCuties.UI.Services.Nutrition;
using MuscleCuties.UI.ViewModels.Nutrition;
using MuscleCuties.UseCases.Features.Caching;
using MuscleCuties.UseCases.Features.Nutrition.DailyLog;
using MuscleCuties.UseCases.Features.Nutrition.Recipes;
using Xunit;

namespace MuscleCuties.Mobile.Contracts.Tests
{
    /// <summary>The food log's day copy paints first and the live answer replaces it. A copy from another day never
    /// shows, and a failed live read keeps the saved copy instead of an error.</summary>
    public sealed class FoodLogDaySnapshotTests
    {
        private static readonly Guid AccountId = Guid.Parse("0a1b2c3d-4e5f-4a6b-8c7d-9e0f1a2b3c4d");

        [Fact]
        public async Task SavedDayStaysOnScreenWhenTheLiveReadFails()
        {
            var today = DateOnly.FromDateTime(DateTime.Today);
            var cache = new TestSnapshotCache();
            cache.SeedScreen(AccountId, "food-log-day", today, Day(today, "Cached oats"));
            var diary = new TodayFlowsWorkflowTests.FakeDiary { FailRead = true };
            using var vm = Create(diary, cache);

            await vm.InitializeAsync();

            Assert.False(vm.IsLoadError);
            Assert.Equal("Cached oats", Assert.Single(vm.BreakfastSection.Items).Name);
        }

        [Fact]
        public async Task TheLiveAnswerReplacesTheSavedDay()
        {
            var today = DateOnly.FromDateTime(DateTime.Today);
            var cache = new TestSnapshotCache();
            cache.SeedScreen(AccountId, "food-log-day", today, Day(today, "Cached oats"));
            var diary = new TodayFlowsWorkflowTests.FakeDiary();
            using var vm = Create(diary, cache);

            await vm.InitializeAsync();

            Assert.Empty(vm.BreakfastSection.Items);
            Assert.True(cache.Saves >= 1, "the live day was saved for the next open");
        }

        [Fact]
        public async Task AnotherDaysCopyIsNeverShownAsToday()
        {
            var today = DateOnly.FromDateTime(DateTime.Today);
            var cache = new TestSnapshotCache();
            cache.SeedScreen(AccountId, "food-log-day", today.AddDays(-1), Day(today.AddDays(-1), "Yesterday's soup"));
            var diary = new TodayFlowsWorkflowTests.FakeDiary();
            using var vm = Create(diary, cache);

            await vm.InitializeAsync();

            Assert.DoesNotContain(vm.BreakfastSection.Items, item => item.Name == "Yesterday's soup");
        }

        [Fact]
        public async Task SavedWaterStaysWhenTheLiveWaterReadFails()
        {
            var today = DateOnly.FromDateTime(DateTime.Today);
            var cache = new TestSnapshotCache();
            cache.SeedScreen(AccountId, "hydration-day", today, WaterDay(today, 750));
            using var vm = Create(new TodayFlowsWorkflowTests.FakeDiary(), cache, new FailingHydrationClient(AccountId));

            await vm.InitializeAsync();

            Assert.Equal(750, Assert.Single(vm.HydrationEntries).Millilitres);
        }

        [Fact]
        public async Task AnotherDaysWaterIsNeverPainted()
        {
            var today = DateOnly.FromDateTime(DateTime.Today);
            var cache = new TestSnapshotCache();
            cache.SeedScreen(AccountId, "hydration-day", today.AddDays(-1), WaterDay(today.AddDays(-1), 750));
            using var vm = Create(new TodayFlowsWorkflowTests.FakeDiary(), cache, new FailingHydrationClient(AccountId));

            await vm.InitializeAsync();

            Assert.Empty(vm.HydrationEntries);
        }

        [Fact]
        public async Task TheLiveWaterReplacesTheSavedWaterAndIsSaved()
        {
            var today = DateOnly.FromDateTime(DateTime.Today);
            var cache = new TestSnapshotCache();
            cache.SeedScreen(AccountId, "hydration-day", today, WaterDay(today, 750));
            using var vm = Create(new TodayFlowsWorkflowTests.FakeDiary(), cache,
                new TodayFlowsWorkflowTests.FakeHydrationClient(AccountId));

            await vm.InitializeAsync();

            Assert.Equal(500, Assert.Single(vm.HydrationEntries).Millilitres);
            Assert.True(cache.Saves >= 1);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task ANoteTypedWhileTheSavedDayIsShownOutlivesTheAnswer(bool dayChanged)
        {
            var today = DateOnly.FromDateTime(DateTime.Today);
            var saved = Day(today, "Cached oats") with { Notes = "Old note" };
            var cache = new TestSnapshotCache();
            cache.SeedScreen(AccountId, "food-log-day", today, saved);
            var diary = new TodayFlowsWorkflowTests.FakeDiary { DayGate = new() };
            using var vm = Create(diary, cache);
            var load = vm.InitializeAsync();
            for (var attempt = 0; attempt < 200 && vm.BreakfastSection.Items.Count == 0; attempt++) await Task.Delay(5);
            var row = Assert.Single(vm.BreakfastSection.Items);

            vm.NotesText = "Slept badly, still";
            // The same day comes back as new objects, as it does from the server.
            diary.DayGate.SetResult(dayChanged ? Day(today, "Fresh oats") with { Notes = "Old note" }
                : saved with { Entries = [.. saved.Entries.Select(entry => entry with { })] });
            await load;

            Assert.Equal("Slept badly, still", vm.NotesText);
            Assert.True(vm.CanSaveNotes);
            Assert.Equal(!dayChanged, ReferenceEquals(row, Assert.Single(vm.BreakfastSection.Items)));

            // Another day shows its own note.
            diary.DayGate = new();
            diary.DayGate.SetResult(Day(today.AddDays(-1), "Soup") with { Notes = "Other day" });
            await vm.SelectDateCommand.ExecuteAsync(vm.DateStripDays.First(day => day.Date == today.AddDays(-1)));
            Assert.Equal("Other day", vm.NotesText);
        }

        private static HydrationDay WaterDay(DateOnly date, int millilitres) =>
            new(AccountId, date, millilitres, [new HydrationEntry(Guid.NewGuid(), millilitres, 1)], "v1");

        /// <summary>A hydration client whose live read always fails, as on a dropped connection.</summary>
        private sealed class FailingHydrationClient(Guid account) : HydrationClient(null!, null!)
        {
            public override Task<Guid> RequireAccountAsync(CancellationToken ct) => Task.FromResult(account);

            public override Task<HydrationDay> ReadDayAsync(DateOnly date, CancellationToken ct) =>
                Task.FromException<HydrationDay>(new HttpRequestException("Synthetic offline read"));
        }

        private static FoodLogViewModel Create(TodayFlowsWorkflowTests.FakeDiary diary, TestSnapshotCache cache,
            HydrationClient? hydration = null) =>
            new(diary, new RecipePortionUseCase(), new WaterQuickAddDefaults([250]),
                hydrationClient: hydration,
                snapshotCache: cache,
                accountIdProvider: _ => Task.FromResult<Guid?>(AccountId),
                clock: TimeProvider.System);

        private static DailyNutritionLogSnapshot Day(DateOnly date, string foodName) => new(
            Guid.NewGuid(), date, 0, 2000, 130, 220, 65, 60, 4, 8, 2, null, DateTime.UtcNow, DateTime.UtcNow,
            [new LoggedFoodItemDto(Guid.NewGuid(), Guid.NewGuid(), MealType.Breakfast, foodName, 40, "g", 1,
                60, 4, 8, 2, DateTime.UtcNow, [])]);
    }
}
