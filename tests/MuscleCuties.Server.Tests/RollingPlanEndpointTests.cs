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
using MuscleCuties.Core.Domain.Workout.Planning;
using MuscleCuties.Server;
using MuscleCuties.UseCases.Features.Account.Authentication;
using MuscleCuties.UseCases.Features.Workout.ActiveSession;
using MuscleCuties.UseCases.Features.Workout.Planning;
using MuscleCuties.UseCases.Features.Workout.Planning.Contracts;
using Xunit;

namespace MuscleCuties.Server.Tests;

public sealed partial class RollingPlanEndpointTests
{
    private const string Key = "synthetic-local-rolling-plan-signing-key-not-for-production";
    private const string Route = "/api/v1/workouts/plan/resolve";
    private const string AdjustmentsRoute = "/api/v1/workouts/plan/occurrence-adjustments";
    private const string PreviewsRoute = "/api/v1/workouts/plan/adjustment-previews";
    private const string OccurrencePrescriptionsRoute = "/api/v1/workouts/plan/occurrence-prescriptions";

    private static AuthenticationHeaderValue Bearer(Guid owner, Guid session)
    {
        var jwt = new JwtSecurityToken("fictional-rolling", "fictional-app",
            [new Claim("sub", owner.ToString()), new Claim("sid", session.ToString()),
                new Claim("jti", Guid.NewGuid().ToString())],
            expires: DateTime.UtcNow.AddMinutes(5), signingCredentials: new SigningCredentials(
                new SymmetricSecurityKey(Encoding.UTF8.GetBytes(Key)), SecurityAlgorithms.HmacSha256));
        return new("Bearer", new JwtSecurityTokenHandler().WriteToken(jwt));
    }

