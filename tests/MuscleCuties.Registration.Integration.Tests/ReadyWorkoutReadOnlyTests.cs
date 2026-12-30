using System.Data.Common;
using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.Tokens;
using MuscleCuties.Server;
using MuscleCuties.UseCases.Features.Workout.Planning.Contracts;
using MuscleCuties.UseCases.Features.Workout.Planning;
using Xunit;
using Xunit.Abstractions;
using Microsoft.AspNetCore.DataProtection;
using MuscleCuties.Core.Domain.Workout.Planning;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using MuscleCuties.Infrastructure.PostgreSql.Models.App;
using MuscleCuties.Infrastructure.PostgreSql.Persistence;
using MuscleCuties.Infrastructure.PostgreSql.Profile.ServerProfile;

namespace MuscleCuties.Registration.Integration.Tests;

public sealed class ReadyWorkoutReadOnlyTests(ITestOutputHelper output)
{
    private const string Key = "synthetic-local-ready-preview-signing-key-not-for-production";
    private const string Route = "/api/v1/workouts/ready-preview";
    internal static AuthenticationHeaderValue Bearer(Guid owner, Guid session)
    {
        var jwt = new JwtSecurityToken("fictional-ready", "fictional-app", [new Claim("sub",owner.ToString()),
            new Claim("sid",session.ToString()),new Claim("jti", Guid.NewGuid().ToString())],
            expires: DateTime.UtcNow.AddMinutes(5), signingCredentials: new SigningCredentials(
                new SymmetricSecurityKey(Encoding.UTF8.GetBytes(Key)), SecurityAlgorithms.HmacSha256));
        return new("Bearer", new JwtSecurityTokenHandler().WriteToken(jwt));
    }
    internal static WebApplicationBuilder Builder(string connection)
    {
        var b = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
        b.Logging.ClearProviders();
        b.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:PostgreSql"] = connection,
            ["Authentication:SigningKey"] = Key,
            ["Authentication:Issuer"] = "fictional-ready",
            ["Authentication:Audience"] = "fictional-app"
        });
        return b;
    }
    internal sealed class MondayClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 1, 5, 12, 0, 0, TimeSpan.Zero);
    }

    // Observe the migration-owned catalog lock, acquired once by each real planning snapshot.
    // The authentication queries do not take this lock. Never record SQL parameters or payloads.
    private sealed class SnapshotCounter : DbCommandInterceptor
    {
        private int count;
        public int Count => Volatile.Read(ref count);
        public override ValueTask<int> NonQueryExecutedAsync(DbCommand command, CommandExecutedEventData eventData,
            int result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText == "SELECT app.lock_workout_planning_catalog()") Interlocked.Increment(ref count);
            return ValueTask.FromResult(result);
        }
    }

    // Loopback Kestrel, the real JWT/session check and the actual registered planning source.
    [PostgresFact]
    public async Task AuthenticatedPreviewsPreserveBothAccountsIncludingPlansRevisionsAndAnswers()
    {
        var cs = TestPostgresConnection.Require("mc_test_");
        var dbOptions = new DbContextOptionsBuilder<PostgresDbContext>().UseNpgsql(cs).Options;
        await using var db = new PostgresDbContext(dbOptions);
        var a = Guid.NewGuid(); var b = Guid.NewGuid();
        var clock = new MondayClock();
        var day = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        var snapshots = new SnapshotCounter();
        var template = StrengthTemplateCatalog.Templates.Single(t => t.TemplateId == "MC-FB-2D-A");
        var proofMarker = "test-fixture-" + Guid.NewGuid().ToString("N");
        // Seed on the write connection. Force every application transaction (also the real auth
        // lookup) read-only; an accidental insert/update cannot pass by merely restoring state.
        var readOnly = new Npgsql.NpgsqlConnectionStringBuilder(cs) { Options = "-c default_transaction_read_only=on" }.ConnectionString;
        var builder = Builder(readOnly); builder.WebHost.UseUrls("http://127.0.0.1:0");
        await using var app = ApiApplication.Build(builder, services =>
        {
            services.AddDataProtection().UseEphemeralDataProtectionProvider();
            services.AddSingleton<TimeProvider>(clock);
            services.ConfigureDbContext<PostgresDbContext>(options => options.AddInterceptors(snapshots), ServiceLifetime.Singleton);
        });
        try
        {
            var sa = await Seed(db, a, day, true); var sb = await Seed(db, b, day, false);
            await app.StartAsync();
            using var http = new HttpClient { BaseAddress = new Uri(Assert.Single(app.Urls)) };
            Assert.Equal(HttpStatusCode.Unauthorized, (await http.PostAsJsonAsync(Route, new { })).StatusCode);
            Assert.Equal(0, snapshots.Count);
            var beforeA = await State(db, a); var beforeB = await State(db, b);
            async Task<ReadyWorkoutPreview> Preview(Guid owner, Guid sid, object request, HttpStatusCode status = HttpStatusCode.OK, string? capability = null)
            {
                http.DefaultRequestHeaders.Authorization = Bearer(owner, sid);
                using var message = new HttpRequestMessage(HttpMethod.Post, Route) { Content = JsonContent.Create(request) };
                if (capability is not null) message.Headers.Add("X-Ready-Timed", capability);
                using var res = await http.SendAsync(message); Assert.Equal(status, res.StatusCode);
                Assert.Equal(capability == "1", res.Headers.TryGetValues("X-Ready-Timed", out var echo));
                if (echo is not null) Assert.Equal("1", Assert.Single(echo));
                var body = await res.Content.ReadFromJsonAsync<JsonElement>();
                if (capability != "1")
                    Assert.All(body.GetProperty("sessions").EnumerateArray(), item => Assert.False(item.TryGetProperty("timedActivity", out _)));
                return body.Deserialize<ReadyWorkoutPreview>(JsonSerializerOptions.Web)!;
            }
            // The caller cannot select a different owner or assert health evidence.
            var unsupported = await Preview(b, sb, new { userId = a, reviewed = true, birthDate = "1990-01-01", clearance = true });
            Assert.Equal("UnknownSafety", unsupported.Outcome); Assert.Equal("ReviewSafety", unsupported.NextAction);
            Assert.Empty(unsupported.Sessions);
            var empty = await Preview(a, sa, new { activityIds = Array.Empty<int>() });
            Assert.Equal("NoFit", empty.Outcome); Assert.Contains("ActivitiesEmpty", empty.Reasons);
            var blocked = await Preview(a, sa, new { activityIds = new[] { 7 } });
            Assert.Contains("ActivitiesDisallowed", blocked.Reasons); Assert.Empty(blocked.Sessions);
            var none = await Preview(a, sa, new { weekdays = Array.Empty<int>() });
            Assert.Contains("NoAvailableDates", none.Reasons);
            var zero = await Preview(a, sa, new { maximumMinutes = 0 });
            Assert.Contains("ZeroTime", zero.Reasons);
            var mixed = await Preview(a, sa, new { activityIds = new[] { 8, 999 } }, HttpStatusCode.BadRequest);
            Assert.Equal("ReviewInvalidData", mixed.NextAction); Assert.Empty(mixed.Sessions);
            var stockWalking = await Preview(a, sa, new { activityIds = new[] { 9 }, weekdays = new[] { 1 },
                maximumMinutes = 30 }, capability: "1");
            Assert.Equal("StartSession", stockWalking.NextAction);
            Assert.Equal(new ReadyTimedActivity(9, 300, 1200, 300), Assert.Single(stockWalking.Sessions).TimedActivity);
            // Current stock seed ships no signed floors. The plan is still offered at the planner's own volume,
            // with no floor claim; no signed value is read, invented or enabled here.
            var reviewRows = await db.Database.SqlQuery<int>($"SELECT count(*)::integer AS \"Value\" FROM catalog.workout_template_volume_floors").SingleAsync();
            if (reviewRows == 0)
            {
                var noFloor = await Preview(a, sa, new { });
                Assert.NotEqual("NoFit", noFloor.Outcome); Assert.DoesNotContain("TemplateVolumeFloorReviewMissing", noFloor.Reasons);
                Assert.NotEmpty(noFloor.Sessions);
            }
            var slotJson = JsonSerializer.Serialize(template.Slots.ToDictionary(slot => slot.SlotId, _ => 0));
            var digest = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(slotJson))).ToLowerInvariant();
            // Isolated test-only programming evidence; never installed by seed or production startup.
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO catalog.workout_template_volume_floors
                    (template_id, template_version, minimum_working_sets, minimum_exercises, slot_floors,
                     reviewer,evidence_reference,evidence_sha256,reviewed_on)
                VALUES ({template.TemplateId},{template.Version},12,6,{slotJson}::jsonb,
                    {proofMarker},'fictional integration fixture',{digest},{day})
                ON CONFLICT DO NOTHING
                """);
            // Keep the stock movement identities and costs intact; only this disposable
            // programming-floor row is fictional. Six movements require a longer strength session.
            async Task<ReadyWorkoutPreview> Timed(int[] ids, int minutes, string? capability, HttpStatusCode status = HttpStatusCode.OK)
            {
                int count = snapshots.Count;
                var result = await Preview(a, sa, new { userId = b, localDate = day, weekdays = new[] { 1 },
                    activityIds = ids, maximumMinutes = minutes }, status, capability);
                Assert.Equal(count + 1, snapshots.Count);
                return result;
            }
            await AssertTimedBoundaries(day, Timed, output);
            Assert.Equal(beforeA, await State(db, a)); Assert.Equal(beforeB, await State(db, b));
            Assert.Equal(1, await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE catalog.workout_template_volume_floors SET minimum_exercises=1, minimum_working_sets=2
                WHERE template_id={template.TemplateId} AND reviewer={proofMarker}
                """));
            var rest = await Preview(a, sa, new
            {
                userId = b,
                localDate = day.AddDays(1),
                weekdays = new[] { (int)day.AddDays(1).DayOfWeek, (int)day.AddDays(2).DayOfWeek }
            });
            Assert.True(rest.NextAction == "ViewNextDate", string.Join(",", rest.Reasons));
            Assert.Equal(day.AddDays(2), rest.NextPermittedDate); Assert.NotEmpty(Assert.Single(rest.Sessions).Movements);
            var undated = await Preview(a, sa, new { });
            Assert.Equal("ViewSequence", undated.NextAction); Assert.Null(Assert.Single(undated.Sessions).LocalDate);
            var survivor = Assert.Single(undated.Sessions).Movements.First().ExerciseId;
            var others = await db.WorkoutExerciseDefinitions.AsNoTracking().Where(x => x.Id != survivor).Select(x => x.Id).ToArrayAsync();
            var dated = await Preview(a, sa, new { weekdays = new[] { (int)day.DayOfWeek }, excludedExerciseIds = others });
            Assert.Equal("StartSession", dated.NextAction); var onlySession = Assert.Single(dated.Sessions);
            Assert.Equal(day, onlySession.LocalDate); var onlyMovement = Assert.Single(onlySession.Movements);
            Assert.Equal(survivor, onlyMovement.ExerciseId); Assert.Contains(onlyMovement.Sets, s => s.Kind == "Working");
            var repeat = await Preview(a, sa, new { });
            Assert.Equal(JsonSerializer.Serialize(undated), JsonSerializer.Serialize(repeat));
            // Pain in a check-in names no area: neither the review date it leaves nor the pain itself withholds today.
            await SyntheticTenantSession.SetAsync(db, a);
            var state = db.WorkoutAccountPlanningStates.Where(x => x.UserId == a);
            await state.ExecuteUpdateAsync(s => s.SetProperty(x => x.CycleReadinessPainReviewDate, day));
            var held = await Preview(a, sa, new { weekdays = new[] { (int)day.DayOfWeek } });
            Assert.Equal("StartSession", held.NextAction); Assert.NotEmpty(Assert.Single(held.Sessions).Movements);
            var walk = await Timed([9], 30, "1");
            Assert.NotEqual("SafetyHold", walk.NextAction); Assert.NotEmpty(walk.Sessions);
            await state.ExecuteUpdateAsync(s => s.SetProperty(x => x.CycleReadinessPainReviewDate, day.AddDays(-1)));
            Assert.Equal("StartSession", (await Preview(a,sa,new { weekdays = new[] { (int)day.DayOfWeek }})).NextAction);
            await state.ExecuteUpdateAsync(s => s.SetProperty(x => x.CycleReadinessPainReviewDate, (DateOnly?)null));
            var todayPain = new DailyReadinessLogRecord { Id = Guid.NewGuid(), UserId = a, Date = day,
                Pain = 4, PlanningRevision = 1, PlanningTimeZoneId = "UTC", PlanningRecordedAtUtc = clock.GetUtcNow().UtcDateTime,
                CreatedAt = clock.GetUtcNow().UtcDateTime };
            db.DailyReadinessLogs.Add(todayPain);
            await db.SaveChangesAsync();
            var newPain = await Preview(a, sa, new { weekdays = new[] { (int)day.DayOfWeek } });
            Assert.Equal("StartSession", newPain.NextAction);
            Assert.Equal(JsonSerializer.Serialize(held.Sessions), JsonSerializer.Serialize(newPain.Sessions));
            await db.DailyReadinessLogs.Where(x => x.Id == todayPain.Id).ExecuteDeleteAsync();
            // Legacy route remains registered; client has not created or accepted any proposal.
            using var legacy = await http.GetAsync("/api/v1/workouts/plan/lease/active");
            Assert.Equal(HttpStatusCode.OK, legacy.StatusCode);
            Assert.True(beforeA == await State(db, a)); Assert.True(beforeB == await State(db, b));
        }
        finally
        {
            await app.StopAsync();
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM catalog.workout_template_volume_floors WHERE template_id={template.TemplateId} AND reviewer={proofMarker}");
            foreach (var id in new[] { a, b })
            {
                await SyntheticTenantSession.SetAsync(db, id);
                await db.WorkoutPlanRevisionsV02.Where(r => r.UserId == id).ExecuteDeleteAsync();
                await db.WorkoutPlanProposalsV02.Where(r => r.UserId == id).ExecuteDeleteAsync();
                await db.Users.Where(r => r.Id == id).ExecuteDeleteAsync();
            }
        }
    }

    private delegate Task<ReadyWorkoutPreview> SendTimed(int[] activities, int minutes, string? capability,
        HttpStatusCode status = HttpStatusCode.OK);

    private static async Task AssertTimedBoundaries(DateOnly day, SendTimed send, ITestOutputHelper output)
    {
        var walking = await send([9], 30, "1");
        Assert.Equal("StartSession", walking.NextAction);
        var session = Assert.Single(walking.Sessions);
        Assert.Equal(day, session.LocalDate); Assert.Equal(30m, session.EstimatedMinutes);
        Assert.Equal((0m, 0m, 0m), (session.PreparationSeconds, session.CooldownSeconds, session.FinisherSeconds));
        Assert.Empty(session.Movements);
        Assert.Equal(new ReadyTimedActivity(9, 300, 1200, 300), session.TimedActivity);
        Assert.Equal(JsonSerializer.Serialize(walking), JsonSerializer.Serialize(await send([9], 30, "1")));
        var strengthPreview = await send([8], 60, null);
        Assert.True(strengthPreview.NextAction == "StartSession", string.Join(",", strengthPreview.Reasons));
        var strength = Assert.Single(strengthPreview.Sessions);
        Assert.Equal(6, strength.Movements.Count); Assert.Null(strength.TimedActivity);
        Assert.Equal((300m, 0m, 0m), (strength.PreparationSeconds, strength.CooldownSeconds, strength.FinisherSeconds));
        var movementSeconds = strength.Movements.Sum(move => move.SetupMinutes * 60m + move.Sets.Sum(set =>
            (decimal)(set.WorkSeconds ?? set.RepsMax!.Value * move.SecondsPerRep!.Value * move.Sides) + set.RestSeconds));
        // Skill rule: a beginner compound warm-up set takes 75 s (60 s + 15 s), four such sets here.
        Assert.Equal(4, strength.Movements.SelectMany(move => move.Sets).Count(set => set is { Kind: "WarmUp", WorkSeconds: 75 }));
        Assert.Equal(1684m, movementSeconds);
        // Shared timing rule: each movement also costs a 30 s transition, then 5% uncertainty on the whole movement.
        Assert.Equal(37.62m, decimal.Round((300m + (movementSeconds + 6 * 30m) * 1.05m) / 60m, 6));
        Assert.Equal(37.62m, decimal.Round(strength.EstimatedMinutes, 6));
        output.WriteLine($"Synthetic floor strength: {strength.EstimatedMinutes} min; movement seconds {movementSeconds}; ids {string.Join(",", strength.Movements.Select(m => m.ExerciseId))}");
        Assert.InRange(strength.EstimatedMinutes, session.EstimatedMinutes + 0.01m, 60m);
        Assert.Equal(JsonSerializer.Serialize(session),
            JsonSerializer.Serialize(Assert.Single((await send([8, 9], 60, "1")).Sessions)));
        foreach (var capability in new string?[] { null, "2", "1" })
        {
            var shortPreview = await send([9], 29, capability);
            Assert.Equal(("NoFit", "ViewConstraints"), (shortPreview.Outcome, shortPreview.NextAction));
            Assert.Empty(shortPreview.Sessions);
            if (capability == "1") continue;
            var incompatible = await send([9], 30, capability, HttpStatusCode.NotAcceptable);
            Assert.Equal(("TimedRepresentationRequired", "UseSupportedClient"), (incompatible.Outcome, incompatible.NextAction));
            Assert.Empty(incompatible.Sessions);
            var timedOnlyMixed = await send([8, 9], 30, capability, HttpStatusCode.NotAcceptable);
            Assert.Equal("UseSupportedClient", timedOnlyMixed.NextAction); Assert.Empty(timedOnlyMixed.Sessions);
            var mixedPreview = await send([8, 9], 60, capability);
            Assert.Equal("StartSession", mixedPreview.NextAction);
            Assert.Equal(JsonSerializer.Serialize(strength), JsonSerializer.Serialize(Assert.Single(mixedPreview.Sessions)));
        }
    }

    private sealed class TransactionSource(PostgresDbContext db, TimeProvider? clock = null) : IStrengthPlanPreviewSourceV020
    {
        public Task<StrengthPlanPreviewSourceV020?> LoadAsync(Guid owner, CancellationToken ct) =>
            new MuscleCuties.Infrastructure.PostgreSql.Workout.Planning.PostgresStrengthPlanPreviewSourceV020(db, clock)
                .LoadInCurrentTransactionAsync(owner, ct);
        public Task<StrengthPlanPreviewSourceV020?> LoadReadyAsync(Guid owner, CancellationToken ct) =>
            new MuscleCuties.Infrastructure.PostgreSql.Workout.Planning.PostgresStrengthPlanPreviewSourceV020(db, clock)
                .LoadInCurrentTransactionAsync(owner, ct, readyPreview:true);
    }

    [PostgresFact]
    public async Task SnapshotGroupsActiveOccurrencesByLocalDateExcludingRestRemovedAndOtherOwner()
    {
        var options = new DbContextOptionsBuilder<PostgresDbContext>().UseNpgsql(TestPostgresConnection.Require("mc_test_")).Options;
        await using var db = new PostgresDbContext(options);
        var owner = Guid.NewGuid(); var other = Guid.NewGuid();
        var clock = new MondayClock();
        var day = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        var active = Guid.NewGuid(); var walking = Guid.NewGuid(); var removed = Guid.NewGuid(); var otherDay = Guid.NewGuid();
        await Seed(db, owner, day, true);
        await SyntheticTenantSession.SetAsync(db, other);
        db.Users.Add(new UserRecord { Id = other, Email = $"snapshot-other-{other:N}@example.invalid",
            CredentialType = "Password", PasswordHash = "synthetic", CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow });
        await db.SaveChangesAsync();
        try
        {
            await using var transaction = await db.Database.BeginTransactionAsync();
            await SyntheticTenantSession.SetAsync(db, owner);
            var plan = await db.WorkoutPlans.AsNoTracking().Where(row => row.UserId == owner && row.IsActive)
                .Select(row => row.Id).SingleAsync();
            db.WorkoutDays.AddRange(
                new WorkoutDayRecord { Id = active, UserId = owner, WorkoutPlanId = plan,
                    DayOfWeek = (int)day.DayOfWeek, WorkoutType = "Strength", Name = "Accepted strength",
                    Date = day, DayOrder = 0, ActivityTypeId = 8 },
                new WorkoutDayRecord { Id = walking, UserId = owner, WorkoutPlanId = plan,
                    DayOfWeek = (int)day.DayOfWeek, WorkoutType = "Cardio", Name = "Accepted walking",
                    Date = day, DayOrder = 1, ActivityTypeId = 9 },
                new WorkoutDayRecord { Id = removed, UserId = owner, WorkoutPlanId = plan,
                    DayOfWeek = (int)day.AddDays(-1).DayOfWeek, WorkoutType = "Strength", Name = "Removed strength",
                    Date = day.AddDays(-1), IsRemovedByReadiness = true, ActivityTypeId = 8 });
            await db.SaveChangesAsync();
            await SyntheticTenantSession.SetAsync(db, other);
            var otherPlan = Guid.NewGuid();
            db.WorkoutPlans.Add(new WorkoutPlanRecord { Id = otherPlan, UserId = other, Name = "Other plan",
                IsActive = true, CreatedAt = DateTime.UtcNow });
            db.WorkoutDays.Add(new WorkoutDayRecord { Id = otherDay, UserId = other, WorkoutPlanId = otherPlan,
                DayOfWeek = (int)day.DayOfWeek, WorkoutType = "Strength", Name = "Other strength",
                Date = day, ActivityTypeId = 8 });
            await db.SaveChangesAsync();
            await SyntheticTenantSession.SetAsync(db, owner);
            var source = await new TransactionSource(db, clock).LoadReadyAsync(owner, default);
            Assert.NotNull(source);
            Assert.Equal(day, source.CurrentAccountLocalDate);
            Assert.True(source.AcceptedOccurrencesByDate.TryGetValue(day, out var sameDay));
            Assert.Equal(new[] { active, walking }.OrderBy(id => id), sameDay!.Select(item => item.Id).OrderBy(id => id));
            Assert.Equal("Strength", sameDay!.Single(item => item.Id == active).WorkoutType);
            Assert.Equal(9, sameDay!.Single(item => item.Id == walking).ActivityTypeId);
            Assert.False(source.AcceptedOccurrencesByDate.ContainsKey(day.AddDays(-1)));
            Assert.DoesNotContain(source.AcceptedOccurrencesByDate.Values.SelectMany(items => items),
                item => item.Id == otherDay);
            Assert.Contains(day.AddDays(1), source.ReadyRestDates);
            await transaction.RollbackAsync();
        }
        finally
        {
            await SyntheticTenantSession.SetAsync(db, owner);
            await db.WorkoutPlanRevisionsV02.Where(row => row.UserId == owner).ExecuteDeleteAsync();
            await db.WorkoutPlanProposalsV02.Where(row => row.UserId == owner).ExecuteDeleteAsync();
            await db.Users.Where(row => row.Id == owner || row.Id == other).ExecuteDeleteAsync();
        }
    }

    [PostgresFact]
    public async Task MismatchedSlotMemberDoesNotEraseAnIndependentlyMatchedSibling()
    {
        var options = new DbContextOptionsBuilder<PostgresDbContext>().UseNpgsql(TestPostgresConnection.Require("mc_test_")).Options;
        await using var db = new PostgresDbContext(options);
        var day = DateOnly.FromDateTime(DateTime.UtcNow); var owner = Guid.NewGuid();
        await Seed(db, owner, day, true);
        try
        {
            await using var transaction = await db.Database.BeginTransactionAsync();
            var template = StrengthTemplateCatalog.ForSchedule(2).First();
            var slots = JsonSerializer.Serialize(template.Slots.ToDictionary(s=>s.SlotId,s=>s.SlotId=="knee-dominant" ? 2 : 0));
            var digest = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(slots))).ToLowerInvariant();
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO catalog.workout_template_volume_floors
                    (template_id,template_version,minimum_working_sets,minimum_exercises,slot_floors,reviewer,evidence_reference,evidence_sha256,reviewed_on)
                VALUES ({template.TemplateId},{template.Version},2,1,{slots}::jsonb,'fixture','fictional-slot-intersection',{digest},{day})
                """);
            var keeper = await db.WorkoutExerciseDefinitions.Where(x=>x.SourceExerciseId==124).Select(x=>x.Id).SingleAsync();
            var exclude = (await db.WorkoutExerciseDefinitions.Where(x=>x.Id!=keeper).Select(x=>x.Id).ToListAsync()).ToHashSet();
            var source = new TransactionSource(db);
            var preview = new PreviewReadyWorkoutUseCase(source);
            var request = new ReadyWorkoutRequest(Weekdays:[day.DayOfWeek], ExcludedExerciseIds:exclude);
            async Task AssertKeeper()
            {
                var result = await preview.ExecuteAsync(owner,request,default);
                Assert.True(result.NextAction == "StartSession", string.Join(",",result.Reasons));
                Assert.Equal(keeper,Assert.Single(Assert.Single(result.Sessions).Movements).ExerciseId);
            }
            await AssertKeeper(); // Positive control on the original fixture.
            Assert.Equal(1,await db.WorkoutExerciseDefinitions.Where(x=>x.SourceExerciseId==121)
                .ExecuteUpdateAsync(s=>s.SetProperty(x=>x.Name,"mismatched fictional identity")));
            Assert.False((await source.LoadAsync(owner,default))!.ReviewedAllowedExerciseIdsByTemplateSlot
                .ContainsKey(template.TemplateId+"|knee-dominant")); // Legacy all-or-nothing map is unchanged.
            await AssertKeeper();
            // The temporary catalog mismatch and fixture floor roll back on disposal.
        }
        finally
        {
            await SyntheticTenantSession.SetAsync(db, owner);
            await db.WorkoutPlanRevisionsV02.Where(r => r.UserId == owner).ExecuteDeleteAsync();
            await db.WorkoutPlanProposalsV02.Where(r => r.UserId == owner).ExecuteDeleteAsync();
            await db.Users.Where(r => r.Id == owner).ExecuteDeleteAsync();
        }
    }

    [PostgresFact]
    public async Task OnlyPositivePrimaryContributionCanJustifyTheSecondWeeklySession()
    {
        var options = new DbContextOptionsBuilder<PostgresDbContext>().UseNpgsql(TestPostgresConnection.Require("mc_test_")).Options;
        await using var db = new PostgresDbContext(options);
        await using var transaction = await db.Database.BeginTransactionAsync();
        var day = DateOnly.FromDateTime(DateTime.UtcNow);
        var owner = Guid.NewGuid();
        await SyntheticTenantSession.SetAsync(db,owner);
        db.Users.Add(new UserRecord { Id=owner, Email=$"fixture-{owner:N}@example.invalid",
            CredentialType="Password", PasswordHash="synthetic", CreatedAt=DateTime.UtcNow, UpdatedAt=DateTime.UtcNow });
        var profile = DefaultUserProfileFactory.CreateInitial(owner,null,DateTime.UtcNow);
        profile.DateOfBirth = new(1990,1,1);
        profile.EquipmentLevel = "FullGym";
        db.UserProfiles.Add(profile);
        db.WorkoutAccountPlanningStates.Add(new WorkoutAccountPlanningStateRecord {
            Id=Guid.NewGuid(), UserId=owner, TimeZoneId="UTC", TimeZoneVersion=1 });
        await db.SaveChangesAsync();
        string[] required = ["knee-dominant","hip-dominant","upper-push","upper-pull"];
        foreach (var t in StrengthTemplateCatalog.ForSchedule(2))
        {
            var slots = JsonSerializer.Serialize(t.Slots.ToDictionary(s=>s.SlotId,s=>required.Contains(s.SlotId) ? 2 : 0));
            var digest = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(slots))).ToLowerInvariant();
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO catalog.workout_template_volume_floors
                    (template_id,template_version,minimum_working_sets,minimum_exercises,slot_floors,reviewer,evidence_reference,evidence_sha256,reviewed_on)
                VALUES ({t.TemplateId},{t.Version},8,4,{slots}::jsonb,'fixture','fictional-weekly-attribution',{digest},{day})
                """);
        }
        // Real reviewed definitions; only the test transaction's floor and muscle fractions are fictional.
        int[] engineIds = [129,108,155,142,143,144];
        var ids = await db.WorkoutExerciseDefinitions.Where(x=>x.SourceExerciseId.HasValue && engineIds.Contains(x.SourceExerciseId.Value))
            .ToDictionaryAsync(x=>x.SourceExerciseId!.Value,x=>x.Id);
        var allowed = ids.Values.ToArray();
        var excluded = (await db.WorkoutExerciseDefinitions.Where(x=>!allowed.Contains(x.Id)).Select(x=>x.Id).ToArrayAsync()).ToHashSet();
        var groups = await db.WorkoutMuscleGroups.OrderBy(x=>x.Id).Take(2).ToArrayAsync();
        await db.ExerciseMuscleContributions.Where(x=>allowed.Contains(x.ExerciseId)).ExecuteDeleteAsync();
        foreach (var id in engineIds.Where(id=>id!=142))
            db.ExerciseMuscleContributions.Add(new() { SeedCode=$"fixture-{Guid.NewGuid():N}", ExerciseId=ids[id],
                MuscleGroupId=groups[id is 143 or 144 ? 1 : 0].Id, Fraction=id==143 ? 0 : 1 });
        await db.SaveChangesAsync();
        var source = new TransactionSource(db);
        var useCase = new PreviewReadyWorkoutUseCase(source);
        async Task Check(int count, params int[] omit)
        {
            var request = new ReadyWorkoutRequest(MaximumMinutes:90,ExcludedExerciseIds:excluded.Union(omit.Select(id=>ids[id])).ToHashSet());
            var reply = await useCase.ExecuteAsync(owner,request,default);
            Assert.True(reply.Sessions.Count==count,$"Expected {count} sessions, got {reply.Sessions.Count}: {string.Join(",",reply.Reasons)}");
            Assert.All(reply.Sessions,s=>Assert.Equal(8,s.Movements.Sum(m=>m.Sets.Count(set=>set.Kind=="Working"))));
            if (count==2) Assert.All(reply.Sessions,s=>Assert.Contains(s.Movements,m=>m.ExerciseId==ids[144]));
        }
        await Check(2);          // The genuine sibling still wins over missing and zero-only evidence.
        await Check(1,144,143);  // Missing-attribution control.
        await Check(1,144,142);  // A zero row must have exactly the same effect as no attribution.
        var map = (await source.LoadReadyAsync(owner,default))!.PrimaryMuscleByExerciseId;
        Assert.Equal(groups[1].Name,map[ids[144]]);
        Assert.False(map.ContainsKey(ids[143]));
        Assert.False(map.ContainsKey(ids[142]));
        Assert.Equal(groups[1].Name,(await source.LoadAsync(owner,default))!.PrimaryMuscleByExerciseId[ids[143]]); // Legacy projection unchanged.
        // Dispose without committing: none of the invented evidence is installed in the catalog.
    }

    internal static async Task<Guid> Seed(PostgresDbContext db, Guid user, DateOnly day, bool adult)
    {
        await SyntheticTenantSession.SetAsync(db, user);
        var now = DateTime.UtcNow; var sid = Guid.NewGuid(); var plan = Guid.NewGuid();
        db.Users.Add(new UserRecord
        {
            Id = user,
            Email = $"ready-{user:N}@example.invalid",
            CredentialType = "Password",
            PasswordHash = "synthetic",
            CreatedAt = now,
            UpdatedAt = now
        });
        db.RefreshSessions.Add(new RefreshSessionRecord
        {
            Id = Guid.NewGuid(),
            UserId = user,
            FamilyId = sid,
            TokenHash = Guid.NewGuid().ToString("N"),
            CreatedAtUtc = now,
            ExpiresAtUtc = now.AddHours(1)
        });
        await db.SaveChangesAsync();
        Assert.NotNull(await new PostgresProfileDataStore(db, TimeProvider.System).LoadAsync(user, default));
        if (adult) await db.UserProfiles.Where(r => r.UserId == user).ExecuteUpdateAsync(s => s
            .SetProperty(r => r.DateOfBirth, new DateOnly(1990, 1, 1)).SetProperty(r => r.EquipmentLevel, "FullGym"));
        db.WorkoutAccountPlanningStates.Add(new WorkoutAccountPlanningStateRecord
        {
            Id = Guid.NewGuid(),
            UserId = user,
            TimeZoneId = "UTC",
            TimeZoneVersion = 1,
            AnswerVersion = 1,
            AnswersJson = """{"version":1,"activityEligibilityEvidence":[]}"""
        });
        db.WorkoutPlans.Add(new WorkoutPlanRecord { Id = plan, UserId = user, Name = "Synthetic accepted plan", IsActive = true, CreatedAt = now });
        var proposal = Guid.NewGuid(); var revision = Guid.NewGuid();
        db.WorkoutPlanProposalsV02.Add(new WorkoutPlanProposalV02Record
        {
            Id = proposal,
            UserId = user,
            PlanId = plan,
            Status = "Accepted",
            CreatedAtUtc = now,
            DecidedAtUtc = now,
            AcceptedRevisionId = revision,
            TrainingPolicyVersion = "fixture",
            RulesetVersion = "fixture"
        });
        db.WorkoutPlanRevisionsV02.Add(new WorkoutPlanRevisionV02Record
        {
            Id = revision,
            UserId = user,
            PlanId = plan,
            SourceProposalId = proposal,
            RevisionNumber = 1,
            AcceptedAtUtc = now,
            TrainingPolicyVersion = "fixture",
            RulesetVersion = "fixture"
        });
        var rest = day.AddDays(1);
        db.WorkoutDays.Add(new WorkoutDayRecord
        {
            Id = Guid.NewGuid(),
            UserId = user,
            WorkoutPlanId = plan,
            DayOfWeek = (int)rest.DayOfWeek,
            WorkoutType = "Rest",
            Name = "Synthetic rest",
            Date = rest
        });
        await db.SaveChangesAsync(); return sid;
    }

    internal static async Task<string> State(PostgresDbContext db, Guid user)
    {
        await SyntheticTenantSession.SetAsync(db, user);
        return JsonSerializer.Serialize(new
        {
            profile = await db.UserProfiles.AsNoTracking().Where(x => x.UserId == user).OrderBy(x => x.Id).ToArrayAsync(),
            planning = await db.WorkoutAccountPlanningStates.AsNoTracking().Where(x => x.UserId == user).OrderBy(x => x.Id).ToArrayAsync(),
            plans = await db.WorkoutPlans.AsNoTracking().Where(x => x.UserId == user).OrderBy(x => x.Id).ToArrayAsync(),
            days = await db.WorkoutDays.AsNoTracking().Where(x => x.UserId == user).OrderBy(x => x.Id).ToArrayAsync(),
            logs = await db.WorkoutSessionLogs.AsNoTracking().Where(x => x.UserId == user).OrderBy(x => x.Id).ToArrayAsync(),
            revisions = await db.WorkoutPlanRevisionsV02.AsNoTracking().Where(x => x.UserId == user).OrderBy(x => x.Id).ToArrayAsync(),
            proposals = await db.WorkoutPlanProposalsV02.AsNoTracking().Where(x => x.UserId == user).OrderBy(x => x.Id).ToArrayAsync()
        });
    }
}
