using System.IO.Compression;
using Microsoft.EntityFrameworkCore;
using MuscleCuties.Infrastructure.PostgreSql.Persistence;
using Npgsql;
using Xunit;

namespace MuscleCuties.Registration.Integration.Tests;

/// <summary>
/// Imports the shipped food files into a disposable database named mc_test_food_import: a second run writes
/// nothing, buckwheat is found in Russian and English through the search view, a cut-off file continues,
/// and the planner's own foods are left alone.
/// </summary>
public sealed class FoodImportPostgresTests
{
    private const string Database = "mc_test_food_import";
    private const string EnvironmentVariable = "MC_SCHEMA_COMPATIBILITY_POSTGRES";

    [PostgresFact]
    public async Task Importing_twice_adds_nothing_resumes_after_a_cut_and_finds_buckwheat_in_both_languages()
    {
        var builder = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable(EnvironmentVariable));
        Assert.Equal("127.0.0.1", builder.Host);
        await using (var server = new NpgsqlConnection(builder.ConnectionString))
        {
            await server.OpenAsync();
            await Execute(server, $"DROP DATABASE IF EXISTS {Database} WITH (FORCE)");
            await Execute(server, $"CREATE DATABASE {Database}");
        }

        builder.Database = Database;
        var options = new DbContextOptionsBuilder<PostgresDbContext>().UseNpgsql(builder.ConnectionString).Options;
        await using var context = new PostgresDbContext(options);
        await PostgresSchemaBootstrap.InitializeAsync(context, seed: false);
        var shipped = Path.Combine(AppContext.BaseDirectory, "food-catalog");

        var first = await PostgresFoodImport.ImportAsync(context, shipped, batchSize: 1_000);
        var generic = first["generic_foods.tsv.gz"];
        Assert.InRange(generic, 7_000, 9_000);
        Assert.All(await PostgresFoodImport.ImportAsync(context, shipped), file => Assert.Equal(0, file.Value));

        await using var connection = new NpgsqlConnection(builder.ConnectionString);
        await connection.OpenAsync();
        Assert.Equal(generic, await Count(connection, "SELECT count(*) FROM catalog.generic_foods"));
        foreach (var word in new[] { "гречка", "buckwheat" })
            Assert.True(await Count(connection, $"SELECT count(*) FROM catalog.searchable_foods WHERE search_text LIKE '%{word}%'") > 0);
        Assert.Equal(0, await Count(connection,
            "SELECT count(*) FROM catalog.generic_foods f WHERE NOT EXISTS (SELECT 1 FROM catalog.food_categories c WHERE c.slug = f.category)"));
        Assert.Equal(0, await Count(connection, "SELECT count(*) FROM catalog.food_items"));

        // A run cut off after 7000 rows continues from there. A brand file proves empty cells and unknown links.
        await Execute(connection, "UPDATE ops.food_imports SET row_count = 7000, completed_at = NULL WHERE file = 'generic_foods.tsv.gz'");
        var extra = Directory.CreateTempSubdirectory("foods").FullName;
        File.Copy(Path.Combine(shipped, "generic_foods.tsv.gz"), Path.Combine(extra, "generic_foods.tsv.gz"));
        await using (var writer = new StreamWriter(new GZipStream(
                         File.Create(Path.Combine(extra, "brand_products.test.tsv.gz")), CompressionLevel.Fastest)))
            await writer.WriteAsync("code\tgtin\tname\tbrand\tcategory\tkcal\tprotein\tcarbs\tfat\tsimilar_code\n" +
                                    "mfr:1\t\t\"Quoted\" ёлка \\ bar\tAcme\t\t100\t1\t2\t3\tfdc:0\n");

        var again = await PostgresFoodImport.ImportAsync(context, extra);

        Assert.Equal(generic - 7_000, again["generic_foods.tsv.gz"]);
        Assert.Equal(1, await Count(connection,
            """
            SELECT count(*) FROM catalog.brand_products WHERE name = '"Quoted" ёлка \ bar' AND gtin IS NULL
                AND category = 'grocery' AND similar_code IS NULL AND search_text LIKE '%елка%acme'
            """));
        Directory.Delete(extra, recursive: true);
    }

    private static async Task Execute(NpgsqlConnection connection, string sql)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<long> Count(NpgsqlConnection connection, string sql)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        return (long)(await command.ExecuteScalarAsync())!;
    }
}
