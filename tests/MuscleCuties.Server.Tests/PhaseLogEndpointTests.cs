using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.IdentityModel.Tokens;
using MuscleCuties.Server;
using MuscleCuties.UseCases.Features.Account.Authentication;
using MuscleCuties.UseCases.Features.Cycle.Contracts;
using MuscleCuties.UseCases.Features.Cycle.PhaseLog;
using Xunit;

namespace MuscleCuties.Server.Tests;

/// <summary>A day is saved without a phase only when the body leaves it out, never by naming an unknown one.</summary>
public sealed class PhaseLogEndpointTests
{
    private const string SigningKey = "synthetic-phase-log-signing-key-for-tests-only";

    [Theory]
    [InlineData(null, "Light", HttpStatusCode.OK)]
    [InlineData("Unknown", "Light", HttpStatusCode.BadRequest)]
    [InlineData(null, null, HttpStatusCode.BadRequest)]
    public async Task OnlyALeftOutPhaseStoresAFlowAlone(string? phase, string? flow, HttpStatusCode expected)
    {
        var store = new Store();
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
        builder.WebHost.UseTestServer();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:PostgreSql"] = "Host=127.0.0.1;Port=1;Database=synthetic;Username=synthetic;Password=synthetic",
            ["Authentication:SigningKey"] = SigningKey,
            ["Authentication:Issuer"] = "SyntheticServer",
            ["Authentication:Audience"] = "SyntheticClient"
        });
        await using var app = ApiApplication.Build(builder, services =>
        {
            services.RemoveAll<ICyclePhaseLogStore>();
            services.AddSingleton<ICyclePhaseLogStore>(store);
            services.RemoveAll<IAccountAuthenticationUseCase>();
            services.AddSingleton<IAccountAuthenticationUseCase>(new UnrevokedAuthentication());
        });
        await app.StartAsync();
        using var client = app.GetTestClient();
        var token = new JwtSecurityToken("SyntheticServer", "SyntheticClient",
            [new Claim("sub", Guid.NewGuid().ToString("D")), new Claim("jti", Guid.NewGuid().ToString("D")),
                new Claim("sid", Guid.NewGuid().ToString("D"))],
            DateTime.UtcNow.AddMinutes(-1), DateTime.UtcNow.AddMinutes(10),
            new SigningCredentials(new SymmetricSecurityKey(Encoding.UTF8.GetBytes(SigningKey)), SecurityAlgorithms.HmacSha256));
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", new JwtSecurityTokenHandler().WriteToken(token));

        using var response = await client.PutAsJsonAsync("/api/v1/cycle/history/phases",
            new { localDate = new DateOnly(2026, 12, 18), phase, flowIntensity = flow });

        Assert.Equal(expected, response.StatusCode);
        Assert.Equal(expected == HttpStatusCode.OK ? CyclePhaseDto.Unknown : null, store.Saved?.Phase);
        await app.StopAsync();
    }

    private sealed class Store : ICyclePhaseLogStore
    {
        public SaveCyclePhaseLogInput? Saved { get; private set; }

        public Task<SaveCyclePhaseLogOutput> UpsertAsync(SaveCyclePhaseLogInput input, CancellationToken cancellationToken)
        {
            Saved = input;
            return Task.FromResult(new SaveCyclePhaseLogOutput(SaveCyclePhaseLogOutcomeKind.Saved));
        }

        public Task<SaveCyclePhaseLogOutput> RemoveStartAsync(Guid ownerId, DateOnly localDate,
            CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
