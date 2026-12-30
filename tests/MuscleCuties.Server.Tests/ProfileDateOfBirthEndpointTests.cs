using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.Tokens;
using MuscleCuties.Server;
using MuscleCuties.UseCases.Features.Account.Authentication;
using MuscleCuties.UseCases.Features.Profile.ServerProfile;
using Xunit;

namespace MuscleCuties.Server.Tests;

/// <summary>
///     The profile endpoint is the one route that writes a stored date of birth, so the age gate has to hold over
///     HTTP and not only inside the rule: a missing, future or under-18 date is refused without reaching the store,
///     while an eligible one is saved.
/// </summary>
public sealed class ProfileDateOfBirthEndpointTests
{
    private const string ProfileRoute = "/api/v1/profile";
    private const int ExpectedVersion = 1;
    private const int EligibleAgeYears = 30;
    private const int UnderageYears = 17;
    private static readonly Guid SyntheticUserId = Guid.Parse("a3bef469-af83-48c3-b19f-710174691261");

    [Theory]
    [InlineData("missing")]
    [InlineData("future")]
    [InlineData("underage")]
    public async Task ProfileEndpointRefusesAMissingFutureOrUnderageDateOfBirth(string dateCase)
    {
        await using var fixture = await Fixture.StartAsync();
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        DateOnly? dateOfBirth = dateCase switch
        {
            "future" => today.AddDays(1),
            "underage" => today.AddYears(-UnderageYears),
            _ => null
        };

        var response = await fixture.PutProfileAsync(dateOfBirth);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("invalidProfileRequest", body.GetProperty("code").GetString());
        Assert.Null(fixture.Profile.LastRequest);
    }

    [Fact]
    public async Task ProfileEndpointSavesAnEligibleDateOfBirth()
    {
        await using var fixture = await Fixture.StartAsync();
        var dateOfBirth = DateOnly.FromDateTime(DateTime.UtcNow.AddYears(-EligibleAgeYears));

        var response = await fixture.PutProfileAsync(dateOfBirth);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var stored = Assert.IsType<UpdateServerProfileRequest>(fixture.Profile.LastRequest);
        Assert.Equal(SyntheticUserId, stored.UserId);
        Assert.True(stored.SetDateOfBirth);
        Assert.Equal(dateOfBirth, stored.DateOfBirth);
    }

    private sealed class Fixture(WebApplication app, ProfileStoreSpy profile) : IAsyncDisposable
    {
        private const string TestSigningKey = "synthetic-profile-birth-date-signing-key-only";
        private const string TestIssuer = "synthetic-profile-birth-date-tests";
        private const string TestAudience = "synthetic-profile-birth-date-client";

        public HttpClient Client { get; } = app.GetTestClient();
        public ProfileStoreSpy Profile { get; } = profile;

        public async Task<HttpResponseMessage> PutProfileAsync(DateOnly? dateOfBirth)
        {
            using var request = new HttpRequestMessage(HttpMethod.Put, ProfileRoute)
            {
                Content = JsonContent.Create(new
                {
                    expectedVersion = ExpectedVersion,
                    dateOfBirth,
                    setDateOfBirth = true
                })
            };
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", CreateAccessToken());
            return await Client.SendAsync(request);
        }

        public static async Task<Fixture> StartAsync()
        {
            var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
            builder.WebHost.UseTestServer();
            builder.Logging.ClearProviders();
            builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:PostgreSql"] = "Host=127.0.0.1;Port=1;Database=synthetic;Username=synthetic;Password=synthetic",
                ["Authentication:SigningKey"] = TestSigningKey,
                ["Authentication:Issuer"] = TestIssuer,
                ["Authentication:Audience"] = TestAudience
            });
            var profile = new ProfileStoreSpy();
            var app = ApiApplication.Build(builder, services =>
            {
                services.RemoveAll<IServerProfileDataStore>();
                services.AddSingleton<IServerProfileDataStore>(profile);
                services.RemoveAll<IAccountAuthenticationUseCase>();
                services.AddSingleton<IAccountAuthenticationUseCase>(new UnrevokedAuthentication());
            });
            await app.StartAsync();
            return new Fixture(app, profile);
        }

        private static string CreateAccessToken()
        {
            var credentials = new SigningCredentials(
                new SymmetricSecurityKey(Encoding.UTF8.GetBytes(TestSigningKey)),
                SecurityAlgorithms.HmacSha256);
            var token = new JwtSecurityToken(
                issuer: TestIssuer,
                audience: TestAudience,
                claims:
                [
                    new Claim("sub", SyntheticUserId.ToString("D")),
                    new Claim("jti", Guid.CreateVersion7().ToString("D")),
                    new Claim("sid", Guid.CreateVersion7().ToString("D"))
                ],
                notBefore: DateTime.UtcNow.AddMinutes(-1),
                expires: DateTime.UtcNow.AddMinutes(10),
                signingCredentials: credentials);
            return new JwtSecurityTokenHandler().WriteToken(token);
        }

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await app.DisposeAsync();
        }
    }

    /// <summary>The profile persistence, recording only the write the endpoint was allowed to make.</summary>
    private sealed class ProfileStoreSpy : IServerProfileDataStore
    {
        public UpdateServerProfileRequest? LastRequest { get; private set; }

        public Task<ServerProfileSnapshot?> LoadAsync(Guid userId, CancellationToken cancellationToken) =>
            Task.FromResult<ServerProfileSnapshot?>(null);

        public Task<ServerProfileWriteResult> UpdateProfileAsync(
            UpdateServerProfileRequest request,
            CancellationToken cancellationToken)
        {
            LastRequest = request;
            return Task.FromResult(new ServerProfileWriteResult(
                ServerProfileWriteStatus.Saved, request.ExpectedVersion + 1));
        }

        public Task<ServerProfileWriteResult> UpdateNutritionPreferencesAsync(
            UpdateServerNutritionPreferencesRequest request,
            CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<ServerProfileWriteResult> UpdateWorkoutPreferencesAsync(
            UpdateServerWorkoutPreferencesRequest request,
            CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<ServerProfileWriteResult> UpdateNutritionTargetsAsync(
            UpdateServerNutritionTargetsRequest request,
            CancellationToken cancellationToken) => throw new NotSupportedException();
    }

}
