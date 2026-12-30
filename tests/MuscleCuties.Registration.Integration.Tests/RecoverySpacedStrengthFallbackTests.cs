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
using MuscleCuties.Core.Models.Enums.Workout;
using MuscleCuties.Infrastructure.PostgreSql.Models.App;
using MuscleCuties.Infrastructure.PostgreSql.Persistence;
using MuscleCuties.Infrastructure.PostgreSql.Workout.Planning;
using MuscleCuties.Infrastructure.PostgreSql.Workout.Session;
using MuscleCuties.Server;
using MuscleCuties.UseCases.Features.Account.Authentication;
using MuscleCuties.UseCases.Features.Dashboard.Overview.Contracts;
using MuscleCuties.UseCases.Features.Profile.WorkoutPreferences;
using MuscleCuties.UseCases.Features.Workout.Contracts;
using MuscleCuties.UseCases.Features.Workout.Planning;
using Xunit;

namespace MuscleCuties.Registration.Integration.Tests;

[Collection(DisposableDatabaseCollection.Name)]
public sealed class RecoverySpacedStrengthFallbackTests(DisposableDatabaseFixture fixture)
{
    private const string ReducedFrequency = "SingleStrengthSessionForRecoverySpacing";
    private const int GeneralStrength = (int)WorkoutActivityDto.GeneralStrength;

    [PostgresFact]
    public async Task AdjacentDaysCanProduceOneApplyReadySessionWithoutChangingAvailability()
    {
        Assert.True(fixture.Available);
        var connection = await fixture.CreateCopyAsync("recovery_spacing");
        try
        {
            await using var db = Open(connection);
            var (user, priorPlan, today) = await SeedAsync(db, DayOfWeek.Thursday);
            var request = Request(today, DayOfWeek.Thursday);
            var previewer = new PreviewStrengthPlanV020UseCase(new PostgresStrengthPlanPreviewSourceV020(db));
            var review = GenerationPlanV2Mapper.ForCanonicalUse(
                await previewer.ExecuteAsync(user, request, CancellationToken.None));
            Assert.Empty(await db.WorkoutPlanProposalsV02.AsNoTracking().Where(row => row.UserId == user).ToListAsync());
            Assert.Equal(priorPlan, await ActivePlanAsync(db, user));
            var proposals = new PostgresStrengthPlanProposalStoreV020(db);
            var created = await new CreateStrengthPlanProposalV020UseCase(previewer, proposals)
                .ExecuteAsync(user, request, CancellationToken.None);
            Assert.True(created.IsPersisted && created.Preview.Status == "Feasible",
                $"Status={created.Preview.Status}; V2={created.Preview.GenerationV2?.Status}; "
                + $"Hard={string.Join(",", created.Preview.LimitationCodes)}; "
                + $"Advisory={string.Join(",", created.Preview.AdvisoryCodes)}; "
                + $"V2Sessions={created.Preview.GenerationV2?.Sessions.Count}; "
                + $"Scheduled={created.Preview.Sessions.Count(s => s.PlannedWeekday.HasValue)}");
            Assert.Contains(ReducedFrequency, review.AdvisoryCodes);
            Assert.Contains(ReducedFrequency, created.Preview.AdvisoryCodes);
            Assert.Equal(review.GenerationV2!.PrescriptionHash, created.Preview.GenerationV2!.PrescriptionHash);
            Assert.Equal(2, Assert.Single(created.Preview.MixedActivitySchedule!.Activities).TargetSessionsPerWeek);
            Assert.Equal(1, Assert.Single(created.Preview.MixedActivitySchedule.Activities).ScheduledSessionsPerWeek);
            Assert.True(created.Preview.RequiresReducedVolumeAcknowledgment);
            var session = Assert.Single(created.Preview.Sessions);
            Assert.Contains(session.PlannedWeekday!.Value, new[] { DayOfWeek.Wednesday, DayOfWeek.Thursday });
            var v2Session = Assert.Single(created.Preview.GenerationV2!.Sessions);
            Assert.Equal(session.PlannedWeekday.Value, v2Session.Weekday);
            Assert.NotEmpty(v2Session.Exercises);
            Assert.Equal(priorPlan, await ActivePlanAsync(db, user));

            var lease = Assert.IsType<PlanningLeaseDto>(created.Lease);
            var accept = new PostgresAcceptStrengthPlanProposalStoreV020(db);
            var acceptance = new AcceptStrengthPlanProposalRequestV020(created.ProposalId,
                lease.LeaseId, lease.Fence, created.ProposalVersion, ReplacementConfirmed: true);
            var declined = await accept.AcceptAsync(user, acceptance, CancellationToken.None);
            Assert.Equal("Conflict", declined.Status);
            Assert.Equal("ReducedVolumeAcknowledgmentRequired", declined.LimitationCode);
            Assert.Equal(priorPlan, await ActivePlanAsync(db, user));

            var accepted = await accept.AcceptAsync(user,
                acceptance with { ReducedVolumeAcknowledged = true }, CancellationToken.None);
            Assert.True(accepted.Status == "Accepted", $"Apply={accepted.Status}:{accepted.LimitationCode}");
            Assert.NotEqual(priorPlan, await ActivePlanAsync(db, user));
            Assert.Equal(accepted.PlanId, await ActivePlanAsync(db, user));
            var saved = await db.UserProfiles.AsNoTracking().SingleAsync(row => row.UserId == user);
            var days = System.Text.Json.JsonSerializer.Deserialize<string[]>(saved.AvailableWorkoutWeekdaysJson!);
            Assert.Equal(new[] { "Thursday", "Wednesday" }, days!.Order(StringComparer.Ordinal).ToArray());
            Assert.Equal("{}", saved.RequestedActivitySessionsPerWeekJson);
            Assert.Equal("FullGym", saved.EquipmentLevel);
            Assert.Equal(60, System.Text.Json.JsonSerializer
                .Deserialize<Dictionary<string, int>>(saved.ActivitySessionDurationsJson!)!["GeneralStrength"]);
            var scheduledDays = await db.WorkoutDays.AsNoTracking()
                .Where(row => row.WorkoutPlanId == accepted.PlanId && row.WorkoutType != "Rest")
                .Select(row => row.DayOfWeek).Distinct().ToListAsync();
            Assert.Equal((int)v2Session.Weekday, Assert.Single(scheduledDays));
        }
        finally
        {
            await fixture.DropAsync(connection);
        }
    }

