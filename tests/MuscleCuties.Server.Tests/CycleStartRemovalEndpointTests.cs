using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using MuscleCuties.Server;
using Xunit;

namespace MuscleCuties.Server.Tests;

/// <summary>Removing a period start is served, and only to a signed-in caller.</summary>
public sealed class CycleStartRemovalEndpointTests
{
    [Fact]
    public async Task AnAnonymousCallerIsRefused()
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
        builder.WebHost.UseTestServer();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:PostgreSql"] = "Host=127.0.0.1;Port=1;Database=synthetic;Username=synthetic;Password=synthetic",
            ["Authentication:SigningKey"] = "synthetic-cycle-start-signing-key-for-tests-only",
            ["Authentication:Issuer"] = "SyntheticServer",
            ["Authentication:Audience"] = "SyntheticClient"
        });
        await using var app = ApiApplication.Build(builder);
        await app.StartAsync();
        using var client = app.GetTestClient();

        using var response = await client.DeleteAsync("/api/v1/cycle/history/starts/2026-12-18");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        await app.StopAsync();
    }
}
