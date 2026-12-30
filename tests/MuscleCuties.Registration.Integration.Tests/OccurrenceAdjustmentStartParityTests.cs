using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using MuscleCuties.Core.Domain.Workout.Planning;
using MuscleCuties.Core.Models.Enums.Users;
using MuscleCuties.Core.Models.Enums.Workout;
using MuscleCuties.Infrastructure.PostgreSql.Account.Deletion;
using MuscleCuties.Infrastructure.PostgreSql.Models.App;
using MuscleCuties.Infrastructure.PostgreSql.Persistence;
using MuscleCuties.Infrastructure.PostgreSql.Workout.Planning;
using MuscleCuties.Infrastructure.PostgreSql.Workout.Session;
using MuscleCuties.Server;
using MuscleCuties.UseCases.Features.Workout.ActiveSession;
using MuscleCuties.UseCases.Features.Workout.Planning;
using MuscleCuties.UseCases.Features.Workout.Planning.Contracts;
using Xunit;
using Xunit.Abstractions;
using static MuscleCuties.Registration.Integration.Tests.ReadyWorkoutReadOnlyTests;

namespace MuscleCuties.Registration.Integration.Tests;

/// <summary>P15 Start parity: one explicit Start freezes the inspected effective occurrence prescription once into both the
/// relational PlannedExerciseSnapshot and the frozen GenerationSessionV2, and refuses a stale or missing stamp with zero writes.</summary>
public sealed class OccurrenceAdjustmentStartParityTests(ITestOutputHelper output)
{
    private const string ReadRoute = "/api/v1/workouts/plan/occurrence-prescriptions";
    private const string AdjustmentsRoute = "/api/v1/workouts/plan/occurrence-adjustments";
    private const string StartRoute = "/api/v1/workouts/sessions/start";
    private const string ReadyStartRoute = "/api/v1/workouts/sessions/ready/start";
    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);

    /// <summary>An accepted plan, with or without a swap she chose before the injury: the start keeps the other exercise and
    /// freezes nothing that loads the injured area, in either copy of the prescription.</summary>
    [PostgresTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_accepted_plan_starts_without_the_exercise_that_loads_the_injured_area(bool swapped)
    {
        var cs = TestPostgresConnection.Require("mc_test_");
        var date = DateOnly.FromDateTime(DateTime.UtcNow);
        await using var app = await StartAsync(cs, writesEnabled: true);
        var seed = await SeedAsync(cs, date);
        try
        {
            using var http = Client(app, seed);
            if (swapped)
            {
                using var apply = await http.PostAsJsonAsync(AdjustmentsRoute, ApplyBody(seed, "injury-swap", RollingAdjustmentKind.SafeSwap));
                Assert.Equal(HttpStatusCode.OK, apply.StatusCode);
            }
            using var injury = await http.PutAsJsonAsync("/api/v1/injuries", new
            {
                id = Guid.NewGuid(), siteFlag = (int)InjuryFlag.LowBack, status = "Acute", since = date, pain = 3, date
            });
            Assert.True(injury.IsSuccessStatusCode, await injury.Content.ReadAsStringAsync());

            var preview = await ReadAsync(http, seed);
            var session = Guid.NewGuid();
            using var started = await http.PostAsJsonAsync(ReadyStartRoute,
                StartBody(seed, "injury-accepted-start", session, preview.Projection.EffectiveStamp));
            Assert.True(started.IsSuccessStatusCode, await started.Content.ReadAsStringAsync());
            var frozen = PlannedPrescriptionSnapshot.Deserialize(
                (await SessionRowAsync(cs, seed.Owner, session))!.PlannedPrescriptionSnapshotJson)!;
            Assert.Equal(20, Assert.Single(frozen.Exercises).ExerciseId);
            Assert.Equal(20, Assert.Single(frozen.GenerationV2!.Exercises).ExerciseId);
        }
        finally
        {
            await app.StopAsync();
            await CleanupAsync(cs, [seed.Owner]);
        }
    }

    [PostgresFact]
    public async Task Preview_start_and_frozen_views_agree_for_all_three_transforms()
    {
        var cs = TestPostgresConnection.Require("mc_test_");
        var date = DateOnly.FromDateTime(DateTime.UtcNow);
        await using var app = await StartAsync(cs, writesEnabled: true);
        var owners = new List<Guid>();
        try
        {
            var witness = await SeedAsync(cs, date);
            owners.Add(witness.Owner);
            using (var witnessHttp = Client(app, witness))
            {
                var witnessBaseline = await ReadAsync(witnessHttp, witness);
                var witnessStamp = witnessBaseline.Projection.EffectiveStamp;
                Assert.Equal(OccurrenceProjectionStatus.Available, witnessBaseline.Projection.Status);

                foreach (var kind in new[]
                             { RollingAdjustmentKind.Shorter, RollingAdjustmentKind.EasierVariation, RollingAdjustmentKind.SafeSwap })
                {
                    var seed = await SeedAsync(cs, date);
                    owners.Add(seed.Owner);
                    using var http = Client(app, seed);
                    var baseline = await ReadAsync(http, seed);
                    Assert.Equal(OccurrenceProjectionStatus.Available, baseline.Projection.Status);
                    Assert.Null(baseline.Projection.ActiveAdjustmentId);
                    var baselineStamp = baseline.Projection.EffectiveStamp;

                    using var applyResponse = await http.PostAsJsonAsync(AdjustmentsRoute, ApplyBody(seed, $"parity-{kind}", kind));
                    Assert.Equal(HttpStatusCode.OK, applyResponse.StatusCode);
                    var applied = (await applyResponse.Content.ReadFromJsonAsync<RollingPlanResolutionResponse>())!;
                    var receipt = Assert.IsType<RollingOccurrenceAdjustmentReceipt>(applied.OccurrenceAdjustment);
                    Assert.Equal("Applied", receipt.Outcome);
                    Assert.Equal(1, receipt.AdjustmentVersion);

                    var preview = await ReadAsync(http, seed);
                    Assert.Equal(OccurrenceProjectionStatus.Available, preview.Projection.Status);
                    Assert.Equal(receipt.AdjustmentId, preview.Projection.ActiveAdjustmentId);
                    Assert.Equal(receipt.EffectiveStamp, preview.Projection.EffectiveStamp);
                    Assert.NotEqual(baselineStamp, preview.Projection.EffectiveStamp);
                    Assert.Equal(1, preview.ActiveAdjustmentVersion);
                    Assert.Equal(Signature(receipt.After), Signature(preview.Projection.Effective));

                    var sessionId = Guid.NewGuid();
                    var startBody = StartBody(seed, $"parity-start-{kind}", sessionId, preview.Projection.EffectiveStamp);
                    using var startResponse = await http.PostAsJsonAsync(ReadyStartRoute, startBody);
                    Assert.Equal(HttpStatusCode.OK, startResponse.StatusCode);
                    var started = (await startResponse.Content.ReadFromJsonAsync<ActiveWorkoutSessionSnapshot>())!;
                    Assert.Equal(sessionId, started.SessionId);
                    Assert.Equal(seed.Day, started.OccurrenceId);
                    Assert.Equal(seed.StableDay, started.PlannedWorkoutDayId);
                    Assert.Equal(preview.Projection.EffectiveStamp, started.PrescriptionStamp);

                    using var reopenedResponse = await http.GetAsync($"/api/v1/workouts/sessions/{sessionId:D}");
                    Assert.Equal(HttpStatusCode.OK, reopenedResponse.StatusCode);
                    var reopened = (await reopenedResponse.Content.ReadFromJsonAsync<ActiveWorkoutSessionSnapshot>())!;
                    Assert.Equal(seed.Day, reopened.OccurrenceId);
                    Assert.Equal(preview.Projection.EffectiveStamp, reopened.PrescriptionStamp);

                    var row = await SessionRowAsync(cs, seed.Owner, sessionId);
                    Assert.NotNull(row);
                    var frozen = PlannedPrescriptionSnapshot.Deserialize(row!.PlannedPrescriptionSnapshotJson)!;
                    Assert.Equal(receipt.AdjustmentId, frozen.OccurrenceAdjustmentId);
                    Assert.Equal(1, frozen.OccurrenceAdjustmentVersion);
                    Assert.Equal(preview.Projection.EffectiveStamp, frozen.OccurrenceStamp);
                    AssertFrozenMatches(frozen, preview.Projection.Effective);
                    if (kind == RollingAdjustmentKind.Shorter)
                    {
                        Assert.Equal(new[] { 2, 1 }, new[] { "hinge-a", "knee-b" }
                            .Select(slot => frozen.Exercises.Single(item => item.PlanningSlotId == slot).Sets));
                        Assert.Equal(new[] { 2, 2 }, new[] { "hinge-a", "knee-b" }
                            .Select(slot => frozen.Exercises.Single(item => item.PlanningSlotId == slot)
                                .TargetRepetitionsInReserve ?? 0));
                    }
                    else if (kind == RollingAdjustmentKind.EasierVariation)
                    {
                        Assert.Equal(new[] { 2, 1 }, new[] { "hinge-a", "knee-b" }
                            .Select(slot => frozen.Exercises.Single(item => item.PlanningSlotId == slot).Sets));
                        Assert.Equal(new[] { 3, 3 }, new[] { "hinge-a", "knee-b" }
                            .Select(slot => frozen.Exercises.Single(item => item.PlanningSlotId == slot)
                                .TargetRepetitionsInReserve ?? 0));
                    }
                    else
                    {
                        var hinge = frozen.Exercises.Single(item => item.PlanningSlotId == "hinge-a");
                        var generationHinge = frozen.GenerationV2!.Exercises.Single(item => item.SlotId == "hinge-a");
                        Assert.Equal(11, hinge.ExerciseId);
                        Assert.Equal(11, generationHinge.ExerciseId);
                        Assert.Equal("Dumbbell RDL", generationHinge.ExerciseName);
                        Assert.DoesNotContain(frozen.Exercises, item => item.ExerciseId == 10);
                        Assert.DoesNotContain(frozen.GenerationV2.Exercises, item => item.ExerciseId == 10);
                    }

                    var frozenJson = row.PlannedPrescriptionSnapshotJson;
                    using var replayResponse = await http.PostAsJsonAsync(ReadyStartRoute, startBody);
                    Assert.Equal(HttpStatusCode.OK, replayResponse.StatusCode);
                    var replayed = (await replayResponse.Content.ReadFromJsonAsync<ActiveWorkoutSessionSnapshot>())!;
                    Assert.Equal(sessionId, replayed.SessionId);
                    Assert.True(replayed.Replayed);
                    Assert.Equal(frozenJson, (await SessionRowAsync(cs, seed.Owner, sessionId))!.PlannedPrescriptionSnapshotJson);
                    Assert.Equal(1, await SessionCountAsync(cs, seed.Owner));
                    output.WriteLine($"{kind}: preview stamp {preview.Projection.EffectiveStamp![..8]} frozen once; frozen views equal");
                }

                // The separate tenant B is unaffected and still freezes its own baseline.
                var witnessAfter = await ReadAsync(witnessHttp, witness);
                Assert.Equal(witnessStamp, witnessAfter.Projection.EffectiveStamp);
                Assert.Null(witnessAfter.Projection.ActiveAdjustmentId);
                Assert.Equal(0L, await AdjustmentCountAsync(cs, witness.Owner));
                var witnessSession = Guid.NewGuid();
                using var witnessStart = await witnessHttp.PostAsJsonAsync(ReadyStartRoute,
                    StartBody(witness, "witness-start", witnessSession, witnessStamp));
                Assert.Equal(HttpStatusCode.OK, witnessStart.StatusCode);
                var witnessFrozen = PlannedPrescriptionSnapshot.Deserialize(
                    (await SessionRowAsync(cs, witness.Owner, witnessSession))!.PlannedPrescriptionSnapshotJson)!;
                Assert.Equal(witnessStamp, witnessFrozen.OccurrenceStamp);
                AssertFrozenMatches(witnessFrozen, witnessAfter.Projection.Effective);
                Assert.Equal(0L, await AdjustmentCountAsync(cs, witness.Owner));
                output.WriteLine($"witness B: stamp {witnessStamp![..8]} unchanged; own baseline frozen");
            }
        }
        finally
        {
            await CleanupAsync(cs, owners);
        }
    }

    [PostgresFact]
    public async Task Old_client_wrong_stamp_and_mismatched_binding_refuse_typed_with_zero_writes()
    {
        var cs = TestPostgresConnection.Require("mc_test_");
        var date = DateOnly.FromDateTime(DateTime.UtcNow);
        await using var app = await StartAsync(cs, writesEnabled: true);
        var owners = new List<Guid>();
        try
        {
            // Old client without an overlay remains compatible on both registered first-Start paths.
            var plain = await SeedAsync(cs, date);
            owners.Add(plain.Owner);
            using (var plainHttp = Client(app, plain))
            {
                var plainBaseline = await ReadAsync(plainHttp, plain);
                var plainSession = Guid.NewGuid();
                using var legacyStart = await plainHttp.PostAsJsonAsync(StartRoute,
                    StartBody(plain, "legacy-no-binding", plainSession, stamp: null, includeBinding: false));
                Assert.Equal(HttpStatusCode.OK, legacyStart.StatusCode);
                var legacySnapshot = (await legacyStart.Content.ReadFromJsonAsync<ActiveWorkoutSessionSnapshot>())!;
                Assert.Equal(plainSession, legacySnapshot.SessionId);
                Assert.Equal(plainBaseline.Projection.EffectiveStamp, legacySnapshot.PrescriptionStamp);
                Assert.Equal(1, await SessionCountAsync(cs, plain.Owner));
            }
            var plainReady = await SeedAsync(cs, date);
            owners.Add(plainReady.Owner);
            using (var plainReadyHttp = Client(app, plainReady))
            {
                var plainBaseline = await ReadAsync(plainReadyHttp, plainReady);
                var plainSession = Guid.NewGuid();
                using var legacyReady = await plainReadyHttp.PostAsJsonAsync(ReadyStartRoute,
                    StartBody(plainReady, "legacy-binding-no-stamp", plainSession, stamp: null));
                Assert.Equal(HttpStatusCode.OK, legacyReady.StatusCode);
                var legacySnapshot = (await legacyReady.Content.ReadFromJsonAsync<ActiveWorkoutSessionSnapshot>())!;
                Assert.Equal(plainSession, legacySnapshot.SessionId);
                Assert.Equal(plainBaseline.Projection.EffectiveStamp, legacySnapshot.PrescriptionStamp);
                Assert.Equal(1, await SessionCountAsync(cs, plainReady.Owner));
            }

            var seed = await SeedAsync(cs, date);
            var second = await SeedAsync(cs, date);
            owners.Add(seed.Owner);
            owners.Add(second.Owner);
            using var http = Client(app, seed);
            var baseline = await ReadAsync(http, seed);
            var baselineStamp = baseline.Projection.EffectiveStamp;
            using var applyResponse = await http.PostAsJsonAsync(AdjustmentsRoute,
                ApplyBody(seed, "guard-apply", RollingAdjustmentKind.EasierVariation));
            Assert.Equal(HttpStatusCode.OK, applyResponse.StatusCode);
            var applied = (await applyResponse.Content.ReadFromJsonAsync<RollingPlanResolutionResponse>())!;
            var receipt = applied.OccurrenceAdjustment!;
            var effectiveStamp = receipt.EffectiveStamp;
            var before = await RowsFingerprintAsync(cs, seed.Owner);

            var rejections = new List<(string Name, string Route, object Body)>();
            foreach (var route in new[] { StartRoute, ReadyStartRoute })
            {
                var suffix = route == StartRoute ? "start" : "ready";
                if (route == StartRoute)
                    rejections.Add(($"no-binding-{suffix}", route,
                        StartBody(seed, $"old-no-binding-{suffix}", Guid.NewGuid(), stamp: null, includeBinding: false)));
                rejections.Add(($"no-stamp-{suffix}", route,
                    StartBody(seed, $"old-no-stamp-{suffix}", Guid.NewGuid(), stamp: null)));
                rejections.Add(($"stale-baseline-{suffix}", route,
                    StartBody(seed, $"stale-baseline-{suffix}", Guid.NewGuid(), baselineStamp)));
                rejections.Add(($"foreign-lineage-{suffix}", route,
                    StartBody(seed, $"foreign-lineage-{suffix}", Guid.NewGuid(), new string('a', 64))));
                rejections.Add(($"wrong-day-binding-{suffix}", route,
                    StartBody(seed, $"wrong-day-{suffix}", Guid.NewGuid(), effectiveStamp, occurrenceId: second.Day)));
                rejections.Add(($"wrong-plan-binding-{suffix}", route,
                    StartBody(seed, $"wrong-plan-{suffix}", Guid.NewGuid(), effectiveStamp, planId: second.Plan)));
                rejections.Add(($"wrong-revision-binding-{suffix}", route,
                    StartBody(seed, $"wrong-revision-{suffix}", Guid.NewGuid(), effectiveStamp,
                        revisionId: Guid.NewGuid())));
            }
            foreach (var (name, route, body) in rejections)
            {
                using var response = await http.PostAsJsonAsync(route, body);
                Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
                var text = await response.Content.ReadAsStringAsync();
                Assert.Contains(WorkoutSessionStartBlockCode.PrescriptionChanged, text);
                output.WriteLine($"{name}: {(int)response.StatusCode} typed refresh");
            }
            Assert.Equal(before, await RowsFingerprintAsync(cs, seed.Owner));
            Assert.Equal(0, await SessionCountAsync(cs, seed.Owner));
            Assert.Equal(1L, await AdjustmentCountAsync(cs, seed.Owner));

            // The exact inspected stamp still starts once on the registered ready path.
            var sessionId = Guid.NewGuid();
            var accepted = StartBody(seed, "exact-stamp-start", sessionId, effectiveStamp);
            using var started = await http.PostAsJsonAsync(ReadyStartRoute, accepted);
            Assert.Equal(HttpStatusCode.OK, started.StatusCode);
            var startedBody = (await started.Content.ReadFromJsonAsync<ActiveWorkoutSessionSnapshot>())!;
            Assert.Equal(sessionId, startedBody.SessionId);
            Assert.Equal(effectiveStamp, startedBody.PrescriptionStamp);
            Assert.Equal(1, await SessionCountAsync(cs, seed.Owner));
            var frozen = PlannedPrescriptionSnapshot.Deserialize(
                (await SessionRowAsync(cs, seed.Owner, sessionId))!.PlannedPrescriptionSnapshotJson)!;
            Assert.Equal(receipt.AdjustmentId, frozen.OccurrenceAdjustmentId);
            Assert.Equal(effectiveStamp, frozen.OccurrenceStamp);
        }
        finally
        {
            await CleanupAsync(cs, owners);
        }
    }

    [PostgresFact]
    public async Task Pain_without_an_area_and_changed_equipment_never_refuse_the_start()
    {
        var cs = TestPostgresConnection.Require("mc_test_");
        var date = DateOnly.FromDateTime(DateTime.UtcNow);
        await using var app = await StartAsync(cs, writesEnabled: true);
        var owners = new List<Guid>();
        try
        {
            var safety = await SeedAsync(cs, date);
            var equipment = await SeedAsync(cs, date);
            owners.Add(safety.Owner);
            owners.Add(equipment.Owner);

            using (var safetyHttp = Client(app, safety))
            {
                var read = await ReadAsync(safetyHttp, safety);
                var dbOptions = new DbContextOptionsBuilder<PostgresDbContext>().UseNpgsql(cs).Options;
                await using (var db = new PostgresDbContext(dbOptions))
                {
                    await SyntheticTenantSession.SetAsync(db, safety.Owner);
                    db.DailyReadinessLogs.Add(new DailyReadinessLogRecord
                    {
                        Id = Guid.NewGuid(), UserId = safety.Owner, Date = date, Pain = 4,
                        PlanningRevision = 1, PlanningTimeZoneId = "UTC",
                        PlanningRecordedAtUtc = DateTime.UtcNow, CreatedAt = DateTime.UtcNow
                    });
                    await db.SaveChangesAsync();
                }
                var session = Guid.NewGuid();
                using var started = await safetyHttp.PostAsJsonAsync(ReadyStartRoute,
                    StartBody(safety, "safety-shift", session, read.Projection.EffectiveStamp));
                Assert.True(started.IsSuccessStatusCode, await started.Content.ReadAsStringAsync());
                AssertFrozenMatches(PlannedPrescriptionSnapshot.Deserialize(
                    (await SessionRowAsync(cs, safety.Owner, session))!.PlannedPrescriptionSnapshotJson)!, read.Projection.Effective);
            }

            using (var equipmentHttp = Client(app, equipment))
            {
                var read = await ReadAsync(equipmentHttp, equipment);
                var dbOptions = new DbContextOptionsBuilder<PostgresDbContext>().UseNpgsql(cs).Options;
                await using (var db = new PostgresDbContext(dbOptions))
                {
                    await SyntheticTenantSession.SetAsync(db, equipment.Owner);
                    var profile = await db.UserProfiles.SingleAsync(row => row.UserId == equipment.Owner);
                    profile.EquipmentLevel = "Bodyweight";
                    await db.SaveChangesAsync();
                }
                var session = Guid.NewGuid();
                using var started = await equipmentHttp.PostAsJsonAsync(ReadyStartRoute,
                    StartBody(equipment, "equipment-shift", session, read.Projection.EffectiveStamp));
                Assert.True(started.IsSuccessStatusCode, await started.Content.ReadAsStringAsync());
                // Nothing in this accepted day fits bodyweight only, so it starts as stored instead of empty.
                AssertFrozenMatches(PlannedPrescriptionSnapshot.Deserialize(
                    (await SessionRowAsync(cs, equipment.Owner, session))!.PlannedPrescriptionSnapshotJson)!, read.Projection.Effective);
            }
        }
        finally
        {
            await CleanupAsync(cs, owners);
        }
    }

    [PostgresFact]
    public async Task Start_serializes_with_apply_and_undo_in_both_orders_and_replays_once()
    {
        var cs = TestPostgresConnection.Require("mc_test_");
        var date = DateOnly.FromDateTime(DateTime.UtcNow);
        await using var app = await StartAsync(cs, writesEnabled: true);
        var owners = new List<Guid>();
        try
        {
            // Apply then Start: the baseline stamp is stale and writes nothing; the effective stamp freezes the edit once.
            var applyFirst = await SeedAsync(cs, date);
            owners.Add(applyFirst.Owner);
            using (var http = Client(app, applyFirst))
            {
                var baseline = await ReadAsync(http, applyFirst);
                using var applyResponse = await http.PostAsJsonAsync(AdjustmentsRoute,
                    ApplyBody(applyFirst, "order-apply-first", RollingAdjustmentKind.EasierVariation));
                Assert.Equal(HttpStatusCode.OK, applyResponse.StatusCode);
                var receipt = (await applyResponse.Content.ReadFromJsonAsync<RollingPlanResolutionResponse>())!.OccurrenceAdjustment!;
                using var staleStart = await http.PostAsJsonAsync(ReadyStartRoute,
                    StartBody(applyFirst, "apply-first-stale", Guid.NewGuid(), baseline.Projection.EffectiveStamp));
                Assert.Equal(HttpStatusCode.Conflict, staleStart.StatusCode);
                Assert.Equal(0, await SessionCountAsync(cs, applyFirst.Owner));

                var sessionId = Guid.NewGuid();
                var body = StartBody(applyFirst, "apply-first-start", sessionId, receipt.EffectiveStamp);
                using var started = await http.PostAsJsonAsync(ReadyStartRoute, body);
                Assert.Equal(HttpStatusCode.OK, started.StatusCode);
                var frozenJson = (await SessionRowAsync(cs, applyFirst.Owner, sessionId))!.PlannedPrescriptionSnapshotJson;
                using var replay = await http.PostAsJsonAsync(ReadyStartRoute, body);
                Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
                Assert.Equal(sessionId, (await replay.Content.ReadFromJsonAsync<ActiveWorkoutSessionSnapshot>())!.SessionId);
                Assert.Equal(frozenJson, (await SessionRowAsync(cs, applyFirst.Owner, sessionId))!.PlannedPrescriptionSnapshotJson);
                Assert.Equal(1, await SessionCountAsync(cs, applyFirst.Owner));
                Assert.Equal(1L, await AdjustmentCountAsync(cs, applyFirst.Owner));

                // An edit after Start cannot rewrite the frozen session or the started row.
                using var lateApply = await http.PostAsJsonAsync(AdjustmentsRoute,
                    ApplyBody(applyFirst, "late-apply", RollingAdjustmentKind.Shorter));
                Assert.Equal(HttpStatusCode.OK, lateApply.StatusCode);
                var late = (await lateApply.Content.ReadFromJsonAsync<RollingPlanResolutionResponse>())!;
                Assert.Equal(RollingPlanResolutionOutcome.Unsolved, late.Outcome);
                Assert.Null(late.OccurrenceAdjustment);
                Assert.Equal(frozenJson, (await SessionRowAsync(cs, applyFirst.Owner, sessionId))!.PlannedPrescriptionSnapshotJson);
                Assert.Equal(1L, await AdjustmentCountAsync(cs, applyFirst.Owner));
                output.WriteLine("order apply->start: stale refused, edit frozen once, late apply refused");
            }

            // Start then Apply: the baseline starts once; Apply after Start is refused and freezes nothing new.
            var startFirst = await SeedAsync(cs, date);
            owners.Add(startFirst.Owner);
            using (var http = Client(app, startFirst))
            {
                var baseline = await ReadAsync(http, startFirst);
                var sessionId = Guid.NewGuid();
                var body = StartBody(startFirst, "start-first", sessionId, baseline.Projection.EffectiveStamp);
                using var started = await http.PostAsJsonAsync(ReadyStartRoute, body);
                Assert.Equal(HttpStatusCode.OK, started.StatusCode);
                var frozenJson = (await SessionRowAsync(cs, startFirst.Owner, sessionId))!.PlannedPrescriptionSnapshotJson;
                using var lateApply = await http.PostAsJsonAsync(AdjustmentsRoute,
                    ApplyBody(startFirst, "start-first-apply", RollingAdjustmentKind.EasierVariation));
                Assert.Equal(HttpStatusCode.OK, lateApply.StatusCode);
                var late = (await lateApply.Content.ReadFromJsonAsync<RollingPlanResolutionResponse>())!;
                Assert.Equal(RollingPlanResolutionOutcome.Unsolved, late.Outcome);
                Assert.Equal(RollingPlanReason.OccurrenceNotMovable, Assert.Single(late.ReasonCodes));
                Assert.Equal(0L, await AdjustmentCountAsync(cs, startFirst.Owner));
                Assert.Equal(frozenJson, (await SessionRowAsync(cs, startFirst.Owner, sessionId))!.PlannedPrescriptionSnapshotJson);
                using var replay = await http.PostAsJsonAsync(ReadyStartRoute, body);
                Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
                Assert.Equal(sessionId, (await replay.Content.ReadFromJsonAsync<ActiveWorkoutSessionSnapshot>())!.SessionId);
                Assert.Equal(1, await SessionCountAsync(cs, startFirst.Owner));
                output.WriteLine("order start->apply: one session, apply refused, replay same session");
            }

            // Undo then Start: the active stamp is stale after Undo; the baseline stamp starts once without restoring the edit.
            var undoFirst = await SeedAsync(cs, date);
            owners.Add(undoFirst.Owner);
            using (var http = Client(app, undoFirst))
            {
                var baseline = await ReadAsync(http, undoFirst);
                using var applyResponse = await http.PostAsJsonAsync(AdjustmentsRoute,
                    ApplyBody(undoFirst, "undo-first-apply", RollingAdjustmentKind.EasierVariation));
                var receipt = (await applyResponse.Content.ReadFromJsonAsync<RollingPlanResolutionResponse>())!.OccurrenceAdjustment!;
                using var undoResponse = await http.PostAsJsonAsync(AdjustmentsRoute,
                    UndoBody(undoFirst, receipt.AdjustmentId, receipt.AdjustmentVersion, "undo-first-undo"));
                Assert.Equal(HttpStatusCode.OK, undoResponse.StatusCode);
                var undone = (await undoResponse.Content.ReadFromJsonAsync<RollingPlanResolutionResponse>())!.OccurrenceAdjustment!;
                Assert.Equal("Undone", undone.Outcome);
                var restored = await ReadAsync(http, undoFirst);
                Assert.Equal(baseline.Projection.EffectiveStamp, restored.Projection.EffectiveStamp);
                using var staleStart = await http.PostAsJsonAsync(ReadyStartRoute,
                    StartBody(undoFirst, "undo-first-stale", Guid.NewGuid(), receipt.EffectiveStamp));
                Assert.Equal(HttpStatusCode.Conflict, staleStart.StatusCode);
                Assert.Equal(0, await SessionCountAsync(cs, undoFirst.Owner));
                var sessionId = Guid.NewGuid();
                using var started = await http.PostAsJsonAsync(ReadyStartRoute,
                    StartBody(undoFirst, "undo-first-start", sessionId, baseline.Projection.EffectiveStamp));
                Assert.Equal(HttpStatusCode.OK, started.StatusCode);
                var frozen = PlannedPrescriptionSnapshot.Deserialize(
                    (await SessionRowAsync(cs, undoFirst.Owner, sessionId))!.PlannedPrescriptionSnapshotJson)!;
                Assert.Null(frozen.OccurrenceAdjustmentId);
                Assert.Equal(baseline.Projection.EffectiveStamp, frozen.OccurrenceStamp);
                AssertFrozenMatches(frozen, baseline.Projection.Effective);
                Assert.Equal(1, await SessionCountAsync(cs, undoFirst.Owner));
                output.WriteLine("order undo->start: active stamp refused, baseline frozen once");
            }

            // Start then Undo: Undo after Start is refused and leaves the active row and frozen views untouched.
            var startUndo = await SeedAsync(cs, date);
            owners.Add(startUndo.Owner);
            using (var http = Client(app, startUndo))
            {
                using var applyResponse = await http.PostAsJsonAsync(AdjustmentsRoute,
                    ApplyBody(startUndo, "start-undo-apply", RollingAdjustmentKind.EasierVariation));
                var receipt = (await applyResponse.Content.ReadFromJsonAsync<RollingPlanResolutionResponse>())!.OccurrenceAdjustment!;
                var sessionId = Guid.NewGuid();
                using var started = await http.PostAsJsonAsync(ReadyStartRoute,
                    StartBody(startUndo, "start-undo-start", sessionId, receipt.EffectiveStamp));
                Assert.Equal(HttpStatusCode.OK, started.StatusCode);
                var frozenJson = (await SessionRowAsync(cs, startUndo.Owner, sessionId))!.PlannedPrescriptionSnapshotJson;
                using var undoResponse = await http.PostAsJsonAsync(AdjustmentsRoute,
                    UndoBody(startUndo, receipt.AdjustmentId, receipt.AdjustmentVersion, "start-undo-undo"));
                Assert.Equal(HttpStatusCode.OK, undoResponse.StatusCode);
                var body = (await undoResponse.Content.ReadFromJsonAsync<RollingPlanResolutionResponse>())!;
                Assert.Equal(RollingPlanResolutionOutcome.Unsolved, body.Outcome);
                Assert.Equal(RollingPlanReason.OccurrenceNotMovable, Assert.Single(body.ReasonCodes));
                Assert.Equal(frozenJson, (await SessionRowAsync(cs, startUndo.Owner, sessionId))!.PlannedPrescriptionSnapshotJson);
                Assert.Equal("Active", await AdjustmentStatusAsync(cs, startUndo.Owner));
                Assert.Equal(1, await SessionCountAsync(cs, startUndo.Owner));
                output.WriteLine("order start->undo: active row stays, undo refused, frozen views untouched");
            }

            // Concurrent Start vs Apply: serialized by the account lock; exactly one winner and one new session at most.
            for (var round = 0; round < 2; round++)
            {
                var race = await SeedAsync(cs, date);
                owners.Add(race.Owner);
                using var http = Client(app, race);
                var baseline = await ReadAsync(http, race);
                var sessionId = Guid.NewGuid();
                var startTask = http.PostAsJsonAsync(ReadyStartRoute,
                    StartBody(race, $"race-apply-start-{round}", sessionId, baseline.Projection.EffectiveStamp));
                var applyTask = http.PostAsJsonAsync(AdjustmentsRoute,
                    ApplyBody(race, $"race-apply-{round}", RollingAdjustmentKind.EasierVariation));
                await Task.WhenAll(startTask, applyTask);
                using var startResponse = startTask.Result;
                using var applyResponse = applyTask.Result;
                var startBody = startResponse.IsSuccessStatusCode
                    ? await startResponse.Content.ReadFromJsonAsync<ActiveWorkoutSessionSnapshot>()
                    : null;
                var applyBody = await applyResponse.Content.ReadFromJsonAsync<RollingPlanResolutionResponse>();
                Assert.Equal(HttpStatusCode.OK, applyResponse.StatusCode);
                if (startBody is not null)
                {
                    Assert.Equal(1, await SessionCountAsync(cs, race.Owner));
                    Assert.Equal(0L, await AdjustmentCountAsync(cs, race.Owner));
                    Assert.Null(applyBody!.OccurrenceAdjustment);
                    Assert.Equal(RollingPlanResolutionOutcome.Unsolved, applyBody.Outcome);
                    var frozen = PlannedPrescriptionSnapshot.Deserialize(
                        (await SessionRowAsync(cs, race.Owner, sessionId))!.PlannedPrescriptionSnapshotJson)!;
                    Assert.Equal(baseline.Projection.EffectiveStamp, frozen.OccurrenceStamp);
                }
                else
                {
                    Assert.Equal(HttpStatusCode.Conflict, startResponse.StatusCode);
                    Assert.Equal(0, await SessionCountAsync(cs, race.Owner));
                    Assert.Equal(1L, await AdjustmentCountAsync(cs, race.Owner));
                    Assert.Equal("Active", await AdjustmentStatusAsync(cs, race.Owner));
                    var appliedReceipt = Assert.IsType<RollingOccurrenceAdjustmentReceipt>(applyBody!.OccurrenceAdjustment);
                    Assert.Equal("Applied", appliedReceipt.Outcome);
                    var effective = (await ReadAsync(http, race)).Projection;
                    Assert.Equal(appliedReceipt.EffectiveStamp, effective.EffectiveStamp);
                    using var retry = await http.PostAsJsonAsync(ReadyStartRoute,
                        StartBody(race, $"race-apply-retry-{round}", Guid.NewGuid(), effective.EffectiveStamp));
                    Assert.Equal(HttpStatusCode.OK, retry.StatusCode);
                    var retriedSession = (await retry.Content.ReadFromJsonAsync<ActiveWorkoutSessionSnapshot>())!.SessionId;
                    Assert.Equal(1, await SessionCountAsync(cs, race.Owner));
                    var winning = PlannedPrescriptionSnapshot.Deserialize(
                        (await SessionRowAsync(cs, race.Owner, retriedSession))!.PlannedPrescriptionSnapshotJson)!;
                    Assert.Equal(effective.EffectiveStamp, winning.OccurrenceStamp);
                    AssertFrozenMatches(winning, effective.Effective);
                }
                output.WriteLine($"race start/apply round {round}: {(startBody is not null ? "start won" : "apply won")}");
            }

            // Concurrent Start vs Undo: Start freezes the active edit or Undo wins and Start must refresh to the baseline stamp.
            for (var round = 0; round < 2; round++)
            {
                var race = await SeedAsync(cs, date);
                owners.Add(race.Owner);
                using var http = Client(app, race);
                var baseline = await ReadAsync(http, race);
                using var applyResponse = await http.PostAsJsonAsync(AdjustmentsRoute,
                    ApplyBody(race, $"race-undo-apply-{round}", RollingAdjustmentKind.EasierVariation));
                var receipt = (await applyResponse.Content.ReadFromJsonAsync<RollingPlanResolutionResponse>())!.OccurrenceAdjustment!;
                var sessionId = Guid.NewGuid();
                var startTask = http.PostAsJsonAsync(ReadyStartRoute,
                    StartBody(race, $"race-undo-start-{round}", sessionId, receipt.EffectiveStamp));
                var undoTask = http.PostAsJsonAsync(AdjustmentsRoute,
                    UndoBody(race, receipt.AdjustmentId, receipt.AdjustmentVersion, $"race-undo-{round}"));
                await Task.WhenAll(startTask, undoTask);
                using var startResponse = startTask.Result;
                using var undoResponse = undoTask.Result;
                var startBody = startResponse.IsSuccessStatusCode
                    ? await startResponse.Content.ReadFromJsonAsync<ActiveWorkoutSessionSnapshot>()
                    : null;
                var undoBody = await undoResponse.Content.ReadFromJsonAsync<RollingPlanResolutionResponse>();
                if (startBody is not null)
                {
                    Assert.Equal(1, await SessionCountAsync(cs, race.Owner));
                    Assert.Equal("Active", await AdjustmentStatusAsync(cs, race.Owner));
                    Assert.Equal(RollingPlanResolutionOutcome.Unsolved, undoBody!.Outcome);
                    var frozen = PlannedPrescriptionSnapshot.Deserialize(
                        (await SessionRowAsync(cs, race.Owner, sessionId))!.PlannedPrescriptionSnapshotJson)!;
                    Assert.Equal(receipt.EffectiveStamp, frozen.OccurrenceStamp);
                    AssertFrozenMatches(frozen, (await ReadAsync(http, race)).Projection.Effective);
                }
                else
                {
                    Assert.Equal(HttpStatusCode.Conflict, startResponse.StatusCode);
                    Assert.Equal(0, await SessionCountAsync(cs, race.Owner));
                    Assert.Equal("Undone", await AdjustmentStatusAsync(cs, race.Owner));
                    Assert.Equal("Undone", undoBody!.OccurrenceAdjustment!.Outcome);
                    using var retry = await http.PostAsJsonAsync(ReadyStartRoute,
                        StartBody(race, $"race-undo-retry-{round}", Guid.NewGuid(), baseline.Projection.EffectiveStamp));
                    Assert.Equal(HttpStatusCode.OK, retry.StatusCode);
                    var started = (await retry.Content.ReadFromJsonAsync<ActiveWorkoutSessionSnapshot>())!;
                    var frozen = PlannedPrescriptionSnapshot.Deserialize(
                        (await SessionRowAsync(cs, race.Owner, started.SessionId))!.PlannedPrescriptionSnapshotJson)!;
                    Assert.Equal(baseline.Projection.EffectiveStamp, frozen.OccurrenceStamp);
                    Assert.Null(frozen.OccurrenceAdjustmentId);
                    Assert.Equal(1, await SessionCountAsync(cs, race.Owner));
                }
                output.WriteLine($"race start/undo round {round}: {(startBody is not null ? "start won" : "undo won")}");
            }
        }
        finally
        {
            await CleanupAsync(cs, owners);
        }
    }

    [PostgresFact]
    public async Task Replays_after_complete_or_cancel_never_rewrite_the_frozen_session()
    {
        var cs = TestPostgresConnection.Require("mc_test_");
        var date = DateOnly.FromDateTime(DateTime.UtcNow);
        await using var app = await StartAsync(cs, writesEnabled: true);
        var owners = new List<Guid>();
        try
        {
            var canceled = await SeedAsync(cs, date);
            owners.Add(canceled.Owner);
            using (var http = Client(app, canceled))
            {
                using var applyResponse = await http.PostAsJsonAsync(AdjustmentsRoute,
                    ApplyBody(canceled, "cancel-apply", RollingAdjustmentKind.EasierVariation));
                var receipt = (await applyResponse.Content.ReadFromJsonAsync<RollingPlanResolutionResponse>())!.OccurrenceAdjustment!;
                var sessionId = Guid.NewGuid();
                var body = StartBody(canceled, "cancel-start", sessionId, receipt.EffectiveStamp);
                using var started = await http.PostAsJsonAsync(ReadyStartRoute, body);
                Assert.Equal(HttpStatusCode.OK, started.StatusCode);
                var frozenJson = (await SessionRowAsync(cs, canceled.Owner, sessionId))!.PlannedPrescriptionSnapshotJson;
                using var cancel = await http.PostAsJsonAsync($"/api/v1/workouts/sessions/{sessionId:D}/cancel",
                    new { idempotencyKey = "cancel-after-start" });
                Assert.Equal(HttpStatusCode.OK, cancel.StatusCode);
                using var replay = await http.PostAsJsonAsync(ReadyStartRoute, body);
                Assert.Equal(HttpStatusCode.Conflict, replay.StatusCode);
                Assert.Contains(WorkoutSessionStartBlockCode.SessionNotActive, await replay.Content.ReadAsStringAsync());
                Assert.Equal(frozenJson, (await SessionRowAsync(cs, canceled.Owner, sessionId))!.PlannedPrescriptionSnapshotJson);
                Assert.Equal(1, await SessionCountAsync(cs, canceled.Owner));
                Assert.Equal("Active", await AdjustmentStatusAsync(cs, canceled.Owner));
            }

            var completed = await SeedAsync(cs, date);
            owners.Add(completed.Owner);
            using (var http = Client(app, completed))
            {
                var baseline = await ReadAsync(http, completed);
                var sessionId = Guid.NewGuid();
                var body = StartBody(completed, "complete-start", sessionId, baseline.Projection.EffectiveStamp);
                using var started = await http.PostAsJsonAsync(ReadyStartRoute, body);
                Assert.Equal(HttpStatusCode.OK, started.StatusCode);
                var frozenJson = (await SessionRowAsync(cs, completed.Owner, sessionId))!.PlannedPrescriptionSnapshotJson;
                var options = new DbContextOptionsBuilder<PostgresDbContext>().UseNpgsql(cs).Options;
                await using (var db = new PostgresDbContext(options))
                {
                    await SyntheticTenantSession.SetAsync(db, completed.Owner);
                    await db.WorkoutSessionLogs.Where(row => row.UserId == completed.Owner && row.Id == sessionId)
                        .ExecuteUpdateAsync(set => set.SetProperty(row => row.CompletedAt, DateTime.UtcNow));
                }
                using var replay = await http.PostAsJsonAsync(ReadyStartRoute, body);
                Assert.Equal(HttpStatusCode.Conflict, replay.StatusCode);
                Assert.Contains(WorkoutSessionStartBlockCode.SessionNotActive, await replay.Content.ReadAsStringAsync());
                Assert.Equal(frozenJson, (await SessionRowAsync(cs, completed.Owner, sessionId))!.PlannedPrescriptionSnapshotJson);
                Assert.Equal(1, await SessionCountAsync(cs, completed.Owner));
            }
        }
        finally
        {
            await CleanupAsync(cs, owners);
        }
    }

    private static string Signature(IEnumerable<OccurrencePrescriptionSlot> slots) =>
        string.Join('|', slots.Select(slot => string.Join(',', slot.PlanningSessionIndex, slot.SlotId, slot.ExerciseId,
            slot.WarmupSets, slot.WorkingSets, slot.MinReps, slot.MaxReps, slot.TargetRir, slot.RestSeconds, slot.LoadKg,
            slot.LoadStatus, slot.Unilateral, slot.DurationSeconds)));

    private static void AssertFrozenMatches(PlannedPrescriptionSnapshot frozen, IReadOnlyList<OccurrencePrescriptionSlot> effective)
    {
        Assert.NotNull(frozen.GenerationV2);
        Assert.Equal(effective.Count, frozen.Exercises.Count);
        Assert.Equal(effective.Count, frozen.GenerationV2!.Exercises.Count);
        foreach (var slot in effective)
        {
            var exercise = frozen.Exercises.Single(item => item.PlanningSlotId == slot.SlotId);
            var generation = frozen.GenerationV2.Exercises.Single(item => item.SlotId == slot.SlotId);
            Assert.Equal(slot.ExerciseId, exercise.ExerciseId);
            Assert.Equal(slot.WorkingSets, exercise.Sets);
            Assert.Equal(slot.TargetRir, exercise.TargetRepetitionsInReserve);
            Assert.Equal(slot.MinReps, exercise.MinRepetitions);
            Assert.Equal(slot.MaxReps, exercise.MaxRepetitions);
            Assert.Equal(slot.RestSeconds, exercise.RestSeconds);
            Assert.Equal(slot.WarmupSets, exercise.WarmUpSets);
            Assert.Equal(slot.Unilateral, exercise.IsUnilateral);
            Assert.Equal(slot.LoadStatus, exercise.LoadStatus);
            Assert.Equal(slot.LoadKg, exercise.PrescribedLoadKg);
            Assert.Equal(slot.DurationSeconds, exercise.DurationSeconds);
            Assert.Equal(slot.ExerciseId, generation.ExerciseId);
            Assert.Equal(slot.WorkingSets, generation.WorkingSets);
            Assert.Equal(slot.TargetRir, (int?)generation.TargetRir);
            Assert.Equal(slot.MinReps, generation.MinRepetitions);
            Assert.Equal(slot.MaxReps, generation.MaxRepetitions);
            Assert.Equal(slot.RestSeconds, generation.RestSeconds);
            Assert.Equal(slot.WarmupSets, generation.WarmUpSets);
            Assert.Equal(slot.Unilateral, generation.IsUnilateral);
            Assert.Equal(slot.LoadStatus, generation.LoadStatus);
            Assert.Equal(slot.LoadKg, generation.PrescribedLoadKg);
            Assert.Equal(exercise.ExerciseId, generation.ExerciseId);
            Assert.Equal(exercise.Sets, generation.WorkingSets);
            Assert.Equal(exercise.TargetRepetitionsInReserve, (int?)generation.TargetRir);
            Assert.Equal(exercise.MinRepetitions, generation.MinRepetitions);
            Assert.Equal(exercise.MaxRepetitions, generation.MaxRepetitions);
            Assert.Equal(exercise.RestSeconds, generation.RestSeconds);
            Assert.Equal(exercise.WarmUpSets, generation.WarmUpSets);
            Assert.Equal(exercise.IsUnilateral, generation.IsUnilateral);
            Assert.Equal(exercise.LoadStatus, generation.LoadStatus);
            Assert.Equal(exercise.PrescribedLoadKg, generation.PrescribedLoadKg);
        }
    }

    private static async Task<WebApplication> StartAsync(string connection, bool writesEnabled)
    {
        var builder = Builder(connection);
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["WorkoutPlanning:OccurrenceAdjustmentWritesEnabled"] = writesEnabled ? "true" : "false"
        });
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        var app = ApiApplication.Build(builder, services =>
        {
            services.AddDataProtection().UseEphemeralDataProtectionProvider();
        });
        await app.StartAsync();
        return app;
    }

    private static HttpClient Client(WebApplication app, Seed seed)
    {
        var client = new HttpClient { BaseAddress = new Uri(Assert.Single(app.Urls)) };
        client.DefaultRequestHeaders.Authorization = Bearer(seed.Owner, seed.Family);
        return client;
    }

    private static async Task<OccurrencePrescriptionReadResponse> ReadAsync(HttpClient http, Seed seed)
    {
        using var response = await http.PostAsJsonAsync(ReadRoute, new
        {
            dayId = seed.Day, planId = seed.Plan, revisionId = seed.Revision
        });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<OccurrencePrescriptionReadResponse>())!;
    }

    private static object ApplyBody(Seed seed, string key, string kind) => new
    {
        localDate = seed.Date.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
        idempotencyKey = key,
        contractVersion = 1,
        occurrenceAdjustment = new
        {
            apply = new
            {
                dayId = seed.Day, planId = seed.Plan, revisionId = seed.Revision,
                adjustmentKind = kind,
                targetDurationSeconds = kind == RollingAdjustmentKind.Shorter ? 700 : (int?)null,
                planningSessionIndex = kind == RollingAdjustmentKind.SafeSwap ? 0 : (int?)null,
                slotId = kind == RollingAdjustmentKind.SafeSwap ? "hinge-a" : null,
                swapExerciseId = kind == RollingAdjustmentKind.SafeSwap ? 11 : (int?)null
            }
        }
    };

    private static object UndoBody(Seed seed, Guid adjustmentId, long expectedVersion, string key) => new
    {
        localDate = seed.Date.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
        idempotencyKey = key,
        contractVersion = 1,
        occurrenceAdjustment = new
        {
            undo = new
            {
                dayId = seed.Day, planId = seed.Plan, revisionId = seed.Revision,
                adjustmentId, expectedVersion
            }
        }
    };

    private static object StartBody(Seed seed, string key, Guid sessionId, string? stamp,
        bool includeBinding = true, Guid? occurrenceId = null, Guid? planId = null, Guid? revisionId = null) => new
    {
        idempotencyKey = key,
        sessionId,
        workoutName = "Synthetic parity day",
        startedAtUtc = DateTime.UtcNow,
        plannedWorkoutDayId = seed.StableDay,
        readyBinding = includeBinding
            ? new
            {
                planId = planId ?? seed.Plan, revisionId = revisionId ?? seed.Revision, version = 1,
                occurrenceId = occurrenceId ?? seed.Day, inspectedStamp = stamp
            }
            : null
    };

    private static async Task<Seed> SeedAsync(string connection, DateOnly date)
    {
        var options = new DbContextOptionsBuilder<PostgresDbContext>().UseNpgsql(connection).Options;
        await using var db = new PostgresDbContext(options);
        var owner = Guid.NewGuid();
        var plan = Guid.NewGuid();
        var revision = Guid.NewGuid();
        var proposal = Guid.NewGuid();
        var family = Guid.NewGuid();
        var dayId = Guid.NewGuid();
        var now = DateTime.UtcNow;
        await SyntheticTenantSession.SetAsync(db, owner);
        db.Users.Add(new UserRecord
        {
            Id = owner, Email = $"parity-{owner:N}@example.invalid", Username = $"par_{owner:N}"[..20],
            CredentialType = "Password", PasswordHash = "synthetic", CreatedAt = now, UpdatedAt = now,
            IsOnboardingComplete = true
        });
        db.UserProfiles.Add(new UserProfileRecord
        {
            Id = Guid.NewGuid(), UserId = owner, Name = "Synthetic parity", DateOfBirth = new DateOnly(1990, 1, 1),
            Height = 170m, Weight = 65m, Goal = "Strength", EquipmentLevel = "FullGym",
            TrainingExperienceLevel = nameof(TrainingExperienceLevel.Advanced), UpdatedAt = now
        });
        db.WorkoutAccountPlanningStates.Add(new WorkoutAccountPlanningStateRecord
        {
            Id = Guid.NewGuid(), UserId = owner, TimeZoneId = "UTC", TimeZoneVersion = 1, AnswerVersion = 1,
            BaselineExperience = TrainingExperienceLevel.Advanced, EffectiveExperience = TrainingExperienceLevel.Advanced,
            AnswersJson = """{"version":1,"activityEligibilityEvidence":[]}"""
        });
        db.RefreshSessions.Add(new RefreshSessionRecord
        {
            Id = Guid.NewGuid(), UserId = owner, FamilyId = family, TokenHash = Guid.NewGuid().ToString("N"),
            CreatedAtUtc = now, ExpiresAtUtc = now.AddHours(1)
        });
        db.WorkoutPlans.Add(new WorkoutPlanRecord
        {
            Id = plan, UserId = owner, Name = "Synthetic parity plan", IsActive = true, CreatedAt = now
        });
        db.WorkoutPlanProposalsV02.Add(new WorkoutPlanProposalV02Record
        {
            Id = proposal, UserId = owner, PlanId = plan, Status = "Accepted", CreatedAtUtc = now, DecidedAtUtc = now,
            AcceptedRevisionId = revision, TrainingPolicyVersion = "2.0.0", RulesetVersion = "fixture"
        });
        var generation = new GenerationPlanV2("Feasible", "2.0.0", "MC-PLANNING-INPUT-1", "MC-CATALOG-V2.0", 1,
            "synthetic-parity", [], [], [])
        {
            Sessions =
            [
                new GenerationSessionV2(0, date.DayOfWeek, date, (int)WorkoutActivityType.GeneralStrength, 5, 30m,
                [
                    new GenerationExerciseV2(0, 10, "Deficit RDL", 0, 3, 8, 8, 2, 150, "NotPrescribed", null, null,
                        false, "Synthetic") { SlotId = "hinge-a" },
                    new GenerationExerciseV2(1, 20, "Leg Press", 0, 2, 12, 12, 2, 90, "NotPrescribed", null, null,
                        false, "Synthetic") { SlotId = "knee-b" }
                ])
            ]
        };
        db.WorkoutPlanRevisionsV02.Add(new WorkoutPlanRevisionV02Record
        {
            Id = revision, UserId = owner, PlanId = plan, RevisionNumber = 1, SourceProposalId = proposal,
            RulesetVersion = "fixture", TrainingPolicyVersion = "2.0.0",
            PlanJson = JsonSerializer.Serialize(new { proposal = new { generationV2 = generation } }, WebJson),
            InputSnapshotJson = "{}", AcceptedAtUtc = now
        });
        db.WorkoutDays.Add(new WorkoutDayRecord
        {
            Id = dayId, UserId = owner, WorkoutPlanId = plan, DayOfWeek = (int)date.DayOfWeek, WorkoutType = "Strength",
            Name = "Synthetic parity day", Date = date, DayOrder = 1, WeekIndex = 0,
            ActivityTypeId = (int)WorkoutActivityType.GeneralStrength, PlannedMainDurationMinutes = 30
        });
        db.WorkoutDayExercises.AddRange(
            new WorkoutDayExerciseRecord
            {
                Id = Guid.NewGuid(), UserId = owner, WorkoutDayId = dayId, ExerciseId = 10,
                PlanningTemplateId = "MC-V2", PlanningSlotId = "hinge-a", PlanningSessionIndex = 0, Sets = 3, Reps = 8,
                TargetRepetitionsInReserve = 2, IsOptional = false, IsRemovedByReadiness = false
            },
            new WorkoutDayExerciseRecord
            {
                Id = Guid.NewGuid(), UserId = owner, WorkoutDayId = dayId, ExerciseId = 20,
                PlanningTemplateId = "MC-V2", PlanningSlotId = "knee-b", PlanningSessionIndex = 0, Sets = 2, Reps = 12,
                TargetRepetitionsInReserve = 2, IsOptional = false, IsRemovedByReadiness = false
            });
        await db.SaveChangesAsync();
        return new Seed(owner, plan, revision, dayId, family, date,
            PostgresWorkoutPlanAndSessionStore.ToStableWorkoutIntId(dayId));
    }

    private static async Task<WorkoutSessionLogRecord?> SessionRowAsync(string connection, Guid owner, Guid sessionId)
    {
        var options = new DbContextOptionsBuilder<PostgresDbContext>().UseNpgsql(connection).Options;
        await using var db = new PostgresDbContext(options);
        await SyntheticTenantSession.SetAsync(db, owner);
        return await db.WorkoutSessionLogs.AsNoTracking()
            .SingleOrDefaultAsync(row => row.UserId == owner && row.Id == sessionId);
    }

    private static async Task<long> SessionCountAsync(string connection, Guid owner)
    {
        var options = new DbContextOptionsBuilder<PostgresDbContext>().UseNpgsql(connection).Options;
        await using var db = new PostgresDbContext(options);
        await SyntheticTenantSession.SetAsync(db, owner);
        return await db.WorkoutSessionLogs.AsNoTracking().CountAsync(row => row.UserId == owner);
    }

    private static async Task<long> AdjustmentCountAsync(string connection, Guid owner)
    {
        var options = new DbContextOptionsBuilder<PostgresDbContext>().UseNpgsql(connection).Options;
        await using var db = new PostgresDbContext(options);
        await SyntheticTenantSession.SetAsync(db, owner);
        return await db.OccurrencePrescriptionAdjustments.AsNoTracking().CountAsync(row => row.UserId == owner);
    }

    private static async Task<string?> AdjustmentStatusAsync(string connection, Guid owner)
    {
        var options = new DbContextOptionsBuilder<PostgresDbContext>().UseNpgsql(connection).Options;
        await using var db = new PostgresDbContext(options);
        await SyntheticTenantSession.SetAsync(db, owner);
        return await db.OccurrencePrescriptionAdjustments.AsNoTracking()
            .Where(row => row.UserId == owner).Select(row => row.Status).SingleOrDefaultAsync();
    }

    private static async Task<string[]> RowsFingerprintAsync(string connection, Guid owner)
    {
        var options = new DbContextOptionsBuilder<PostgresDbContext>().UseNpgsql(connection).Options;
        await using var db = new PostgresDbContext(options);
        await SyntheticTenantSession.SetAsync(db, owner);
        return
        [
            $"plans={await db.WorkoutPlans.AsNoTracking().CountAsync(row => row.UserId == owner)}",
            $"days={await db.WorkoutDays.AsNoTracking().CountAsync(row => row.UserId == owner)}",
            $"exercises={await db.WorkoutDayExercises.AsNoTracking().CountAsync(row => row.UserId == owner)}",
            $"revisions={await db.WorkoutPlanRevisionsV02.AsNoTracking().CountAsync(row => row.UserId == owner)}",
            $"snapshots={await db.WorkoutPlanSnapshots.AsNoTracking().CountAsync(row => row.UserId == owner)}",
            $"receipts={await db.WorkoutPlanResolveCommands.AsNoTracking().CountAsync(row => row.UserId == owner)}",
            $"adjustments={await db.OccurrencePrescriptionAdjustments.AsNoTracking().CountAsync(row => row.UserId == owner)}",
            $"sessions={await db.WorkoutSessionLogs.AsNoTracking().CountAsync(row => row.UserId == owner)}",
            $"logs={await db.WorkoutLogs.AsNoTracking().CountAsync(row => row.UserId == owner)}",
            $"commands={await db.CommandIdempotencyRecords.AsNoTracking().CountAsync(row => row.UserId == owner)}"
        ];
    }

    private static async Task CleanupAsync(string connection, IEnumerable<Guid> owners)
    {
        var options = new DbContextOptionsBuilder<PostgresDbContext>().UseNpgsql(connection).Options;
        await using var db = new PostgresDbContext(options);
        foreach (var owner in owners.Distinct())
        {
            db.ChangeTracker.Clear();
            await new PostgresAccountPurgeStore(db, TimeProvider.System).PurgeAccountDataAsync(owner);
        }
    }

    private sealed record Seed(Guid Owner, Guid Plan, Guid Revision, Guid Day, Guid Family, DateOnly Date, int StableDay);
}
