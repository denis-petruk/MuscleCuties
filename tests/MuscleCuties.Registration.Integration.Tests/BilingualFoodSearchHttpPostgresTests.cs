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
using MuscleCuties.UseCases.Features.Nutrition.Barcode.Contracts;
using MuscleCuties.UseCases.Features.Nutrition.CatalogSearch.Contracts;
using Npgsql;
using Xunit;

namespace MuscleCuties.Registration.Integration.Tests;

/// <summary>GET /api/v1/nutrition/catalog/search over the seeded catalog, for an account with no foods of its own.</summary>
public sealed class BilingualFoodSearchHttpPostgresTests
{
    private const string SigningKey = "synthetic-food-search-key-for-tests-only";
    private const string Issuer = "SyntheticFoodServer";
    private const string Audience = "SyntheticFoodClient";

    [PostgresFact]
    public async Task A_new_person_finds_catalog_foods_in_english_and_russian()
    {
        await using var app = await StartAsync();
        using var http = app.GetTestClient();

        using (var anonymous = await http.GetAsync("/api/v1/nutrition/catalog/search?query=chick"))
            Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", CreateAccessToken(Guid.NewGuid()));

        var english = await SearchAsync(http, "chick");
        Assert.Contains(english, food => food.Name == "Chicken breast, raw" && food.NameRu == "Куриная грудка, сырая");
        Assert.Contains(english, food => food.Name == "Chickpeas, cooked");

        var russian = await SearchAsync(http, "кур");
        var chicken = Assert.Single(russian, food => food.Name == "Chicken breast, raw");
        Assert.StartsWith("urn:musclecuties:seed:", chicken.SeedCode, StringComparison.Ordinal);
        Assert.False(chicken.IsCustom);

        Assert.Equal("Honey", (await SearchAsync(http, "мед"))[0].Name);
        Assert.Equal("Honey", (await SearchAsync(http, "МЁД"))[0].Name);
        Assert.Empty(await SearchAsync(http, "%"));
    }

    [PostgresFact]
    public async Task Shared_products_are_found_by_name_brand_and_typo_without_a_catalog_id()
    {
        await using var data = await SharedFoods.InsertAsync();
        await using var app = await StartAsync();
        using var http = SignIn(app);

        // A plain food first, then products by how often they are scanned.
        var kumquats = await SearchAsync(http, "testkumquat");
        Assert.Equal(["fdc:990000001", "off:9900000000028", "off:9900000000011"], kumquats.Select(food => food.SeedCode));
        Assert.Equal("fruit", kumquats[0].Category);
        // A positive id would make a logged meal point at the catalog food with that id.
        Assert.All(kumquats, food => Assert.Equal((0, food.SeedCode), (food.Id, food.FoodKey)));

        Assert.Equal("Тесткумкват свежий", (await SearchAsync(http, "тесткумкват"))[0].Name);
        Assert.Equal("Testkumquat, raw", kumquats[0].Name);
        Assert.Equal("off:9900000000011", (await SearchAsync(http, "testliberte"))[0].SeedCode);
        Assert.Equal("fdc:990000001", (await SearchAsync(http, "testkumqaut"))[0].SeedCode);
        Assert.Empty(await SearchAsync(http, "qwzxvkjtest"));

        // The shipped foods and her own keep the first places, and their USDA twins are not repeated.
        var honey = await SearchAsync(http, "honey");
        Assert.True(honey[0].Id > 0);
        Assert.Equal(honey.Count, honey.Select(food => food.FoodKey).Distinct().Count());
    }

    [PostgresFact]
    public async Task One_query_returns_at_most_fifty_foods_over_all_pages()
    {
        await using var data = await SharedFoods.InsertAsync(extraProducts: 70);
        await using var app = await StartAsync();
        using var http = SignIn(app);

        var total = 0;
        for (var page = 1; ; page++)
        {
            var response = await http.GetFromJsonAsync<FoodCatalogSearchResponse>(
                $"/api/v1/nutrition/catalog/search?pageSize=20&pageNumber={page}&query=testpager");
            total += response!.Items.Count;
            if (!response.HasMore) break;
        }

        Assert.Equal(50, total);
    }

    [PostgresFact]
    public async Task A_barcode_is_found_as_upc_and_as_ean()
    {
        await using var data = await SharedFoods.InsertAsync();
        await using var app = await StartAsync();
        using var http = SignIn(app);

        foreach (var code in new[] { "099000000004", "0099000000004" })
        {
            var response = await http.PostAsJsonAsync("/api/v1/nutrition/catalog/barcode", new BarcodeLookupRequest(code));
            var result = await response.Content.ReadFromJsonAsync<BarcodeLookupResult>();
            Assert.True(result!.IsFound);
            Assert.Equal((0, "mfr:test:bar"), (result.FoodItem!.Id, result.FoodItem.SeedCode));
        }

        var unknown = await http.PostAsJsonAsync("/api/v1/nutrition/catalog/barcode", new BarcodeLookupRequest("2000000000008"));
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
    }

