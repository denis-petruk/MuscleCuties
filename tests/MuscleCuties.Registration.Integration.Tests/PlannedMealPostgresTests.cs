using Microsoft.EntityFrameworkCore;
using MuscleCuties.Core.Domain.Nutrition.Planning;
using MuscleCuties.Core.Models.Enums.Cycle;
using MuscleCuties.Core.Models.Enums.Nutrition;
using MuscleCuties.Core.Models.Nutrition.Planning;
using MuscleCuties.Infrastructure.PostgreSql.Models.App;
using MuscleCuties.Infrastructure.PostgreSql.Models.Catalog;
using MuscleCuties.Infrastructure.PostgreSql.Nutrition.Diary;
using MuscleCuties.Infrastructure.PostgreSql.Nutrition.Overview;
using MuscleCuties.Infrastructure.PostgreSql.Nutrition.Targets;
using MuscleCuties.Infrastructure.PostgreSql.Persistence;
using MuscleCuties.UseCases.Features.Nutrition.Diary;
using MuscleCuties.UseCases.Features.Nutrition.Diary.Contracts;
using MuscleCuties.UseCases.Features.Nutrition.Overview.Contracts;
using MuscleCuties.UseCases.Features.Nutrition.Targets;
using Npgsql;
using Xunit;

namespace MuscleCuties.Registration.Integration.Tests;

/// <summary>
/// The day planner wired to PostgreSQL: a planned meal keeps its micronutrients once logged, the stored dietary
/// tags reach the plan, unreadable tags serve nothing, and a refreshed dish changes only its own meal.
/// Runs only against a disposable database whose name starts with mc_test_. MC_PLANNED_MEAL_TEST_DATABASE may pin the exact name.
/// </summary>
public sealed class PlannedMealPostgresTests
{
    private const string ConnectionVariable = "MC_REGISTRATION_WRITE_TEST_POSTGRES";
    private const string DatabaseVariable = "MC_PLANNED_MEAL_TEST_DATABASE";
    private const float Tolerance = 0.01f;

    [PostgresFact]
    public async Task LoggedPlannedMealKeepsItsMicronutrients()
    {
        await using var database = await OpenAsync();
        var userId = Guid.NewGuid();
        var date = DateOnly.FromDateTime(DateTime.UtcNow);
        var store = new PostgresNutritionOverviewStore(database, new SyntheticTargetStore(), new PlanFoodIdCache());
        await CreateUserAsync(database, userId);
        try
        {
            await EnsurePlannerCatalogAsync(database);
            var plan = await store.GetDayMealPlanAsync(userId, date, "Savoury");
            var dinner = plan.Single(item => item.MealType == "Dinner");
            var suggestion = Assert.IsType<MealSuggestionDto>(dinner.Suggestion);
            Assert.All(suggestion.Components, component => Assert.True(component.FoodItemId > 0, component.Name));

            // Logged with its sides, as the app does: the planned nutrients include them.
            await store.LogMealAsync(userId, LogRequest(date, dinner));

            var overview = await store.GetOverviewAsync(userId, date, "Savoury");
            var logged = overview.Micronutrients.ToDictionary(m => m.Name, m => m.Amount);
            foreach (var expected in suggestion.Micronutrients!)
            {
                if (expected.Amount <= 0f)
                    continue;
                Assert.True(logged[expected.Name] > 0f, $"{expected.Name} lost after logging.");
                Assert.InRange(logged[expected.Name], expected.Amount * (1 - Tolerance), expected.Amount * (1 + Tolerance));
            }
        }
        finally
        {
            await DeleteUserAsync(database, userId);
        }
    }

