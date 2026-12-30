using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.Tokens;
using MuscleCuties.Server;
using MuscleCuties.UseCases.Features.Account.Authentication;
using MuscleCuties.UseCases.Features.Nutrition.Overview.Contracts;
using MuscleCuties.UseCases.Features.Nutrition.Targets;
using Xunit;

namespace MuscleCuties.Registration.Integration.Tests;

/// <summary>The meal plan over HTTP: swaps in a row around the meals on screen, an older app's request, the bounds, and
/// logging and removing one planned meal.</summary>
public sealed class PlannedMealHttpPostgresTests
{
    private const string SigningKey = "synthetic-meal-plan-key-for-tests-only-32";
    private const string Issuer = "SyntheticPlanServer";
    private const string Audience = "SyntheticPlanClient";

    [PostgresFact]
    public async Task SwapsLoggingAndUndoWorkOverHttp()
    {
        await using var database = await PlannedMealPostgresTests.OpenAsync();
        var userId = Guid.NewGuid();
        await PlannedMealPostgresTests.CreateUserAsync(database, userId);
        try
        {
            await PlannedMealPostgresTests.EnsurePlannerCatalogAsync(database);
            await using var app = BuildApp();
            await app.StartAsync();
            using var http = app.GetTestClient();
            http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", CreateAccessToken(userId));
            var date = DateOnly.FromDateTime(DateTime.UtcNow);
            var query = $"date={date:yyyy-MM-dd}&breakfastPreference=Savoury";
            var refresh = $"/api/v1/nutrition/meal-plan/refresh?{query}";

            async Task<Dictionary<string, DayMealPlanItemDto>> PlanAsync() =>
                (await http.GetFromJsonAsync<List<DayMealPlanItemDto>>($"/api/v1/nutrition/meal-plan?{query}"))!.ToDictionary(item => item.MealType);
            async Task<DayMealPlanItemDto> SwapAsync(DayMealPlanItemDto request)
            {
                using var response = await http.PostAsJsonAsync(refresh, request);
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                return (await response.Content.ReadFromJsonAsync<DayMealPlanItemDto>())!;
            }

            var screen = await PlanAsync();
            // An app from before this change sends neither list and still gets another dish.
            var older = await SwapAsync(screen["Lunch"] with { Suggestion = null });
            Assert.NotEqual(screen["Lunch"].Suggestion!.RecipeId, older.Suggestion!.RecipeId);

            foreach (var slot in new[] { "Lunch", "Dinner", "Snack" })
            {
                var answer = await SwapAsync(screen[slot] with
                {
                    Suggestion = null,
                    RefusedRecipeIds = [screen[slot].Suggestion!.RecipeId],
                    OtherMeals = screen.Values.Where(item => item.MealType != slot).Select(PlannedMealPostgresTests.OnScreen).ToList()
                });
                Assert.NotEqual(screen[slot].Suggestion!.RecipeId, answer.Suggestion!.RecipeId);
                screen[slot] = answer;
                foreach (var total in answer.DayMicronutrients!)
                {
                    var sum = screen.Values.Sum(item => item.Suggestion!.Micronutrients!.Single(own => own.Name == total.Name).Amount);
                    Assert.InRange(total.Amount, sum * 0.98f - 0.01f, sum * 1.02f + 0.01f);
                }
            }

            using (var tooMany = await http.PostAsJsonAsync(refresh, screen["Lunch"] with
                   { Suggestion = null, RefusedRecipeIds = Enumerable.Repeat("dish", 201).ToList() }))
                Assert.Equal(HttpStatusCode.BadRequest, tooMany.StatusCode);

            var ideas = $"/api/v1/nutrition/suggestions?mealType=Dinner&{query}";
            var first = (await http.GetFromJsonAsync<List<MealSuggestionDto>>(ideas))!;
            var next = (await http.GetFromJsonAsync<List<MealSuggestionDto>>(ideas + string.Concat(first.Select(idea => $"&exclude={idea.RecipeId}"))))!;
            Assert.NotEmpty(next);
            Assert.Empty(next.Select(idea => idea.RecipeId).Intersect(first.Select(idea => idea.RecipeId)));

            var log = PlannedMealPostgresTests.LogRequest(date, screen["Dinner"]);
            for (var attempt = 0; attempt < 2; attempt++)
                using (var saved = await http.PostAsJsonAsync("/api/v1/nutrition/meals", log))
                    Assert.True(saved.IsSuccessStatusCode, saved.StatusCode.ToString());
            Assert.True((await PlanAsync())["Dinner"].IsAlreadyLogged);

            for (var attempt = 0; attempt < 2; attempt++)
                using (var removed = await http.DeleteAsync($"/api/v1/nutrition/meals/{log.RequestId:D}"))
                    Assert.Equal(HttpStatusCode.NoContent, removed.StatusCode);
            Assert.False((await PlanAsync())["Dinner"].IsAlreadyLogged);
        }
        finally
        {
            await PlannedMealPostgresTests.DeleteUserAsync(database, userId);
        }
    }

