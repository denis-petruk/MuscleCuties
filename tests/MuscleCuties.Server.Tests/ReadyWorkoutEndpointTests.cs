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
using Xunit;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection.Extensions;
using MuscleCuties.UseCases.Features.Account.Authentication;
using MuscleCuties.UseCases.Features.Workout.Planning;
using MuscleCuties.Core.Domain.Workout.Planning;
using MuscleCuties.Core.Domain.Workout.Planning.V2;
using MuscleCuties.Core.Models.Enums.Users;
using MuscleCuties.Core.Models.Enums.Workout;
using static MuscleCuties.Core.Domain.Workout.Planning.ReadyFieldState;

namespace MuscleCuties.Server.Tests;

public sealed class ReadyWorkoutEndpointTests
{
    private const string Key = "synthetic-local-ready-preview-signing-key-not-for-production";
    private const string Route = "/api/v1/workouts/ready-preview";
    private static AuthenticationHeaderValue Bearer(Guid owner, Guid session)
    {
        var jwt = new JwtSecurityToken("fictional-ready", "fictional-app", [new Claim("sub",owner.ToString()),
            new Claim("sid",session.ToString()),new Claim("jti", Guid.NewGuid().ToString())],
            expires: DateTime.UtcNow.AddMinutes(5), signingCredentials: new SigningCredentials(
                new SymmetricSecurityKey(Encoding.UTF8.GetBytes(Key)), SecurityAlgorithms.HmacSha256));
        return new("Bearer", new JwtSecurityTokenHandler().WriteToken(jwt));
    }
    private static WebApplicationBuilder Builder(string connection)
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
    private sealed class Source : IStrengthPlanPreviewSourceV020
    {
        public Guid Owner; public int Calls;
        public Exception? Failure;
        public StrengthPlanPreviewSourceV020? Data;
        public Task<StrengthPlanPreviewSourceV020?> LoadAsync(Guid owner, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested(); Calls++; Owner = owner;
            return Failure is not null ? throw Failure : Task.FromResult(Data);
        }
    }