    [PostgresFact]
    public async Task StoredDietaryTagsReachEveryPlannedDay()
    {
        await using var database = await OpenAsync();
        var userId = Guid.NewGuid();
        var store = new PostgresNutritionOverviewStore(database,
            new SyntheticTargetStore(dietaryTags: "Vegan,GlutenFree"), new PlanFoodIdCache());
        await CreateUserAsync(database, userId);
        try
        {
            await EnsurePlannerCatalogAsync(database);
            var catalog = MealPlanCatalog.Embedded;
            var allowedNames = catalog.Foods
                .Where(food => !food.Diet.MeatOrFish && !food.Diet.Animal && !food.Diet.Gluten)
                .Select(food => food.Name).ToHashSet(StringComparer.Ordinal);
            var start = DateOnly.FromDateTime(DateTime.UtcNow);
            for (var day = 0; day < 7; day++)
            {
                var items = await store.GetDayMealPlanAsync(userId, start.AddDays(day), "Savoury");
                foreach (var item in items.Where(item => item.Suggestion is not null))
                    Assert.All(item.Suggestion!.Components, component => Assert.Contains(component.Name, allowedNames));
            }
        }
        finally
        {
            await DeleteUserAsync(database, userId);
        }
    }

    [PostgresFact]
    public async Task UnreadableDietaryTagsServeNoPlan()
    {
        await using var database = await OpenAsync();
        var userId = Guid.NewGuid();
        var store = new PostgresNutritionOverviewStore(database,
            new SyntheticTargetStore(dietaryTags: "Vegan,Paleo"), new PlanFoodIdCache());
        await CreateUserAsync(database, userId);
        try
        {
            await EnsurePlannerCatalogAsync(database);
            var items = await store.GetDayMealPlanAsync(userId, DateOnly.FromDateTime(DateTime.UtcNow), "Savoury");

            Assert.All(items, item =>
            {
                Assert.Null(item.Suggestion);
                Assert.False(string.IsNullOrWhiteSpace(item.ErrorMessage));
            });
        }
        finally
        {
            await DeleteUserAsync(database, userId);
        }
    }

    [PostgresFact]
    public async Task RefreshChangesOnlyTheRequestedMeal()
    {
        await using var database = await OpenAsync();
        var userId = Guid.NewGuid();
        var date = DateOnly.FromDateTime(DateTime.UtcNow);
        var store = new PostgresNutritionOverviewStore(database, new SyntheticTargetStore(), new PlanFoodIdCache());
        await CreateUserAsync(database, userId);
        try
        {
            await EnsurePlannerCatalogAsync(database);
            var items = await store.GetDayMealPlanAsync(userId, date, "Savoury");
            var dinner = items.Single(item => item.MealType == "Dinner");
            var lunch = items.Single(item => item.MealType == "Lunch");

            var refreshed = await store.RefreshDayMealAsync(userId, dinner, date, "Savoury");

            Assert.NotEqual(dinner.Suggestion!.RecipeId, refreshed.Suggestion!.RecipeId);
            Assert.Equal(lunch.Suggestion!.RecipeId, items.Single(item => item.MealType == "Lunch").Suggestion!.RecipeId);
            var again = await store.GetDayMealPlanAsync(userId, date, "Savoury");
            Assert.Equal(lunch.Suggestion!.RecipeId, again.Single(item => item.MealType == "Lunch").Suggestion!.RecipeId);
        }
        finally
        {
            await DeleteUserAsync(database, userId);
        }
    }

    [PostgresFact]
    public async Task TheWholePlannedDayLoggedWithSidesMatchesThePlan()
    {
        const float dayTolerance = 0.02f;
        await using var database = await OpenAsync();
        var userId = Guid.NewGuid();
        var date = DateOnly.FromDateTime(DateTime.UtcNow);
        var store = new PostgresNutritionOverviewStore(database, new SyntheticTargetStore(), new PlanFoodIdCache());
        await CreateUserAsync(database, userId);
        try
        {
            await EnsurePlannerCatalogAsync(database);
            var plan = await store.GetDayMealPlanAsync(userId, date, "Savoury");
            Assert.Equal(4, plan.Count);
            foreach (var item in plan)
            {
                var request = LogRequest(date, item);
                await store.LogMealAsync(userId, request);
                // The same request sent again stores nothing new.
                await store.LogMealAsync(userId, request);
            }

            var overview = await store.GetOverviewAsync(userId, date, "Savoury");

            Assert.Equal(4, overview.Meals.Count);
            var logged = overview.Micronutrients.ToDictionary(m => m.Name, m => m.Amount);
            foreach (var expected in plan[0].DayMicronutrients!)
                Assert.InRange(logged[expected.Name], expected.Amount * (1 - dayTolerance), expected.Amount * (1 + dayTolerance));
            var calories = plan.Sum(item => item.Suggestion!.Calories);
            Assert.InRange(overview.Consumed.Calories, calories * (1 - dayTolerance), calories * (1 + dayTolerance));

            var after = await store.GetDayMealPlanAsync(userId, date, "Savoury");
            Assert.All(after, item => Assert.True(item.IsAlreadyLogged && item.Suggestion is null));
        }
        finally
        {
            await DeleteUserAsync(database, userId);
        }
    }