    /// <summary>Food logged outside the plan counts with its real nutrients: in the day's numbers and when another dish is planned.</summary>
    [PostgresFact]
    public async Task FoodFromOutsideThePlanCountsAsEatenOverHttp()
    {
        await using var database = await PlannedMealPostgresTests.OpenAsync();
        var userId = Guid.NewGuid();
        await PlannedMealPostgresTests.CreateUserAsync(database, userId);
        try
        {
            await PlannedMealPostgresTests.EnsurePlannerCatalogAsync(database);
            await using var app = BuildApp();
            await app.StartAsync();
            using var http = app.GetTestClient();
            http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", CreateAccessToken(userId));
            var date = DateOnly.FromDateTime(DateTime.UtcNow);
            var query = $"date={date:yyyy-MM-dd}&breakfastPreference=Savoury";
            async Task<Dictionary<string, DayMealPlanItemDto>> PlanAsync() =>
                (await http.GetFromJsonAsync<List<DayMealPlanItemDto>>($"/api/v1/nutrition/meal-plan?{query}"))!.ToDictionary(item => item.MealType);

            var planned = await PlanAsync();
            // Most of tomorrow's lunch, typed in by hand, instead of today's planned one.
            var tomorrow = (await http.GetFromJsonAsync<List<DayMealPlanItemDto>>(
                $"/api/v1/nutrition/meal-plan?date={date.AddDays(1):yyyy-MM-dd}&breakfastPreference=Savoury"))!.Single(item => item.MealType == "Lunch");
            Assert.NotEqual(planned["Lunch"].Suggestion!.RecipeId, tomorrow.Suggestion!.RecipeId);
            var log = PlannedMealPostgresTests.LogRequest(date, tomorrow);
            log = log with { AcceptedSuggestionName = null, Ingredients = log.Ingredients.Select(food => food with { Grams = food.Grams * 0.8f, Amount = food.Amount * 0.8f }).ToList() };
            using (var saved = await http.PostAsJsonAsync("/api/v1/nutrition/meals", log))
                Assert.True(saved.IsSuccessStatusCode, saved.StatusCode.ToString());

            var after = await PlanAsync();
            var eaten = after["Lunch"].Logged!;
            Assert.Null(after["Lunch"].Suggestion);
            Assert.InRange(eaten.Calories, tomorrow.Suggestion.Calories * 0.79f, tomorrow.Suggestion.Calories * 0.81f);
            Assert.Null(after["Dinner"].Logged);
            AssertDay(after["Dinner"], ["Breakfast", "Dinner", "Snack"], after, eaten);

            // The app still sends the lunch that was planned; the diary wins.
            using var response = await http.PostAsJsonAsync($"/api/v1/nutrition/meal-plan/refresh?{query}", after["Dinner"] with
            {
                Suggestion = null,
                RefusedRecipeIds = [after["Dinner"].Suggestion!.RecipeId],
                OtherMeals = [PlannedMealPostgresTests.OnScreen(after["Breakfast"]), PlannedMealPostgresTests.OnScreen(planned["Lunch"]),
                    PlannedMealPostgresTests.OnScreen(after["Snack"])]
            });
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var answer = (await response.Content.ReadFromJsonAsync<DayMealPlanItemDto>())!;
            Assert.NotEqual(after["Dinner"].Suggestion!.RecipeId, answer.Suggestion!.RecipeId);
            after["Dinner"] = answer;
            AssertDay(answer, ["Breakfast", "Dinner", "Snack"], after, eaten);
        }
        finally
        {
            await PlannedMealPostgresTests.DeleteUserAsync(database, userId);
        }

        static void AssertDay(DayMealPlanItemDto day, string[] open, Dictionary<string, DayMealPlanItemDto> screen, LoggedSlotDto eaten)
        {
            Assert.Equal(12, day.DayMicronutrients!.Count);
            foreach (var total in day.DayMicronutrients)
            {
                var sum = eaten.Micronutrients.Single(own => own.Name == total.Name).Amount +
                          open.Sum(slot => screen[slot].Suggestion!.Micronutrients!.Single(own => own.Name == total.Name).Amount);
                Assert.InRange(total.Amount, sum * 0.999f - 0.01f, sum * 1.001f + 0.01f);
            }
            var lowest = day.DayMicronutrients.Min(total => total.Goal > 0f ? total.Amount / total.Goal : 1f);
            Assert.Equal(lowest, day.MinimumMicronutrientRatio, 0.001f);
            Assert.Equal(lowest >= 0.95f, day.DayMeetsMicronutrientFloor);
        }
    }