    [Fact]
    public async Task CallerCancellationWinsWhenSourceThrowsTimeoutAfterEntry()
    {
        using var caller = new CancellationTokenSource();
        var source = new CancellingTimeoutSource(caller);
        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new PreviewReadyWorkoutUseCase(source).ExecuteAsync(Guid.NewGuid(), new(), caller.Token));
        Assert.Equal(caller.Token, error.CancellationToken);
    }

    private static TaskCanceledException WrappedSourceTimeout(CancellationToken token) =>
        new("sensitive-test-value", new TimeoutException("sensitive-test-value"), token);

    [Fact]
    public async Task WrappedTimeoutFromSourceIsRetryableWhileCallerIsActive()
    {
        using var caller = new CancellationTokenSource();
        using var sourceCancellation = new CancellationTokenSource();
        sourceCancellation.Cancel();
        var source = new Source { Failure = WrappedSourceTimeout(sourceCancellation.Token) };
        var result = await new PreviewReadyWorkoutUseCase(source).ExecuteAsync(Guid.NewGuid(), new(), caller.Token);
        Assert.Equal("ServiceUnavailable", result.Outcome);
        Assert.Equal("Retry", result.NextAction);
        Assert.Equal(new[] { "PreviewSourceUnavailable" }, result.Reasons);
        Assert.Empty(result.Sessions);
    }

    [Fact]
    public async Task CallerCancellationWinsOverForeignTokenOnWrappedSourceTimeout()
    {
        using var caller = new CancellationTokenSource();
        using var sourceCancellation = new CancellationTokenSource();
        sourceCancellation.Cancel();
        var source = new CancellingTimeoutSource(caller, WrappedSourceTimeout(sourceCancellation.Token));
        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new PreviewReadyWorkoutUseCase(source).ExecuteAsync(Guid.NewGuid(), new(), caller.Token));
        Assert.Equal(caller.Token, error.CancellationToken);
    }

    [Fact]
    public async Task PureSourceCancellationKeepsItsTokenWhileCallerIsActive()
    {
        using var caller = new CancellationTokenSource();
        using var sourceCancellation = new CancellationTokenSource();
        sourceCancellation.Cancel();
        var source = new Source { Failure = new OperationCanceledException(sourceCancellation.Token) };
        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new PreviewReadyWorkoutUseCase(source).ExecuteAsync(Guid.NewGuid(), new(), caller.Token));
        Assert.Equal(sourceCancellation.Token, error.CancellationToken);
    }

    private sealed class CancellingTimeoutSource(CancellationTokenSource caller, Exception? fault = null) : IStrengthPlanPreviewSourceV020
    {
        public Task<StrengthPlanPreviewSourceV020?> LoadAsync(Guid owner, CancellationToken ct)
        {
            Assert.False(ct.IsCancellationRequested);
            caller.Cancel();
            throw fault ?? new TimeoutException();
        }
    }

    [Fact]
    public async Task RealRouteMapsAuthenticationBindingErrorsAndSourceFailuresWithoutEcho()
    {
        var b = Builder("Host=127.0.0.1;Port=1;Database=synthetic;Username=synthetic;Timeout=1");
        b.WebHost.UseTestServer();
        var source = new Source();
        await using var app = ApiApplication.Build(b, s =>
        {
            s.RemoveAll<IAccountAuthenticationUseCase>(); s.AddSingleton<IAccountAuthenticationUseCase, UnrevokedAuthentication>();
            s.RemoveAll<IStrengthPlanPreviewSourceV020>(); s.AddSingleton<IStrengthPlanPreviewSourceV020>(source);
        });
        await app.StartAsync();
        using var client = app.GetTestClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsJsonAsync(Route, new { })).StatusCode);
        var owner = Guid.NewGuid(); client.DefaultRequestHeaders.Authorization = Bearer(owner, Guid.NewGuid());
        foreach (var bad in new[] { "null", "{", "{\"maximumMinutes\":999999999999}", "{\"equipment\":\"fictional-invalid\"}" })
        {
            using var response = await client.PostAsync(Route, new StringContent(bad, Encoding.UTF8, "application/json"));
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            var result = await response.Content.ReadFromJsonAsync<ReadyWorkoutPreview>();
            Assert.Equal("ReviewInvalidData", result!.NextAction); Assert.Empty(result.Sessions);
        }
        Assert.Equal(0, source.Calls);
        using var sourceCancellation = new CancellationTokenSource();
        sourceCancellation.Cancel();
        foreach (var (error, status, outcome) in new (Exception, HttpStatusCode, string)[]{
            (new TimeoutException("sensitive-test-value"),HttpStatusCode.ServiceUnavailable,"ServiceUnavailable"),
            (WrappedSourceTimeout(sourceCancellation.Token),HttpStatusCode.ServiceUnavailable,"ServiceUnavailable"),
            (new InvalidOperationException("sensitive-test-value"),HttpStatusCode.InternalServerError,"SearchFailure")})
        {
            source.Failure = error;
            using var r = await client.PostAsJsonAsync(Route, new { userId = Guid.NewGuid() });
            Assert.Equal(status, r.StatusCode); var json = await r.Content.ReadAsStringAsync();
            Assert.DoesNotContain("sensitive-test-value", json);
            var result = JsonSerializer.Deserialize<ReadyWorkoutPreview>(json, JsonSerializerOptions.Web)!;
            Assert.Equal(outcome, result.Outcome); Assert.Equal("Retry", result.NextAction); Assert.Empty(result.Sessions);
            Assert.Equal(new[] { status == HttpStatusCode.ServiceUnavailable ? "PreviewSourceUnavailable" : "PreviewEvaluationFailed" }, result.Reasons);
            Assert.Equal(owner, source.Owner);
        }
        source.Failure = null; source.Data = Fixture();
        var today = source.Data.CurrentAccountLocalDate!.Value;
        var prior = source.Calls;
        using var ok = await client.PostAsJsonAsync(Route, new
        {
            activityIds = new[] { 8, 7 },
            weekdays = new[] { (int)today.DayOfWeek },
            excludedExerciseIds = new[] { 1 },
            maximumMinutes = 20
        });
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode); Assert.Equal(prior + 1, source.Calls);
        var body = await ok.Content.ReadFromJsonAsync<ReadyWorkoutPreview>();
        Assert.Equal("StartSession", body!.NextAction);
        var session = Assert.Single(body.Sessions); Assert.Equal(today, session.LocalDate); Assert.Equal(11.2475m, session.EstimatedMinutes);
        var move = Assert.Single(session.Movements); Assert.Equal(2, move.ExerciseId); Assert.Equal(3, move.SecondsPerRep);
        Assert.Equal(["WarmUp", "Working", "Working"], move.Sets.Select(x => x.Kind));
        Assert.Equal(120, move.Sets[1].RestSeconds); Assert.Equal(0, move.Sets[2].RestSeconds);
        Assert.Equal(0, move.Sets[2].LoadKg);
        var info = source.Data.ReadyEvidence!;
        source.Data = source.Data with { ReadyEvidence = info with { Safety = info.Safety with { SystemicHold = new(Present, true) } } };
        using var hold = await client.PostAsJsonAsync(Route, new { activityIds = Array.Empty<int>() });
        Assert.Equal(HttpStatusCode.OK, hold.StatusCode);
        var held = await hold.Content.ReadFromJsonAsync<ReadyWorkoutPreview>();
        Assert.Equal("HardStop", held!.Outcome); Assert.Equal("SafetyHold", held.NextAction); Assert.Empty(held.Sessions);
        using var canceled = new CancellationTokenSource(); canceled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new PreviewReadyWorkoutUseCase(source)
            .ExecuteAsync(owner, new(), canceled.Token));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ConnectionRefusalIsRetryableAndNeverAWorkoutOrAValidationFailure(bool revocationAlreadyValidated)
    {
        var b = Builder("Host=127.0.0.1;Port=1;Database=mc_test_offline;Username=fixture;Timeout=1;Pooling=false");
        b.WebHost.UseTestServer();
        await using var app = ApiApplication.Build(b, s =>
        {
            if (!revocationAlreadyValidated) return;
            s.RemoveAll<IAccountAuthenticationUseCase>(); s.AddSingleton<IAccountAuthenticationUseCase, UnrevokedAuthentication>();
        });
        await app.StartAsync();
        using var client = app.GetTestClient();
        client.DefaultRequestHeaders.Authorization = Bearer(Guid.NewGuid(), Guid.NewGuid());
        using var response = await client.PostAsJsonAsync(Route, new { });
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        var decision = await response.Content.ReadFromJsonAsync<ReadyWorkoutPreview>();
        Assert.Equal("ServiceUnavailable", decision!.Outcome); Assert.Equal("Retry", decision.NextAction);
        Assert.Empty(decision.Sessions); Assert.Equal(new[] { "PreviewSourceUnavailable" }, decision.Reasons);
    }

    [Theory]
    [InlineData(ReadyFieldState.Invalid)]
    [InlineData(ReadyFieldState.Stale)]
    public async Task UntrustedCapabilityEnvelopeCannotEnableDumbbellOnlyMovement(ReadyFieldState state)
    {
        var s = Fixture(); var e = s.ReadyEvidence!;
        var home = e.Profile with { Equipment = new(Present, Equipment.HomeDumbbellsBands) };
        var rows = s.Catalog.Select(c => c.Candidate.ExerciseId != 1 ? c : c with
            { Candidate = c.Candidate with { RequiredEquipment = new HashSet<ExerciseEquipmentKind> { ExerciseEquipmentKind.Dumbbell } } }).ToArray();
        var source = new Source { Data = s with { Equipment = Equipment.HomeDumbbellsBands, Catalog = rows,
            ReadyEvidence = e with { Profile = home, Safety = e.Safety with { ActivityAnswers = state } },
            SavedAnswers = new(1, [], new(null,null,null)) { EquipmentCapabilities = new(HasDumbbells:false, HasBands:true) } } };
        var preview = new PreviewReadyWorkoutUseCase(source);
        var other = await preview.ExecuteAsync(Guid.NewGuid(), new(), default);
        Assert.Equal(2, Assert.Single(Assert.Single(other.Sessions).Movements).ExerciseId);
        var only = await preview.ExecuteAsync(Guid.NewGuid(), new(ExcludedExerciseIds:[2]), default);
        Assert.Equal("NoFit", only.Outcome); Assert.Empty(only.Sessions);
    }

    [Fact]
    public async Task UnansweredScheduleReturnsStableReviewedABOrOneFitWithoutInventingDates()
    {
        var s = Fixture(); var e = s.ReadyEvidence!;
        var defs = StrengthTemplateCatalog.ForSchedule(2);
        var floors = defs.ToDictionary(t => t.TemplateId,
            t => new ReviewedTemplateFloorDto(t.TemplateId,2,1,new Dictionary<string,int>{ ["knee-dominant"]=2 }));
        var slots = defs.ToDictionary(t => t.TemplateId+"|knee-dominant", t => (IReadOnlySet<int>)new HashSet<int>{t.SessionIndex});
        var source = new Source { Data = s with { ReadyEvidence = e with { ProvenFloorTemplateIds = floors.Keys.ToHashSet() },
            TemplateVolumeFloors = floors, ReviewedAllowedExerciseIdsByTemplateSlot = slots } };
        var run = new PreviewReadyWorkoutUseCase(source);
        var owner = Guid.NewGuid();
        var both = await run.ExecuteAsync(owner,new(),default);
        Assert.Equal("ViewSequence", both.NextAction);
        Assert.Equal(new[] {1,2}, both.Sessions.Select(x=>x.Sequence));
        Assert.Equal(new[] {1,2}, both.Sessions.Select(x=>Assert.Single(x.Movements).ExerciseId));
        Assert.All(both.Sessions, x=>Assert.Null(x.LocalDate));
        Assert.Equal(JsonSerializer.Serialize(both), JsonSerializer.Serialize(await run.ExecuteAsync(owner,new(),default)));
        var single = await run.ExecuteAsync(owner,new(ExcludedExerciseIds:[1]),default);
        Assert.Equal(2,Assert.Single(Assert.Single(single.Sessions).Movements).ExerciseId);
        Assert.Null(single.NextPermittedDate);
    }

    [Fact]
    public async Task GoalsChangeActualAuthenticatedDailyAndUndatedWorkAndExplainTheFallback()
    {
        var s = Fixture();
        const string a = "MC-FB-2D-A";
        var floor = new ReviewedTemplateFloorDto(a,1,1,new Dictionary<string,int>{["knee-dominant"]=1});
        var source = new Source { Data = s with { TemplateVolumeFloors=new Dictionary<string,ReviewedTemplateFloorDto>{[a]=floor} } };
        var b = Builder("Host=127.0.0.1;Port=1;Database=fixture;Username=fixture;Timeout=1");
        b.WebHost.UseTestServer();
        await using var app = ApiApplication.Build(b, services => {
            services.RemoveAll<IAccountAuthenticationUseCase>(); services.AddSingleton<IAccountAuthenticationUseCase, UnrevokedAuthentication>();
            services.RemoveAll<IStrengthPlanPreviewSourceV020>(); services.AddSingleton<IStrengthPlanPreviewSourceV020>(source);
        });
        await app.StartAsync();
        using var client=app.GetTestClient();
        client.DefaultRequestHeaders.Authorization=Bearer(Guid.NewGuid(),Guid.NewGuid());
        client.DefaultRequestHeaders.Add("X-Ready-Timed","1");
        async Task<ReadyWorkoutPreview> Run(string goal,int[]? weekdays,int cap,int[] ids)
        {
            var before=source.Calls;
            using var response=await client.PostAsJsonAsync(Route,new {goal,weekdays,maximumMinutes=cap,activityIds=ids});
            Assert.Equal(HttpStatusCode.OK,response.StatusCode);
            Assert.Equal(before+1,source.Calls);
            return (await response.Content.ReadFromJsonAsync<ReadyWorkoutPreview>())!;
        }
        foreach (var weekdays in new int[]?[]{[1],null})
        foreach (var (goal,sets,min,max,rir) in new[]{("FatLoss",2,6,12,3),("MuscleTone",2,6,15,3),
            ("Strength",2,6,10,3),("MaintainHealth",1,8,15,4)})
        {
            var result=await Run(goal,weekdays,60,[8]);
            Assert.Contains($"Goal{goal}",result.Reasons);
            var work=Assert.Single(Assert.Single(result.Sessions).Movements).Sets.Where(x=>x.Kind=="Working").ToArray();
            Assert.Equal(sets,work.Length);
            Assert.All(work,x=>Assert.Equal((min,max,rir),(x.RepsMin,x.RepsMax,x.TargetRir)));
        }
        foreach (var weekdays in new int[]?[]{[1],null})
        {
            var constrained=await Run("MuscleTone",weekdays,12,[8]);
            // Preferred 693.75s fits 12 min; 37.8 more seconds of setup exclude it, not the 674.85s fallback.
            Assert.Contains("GoalMuscleTone",constrained.Reasons);
        }
        source.Data=s with { Catalog=s.Catalog.Select(c=>c with { Candidate=c.Candidate with { SetupMinutes=1.6m }}).ToArray() };
        foreach (var weekdays in new int[]?[]{[1],null})
        {
            var constrained=await Run("MuscleTone",weekdays,12,[8]);
            Assert.Contains("GoalPriorityLimited",constrained.Reasons);
            var survivor=Assert.Single(Assert.Single(constrained.Sessions).Movements);
            Assert.Equal(12,survivor.Sets.Last().RepsMax);
        }
        source.Data=s with { Catalog=s.Catalog.Select(c=>c with { Candidate=c.Candidate with { SetupMinutes=25 }}).ToArray() };
        Assert.NotEmpty(Assert.Single((await Run("Strength",[1],45,[8,9])).Sessions).Movements);
        var alternative=await Run("Strength",[1],30,[8,9]);
        Assert.NotNull(Assert.Single(alternative.Sessions).TimedActivity);
        Assert.Contains("GoalPriorityLimited",alternative.Reasons);
        Assert.NotNull(Assert.Single((await Run("Strength",[1],30,[9])).Sessions).TimedActivity);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task HighVolumeUsesReviewedStarterDoseWithoutRequiringOptionalCapOrWeekdays(bool supplyPreferences)
    {
        var s = Fixture() with { PrimaryMuscleByExerciseId = new Dictionary<int,string> { [1]="Quads", [2]="Quads" } };
        var owner = Guid.NewGuid(); var run = new PreviewReadyWorkoutUseCase(new Source { Data=s });
        var request = new ReadyWorkoutRequest(Weekdays:supplyPreferences ? [DayOfWeek.Monday] : null,
            MaximumMinutes:supplyPreferences ? 30 : null, ActivityIds:[(int)WorkoutActivityType.HighVolumeStrength]);
        var ready = await run.ExecuteAsync(owner,request,default);
        Assert.Equal(supplyPreferences ? "StartSession" : "ViewSequence", ready.NextAction);
        var work = Assert.Single(Assert.Single(ready.Sessions).Movements).Sets.Where(x=>x.Kind=="Working").ToArray();
        Assert.Equal(2,work.Length);
        Assert.All(work,x=>{ Assert.Equal(4,x.TargetRir); Assert.Equal(8,x.RepsMin); Assert.Equal(12,x.RepsMax); });
        Assert.Equal(150,work[0].RestSeconds);
        var heavy = await run.ExecuteAsync(owner,request with { ActivityIds=[(int)WorkoutActivityType.StrengthHighIntensity] },default);
        Assert.Equal("NoFit",heavy.Outcome); Assert.Empty(heavy.Sessions);
    }

    [Fact]
    public async Task RegisteredRouteNegotiatesOnlyCompatibleReviewedContentFromOneOwnerSnapshot()
    {
        const string header = "X-Ready-Timed";
        var snapshot = Fixture();
        var source = new Source { Data = snapshot with { Catalog = snapshot.Catalog.Select(c => c with
            { Candidate = c.Candidate with { SetupMinutes = 25 } }).ToArray() } };
        var b = Builder("Host=127.0.0.1;Port=1;Database=mc_test_offline;Username=fixture;Timeout=1");
        b.WebHost.UseTestServer();
        await using var app = ApiApplication.Build(b, s =>
        {
            s.RemoveAll<IAccountAuthenticationUseCase>(); s.AddSingleton<IAccountAuthenticationUseCase, UnrevokedAuthentication>();
            s.RemoveAll<IStrengthPlanPreviewSourceV020>(); s.AddSingleton<IStrengthPlanPreviewSourceV020>(source);
        });
        await app.StartAsync();
        using var client = app.GetTestClient();
        client.DefaultRequestHeaders.Add(header, "1");
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsJsonAsync(Route, new { activityIds = new[]{9} })).StatusCode);
        Assert.Equal(0, source.Calls);
        var owner = Guid.NewGuid(); client.DefaultRequestHeaders.Authorization = Bearer(owner, Guid.NewGuid());

        async Task<JsonElement> Send(int[] activities, int cap, string? capability, HttpStatusCode status = HttpStatusCode.OK)
        {
            client.DefaultRequestHeaders.Remove(header);
            if (capability is not null) client.DefaultRequestHeaders.Add(header, capability);
            var before = source.Calls;
            using var reply = await client.PostAsJsonAsync(Route, new { activityIds = activities, weekdays = new[]{1}, maximumMinutes = cap });
            Assert.Equal(before + 1, source.Calls); Assert.Equal(owner, source.Owner);
            Assert.Equal(status, reply.StatusCode);
            Assert.Equal(capability == "1", reply.Headers.TryGetValues(header, out var echoed));
            if (echoed is not null) Assert.Equal("1", Assert.Single(echoed));
            return await reply.Content.ReadFromJsonAsync<JsonElement>();
        }
        static JsonElement Session(JsonElement reply) => Assert.Single(reply.GetProperty("sessions").EnumerateArray());
        static void Empty(JsonElement reply, string action)
        {
            Assert.Equal(action, reply.GetProperty("nextAction").GetString());
            Assert.Empty(reply.GetProperty("sessions").EnumerateArray());
        }
        var strength = Session(await Send([8], 50, null));
        Assert.False(strength.TryGetProperty("timedActivity", out _));
        Assert.Equal(36.4475m, strength.GetProperty("estimatedMinutes").GetDecimal());
        foreach (var cap in new string?[] { null, "2", "1, 1" })
        {
            Assert.Equal(strength.GetRawText(), Session(await Send([8,9], 50, cap)).GetRawText());
            var incompatible = await Send([9], 30, cap, HttpStatusCode.NotAcceptable);
            Assert.Equal("TimedRepresentationRequired", incompatible.GetProperty("outcome").GetString());
            Assert.NotEqual("StartSession", incompatible.GetProperty("nextAction").GetString());
            Assert.Empty(incompatible.GetProperty("sessions").EnumerateArray());
            Assert.Equal("TimedRepresentationRequired",
                (await Send([8,9], 30, cap, HttpStatusCode.NotAcceptable)).GetProperty("outcome").GetString());
            Empty(await Send([9], 29, cap), "ViewConstraints");
        }
        var walking = await Send([9], 30, "1");
        Assert.Equal("StartSession", walking.GetProperty("nextAction").GetString());
        var timed = Session(walking);
        Assert.Equal("2026-01-05", timed.GetProperty("localDate").GetString());
        Assert.Equal(30, timed.GetProperty("estimatedMinutes").GetDecimal());
        Assert.Empty(timed.GetProperty("movements").EnumerateArray());
        foreach (var field in new[]{"preparationSeconds","cooldownSeconds","finisherSeconds"})
            Assert.Equal(0, timed.GetProperty(field).GetDecimal());
        var phases = timed.GetProperty("timedActivity");
        Assert.Equal(9, phases.GetProperty("activityId").GetInt32());
        Assert.Equal(300, phases.GetProperty("warmupSeconds").GetDecimal());
        Assert.Equal(1200, phases.GetProperty("mainSeconds").GetDecimal());
        Assert.Equal(300, phases.GetProperty("cooldownSeconds").GetDecimal());
        Assert.Equal(timed.GetRawText(), Session(await Send([8,9], 50, "1")).GetRawText());
        Assert.Equal(walking.GetRawText(), (await Send([9], 30, "1")).GetRawText());
        Empty(await Send([9], 29, "1"), "ViewConstraints");
        Empty(await Send([4,7], 30, "1"), "ViewConstraints");
        // Incomplete strength proof must remain a technical failure, never a format mismatch.
        source.Data = snapshot with { Catalog = null! };
        Empty(await Send([8,9], 50, null, HttpStatusCode.InternalServerError), "Retry");
        var evidence = snapshot.ReadyEvidence!;
        source.Data = snapshot with { RestrictedActivityTypes = new HashSet<int>{9} };
        Empty(await Send([9], 30, "1"), "ViewConstraints");
        source.Data = snapshot with { ReadyEvidence = evidence with { Safety = evidence.Safety with { SystemicHold = new(Present, true) } } };
        Empty(await Send([9], 30, null), "SafetyHold");
        Empty(await Send([9], 30, "1"), "SafetyHold");
    }

    [Fact]
    public void StrengthProjectorPreservesAllThreePositiveOverheads()
    {
        var dose = new ReadyDose(18,"test",ExerciseTimingMethod.StraightSets,1,8,8,3,null,0,0,null,3,
            SessionLoadStatusV2.BodyweightZeroAddedLoad,0);
        var prescription = new ReadyPrescription("fixture",WorkoutActivityType.GeneralStrength,12,23,34,
            [new("slot",dose,1,1,84)],153);
        var session = PreviewReadyWorkoutUseCase.ProjectStrengthSession(prescription,1,null);
        Assert.Equal(12,session.PreparationSeconds); Assert.Equal(23,session.CooldownSeconds);
        Assert.Equal(34,session.FinisherSeconds); Assert.Equal(2.55m,session.EstimatedMinutes);
        Assert.Equal(18,Assert.Single(session.Movements).ExerciseId); Assert.Null(session.TimedActivity);
    }

    [Fact]
    public async Task TransportOptInDoesNotTurnObservationIntoWalkingPermissionAndHonorsSavedRestDay()
    {
        var s = Fixture();
        var evidence = s.ReadyEvidence!;
        var day = evidence.Safety.AccountDate!.Value;
        var source = new Source { Data = s with { PriorCardioActuals=[new(WorkoutActivityType.Walking,day,30,null,null,null,null,null)] } };
        var useCase = new PreviewReadyWorkoutUseCase(source);
        var owner = Guid.NewGuid();
        var observed = await useCase.ExecuteAsync(owner, new(Weekdays:[DayOfWeek.Monday]), default, true);
        Assert.Equal("NoFit",observed.Outcome); Assert.Empty(observed.Sessions); Assert.Contains("ActivityNotSelected",observed.Reasons);
        source.Data = s with { ReadyEvidence=evidence with { Profile=evidence.Profile with {
            Activities=new(Present, new HashSet<WorkoutActivityType>{WorkoutActivityType.Walking}) } }, ReadyRestDates=new HashSet<DateOnly>{day} };
        var saved = await useCase.ExecuteAsync(owner,new(Weekdays:[DayOfWeek.Monday]),default,true);
        Assert.Equal("ViewNextDate",saved.NextAction); Assert.Equal(day.AddDays(7),Assert.Single(saved.Sessions).LocalDate);
        Assert.Equal(9,saved.Sessions[0].TimedActivity!.ActivityId);
        var undated = await useCase.ExecuteAsync(owner,new(),default,true);
        Assert.Equal("ViewSequence",undated.NextAction); Assert.Null(Assert.Single(undated.Sessions).LocalDate);
    }

    [Theory]
    [InlineData(InjuryFlag.Shoulder, WorkoutActivityType.Walking)]
    [InlineData(InjuryFlag.Knee, WorkoutActivityType.GentleRecovery)]
    public async Task AnInjuryLeavesOutItsExercisesAndADayWithNoneLeftIsALightDay(InjuryFlag site, WorkoutActivityType light)
    {
        var fixture = Fixture() with { ActiveInjuryFlags = site };
        StrengthPlanPreviewSourceV020 Loading(params int[] ids) => fixture with { Catalog = fixture.Catalog.Select(row =>
            row with { Candidate = row.Candidate with { Contraindications = ids.Contains(row.Candidate.ExerciseId) ? site : InjuryFlag.None } }).ToArray() };
        var source = new Source { Data = Loading(1) };
        var useCase = new PreviewReadyWorkoutUseCase(source);
        var request = new ReadyWorkoutRequest(Weekdays: [DayOfWeek.Monday]);

        var some = await useCase.ExecuteAsync(Guid.NewGuid(), request, default, true);
        Assert.Equal(2, Assert.Single(Assert.Single(some.Sessions).Movements).ExerciseId);

        source.Data = Loading(1, 2);
        var none = await useCase.ExecuteAsync(Guid.NewGuid(), request, default, true);
        Assert.Equal(("Adapted", "StartSession"), (none.Outcome, none.NextAction));
        Assert.Equal((int)light, Assert.Single(none.Sessions).TimedActivity!.ActivityId);
        Assert.True(none.CanStart("1"));
    }

    [Fact]
    public async Task CheaperPullDoesNotHideAnUndatedWeeklyPairOnTheRegisteredRoute()
    {
        var fixture = Fixture();
        var definitions = StrengthTemplateCatalog.ForSchedule(2);
        var ids = Enumerable.Range(1, 5).ToHashSet();
        string[] slots = ["knee-dominant", "hip-dominant", "upper-push", "upper-pull"];
        MovementPattern[] patterns = [MovementPattern.SquatPattern, MovementPattern.HipHinge,
            MovementPattern.HorizontalPush, MovementPattern.HorizontalPull, MovementPattern.HorizontalPull];
        var rows = ids.Select(id => fixture.Catalog[0] with { Candidate = fixture.Catalog[0].Candidate with
            { ExerciseId = id, Pattern = patterns[id - 1] } }).ToArray();
        var floors = definitions.ToDictionary(t => t.TemplateId, t => new ReviewedTemplateFloorDto(t.TemplateId, 8, 4,
            slots.ToDictionary(x => x, _ => 2)));
        var memberships = definitions.SelectMany(t => slots.Select((slot, i) =>
            (Key: t.TemplateId + "|" + slot, Choices: (IReadOnlySet<int>)(i == 3 ? new HashSet<int>{4,5} : [i+1]))))
            .ToDictionary(p => p.Key, p => p.Choices);
        var muscles = ids.ToDictionary(id => id, id => id == 5 ? "G2" : "G1");
        var data = fixture with { Catalog=rows, PrimaryMuscleByExerciseId=muscles,
            SecondsPerRepByExerciseId=ids.ToDictionary(id => id, id => id == 5 ? 4 : 3),
            ReviewedAllowedExerciseIdsByTemplateSlot=memberships, TemplateVolumeFloors=floors,
            ReadyEvidence=fixture.ReadyEvidence! with { MatchedReviewExerciseIds=ids,
                ReviewedExerciseConditions=ids.ToDictionary(id => id, _ => "review"), ProvenFloorTemplateIds=floors.Keys.ToHashSet() } };
        var b = Builder("Host=127.0.0.1;Port=1;Database=mc_test_offline;Username=fixture;Timeout=1");
        b.WebHost.UseTestServer();
        var source = new Source { Data=data };
        await using var app = ApiApplication.Build(b, s => {
            s.RemoveAll<IAccountAuthenticationUseCase>(); s.AddSingleton<IAccountAuthenticationUseCase, UnrevokedAuthentication>();
            s.RemoveAll<IStrengthPlanPreviewSourceV020>(); s.AddSingleton<IStrengthPlanPreviewSourceV020>(source);
        });
        await app.StartAsync();
        using var client = app.GetTestClient();
        client.DefaultRequestHeaders.Authorization = Bearer(Guid.NewGuid(), Guid.NewGuid());
        async Task<ReadyWorkoutPreview> Send(params int[] excluded)
        {
            using var response = await client.PostAsJsonAsync(Route, new { excludedExerciseIds=excluded });
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return (await response.Content.ReadFromJsonAsync<ReadyWorkoutPreview>())!;
        }
        foreach (var reverse in new[] { false, true })
        foreach (var missing in new[] {false,true})
        foreach (var excludeCheap in new[] {false,true})
        {
            source.Data = data with { Catalog=reverse ? rows.Reverse().ToArray() : rows,
                PrimaryMuscleByExerciseId=muscles.Where(p => !missing || p.Key != 4).ToDictionary() };
            var found = await Send(excludeCheap ? [4] : []);
            Assert.Equal(2, found.Sessions.Count); Assert.Equal("ViewSequence",found.NextAction);
            Assert.Null(found.NextPermittedDate);
            Assert.Equal(found.Reasons.Order(StringComparer.Ordinal),found.Reasons);
            Assert.All(found.Sessions, day => {
                Assert.Null(day.LocalDate);
                Assert.Equal(new[]{1,2,3,5},day.Movements.Select(m=>m.ExerciseId).Order());
                Assert.All(day.Movements,m=>Assert.Equal(2,m.Sets.Count(s=>s.Kind=="Working")));
            });
        }
        source.Data = data;
        var one = await Send(5);
        Assert.Equal("Adapted",one.Outcome); Assert.Equal("ViewSequence",one.NextAction);
        Assert.Single(one.Sessions); Assert.Contains("WeeklySequenceReduced",one.Reasons);
        var none = await Send(4,5);
        Assert.Equal("NoFit",none.Outcome); Assert.Equal("ViewConstraints",none.NextAction); Assert.Empty(none.Sessions);
        // Even V2-rejected duplicate membership rows count before deduplication/filtering.
        source.Data = data with { Catalog=Enumerable.Repeat(rows[3],1025).ToArray() };
        using var oversized = await client.PostAsJsonAsync(Route,new {});
        Assert.Equal(HttpStatusCode.InternalServerError,oversized.StatusCode);
        var fault = (await oversized.Content.ReadFromJsonAsync<ReadyWorkoutPreview>())!;
        Assert.Equal("SearchFailure",fault.Outcome); Assert.Equal("Retry",fault.NextAction);
        Assert.Equal(new[]{"WeeklyFeasibilityWorkBoundExceeded"},fault.Reasons); Assert.Empty(fault.Sessions);
    }

    [Fact]
    public async Task AcceptedOccurrenceAndGapReasonReachRouteWithoutBlockingStart()
    {
        var snapshot = Fixture();
        var today = snapshot.CurrentAccountLocalDate!.Value;
        var plan = Guid.NewGuid(); var revision = Guid.NewGuid(); var occurrence = Guid.NewGuid();
        var source = new Source { Data = snapshot with
        {
            ActivePlanId = plan,
            ActiveRevisionId = revision,
            AcceptedOccurrencesByDate = new Dictionary<DateOnly, IReadOnlyList<AcceptedOccurrenceV020>>
            {
                [today] = [new AcceptedOccurrenceV020(occurrence, nameof(WorkoutType.Strength), null)]
            }
        } };
        var b = Builder("Host=127.0.0.1;Port=1;Database=mc_test_offline;Username=fixture;Timeout=1");
        b.WebHost.UseTestServer();
        await using var app = ApiApplication.Build(b, services =>
        {
            services.RemoveAll<IAccountAuthenticationUseCase>(); services.AddSingleton<IAccountAuthenticationUseCase, UnrevokedAuthentication>();
            services.RemoveAll<IStrengthPlanPreviewSourceV020>(); services.AddSingleton<IStrengthPlanPreviewSourceV020>(source);
        });
        await app.StartAsync();
        using var client = app.GetTestClient();
        client.DefaultRequestHeaders.Authorization = Bearer(Guid.NewGuid(), Guid.NewGuid());
        async Task<(ReadyWorkoutPreview Value, JsonElement Json, string Raw)> Send()
        {
            using var response = await client.PostAsJsonAsync(Route, new { weekdays = new[] { (int)today.DayOfWeek } });
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var raw = await response.Content.ReadAsStringAsync();
            return (JsonSerializer.Deserialize<ReadyWorkoutPreview>(raw, JsonSerializerOptions.Web)!,
                JsonSerializer.Deserialize<JsonElement>(raw), raw);
        }
        var first = await Send();
        var preview = first.Value;
        Assert.True(preview.Outcome is "Ready" or "Adapted", $"{preview.Outcome}: {string.Join(',', preview.Reasons)}");
        Assert.Equal("StartSession", preview.NextAction);
        Assert.Equal(today, preview.NextPermittedDate);
        var session = Assert.Single(preview.Sessions);
        Assert.Equal(today, session.LocalDate);
        Assert.Equal(occurrence, session.AcceptedOccurrenceId);
        Assert.Equal(plan, preview.SourceActivePlanId);
        Assert.Equal(revision, preview.SourceActiveRevisionId);
        Assert.True(preview.CanStart(null));
        var coverage = Assert.IsType<WeeklyCoverageV020>(preview.WeeklyCoverage);
        Assert.Equal(1, coverage.StrengthOccurrences);
        Assert.Equal(session.Movements.Sum(movement => movement.Sets.Count(set => set.Kind == "Working")),
            coverage.PhysicalWorkingSets);
        Assert.Contains(coverage.Regions, region => region.GapReason == "FewerThanTwoDeliveredOccurrences");
        var jsonSession = Assert.Single(first.Json.GetProperty("sessions").EnumerateArray());
        Assert.Equal(occurrence, jsonSession.GetProperty("acceptedOccurrenceId").GetGuid());
        Assert.Equal(plan, first.Json.GetProperty("sourceActivePlanId").GetGuid());
        Assert.Equal(revision, first.Json.GetProperty("sourceActiveRevisionId").GetGuid());
        Assert.True(first.Json.TryGetProperty("weeklyCoverage", out _));
        Assert.Equal(first.Raw, (await Send()).Raw);

        source.Data = snapshot;
        var plain = await Send();
        Assert.True(plain.Value.CanStart(null));
        Assert.False(plain.Json.TryGetProperty("sourceActivePlanId", out _));
        Assert.False(plain.Json.TryGetProperty("sourceActiveRevisionId", out _));
        Assert.False(Assert.Single(plain.Json.GetProperty("sessions").EnumerateArray())
            .TryGetProperty("acceptedOccurrenceId", out _));
    }

    [Fact]
    public async Task SourceFailureLeavesAdditivePreviewFieldsAbsentAndTypedRetry()
    {
        var source = new Source { Failure = new TimeoutException("sensitive-test-value") };
        var b = Builder("Host=127.0.0.1;Port=1;Database=mc_test_offline;Username=fixture;Timeout=1");
        b.WebHost.UseTestServer();
        await using var app = ApiApplication.Build(b, services =>
        {
            services.RemoveAll<IAccountAuthenticationUseCase>(); services.AddSingleton<IAccountAuthenticationUseCase, UnrevokedAuthentication>();
            services.RemoveAll<IStrengthPlanPreviewSourceV020>(); services.AddSingleton<IStrengthPlanPreviewSourceV020>(source);
        });
        await app.StartAsync();
        using var client = app.GetTestClient();
        client.DefaultRequestHeaders.Authorization = Bearer(Guid.NewGuid(), Guid.NewGuid());
        using var response = await client.PostAsJsonAsync(Route, new { });
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        var raw = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain("sensitive-test-value", raw);
        var json = JsonSerializer.Deserialize<JsonElement>(raw);
        Assert.Equal("ServiceUnavailable", json.GetProperty("outcome").GetString());
        Assert.Equal("Retry", json.GetProperty("nextAction").GetString());
        Assert.Empty(json.GetProperty("sessions").EnumerateArray());
        Assert.False(json.TryGetProperty("weeklyCoverage", out _));
        Assert.False(json.TryGetProperty("sourceActivePlanId", out _));
        Assert.False(json.TryGetProperty("sourceActiveRevisionId", out _));
    }

    [Fact]
    public async Task SavedPreviewSourceFailureReturnsGenericProblemWithoutEcho()
    {
        var source = new Source { Failure = new TimeoutException("saved-sensitive-test-value") };
        var b = Builder("Host=127.0.0.1;Port=1;Database=mc_test_offline;Username=fixture;Timeout=1");
        b.WebHost.UseTestServer();
        await using var app = ApiApplication.Build(b, services =>
        {
            services.RemoveAll<IAccountAuthenticationUseCase>(); services.AddSingleton<IAccountAuthenticationUseCase, UnrevokedAuthentication>();
            services.RemoveAll<IStrengthPlanPreviewSourceV020>(); services.AddSingleton<IStrengthPlanPreviewSourceV020>(source);
        });
        await app.StartAsync();
        using var client = app.GetTestClient();
        client.DefaultRequestHeaders.Authorization = Bearer(Guid.NewGuid(), Guid.NewGuid());
        using var response = await client.PostAsJsonAsync("/api/v1/workouts/plan/strength-preview",
            new { activity = 8, localDate = "2026-01-05" });
        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var raw = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain("saved-sensitive-test-value", raw);
        var json = JsonSerializer.Deserialize<JsonElement>(raw);
        Assert.Equal(500, json.GetProperty("status").GetInt32());
        Assert.Equal("An unexpected server error occurred.", json.GetProperty("title").GetString());
        Assert.True(json.TryGetProperty("requestId", out _));
        Assert.True(json.TryGetProperty("code", out _));
        Assert.False(json.TryGetProperty("weeklyCoverage", out _));
    }

    private static StrengthPlanPreviewSourceV020 Fixture()
    {
        var today = new DateOnly(2026, 1, 5); const string t = "MC-FB-2D-A";
        var ids = new HashSet<int> { 1, 2 };
        var cells = ids.Select(id => new StrengthExerciseCatalogEntry("fixture", new(id, "review", MovementPattern.SquatPattern,
            new HashSet<ExerciseEquipmentKind> { ExerciseEquipmentKind.Bodyweight }, new HashSet<ActivityExperience> { ActivityExperience.Beginner },
            new HashSet<ActivityDemandTag>(), true, true, new HashSet<ActivityDemandTag>(), new HashSet<ExerciseTimingMethod> { ExerciseTimingMethod.StraightSets },
            1, new HashSet<int>(), InjuryFlag.None, UnilateralDoublesTime: false), [])).ToArray();
        var evidence = new ReadyWorkoutEvidence(new(1, new(Absent), new(Absent), new(Absent), new(Absent), new(Absent), new(Absent)),
            new(today, null, Absent, Absent, null, null, new(Absent), null), ids, ids.ToDictionary(id => id, _ => "review"), new HashSet<string> { t }, []);
        return new(UserGoal.MaintainHealth, Equipment.Bodyweight, InjuryFlag.None, false, cells, new Dictionary<int, int>(), new HashSet<int>(),
            new Dictionary<int, int>(), new HashSet<int>(), ids.ToDictionary(id => id, _ => 3), new Dictionary<int, string>(),
            new Dictionary<string, IReadOnlySet<int>> { [t + "|knee-dominant"] = ids }, new Dictionary<string, string>())
        {
            ReadyEvidence = evidence,
            BirthDate = new(1990, 1, 1),
            CurrentAccountLocalDate = today,
            TemplateVolumeFloors = new Dictionary<string, ReviewedTemplateFloorDto>
            {
                [t] = new(t, 2, 1, new Dictionary<string, int> { ["knee-dominant"] = 2 })
            }
        };
    }
}
