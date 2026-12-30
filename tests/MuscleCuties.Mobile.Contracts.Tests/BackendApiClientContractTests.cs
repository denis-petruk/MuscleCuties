using System.Net;
using System.Text;
using System.Text.Json;
using MuscleCuties.Infrastructure.ApiClient;
using MuscleCuties.Infrastructure.Cloud;
using MuscleCuties.UseCases.Features.Caching;
using Xunit;

namespace MuscleCuties.Mobile.Contracts.Tests;

public sealed class BackendApiClientContractTests
{
    [Fact]
    public async Task ProfileAndSignInReadTheSameLocalUserId()
    {
        // This account id hashes to a negative number, where the two derivations used to differ.
        var store = new StubTokenStore(Guid.Parse("80000001-0000-0000-0000-000000000000"));

        var profileId = await new CloudProfileAccountSession(store).GetCurrentUserIdAsync(default);
        var signInId = await new MuscleCuties.Core.Services.Auth.CloudAuthService(store, null!, null!).GetCurrentUserIdAsync();

        Assert.Equal(signInId, profileId);
    }

    [Fact]
    public async Task OnlyAccountDeletionUsesLongerDedicatedTransport()
    {
        var routes = new List<(string Route, string Transport)>();
        using var normal = new HttpClient(new StubHandler(request =>
        {
            routes.Add((request.RequestUri!.AbsolutePath, "normal"));
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}") };
        })) { BaseAddress = new Uri("https://example.invalid"), Timeout = TimeSpan.FromSeconds(15) };
        using var deletion = new HttpClient(new StubHandler(request =>
        {
            routes.Add((request.RequestUri!.AbsolutePath, "deletion"));
            Assert.Equal("access", request.Headers.Authorization?.Parameter);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}") };
        })) { BaseAddress = normal.BaseAddress, Timeout = TimeSpan.FromSeconds(35) };
        var client = new MuscleCutiesBackendApiClient(normal, new StubTokenStore(Guid.NewGuid()),
            new EmptyCacheService(), new OnlineAuthorityGate(), deletionHttpClient: deletion);

        await client.SendMutationAsync<object, JsonElement>(HttpMethod.Delete, "/api/v1/accounts/me", new { });
        await client.SendMutationAsync<object, JsonElement>(HttpMethod.Delete, "/api/v1/photos/1", new { });
        await client.GetAsync<JsonElement>("/api/v1/dashboard/overview");

        Assert.Equal(new[] { ("/api/v1/accounts/me", "deletion"), ("/api/v1/photos/1", "normal"),
            ("/api/v1/dashboard/overview", "normal") }, routes);
    }

    [Fact]
    public async Task GetAsync_Maps429ToRateLimited()
    {
        var client = CreateClient(_ => new HttpResponseMessage(HttpStatusCode.TooManyRequests)
        {
            Content = new StringContent("{\"error\":\"tooManyRequests\"}", Encoding.UTF8, "application/json")
        });

        var result = await client.GetAsync<JsonElement>("/api/v1/dashboard/overview");

        Assert.Equal(BackendApiStatus.RateLimited, result.Status);
        Assert.Equal("tooManyRequests", result.ErrorCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, result.ResponseStatusCode);
    }

    [Theory]
    [InlineData(HttpStatusCode.RequestTimeout)]
    [InlineData(HttpStatusCode.GatewayTimeout)]
    public async Task GetAsync_MapsTimeoutStatusCodesToTimeout(HttpStatusCode statusCode)
    {
        var client = CreateClient(_ => new HttpResponseMessage(statusCode));

        var result = await client.GetAsync<JsonElement>("/api/v1/dashboard/overview");

        Assert.Equal(BackendApiStatus.Timeout, result.Status);
        Assert.Equal("timeout", result.ErrorCode);
        Assert.Equal(statusCode, result.ResponseStatusCode);
    }

    [Fact]
    public async Task GetCycleOverviewWithOfflineCache_WhenServerReturnsUnexpectedJson_DoesNotReturnSuccessWithNull()
    {
        var apiClient = CreateClient(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("{\"unexpected\":true}", Encoding.UTF8, "application/json")
        });
        var gateway = new MobileJourneyCloudGateway(
            apiClient,
            new StubTokenStore(Guid.NewGuid()),
            new EmptyCacheService(),
            TimeProvider.System);

        var result = await gateway.GetCycleOverviewWithOfflineCacheAsync(new DateOnly(2026, 12, 9));

        Assert.Equal(BackendApiStatus.ServerError, result.Status);
        Assert.Equal("invalidPayload", result.ErrorCode);
        Assert.Null(result.Data);
    }

    [Fact]
    public async Task GetNutritionTargetsWithOfflineCache_WhenServerReturnsUnexpectedJson_DoesNotReturnSuccessWithNull()
    {
        var apiClient = CreateClient(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("{\"unexpected\":true}", Encoding.UTF8, "application/json")
        });
        var gateway = new MobileJourneyCloudGateway(
            apiClient,
            new StubTokenStore(Guid.NewGuid()),
            new EmptyCacheService(),
            TimeProvider.System);

        var result = await gateway.GetNutritionTargetsWithOfflineCacheAsync(new DateOnly(2026, 12, 9));

        Assert.Equal(BackendApiStatus.ServerError, result.Status);
        Assert.Equal("invalidPayload", result.ErrorCode);
        Assert.Null(result.Data);
    }

    [Fact]
    public async Task GetActiveWorkoutWithOfflineCache_WhenServerReturnsUnexpectedJson_DoesNotReturnSuccessWithNull()
    {
        var apiClient = CreateClient(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("{\"unexpected\":true}", Encoding.UTF8, "application/json")
        });
        var gateway = new MobileJourneyCloudGateway(
            apiClient,
            new StubTokenStore(Guid.NewGuid()),
            new EmptyCacheService(),
            TimeProvider.System);

        var result = await gateway.GetActiveWorkoutWithOfflineCacheAsync(Guid.NewGuid());

        Assert.Equal(BackendApiStatus.ServerError, result.Status);
        Assert.Equal("invalidPayload", result.ErrorCode);
        Assert.Null(result.Data);
    }

    [Fact]
    public async Task RecentFoods_CarryTheOptionalCatalogSeedCode_AndReadAnOlderServerWithoutIt()
    {
        const string seedCode = "urn:musclecuties:seed:v1:13beb208-be92-4686-9ace-babebc89f014";
        var client = CreateClient(request =>
        {
            var body = RecentFoodsJson(request.RequestUri!.AbsolutePath, seedCode);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        });

        var recent = await new CloudNutritionDailyLogStore(client).GetRecentIngredientsAsync(new DateOnly(2026, 12, 22), null);

        Assert.Equal(seedCode, Assert.Single(recent, item => item.Name == "Carrot, raw").CatalogFoodSeedCode);
        Assert.Null(Assert.Single(recent, item => item.Name == "Typed food").CatalogFoodSeedCode);
    }

    [Fact]
    public async Task DiaryEntries_AreReadInLocalTime_KeepTheirInstantAndStoredDay_AndAMealKeepsItsClockTime()
    {
        var snapshotId = Guid.NewGuid();
        var loggedAt = new DateTime(2026, 12, 25, 2, 30, 0, DateTimeKind.Utc);
        var snapshot = $$"""
            {"identity":"snapshot:{{snapshotId:N}}","date":"2026-12-24","mealType":0,"name":"Oats","servingSize":100,"servingUnit":"g",
             "servingsCount":1,"calories":41,"protein":1,"carbs":10,"fat":0,"loggedAtUtc":"2026-12-25T02:30:00Z","isEditable":true}
            """;
        // A meal stores the clock time she chose, so it is not converted.
        var meal = snapshot.Replace($"snapshot:{snapshotId:N}", $"meal:{Guid.NewGuid():N}", StringComparison.Ordinal)
            .Replace("\"isEditable\":true", "\"isEditable\":false,\"loggedMealId\":7", StringComparison.Ordinal);
        string? saved = null;
        var store = new CloudNutritionDailyLogStore(CreateClient(request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (request.Method == HttpMethod.Put) saved = request.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
            var body = request.Method == HttpMethod.Put ? """{"identity":"saved"}"""
                : path.Contains("/entries/", StringComparison.Ordinal) ? snapshot
                : $$"""
                    {"logId":"{{Guid.Empty}}","date":"2026-12-24","waterIntakeMl":0,"notes":null,"targetCalories":2000,"targetProtein":100,
                     "targetCarbs":200,"targetFat":50,"entries":[{{snapshot}},{{meal}}],"nextPageToken":null}
                    """;
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        }));

        var item = await store.GetFoodItemAsync(snapshotId);
        var entries = (await store.GetLogForDateAsync(new DateOnly(2026, 12, 24))).Entries;
        await store.SaveFoodItemAsync(item!.LocalDate!.Value, item, true);

        Assert.Equal(new DateOnly(2026, 12, 24), item.LocalDate);
        Assert.Equal((loggedAt.ToLocalTime(), DateTimeKind.Local), (item.LoggedAtTimestamp, item.LoggedAtTimestamp.Kind));
        Assert.Equal(loggedAt.TimeOfDay, entries[1].LoggedAtTimestamp.TimeOfDay);
        using var request = JsonDocument.Parse(saved!);
        Assert.Equal(loggedAt, request.RootElement.GetProperty("loggedAtUtc").GetDateTime().ToUniversalTime());
    }

    // The strings live outside the test, so its own body stays readable.
    private static string RecentFoodsJson(string path, string seedCode)
    {
        const string entry = """
            {"identity":"meal:%ID%","date":"2026-12-22","mealType":%MEAL%,"name":"%NAME%","servingSize":100,"servingUnit":"g",
             "servingsCount":1,"calories":41,"protein":1,"carbs":10,"fat":0,"loggedAtUtc":"2026-12-22T12:00:00Z","isEditable":false%EXTRA%}
            """;
        string Entry(string name, string extra) => entry.Replace("%ID%", Guid.NewGuid().ToString("N"), StringComparison.Ordinal)
            .Replace("%MEAL%", "1", StringComparison.Ordinal)
            .Replace("%NAME%", name, StringComparison.Ordinal).Replace("%EXTRA%", extra, StringComparison.Ordinal);
        return path.EndsWith("/history", StringComparison.Ordinal)
                ? """{"days":[{"date":"2026-12-22","calories":82,"protein":2,"carbs":20,"fat":0,"waterIntakeMl":0,"itemsCount":2}],"nextBeforeDate":null}"""
                : $$"""
                    {"logId":"{{Guid.Empty}}","date":"2026-12-22","waterIntakeMl":0,"notes":null,"targetCalories":2000,"targetProtein":100,
                     "targetCarbs":200,"targetFat":50,"entries":[{{Entry("Carrot, raw", $",\"catalogFoodSeedCode\":\"{seedCode}\"")}},{{Entry("Typed food", string.Empty)}}],
                     "nextPageToken":null}
                    """;
    }

    private static MuscleCutiesBackendApiClient CreateClient(Func<HttpRequestMessage, HttpResponseMessage> responder)
    {
        var httpClient = new HttpClient(new StubHandler(responder))
        {
            BaseAddress = new Uri("https://example.invalid")
        };
        return new MuscleCutiesBackendApiClient(
            httpClient,
            new StubTokenStore(Guid.NewGuid()),
            new EmptyCacheService(),
            new OnlineAuthorityGate());
    }

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(responder(request));
    }

    private sealed class StubTokenStore(Guid accountId) : IBackendSessionTokenStore
    {
        public Task<BackendSessionTokens?> ReadTokensAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<BackendSessionTokens?>(new BackendSessionTokens(
                accountId, "access", "refresh", DateTimeOffset.UtcNow.AddHours(1)));
        public Task WriteTokensAsync(BackendSessionTokens tokens, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
        public Task ClearTokensAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class OnlineAuthorityGate : ICloudAuthorityGate
    {
        public int AuthorityVersion => 1;
        public CloudAuthorityMode CurrentMode => CloudAuthorityMode.ServerAuthoritativeCutover;
        public bool IsNetworkOnline => true;
        public void SetAuthorityMode(CloudAuthorityMode mode) { }
        public void SetNetworkOnline(bool isOnline) { }
        public OfflineWriteCheckResult EvaluateWriteAllowed(string operationName) => new(true, null, null);
    }

    private sealed class EmptyCacheService : ILocalCacheService
    {
        public Task ActivateAccountAsync(Guid accountId, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task ClearAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task SaveCycleStateSnapshotAsync(Guid accountId, CycleStateSnapshot snapshot, DateTimeOffset capturedAtUtc, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<CachedSnapshotEnvelope<CycleStateSnapshot>?> LoadCycleStateSnapshotAsync(Guid accountId, CancellationToken cancellationToken = default) => Task.FromResult<CachedSnapshotEnvelope<CycleStateSnapshot>?>(null);
        public Task SaveNutritionTargetsSnapshotAsync(Guid accountId, DailyNutritionTargetsSnapshot snapshot, DateTimeOffset capturedAtUtc, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<CachedSnapshotEnvelope<DailyNutritionTargetsSnapshot>?> LoadNutritionTargetsSnapshotAsync(Guid accountId, CancellationToken cancellationToken = default) => Task.FromResult<CachedSnapshotEnvelope<DailyNutritionTargetsSnapshot>?>(null);
        public Task SaveActiveWorkoutSnapshotAsync(Guid accountId, ActiveWorkoutSessionSnapshot snapshot, DateTimeOffset capturedAtUtc, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<CachedSnapshotEnvelope<ActiveWorkoutSessionSnapshot>?> LoadActiveWorkoutSnapshotAsync(Guid accountId, CancellationToken cancellationToken = default) => Task.FromResult<CachedSnapshotEnvelope<ActiveWorkoutSessionSnapshot>?>(null);
        public Task SaveRollingPlanSnapshotAsync(Guid accountId, RollingPlanCacheSnapshot snapshot, DateTimeOffset capturedAtUtc, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<CachedSnapshotEnvelope<RollingPlanCacheSnapshot>?> LoadRollingPlanSnapshotAsync(Guid accountId, CancellationToken cancellationToken = default) => Task.FromResult<CachedSnapshotEnvelope<RollingPlanCacheSnapshot>?>(null);
    }
}