    /// <summary>The planned dinner is logged, then 100 g of chicken as breakfast: the breakfast dish stays, the open meals make
    /// room for the chicken, and removing it brings the earlier plan back.</summary>
    [PostgresFact]
    public async Task ASmallExtraKeepsTheDishAndTheDayStillMeetsItsGoalsOverHttp()
    {
        await using var database = await PlannedMealPostgresTests.OpenAsync();
        var userId = Guid.NewGuid();
        await PlannedMealPostgresTests.CreateUserAsync(database, userId);
        try
        {
            await PlannedMealPostgresTests.EnsurePlannerCatalogAsync(database);
            await using var app = BuildApp();
            await app.StartAsync();
            using var http = app.GetTestClient();
            http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", CreateAccessToken(userId));
            var date = DateOnly.FromDateTime(DateTime.UtcNow);
            var url = $"/api/v1/nutrition/meal-plan?date={date:yyyy-MM-dd}&breakfastPreference=Savoury";
            var screen = (await http.GetFromJsonAsync<List<DayMealPlanItemDto>>(url))!;
            var firstDishes = screen.ToDictionary(item => item.MealType, item => item.FirstDish!);
            async Task<Dictionary<string, DayMealPlanItemDto>> ReloadAsync()
            {
                var shown = screen.Where(item => !item.IsAlreadyLogged).Select(PlannedMealPostgresTests.OnScreen).ToList();
                using var response = await http.PostAsJsonAsync(url, new DayPlanScreenDto([], shown, firstDishes));
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                screen = (await response.Content.ReadFromJsonAsync<List<DayMealPlanItemDto>>())!;
                return screen.ToDictionary(item => item.MealType);
            }

            using (var dinner = await http.PostAsJsonAsync("/api/v1/nutrition/meals",
                       PlannedMealPostgresTests.LogRequest(date, screen.Single(item => item.MealType == "Dinner"))))
                Assert.True(dinner.IsSuccessStatusCode, dinner.StatusCode.ToString());
            var before = await ReloadAsync();
            var chicken = MuscleCuties.Core.Domain.Nutrition.Planning.MealPlanCatalog.Embedded.Foods
                .First(food => food.Slug.Contains("chicken_breast", StringComparison.Ordinal));
            var chickenId = database.CatalogFoodItems.Where(food => food.SeedCode == chicken.SeedCode).Select(food => food.Id).Single();
            var extra = new LogMealRequest(date, "Breakfast", TimeSpan.FromHours(9),
                [new MealIngredientInputDto(chickenId, chicken.Name, 100f, 100f, "g", 0f, 0f, 0f, 0f, string.Empty)], RequestId: Guid.NewGuid());
            using (var saved = await http.PostAsJsonAsync("/api/v1/nutrition/meals", extra))
                Assert.True(saved.IsSuccessStatusCode, saved.StatusCode.ToString());

            var after = await ReloadAsync();
            Assert.False(after["Breakfast"].IsAlreadyLogged);
            Assert.NotNull(after["Breakfast"].Suggestion);
            Assert.Equal(chicken.Per100g[0]!.Value, after["Breakfast"].Logged!.Calories, 1f);
            Assert.True(after["Dinner"].IsAlreadyLogged);
            Assert.Null(after["Dinner"].Suggestion);
            var calories = after.Values.Sum(item => (item.Suggestion?.Calories ?? 0f) + (item.Logged?.Calories ?? 0f));
            Assert.InRange(calories / after["Lunch"].DailyCaloriesTarget, 0.949f, 1.051f);
            Assert.True(after["Lunch"].DayMeetsMicronutrientFloor, after["Lunch"].MinimumMicronutrientRatio.ToString());

            using (var removed = await http.DeleteAsync($"/api/v1/nutrition/meals/{extra.RequestId:D}"))
                Assert.Equal(HttpStatusCode.NoContent, removed.StatusCode);
            var restored = await ReloadAsync();
            foreach (var slot in new[] { "Breakfast", "Lunch", "Snack" })
            {
                var (expected, actual) = (PlannedMealPostgresTests.OnScreen(before[slot]), PlannedMealPostgresTests.OnScreen(restored[slot]));
                Assert.Equal(expected.RecipeId, actual.RecipeId);
                Assert.Equal(expected.Ingredients, actual.Ingredients);
            }

            using var tooMany = await http.PostAsJsonAsync(url, new DayPlanScreenDto(Enumerable.Repeat(PlannedMealPostgresTests.OnScreen(before["Lunch"]), 5).ToList(), [], firstDishes));
            Assert.Equal(HttpStatusCode.BadRequest, tooMany.StatusCode);
        }
        finally
        {
            await PlannedMealPostgresTests.DeleteUserAsync(database, userId);
        }
    }

