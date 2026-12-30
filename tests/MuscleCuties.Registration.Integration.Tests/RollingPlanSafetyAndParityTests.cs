using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using MuscleCuties.Server;
using Microsoft.EntityFrameworkCore;
using MuscleCuties.Core.Domain.Workout.Planning;
using MuscleCuties.Core.Models.Enums.Workout;
using MuscleCuties.Infrastructure.PostgreSql.Account.Deletion;
using MuscleCuties.Infrastructure.PostgreSql.Models.App;
using MuscleCuties.Infrastructure.PostgreSql.Persistence;
using MuscleCuties.Infrastructure.PostgreSql.Workout.ActiveSession;
using MuscleCuties.Infrastructure.PostgreSql.Workout.Archive;
using MuscleCuties.Infrastructure.PostgreSql.Workout.Planning;
using MuscleCuties.Infrastructure.PostgreSql.Workout.Session;
using MuscleCuties.UseCases.Features.Workout.ActiveSession;
using MuscleCuties.UseCases.Features.Workout.Overview.Contracts;
using MuscleCuties.UseCases.Features.Workout.Planning;
using MuscleCuties.UseCases.Features.Workout.Planning.Contracts;
using Npgsql;
using Xunit;

namespace MuscleCuties.Registration.Integration.Tests;

public sealed class RollingPlanSafetyAndParityTests : IClassFixture<ReviewedFullBodyFloorFixture>
{
    private const string ConnectionVariable = "MC_REGISTRATION_WRITE_TEST_POSTGRES";

    private static string Connection()
    {
        var connection = Environment.GetEnvironmentVariable(ConnectionVariable);
        Assert.False(string.IsNullOrWhiteSpace(connection));
        var parsed = new NpgsqlConnectionStringBuilder(connection);
        Assert.Equal("127.0.0.1", parsed.Host);
        Assert.StartsWith("mc_test_", parsed.Database, StringComparison.Ordinal);
        return connection;
    }

    private static PostgresDbContext CreateContext(string connection) =>
        new(new DbContextOptionsBuilder<PostgresDbContext>().UseNpgsql(connection).Options);