    [PostgresFact]
    public async Task SpacedDaysKeepBothSessionsAndDoNotShowFallback()
    {
        Assert.True(fixture.Available);
        var connection = await fixture.CreateCopyAsync("recovery_spacing_ordinary");
        try
        {
            await using var db = Open(connection);
            var (user, priorPlan, today) = await SeedAsync(db, DayOfWeek.Saturday);
            var previewer = new PreviewStrengthPlanV020UseCase(new PostgresStrengthPlanPreviewSourceV020(db));
            var proposal = await new CreateStrengthPlanProposalV020UseCase(previewer,
                new PostgresStrengthPlanProposalStoreV020(db))
                .ExecuteAsync(user, Request(today, DayOfWeek.Saturday), CancellationToken.None);
            Assert.True(proposal.IsPersisted, string.Join(",", proposal.Preview.LimitationCodes));
            Assert.Equal(2, proposal.Preview.Sessions.Count);
            Assert.DoesNotContain(ReducedFrequency, proposal.Preview.AdvisoryCodes);
            Assert.Equal(priorPlan, await ActivePlanAsync(db, user));
        }
        finally
        {
            await fixture.DropAsync(connection);
        }
    }

    [PostgresFact]
    public async Task DurationLimitedCandidateRemainsBlockedWithSpecificReason()
    {
        Assert.True(fixture.Available);
        var connection = await fixture.CreateCopyAsync("recovery_spacing_duration");
        try
        {
            await using var db = Open(connection);
            var (user, priorPlan, today) = await SeedAsync(db, DayOfWeek.Thursday);
            var previewer = new PreviewStrengthPlanV020UseCase(new PostgresStrengthPlanPreviewSourceV020(db));
            // The current V2 engine fits a 45-minute session; 30 minutes is the shortest strength
            // choice and still cannot fit the one-session candidate, so the duration limit stays specific.
            var request = Request(today, DayOfWeek.Thursday, minutes: 30);
            var proposal = await new CreateStrengthPlanProposalV020UseCase(previewer,
                new PostgresStrengthPlanProposalStoreV020(db)).ExecuteAsync(user, request, CancellationToken.None);
            Assert.False(proposal.IsPersisted,
                $"Status={proposal.Preview.Status}; Hard={string.Join(",", proposal.Preview.LimitationCodes)}; "
                + $"Advisory={string.Join(",", proposal.Preview.AdvisoryCodes)}; Sessions={proposal.Preview.Sessions.Count}");
            Assert.Equal("Limited", proposal.Preview.Status);
            Assert.Contains("SingleStrengthSessionCouldNotFitSessionDuration", proposal.Preview.LimitationCodes);
            Assert.DoesNotContain(ReducedFrequency, proposal.Preview.AdvisoryCodes);
            Assert.Equal(priorPlan, await ActivePlanAsync(db, user));
        }
        finally
        {
            await fixture.DropAsync(connection);
        }
    }