    private static WebApplication BuildApp()
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
        builder.Logging.ClearProviders();
        builder.WebHost.UseTestServer();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:PostgreSql"] = TestPostgresConnection.Require("mc_test_"),
            ["Authentication:SigningKey"] = SigningKey,
            ["Authentication:Issuer"] = Issuer,
            ["Authentication:Audience"] = Audience
        });
        return ApiApplication.Build(builder, services =>
        {
            services.AddDataProtection().UseEphemeralDataProtectionProvider();
            services.RemoveAll<IAccountAuthenticationUseCase>();
            services.AddSingleton<IAccountAuthenticationUseCase>(new SyntheticAuthentication());
            services.RemoveAll<IServerNutritionTargetProjectionStore>();
            services.AddSingleton<IServerNutritionTargetProjectionStore>(new PlannedMealPostgresTests.SyntheticTargetStore());
        });
    }

    private static string CreateAccessToken(Guid owner) =>
        new JwtSecurityTokenHandler().CreateEncodedJwt(new SecurityTokenDescriptor
        {
            Subject = new ClaimsIdentity([
                new Claim("sub", owner.ToString("D")),
                new Claim("jti", Guid.NewGuid().ToString("D")),
                new Claim("sid", Guid.NewGuid().ToString("D"))]),
            Issuer = Issuer,
            Audience = Audience,
            Expires = DateTime.UtcNow.AddMinutes(5),
            SigningCredentials = new SigningCredentials(
                new SymmetricSecurityKey(Encoding.UTF8.GetBytes(SigningKey)), SecurityAlgorithms.HmacSha256)
        });

    private sealed class SyntheticAuthentication : IAccountAuthenticationUseCase
    {
        public Task<bool> IsAccessTokenRevokedAsync(string tokenId, string sessionId, CancellationToken cancellationToken) => Task.FromResult(false);
        public Task<(string ChallengeId, string Nonce)> CreateAppleNonceAsync(CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<SessionOperationResult> LoginWithPasswordAsync(PasswordLoginRequest request, string? trustedSourceAddress, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<SessionOperationResult> LoginWithAppleAsync(AppleLoginRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<SessionOperationResult> RefreshAsync(RefreshSessionRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<bool> RevokeAsync(RevokeSessionRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