    [PostgresFact]
    public async Task Several_spoken_names_are_matched_in_order()
    {
        await using var data = await SharedFoods.InsertAsync();
        await using var app = await StartAsync();
        using var http = SignIn(app);

        var response = await http.PostAsJsonAsync("/api/v1/nutrition/catalog/match",
            new FoodMatchRequest(["testkumquat", "qwzxvkjtest", "honey"]));
        var items = (await response.Content.ReadFromJsonAsync<FoodMatchResponse>())!.Items;
        Assert.Equal(["fdc:990000001", null, "Honey"], [items[0]?.SeedCode, items[1]?.SeedCode, items[2]?.Name]);

        foreach (var names in new[] { [], Enumerable.Repeat("honey", 11).ToArray() })
            Assert.Equal(HttpStatusCode.BadRequest,
                (await http.PostAsJsonAsync("/api/v1/nutrition/catalog/match", new FoodMatchRequest(names))).StatusCode);
    }

    private static HttpClient SignIn(WebApplication app)
    {
        var http = app.GetTestClient();
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", CreateAccessToken(Guid.NewGuid()));
        return http;
    }

    private static async Task<WebApplication> StartAsync()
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
        var app = ApiApplication.Build(builder, services =>
        {
            services.AddDataProtection().UseEphemeralDataProtectionProvider();
            services.RemoveAll<IAccountAuthenticationUseCase>();
            services.AddSingleton<IAccountAuthenticationUseCase>(new SyntheticAuthentication());
        });
        await app.StartAsync();
        return app;
    }

    private static async Task<IReadOnlyList<FoodCatalogItemDto>> SearchAsync(HttpClient http, string query)
    {
        var response = await http.GetFromJsonAsync<FoodCatalogSearchResponse>(
            $"/api/v1/nutrition/catalog/search?pageSize=50&query={Uri.EscapeDataString(query)}");
        Assert.NotNull(response);
        return response.Items;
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

    /// <summary>A few made-up products in the shared database, removed when the test ends.</summary>
    private sealed class SharedFoods : IAsyncDisposable
    {
        private const string DeleteSql = """
            DELETE FROM catalog.generic_foods WHERE code = 'fdc:990000001';
            DELETE FROM catalog.off_products WHERE code LIKE 'off:99%';
            DELETE FROM catalog.brand_products WHERE code = 'mfr:test:bar';
            """;

        public static async Task<SharedFoods> InsertAsync(int extraProducts = 0)
        {
            await ExecuteAsync(DeleteSql + $"""
                INSERT INTO catalog.generic_foods (code, name, name_ru, category, kcal, protein, carbs, fat, popularity)
                VALUES ('fdc:990000001', 'Testkumquat, raw', 'Тесткумкват свежий', 'fruit', 71, 1.9, 15.9, 0.9, 0);
                INSERT INTO catalog.off_products (code, gtin, name, brand, kcal, protein, carbs, fat, popularity)
                VALUES ('off:9900000000011', 9900000000011, 'Testkumquat yogurt', 'Testliberté', 90, 5, 12, 2, 1),
                       ('off:9900000000028', 9900000000028, 'Testkumquat drink', NULL, 40, 0, 10, 0, 500);
                INSERT INTO catalog.off_products (code, gtin, name, brand, kcal, protein, carbs, fat, popularity)
                SELECT 'off:99' || n, 99 * 100000000000 + n, 'Testpager ' || n, NULL, 40, 0, 10, 0, 1
                FROM generate_series(10000000001, 10000000000 + {extraProducts}) AS n;
                INSERT INTO catalog.brand_products (code, gtin, name, brand, kcal, protein, carbs, fat, popularity)
                VALUES ('mfr:test:bar', 99000000004, 'Protein bar', 'Test', 350, 30, 30, 10, 0);
                """);
            return new SharedFoods();
        }

        public async ValueTask DisposeAsync() => await ExecuteAsync(DeleteSql);

        private static async Task ExecuteAsync(string sql)
        {
            await using var connection = new NpgsqlConnection(TestPostgresConnection.Require("mc_test_"));
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand(sql, connection);
            await command.ExecuteNonQueryAsync();
        }
    }
}
