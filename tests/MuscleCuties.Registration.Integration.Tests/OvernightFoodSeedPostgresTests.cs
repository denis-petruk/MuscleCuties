using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using MuscleCuties.Infrastructure.PostgreSql.Persistence;
using Npgsql;
using Xunit;

namespace MuscleCuties.Registration.Integration.Tests;

/// <summary>
/// Seeds foods.json into a disposable database named mc_test_overnight_foods. Checks that every USDA-backed value is
/// written as-is, that unknown stays null (never zero, never a formula), that re-seeding changes nothing, and that
/// an existing row is updated in place by seed code without losing its id.
/// </summary>
public sealed class OvernightFoodSeedPostgresTests
{
    private const string Database = "mc_test_overnight_foods";
    private const string EnvironmentVariable = "MC_SCHEMA_COMPATIBILITY_POSTGRES";

    [PostgresFact]
    public async Task Seeding_foods_json_writes_usda_values_keeps_unknown_null_and_is_idempotent()
    {
        var baseConnection = Environment.GetEnvironmentVariable(EnvironmentVariable)!;
        var builder = new NpgsqlConnectionStringBuilder(baseConnection);
        Assert.Equal("127.0.0.1", builder.Host);
        var connection = new NpgsqlConnectionStringBuilder(baseConnection) { Database = Database }.ConnectionString;

        await RecreateAsync(baseConnection);
        var options = new DbContextOptionsBuilder<PostgresDbContext>().UseNpgsql(connection).Options;

        await using (var context = new PostgresDbContext(options))
        {
            await PostgresSchemaBootstrap.InitializeAsync(context, seed: true);
        }

        var foods = LoadFoodsJson();
        await using (var context = new PostgresDbContext(options))
        {
            Assert.Equal(foods.Count, await context.CatalogFoodItems.CountAsync());
            var yeast = await context.CatalogFoodItems.SingleAsync(food => food.Name == "Nutritional yeast, fortified");
            // Branded NOW Nutritional Yeast Super Food Flakes: label values, all four macros present.
            Assert.Equal("Branded", yeast.DataType);
            Assert.Equal(2608310, yeast.FdcId);
            Assert.NotNull(yeast.Calories);
            Assert.NotNull(yeast.Protein);
            Assert.NotNull(yeast.Carbs);
            Assert.NotNull(yeast.Fats);
            Assert.Null(yeast.VitaminA); // label omits vitamin A: stays unknown

            // Chicken breast had an invented carbohydrate of 12 in the old seed. USDA reports none, so it must be 0 from the source.
            var chicken = await context.CatalogFoodItems.SingleAsync(food => food.Name == "Chicken breast, raw");
            Assert.Equal(171077, chicken.FdcId);
            Assert.Equal(0m, chicken.Carbs);
            Assert.Equal(22.5m, chicken.Protein);
        }

        var snapshotBefore = await SnapshotAsync(connection);

        // Second run of the same embedded seed must change nothing.
        await using (var context = new PostgresDbContext(options))
        {
            await PostgresCanonicalCatalogSeeder.IngestEmbeddedManifestAsync(context);
        }
        Assert.Equal(snapshotBefore, await SnapshotAsync(connection));

        // Existing row: a changed value is restored in place by seed code, and the id is kept.
        long idBefore;
        await using (var conn = new NpgsqlConnection(connection))
        {
            await conn.OpenAsync();
            await using var cmd = new NpgsqlCommand("SELECT id FROM catalog.food_items WHERE seed_code = @code", conn);
            cmd.Parameters.AddWithValue("code", foods[0].GetProperty("seedCode").GetString()!);
            idBefore = Convert.ToInt64(await cmd.ExecuteScalarAsync());
            await using var edit = new NpgsqlCommand("UPDATE catalog.food_items SET calories = 1 WHERE seed_code = @code", conn);
            edit.Parameters.AddWithValue("code", foods[0].GetProperty("seedCode").GetString()!);
            await edit.ExecuteNonQueryAsync();
        }
        await using (var context = new PostgresDbContext(options))
        {
            await PostgresCanonicalCatalogSeeder.IngestEmbeddedManifestAsync(context);
            var restored = await context.CatalogFoodItems.SingleAsync(food => food.SeedCode == foods[0].GetProperty("seedCode").GetString());
            Assert.Equal(idBefore, restored.Id);
            Assert.Equal(foods[0].GetProperty("per100g").GetProperty("calories").GetDecimal(), restored.Calories);
        }
        Assert.Equal(snapshotBefore, await SnapshotAsync(connection));
    }

    [PostgresFact]
    public async Task Catalog_stamp_matches_the_release_and_fails_for_changed_bytes_or_missing_row()
    {
        var (connection, options) = await FreshDatabaseAsync();
        await using var context = new PostgresDbContext(options);

        Assert.Equal(PostgresCanonicalCatalogSeeder.CatalogSeedStatus.Current,
            await PostgresCanonicalCatalogSeeder.CheckCatalogSeedStampAsync(context));

        var changedManifest = PostgresCanonicalCatalogSeeder.EmbeddedManifestBytes().Append((byte)' ').ToArray();
        Assert.Equal(PostgresCanonicalCatalogSeeder.CatalogSeedStatus.Stale,
            await PostgresCanonicalCatalogSeeder.CheckCatalogSeedStampAsync(context, manifestBytes: changedManifest));

        var changedFoods = PostgresCanonicalCatalogSeeder.EmbeddedFoodsBytes().Append((byte)' ').ToArray();
        Assert.Equal(PostgresCanonicalCatalogSeeder.CatalogSeedStatus.Stale,
            await PostgresCanonicalCatalogSeeder.CheckCatalogSeedStampAsync(context, foodsBytes: changedFoods));

        await DisposableDatabaseFixture.ExecuteAsync(connection, "DELETE FROM ops.catalog_seed");
        Assert.Equal(PostgresCanonicalCatalogSeeder.CatalogSeedStatus.Missing,
            await PostgresCanonicalCatalogSeeder.CheckCatalogSeedStampAsync(context));
    }

