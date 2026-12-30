using Microsoft.EntityFrameworkCore;
using MuscleCuties.Infrastructure.PostgreSql.Models.App;
using MuscleCuties.Infrastructure.PostgreSql.Nutrition.Diary;
using MuscleCuties.Infrastructure.PostgreSql.Nutrition.Overview;
using MuscleCuties.Infrastructure.PostgreSql.Persistence;
using MuscleCuties.UseCases.Features.Nutrition.Diary.Contracts;

namespace MuscleCuties.Registration.Integration.Tests;

/// <summary>
/// A logged product from the shared database counts towards the day's vitamins. What it does not state comes from its
/// similar generic food and is marked as estimated; without one it stays unknown.
/// </summary>
public sealed class SharedProductNutrientPostgresTests
{
    private const string DatabasePrefix = "mc_test_";
    private const string GenericCode = "fdc:990000002";
    private const string YogurtCode = "off:9800000000017";
    private const string BarCode = "mfr:test:nutrient-bar";
    private const string CleanupSql = $"""
        DELETE FROM catalog.generic_foods WHERE code = '{GenericCode}';
        DELETE FROM catalog.off_products WHERE code = '{YogurtCode}';
        DELETE FROM catalog.brand_products WHERE code = '{BarCode}';
        """;

    [PostgresFact]
    public async Task A_logged_product_adds_estimated_calcium_and_a_bar_without_a_similar_food_stays_unknown()
    {
        var options = new DbContextOptionsBuilder<PostgresDbContext>()
            .UseNpgsql(TestPostgresConnection.Require(DatabasePrefix)).Options;
        var userId = Guid.NewGuid();
        var day = new DateOnly(2026, 12, 22);
        var now = day.ToDateTime(new TimeOnly(9, 0), DateTimeKind.Utc);
        await using var database = new PostgresDbContext(options);
        var diary = new PostgresNutritionDiaryStore(database, TimeProvider.System, new PostgresIdempotencyExecutor());
        var overviews = new PostgresNutritionOverviewStore(database, new PlannedMealPostgresTests.SyntheticTargetStore(), new PlanFoodIdCache());
        try
        {
            await database.Database.ExecuteSqlRawAsync(CleanupSql + $"""
                INSERT INTO catalog.generic_foods (code, name, category, kcal, protein, carbs, fat, calcium)
                VALUES ('{GenericCode}', 'Testyogurt, plain', 'yogurt', 61, 3.5, 4.7, 3.3, 120);
                INSERT INTO catalog.off_products (code, gtin, name, category, kcal, protein, carbs, fat, iron, zinc, similar_code, estimated_nutrients)
                VALUES ('{YogurtCode}', 9800000000017, 'Testchobani yogurt', 'yogurt', 90, 8, 10, 2, 1, 2, '{GenericCode}', 8);
                INSERT INTO catalog.brand_products (code, gtin, name, category, kcal, protein, carbs, fat)
                VALUES ('{BarCode}', 98000000024, 'Testprotein bar', 'protein', 350, 30, 30, 10);
                """);
            await SyntheticTenantSession.SetAsync(database, userId);
            database.Users.Add(new UserRecord
            {
                Id = userId, Email = $"shared-product-{userId:N}@example.invalid", CredentialType = "Password",
                PasswordHash = "synthetic-only", CreatedAt = now, UpdatedAt = now
            });
            await database.SaveChangesAsync();

            await diary.SaveManualEntryAsync(userId, new SaveNutritionDiaryEntry(null, day, MealType.Breakfast,
                "Testchobani yogurt", 150, "g", 1, 135, 12, 15, 3, now, CatalogFoodSeedCode: YogurtCode), CancellationToken.None);
            await diary.SaveManualEntryAsync(userId, new SaveNutritionDiaryEntry(null, day, MealType.Snack,
                "Testprotein bar", 60, "g", 1, 210, 18, 18, 6, now.AddHours(1), CatalogFoodSeedCode: BarCode), CancellationToken.None);

            var overview = await overviews.GetOverviewAsync(userId, day, "Savoury");

            var amounts = overview.Micronutrients.ToDictionary(nutrient => nutrient.Name, nutrient => nutrient.Amount);
            Xunit.Assert.Equal(180f, amounts["Calcium"], 3);
            Xunit.Assert.Equal(1.5f, amounts["Iron"], 3);
            var coverage = overview.MicronutrientCoverage!;
            Xunit.Assert.Equal(["Calcium", "Iron"], coverage.EstimatedNutrients);
            // Neither is complete: the stand-in states calcium only, and the bar has no stand-in at all.
            Xunit.Assert.Contains("Testprotein bar", coverage.UnavailableItemNames);
        }
        finally
        {
            await database.Database.ExecuteSqlRawAsync(CleanupSql);
            await SyntheticTenantSession.SetAsync(database, userId);
            await database.Users.Where(user => user.Id == userId).ExecuteDeleteAsync();
        }
    }
}
