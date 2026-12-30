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
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.Tokens;
using MuscleCuties.Infrastructure.PostgreSql.Account.Deletion;
using MuscleCuties.Infrastructure.PostgreSql.Persistence;
using MuscleCuties.Server;
using MuscleCuties.UseCases.Features.Account.Authentication;
using MuscleCuties.UseCases.Features.Nutrition.Barcode.Contracts;
using MuscleCuties.UseCases.Features.Nutrition.Overview.Contracts;
using MuscleCuties.UseCases.Features.Nutrition.SharedFoods;
using Npgsql;
using Xunit;

namespace MuscleCuties.Registration.Integration.Tests;

/// <summary>
/// Foods shown to everyone, over HTTP and as the runtime database role, so row security and grants apply as on the server.
/// </summary>
public sealed class SharedFoodHttpPostgresTests : IAsyncLifetime
{
    private const string SigningKey = "synthetic-shared-food-key-for-tests-only";
    private const string Issuer = "SyntheticSharedFoodServer";
    private const string Audience = "SyntheticSharedFoodClient";
    private const string Barcode = "4870000000012";
    private const string UnknownBarcode = "4870000000029";

    private readonly List<Guid> users = [];
    // Letters only: a run of digits in a name reads as a phone number.
    private readonly string marker = "testshared" + string.Concat(Guid.NewGuid().ToString("N").Where(char.IsLetter));
    private WebApplication? app;

    private static string Admin => TestPostgresConnection.Require("mc_test_");

    private static string Runtime =>
        new NpgsqlConnectionStringBuilder(Admin) { Options = "-c role=musclecuties_app" }.ConnectionString;

