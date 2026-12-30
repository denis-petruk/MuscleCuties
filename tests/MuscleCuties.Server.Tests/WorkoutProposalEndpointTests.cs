using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.IdentityModel.Tokens;
using MuscleCuties.Server;
using MuscleCuties.UseCases.Features.Account.Authentication;
using MuscleCuties.UseCases.Features.Workout.ActiveSession;
using Xunit;

namespace MuscleCuties.Server.Tests;

public sealed class WorkoutProposalEndpointTests
{
    private const string SyntheticConnectionString =
        "Host=127.0.0.1;Port=1;Database=synthetic;Username=synthetic;Password=synthetic";
    private const string SigningKey = "synthetic-workout-proposal-endpoint-signing-key-for-tests-only";
    private const string Issuer = "SyntheticServer";
    private const string Audience = "SyntheticClient";

    [Fact]
    public async Task UnsafeFinishReturnsSpecificConflictSoTheUserCanRecover()
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
        builder.WebHost.UseTestServer();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:PostgreSql"] = SyntheticConnectionString,
            ["Authentication:SigningKey"] = SigningKey,
            ["Authentication:Issuer"] = Issuer,
            ["Authentication:Audience"] = Audience
        });
        await using var app = ApiApplication.Build(builder, services =>
        {
            services.RemoveAll<IWorkoutActiveSessionStore>();
            services.AddSingleton<IWorkoutActiveSessionStore>(new UnsafeFinishStore());
            services.RemoveAll<IAccountAuthenticationUseCase>();
            services.AddSingleton<IAccountAuthenticationUseCase>(new UnrevokedAuthentication());
        });
        await app.StartAsync();
        using var client = app.GetTestClient();
        var credentials = new SigningCredentials(new SymmetricSecurityKey(Encoding.UTF8.GetBytes(SigningKey)),
            SecurityAlgorithms.HmacSha256);
        var token = new JwtSecurityToken(Issuer, Audience,
            [new Claim("sub", Guid.NewGuid().ToString()), new Claim("jti", Guid.NewGuid().ToString()),
                new Claim("sid", Guid.NewGuid().ToString())],
            expires: DateTime.UtcNow.AddMinutes(5), signingCredentials: credentials);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", new JwtSecurityTokenHandler().WriteToken(token));
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/workouts/sessions/{Guid.NewGuid():D}/finish")
        {
            Content = JsonContent.Create(new { idempotencyKey = "synthetic-finish", completedAtUtc = DateTime.UtcNow, totalDurationSeconds = 30 })
        };

        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("WorkoutActivityNoLongerSafe", body.GetProperty("code").GetString());
    }

    [Theory]
    [InlineData("/api/v1/workouts/plan/reconcile")]
    [InlineData("/api/v1/workouts/plan/strength-proposals")]
    [InlineData("/api/v1/workouts/plan/strength-proposals/00000000-0000-0000-0000-000000000001/accept")]
    public async Task ProposalMutationRoutesRejectAnonymousCallers(string route)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
        builder.WebHost.UseTestServer();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:PostgreSql"] = SyntheticConnectionString,
            ["Authentication:SigningKey"] = SigningKey,
            ["Authentication:Issuer"] = Issuer,
            ["Authentication:Audience"] = Audience
        });

        await using var app = ApiApplication.Build(builder);
        await app.StartAsync();
        using var client = app.GetTestClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, route)
        {
            Content = new StringContent("{}", System.Text.Encoding.UTF8, "application/json")
        };

        var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        await app.StopAsync();
    }

    [Fact]
    public async Task SaveAnswersConflictDoesNotLeakInternalExceptionMessage()
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
        builder.WebHost.UseTestServer();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:PostgreSql"] = SyntheticConnectionString,
            ["Authentication:SigningKey"] = SigningKey,
            ["Authentication:Issuer"] = Issuer,
            ["Authentication:Audience"] = Audience
        });
        await using var app = ApiApplication.Build(builder, services =>
        {
            services.RemoveAll<MuscleCuties.UseCases.Features.Workout.Planning.IStrengthPlanProposalStoreV020>();
            services.AddSingleton<MuscleCuties.UseCases.Features.Workout.Planning.IStrengthPlanProposalStoreV020>(
                new ThrowingAnswersStore());
            services.RemoveAll<IAccountAuthenticationUseCase>();
            services.AddSingleton<IAccountAuthenticationUseCase>(new UnrevokedAuthentication());
        });
        await app.StartAsync();
        using var client = app.GetTestClient();
        var credentials = new SigningCredentials(new SymmetricSecurityKey(Encoding.UTF8.GetBytes(SigningKey)),
            SecurityAlgorithms.HmacSha256);
        var token = new JwtSecurityToken(Issuer, Audience,
            [new Claim("sub", Guid.NewGuid().ToString()), new Claim("jti", Guid.NewGuid().ToString()),
                new Claim("sid", Guid.NewGuid().ToString())],
            expires: DateTime.UtcNow.AddMinutes(5), signingCredentials: credentials);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", new JwtSecurityTokenHandler().WriteToken(token));
        using var request = new HttpRequestMessage(HttpMethod.Put, "/api/v1/workouts/plan/answers")
        {
            Content = JsonContent.Create(new { expectedVersion = 0, answers = Array.Empty<object>() })
        };

        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("WorkoutAnswersUnavailable", body.GetProperty("code").GetString());
        Assert.DoesNotContain("internal-sql-detail", body.GetProperty("message").GetString() ?? string.Empty, StringComparison.Ordinal);
        await app.StopAsync();
    }

    private sealed class ThrowingAnswersStore : MuscleCuties.UseCases.Features.Workout.Planning.IStrengthPlanProposalStoreV020
    {
        public Task<MuscleCuties.UseCases.Features.Workout.Planning.StrengthPlanProposalCreatedV020> SaveAsync(
            Guid userId,
            MuscleCuties.UseCases.Features.Workout.Planning.StrengthPlanPreviewRequestV020 request,
            MuscleCuties.UseCases.Features.Workout.Planning.StrengthPlanPreviewResponseV020 preview,
            CancellationToken ct) =>
            throw new NotSupportedException();
        public Task<MuscleCuties.UseCases.Features.Workout.Planning.PlanningLeaseResult> RenewAsync(
            Guid userId, MuscleCuties.UseCases.Features.Workout.Planning.PlanningLeaseRequest request, CancellationToken ct) =>
            throw new NotSupportedException();
        public Task<MuscleCuties.UseCases.Features.Workout.Planning.PlanningLeaseResult> CloseAsync(
            Guid userId, MuscleCuties.UseCases.Features.Workout.Planning.PlanningLeaseRequest request, CancellationToken ct) =>
            throw new NotSupportedException();
        public Task<MuscleCuties.UseCases.Features.Workout.Planning.PlanningLeaseResult> TakeoverAsync(
            Guid userId, Guid proposalId, CancellationToken ct) =>
            throw new NotSupportedException();
        public Task<MuscleCuties.UseCases.Features.Workout.Planning.ActivePlanningPreviewDto> GetActivePreviewAsync(Guid userId, CancellationToken ct) =>
            throw new NotSupportedException();
        public Task<MuscleCuties.UseCases.Features.Workout.Planning.SavedActivityAnswersDto> ReadAnswersAsync(Guid userId, CancellationToken ct) =>
            throw new NotSupportedException();
        public Task<MuscleCuties.UseCases.Features.Workout.Planning.SavedActivityAnswersDto> SaveAnswersAsync(
            Guid userId, MuscleCuties.UseCases.Features.Workout.Planning.SaveActivityAnswersRequest request, CancellationToken ct) =>
            throw new InvalidOperationException("internal-sql-detail: column foo does not exist");
    }

    private sealed class UnsafeFinishStore : IWorkoutActiveSessionStore
    {
        public Task<ActiveWorkoutSessionSnapshot?> FinishSessionAsync(Guid userId, FinishWorkoutSessionCommand command, CancellationToken ct) =>
            throw new WorkoutActivityNoLongerSafeException();
        public Task<IReadOnlyList<PlannedWorkoutSessionHistoryEntry>> GetPlannedSessionHistoryAsync(Guid userId, int workoutDayId, CancellationToken ct) => throw new NotSupportedException();
        public Task<ActiveWorkoutSessionSnapshot?> GetPlannedSessionAsync(Guid userId, int workoutDayId, CancellationToken ct) => throw new NotSupportedException();
        public Task<ActiveWorkoutSessionSnapshot?> GetSessionAsync(Guid userId, Guid sessionId, CancellationToken ct) => throw new NotSupportedException();
        public Task<(ActiveWorkoutSessionSnapshot? Current, ReadySessionBinding? Binding, bool Held)> ReadStartReplayAsync(Guid userId, Guid sessionId, CancellationToken ct) => throw new NotSupportedException();
        public Task<ActiveWorkoutSessionSnapshot> StartSessionAsync(Guid userId, StartWorkoutSessionCommand command, CancellationToken ct) => throw new NotSupportedException();
        public Task<ActiveWorkoutSessionSnapshot?> UpsertSetAsync(Guid userId, UpsertWorkoutSessionSetCommand command, CancellationToken ct) => throw new NotSupportedException();
        public Task<ActiveWorkoutSessionSnapshot?> CancelSessionAsync(Guid userId, CancelWorkoutSessionCommand command, CancellationToken ct) => throw new NotSupportedException();
        public Task<ActiveWorkoutSessionSnapshot?> ResumeTimingAsync(Guid userId, ResumeWorkoutTimingCommand command, CancellationToken ct) => throw new NotSupportedException();
        public Task<ActiveWorkoutSessionSnapshot?> CheckpointTimingAsync(Guid userId, CheckpointWorkoutTimingCommand command, CancellationToken ct) => throw new NotSupportedException();
    }

}