    [PostgresFact]
    public async Task StaleRecoveryProposalNeverReplacesCurrentPlan()
    {
        Assert.True(fixture.Available);
        var connection = await fixture.CreateCopyAsync("recovery_spacing_stale");
        try
        {
            await using var db = Open(connection);
            var (user, priorPlan, today) = await SeedAsync(db, DayOfWeek.Thursday);
            var previewer = new PreviewStrengthPlanV020UseCase(new PostgresStrengthPlanPreviewSourceV020(db));
            var proposal = await new CreateStrengthPlanProposalV020UseCase(previewer,
                new PostgresStrengthPlanProposalStoreV020(db))
                .ExecuteAsync(user, Request(today, DayOfWeek.Thursday), CancellationToken.None);
            Assert.True(proposal.IsPersisted);
            await db.UserProfiles.Where(row => row.UserId == user).ExecuteUpdateAsync(setters =>
                setters.SetProperty(row => row.ConcurrencyVersion, row => row.ConcurrencyVersion + 1));
            var lease = Assert.IsType<PlanningLeaseDto>(proposal.Lease);
            var result = await new PostgresAcceptStrengthPlanProposalStoreV020(db).AcceptAsync(user,
                new AcceptStrengthPlanProposalRequestV020(proposal.ProposalId, lease.LeaseId, lease.Fence,
                    proposal.ProposalVersion, ReplacementConfirmed: true, ReducedVolumeAcknowledged: true),
                CancellationToken.None);
            Assert.Equal("Stale", result.Status);
            Assert.Equal(priorPlan, await ActivePlanAsync(db, user));
        }
        finally
        {
            await fixture.DropAsync(connection);
        }
    }

    [PostgresFact]
    public async Task PopulationSafetyBlockNeverBecomesScheduleFallback()
    {
        Assert.True(fixture.Available);
        var connection = await fixture.CreateCopyAsync("recovery_spacing_no_safe");
        try
        {
            await using var db = Open(connection);
            var (user, priorPlan, today) = await SeedAsync(db, DayOfWeek.Thursday, underage: true);
            var source = new PostgresStrengthPlanPreviewSourceV020(db);
            Assert.NotNull(Assert.IsType<StrengthPlanPreviewSourceV020>(
                await source.LoadAsync(user, CancellationToken.None)).PopulationLimitationCode);
            var proposal = await new CreateStrengthPlanProposalV020UseCase(new PreviewStrengthPlanV020UseCase(source),
                new PostgresStrengthPlanProposalStoreV020(db))
                .ExecuteAsync(user, Request(today, DayOfWeek.Thursday), CancellationToken.None);
            Assert.False(proposal.IsPersisted);
            Assert.DoesNotContain(ReducedFrequency, proposal.Preview.AdvisoryCodes);
            Assert.NotEmpty(proposal.Preview.LimitationCodes);
            Assert.Equal(priorPlan, await ActivePlanAsync(db, user));
        }
        finally
        {
            await fixture.DropAsync(connection);
        }
    }

    [PostgresFact]
    public async Task FirstFallbackNeedsExplicitAcknowledgmentAtTheHttpEndpoint()
    {
        Assert.True(fixture.Available);
        var connection = await fixture.CreateCopyAsync("recovery_spacing_first");
        try
        {
            await using var db = Open(connection);
            var (user, _, today) = await SeedAsync(db, DayOfWeek.Thursday, existingPlan: false);
            const string signingKey = "fictional-recovery-spacing-endpoint-hmac-key-only-for-tests";
            const string issuer = "SyntheticRecoveryPlanning";
            const string audience = "SyntheticRecoveryPlanningClient";
            const string proposals = "/api/v1/workouts/plan/strength-proposals";
            var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
            builder.Logging.ClearProviders();
            builder.WebHost.UseTestServer();
            builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:PostgreSql"] = connection,
                ["Authentication:SigningKey"] = signingKey,
                ["Authentication:Issuer"] = issuer,
                ["Authentication:Audience"] = audience
            });
            await using var app = ApiApplication.Build(builder, services =>
            {
                services.AddDataProtection().UseEphemeralDataProtectionProvider();
                services.RemoveAll<IAccountAuthenticationUseCase>();
                services.AddSingleton<IAccountAuthenticationUseCase>(new SyntheticAuthentication());
            });
            await app.StartAsync();
            using var http = app.GetTestClient();
            var token = new JwtSecurityTokenHandler().CreateEncodedJwt(new SecurityTokenDescriptor
            {
                Subject = new ClaimsIdentity([
                    new Claim("sub", user.ToString("D")),
                    new Claim("jti", Guid.NewGuid().ToString("D")),
                    new Claim("sid", Guid.NewGuid().ToString("D"))]),
                Issuer = issuer,
                Audience = audience,
                Expires = DateTime.UtcNow.AddMinutes(5),
                SigningCredentials = new SigningCredentials(
                    new SymmetricSecurityKey(Encoding.UTF8.GetBytes(signingKey)), SecurityAlgorithms.HmacSha256)
            });
            http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