    private static WebApplicationBuilder Builder(string connection)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
        builder.Logging.ClearProviders();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:PostgreSql"] = connection,
            ["Authentication:SigningKey"] = Key,
            ["Authentication:Issuer"] = "fictional-rolling",
            ["Authentication:Audience"] = "fictional-app"
        });
        return builder;
    }

    private sealed class Store : IRollingPlanStore
    {
        public RollingPlanStoreSnapshot? Snapshot = Fixture();
        public Exception? Failure;
        public Guid Owner;
        public bool RejectMaterialization;
        public int Loads;
        public int Commits;
        public string? LastIdempotencyKey;
        public Guid? EmptyForOwner;
        public int OccurrenceCalls;
        public OccurrenceAdjustmentCommitCommand? LastOccurrenceCommand;
        public Func<OccurrenceAdjustmentCommitCommand, RollingPlanResolutionResponse>? OnOccurrence;
        public readonly Dictionary<string, (string Hash, RollingPlanCommitResult Result)> Commands = new();
        public readonly Dictionary<string, (string Hash, RollingPlanResolutionResponse Response)> OccurrenceCommands = new();

        public Task<RollingPlanStoreSnapshot?> LoadAsync(Guid accountId, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Loads++;
            Owner = accountId;
            if (EmptyForOwner == accountId) return Task.FromResult<RollingPlanStoreSnapshot?>(null);
            return Failure is not null ? throw Failure : Task.FromResult(Snapshot);
        }

        public Task<RollingPlanCommitResult> CommitAsync(RollingPlanCommitCommand command,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Commits++;
            LastIdempotencyKey = command.IdempotencyKey;
            if (Commands.TryGetValue($"{command.AccountId}|{command.IdempotencyKey}", out var prior))
                return Task.FromResult(prior.Hash == command.RequestHash
                    ? prior.Result with { Outcome = RollingPlanCommitOutcome.Replay }
                    : new RollingPlanCommitResult(RollingPlanCommitOutcome.KeyConflict, null, null, null, null, null));
            if (command.ExpectedActivePlanVersion is { } expected &&
                expected != Snapshot?.ActivePlan?.Version)
                return Task.FromResult(new RollingPlanCommitResult(RollingPlanCommitOutcome.StaleVersion, null, null,
                    null, null, null));
            if (RejectMaterialization)
                return Task.FromResult(new RollingPlanCommitResult(RollingPlanCommitOutcome.Refused,
                    command.Decision with { Action = RollingPlanAction.None, Outcome = RollingPlanOutcome.Unsolved,
                        Occurrences = [], ReasonCodes = [RollingPlanReason.NoEligibleContent] }, null, null, null, []));
            var occurrences = command.Decision.Occurrences
                .Select(item => item with { OccurrenceId = item.OccurrenceId ?? Guid.NewGuid() })
                .ToArray();
            var result = new RollingPlanCommitResult(
                RollingPlanCommitOutcome.Applied,
                command.Decision,
                Snapshot?.ActivePlan?.PlanId ?? Guid.NewGuid(),
                Snapshot?.ActivePlan?.RevisionId ?? Guid.NewGuid(),
                Snapshot?.ActivePlan?.Version ?? 1,
                occurrences);
            Commands[$"{command.AccountId}|{command.IdempotencyKey}"] = (command.RequestHash, result);
            if (Snapshot is not null && command.Decision.Action == RollingPlanAction.CreateFirst)
            {
                Snapshot = Snapshot with
                {
                    ActivePlan = new RollingPlanState(result.PlanId!.Value, result.RevisionId!.Value,
                        result.Version!.Value, Snapshot.CatalogVersion, Snapshot.EvidenceFingerprint,
                        Snapshot.LocalDate),
                    Occurrences = occurrences.Select((item, index) => new RollingOccurrence(
                        item.OccurrenceId!.Value, item.LocalDate, index + 1, false, false, item.IsRest,
                        false, false, false, item.Sets)).ToArray()
                };
            }
            return Task.FromResult(result);
        }

        public Task<RollingPlanResolutionResponse> ApplyOccurrenceAdjustmentAsync(
            OccurrenceAdjustmentCommitCommand command, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            OccurrenceCalls++;
            LastOccurrenceCommand = command;
            if (OnOccurrence is not null) return Task.FromResult(OnOccurrence(command));
            if (Failure is not null) throw Failure;
            if (OccurrenceCommands.TryGetValue($"{command.AccountId}|{command.IdempotencyKey}", out var prior))
            {
                if (prior.Hash != command.RequestHash)
                    return Task.FromResult(OccurrenceFailure(command, RollingPlanDiagnosticCode.IdempotencyKeyReused,
                        RollingPlanReason.InvalidInput, RollingPlanOutcome.Unsolved));
                var replayReceipt = prior.Response.OccurrenceAdjustment is { } storedReceipt
                    ? storedReceipt with { Replayed = true }
                    : prior.Response.OccurrenceAdjustment;
                return Task.FromResult(prior.Response with { OccurrenceAdjustment = replayReceipt });
            }
            var adjustmentId = command.Apply is null ? command.Undo!.AdjustmentId : Guid.NewGuid();
            var receipt = new RollingOccurrenceAdjustmentReceipt(
                command.Apply is null ? "Undone" : "Applied",
                command.Apply?.Kind ?? RollingAdjustmentKind.Shorter,
                command.Apply?.DayId ?? command.Undo!.DayId,
                command.Apply?.PlanId ?? command.Undo!.PlanId,
                command.Apply?.RevisionId ?? command.Undo!.RevisionId,
                adjustmentId,
                command.Apply is null ? command.Undo!.ExpectedVersion + 1 : 1,
                new string('a', 64), new string('b', 64), "inspected-stamp", "effective-stamp", false,
                command.Apply is not null, [], null, [], null);
            var response = new RollingPlanResolutionResponse(RollingPlanContract.Version,
                RollingPlanResolutionOutcome.Adapted, "StartSession",
                [command.Apply is null ? RollingPlanReason.UndoApplied : RollingPlanReason.ShorterSession], false,
                Snapshot?.ActivePlan?.PlanId ?? Guid.NewGuid(), Snapshot?.ActivePlan?.RevisionId ?? Guid.NewGuid(),
                Snapshot?.ActivePlan?.Version ?? 1, command.LocalDate,
                command.TimeZoneId ?? Snapshot?.TimeZoneId ?? "UTC", null, null, null, null,
                RollingPlanDiagnosticCode.Adapted)
            {
                IsReadOnly = false,
                SessionStarted = false,
                OccurrenceAdjustment = receipt
            };
            OccurrenceCommands[$"{command.AccountId}|{command.IdempotencyKey}"] = (command.RequestHash, response);
            return Task.FromResult(response);
        }

        public static RollingPlanResolutionResponse OccurrenceFailure(OccurrenceAdjustmentCommitCommand command,
            string diagnostic, string reason, RollingPlanOutcome outcome, bool requiresSafety = false) =>
            new(RollingPlanContract.Version, outcome.ToString(),
                requiresSafety ? "ReviewSafety" : "ReviewConstraints", [reason], false, null, null, null,
                command.LocalDate, command.TimeZoneId ?? "UTC", null, null, null, null, diagnostic)
            {
                IsReadOnly = false,
                SessionStarted = false,
                RequiresSafetyReview = requiresSafety,
                Occurrences = []
            };
    }

    private sealed class ReadOnlyOccurrenceReader : IOccurrencePrescriptionReader
    {
        public int Reads;
        public OccurrencePrescriptionReadModel? Model;

        public Task<OccurrencePrescriptionReadModel?> ReadAsync(Guid ownerId,
            OccurrencePrescriptionReadRequest request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Reads++;
            return Task.FromResult(Model);
        }
    }

    [Fact]
    public async Task LockedPrescriptionRefusalDoesNotAdvertiseStart()
    {
        var store = new Store { RejectMaterialization = true };
        var result = await new ResolveRollingPlanUseCase(store).ExecuteAsync(Guid.NewGuid(),
            new ResolveWorkoutPlanRequest(Fixture().LocalDate, Fixture().TimeZoneId, "fixture-locked-no-fit"), default);
        Assert.Equal("Unsolved", result.Outcome);
        Assert.Equal("ReviewConstraints", result.NextAction);
        Assert.Contains(RollingPlanReason.NoEligibleContent, result.ReasonCodes);
        Assert.Null(result.PlanId);
    }

    private static RollingPlanStoreSnapshot Fixture() => new(
        new DateOnly(2026, 6, 1),
        "Europe/Kyiv",
        3,
        new RollingStrategy("MaintainHealth", "Balanced", 3, 30, 2),
        new RollingCycleState(1),
        null,
        null,
        [],
        [],
        new HashSet<DayOfWeek> { DayOfWeek.Monday, DayOfWeek.Thursday, DayOfWeek.Saturday },
        new RollingSafety(false, false, false),
        "catalog-1",
        "evidence-1");

    private static async Task<(WebApplication App, Store Store, HttpClient Client, Guid Owner)> StartAsync(
        Store? store = null, IWorkoutActiveSessionStore? sessions = null,
        IOccurrencePrescriptionReader? occurrenceReader = null)
    {
        var builder = Builder("Host=127.0.0.1;Port=1;Database=synthetic;Username=synthetic;Timeout=1");
        builder.WebHost.UseTestServer();
        store ??= new Store();
        var app = ApiApplication.Build(builder, services =>
        {
            services.RemoveAll<IAccountAuthenticationUseCase>();
            services.AddSingleton<IAccountAuthenticationUseCase, UnrevokedAuthentication>();
            services.RemoveAll<IRollingPlanStore>();
            services.AddSingleton<IRollingPlanStore>(store);
            if (occurrenceReader is not null)
            {
                services.RemoveAll<IOccurrencePrescriptionReader>();
                services.AddSingleton(occurrenceReader);
            }
            if (sessions is not null)
            {
                services.RemoveAll<IWorkoutActiveSessionStore>();
                services.AddSingleton(sessions);
            }
        });
        await app.StartAsync();
        var client = app.GetTestClient();
        var owner = Guid.NewGuid();
        client.DefaultRequestHeaders.Authorization = Bearer(owner, Guid.NewGuid());
        return (app, store, client, owner);
    }

    private static ResolveWorkoutPlanRequest Request(string key = "open-1", Guid? moveId = null,
        DateOnly? moveDate = null, Guid? restId = null, Guid? undoId = null, bool replace = false,
        bool confirmed = false, string? timeZone = null, int? activeVersion = null,
        string? catalog = null, string? evidence = null, int version = 1, int? sessionsPerWeek = null) => new(
        new DateOnly(2026, 6, 1),
        timeZone ?? "Europe/Kyiv",
        key,
        catalog ?? "catalog-1",
        evidence ?? "evidence-1",
        activeVersion,
        confirmed,
        moveId,
        moveDate,
        restId,
        undoId,
        sessionsPerWeek is null ? null : new RollingFuturePreferenceDto([DayOfWeek.Monday], sessionsPerWeek),
        version,
        replace);

    [Fact]
    public async Task UnauthenticatedRequestDoesNotLoadOrCreateAnything()
    {
        var (app, store, client, _) = await StartAsync();
        await using var _app = app;
        client.DefaultRequestHeaders.Authorization = null;
        using var response = await client.PostAsJsonAsync(Route, Request());
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(0, store.Loads);
        Assert.Equal(0, store.Commits);
    }

    [Fact]
    public async Task FirstOpenCreatesOneWeekAndReplayKeepsStableIdsWithoutStartingASession()
    {
        var (app, store, client, owner) = await StartAsync();
        await using var _app = app;
        using var firstResponse = await client.PostAsJsonAsync(Route, Request());
        Assert.Equal(HttpStatusCode.OK, firstResponse.StatusCode);
        var first = (await firstResponse.Content.ReadFromJsonAsync<RollingPlanResolutionResponse>())!;
        Assert.Equal(owner, store.Owner);
        Assert.Equal("open-1", store.LastIdempotencyKey);
        Assert.Equal(RollingPlanContract.Version, first.ContractVersion);
        Assert.Equal("Ready", first.Outcome);
        Assert.Equal("StartSession", first.NextAction);
        Assert.Equal(RollingPlanDiagnosticCode.Resolved, first.DiagnosticCode);
        Assert.NotNull(first.PlanId);
        Assert.NotNull(first.RevisionId);
        Assert.Equal(1, first.PlanVersion);
        Assert.Equal("catalog-1", first.CatalogVersion);
        Assert.Equal("evidence-1", first.EvidenceFingerprint);
        Assert.Equal(new DateOnly(2026, 6, 1), first.LocalDate);
        Assert.Equal("Europe/Kyiv", first.TimeZoneId);
        Assert.True(first.IsReadOnly);
        Assert.False(first.SessionStarted);
        Assert.Null(first.ActiveSession);
        Assert.Null(first.Overview);
        Assert.Null(first.TodayWorkout);
        Assert.Equal(3, first.Occurrences!.Count);
        Assert.Equal([new DateOnly(2026, 6, 1), new DateOnly(2026, 6, 4), new DateOnly(2026, 6, 6)],
            first.Occurrences.Select(item => item.LocalDate));
        Assert.All(first.Occurrences, item =>
        {
            Assert.NotNull(item.OccurrenceId);
            Assert.Equal("Strength", item.Type);
            Assert.Equal(2, item.SetCount);
        });
        Assert.Equal(1, store.Commits);

        using var replayResponse = await client.PostAsJsonAsync(Route, Request());
        Assert.Equal(HttpStatusCode.OK, replayResponse.StatusCode);
        var replay = (await replayResponse.Content.ReadFromJsonAsync<RollingPlanResolutionResponse>())!;
        Assert.Equal(first.PlanId, replay.PlanId);
        Assert.Equal(first.RevisionId, replay.RevisionId);
        Assert.Equal(first.PlanVersion, replay.PlanVersion);
        Assert.Equal(first.Occurrences!.Select(item => item.OccurrenceId),
            replay.Occurrences!.Select(item => item.OccurrenceId));
        Assert.Equal(first.Fingerprint(), replay.Fingerprint());
        Assert.False(replay.SessionStarted);
        Assert.Equal(2, store.Commits);

        using var reused = await client.PostAsJsonAsync(Route, Request() with { LocalDate = new DateOnly(2026, 6, 2) });
        Assert.Equal(HttpStatusCode.Conflict, reused.StatusCode);
        var reusedBody = (await reused.Content.ReadFromJsonAsync<RollingPlanResolutionResponse>())!;
        Assert.Equal(RollingPlanDiagnosticCode.IdempotencyKeyReused, reusedBody.DiagnosticCode);
    }

    [Fact]
    public async Task InvalidRequestContractAndStaleVersionsReturnTypedFailuresWithoutRuleOrWrites()
    {
        var store = new Store();
        var snapshot = Fixture();
        store.Snapshot = snapshot with
        {
            ActivePlan = new RollingPlanState(Guid.NewGuid(), Guid.NewGuid(), 2, snapshot.CatalogVersion,
                snapshot.EvidenceFingerprint, new DateOnly(2026, 5, 25)),
            Occurrences = [new RollingOccurrence(Guid.NewGuid(), snapshot.LocalDate, 1, true, false, false,
                false, false, false, 2)]
        };
        var (app, _, client, _) = await StartAsync(store);
        await using var _app = app;
        foreach (var (body, status, diagnostic) in new (ResolveWorkoutPlanRequest, HttpStatusCode, string)[]
                 {
                     (Request(key: " "), HttpStatusCode.BadRequest, RollingPlanDiagnosticCode.InvalidRequest),
                     (Request(version: 99), HttpStatusCode.BadRequest,
                         RollingPlanDiagnosticCode.UnsupportedContractVersion),
                     (Request(moveDate: new DateOnly(2026, 6, 2)), HttpStatusCode.BadRequest,
                         RollingPlanDiagnosticCode.InvalidRequest),
                     (Request(activeVersion: 1), HttpStatusCode.Conflict,
                         RollingPlanDiagnosticCode.StalePlanVersion),
                     (Request(catalog: "old"), HttpStatusCode.Conflict,
                         RollingPlanDiagnosticCode.StaleCatalogVersion),
                     (Request(evidence: "old"), HttpStatusCode.Conflict,
                         RollingPlanDiagnosticCode.StaleEvidenceVersion),
                     (Request(timeZone: "America/New_York"), HttpStatusCode.Conflict,
                         RollingPlanDiagnosticCode.StaleTimeZone)
                 })
        {
            var beforeCommits = store.Commits;
            using var response = await client.PostAsJsonAsync(Route, body);
            Assert.Equal(status, response.StatusCode);
            var result = (await response.Content.ReadFromJsonAsync<RollingPlanResolutionResponse>())!;
            Assert.Equal("Unsolved", result.Outcome);
            Assert.Equal(diagnostic, result.DiagnosticCode);
            Assert.False(result.SessionStarted);
            Assert.Equal(beforeCommits, store.Commits);
        }
        using var invalidJson = await client.PostAsync(Route,
            new StringContent("{", Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.BadRequest, invalidJson.StatusCode);
        using var noAdjustment = await client.PostAsJsonAsync(AdjustmentsRoute, Request());
        Assert.Equal(HttpStatusCode.BadRequest, noAdjustment.StatusCode);
    }

    [Fact]
    public async Task ExistingPlanAndInterruptedSessionKeepIdentityAndStartNothing()
    {
        var store = new Store();
        var planId = Guid.NewGuid();
        var revisionId = Guid.NewGuid();
        var occurrenceId = Guid.NewGuid();
        var sessionId = Guid.NewGuid();
        var pendingWrite = Guid.NewGuid();
        var snapshot = Fixture();
        store.Snapshot = snapshot with
        {
            ActivePlan = new RollingPlanState(planId, revisionId, 4, snapshot.CatalogVersion,
                snapshot.EvidenceFingerprint, new DateOnly(2026, 5, 25)),
            ActiveSession = new RollingPlanSession(sessionId, occurrenceId, Guid.NewGuid(),
                DateTimeOffset.Parse("2026-06-01T10:30:00Z"), 2),
            PendingWriteId = pendingWrite,
            Occurrences =
            [
                new RollingOccurrence(occurrenceId, snapshot.LocalDate, 1, true, false, false, false, true,
                    false, 2)
            ]
        };
        var (app, _, client, _) = await StartAsync(store);
        await using var _app = app;
        using var response = await client.PostAsJsonAsync(Route, Request(activeVersion: 4));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var result = (await response.Content.ReadFromJsonAsync<RollingPlanResolutionResponse>())!;
        Assert.Equal(planId, result.PlanId);
        Assert.Equal(revisionId, result.RevisionId);
        Assert.Equal(4, result.PlanVersion);
        Assert.Equal("ResumeSession", result.NextAction);
        Assert.False(result.SessionStarted);
        Assert.Equal(pendingWrite, result.PendingWriteId);
        Assert.Equal(sessionId, result.ActiveSession!.SessionId);
        Assert.Equal(DateTimeOffset.Parse("2026-06-01T10:30:00Z"), result.ActiveSession.TimerDeadlineUtc);
        var occurrence = Assert.Single(result.Occurrences!);
        Assert.Equal(occurrenceId, occurrence.OccurrenceId);
        Assert.True(occurrence.IsStarted);
        Assert.Equal("Started", occurrence.Relationship);
        Assert.Equal(1, store.Commits);
    }

    [Fact]
    public async Task ExplicitReplacementNeedsConfirmationAndOneOffAdjustmentStaysSeparate()
    {
        var store = new Store();
        var snapshot = Fixture();
        var occurrenceId = Guid.NewGuid();
        store.Snapshot = snapshot with
        {
            ActivePlan = new RollingPlanState(Guid.NewGuid(), Guid.NewGuid(), 1, snapshot.CatalogVersion,
                snapshot.EvidenceFingerprint, snapshot.LocalDate),
            Occurrences = [new RollingOccurrence(occurrenceId, new DateOnly(2026, 6, 4), 1, true, false, false,
                false, false, false, 2)]
        };
        var (app, _, client, _) = await StartAsync(store);
        await using var _app = app;
        using var unconfirmedResponse = await client.PostAsJsonAsync(Route,
            Request(replace: true, activeVersion: 1));
        Assert.Equal(HttpStatusCode.OK, unconfirmedResponse.StatusCode);
        var unconfirmed = (await unconfirmedResponse.Content.ReadFromJsonAsync<RollingPlanResolutionResponse>())!;
        Assert.True(unconfirmed.RequiresReplacementConfirmation);
        Assert.Equal("ConfirmReplacement", unconfirmed.NextAction);
        Assert.Contains(RollingPlanReason.ReplacementConfirmationRequired, unconfirmed.ReasonCodes);
        Assert.Equal(1, store.Commits);

        using var confirmedResponse = await client.PostAsJsonAsync(Route,
            Request(key: "replace-1", replace: true, confirmed: true, activeVersion: 1));
        Assert.Equal(HttpStatusCode.OK, confirmedResponse.StatusCode);
        var confirmed = (await confirmedResponse.Content.ReadFromJsonAsync<RollingPlanResolutionResponse>())!;
        Assert.Equal("Adapted", confirmed.Outcome);
        Assert.Contains(RollingPlanReason.ReplacementFutureOnly, confirmed.ReasonCodes);
        Assert.Equal(2, store.Commits);

        using var moveResponse = await client.PostAsJsonAsync(AdjustmentsRoute,
            Request(key: "move-1", moveId: occurrenceId, moveDate: new DateOnly(2026, 6, 6), activeVersion: 1));
        Assert.Equal(HttpStatusCode.OK, moveResponse.StatusCode);
        var moved = (await moveResponse.Content.ReadFromJsonAsync<RollingPlanResolutionResponse>())!;
        Assert.Equal("Adapted", moved.Outcome);
        Assert.Contains(RollingPlanReason.OneOffMove, moved.ReasonCodes);
        Assert.NotNull(moved.MovedOccurrenceDates);
        Assert.Equal(new DateOnly(2026, 6, 6), moved.MovedOccurrenceDates![occurrenceId]);
    }

    [Fact]
    public async Task AdjustmentPreviewsReturnReadOnlyDifferencesWithoutCommitsOrSessions()
    {
        var store = new Store();
        var snapshot = Fixture();
        var occurrenceId = Guid.NewGuid();
        var planId = Guid.NewGuid();
        var revisionId = Guid.NewGuid();
        store.Snapshot = snapshot with
        {
            ActivePlan = new RollingPlanState(planId, revisionId, 1, snapshot.CatalogVersion,
                snapshot.EvidenceFingerprint, snapshot.LocalDate),
            Occurrences = [new RollingOccurrence(occurrenceId, new DateOnly(2026, 6, 4), 1, true, false, false,
                false, false, false, 2)]
        };
        var (app, _, client, owner) = await StartAsync(store);
        await using var _app = app;
        using var shorterResponse = await client.PostAsJsonAsync(PreviewsRoute,
            PreviewRequest(occurrenceId, RollingAdjustmentKind.Shorter, targetMinutes: 20));
        Assert.Equal(HttpStatusCode.OK, shorterResponse.StatusCode);
        var shorter = (await shorterResponse.Content.ReadFromJsonAsync<RollingPlanResolutionResponse>())!;
        Assert.Equal(owner, store.Owner);
        Assert.Equal(0, store.Commits);
        Assert.True(shorter.IsReadOnly);
        Assert.False(shorter.SessionStarted);
        Assert.Equal(planId, shorter.PlanId);
        Assert.Equal(revisionId, shorter.RevisionId);
        Assert.Equal(RollingPlanResolutionOutcome.Ready, shorter.AdjustmentPreview!.Outcome);
        Assert.Equal(RollingAdjustmentKind.Shorter, shorter.AdjustmentPreview.AdjustmentKind);
        Assert.Equal(occurrenceId, shorter.AdjustmentPreview.OccurrenceId);
        Assert.Equal(30, shorter.AdjustmentPreview.BeforeDurationMinutes);
        Assert.Equal(20, shorter.AdjustmentPreview.AfterDurationMinutes);
        Assert.Equal(RollingPlanReason.ShorterSession, shorter.AdjustmentPreview.ReasonCode);
        Assert.True(shorter.AdjustmentPreview.IsReadOnly);
        Assert.False(shorter.AdjustmentPreview.SessionStarted);
        Assert.Equal(occurrenceId, Assert.Single(shorter.Occurrences!).OccurrenceId);

        using var easierResponse = await client.PostAsJsonAsync(PreviewsRoute,
            PreviewRequest(occurrenceId, RollingAdjustmentKind.EasierVariation));
        var easier = (await easierResponse.Content.ReadFromJsonAsync<RollingPlanResolutionResponse>())!;
        Assert.Equal(RollingPlanResolutionOutcome.Ready, easier.AdjustmentPreview!.Outcome);
        var easierChange = Assert.Single(easier.AdjustmentPreview.ExerciseChanges);
        Assert.Equal(2, easierChange.BeforeSets);
        Assert.Equal(1, easierChange.AfterSets);
        Assert.Equal(RollingPlanReason.EasierVariation, easier.AdjustmentPreview.ReasonCode);

        using var swapResponse = await client.PostAsJsonAsync(PreviewsRoute,
            PreviewRequest(occurrenceId, RollingAdjustmentKind.SafeSwap, swapExercise: "bodyweight-squat"));
        var swap = (await swapResponse.Content.ReadFromJsonAsync<RollingPlanResolutionResponse>())!;
        var swapChange = Assert.Single(swap.AdjustmentPreview!.ExerciseChanges);
        Assert.Equal("bodyweight-squat", swapChange.AfterExerciseId);
        Assert.Equal(occurrenceId.ToString("N"), swapChange.BeforeExerciseId);
        Assert.Equal(RollingPlanReason.SafeSwap, swap.AdjustmentPreview.ReasonCode);
        Assert.Equal(0, store.Commits);

        using var replayResponse = await client.PostAsJsonAsync(PreviewsRoute,
            PreviewRequest(occurrenceId, RollingAdjustmentKind.Shorter, targetMinutes: 20));
        var replay = (await replayResponse.Content.ReadFromJsonAsync<RollingPlanResolutionResponse>())!;
        Assert.Equal(shorter.AdjustmentPreview!.Outcome, replay.AdjustmentPreview!.Outcome);
        Assert.Equal(shorter.AdjustmentPreview.AdjustmentKind, replay.AdjustmentPreview.AdjustmentKind);
        Assert.Equal(shorter.AdjustmentPreview.OccurrenceId, replay.AdjustmentPreview.OccurrenceId);
        Assert.Equal(shorter.AdjustmentPreview.BeforeDurationMinutes, replay.AdjustmentPreview.BeforeDurationMinutes);
        Assert.Equal(shorter.AdjustmentPreview.AfterDurationMinutes, replay.AdjustmentPreview.AfterDurationMinutes);
        Assert.Equal(shorter.AdjustmentPreview.ReasonCode, replay.AdjustmentPreview.ReasonCode);
        Assert.Equal(0, store.Commits);
        Assert.Empty(store.Commands);
    }

    [Fact]
    public async Task AdjustmentPreviewsRejectSafetyStaleLiveSessionAndOtherAccountWithoutWrites()
    {
        var store = new Store();
        var snapshot = Fixture();
        var occurrenceId = Guid.NewGuid();
        store.Snapshot = snapshot with
        {
            ActivePlan = new RollingPlanState(Guid.NewGuid(), Guid.NewGuid(), 1, snapshot.CatalogVersion,
                snapshot.EvidenceFingerprint, snapshot.LocalDate),
            Occurrences = [new RollingOccurrence(occurrenceId, new DateOnly(2026, 6, 4), 1, true, false, false,
                false, false, false, 2)]
        };
        var (app, _, client, _) = await StartAsync(store);
        await using var _app = app;

        store.Snapshot = store.Snapshot! with
        {
            Restrictions = snapshot.Restrictions with { RequiresReview = true }
        };
        using var safetyResponse = await client.PostAsJsonAsync(PreviewsRoute,
            PreviewRequest(occurrenceId, RollingAdjustmentKind.SafeSwap, swapExercise: "bodyweight-squat"));
        Assert.Equal(HttpStatusCode.OK, safetyResponse.StatusCode);
        var safety = (await safetyResponse.Content.ReadFromJsonAsync<RollingPlanResolutionResponse>())!;
        Assert.Equal("Unsolved", safety.Outcome);
        Assert.Equal("ReviewSafety", safety.NextAction);
        Assert.True(safety.RequiresSafetyReview);
        Assert.Equal(RollingPlanResolutionOutcome.Unsolved, safety.AdjustmentPreview!.Outcome);
        Assert.Equal(RollingPlanReason.SafetyReviewRequired, safety.AdjustmentPreview.ReasonCode);
        Assert.Equal(0, store.Commits);

        store.Snapshot = store.Snapshot! with
        {
            Restrictions = snapshot.Restrictions with { BlockedOccurrenceIds = [occurrenceId] }
        };
        using var blockedResponse = await client.PostAsJsonAsync(PreviewsRoute,
            PreviewRequest(occurrenceId, RollingAdjustmentKind.EasierVariation));
        var blocked = (await blockedResponse.Content.ReadFromJsonAsync<RollingPlanResolutionResponse>())!;
        Assert.Equal("Unsolved", blocked.Outcome);
        Assert.Equal(RollingPlanReason.SafetyReviewRequired, blocked.AdjustmentPreview!.ReasonCode);

        store.Snapshot = store.Snapshot! with
        {
            Restrictions = snapshot.Restrictions,
            ActiveSession = new RollingPlanSession(Guid.NewGuid(), occurrenceId, Guid.NewGuid(),
                DateTimeOffset.Parse("2026-06-01T10:30:00Z"), 2)
        };
        using var liveResponse = await client.PostAsJsonAsync(PreviewsRoute,
            PreviewRequest(occurrenceId, RollingAdjustmentKind.Shorter, targetMinutes: 20));
        var live = (await liveResponse.Content.ReadFromJsonAsync<RollingPlanResolutionResponse>())!;
        Assert.Equal("Unsolved", live.Outcome);
        Assert.Equal(RollingPlanReason.OccurrenceNotMovable, live.AdjustmentPreview!.ReasonCode);
        Assert.False(live.SessionStarted);

        store.Snapshot = store.Snapshot! with
        {
            ActiveSession = null,
            Restrictions = snapshot.Restrictions,
            Occurrences = [new RollingOccurrence(occurrenceId, new DateOnly(2026, 6, 4), 1, true, false, false,
                false, true, false, 2)]
        };
        using var startedResponse = await client.PostAsJsonAsync(PreviewsRoute,
            PreviewRequest(occurrenceId, RollingAdjustmentKind.EasierVariation));
        var started = (await startedResponse.Content.ReadFromJsonAsync<RollingPlanResolutionResponse>())!;
        Assert.Equal("Unsolved", started.Outcome);
        Assert.Equal(RollingPlanReason.OccurrenceNotMovable, started.AdjustmentPreview!.ReasonCode);

        using var staleResponse = await client.PostAsJsonAsync(PreviewsRoute,
            PreviewRequest(occurrenceId, RollingAdjustmentKind.Shorter, targetMinutes: 20, expectedVersion: 2));
        Assert.Equal(HttpStatusCode.Conflict, staleResponse.StatusCode);
        var stale = (await staleResponse.Content.ReadFromJsonAsync<RollingPlanResolutionResponse>())!;
        Assert.Equal(RollingPlanDiagnosticCode.StalePlanVersion, stale.DiagnosticCode);
        Assert.Null(stale.AdjustmentPreview);

        using var invalidKind = await client.PostAsJsonAsync(PreviewsRoute,
            PreviewRequest(occurrenceId, "LocalScaling"));
        Assert.Equal(HttpStatusCode.BadRequest, invalidKind.StatusCode);
        using var missingSwap = await client.PostAsJsonAsync(PreviewsRoute,
            PreviewRequest(occurrenceId, RollingAdjustmentKind.SafeSwap));
        Assert.Equal(HttpStatusCode.BadRequest, missingSwap.StatusCode);
        using var missingPreview = await client.PostAsJsonAsync(PreviewsRoute, Request());
        Assert.Equal(HttpStatusCode.BadRequest, missingPreview.StatusCode);
        Assert.Equal(0, store.Commits);

        var otherOwner = Guid.NewGuid();
        store.EmptyForOwner = otherOwner;
        client.DefaultRequestHeaders.Authorization = Bearer(otherOwner, Guid.NewGuid());
        using var otherResponse = await client.PostAsJsonAsync(PreviewsRoute,
            PreviewRequest(occurrenceId, RollingAdjustmentKind.Shorter, targetMinutes: 20));
        Assert.Equal(HttpStatusCode.ServiceUnavailable, otherResponse.StatusCode);
        var other = (await otherResponse.Content.ReadFromJsonAsync<RollingPlanResolutionResponse>())!;
        Assert.Equal(otherOwner, store.Owner);
        Assert.Equal("ServiceUnavailable", other.Outcome);
        Assert.Null(other.PlanId);
        Assert.Null(other.AdjustmentPreview);
        Assert.Equal(0, store.Commits);
    }

    private static ResolveWorkoutPlanRequest PreviewRequest(Guid occurrenceId, string kind,
        string? swapExercise = null, int? targetMinutes = null, int? expectedVersion = null) =>
        Request(key: $"preview-{kind}-{Guid.NewGuid():N}") with
        {
            PreviewOnly = true,
            AdjustmentPreview = new RollingAdjustmentPreviewRequest(occurrenceId, kind, swapExercise,
                targetMinutes, expectedVersion)
        };

    private static ResolveWorkoutPlanRequest OccurrenceApply(Guid dayId, Guid planId, Guid revisionId,
        string kind = RollingAdjustmentKind.Shorter, int? cap = 700, string key = "apply-1") =>
        Request(key: key) with
        {
            OccurrenceAdjustment = new OccurrenceAdjustmentCommandDto(Apply: new OccurrenceAdjustmentApplyDto(
                dayId, planId, revisionId, kind, cap))
        };

    private static ResolveWorkoutPlanRequest OccurrenceUndo(Guid dayId, Guid planId, Guid revisionId,
        Guid adjustmentId, long version = 1, string key = "undo-1") =>
        Request(key: key) with
        {
            OccurrenceAdjustment = new OccurrenceAdjustmentCommandDto(Undo: new OccurrenceAdjustmentUndoDto(
                dayId, planId, revisionId, adjustmentId, version))
        };

    private static OccurrencePrescriptionReadModel OccurrenceModel(Guid owner, Guid day, Guid plan, Guid revision) =>
        new(new OccurrenceBaseline(new OccurrenceKey(owner, day, plan, revision),
                [
                    new OccurrencePrescriptionSlot(0, "knee-dominant", 10, 10, 0, 3, 8, 8, 2, 150, null,
                        "NotPrescribed", false, null),
                    new OccurrencePrescriptionSlot(1, "upper-pull", 20, 20, 0, 2, 12, 12, 2, 90, null,
                        "NotPrescribed", false, null)
                ], 0, 0, "catalog-1"),
            new OccurrenceFacts(false, false, false, false, new HashSet<int>()), null, null);

    [Fact]
    public async Task OccurrenceAdjustmentRouteRequiresAuthValidatesMutuallyExclusiveIntentsAndIgnoresClientAuthority()
    {
        var store = new Store();
        var snapshot = Fixture();
        var planId = Guid.NewGuid();
        var revisionId = Guid.NewGuid();
        var dayId = Guid.NewGuid();
        var otherOwner = Guid.NewGuid();
        store.Snapshot = snapshot with
        {
            ActivePlan = new RollingPlanState(planId, revisionId, 1, snapshot.CatalogVersion,
                snapshot.EvidenceFingerprint, snapshot.LocalDate)
        };
        var (app, _, client, owner) = await StartAsync(store);
        await using var _app = app;
        var authorization = client.DefaultRequestHeaders.Authorization;
        client.DefaultRequestHeaders.Authorization = null;
        using var anonymous = new HttpRequestMessage(HttpMethod.Post, AdjustmentsRoute)
        {
            Content = JsonContent.Create(OccurrenceApply(dayId, planId, revisionId))
        };
        using var unauthorized = await client.SendAsync(anonymous);
        client.DefaultRequestHeaders.Authorization = authorization;
        Assert.Equal(HttpStatusCode.Unauthorized, unauthorized.StatusCode);
        Assert.Equal(0, store.OccurrenceCalls);

        var apply = OccurrenceApply(dayId, planId, revisionId);
        var undo = OccurrenceUndo(dayId, planId, revisionId, Guid.NewGuid());
        foreach (var invalid in new[]
                 {
                     apply with
                     {
                         OccurrenceAdjustment = new OccurrenceAdjustmentCommandDto(
                             ((OccurrenceAdjustmentCommandDto)apply.OccurrenceAdjustment!).Apply, undo.OccurrenceAdjustment!.Undo)
                     },
                     apply with { RestOccurrenceId = dayId },
                     undo with
                     {
                         OccurrenceAdjustment = new OccurrenceAdjustmentCommandDto(Undo:
                             new OccurrenceAdjustmentUndoDto(dayId, planId, revisionId, Guid.NewGuid(), 0))
                     },
                     OccurrenceApply(dayId, planId, revisionId, RollingAdjustmentKind.SafeSwap, null),
                     OccurrenceApply(dayId, planId, revisionId, RollingAdjustmentKind.Shorter, null),
                     OccurrenceApply(dayId, planId, revisionId, RollingAdjustmentKind.EasierVariation, 300),
                     apply with { PreviewOnly = true }
                 })
        {
            using var response = await client.PostAsJsonAsync(AdjustmentsRoute, invalid);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }
        using var wrongRoute = await client.PostAsJsonAsync(Route, OccurrenceApply(dayId, planId, revisionId));
        Assert.Equal(HttpStatusCode.BadRequest, wrongRoute.StatusCode);
        Assert.Equal(0, store.OccurrenceCalls);

        var body = new Dictionary<string, object?>
        {
            ["localDate"] = "2026-06-01",
            ["timeZoneId"] = "Europe/Kyiv",
            ["idempotencyKey"] = "apply-extra",
            ["catalogVersion"] = "catalog-1",
            ["evidenceFingerprint"] = "evidence-1",
            ["contractVersion"] = 1,
            ["userId"] = otherOwner,
            ["sets"] = 99,
            ["afterPrescription"] = new { slots = new[] { new { workingSets = 99 } } },
            ["occurrenceAdjustment"] = new Dictionary<string, object?>
            {
                ["apply"] = new Dictionary<string, object?>
                {
                    ["dayId"] = dayId,
                    ["planId"] = planId,
                    ["revisionId"] = revisionId,
                    ["adjustmentKind"] = "shorter",
                    ["targetDurationSeconds"] = 700,
                    ["userId"] = otherOwner
                }
            }
        };
        using var responseMessage = await client.PostAsJsonAsync(AdjustmentsRoute, body);
        Assert.Equal(HttpStatusCode.OK, responseMessage.StatusCode);
        var result = (await responseMessage.Content.ReadFromJsonAsync<RollingPlanResolutionResponse>())!;
        Assert.Equal(owner, store.LastOccurrenceCommand!.AccountId);
        Assert.NotEqual(otherOwner, store.LastOccurrenceCommand.AccountId);
        Assert.Equal("Shorter", store.LastOccurrenceCommand.Apply!.Kind);
        Assert.Equal(700, store.LastOccurrenceCommand.Apply.TargetDurationSeconds);
        Assert.Equal("Applied", result.OccurrenceAdjustment!.Outcome);
        Assert.False(result.OccurrenceAdjustment.Replayed);
        Assert.False(result.IsReadOnly);
        Assert.False(result.SessionStarted);
        Assert.Equal(1, store.OccurrenceCalls);
    }

    [Fact]
    public async Task OccurrenceAdjustmentReplaysExactKeyConflictsOnAlteredPayloadAndMapsTypedFailures()
    {
        var store = new Store();
        var snapshot = Fixture();
        var planId = Guid.NewGuid();
        var revisionId = Guid.NewGuid();
        var dayId = Guid.NewGuid();
        store.Snapshot = snapshot with
        {
            ActivePlan = new RollingPlanState(planId, revisionId, 1, snapshot.CatalogVersion,
                snapshot.EvidenceFingerprint, snapshot.LocalDate)
        };
        var (app, _, client, _) = await StartAsync(store);
        await using var _app = app;
        var firstBody = OccurrenceApply(dayId, planId, revisionId, key: "apply-replay");
        using var firstResponse = await client.PostAsJsonAsync(AdjustmentsRoute, firstBody);
        Assert.Equal(HttpStatusCode.OK, firstResponse.StatusCode);
        var first = (await firstResponse.Content.ReadFromJsonAsync<RollingPlanResolutionResponse>())!;
        var adjustmentId = first.OccurrenceAdjustment!.AdjustmentId;
        Assert.Equal("Applied", first.OccurrenceAdjustment.Outcome);
        Assert.False(first.OccurrenceAdjustment.Replayed);

        using var replayResponse = await client.PostAsJsonAsync(AdjustmentsRoute, firstBody);
        Assert.Equal(HttpStatusCode.OK, replayResponse.StatusCode);
        var replay = (await replayResponse.Content.ReadFromJsonAsync<RollingPlanResolutionResponse>())!;
        Assert.True(replay.OccurrenceAdjustment!.Replayed);
        Assert.Equal(adjustmentId, replay.OccurrenceAdjustment.AdjustmentId);
        Assert.Single(store.OccurrenceCommands);

        var altered = firstBody with
        {
            OccurrenceAdjustment = new OccurrenceAdjustmentCommandDto(Apply: new OccurrenceAdjustmentApplyDto(
                dayId, planId, revisionId, RollingAdjustmentKind.Shorter, 650))
        };
        using var alteredResponse = await client.PostAsJsonAsync(AdjustmentsRoute, altered);
        Assert.Equal(HttpStatusCode.Conflict, alteredResponse.StatusCode);
        var conflict = (await alteredResponse.Content.ReadFromJsonAsync<RollingPlanResolutionResponse>())!;
        Assert.Equal(RollingPlanDiagnosticCode.IdempotencyKeyReused, conflict.DiagnosticCode);
        Assert.Single(store.OccurrenceCommands);

        using var undoResponse = await client.PostAsJsonAsync(AdjustmentsRoute,
            OccurrenceUndo(dayId, planId, revisionId, adjustmentId, 1, key: "undo-1"));
        Assert.Equal(HttpStatusCode.OK, undoResponse.StatusCode);
        var undone = (await undoResponse.Content.ReadFromJsonAsync<RollingPlanResolutionResponse>())!;
        Assert.Equal("Undone", undone.OccurrenceAdjustment!.Outcome);
        Assert.Equal(2, undone.OccurrenceAdjustment.AdjustmentVersion);
        Assert.False(undone.OccurrenceAdjustment.Replayed);

        var cases = new (Func<OccurrenceAdjustmentCommitCommand, RollingPlanResolutionResponse>, HttpStatusCode,
            string, string)[]
        {
            (command => Store.OccurrenceFailure(command, RollingPlanDiagnosticCode.OccurrenceAdjustmentWritesDisabled,
                RollingPlanReason.OccurrenceAdjustmentWritesDisabled, RollingPlanOutcome.Unsolved),
                HttpStatusCode.Conflict, RollingPlanDiagnosticCode.OccurrenceAdjustmentWritesDisabled, "Unsolved"),
            (command => Store.OccurrenceFailure(command, RollingPlanDiagnosticCode.StaleOccurrence,
                RollingPlanReason.OccurrenceStale, RollingPlanOutcome.Unsolved), HttpStatusCode.Conflict,
                RollingPlanDiagnosticCode.StaleOccurrence, "Unsolved"),
            (command => Store.OccurrenceFailure(command, RollingPlanDiagnosticCode.Unsolved,
                RollingPlanReason.SafetyReviewRequired, RollingPlanOutcome.Unsolved, requiresSafety: true),
                HttpStatusCode.OK, RollingPlanDiagnosticCode.Unsolved, "Unsolved")
        };
        var index = 0;
        foreach (var (handler, status, diagnostic, outcome) in cases)
        {
            store.OnOccurrence = handler;
            using var response = await client.PostAsJsonAsync(AdjustmentsRoute,
                OccurrenceApply(dayId, planId, revisionId, key: $"case-{index++}"));
            Assert.Equal(status, response.StatusCode);
            var body = (await response.Content.ReadFromJsonAsync<RollingPlanResolutionResponse>())!;
            Assert.Equal(diagnostic, body.DiagnosticCode);
            Assert.Equal(outcome, body.Outcome);
            Assert.False(body.SessionStarted);
            if (status == HttpStatusCode.OK) Assert.True(body.RequiresSafetyReview);
        }
        store.OnOccurrence = null;
        store.Failure = new TimeoutException("sensitive-occurrence-detail");
        using var failedResponse = await client.PostAsJsonAsync(AdjustmentsRoute,
            OccurrenceApply(dayId, planId, revisionId, key: "case-fail"));
        Assert.Equal(HttpStatusCode.ServiceUnavailable, failedResponse.StatusCode);
        var raw = await failedResponse.Content.ReadAsStringAsync();
        Assert.DoesNotContain("sensitive-occurrence-detail", raw);
        var unavailable = JsonSerializer.Deserialize<RollingPlanResolutionResponse>(raw,
            new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        Assert.Equal(RollingPlanDiagnosticCode.StoreUnavailable, unavailable.DiagnosticCode);
    }

    [Fact]
    public async Task OccurrencePrescriptionReadRouteRequiresAuthAndReturnsOnlyReadOnlyProjectionAndProposal()
    {
        var reader = new ReadOnlyOccurrenceReader();
        var (app, store, client, owner) = await StartAsync(occurrenceReader: reader);
        await using var _app = app;
        var dayId = Guid.NewGuid();
        var planId = Guid.NewGuid();
        var revisionId = Guid.NewGuid();
        var authorization = client.DefaultRequestHeaders.Authorization;
        client.DefaultRequestHeaders.Authorization = null;
        using var anonymous = new HttpRequestMessage(HttpMethod.Post, OccurrencePrescriptionsRoute)
        {
            Content = JsonContent.Create(new { dayId, planId, revisionId })
        };
        using var unauthorized = await client.SendAsync(anonymous);
        client.DefaultRequestHeaders.Authorization = authorization;
        Assert.Equal(HttpStatusCode.Unauthorized, unauthorized.StatusCode);
        Assert.Equal(0, reader.Reads);
        using var invalid = await client.PostAsync(OccurrencePrescriptionsRoute,
            new StringContent("{", Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        using var missingIds = await client.PostAsJsonAsync(OccurrencePrescriptionsRoute, new { });
        Assert.Equal(HttpStatusCode.OK, missingIds.StatusCode);
        var missingIdsBody = (await missingIds.Content.ReadFromJsonAsync<OccurrencePrescriptionReadResponse>())!;
        Assert.Equal("Unsolved", missingIdsBody.Outcome);
        Assert.True(missingIdsBody.IsReadOnly);
        Assert.Equal(0, reader.Reads);

        using var missingOccurrence = await client.PostAsJsonAsync(OccurrencePrescriptionsRoute,
            new { dayId, planId, revisionId, adjustmentKind = "Shorter", targetDurationSeconds = 700 });
        Assert.Equal(HttpStatusCode.OK, missingOccurrence.StatusCode);
        var missingBody = (await missingOccurrence.Content.ReadFromJsonAsync<OccurrencePrescriptionReadResponse>())!;
        Assert.Equal("Unsolved", missingBody.Outcome);
        Assert.True(missingBody.IsReadOnly);
        Assert.Null(missingBody.Proposal);
        Assert.Equal(1, reader.Reads);

        reader.Model = OccurrenceModel(owner, dayId, planId, revisionId);
        using var projected = await client.PostAsJsonAsync(OccurrencePrescriptionsRoute,
            new { dayId, planId, revisionId, adjustmentKind = "EasierVariation" });
        Assert.Equal(HttpStatusCode.OK, projected.StatusCode);
        var body = (await projected.Content.ReadFromJsonAsync<OccurrencePrescriptionReadResponse>())!;
        Assert.Equal("Ready", body.Outcome);
        Assert.True(body.IsReadOnly);
        Assert.Null(body.ActiveAdjustmentVersion);
        Assert.Equal(OccurrenceProjectionStatus.Available, body.Projection.Status);
        Assert.NotNull(body.Proposal);
        Assert.Equal(OccurrenceProjectionStatus.Available, body.Proposal!.Status);
        Assert.Equal([2, 1], body.Proposal.After.Select(slot => slot.WorkingSets));
        Assert.NotNull(body.Proposal.ProposalFingerprint);
        Assert.Equal(2, reader.Reads);
        Assert.Equal(0, store.OccurrenceCalls);
        Assert.Equal(0, store.Commits);
    }

    [Fact]
    public async Task SafetyGateReturnsUnsolvedAndStoreFailureIsRetryableWithoutLeakingDetails()
    {
        var store = new Store();
        var snapshot = Fixture();
        store.Snapshot = snapshot with
        {
            Restrictions = snapshot.Restrictions with { RequiresReview = true }
        };
        var (app, _, client, _) = await StartAsync(store);
        await using var _app = app;
        using var safetyResponse = await client.PostAsJsonAsync(Route, Request());
        Assert.Equal(HttpStatusCode.OK, safetyResponse.StatusCode);
        var safety = (await safetyResponse.Content.ReadFromJsonAsync<RollingPlanResolutionResponse>())!;
        Assert.Equal("Unsolved", safety.Outcome);
        Assert.Equal("ReviewSafety", safety.NextAction);
        Assert.True(safety.RequiresSafetyReview);
        Assert.False(safety.Retryable);
        Assert.Equal(RollingPlanDiagnosticCode.Unsolved, safety.DiagnosticCode);
        Assert.Contains(RollingPlanReason.SafetyReviewRequired, safety.ReasonsJson());

        store.Failure = new TimeoutException("sensitive-store-detail");
        using var failedResponse = await client.PostAsJsonAsync(Route, Request(key: "retry-1"));
        Assert.Equal(HttpStatusCode.ServiceUnavailable, failedResponse.StatusCode);
        var raw = await failedResponse.Content.ReadAsStringAsync();
        Assert.DoesNotContain("sensitive-store-detail", raw);
        var failed = JsonSerializer.Deserialize<RollingPlanResolutionResponse>(raw,
            new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        Assert.Equal("ServiceUnavailable", failed.Outcome);
        Assert.Equal("Retry", failed.NextAction);
        Assert.True(failed.Retryable);
        Assert.Equal(RollingPlanDiagnosticCode.StoreUnavailable, failed.DiagnosticCode);
        Assert.Empty(failed.Occurrences!);
    }

    [Fact]
    public void RollingReadyOverridesLegacyFeasibilityVeto()
    {
        var rolling = new RollingPlanDecision(WorkoutRollingPlanRule.PolicyVersion, RollingPlanAction.Keep,
            RollingPlanOutcome.Ready, [RollingPlanReason.PlanCurrent], "fingerprint", [], [], false, false, null);
        var legacy = new ReadyWorkoutPreview("HardStop", "ViewConstraints", ["LegacyFeasibilityVeto"], null, []);
        var preview = PreviewReadyWorkoutUseCase.ApplyRollingDecision(rolling, legacy);
        Assert.Equal("Ready", preview.Outcome);
        Assert.Contains(RollingPlanReason.PlanCurrent, preview.Reasons);

        var legacySafety = new ReadyWorkoutPreview("HardStop", "SafetyHold", ["LegacySafetyHold"], null, []);
        var safetyPreview = PreviewReadyWorkoutUseCase.ApplyRollingDecision(rolling, legacySafety);
        Assert.Equal("HardStop", safetyPreview.Outcome);
        Assert.Equal("SafetyHold", safetyPreview.NextAction);

        var unsafeRolling = rolling with
        {
            Outcome = RollingPlanOutcome.Unsolved,
            RequiresSafetyReview = true,
            ReasonCodes = [RollingPlanReason.SafetyReviewRequired]
        };
        var blocked = PreviewReadyWorkoutUseCase.ApplyRollingDecision(unsafeRolling, legacy);
        Assert.Equal("Unsolved", blocked.Outcome);
        Assert.Equal("ReviewSafety", blocked.NextAction);
        Assert.Empty(blocked.Sessions);
    }

    [Fact]
    public async Task RestOutcomeAndMissingSnapshotAreTyped()
    {
        var store = new Store();
        var snapshot = Fixture();
        var todayId = Guid.NewGuid();
        store.Snapshot = snapshot with
        {
            ActivePlan = new RollingPlanState(Guid.NewGuid(), Guid.NewGuid(), 1, snapshot.CatalogVersion,
                snapshot.EvidenceFingerprint, snapshot.LocalDate),
            Occurrences = [new RollingOccurrence(todayId, snapshot.LocalDate, 1, true, false, false, false,
                false, false, 2)]
        };
        var (app, _, client, _) = await StartAsync(store);
        await using var _app = app;
        using var restResponse = await client.PostAsJsonAsync(AdjustmentsRoute,
            Request(key: "rest-1", restId: todayId, activeVersion: 1));
        Assert.Equal(HttpStatusCode.OK, restResponse.StatusCode);
        var rest = (await restResponse.Content.ReadFromJsonAsync<RollingPlanResolutionResponse>())!;
        Assert.Equal("Rest", rest.Outcome);
        Assert.Equal("Rest", rest.NextAction);
        Assert.Equal(RollingPlanDiagnosticCode.Rest, rest.DiagnosticCode);
        Assert.False(rest.SessionStarted);

        store.Snapshot = null;
        using var missingResponse = await client.PostAsJsonAsync(Route, Request(key: "missing-1"));
        Assert.Equal(HttpStatusCode.ServiceUnavailable, missingResponse.StatusCode);
        var missing = (await missingResponse.Content.ReadFromJsonAsync<RollingPlanResolutionResponse>())!;
        Assert.Equal("ServiceUnavailable", missing.Outcome);
        Assert.True(missing.Retryable);
        Assert.Equal(RollingPlanDiagnosticCode.SnapshotUnavailable, missing.DiagnosticCode);
        Assert.False(missing.SessionStarted);
    }
}

internal static class RollingPlanResponseTestExtensions
{
    public static string Fingerprint(this RollingPlanResolutionResponse response) =>
        $"{response.PlanId}|{response.RevisionId}|{response.PlanVersion}|{response.DiagnosticCode}|" +
        string.Join(',', response.Occurrences?.Select(item => item.OccurrenceId) ?? []);

    public static IReadOnlyList<string> ReasonsJson(this RollingPlanResolutionResponse response) => response.ReasonCodes;
}