    [PostgresFact]
    public async Task RemovingALoggedMealTakesAllOfItAndOnlyFromItsOwner()
    {
        await using var database = await OpenAsync();
        var userId = Guid.NewGuid();
        var date = DateOnly.FromDateTime(DateTime.UtcNow);
        var store = new PostgresNutritionOverviewStore(database, new SyntheticTargetStore(dietaryTags: "Vegetarian"), new PlanFoodIdCache());
        await CreateUserAsync(database, userId);
        try
        {
            await EnsurePlannerCatalogAsync(database);
            var plan = await store.GetDayMealPlanAsync(userId, date, "Savoury");
            var lunch = LogRequest(date, plan.Single(item => item.MealType == "Lunch"));
            await store.LogMealAsync(userId, lunch);

            await store.DeleteMealAsync(Guid.NewGuid(), lunch.RequestId!.Value);
            Assert.Single((await store.GetOverviewAsync(userId, date, "Savoury")).Meals);

            await store.DeleteMealAsync(userId, lunch.RequestId.Value);
            await store.DeleteMealAsync(userId, lunch.RequestId.Value);

            var overview = await store.GetOverviewAsync(userId, date, "Savoury");
            Assert.Empty(overview.Meals);
            // The app compares these two with a saved plan to know whether the plan still fits.
            Assert.Equal("Vegetarian", overview.DietaryTags);
            Assert.All(plan, item => Assert.Equal(overview.Targets.Calories, item.DailyCaloriesTarget, 0.5f));
            Assert.Equal(0f, overview.Consumed.Calories);
            Assert.False((await store.GetDayMealPlanAsync(userId, date, "Savoury")).Single(item => item.MealType == "Lunch").IsAlreadyLogged);
        }
        finally
        {
            await DeleteUserAsync(database, userId);
        }
    }

    [PostgresFact]
    public async Task AnotherDishNeverRepeatsARefusedOneAndThenStartsOver()
    {
        await using var database = await OpenAsync();
        var userId = Guid.NewGuid();
        var date = DateOnly.FromDateTime(DateTime.UtcNow);
        var store = new PostgresNutritionOverviewStore(database, new SyntheticTargetStore(), new PlanFoodIdCache());
        await CreateUserAsync(database, userId);
        try
        {
            await EnsurePlannerCatalogAsync(database);
            var plan = await store.GetDayMealPlanAsync(userId, date, "Savoury");
            var snack = plan.Single(item => item.MealType == "Snack");
            var others = plan.Where(item => item != snack).Select(OnScreen).ToList();
            var refused = new List<string> { snack.Suggestion!.RecipeId };
            var startedOver = false;
            var dishes = RecipesOf("Snack").Count;
            for (var press = 0; press < dishes && !startedOver; press++)
            {
                // An id the catalog does not know is ignored.
                var answer = await store.RefreshDayMealAsync(userId,
                    snack with { Suggestion = null, RefusedRecipeIds = ["unknown-dish", .. refused], OtherMeals = others }, date, "Savoury");
                Assert.NotNull(answer.Suggestion);
                Assert.NotEqual(refused[^1], answer.Suggestion.RecipeId);
                startedOver = refused.Contains(answer.Suggestion.RecipeId);
                if (!startedOver) refused.Add(answer.Suggestion.RecipeId);
            }

            Assert.True(startedOver, "The choice never started over.");
            Assert.True(refused.Count > 2, $"Only {refused.Count} dishes were offered.");
        }
        finally
        {
            await DeleteUserAsync(database, userId);
        }
    }

