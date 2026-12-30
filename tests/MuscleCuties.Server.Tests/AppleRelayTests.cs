using System.Net;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Amazon.Lambda;
using Amazon.Lambda.Model;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using MuscleCuties.Infrastructure.PostgreSql.Account.Authentication;
using MuscleCuties.Server;
using Xunit;

namespace MuscleCuties.Server.Tests;

/// <summary>The beta function reaches Apple only through the relay, so its calls must arrive there unchanged.</summary>
public sealed class AppleRelayTests
{
    private const string RevokeUrl = "https://appleid.apple.com/auth/revoke";

    [Fact]
    public async Task RevocationIsCarriedByTheRelayAndItsAnswerComesBack()
    {
        var lambda = FakeLambda.Answering("""{"status":400,"body":"{\"error\":\"invalid_grant\"}"}""");
        using var client = new HttpClient(new AppleRelayHandler(lambda, "relay"));

        using var response = await client.PostAsync(RevokeUrl,
            new FormUrlEncodedContent(new Dictionary<string, string> { ["token"] = "a+b" }));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("""{"error":"invalid_grant"}""", await response.Content.ReadAsStringAsync());
        var sent = ((FakeLambda)(object)lambda).Sent!;
        Assert.Equal("relay", sent.FunctionName);
        using var payload = JsonDocument.Parse(sent.Payload);
        Assert.Equal("POST", payload.RootElement.GetProperty("method").GetString());
        Assert.Equal("/auth/revoke", payload.RootElement.GetProperty("path").GetString());
        Assert.Equal("token=a%2Bb", payload.RootElement.GetProperty("body").GetString());
    }

    [Fact]
    public async Task RelayFailuresLookLikeAnUnreachableHost()
    {
        using var crashed = new HttpClient(new AppleRelayHandler(FakeLambda.Answering("{}", "Unhandled"), "relay"));
        using var denied = new HttpClient(new AppleRelayHandler(
            FakeLambda.Failing(new AmazonLambdaException("denied")), "relay"));

        await Assert.ThrowsAsync<HttpRequestException>(() => crashed.GetAsync(RevokeUrl));
        await Assert.ThrowsAsync<HttpRequestException>(() => denied.GetAsync(RevokeUrl));
    }

    [Fact]
    public async Task OnlyAppleRequestsAreRelayed()
    {
        var lambda = FakeLambda.Answering("""{"status":200,"body":""}""");
        using var client = new HttpClient(new AppleRelayHandler(lambda, "relay"));

        await Assert.ThrowsAsync<HttpRequestException>(() => client.GetAsync("https://example.test/auth/keys"));
        Assert.Null(((FakeLambda)(object)lambda).Sent);
    }

    [Theory]
    [InlineData("AppleAccountTokenRevoker")]
    [InlineData("AppleJwks")]
    public async Task InsideLambdaTheAppleClientsUseTheRelay(string clientName)
    {
        var lambda = FakeLambda.Answering("""{"status":200,"body":"{}"}""");
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:PostgreSql"] = "Host=127.0.0.1;Port=1;Database=synthetic;Username=synthetic;Password=synthetic",
            ["Authentication:SigningKey"] = "synthetic-apple-relay-test-signing-key-only",
            ["Authentication:Issuer"] = "synthetic-apple-relay-tests",
            ["Authentication:Audience"] = "synthetic-apple-relay-client",
            ["AWS_LAMBDA_FUNCTION_NAME"] = "synthetic-backend",
            ["AppleSignIn:RelayFunctionName"] = "relay"
        });
        await using var app = ApiApplication.Build(builder, services =>
        {
            services.RemoveAll<IAmazonLambda>();
            services.AddSingleton(lambda);
        });

        using var client = app.Services.GetRequiredService<IHttpClientFactory>().CreateClient(clientName);
        using var response = await client.GetAsync("https://appleid.apple.com/auth/keys");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("relay", ((FakeLambda)(object)lambda).Sent?.FunctionName);
    }

    /// <summary>Answers InvokeAsync and nothing else, so the test needs no AWS credentials.</summary>
    public class FakeLambda : DispatchProxy
    {
        private Func<Task<InvokeResponse>> answer = null!;

        public InvokeRequest? Sent { get; private set; }

        public static IAmazonLambda Answering(string payload, string? functionError = null) =>
            Create(() => Task.FromResult(new InvokeResponse
            {
                FunctionError = functionError,
                Payload = new MemoryStream(Encoding.UTF8.GetBytes(payload))
            }));

        public static IAmazonLambda Failing(Exception exception) =>
            Create(() => Task.FromException<InvokeResponse>(exception));

        private static IAmazonLambda Create(Func<Task<InvokeResponse>> answer)
        {
            var lambda = Create<IAmazonLambda, FakeLambda>();
            ((FakeLambda)(object)lambda).answer = answer;
            return lambda;
        }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod?.Name == "Dispose")
                return null;
            Sent = (InvokeRequest)args![0]!;
            return answer();
        }
    }
}