    [PostgresFact]
    public async Task Database_seeded_by_the_old_invented_fallbacks_is_corrected_in_place_by_the_new_seed()
    {
        // Start state: what the old seeder left behind. Chicken breast had an invented carbohydrate of 12 and an
        // invented calorie value; oats had the hand-typed protein 16.9. The stamp did not exist yet.
        var (connection, options) = await FreshDatabaseAsync();
        await DisposableDatabaseFixture.ExecuteAsync(connection,
            """
            UPDATE catalog.food_items SET carbs = 12, calories = 120 WHERE name = 'Chicken breast, raw';
            UPDATE catalog.food_items SET protein = 16.9 WHERE name = 'Oats, rolled, dry';
            UPDATE catalog.food_items SET vitamin_d = 5 WHERE name = 'Turkey sausage';
            DELETE FROM ops.catalog_seed;
            """);
        var before = await SnapshotAsync(connection);

        await using (var context = new PostgresDbContext(options))
        {
            Assert.Equal(PostgresCanonicalCatalogSeeder.CatalogSeedStatus.Missing,
                await PostgresCanonicalCatalogSeeder.CheckCatalogSeedStampAsync(context));
            await PostgresCanonicalCatalogSeeder.IngestEmbeddedManifestAsync(context);
        }

        await using (var context = new PostgresDbContext(options))
        {
            var chicken = await context.CatalogFoodItems.SingleAsync(food => food.Name == "Chicken breast, raw");
            Assert.Equal(0m, chicken.Carbs);
            Assert.Equal(22.5m, chicken.Protein);
            var chickenJson = LoadFoodsJson().Single(food => food.GetProperty("name").GetString() == "Chicken breast, raw");
            Assert.Equal(chickenJson.GetProperty("per100g").GetProperty("calories").GetDecimal(), chicken.Calories);
            var oats = await context.CatalogFoodItems.SingleAsync(food => food.Name == "Oats, rolled, dry");
            Assert.Equal(13.15m, oats.Protein);
            var sausage = await context.CatalogFoodItems.SingleAsync(food => food.Name == "Turkey sausage");
            Assert.Equal(LoadFoodsJson().Single(food => food.GetProperty("name").GetString() == "Turkey sausage")
                .GetProperty("per100g").GetProperty("vitaminD").ValueKind == System.Text.Json.JsonValueKind.Null ? (decimal?)null : sausage.VitaminD, sausage.VitaminD);
            Assert.Equal(PostgresCanonicalCatalogSeeder.CatalogSeedStatus.Current,
                await PostgresCanonicalCatalogSeeder.CheckCatalogSeedStampAsync(context));
            Assert.Equal(await context.CatalogFoodItems.CountAsync(), (await SnapshotAsync(connection)).Split('\n').Length);
        }
        Assert.NotEqual(before, await SnapshotAsync(connection));
    }

    private static async Task<(string Connection, DbContextOptions<PostgresDbContext> Options)> FreshDatabaseAsync()
    {
        var baseConnection = Environment.GetEnvironmentVariable(EnvironmentVariable)!;
        Assert.Equal("127.0.0.1", new NpgsqlConnectionStringBuilder(baseConnection).Host);
        await RecreateAsync(baseConnection);
        var connection = new NpgsqlConnectionStringBuilder(baseConnection) { Database = Database }.ConnectionString;
        var options = new DbContextOptionsBuilder<PostgresDbContext>().UseNpgsql(connection).Options;
        await using var context = new PostgresDbContext(options);
        await PostgresSchemaBootstrap.InitializeAsync(context, seed: true);
        return (connection, options);
    }

    private static async Task<string> SnapshotAsync(string connection)
    {
        await using var conn = new NpgsqlConnection(connection);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(
            "SELECT string_agg(concat_ws('|', seed_code, name, fdc_id, data_type, calories, protein, carbs, fats, fiber, iron, " +
            "vitamin_b12, vitamin_c, vitamin_d, vitamin_a, vitamin_b6, folate, calcium, magnesium, zinc, potassium), E'\\n' ORDER BY seed_code) " +
            "FROM catalog.food_items", conn);
        return (await cmd.ExecuteScalarAsync())?.ToString() ?? string.Empty;
    }

    private static async Task RecreateAsync(string baseConnection)
    {
        NpgsqlConnection.ClearAllPools();
        var admin = new NpgsqlConnectionStringBuilder(baseConnection) { Database = "postgres" }.ConnectionString;
        await using var conn = new NpgsqlConnection(admin);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(
            $"DROP DATABASE IF EXISTS \"{Database}\" WITH (FORCE); CREATE DATABASE \"{Database}\" TEMPLATE template0 ENCODING 'UTF8'", conn);
        await cmd.ExecuteNonQueryAsync();
    }

    private static List<JsonElement> LoadFoodsJson()
    {
        using var stream = typeof(MuscleCuties.Core.Domain.Nutrition.FoodCatalogRankingRule).Assembly
            .GetManifestResourceStream("MealPlan.foods.json")!;
        using var document = JsonDocument.Parse(stream);
        return document.RootElement.EnumerateArray().Select(element => element.Clone()).ToList();
    }
}