    /// <summary>Two and three swaps in a row, each planned around what is on screen after the previous one: the answer's day
    /// is exactly the four dishes on screen, and it meets every goal whenever any dish for that slot could.</summary>
    [PostgresFact]
    public async Task SwapsInARowKeepTheDayOnItsGoals()
    {
        await using var database = await OpenAsync();
        var start = DateOnly.FromDateTime(DateTime.UtcNow);
        foreach (var diet in new[] { "", "Vegan" })
        {
            var userId = Guid.NewGuid();
            var store = new PostgresNutritionOverviewStore(database, new SyntheticTargetStore(dietaryTags: diet), new PlanFoodIdCache());
            await CreateUserAsync(database, userId);
            try
            {
                await EnsurePlannerCatalogAsync(database);
                for (var day = 0; day < 4; day++)
                {
                    var date = start.AddDays(day);
                    var screen = (await store.GetDayMealPlanAsync(userId, date, "Savoury")).ToDictionary(item => item.MealType);
                    foreach (var slot in new[] { "Lunch", "Dinner", "Snack" })
                    {
                        DayMealPlanItemDto Request(IReadOnlyList<string> refused) => screen[slot] with
                        {
                            Suggestion = null,
                            RefusedRecipeIds = refused,
                            OtherMeals = screen.Values.Where(item => item.MealType != slot).Select(OnScreen).ToList()
                        };
                        var old = screen[slot].Suggestion!.RecipeId;
                        var answer = await store.RefreshDayMealAsync(userId, Request([old]), date, "Savoury");
                        Assert.NotEqual(old, answer.Suggestion!.RecipeId);

                        if (!answer.DayMeetsMicronutrientFloor)
                        {
                            var all = RecipesOf(slot);
                            foreach (var candidate in all.Where(id => id != old))
                            {
                                var only = await store.RefreshDayMealAsync(userId, Request([.. all.Where(id => id != candidate && id != old), old]), date, "Savoury");
                                // A dish that reaches the vitamins by overshooting calories or fat does not meet every goal.
                                Assert.False(only.Suggestion?.RecipeId == candidate && only.DayMeetsMicronutrientFloor && MeetsMacros(screen, slot, only),
                                    $"{diet} {date:yyyy-MM-dd} {slot}: {candidate} meets every goal, {answer.Suggestion.RecipeId} does not.");
                            }
                        }

                        screen[slot] = answer;
                        foreach (var total in answer.DayMicronutrients!)
                        {
                            var sum = screen.Values.Sum(item => item.Suggestion!.Micronutrients!.Single(own => own.Name == total.Name).Amount);
                            Assert.InRange(total.Amount, sum * 0.98f - 0.01f, sum * 1.02f + 0.01f);
                        }
                    }
                }
            }
            finally
            {
                await DeleteUserAsync(database, userId);
            }
        }
    }

    [PostgresFact]
    public async Task LinkedDiaryEntryCountsItsMicronutrientsInTheDay()
    {
        await using var database = await OpenAsync();
        var userId = Guid.NewGuid();
        var date = DateOnly.FromDateTime(DateTime.UtcNow);
        var store = new PostgresNutritionOverviewStore(database, new SyntheticTargetStore(), new PlanFoodIdCache());
        await CreateUserAsync(database, userId);
        try
        {
            await EnsurePlannerCatalogAsync(database);
            var food = MealPlanCatalog.Embedded.Foods.First(candidate => (candidate.Per100g[(int)PlanNutrient.VitaminC] ?? 0f) > 50f);
            var diary = new PostgresNutritionDiaryStore(database, TimeProvider.System, new PostgresIdempotencyExecutor());
            await diary.SaveManualEntryAsync(userId, new SaveNutritionDiaryEntry(null, date, MuscleCuties.UseCases.Features.Nutrition.Diary.Contracts.MealType.Lunch,
                food.Name, 200, "g", 1, 200, 20, 20, 10, DateTime.UtcNow, CatalogFoodSeedCode: food.SeedCode), CancellationToken.None);

            var overview = await store.GetOverviewAsync(userId, date, "Savoury");

            var vitaminC = overview.Micronutrients.Single(m => m.Name == "Vitamin C").Amount;
            var expected = food.Per100g[(int)PlanNutrient.VitaminC]!.Value * 2f;
            Assert.InRange(vitaminC, expected * (1 - Tolerance), expected * (1 + Tolerance));
            Assert.Equal(1, overview.MicronutrientCoverage!.CoveredItemCount);
            Assert.Equal(0, overview.MicronutrientCoverage!.UncoveredItemCount);
        }
        finally
        {
            await DeleteUserAsync(database, userId);
        }
    }