    private static async Task<Guid> SeedAccountAsync(PostgresDbContext db)
    {
        var userId = Guid.NewGuid();
        var now = DateTime.UtcNow;
        await SyntheticTenantSession.SetAsync(db, userId);
        db.Users.Add(new UserRecord
        {
            Id = userId,
            Email = $"rolling-p4-{userId:N}@example.invalid",
            Username = $"rp4_{userId.ToString("N")[..10]}",
            CredentialType = "Password",
            PasswordHash = "synthetic-hash",
            CreatedAt = now,
            UpdatedAt = now
        });
        db.UserProfiles.Add(new UserProfileRecord
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            Name = "Synthetic rolling P4",
            Goal = "MaintainHealth",
            // A valid adult home setup for the positive fixture. Dedicated cases remove the one legal pull.
            DateOfBirth = new DateOnly(1990, 1, 1),
            EquipmentLevel = "HomeDumbbellsBands",
            WorkoutWeekdaysAnswered = true,
            TrainingExperienceLevel = "Beginner",
            WorkoutDaysPerWeek = 3,
            AvailableWorkoutWeekdaysJson = "[\"Monday\",\"Thursday\",\"Saturday\"]",
            PreferredWorkoutActivityTypes = "GeneralStrength",
            ActivitySessionDurationsJson = "{\"GeneralStrength\":30}",
            UpdatedAt = now
        });
        db.WorkoutAccountPlanningStates.Add(new WorkoutAccountPlanningStateRecord
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            TimeZoneId = "UTC",
            TimeZoneVersion = 1,
            AnswerVersion = 1,
            AnswersJson = """{"version":1,"activityEligibilityEvidence":[],"equipmentCapabilities":{"hasDumbbells":true,"hasBands":false,"hasConfirmedBandAnchor":false,"hasSliders":false}}"""
        });
        await db.SaveChangesAsync();
        return userId;
    }

    private static ResolveWorkoutPlanRequest Request(string key, DateOnly localDate) =>
        new(localDate, "UTC", key, "rolling-catalog-1", null, null, false,
            null, null, null, null, null, RollingPlanContract.SupportedVersion, false);

    private static async Task<RollingPlanResolutionResponse> ResolveAsync(PostgresDbContext db, TimeProvider clock,
        Guid userId, ResolveWorkoutPlanRequest request) =>
        await new ResolveRollingPlanUseCase(new PostgresRollingPlanStore(db, clock)).ExecuteAsync(userId, request);

    private static ResolveWorkoutPlanRequest ResponseRequest(string key, DateOnly localDate, Guid occurrenceId) => new(
        localDate, "UTC", key, "rolling-catalog-1", null, null, false,
        null, null, null, null, null, RollingPlanContract.SupportedVersion, false, true,
        new RollingAdjustmentPreviewRequest(occurrenceId, RollingAdjustmentKind.Shorter, null, 20));

    private static async Task CleanupAsync(PostgresDbContext db, params Guid[] userIds)
    {
        db.ChangeTracker.Clear();
        foreach (var userId in userIds)
            await new PostgresAccountPurgeStore(db, TimeProvider.System).PurgeAccountDataAsync(userId);
    }

    [PostgresFact]
    public async Task InspectionRequiresActiveRevisionAndDoesNotWriteForEitherOwner()
    {
        var connection = Connection();
        var clock = new FixedClock(new DateTimeOffset(2026, 6, 1, 10, 0, 0, TimeSpan.Zero));
        var today = new DateOnly(2026, 6, 1);
        await using var setup = CreateContext(connection);
        var owner = await SeedAccountAsync(setup);
        var other = await SeedAccountAsync(setup);
        try
        {
            await using var db = CreateContext(connection);
            var accepted = await ResolveAsync(db, clock, owner, Request("inspect-owner", today));
            var otherPlan = await ResolveAsync(db, clock, other, Request("inspect-other", today));
            var plan = Assert.IsType<Guid>(accepted.PlanId);
            var revision = Assert.IsType<Guid>(accepted.RevisionId);
            var day = accepted.Occurrences!.First(item => item.Type == "Strength" && item.OccurrenceId.HasValue);
            var dayId = PostgresWorkoutPlanAndSessionStore.ToStableWorkoutIntId(day.OccurrenceId!.Value);
            var store = new PostgresWorkoutPlanAndSessionStore(db, clock);

            async Task<(int, int, int, int, int, string)> Witness(Guid id)
            {
                await SyntheticTenantSession.SetAsync(db, id);
                return (await db.WorkoutPlanResolveCommands.CountAsync(row => row.UserId == id),
                    await db.WorkoutPlanSnapshots.CountAsync(row => row.UserId == id),
                    await db.WorkoutPlanOccurrenceOverrides.CountAsync(row => row.UserId == id),
                    await db.WorkoutSessionLogs.CountAsync(row => row.UserId == id),
                    await db.WorkoutCycleReadinessOccurrences.CountAsync(row => row.UserId == id),
                    await db.WorkoutPlanSnapshots.AsNoTracking().Where(row => row.UserId == id)
                        .Select(row => row.DecisionJson).SingleAsync());
            }

            // Retired and accepted occurrences differ by GUID but project to the same legacy integer.
            var bytes = day.OccurrenceId.Value.ToByteArray();
            bytes[0] ^= 1;
            bytes[4] ^= 1;
            var retiredDayId = new Guid(bytes);
            Assert.NotEqual(day.OccurrenceId, retiredDayId);
            Assert.Equal(dayId, PostgresWorkoutPlanAndSessionStore.ToStableWorkoutIntId(retiredDayId));
            await SyntheticTenantSession.SetAsync(db, owner);
            var retiredPlanId = Guid.NewGuid();
            var retiredSessionId = Guid.NewGuid();
            var now = clock.GetUtcNow().UtcDateTime;
            db.WorkoutPlans.Add(new WorkoutPlanRecord
                { Id = retiredPlanId, UserId = owner, Name = "Retired", IsActive = false, CreatedAt = now.AddYears(-1) });
            db.WorkoutDays.Add(new WorkoutDayRecord
                { Id = retiredDayId, UserId = owner, WorkoutPlanId = retiredPlanId,
                  Name = "Retired day", WorkoutType = "Strength", Date = today.AddYears(-1) });
            db.WorkoutSessionLogs.Add(new WorkoutSessionLogRecord
                { Id = retiredSessionId, UserId = owner, PlannedWorkoutDayId = retiredDayId, WorkoutName = "Retired session",
                  StartedAt = now, CreatedAt = now, UpdatedAt = now });
            await db.SaveChangesAsync();

            var ownBefore = await Witness(owner);
            var otherBefore = await Witness(other);
            var legacy = new PostgresWorkoutActiveSessionStore(db, new PostgresIdempotencyExecutor(), clock);
            Assert.Equal(retiredSessionId, (await legacy.GetPlannedSessionAsync(owner, dayId, default))?.SessionId);
            var shown = await store.GetDetailAsync(owner, dayId, default, (plan, revision));
            Assert.Equal(dayId, shown.WorkoutDayId);
            Assert.NotEmpty(shown.Exercises);
            Assert.All(shown.Exercises, movement => Assert.False(string.IsNullOrWhiteSpace(movement.Name)));
            await Assert.ThrowsAsync<KeyNotFoundException>(() =>
                store.GetDetailAsync(owner, dayId, default, (plan, Guid.NewGuid())));
            await Assert.ThrowsAsync<KeyNotFoundException>(() =>
                store.GetDetailAsync(other, dayId, default, (plan, revision)));
            await Assert.ThrowsAsync<KeyNotFoundException>(() => store.GetDetailAsync(owner, dayId, default,
                (otherPlan.PlanId!.Value, otherPlan.RevisionId!.Value)));
            Assert.Equal(ownBefore, await Witness(owner));
            Assert.Equal(otherBefore, await Witness(other));
        }
        finally
        {
            await using var db = CreateContext(connection);
            await CleanupAsync(db, owner, other);
        }
    }

    [PostgresFact]
    public async Task Overview_and_detail_read_saved_rolling_snapshot_without_mutating_or_starting()
    {
        var connection = Connection();
        var clock = new FixedClock(new DateTimeOffset(2026, 6, 1, 10, 0, 0, TimeSpan.Zero));
        var today = new DateOnly(2026, 6, 1);
        await using var setup = CreateContext(connection);
        var userId = await SeedAccountAsync(setup);
        try
        {
            await using var db = CreateContext(connection);
            var resolved = await ResolveAsync(db, clock, userId, Request("p4-open", today));
            Assert.Equal("Ready", resolved.Outcome);
            Assert.False(resolved.SessionStarted);
            var strength = resolved.Occurrences!.First(item => item.Type == "Strength" && item.OccurrenceId is not null);

            var store = new PostgresWorkoutPlanAndSessionStore(db, clock);
            var first = await store.LoadOverviewAsync(userId, new WorkoutOverviewRequest(today));
            var second = await store.LoadOverviewAsync(userId, new WorkoutOverviewRequest(today));
            Assert.NotEmpty(first.Workouts);
            Assert.Equal(first.Workouts.Select(item => item.WorkoutDayId),
                second.Workouts.Select(item => item.WorkoutDayId));
            Assert.Equal(first.Schedule.Select(item => item.WorkoutDayId),
                second.Schedule.Select(item => item.WorkoutDayId));

            var day = await db.WorkoutDays.AsNoTracking().SingleAsync(row => row.Id == strength.OccurrenceId);
            var stableId = PostgresWorkoutPlanAndSessionStore.ToStableWorkoutIntId(day.Id);
            Assert.Contains(first.Workouts, item => item.WorkoutDayId == stableId);
            var detail = await store.GetDetailAsync(userId, stableId);
            Assert.Equal(stableId, detail.WorkoutDayId);
            Assert.Equal((int)Math.Round(day.PlannedMainDurationMinutes!.Value, MidpointRounding.AwayFromZero),
                detail.EstimatedTotalMinutes);
            Assert.Equal(0, await db.WorkoutSessionLogs.CountAsync(row => row.UserId == userId));

            var bodyAreas = new[] { "Full body", "Lower body", "Upper body" };
            var card = first.Workouts.Single(item => item.WorkoutDayId == stableId);
            Assert.Contains(card.Title, bodyAreas);
            Assert.Equal($"{detail.Exercises.Count} exercises", card.DetailsText);
            Assert.Equal(card.Title, first.Schedule.Single(item => item.WorkoutDayId == stableId).Title);
            Assert.Equal(card.Title, detail.Title);
            Assert.Equal(card.Title, Assert.Single(detail.Activities).Title);
            Assert.Equal("Rolling plan", (await db.WorkoutDays.AsNoTracking().SingleAsync(row => row.Id == day.Id)).Name);

            var startedAt = clock.GetUtcNow().UtcDateTime;
            var sessionId = Guid.NewGuid();
            db.WorkoutSessionLogs.Add(new WorkoutSessionLogRecord
                { Id = sessionId, UserId = userId, PlannedWorkoutDayId = day.Id, WorkoutName = "Rolling plan",
                  StartedAt = startedAt, CompletedAt = startedAt, CreatedAt = startedAt, UpdatedAt = startedAt });
            await db.SaveChangesAsync();
            var archive = new PostgresWorkoutArchiveStore(db);
            Assert.Equal(card.Title, (await archive.GetWorkoutSessionDetailAsync(userId, sessionId))?.WorkoutName);
            Assert.Equal(card.Title, Assert.Single(await archive.GetWorkoutHistoryByMonthAsync(userId, 2026, 6)).WorkoutName);

            var source = await new PostgresStrengthPlanPreviewSourceV020(db, clock)
                .LoadReadyAsync(userId, CancellationToken.None);
            Assert.NotNull(source?.RollingPlanInput);
            var previewDecision = WorkoutRollingPlanRule.Evaluate(source!.RollingPlanInput!);
            Assert.Equal(resolved.Outcome, previewDecision.Outcome.ToString());
        }
        finally
        {
            await using var cleanupDb = CreateContext(connection);
            await CleanupAsync(cleanupDb, userId);
        }
    }

    [PostgresFact]
    public async Task Overview_formats_fractional_planned_minutes_and_keeps_the_thirty_minute_fallback()
    {
        var connection = Connection();
        var clock = new FixedClock(new DateTimeOffset(2026, 6, 1, 10, 0, 0, TimeSpan.Zero));
        var today = new DateOnly(2026, 6, 1);
        await using var setup = CreateContext(connection);
        var userId = await SeedAccountAsync(setup);
        try
        {
            await using var db = CreateContext(connection);
            var resolved = await ResolveAsync(db, clock, userId, Request("p12-duration", today));
            Assert.Equal("Ready", resolved.Outcome);
            var strength = resolved.Occurrences!
                .Where(item => item.Type == "Strength" && item.OccurrenceId is not null)
                .Select(item => item.OccurrenceId!.Value).ToArray();
            Assert.True(strength.Length >= 2);

            var fractional = await db.WorkoutDays.SingleAsync(row => row.Id == strength[0]);
            fractional.PlannedMainDurationMinutes = 19.52499999m;
            var missing = await db.WorkoutDays.SingleAsync(row => row.Id == strength[1]);
            missing.PlannedMainDurationMinutes = null;
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();

            var overview = await new PostgresWorkoutPlanAndSessionStore(db, clock)
                .LoadOverviewAsync(userId, new WorkoutOverviewRequest(today));
            var fractionalEntry = Assert.Single(overview.Workouts, item =>
                item.WorkoutDayId == PostgresWorkoutPlanAndSessionStore.ToStableWorkoutIntId(strength[0]));
            Assert.Equal("20 min", fractionalEntry.Duration);
            var missingEntry = Assert.Single(overview.Workouts, item =>
                item.WorkoutDayId == PostgresWorkoutPlanAndSessionStore.ToStableWorkoutIntId(strength[1]));
            Assert.Equal("30 min", missingEntry.Duration);
        }
        finally
        {
            await using var cleanupDb = CreateContext(connection);
            await CleanupAsync(cleanupDb, userId);
        }
    }

    [PostgresFact]
    public async Task Start_revalidates_safety_before_creating_a_session()
    {
        var connection = Connection();
        var clock = new FixedClock(new DateTimeOffset(2026, 6, 1, 10, 0, 0, TimeSpan.Zero));
        var today = new DateOnly(2026, 6, 1);
        await using var setup = CreateContext(connection);
        var userId = await SeedAccountAsync(setup);
        try
        {
            await using var db = CreateContext(connection);
            var resolved = await ResolveAsync(db, clock, userId, Request("p4-safety", today));
            var strength = resolved.Occurrences!.First(item => item.Type == "Strength" && item.OccurrenceId is not null);
            var day = await db.WorkoutDays.AsNoTracking().SingleAsync(row => row.Id == strength.OccurrenceId);

            db.DailyReadinessLogs.Add(new DailyReadinessLogRecord
            {
                Id = Guid.NewGuid(),
                UserId = userId,
                Date = today,
                Pain = 6,
                Energy = 2,
                PlanningRevision = 1,
                Phase = string.Empty,
                CreatedAt = clock.GetUtcNow().UtcDateTime
            });
            // Pregnancy is outside what the app plans for, whatever else is recorded.
            var profile = await db.UserProfiles.SingleAsync(row => row.UserId == userId);
            var context = profile.ReproductiveContextJson;
            profile.ReproductiveContextJson = "{\"Pregnancy\":2,\"Contraception\":0}";
            await db.SaveChangesAsync();

            var store = new PostgresWorkoutActiveSessionStore(db, new PostgresIdempotencyExecutor(), clock);
            var command = new StartWorkoutSessionCommand("p4-start", Guid.NewGuid(), day.Name,
                clock.GetUtcNow().UtcDateTime,
                PlannedWorkoutDayId: PostgresWorkoutPlanAndSessionStore.ToStableWorkoutIntId(day.Id));
            // A new start has nothing in progress, so the refusal is the coded safety review reason (504dd48d),
            // not the in-session 'abandon it' exception.
            var blocked = await Assert.ThrowsAsync<WorkoutSessionStartBlockedException>(() =>
                store.StartSessionAsync(userId, command, CancellationToken.None));
            Assert.Equal(WorkoutSessionStartBlockCode.SafetyReviewRequired, blocked.Code);
            Assert.Equal(0, await db.WorkoutSessionLogs.CountAsync(row => row.UserId == userId));

            // Pain alone names no area, so it stops nothing.
            await db.UserProfiles.Where(row => row.UserId == userId)
                .ExecuteUpdateAsync(set => set.SetProperty(row => row.ReproductiveContextJson, context));
            var started = await store.StartSessionAsync(userId, command, CancellationToken.None);
            Assert.Equal(command.SessionId, started.SessionId);
        }
        finally
        {
            await using var cleanupDb = CreateContext(connection);
            await CleanupAsync(cleanupDb, userId);
        }
    }

    [PostgresFact]
    public async Task Ready_start_route_atomically_checks_occurrence_and_revision_and_returns_authoritative_session()
    {
        var cs = Connection();
        var clock = new FixedClock(new DateTimeOffset(2026, 6, 1, 10, 0, 0, TimeSpan.Zero));
        await using var db = CreateContext(cs);
        var user = await SeedAccountAsync(db);
        try
        {
            var family = Guid.NewGuid();
            db.RefreshSessions.Add(new RefreshSessionRecord
            {
                Id = Guid.NewGuid(), UserId = user, FamilyId = family, TokenHash = Guid.NewGuid().ToString("N"),
                CreatedAtUtc = DateTime.UtcNow, ExpiresAtUtc = DateTime.UtcNow.AddHours(1)
            });
            await db.SaveChangesAsync();
            var state = await ResolveAsync(db, clock, user, Request("ready-bind", new(2026, 6, 1)));
            var occurrence = state.Occurrences!.First(o => !o.IsRest && o.OccurrenceId.HasValue).OccurrenceId!.Value;
            var day = PostgresWorkoutPlanAndSessionStore.ToStableWorkoutIntId(occurrence);
            var binding = new ReadySessionBinding(state.PlanId!.Value, state.RevisionId!.Value, state.PlanVersion!.Value, occurrence);
            var builder = ReadyWorkoutReadOnlyTests.Builder(cs);
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            await using var app = ApiApplication.Build(builder, services =>
            {
                services.AddDataProtection().UseEphemeralDataProtectionProvider();
                services.AddSingleton<TimeProvider>(clock);
            });
            await app.StartAsync();
            using var client = new HttpClient { BaseAddress = new Uri(Assert.Single(app.Urls)) };
            const string route = "/api/v1/workouts/sessions/ready/start";
            StartWorkoutSessionCommand Create(ReadySessionBinding? value) =>
                new(Guid.NewGuid().ToString("N"), Guid.NewGuid(), "Workout", clock.GetUtcNow().UtcDateTime,
                    PlannedWorkoutDayId: day, ReadyBinding: value);
            using var unauthenticated = await client.PostAsJsonAsync(route, Create(binding));
            Assert.Equal(HttpStatusCode.Unauthorized, unauthenticated.StatusCode);
            client.DefaultRequestHeaders.Authorization = ReadyWorkoutReadOnlyTests.Bearer(user, family);
            using var unbound = await client.PostAsJsonAsync(route, Create(null));
            Assert.Equal(HttpStatusCode.BadRequest, unbound.StatusCode);
            foreach (var invalid in new[] { binding with { Version = binding.Version + 1 },
                         binding with { RevisionId = Guid.NewGuid() }, binding with { PlanId = Guid.NewGuid() },
                         binding with { OccurrenceId = Guid.NewGuid() } })
            {
                using var refused = await client.PostAsJsonAsync(route, Create(invalid));
                Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
            }
            Assert.Equal(0, await db.WorkoutSessionLogs.CountAsync(s => s.UserId == user));

            // After losing the gear the same day still starts, without the exercises that need it.
            var profile = await db.UserProfiles.SingleAsync(r => r.UserId == user);
            profile.EquipmentLevel = "Bodyweight";
            await db.SaveChangesAsync();
            async Task<string> Writes()
            {
                await using var fresh = CreateContext(cs);
                await SyntheticTenantSession.SetAsync(fresh, user);
                var evidence = new
                {
                    Days = await fresh.WorkoutDays.AsNoTracking().Where(d => d.UserId == user).OrderBy(d => d.Id).ToArrayAsync(),
                    Rows = await fresh.WorkoutDayExercises.AsNoTracking().Where(d => d.UserId == user).OrderBy(d => d.Id).ToArrayAsync(),
                    Snapshots = await fresh.WorkoutPlanSnapshots.AsNoTracking().Where(d => d.UserId == user).OrderBy(d => d.Id).ToArrayAsync(),
                    Commands = await fresh.WorkoutPlanResolveCommands.AsNoTracking().Where(d => d.UserId == user).OrderBy(d => d.Id).ToArrayAsync(),
                    Starts = await fresh.CommandIdempotencyRecords.AsNoTracking().CountAsync(d => d.UserId == user),
                    Sessions = await fresh.WorkoutSessionLogs.AsNoTracking().CountAsync(d => d.UserId == user)
                };
                return System.Text.Json.JsonSerializer.Serialize(evidence);
            }
            var storedIds = await db.WorkoutDayExercises.AsNoTracking().Where(row => row.WorkoutDayId == occurrence)
                .Select(row => row.ExerciseId).ToArrayAsync();
            foreach (var alias in new[] { "/api/v1/workouts/sessions/start", route })
            {
                var lighter = Create(alias == route ? binding : null);
                using var fitted = await client.PostAsJsonAsync(alias, lighter);
                Assert.True(fitted.IsSuccessStatusCode, await fitted.Content.ReadAsStringAsync());
                var frozen = PlannedPrescriptionSnapshot.Deserialize(await db.WorkoutSessionLogs.AsNoTracking()
                    .Where(row => row.Id == lighter.SessionId).Select(row => row.PlannedPrescriptionSnapshotJson).SingleAsync())!;
                var codes = await db.Exercises.AsNoTracking().ToDictionaryAsync(row => row.Id, row => row.Code);
                var kept = frozen.Exercises.Select(row => codes[row.ExerciseId]).ToArray();
                Assert.NotEmpty(kept);
                Assert.NotEqual(storedIds.Order(), frozen.Exercises.Select(row => row.ExerciseId).Order());
                foreach (var definition in (await db.WorkoutExerciseDefinitions.AsNoTracking().ToArrayAsync())
                             .Where(row => kept.Contains("ENGINE_" + row.SourceExerciseId)))
                    Assert.True(WorkoutExerciseV020CatalogMapper.Map(definition).Candidate.RequiredEquipment!
                        .IsSubsetOf(StrengthPlanPreviewRule.AvailableEquipmentFor(Equipment.Bodyweight)), definition.Name);
                using var undo = await client.PostAsJsonAsync($"/api/v1/workouts/sessions/{lighter.SessionId:D}/cancel",
                    new { idempotencyKey = Guid.NewGuid().ToString("N") });
                undo.EnsureSuccessStatusCode();
            }
            var before = await Writes();
            var oldReplay = await ResolveAsync(db, clock, user, Request("ready-bind", new(2026, 6, 1)));
            Assert.Equal("Ready", oldReplay.Outcome);
            Assert.Equal(before, await Writes());
            var restored = await db.UserProfiles.SingleAsync(r => r.UserId == user);
            restored.EquipmentLevel = "HomeDumbbellsBands";
            await db.SaveChangesAsync();
            var original = Create(binding);
            using var result = await client.PostAsJsonAsync(route, original);
            result.EnsureSuccessStatusCode();
            var saved = await result.Content.ReadFromJsonAsync<ActiveWorkoutSessionSnapshot>();
            Assert.NotNull(saved);
            Assert.Equal(original.SessionId, saved.SessionId);
            Assert.Equal(occurrence, saved.OccurrenceId);
            Assert.Equal(day, saved.PlannedWorkoutDayId);
            foreach (var repeated in new[] { original, Create(binding) })
            {
                using var retry = await client.PostAsJsonAsync(route, repeated);
                retry.EnsureSuccessStatusCode();
                Assert.Equal(saved.SessionId, (await retry.Content.ReadFromJsonAsync<ActiveWorkoutSessionSnapshot>())!.SessionId);
            }
            var live = await client.GetFromJsonAsync<ActiveWorkoutSessionSnapshot>($"/api/v1/workouts/sessions/{saved.SessionId:D}");
            Assert.Equal(occurrence, live!.OccurrenceId);
            Assert.Equal(1, await db.WorkoutSessionLogs.CountAsync(s => s.UserId == user && !s.IsDeleted));
            using var cancel = await client.PostAsJsonAsync($"/api/v1/workouts/sessions/{saved.SessionId:D}/cancel",
                new { idempotencyKey = "cancel-before-old-start" });
            cancel.EnsureSuccessStatusCode();
            var canceledState = await Writes();
            await using var closedRead = CreateContext(cs);
            await SyntheticTenantSession.SetAsync(closedRead, user);
            var receiptBefore = await closedRead.CommandIdempotencyRecords.AsNoTracking().Where(entry => entry.UserId == user &&
                entry.CommandKey == "workout.session.start:" + original.IdempotencyKey).Select(entry => entry.ResponseJson).SingleAsync();
            foreach (var alias in new[] { "/api/v1/workouts/sessions/start", route })
            {
                using var again = await client.PostAsJsonAsync(alias, original);
                Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
                Assert.Contains(WorkoutSessionStartBlockCode.SessionNotActive, await again.Content.ReadAsStringAsync());
            }
            var history = await client.GetFromJsonAsync<ActiveWorkoutSessionSnapshot>($"/api/v1/workouts/sessions/{saved.SessionId:D}");
            Assert.True(history!.IsCanceled);
            Assert.Equal(canceledState, await Writes());
            Assert.Equal(receiptBefore, await closedRead.CommandIdempotencyRecords.AsNoTracking().Where(entry => entry.UserId == user &&
                entry.CommandKey == "workout.session.start:" + original.IdempotencyKey).Select(entry => entry.ResponseJson).SingleAsync());
            await app.StopAsync();
        }
        finally { await CleanupAsync(db, user); }
    }

    [PostgresFact]
    public async Task Start_and_resume_keep_session_id_and_rolling_snapshot_version()
    {
        var connection = Connection();
        var clock = new FixedClock(new DateTimeOffset(2026, 6, 1, 10, 0, 0, TimeSpan.Zero));
        var today = new DateOnly(2026, 6, 1);
        await using var setup = CreateContext(connection);
        var userId = await SeedAccountAsync(setup);
        try
        {
            await using var db = CreateContext(connection);
            var resolved = await ResolveAsync(db, clock, userId, Request("p4-start", today));
            var strength = resolved.Occurrences!.First(item => item.Type == "Strength" && item.OccurrenceId is not null);
            var day = await db.WorkoutDays.AsNoTracking().SingleAsync(row => row.Id == strength.OccurrenceId);
            var stableDayId = PostgresWorkoutPlanAndSessionStore.ToStableWorkoutIntId(day.Id);
            var details = new PostgresWorkoutPlanAndSessionStore(db, clock);
            async Task<int[]> ShownOrder() => (await details.GetDetailAsync(userId, stableDayId)).Exercises
                .Select(exercise => exercise.WorkoutDayExerciseId).ToArray();
            var offered = await ShownOrder();
            var sessionId = Guid.NewGuid();
            var store = new PostgresWorkoutActiveSessionStore(db, new PostgresIdempotencyExecutor(), clock);
            var started = await store.StartSessionAsync(userId,
                new StartWorkoutSessionCommand("p4-start-a", sessionId, day.Name, clock.GetUtcNow().UtcDateTime,
                    PlannedWorkoutDayId: stableDayId), CancellationToken.None);
            Assert.Equal(sessionId, started.SessionId);
            var replay = await store.StartSessionAsync(userId,
                new StartWorkoutSessionCommand("p4-start-b", Guid.NewGuid(), day.Name,
                    clock.GetUtcNow().UtcDateTime, PlannedWorkoutDayId: stableDayId), CancellationToken.None);
            Assert.Equal(sessionId, replay.SessionId);
            var resumed = await store.ResumeTimingAsync(userId,
                new ResumeWorkoutTimingCommand("p4-resume", sessionId), CancellationToken.None);
            Assert.Equal(sessionId, resumed!.SessionId);
            Assert.Equal(1, await db.WorkoutPlanSnapshots.CountAsync(row => row.UserId == userId));
            Assert.Equal(1, await db.WorkoutSessionLogs.CountAsync(row => row.UserId == userId));
            db.ChangeTracker.Clear();
            Assert.Equal(offered, await ShownOrder());

            var livePreview = await new ResolveRollingPlanUseCase(new PostgresRollingPlanStore(db, clock))
                .ExecuteAsync(userId, ResponseRequest("p4-preview-live", today, strength.OccurrenceId!.Value),
                    occurrenceAdjustmentRoute: false, adjustmentPreviewRoute: true);
            Assert.Equal("Unsolved", livePreview.Outcome);
            Assert.Equal(RollingPlanReason.OccurrenceNotMovable, livePreview.AdjustmentPreview!.ReasonCode);
            Assert.False(livePreview.SessionStarted);
            Assert.Equal(1, await db.WorkoutPlanSnapshots.CountAsync(row => row.UserId == userId));
            Assert.Equal(1, await db.WorkoutSessionLogs.CountAsync(row => row.UserId == userId));
        }
        finally
        {
            await using var cleanupDb = CreateContext(connection);
            await CleanupAsync(cleanupDb, userId);
        }
    }
}