            using var proposed = await http.PostAsJsonAsync(proposals, Request(today, DayOfWeek.Thursday));
            proposed.EnsureSuccessStatusCode();
            var created = Assert.IsType<StrengthPlanProposalCreatedV020>(
                await proposed.Content.ReadFromJsonAsync<StrengthPlanProposalCreatedV020>());
            Assert.True(created.IsPersisted, string.Join(",", created.Preview.LimitationCodes));
            Assert.False(created.ReplacesExistingPlan);
            Assert.Contains(ReducedFrequency, created.Preview.AdvisoryCodes);
            Assert.False(await db.WorkoutPlans.AsNoTracking().AnyAsync(row => row.UserId == user));

            var lease = Assert.IsType<PlanningLeaseDto>(created.Lease);
            var acceptance = new AcceptStrengthPlanProposalRequestV020(created.ProposalId,
                lease.LeaseId, lease.Fence, created.ProposalVersion);
            var acceptRoute = $"{proposals}/{created.ProposalId:D}/accept";
            using var missing = await http.PostAsJsonAsync(acceptRoute, acceptance);
            Assert.Equal(HttpStatusCode.Conflict, missing.StatusCode);
            Assert.Equal("ReducedVolumeAcknowledgmentRequired",
                (await missing.Content.ReadFromJsonAsync<AcceptStrengthPlanProposalResultV020>())?.LimitationCode);
            Assert.False(await db.WorkoutPlans.AsNoTracking().AnyAsync(row => row.UserId == user));

            using var applied = await http.PostAsJsonAsync(acceptRoute,
                acceptance with { ReducedVolumeAcknowledged = true });
            Assert.Equal(HttpStatusCode.OK, applied.StatusCode);
            var response = Assert.IsType<AcceptStrengthPlanProposalResultV020>(
                await applied.Content.ReadFromJsonAsync<AcceptStrengthPlanProposalResultV020>());
            Assert.Equal("Accepted", response.Status);
            Assert.Equal(response.PlanId, await ActivePlanAsync(db, user));

            var scheduled = Assert.Single(created.Preview.MixedActivitySchedule!.Sessions);
            var occurrences = await db.WorkoutDays
                .Where(row => row.UserId == user && row.WorkoutPlanId == response.PlanId &&
                              row.ActivityTypeId == GeneralStrength)
                .OrderBy(row => row.Date).ToArrayAsync();
            Assert.True(occurrences.Length > 1);
            var day = occurrences[^1];
            Assert.NotNull(day.Date);
            Assert.Equal(scheduled.DurationMinutes, day.PlannedMainDurationMinutes);
            var route = $"/api/v1/dashboard/overview?date={day.Date:yyyy-MM-dd}&timeZoneId=UTC";
            var dashboard = await http.GetFromJsonAsync<DashboardOverviewResponse>(route);
            Assert.NotNull(dashboard);
            Assert.Equal(nameof(WorkoutType.Strength), dashboard.WorkoutActivityTag);
            Assert.Equal($"{scheduled.DurationMinutes:0} min", dashboard.WorkoutDurationText);