    [PostgresFact]
    public async Task LinkedFoodWithUnknownNutrientIsPartialCoverageNotZero()
    {
        await using var database = await OpenAsync();
        var userId = Guid.NewGuid();
        var date = DateOnly.FromDateTime(DateTime.UtcNow);
        var store = new PostgresNutritionOverviewStore(database, new SyntheticTargetStore(), new PlanFoodIdCache());
        await CreateUserAsync(database, userId);
        try
        {
            await EnsurePlannerCatalogAsync(database);
            var food = MealPlanCatalog.Embedded.Foods.First(candidate => candidate.Per100g[(int)PlanNutrient.VitaminD] is null);
            var diary = new PostgresNutritionDiaryStore(database, TimeProvider.System, new PostgresIdempotencyExecutor());
            await diary.SaveManualEntryAsync(userId, new SaveNutritionDiaryEntry(null, date,
                MuscleCuties.UseCases.Features.Nutrition.Diary.Contracts.MealType.Lunch,
                food.Name, 100, "g", 1, 100, 10, 10, 5, DateTime.UtcNow, CatalogFoodSeedCode: food.SeedCode), CancellationToken.None);

            var overview = await store.GetOverviewAsync(userId, date, "Savoury");

            Assert.Equal("Unavailable", overview.MicronutrientCoverage!.Status);
            Assert.Equal(1, overview.MicronutrientCoverage.UncoveredItemCount);
            Assert.Contains(food.Name, overview.MicronutrientCoverage.UnavailableItemNames);
        }
        finally
        {
            await DeleteUserAsync(database, userId);
        }
    }

    private static bool MeetsMacros(Dictionary<string, DayMealPlanItemDto> screen, string slot, DayMealPlanItemDto answer)
    {
        var day = screen.Where(item => item.Key != slot).Select(item => item.Value.Suggestion!).Append(answer.Suggestion!).ToList();
        const float calories = 2000f;
        return Within(day.Sum(meal => meal.Calories), calories, 0.05f) && day.Sum(meal => meal.Protein) >= calories * 0.25f / 4f * 0.90f &&
               Within(day.Sum(meal => meal.Carbs), calories * 0.45f / 4f, 0.10f) && Within(day.Sum(meal => meal.Fats), calories * 0.30f / 9f, 0.10f);

        static bool Within(float actual, float target, float tolerance) => Math.Abs(actual / target - 1f) <= tolerance;
    }

    private static List<string> RecipesOf(string slot) =>
        MealPlanCatalog.Embedded.RecipesById.Values.Where(recipe => recipe.MealType == slot).Select(recipe => recipe.Id).ToList();

    /// <summary>The command the app sends for one tap on a planned meal: its foods and its sides, per 100 g.</summary>
    internal static LogMealRequest LogRequest(DateOnly date, DayMealPlanItemDto item)
    {
        var dish = item.Suggestion!;
        var foods = dish.Components.Select(food => new MealIngredientInputDto(food.FoodItemId, food.Name, food.Grams, food.Grams, "g",
            food.Calories, food.Protein, food.Carbs, food.Fats, string.Empty));
        var sides = (dish.Sides ?? []).Select(side => new MealIngredientInputDto(side.FoodItemId, side.Name, side.Grams, side.Grams, "g",
            side.Calories * 100f / side.Grams, side.Protein * 100f / side.Grams, side.Carbs * 100f / side.Grams,
            side.Fats * 100f / side.Grams, string.Empty));
        return new LogMealRequest(date, item.MealType, TimeSpan.FromHours(12), foods.Concat(sides).ToList(), dish.ConceptName,
            RequestId: Guid.CreateVersion7());
    }

    internal static PlannedSlotDto OnScreen(DayMealPlanItemDto item) => new(item.MealType, item.Suggestion!.RecipeId,
        item.Suggestion.Components.Select(food => new PlannedPortionDto(food.FoodItemId, food.Grams)).ToList(),
        (item.Suggestion.Sides ?? []).Select(side => new PlannedSidePortionDto(side.SideId, side.FoodItemId, side.Grams)).ToList());