    public async Task InitializeAsync()
    {
        if (!PostgresTestEnvironment.IsConfigured) return;
        await CleanAsync();
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
        builder.Logging.ClearProviders();
        builder.WebHost.UseTestServer();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:PostgreSql"] = Runtime,
            ["Authentication:SigningKey"] = SigningKey,
            ["Authentication:Issuer"] = Issuer,
            ["Authentication:Audience"] = Audience
        });
        app = ApiApplication.Build(builder, services =>
        {
            services.AddDataProtection().UseEphemeralDataProtectionProvider();
            services.RemoveAll<IAccountAuthenticationUseCase>();
            services.AddSingleton<IAccountAuthenticationUseCase>(new SyntheticAuthentication());
        });
        await app.StartAsync();
    }

    public async Task DisposeAsync()
    {
        if (app is null) return;
        await app.DisposeAsync();
        await CleanAsync();
    }

    [PostgresFact]
    public async Task A_custom_food_is_seen_only_by_its_owner_even_with_the_switch_on()
    {
        var (_, owner) = await SignUpAsync();
        var created = await CreateAsync(owner, Food(barcode: Barcode, isShared: true));
        Assert.False(created.IsShared);
        Assert.Equal(0L, await CountSharedAsync());

        var (_, stranger) = await SignUpAsync();
        Assert.Contains(marker, await SearchAsync(owner), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(marker, await SearchAsync(stranger), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(HttpStatusCode.NotFound, (await ScanAsync(stranger)).StatusCode);
    }

    [PostgresFact]
    public async Task A_food_shared_earlier_is_not_shown_to_others()
    {
        var (_, owner) = await SignUpAsync();
        await ShareAsync(owner);
        Assert.Equal(1L, await CountSharedAsync());

        var (_, stranger) = await SignUpAsync();
        Assert.DoesNotContain(marker, await SearchAsync(stranger), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(HttpStatusCode.NotFound, (await ScanAsync(stranger)).StatusCode);
    }

    [PostgresFact]
    public async Task Three_different_people_hide_a_food()
    {
        var (_, author) = await SignUpAsync();
        await ShareAsync(author);
        var key = await ScalarAsync<string>(Runtime, $"SELECT code FROM catalog.searchable_foods WHERE search_text LIKE '%{marker}%'");

        var (_, first) = await SignUpAsync();
        for (var attempt = 0; attempt < 4; attempt++)
            Assert.Equal(HttpStatusCode.NoContent, await ReportAsync(first, key));
        Assert.Equal(1L, await CountSharedAsync());
        Assert.Equal(HttpStatusCode.NoContent, await ReportAsync((await SignUpAsync()).Http, key));
        Assert.Equal(1L, await CountSharedAsync());
        Assert.Equal(HttpStatusCode.NoContent, await ReportAsync((await SignUpAsync()).Http, key));
        Assert.Equal(0L, await CountSharedAsync());

        Assert.Equal(HttpStatusCode.NotFound, await ReportAsync((await SignUpAsync()).Http, key));
        Assert.Equal(HttpStatusCode.NotFound, await ReportAsync(first, "shared:1"));
        Assert.Equal(HttpStatusCode.NotFound, await ReportAsync(first, $"custom:{Guid.NewGuid():N}"));
        Assert.Equal(HttpStatusCode.NotFound, await ReportAsync(first, null));

        // The answer to her earlier report stays the same.
        Assert.Equal(HttpStatusCode.NoContent, await ReportAsync(first, key));

        // Reports by other people do not stop her from taking the food back.
        var own = (await author.GetFromJsonAsync<string[]>("/api/v1/nutrition/custom-foods/shared"))![0]["custom:".Length..];
        await author.DeleteAsync($"/api/v1/nutrition/custom-foods/{own}/shared");
        Assert.Equal(0L, await ScalarAsync<long>(Admin, $"SELECT count(*) FROM app.shared_foods WHERE name LIKE '{marker}%'"));
    }

    [PostgresFact]
    public async Task Deleting_an_account_removes_link_and_reports_and_keeps_the_shared_food()
    {
        var (author, http) = await SignUpAsync();
        await ShareAsync(http);
        var key = await ScalarAsync<string>(Runtime, $"SELECT code FROM catalog.searchable_foods WHERE search_text LIKE '%{marker}%'");
        Assert.Equal(HttpStatusCode.NoContent, await ReportAsync(http, key));

        await using (var db = new PostgresDbContext(new DbContextOptionsBuilder<PostgresDbContext>().UseNpgsql(Runtime).Options))
            Assert.True((await new PostgresAccountPurgeStore(db, TimeProvider.System).PurgeAccountDataAsync(author)).Succeeded);

        Assert.Equal(0L, await ScalarAsync<long>(Admin, $"""
            SELECT (SELECT count(*) FROM app.shared_food_links WHERE user_id = '{author}')
                 + (SELECT count(*) FROM app.shared_food_reports WHERE user_id = '{author}')
            """));
        Assert.Equal(1L, await CountSharedAsync());
    }

    [PostgresFact]
    public async Task An_unknown_product_code_is_counted_without_a_person()
    {
        var (_, http) = await SignUpAsync();
        // Known only to the shop or a membership card, so never kept.
        foreach (var code in new[] { UnknownBarcode, UnknownBarcode, "2000000000008", "CARD-ANNA-1", "123456" })
            Assert.Equal(HttpStatusCode.NotFound, (await http.PostAsJsonAsync("/api/v1/nutrition/catalog/barcode",
                new BarcodeLookupRequest(code))).StatusCode);

        Assert.Equal($"{UnknownBarcode}:2", await ScalarAsync<string>(Admin, $"""
            SELECT string_agg(barcode || ':' || miss_count, ',') FROM app.barcode_misses
            WHERE barcode IN ({UnknownBarcode}, 2000000000008, 12345000065) AND last_day = (now() AT TIME ZONE 'UTC')::date
            """));
        Assert.Equal("barcode,last_day,miss_count", await ScalarAsync<string>(Admin, """
            SELECT string_agg(column_name, ',' ORDER BY column_name) FROM information_schema.columns
            WHERE table_schema = 'app' AND table_name = 'barcode_misses'
            """));
    }

    /// <summary>A food of hers with a shared copy, as releases with the switch stored it.</summary>
    private async Task ShareAsync(HttpClient http)
    {
        var created = await CreateAsync(http, Food(barcode: Barcode));
        var sharedId = Guid.NewGuid();
        await ExecuteAsync($"""
            INSERT INTO app.shared_foods (id, gtin, name, brand, kcal, protein, carbs, fat, serving, serving_unit)
            SELECT '{sharedId}', {Barcode}, name, brand_owner, calories, protein, carbs, fats, serving_size, serving_size_unit
            FROM app.user_food_items WHERE gtin_upc = '{Barcode}' AND name = '{created.Name}'
                AND user_id = '{users[^1]}';
            INSERT INTO app.shared_food_links (user_food_item_id, user_id, shared_food_id)
            SELECT id, user_id, '{sharedId}' FROM app.user_food_items WHERE user_id = '{users[^1]}';
            """);
    }

    private static Task<string> SearchAsync(HttpClient http, string query) =>
        http.GetStringAsync($"/api/v1/nutrition/catalog/search?pageSize=50&query={query}");

    private Task<string> SearchAsync(HttpClient http) => SearchAsync(http, marker);

    private static Task<HttpResponseMessage> ScanAsync(HttpClient http) =>
        http.PostAsJsonAsync("/api/v1/nutrition/catalog/barcode", new BarcodeLookupRequest(Barcode));

    private CreateCustomFoodRequest Food(string? barcode = null, bool isShared = false) =>
        new($"{marker} curd", 200f, "g", 242f, 32f, 6f, 10f, "Test Dairy", GtinUpc: barcode, IsShared: isShared);

    private static async Task<CustomFoodResultDto> CreateAsync(HttpClient http, CreateCustomFoodRequest food)
    {
        var response = await http.PostAsJsonAsync("/api/v1/nutrition/custom-foods", food);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<CustomFoodResultDto>())!;
    }

    private static async Task<HttpStatusCode> ReportAsync(HttpClient http, string? key) =>
        (await http.PostAsJsonAsync("/api/v1/nutrition/catalog/report", new ReportSharedFoodRequest(key!))).StatusCode;

    private Task<long> CountSharedAsync() =>
        ScalarAsync<long>(Runtime, $"SELECT count(*) FROM catalog.searchable_foods WHERE search_text LIKE '%{marker}%'");

    private async Task<(Guid Id, HttpClient Http)> SignUpAsync()
    {
        var id = Guid.NewGuid();
        users.Add(id);
        await ExecuteAsync($"""
            INSERT INTO app.users (id, email, credential_type, password_hash, is_onboarding_complete, created_at, updated_at)
            VALUES ('{id}', 'shared-{id:N}@example.invalid', 'Password', 'synthetic-hash', false, now(), now())
            """);
        var http = app!.GetTestClient();
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", CreateAccessToken(id));
        return (id, http);
    }

    private async Task CleanAsync()
    {
        await ExecuteAsync($"""
            DELETE FROM app.shared_foods WHERE gtin = {Barcode} OR name LIKE '{marker}%';
            DELETE FROM app.barcode_misses WHERE barcode IN ({UnknownBarcode}, 2000000000008);
            """);
        foreach (var user in users)
            await ExecuteAsync($"DELETE FROM app.user_food_items WHERE user_id = '{user}'; DELETE FROM app.users WHERE id = '{user}'");
    }

    private static async Task ExecuteAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(Admin);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<T> ScalarAsync<T>(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        return (T)(await command.ExecuteScalarAsync())!;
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