            // Earlier weeks remain eligible on their own dates, not on this same weekday.
            Assert.Equal(PostgresWorkoutPlanAndSessionStore.ToStableWorkoutIntId(day.Id), dashboard.WorkoutDayId);
            day.PlannedMainDurationMinutes = 28.30m;
            await db.SaveChangesAsync();
            var shorter = await http.GetFromJsonAsync<DashboardOverviewResponse>(route);
            Assert.NotNull(shorter);
            Assert.Equal(PostgresWorkoutPlanAndSessionStore.ToStableWorkoutIntId(day.Id), shorter.WorkoutDayId);
            Assert.Equal("28 min", shorter.WorkoutDurationText);
        }
        finally
        {
            await fixture.DropAsync(connection);
        }
    }

    private sealed class SyntheticAuthentication : IAccountAuthenticationUseCase
    {
        public Task<bool> IsAccessTokenRevokedAsync(string tokenId, string sessionId, CancellationToken cancellationToken) =>
            Task.FromResult(false);
        public Task<(string ChallengeId, string Nonce)> CreateAppleNonceAsync(CancellationToken cancellationToken) =>
            throw new NotSupportedException();
        public Task<SessionOperationResult> LoginWithPasswordAsync(PasswordLoginRequest request, string? trustedSourceAddress,
            CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<SessionOperationResult> LoginWithAppleAsync(AppleLoginRequest request, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
        public Task<SessionOperationResult> RefreshAsync(RefreshSessionRequest request, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
        public Task<bool> RevokeAsync(RevokeSessionRequest request, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    private static PostgresDbContext Open(string connection) =>
        new(new DbContextOptionsBuilder<PostgresDbContext>().UseNpgsql(connection).Options);

    private static Task<Guid> ActivePlanAsync(PostgresDbContext db, Guid user) => db.WorkoutPlans.AsNoTracking()
        .Where(row => row.UserId == user && row.IsActive).Select(row => row.Id).SingleAsync();

    private static StrengthPlanPreviewRequestV020 Request(DateOnly date, DayOfWeek secondDay, int minutes = 60) =>
        new(WorkoutActivityDto.GeneralStrength, date, null, WarmupMinutes: 5, CooldownMinutes: 5)
        {
            DraftPreferences = new WorkoutPreferencesDto(
                [GeneralStrength], [(int)DayOfWeek.Wednesday, (int)secondDay],
                new Dictionary<int, int> { [GeneralStrength] = minutes }, "FullGym")
        };

    private static async Task<(Guid User, Guid PriorPlan, DateOnly Today)> SeedAsync(PostgresDbContext db,
        DayOfWeek secondDay, bool underage = false, bool existingPlan = true)
    {
        var user = Guid.NewGuid();
        var plan = Guid.NewGuid();
        var now = DateTime.UtcNow;
        await SyntheticTenantSession.SetAsync(db, user);
        db.Users.Add(new UserRecord
        {
            Id = user, Email = $"recovery-{user:N}@example.invalid",
            Username = $"rcv_{user.ToString("N")[..10]}",
            CredentialType = "Password", PasswordHash = "synthetic-hash", CreatedAt = now,
            UpdatedAt = now, IsOnboardingComplete = true
        });
        db.UserProfiles.Add(new UserProfileRecord
        {
            Id = Guid.NewGuid(), UserId = user, Name = "Synthetic schedule",
            DateOfBirth = underage ? DateOnly.FromDateTime(now).AddYears(-15) : new DateOnly(1996, 5, 1),
            Height = 170m, Weight = 64m,
            Goal = "MaintainHealth", WeightGoalPace = "Maintain", TrainingExperienceLevel = "Beginner",
            WorkoutDaysPerWeek = 2, CycleLength = 28, EquipmentLevel = "FullGym",
            PreferredWorkoutActivityTypes = nameof(WorkoutActivityType.GeneralStrength),
            AvailableWorkoutWeekdaysJson = $"[\"Wednesday\",\"{secondDay}\"]",
            ActivitySessionDurationsJson = "{\"GeneralStrength\":60}", UpdatedAt = now
        });
        if (existingPlan)
            db.WorkoutPlans.Add(new WorkoutPlanRecord
            {
                Id = plan, UserId = user, Name = "Synthetic prior plan", IsActive = true,
                CyclePhaseTarget = "Follicular", CreatedAt = now
            });
        await db.SaveChangesAsync();
        var progress = await new PostgresWorkoutProgressStore(db).AcceptForegroundTimeZoneAsync(user,
            new WorkoutForegroundTimeZoneRequest("UTC", 0, true), CancellationToken.None);
        Assert.Equal("Ready", progress.Status);
        await new PostgresStrengthPlanProposalStoreV020(db).SaveAnswersAsync(user,
            new SaveActivityAnswersRequest(0, [], null), CancellationToken.None);
        return (user, plan, DateOnly.FromDateTime(now));
    }
}