    internal static async Task<PostgresDbContext> OpenAsync()
    {
        var connectionString = TestPostgresConnection.Require("mc_test_", ConnectionVariable);
        var connection = new NpgsqlConnectionStringBuilder(connectionString);
        // The name is pinned only when the owner sets MC_PLANNED_MEAL_TEST_DATABASE; otherwise any mc_test_ database.
        var pinned = Environment.GetEnvironmentVariable(DatabaseVariable);
        if (!string.IsNullOrWhiteSpace(pinned))
            Assert.Equal(pinned, connection.Database);
        return new PostgresDbContext(new DbContextOptionsBuilder<PostgresDbContext>()
            .UseNpgsql(connection.ConnectionString).Options);
    }

    internal static async Task CreateUserAsync(PostgresDbContext database, Guid userId)
    {
        var now = DateTime.UtcNow;
        await SyntheticTenantSession.SetAsync(database, userId);
        database.Users.Add(new UserRecord
        {
            Id = userId,
            Email = $"planner-{userId:N}@example.invalid",
            Username = $"planner_{userId:N}",
            CredentialType = "Password",
            PasswordHash = "synthetic-hash",
            CreatedAt = now,
            UpdatedAt = now,
            IsOnboardingComplete = true
        });
        await database.SaveChangesAsync();
    }

    internal static Task DeleteUserAsync(PostgresDbContext database, Guid userId) =>
        database.Users.Where(user => user.Id == userId).ExecuteDeleteAsync();

    /// <summary>Writes the embedded planner foods into the catalog by seed code, once per database.</summary>
    internal static async Task EnsurePlannerCatalogAsync(PostgresDbContext database)
    {
        var catalog = MealPlanCatalog.Embedded;
        var codes = catalog.Foods.Select(food => food.SeedCode).ToArray();
        var existing = await database.CatalogFoodItems.Where(food => codes.Contains(food.SeedCode))
            .Select(food => food.SeedCode).ToListAsync();
        var now = DateTime.UtcNow;
        foreach (var food in catalog.Foods.Where(food => !existing.Contains(food.SeedCode)))
        {
            decimal? N(PlanNutrient nutrient) => food.Per100g[(int)nutrient] is { } value ? (decimal)value : null;
            database.CatalogFoodItems.Add(new FoodItem
            {
                SeedCode = food.SeedCode,
                Name = food.Name,
                Calories = N(PlanNutrient.Calories),
                Protein = N(PlanNutrient.Protein),
                Carbs = N(PlanNutrient.Carbs),
                Fats = N(PlanNutrient.Fats),
                Fiber = N(PlanNutrient.Fiber),
                VitaminA = N(PlanNutrient.VitaminA),
                VitaminC = N(PlanNutrient.VitaminC),
                VitaminD = N(PlanNutrient.VitaminD),
                VitaminB6 = N(PlanNutrient.VitaminB6),
                VitaminB12 = N(PlanNutrient.VitaminB12),
                Folate = N(PlanNutrient.Folate),
                Calcium = N(PlanNutrient.Calcium),
                Iron = N(PlanNutrient.Iron),
                Magnesium = N(PlanNutrient.Magnesium),
                Zinc = N(PlanNutrient.Zinc),
                Potassium = N(PlanNutrient.Potassium),
                FdcId = food.FdcId,
                DataType = "Foundation",
                CreatedAt = now,
                UpdatedAt = now
            });
        }
        await database.SaveChangesAsync();
    }

    internal sealed class SyntheticTargetStore(float calories = 2000f, string dietaryTags = "")
        : IServerNutritionTargetProjectionStore
    {
        public Task<ServerNutritionTargetProjection> LoadAsync(Guid userId, DateOnly date, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(new ServerNutritionTargetProjection(calories, calories * 0.25f / 4f,
                calories * 0.45f / 4f, calories * 0.30f / 9f, "Synthetic", "Synthetic", null, null, null, null, null,
                false, false, CyclePhase.Unknown, "Unknown", "Synthetic", null, dietaryTags));
        }
    }
}
