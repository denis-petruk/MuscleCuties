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
using MuscleCuties.Core.Models.Enums.Workout;
using MuscleCuties.Infrastructure.PostgreSql.Models.App;
using MuscleCuties.Infrastructure.PostgreSql.Persistence;
using MuscleCuties.Infrastructure.PostgreSql.Workout.Session;
using MuscleCuties.Server;
using MuscleCuties.UseCases.Features.Workout.Planning;
using MuscleCuties.UseCases.Features.Workout.Planning.Contracts;
using MuscleCuties.UseCases.Features.Workout.Session.Contracts;
using Xunit;
using Xunit.Abstractions;
using static MuscleCuties.Registration.Integration.Tests.ReadyWorkoutReadOnlyTests;

namespace MuscleCuties.Registration.Integration.Tests;

/// <summary>Applies and undoes one reviewed occurrence over the real authenticated loopback API and migrated
/// PostgreSQL fixture, checking exact row diffs, receipt-first replay and zero writes on every refusal.</summary>
public sealed class OccurrenceAdjustmentCommandTests(ITestOutputHelper output)
{
    private const string AdjustmentsRoute = "/api/v1/workouts/plan/occurrence-adjustments";
    private const string ReadRoute = "/api/v1/workouts/plan/occurrence-prescriptions";
    private const string ReceiptTrigger = "mc_test_occ_adj_receipt_guard";

    [PostgresFact]
    public async Task WritesOffRejectsNewMutationsAndWritesNoRowsWhileReadsStayAccurate()
    {
        var cs = TestPostgresConnection.Require("mc_test_");
        await using var db = new PostgresDbContext(new DbContextOptionsBuilder<PostgresDbContext>().UseNpgsql(cs).Options);
        var owner = Guid.NewGuid();
        var day = DateOnly.FromDateTime(DateTime.UtcNow);
        await using var app = await StartAsync(cs, writesEnabled: false);
        try
        {
            var seed = await SeedOccurrenceAsync(db, owner, day);
            var before = await RowsAsync(db, owner);
            using var http = Client(app, owner, seed.Session);
            output.WriteLine($"runtime role: {await CurrentUserAsync(db)}; writes enabled: false");

            using var read = await http.PostAsJsonAsync(ReadRoute, new
            {
                dayId = seed.Day, planId = seed.Plan, revisionId = seed.Revision,
                adjustmentKind = RollingAdjustmentKind.Shorter, targetDurationSeconds = 700
            });
            Assert.Equal(HttpStatusCode.OK, read.StatusCode);
            var projection = (await read.Content.ReadFromJsonAsync<OccurrencePrescriptionReadResponse>())!;
            Assert.True(projection.IsReadOnly);
            Assert.Equal(RollingPlanResolutionOutcome.Ready, projection.Outcome);
            Assert.Equal(OccurrenceProjectionStatus.Available, projection.Projection.Status);
            Assert.Equal(OccurrenceProjectionStatus.Available, projection.Proposal!.Status);
            output.WriteLine($"read status: {(int)read.StatusCode} {projection.Outcome}");

            using var apply = await http.PostAsJsonAsync(AdjustmentsRoute,
                ApplyBody(seed, "writes-off-apply", cap: 700));
            Assert.Equal(HttpStatusCode.Conflict, apply.StatusCode);
            var applyBody = (await apply.Content.ReadFromJsonAsync<RollingPlanResolutionResponse>())!;
            Assert.Equal(RollingPlanDiagnosticCode.OccurrenceAdjustmentWritesDisabled, applyBody.DiagnosticCode);
            Assert.Equal(RollingPlanResolutionOutcome.Unsolved, applyBody.Outcome);
            Assert.Contains(RollingPlanReason.OccurrenceAdjustmentWritesDisabled, applyBody.ReasonCodes);
            Assert.False(applyBody.IsReadOnly);
            Assert.False(applyBody.SessionStarted);
            Assert.Null(applyBody.OccurrenceAdjustment);
            output.WriteLine($"apply status: {(int)apply.StatusCode} {applyBody.DiagnosticCode}");

            using var undo = await http.PostAsJsonAsync(AdjustmentsRoute,
                UndoBody(seed, Guid.NewGuid(), 1, "writes-off-undo"));
            Assert.Equal(HttpStatusCode.Conflict, undo.StatusCode);
            var undoBody = (await undo.Content.ReadFromJsonAsync<RollingPlanResolutionResponse>())!;
            Assert.Equal(RollingPlanDiagnosticCode.OccurrenceAdjustmentWritesDisabled, undoBody.DiagnosticCode);
            Assert.Null(undoBody.OccurrenceAdjustment);
            output.WriteLine($"undo status: {(int)undo.StatusCode} {undoBody.DiagnosticCode}");

            Assert.Equal(before, await RowsAsync(db, owner));
            Assert.Equal(0L, await CountAsync(db, owner, seed.Day, "adjustments"));
            Assert.Equal(0L, await CountAsync(db, owner, null, "receipts"));
            Assert.Equal(0L, await CountAsync(db, owner, null, "snapshots"));
        }
        finally
        {
            await app.StopAsync();
            await CleanupAsync(db, owner);
        }
    }

    [PostgresFact]
    public async Task ApplyReplaysReceiptFirstAcrossLaterChangesAndRejectsAlteredPayloadAndStaleFacts()
    {
        var cs = TestPostgresConnection.Require("mc_test_");
        await using var db = new PostgresDbContext(new DbContextOptionsBuilder<PostgresDbContext>().UseNpgsql(cs).Options);
        var owner = Guid.NewGuid();
        var other = Guid.NewGuid();
        var day = DateOnly.FromDateTime(DateTime.UtcNow);
        await using var app = await StartAsync(cs, writesEnabled: true);
        try
        {
            var seed = await SeedOccurrenceAsync(db, owner, day);
            var otherSeed = await SeedOccurrenceAsync(db, other, day);
            var beforeA = await RowsAsync(db, owner);
            var beforeB = await RowsAsync(db, other);
            using var http = Client(app, owner, seed.Session);
            output.WriteLine($"runtime role: {await CurrentUserAsync(db)}; writes enabled: true");

            using var baselineRead = await http.PostAsJsonAsync(ReadRoute,
                new { dayId = seed.Day, planId = seed.Plan, revisionId = seed.Revision });
            Assert.Equal(HttpStatusCode.OK, baselineRead.StatusCode);
            var baseline = (await baselineRead.Content.ReadFromJsonAsync<OccurrencePrescriptionReadResponse>())!;
            Assert.Equal(OccurrenceProjectionStatus.Available, baseline.Projection.Status);
            Assert.Null(baseline.Projection.ActiveAdjustmentId);
            var baselineStamp = baseline.Projection.EffectiveStamp;

            var applyBody = ApplyBody(seed, "apply-replay", cap: 700);
            using var apply = await http.PostAsJsonAsync(AdjustmentsRoute, applyBody);
            Assert.Equal(HttpStatusCode.OK, apply.StatusCode);
            var applied = (await apply.Content.ReadFromJsonAsync<RollingPlanResolutionResponse>())!;
            Assert.Equal(RollingPlanResolutionOutcome.Adapted, applied.Outcome);
            Assert.Equal("StartSession", applied.NextAction);
            Assert.Equal(RollingPlanDiagnosticCode.Adapted, applied.DiagnosticCode);
            Assert.False(applied.IsReadOnly);
            Assert.False(applied.SessionStarted);
            Assert.Equal(seed.Plan, applied.PlanId);
            Assert.Equal(seed.Revision, applied.RevisionId);
            var receipt = Assert.IsType<RollingOccurrenceAdjustmentReceipt>(applied.OccurrenceAdjustment);
            Assert.Equal("Applied", receipt.Outcome);
            Assert.Equal(RollingAdjustmentKind.Shorter, receipt.Kind);
            Assert.Equal(seed.Day, receipt.DayId);
            Assert.Equal(seed.Plan, receipt.PlanId);
            Assert.Equal(seed.Revision, receipt.RevisionId);
            Assert.Equal(1, receipt.AdjustmentVersion);
            Assert.NotEqual(Guid.Empty, receipt.AdjustmentId);
            Assert.False(receipt.Replayed);
            Assert.True(receipt.CanUndo);
            Assert.Equal(new[] { 3, 2 }, receipt.Before.Select(slot => slot.WorkingSets));
            Assert.Equal(new[] { 2, 1 }, receipt.After.Select(slot => slot.WorkingSets));
            Assert.Equal(baselineStamp, receipt.InspectedStamp);
            Assert.False(string.IsNullOrWhiteSpace(receipt.EffectiveStamp));
            Assert.NotEqual(baselineStamp, receipt.EffectiveStamp);
            Assert.Equal(64, receipt.BaselineFingerprint.Length);
            Assert.Equal(64, receipt.ProposalFingerprint.Length);
            output.WriteLine($"apply status: {(int)apply.StatusCode} {applied.Outcome}; adjustment {receipt.AdjustmentId:D} v{receipt.AdjustmentVersion}");

            var afterA = await RowsAsync(db, owner);
            foreach (var state in beforeA.Where(item => !item.StartsWith("receipts=", StringComparison.Ordinal) &&
                         !item.StartsWith("adjustments=", StringComparison.Ordinal)))
                Assert.Contains(state, afterA);
            Assert.Equal(1L, await CountAsync(db, owner, seed.Day, "adjustments"));
            Assert.Equal(1L, await CountAsync(db, owner, null, "receipts"));
            Assert.Equal(beforeB, await RowsAsync(db, other));
            output.WriteLine("row diff A apply: " + string.Join(';', beforeA.Except(afterA).Select(item => "-" + item)
                .Concat(afterA.Except(beforeA).Select(item => "+" + item))));
            var row = await AdjustmentAsync(db, owner, seed.Day);
            Assert.NotNull(row);
            Assert.Equal("Active", row!.Status);
            Assert.Equal(1, row.OccurrenceVersion);
            Assert.Equal(receipt.AdjustmentId, row.AdjustmentId);
            Assert.Equal("Shorter", row.Kind);
            Assert.Equal(new[] { 2, 1 }, row.AfterPrescription.Slots.Select(slot => slot.WorkingSets));
            Assert.Equal(new[] { 3, 2 }, row.BeforePrescription.Slots.Select(slot => slot.WorkingSets));

            using var effectiveRead = await http.PostAsJsonAsync(ReadRoute,
                new { dayId = seed.Day, planId = seed.Plan, revisionId = seed.Revision });
            var effective = (await effectiveRead.Content.ReadFromJsonAsync<OccurrencePrescriptionReadResponse>())!;
            Assert.Equal(receipt.AdjustmentId, effective.Projection.ActiveAdjustmentId);
            Assert.Equal(1, effective.ActiveAdjustmentVersion);
            Assert.Equal(new[] { 2, 1 }, effective.Projection.Effective.Select(slot => slot.WorkingSets));
            Assert.Equal(receipt.EffectiveStamp, effective.Projection.EffectiveStamp);
            using var adjustedProposal = await http.PostAsJsonAsync(ReadRoute,
                new { dayId = seed.Day, planId = seed.Plan, revisionId = seed.Revision, adjustmentKind = RollingAdjustmentKind.EasierVariation });
            Assert.Equal(OccurrenceProjectionStatus.AlreadyAdjusted,
                (await adjustedProposal.Content.ReadFromJsonAsync<OccurrencePrescriptionReadResponse>())!.Proposal!.Status);

            // An unrelated same-owner day does not change A's lineage; A stays effective with the same stamp.
            db.ChangeTracker.Clear();
            await SyntheticTenantSession.SetAsync(db, owner);
            db.WorkoutDays.Add(new WorkoutDayRecord
            {
                Id = Guid.NewGuid(), UserId = owner, WorkoutPlanId = seed.Plan, DayOfWeek = 4,
                WorkoutType = "Strength", Name = "Unrelated later day", Date = day.AddDays(7), DayOrder = 4
            });
            await db.SaveChangesAsync();
            using var keptRead = await http.PostAsJsonAsync(ReadRoute,
                new { dayId = seed.Day, planId = seed.Plan, revisionId = seed.Revision });
            var kept = (await keptRead.Content.ReadFromJsonAsync<OccurrencePrescriptionReadResponse>())!;
            Assert.Equal(OccurrenceProjectionStatus.Available, kept.Projection.Status);
            Assert.Equal(receipt.AdjustmentId, kept.Projection.ActiveAdjustmentId);
            Assert.Equal(receipt.EffectiveStamp, kept.Projection.EffectiveStamp);

            // A later same-owner revision and an unrelated other-tenant change do not block receipt-first replay.
            db.ChangeTracker.Clear();
            await SyntheticTenantSession.SetAsync(db, owner);
            var laterProposal = Guid.NewGuid();
            var laterRevision = Guid.NewGuid();
            var laterNow = DateTime.UtcNow;
            db.WorkoutPlanProposalsV02.Add(new WorkoutPlanProposalV02Record
            {
                Id = laterProposal, UserId = owner, PlanId = seed.Plan, Status = "Accepted",
                CreatedAtUtc = laterNow, DecidedAtUtc = laterNow, AcceptedRevisionId = laterRevision,
                TrainingPolicyVersion = "fixture", RulesetVersion = "fixture"
            });
            db.WorkoutPlanRevisionsV02.Add(new WorkoutPlanRevisionV02Record
            {
                Id = laterRevision, UserId = owner, PlanId = seed.Plan, RevisionNumber = 2,
                SourceProposalId = laterProposal, RulesetVersion = "fixture", TrainingPolicyVersion = "fixture",
                PlanJson = "{}", InputSnapshotJson = "{}", AcceptedAtUtc = laterNow
            });
            await db.SaveChangesAsync();
            await SyntheticTenantSession.SetAsync(db, other);
            db.WorkoutDays.Add(new WorkoutDayRecord
            {
                Id = Guid.NewGuid(), UserId = other, WorkoutPlanId = otherSeed.Plan, DayOfWeek = 2,
                WorkoutType = "Strength", Name = "Other tenant later change", Date = day.AddDays(7), DayOrder = 3
            });
            await db.SaveChangesAsync();
            var afterLaterChangesA = await RowsAsync(db, owner);

            using var replay = await http.PostAsJsonAsync(AdjustmentsRoute, applyBody);
            Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
            var replayed = (await replay.Content.ReadFromJsonAsync<RollingPlanResolutionResponse>())!;
            var replayReceipt = Assert.IsType<RollingOccurrenceAdjustmentReceipt>(replayed.OccurrenceAdjustment);
            Assert.True(replayReceipt.Replayed);
            Assert.Equal(receipt.AdjustmentId, replayReceipt.AdjustmentId);
            Assert.Equal(receipt.AdjustmentVersion, replayReceipt.AdjustmentVersion);
            Assert.Equal(receipt.EffectiveStamp, replayReceipt.EffectiveStamp);
            Assert.Equal(applied.RevisionId, replayed.RevisionId);
            Assert.Equal(applied.PlanId, replayed.PlanId);
            Assert.Equal(afterLaterChangesA, await RowsAsync(db, owner));
            Assert.Equal(1L, await CountAsync(db, owner, null, "receipts"));
            output.WriteLine($"replay status: {(int)replay.StatusCode}; replayed={replayReceipt.Replayed}");

            // A fresh app instance (new process) reads the same durable receipt for the same claim.
            await using (var restarted = await StartAsync(cs, writesEnabled: true))
            {
                using var restartedHttp = Client(restarted, owner, seed.Session);
                using var restartedReplay = await restartedHttp.PostAsJsonAsync(AdjustmentsRoute, applyBody);
                Assert.Equal(HttpStatusCode.OK, restartedReplay.StatusCode);
                var restartedBody = (await restartedReplay.Content.ReadFromJsonAsync<RollingPlanResolutionResponse>())!;
                Assert.True(restartedBody.OccurrenceAdjustment!.Replayed);
                Assert.Equal(receipt.AdjustmentId, restartedBody.OccurrenceAdjustment.AdjustmentId);
                Assert.Equal(1L, await CountAsync(db, owner, null, "receipts"));
                await restarted.StopAsync();
            }

            // The new revision invalidates the old edit without reviving it on the same date or a new lineage.
            using var oldLineageRead = await http.PostAsJsonAsync(ReadRoute,
                new { dayId = seed.Day, planId = seed.Plan, revisionId = seed.Revision });
            var oldLineage = (await oldLineageRead.Content.ReadFromJsonAsync<OccurrencePrescriptionReadResponse>())!;
            Assert.Equal(RollingPlanResolutionOutcome.Unsolved, oldLineage.Outcome);
            Assert.Equal(RollingPlanReason.OccurrenceStale, oldLineage.ReasonCode);
            using var newLineageRead = await http.PostAsJsonAsync(ReadRoute,
                new { dayId = seed.Day, planId = seed.Plan, revisionId = laterRevision });
            var newLineage = (await newLineageRead.Content.ReadFromJsonAsync<OccurrencePrescriptionReadResponse>())!;
            Assert.Equal(RollingPlanResolutionOutcome.Unsolved, newLineage.Outcome);
            Assert.Equal(OccurrenceProjectionStatus.Stale, newLineage.Projection.Status);
            using var staleUndo = await http.PostAsJsonAsync(AdjustmentsRoute,
                UndoBody(seed, receipt.AdjustmentId, 1, "undo-after-revision"));
            Assert.Equal(HttpStatusCode.Conflict, staleUndo.StatusCode);
            Assert.Equal(RollingPlanDiagnosticCode.StaleOccurrence,
                (await staleUndo.Content.ReadFromJsonAsync<RollingPlanResolutionResponse>())!.DiagnosticCode);
            Assert.Equal(afterLaterChangesA, await RowsAsync(db, owner));

            using var altered = await http.PostAsJsonAsync(AdjustmentsRoute, ApplyBody(seed, "apply-replay", cap: 650));
            Assert.Equal(HttpStatusCode.Conflict, altered.StatusCode);
            var conflict = (await altered.Content.ReadFromJsonAsync<RollingPlanResolutionResponse>())!;
            Assert.Equal(RollingPlanDiagnosticCode.IdempotencyKeyReused, conflict.DiagnosticCode);
            Assert.Equal(afterLaterChangesA, await RowsAsync(db, owner));

            using var staleCatalog = await http.PostAsJsonAsync(AdjustmentsRoute,
                ApplyBody(seed, "stale-catalog", cap: 700, catalog: "old-catalog"));
            Assert.Equal(HttpStatusCode.Conflict, staleCatalog.StatusCode);
            Assert.Equal(RollingPlanDiagnosticCode.StaleCatalogVersion,
                (await staleCatalog.Content.ReadFromJsonAsync<RollingPlanResolutionResponse>())!.DiagnosticCode);
            using var staleEvidence = await http.PostAsJsonAsync(AdjustmentsRoute,
                ApplyBody(seed, "stale-evidence", cap: 700, evidence: "old-evidence"));
            Assert.Equal(HttpStatusCode.Conflict, staleEvidence.StatusCode);
            Assert.Equal(RollingPlanDiagnosticCode.StaleEvidenceVersion,
                (await staleEvidence.Content.ReadFromJsonAsync<RollingPlanResolutionResponse>())!.DiagnosticCode);
            using var staleVersion = await http.PostAsJsonAsync(AdjustmentsRoute,
                ApplyBody(seed, "stale-version", cap: 700, activeVersion: 99));
            Assert.Equal(HttpStatusCode.Conflict, staleVersion.StatusCode);
            Assert.Equal(RollingPlanDiagnosticCode.StalePlanVersion,
                (await staleVersion.Content.ReadFromJsonAsync<RollingPlanResolutionResponse>())!.DiagnosticCode);
            using var staleZone = await http.PostAsJsonAsync(AdjustmentsRoute,
                ApplyBody(seed, "stale-zone", cap: 700, timeZone: "America/New_York"));
            Assert.Equal(HttpStatusCode.Conflict, staleZone.StatusCode);
            Assert.Equal(RollingPlanDiagnosticCode.StaleTimeZone,
                (await staleZone.Content.ReadFromJsonAsync<RollingPlanResolutionResponse>())!.DiagnosticCode);
            Assert.Equal(afterLaterChangesA, await RowsAsync(db, owner));
            Assert.Equal(1L, await CountAsync(db, owner, null, "receipts"));
        }
        finally
        {
            await app.StopAsync();
            await CleanupAsync(db, owner, other);
        }
    }

    [PostgresFact]
    public async Task UndoNeedsExactActiveVersionIgnoresUnnamedPainAndAdvancesTheTombstone()
    {
        var cs = TestPostgresConnection.Require("mc_test_");
        await using var db = new PostgresDbContext(new DbContextOptionsBuilder<PostgresDbContext>().UseNpgsql(cs).Options);
        var owner = Guid.NewGuid();
        var day = DateOnly.FromDateTime(DateTime.UtcNow);
        await using var app = await StartAsync(cs, writesEnabled: true);
        try
        {
            var seed = await SeedOccurrenceAsync(db, owner, day);
            using var http = Client(app, owner, seed.Session);
            using var baselineRead = await http.PostAsJsonAsync(ReadRoute,
                new { dayId = seed.Day, planId = seed.Plan, revisionId = seed.Revision });
            var baseline = (await baselineRead.Content.ReadFromJsonAsync<OccurrencePrescriptionReadResponse>())!;
            var baselineStamp = baseline.Projection.EffectiveStamp;

            using var appliedResponse = await http.PostAsJsonAsync(AdjustmentsRoute, ApplyBody(seed, "undo-apply", 700));
            Assert.Equal(HttpStatusCode.OK, appliedResponse.StatusCode);
            var applied = (await appliedResponse.Content.ReadFromJsonAsync<RollingPlanResolutionResponse>())!;
            var firstId = applied.OccurrenceAdjustment!.AdjustmentId;

            using var wrongVersion = await http.PostAsJsonAsync(AdjustmentsRoute, UndoBody(seed, firstId, 2, "undo-wrong-v"));
            Assert.Equal(HttpStatusCode.Conflict, wrongVersion.StatusCode);
            Assert.Equal(RollingPlanDiagnosticCode.StaleOccurrence,
                (await wrongVersion.Content.ReadFromJsonAsync<RollingPlanResolutionResponse>())!.DiagnosticCode);
            using var wrongId = await http.PostAsJsonAsync(AdjustmentsRoute, UndoBody(seed, Guid.NewGuid(), 1, "undo-wrong-id"));
            Assert.Equal(HttpStatusCode.Conflict, wrongId.StatusCode);
            Assert.Equal(RollingPlanDiagnosticCode.StaleOccurrence,
                (await wrongId.Content.ReadFromJsonAsync<RollingPlanResolutionResponse>())!.DiagnosticCode);
            var untouched = await AdjustmentAsync(db, owner, seed.Day);
            Assert.Equal("Active", untouched!.Status);
            Assert.Equal(1, untouched.OccurrenceVersion);
            Assert.Equal(1L, await CountAsync(db, owner, null, "receipts"));

            // Pain with no named area restricts no exercise, so it does not refuse the undo.
            db.ChangeTracker.Clear();
            await SyntheticTenantSession.SetAsync(db, owner);
            db.DailyReadinessLogs.Add(new DailyReadinessLogRecord
            {
                Id = Guid.NewGuid(), UserId = owner, Date = day, Pain = 3, CreatedAt = DateTime.UtcNow
            });
            await db.SaveChangesAsync();
            var beforeUndo = await RowsAsync(db, owner);

            using var undo = await http.PostAsJsonAsync(AdjustmentsRoute, UndoBody(seed, firstId, 1, "undo-exact"));
            Assert.Equal(HttpStatusCode.OK, undo.StatusCode);
            var undone = (await undo.Content.ReadFromJsonAsync<RollingPlanResolutionResponse>())!;
            var undoReceipt = undone.OccurrenceAdjustment!;
            Assert.False(undone.RequiresSafetyReview);
            Assert.Equal("Undone", undoReceipt.Outcome);
            Assert.Equal(firstId, undoReceipt.AdjustmentId);
            Assert.Equal(2, undoReceipt.AdjustmentVersion);
            Assert.Equal(baselineStamp, undoReceipt.EffectiveStamp);
            Assert.False(undoReceipt.Replayed);
            Assert.False(undoReceipt.CanUndo);
            var tombstone = await AdjustmentAsync(db, owner, seed.Day);
            Assert.Equal("Undone", tombstone!.Status);
            Assert.Equal(2, tombstone.OccurrenceVersion);
            Assert.NotNull(tombstone.UndoneAtUtc);
            Assert.True(tombstone.UndoneAtUtc >= tombstone.CreatedAtUtc);
            Assert.Equal(firstId, tombstone.AdjustmentId);
            Assert.Equal(new[] { 3, 2 }, tombstone.BeforePrescription.Slots.Select(slot => slot.WorkingSets));
            Assert.Equal(new[] { 2, 1 }, tombstone.AfterPrescription.Slots.Select(slot => slot.WorkingSets));
            Assert.Equal(2L, await CountAsync(db, owner, null, "receipts"));
            var afterUndo = await RowsAsync(db, owner);
            foreach (var state in beforeUndo.Where(item => !item.StartsWith("receipts=", StringComparison.Ordinal) &&
                         !item.StartsWith("adjustments=", StringComparison.Ordinal)))
                Assert.Contains(state, afterUndo);

            using var restoredRead = await http.PostAsJsonAsync(ReadRoute,
                new { dayId = seed.Day, planId = seed.Plan, revisionId = seed.Revision });
            var restored = (await restoredRead.Content.ReadFromJsonAsync<OccurrencePrescriptionReadResponse>())!;
            Assert.Null(restored.Projection.ActiveAdjustmentId);
            Assert.Null(restored.ActiveAdjustmentVersion);
            Assert.Equal(new[] { 3, 2 }, restored.Projection.Effective.Select(slot => slot.WorkingSets));
            Assert.Equal(baselineStamp, restored.Projection.EffectiveStamp);

            // A fresh Apply reuses the one bounded row with a higher version and a new adjustment identity.
            using var secondApply = await http.PostAsJsonAsync(AdjustmentsRoute,
                ApplyBody(seed, "undo-apply-2", 700, kind: RollingAdjustmentKind.EasierVariation));
            Assert.Equal(HttpStatusCode.OK, secondApply.StatusCode);
            var second = (await secondApply.Content.ReadFromJsonAsync<RollingPlanResolutionResponse>())!;
            var secondId = second.OccurrenceAdjustment!.AdjustmentId;
            Assert.NotEqual(firstId, secondId);
            Assert.Equal(3, second.OccurrenceAdjustment.AdjustmentVersion);
            Assert.Equal(new[] { 2, 1 }, second.OccurrenceAdjustment.After.Select(slot => slot.WorkingSets));
            Assert.Equal(1L, await CountAsync(db, owner, seed.Day, "adjustments"));
            using var secondUndo = await http.PostAsJsonAsync(AdjustmentsRoute, UndoBody(seed, secondId, 3, "undo-exact-2"));
            Assert.Equal(HttpStatusCode.OK, secondUndo.StatusCode);
            var secondUndone = (await secondUndo.Content.ReadFromJsonAsync<RollingPlanResolutionResponse>())!;
            Assert.Equal(4, secondUndone.OccurrenceAdjustment!.AdjustmentVersion);
            Assert.Equal("Undone", (await AdjustmentAsync(db, owner, seed.Day))!.Status);
            Assert.Equal(4L, await CountAsync(db, owner, null, "receipts"));
            output.WriteLine($"undo status: {(int)undo.StatusCode} {undoReceipt.Outcome} v{undoReceipt.AdjustmentVersion}");
            output.WriteLine($"row after undo: adjustments={await CountAsync(db, owner, seed.Day, "adjustments")} " +
                $"receipts={await CountAsync(db, owner, null, "receipts")} status={(await AdjustmentAsync(db, owner, seed.Day))!.Status} " +
                $"version={(await AdjustmentAsync(db, owner, seed.Day))!.OccurrenceVersion}");
        }
        finally
        {
            await app.StopAsync();
            await CleanupAsync(db, owner);
        }
    }

    /// <summary>The undo itself is never refused for an injury. It brings the original numbers back, and the exercise that
    /// loads the injured area stays out of what she sees and starts.</summary>
    [PostgresFact]
    public async Task UndoAfterANamedInjuryKeepsOnlyTheAffectedExerciseOut()
    {
        var cs = TestPostgresConnection.Require("mc_test_");
        await using var db = new PostgresDbContext(new DbContextOptionsBuilder<PostgresDbContext>().UseNpgsql(cs).Options);
        var owner = Guid.NewGuid();
        var day = DateOnly.FromDateTime(DateTime.UtcNow);
        await using var app = await StartAsync(cs, writesEnabled: true);
        try
        {
            var seed = await SeedOccurrenceAsync(db, owner, day);
            // One exercise that loads the shoulder and one that loads nothing, by their public ids.
            var definitions = await db.WorkoutExerciseDefinitions.AsNoTracking()
                .Where(row => row.SourceExerciseId != null).OrderBy(row => row.Id).ToArrayAsync();
            async Task<int> PublicId(InjuryFlag sites)
            {
                var code = "ENGINE_" + definitions.First(row => row.Contraindications == sites).SourceExerciseId;
                return await db.Exercises.AsNoTracking().Where(row => row.Code == code).Select(row => row.Id).SingleAsync();
            }
            var (loading, safe) = (await PublicId(InjuryFlag.Shoulder), await PublicId(InjuryFlag.None));
            await db.WorkoutDayExercises.Where(row => row.UserId == owner && row.WorkoutDayId == seed.Day && row.PlanningSessionIndex == 0)
                .ExecuteUpdateAsync(set => set.SetProperty(row => row.ExerciseId, loading));
            await db.WorkoutDayExercises.Where(row => row.UserId == owner && row.WorkoutDayId == seed.Day && row.PlanningSessionIndex == 1)
                .ExecuteUpdateAsync(set => set.SetProperty(row => row.ExerciseId, safe));
            using var http = Client(app, owner, seed.Session);
            using var appliedResponse = await http.PostAsJsonAsync(AdjustmentsRoute, ApplyBody(seed, "injury-apply", 700));
            Assert.Equal(HttpStatusCode.OK, appliedResponse.StatusCode);
            var applied = (await appliedResponse.Content.ReadFromJsonAsync<RollingPlanResolutionResponse>())!;

            using var injury = await http.PutAsJsonAsync("/api/v1/injuries", new
            {
                id = Guid.NewGuid(), siteFlag = (int)InjuryFlag.Shoulder, status = "Acute", since = day, pain = 3, date = day
            });
            Assert.True(injury.IsSuccessStatusCode, await injury.Content.ReadAsStringAsync());

            using var undo = await http.PostAsJsonAsync(AdjustmentsRoute,
                UndoBody(seed, applied.OccurrenceAdjustment!.AdjustmentId, 1, "injury-undo"));
            Assert.Equal(HttpStatusCode.OK, undo.StatusCode);
            var undone = (await undo.Content.ReadFromJsonAsync<RollingPlanResolutionResponse>())!;
            Assert.Equal("Undone", undone.OccurrenceAdjustment!.Outcome);
            Assert.False(undone.RequiresSafetyReview);

            var stable = PostgresWorkoutPlanAndSessionStore.ToStableWorkoutIntId(seed.Day);
            var shown = (await http.GetFromJsonAsync<WorkoutSessionDetailDto>($"/api/v1/workouts/day-sessions/{stable}"))!;
            Assert.Equal(safe, Assert.Single(shown.Exercises).ExerciseId);
            var session = Guid.NewGuid();
            using var started = await http.PostAsJsonAsync("/api/v1/workouts/sessions/start", new
            {
                idempotencyKey = "injury-start", sessionId = session, workoutName = "Workout",
                startedAtUtc = DateTime.UtcNow, plannedWorkoutDayId = stable
            });
            Assert.True(started.IsSuccessStatusCode, await started.Content.ReadAsStringAsync());
            db.ChangeTracker.Clear();
            await SyntheticTenantSession.SetAsync(db, owner);
            var frozen = PlannedPrescriptionSnapshot.Deserialize(await db.WorkoutSessionLogs.AsNoTracking()
                .Where(row => row.Id == session).Select(row => row.PlannedPrescriptionSnapshotJson).SingleAsync())!;
            var kept = Assert.Single(frozen.Exercises);
            Assert.Equal((safe, 2), (kept.ExerciseId, kept.Sets));
        }
        finally
        {
            await app.StopAsync();
            await CleanupAsync(db, owner);
        }
    }

    [PostgresFact]
    public async Task SecondTenantAndMismatchedLineageWriteNothingWhileTheValidPairApplies()
    {
        var cs = TestPostgresConnection.Require("mc_test_");
        await using var db = new PostgresDbContext(new DbContextOptionsBuilder<PostgresDbContext>().UseNpgsql(cs).Options);
        var owner = Guid.NewGuid();
        var other = Guid.NewGuid();
        var day = DateOnly.FromDateTime(DateTime.UtcNow);
        await using var app = await StartAsync(cs, writesEnabled: true);
        try
        {
            var seed = await SeedOccurrenceAsync(db, owner, day);
            var otherSeed = await SeedOccurrenceAsync(db, other, day);
            var beforeA = await RowsAsync(db, owner);
            var beforeB = await RowsAsync(db, other);
            using var otherHttp = Client(app, other, otherSeed.Session);
            using var http = Client(app, owner, seed.Session);

            var authorization = http.DefaultRequestHeaders.Authorization;
            http.DefaultRequestHeaders.Authorization = null;
            using var anonymous = await http.PostAsJsonAsync(AdjustmentsRoute, ApplyBody(seed, "anonymous", 700));
            http.DefaultRequestHeaders.Authorization = authorization;
            Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);

            // Another tenant naming A's occurrence and A naming B's lineage both fail closed with no row.
            using var crossTenant = await otherHttp.PostAsJsonAsync(AdjustmentsRoute,
                ApplyBody(seed, "cross-tenant", 700));
            Assert.Equal(HttpStatusCode.Conflict, crossTenant.StatusCode);
            var crossBody = (await crossTenant.Content.ReadFromJsonAsync<RollingPlanResolutionResponse>())!;
            Assert.Equal(RollingPlanDiagnosticCode.StaleOccurrence, crossBody.DiagnosticCode);
            Assert.Contains(RollingPlanReason.OccurrenceStale, crossBody.ReasonCodes);
            Assert.Null(crossBody.OccurrenceAdjustment);
            using var crossOwner = await http.PostAsJsonAsync(AdjustmentsRoute,
                ApplyBody(otherSeed, "cross-owner", 700));
            Assert.Equal(HttpStatusCode.Conflict, crossOwner.StatusCode);
            Assert.Equal(RollingPlanDiagnosticCode.StaleOccurrence,
                (await crossOwner.Content.ReadFromJsonAsync<RollingPlanResolutionResponse>())!.DiagnosticCode);

            // Same owner, existing day paired with a different plan or revision: typed stale, zero new rows.
            var mismatched = new[]
            {
                seed with { Revision = Guid.NewGuid() },
                seed with { Plan = otherSeed.Plan }
            };
            foreach (var wrong in mismatched)
            {
                using var rejected = await http.PostAsJsonAsync(AdjustmentsRoute, ApplyBody(wrong, "mismatch", 700));
                Assert.Equal(HttpStatusCode.Conflict, rejected.StatusCode);
                Assert.Equal(RollingPlanDiagnosticCode.StaleOccurrence,
                    (await rejected.Content.ReadFromJsonAsync<RollingPlanResolutionResponse>())!.DiagnosticCode);
            }
            using var mismatchedUndo = await http.PostAsJsonAsync(AdjustmentsRoute,
                UndoBody(seed with { Revision = Guid.NewGuid() }, Guid.NewGuid(), 1, "mismatch-undo"));
            Assert.Equal(HttpStatusCode.Conflict, mismatchedUndo.StatusCode);
            Assert.Equal(beforeA, await RowsAsync(db, owner));
            Assert.Equal(beforeB, await RowsAsync(db, other));
            Assert.Equal(0L, await CountAsync(db, owner, null, "adjustments"));
            Assert.Equal(0L, await CountAsync(db, owner, null, "receipts"));

            // The valid pair control applies exactly once.
            using var valid = await http.PostAsJsonAsync(AdjustmentsRoute, ApplyBody(seed, "valid-pair", 700));
            Assert.Equal(HttpStatusCode.OK, valid.StatusCode);
            Assert.Equal(1L, await CountAsync(db, owner, seed.Day, "adjustments"));
            Assert.Equal(1L, await CountAsync(db, owner, null, "receipts"));
            Assert.Equal(beforeB, await RowsAsync(db, other));
            output.WriteLine($"statuses: anonymous {(int)anonymous.StatusCode}; cross {(int)crossTenant.StatusCode}; " +
                $"mismatch {(int)mismatchedUndo.StatusCode} {crossBody.DiagnosticCode}; valid {(int)valid.StatusCode}");
            output.WriteLine($"row diff valid pair: adjustments={await CountAsync(db, owner, seed.Day, "adjustments")} " +
                $"receipts={await CountAsync(db, owner, null, "receipts")}");
        }
        finally
        {
            await app.StopAsync();
            await CleanupAsync(db, owner, other);
        }
    }

    [PostgresFact]
    public async Task ConcurrentAppliesSerializeAndCancellationOrInterruptionRollsBackBothWrites()
    {
        var cs = TestPostgresConnection.Require("mc_test_");
        await using var db = new PostgresDbContext(new DbContextOptionsBuilder<PostgresDbContext>().UseNpgsql(cs).Options);
        var owner = Guid.NewGuid();
        var seedOwner = Guid.NewGuid();
        var day = DateOnly.FromDateTime(DateTime.UtcNow);
        await using var app = await StartAsync(cs, writesEnabled: true);
        try
        {
            var seed = await SeedOccurrenceAsync(db, owner, day);
            using var http = Client(app, owner, seed.Session);

            var first = http.PostAsJsonAsync(AdjustmentsRoute, ApplyBody(seed, "race-1", 700));
            var second = http.PostAsJsonAsync(AdjustmentsRoute, ApplyBody(seed, "race-2", 700));
            var responses = await Task.WhenAll(first, second);
            var bodies = new List<RollingPlanResolutionResponse>();
            foreach (var response in responses)
            {
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                bodies.Add((await response.Content.ReadFromJsonAsync<RollingPlanResolutionResponse>())!);
            }
            var winners = bodies.Where(body => body.OccurrenceAdjustment is not null).ToArray();
            var refused = bodies.Where(body => body.OccurrenceAdjustment is null).ToArray();
            Assert.Single(winners);
            Assert.Single(refused);
            Assert.Equal(RollingPlanResolutionOutcome.Unsolved, refused[0].Outcome);
            Assert.Contains(refused[0].ReasonCodes, reason => reason is RollingPlanReason.OccurrenceAlreadyAdjusted
                or RollingPlanReason.OccurrenceStale);
            Assert.Equal(1L, await CountAsync(db, owner, seed.Day, "adjustments"));
            Assert.Equal(1L, await CountAsync(db, owner, null, "receipts"));
            output.WriteLine($"race statuses: {string.Join(',', responses.Select(response => (int)response.StatusCode))}; winners {winners.Length}");

            // A real insert guard on the receipt table proves both writes roll back on interruption or cancellation.
            var secondSeed = await SeedOccurrenceAsync(db, seedOwner, day);
            using var guardHttp = Client(app, seedOwner, secondSeed.Session);
            await db.Database.ExecuteSqlRawAsync($"""
                CREATE OR REPLACE FUNCTION app.{ReceiptTrigger}() RETURNS trigger LANGUAGE plpgsql AS $fn$
                BEGIN
                    IF NEW.idempotency_key = 'occ-interrupt-key' THEN
                        RAISE EXCEPTION 'synthetic receipt interruption';
                    END IF;
                    IF NEW.idempotency_key = 'occ-cancel-key' THEN
                        PERFORM pg_sleep(2);
                    END IF;
                    RETURN NEW;
                END $fn$;
                DROP TRIGGER IF EXISTS {ReceiptTrigger} ON app.workout_plan_resolve_commands;
                CREATE TRIGGER {ReceiptTrigger} BEFORE INSERT ON app.workout_plan_resolve_commands
                    FOR EACH ROW EXECUTE FUNCTION app.{ReceiptTrigger}();
                """);
            var beforeGuard = await RowsAsync(db, seedOwner);
            using var interrupted = await guardHttp.PostAsJsonAsync(AdjustmentsRoute,
                ApplyBody(secondSeed, "occ-interrupt-key", 700));
            Assert.Equal(HttpStatusCode.ServiceUnavailable, interrupted.StatusCode);
            var interruptedRaw = await interrupted.Content.ReadAsStringAsync();
            Assert.DoesNotContain("synthetic receipt interruption", interruptedRaw);
            var interruptedBody = JsonSerializer.Deserialize<RollingPlanResolutionResponse>(interruptedRaw,
                new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
            Assert.Equal(RollingPlanDiagnosticCode.StoreUnavailable, interruptedBody.DiagnosticCode);
            Assert.Equal(beforeGuard, await RowsAsync(db, seedOwner));
            Assert.Equal(0L, await CountAsync(db, seedOwner, null, "adjustments"));
            Assert.Equal(0L, await CountAsync(db, seedOwner, null, "receipts"));

            using (var cancelSource = new CancellationTokenSource(200))
            {
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => guardHttp.PostAsJsonAsync(
                    AdjustmentsRoute, ApplyBody(secondSeed, "occ-cancel-key", 700), cancelSource.Token));
            }
            await Task.Delay(2600);
            Assert.Equal(beforeGuard, await RowsAsync(db, seedOwner));
            Assert.Equal(0L, await CountAsync(db, seedOwner, null, "adjustments"));
            Assert.Equal(0L, await CountAsync(db, seedOwner, null, "receipts"));

            using var retry = await guardHttp.PostAsJsonAsync(AdjustmentsRoute,
                ApplyBody(secondSeed, "occ-cancel-key", 700));
            Assert.Equal(HttpStatusCode.OK, retry.StatusCode);
            Assert.Equal(1L, await CountAsync(db, seedOwner, secondSeed.Day, "adjustments"));
            Assert.Equal(1L, await CountAsync(db, seedOwner, null, "receipts"));
            output.WriteLine($"interruption status: {(int)interrupted.StatusCode}; retry status: {(int)retry.StatusCode}");
        }
        finally
        {
            await db.Database.ExecuteSqlRawAsync(
                $"DROP TRIGGER IF EXISTS {ReceiptTrigger} ON app.workout_plan_resolve_commands");
            await db.Database.ExecuteSqlRawAsync($"DROP FUNCTION IF EXISTS app.{ReceiptTrigger}()");
            await app.StopAsync();
            await CleanupAsync(db, owner, seedOwner);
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

    private static HttpClient Client(WebApplication app, Guid owner, Guid session)
    {
        var client = new HttpClient { BaseAddress = new Uri(Assert.Single(app.Urls)) };
        client.DefaultRequestHeaders.Authorization = Bearer(owner, session);
        return client;
    }

    private static async Task<SeedIds> SeedOccurrenceAsync(
        PostgresDbContext db, Guid owner, DateOnly day)
    {
        var session = await Seed(db, owner, day, adult: true);
        db.ChangeTracker.Clear();
        await SyntheticTenantSession.SetAsync(db, owner);
        var plan = await db.WorkoutPlans.AsNoTracking()
            .Where(row => row.UserId == owner && row.IsActive).Select(row => row.Id).SingleAsync();
        var revision = await db.WorkoutPlanRevisionsV02.AsNoTracking()
            .Where(row => row.UserId == owner && row.PlanId == plan).Select(row => row.Id).SingleAsync();
        var dayId = Guid.NewGuid();
        db.WorkoutDays.Add(new WorkoutDayRecord
        {
            Id = dayId, UserId = owner, WorkoutPlanId = plan, DayOfWeek = (int)day.DayOfWeek,
            WorkoutType = "Strength", Name = "Synthetic occurrence", Date = day, DayOrder = 1,
            WeekIndex = 0, ActivityTypeId = 8, PlannedMainDurationMinutes = 30
        });
        foreach (var (slot, index, exercise, sets, reps) in new[]
                 {
                     ("knee-dominant", 0, 10, 3, 8),
                     ("upper-pull", 1, 20, 2, 12)
                 })
            db.WorkoutDayExercises.Add(new WorkoutDayExerciseRecord
            {
                Id = Guid.NewGuid(), UserId = owner, WorkoutDayId = dayId, ExerciseId = exercise,
                PlanningSlotId = slot, PlanningSessionIndex = index, Sets = sets, Reps = reps,
                TargetRepetitionsInReserve = 2, OptionalSets = 0, IsOptional = false,
                IsRemovedByReadiness = false
            });
        await db.SaveChangesAsync();
        return new SeedIds(session, plan, revision, dayId, day);
    }

    private sealed record SeedIds(Guid Session, Guid Plan, Guid Revision, Guid Day, DateOnly Date);

    private static object ApplyIntent(SeedIds seed, string kind, int? cap) => new
    {
        apply = new
        {
            dayId = seed.Day, planId = seed.Plan, revisionId = seed.Revision,
            adjustmentKind = kind,
            targetDurationSeconds = kind == RollingAdjustmentKind.Shorter ? cap : null,
            planningSessionIndex = (int?)null, slotId = (string?)null, swapExerciseId = (int?)null
        }
    };

    private static object ApplyBody(SeedIds seed, string key, int? cap,
        string kind = RollingAdjustmentKind.Shorter, string? catalog = null, string? evidence = null,
        int? activeVersion = null, string? timeZone = null) => new
    {
        localDate = seed.Date.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
        timeZoneId = timeZone,
        idempotencyKey = key,
        catalogVersion = catalog,
        evidenceFingerprint = evidence,
        activePlanVersion = activeVersion,
        contractVersion = 1,
        occurrenceAdjustment = ApplyIntent(seed, kind, cap)
    };

    private static object UndoBody(SeedIds seed, Guid adjustmentId, long expectedVersion, string key) => new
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

    private static async Task<string[]> RowsAsync(PostgresDbContext db, Guid owner)
    {
        db.ChangeTracker.Clear();
        await SyntheticTenantSession.SetAsync(db, owner);
        return
        [
            $"users={await db.Users.AsNoTracking().CountAsync(row => row.Id == owner)}",
            $"plans={await db.WorkoutPlans.AsNoTracking().CountAsync(row => row.UserId == owner)}",
            $"days={await db.WorkoutDays.AsNoTracking().CountAsync(row => row.UserId == owner)}",
            $"exercises={await db.WorkoutDayExercises.AsNoTracking().CountAsync(row => row.UserId == owner)}",
            $"revisions={await db.WorkoutPlanRevisionsV02.AsNoTracking().CountAsync(row => row.UserId == owner)}",
            $"proposals={await db.WorkoutPlanProposalsV02.AsNoTracking().CountAsync(row => row.UserId == owner)}",
            $"snapshots={await db.WorkoutPlanSnapshots.AsNoTracking().CountAsync(row => row.UserId == owner)}",
            $"overrides={await db.WorkoutPlanOccurrenceOverrides.AsNoTracking().CountAsync(row => row.UserId == owner)}",
            $"receipts={await db.WorkoutPlanResolveCommands.AsNoTracking().CountAsync(row => row.UserId == owner)}",
            $"adjustments={await db.OccurrencePrescriptionAdjustments.AsNoTracking().CountAsync(row => row.UserId == owner)}",
            $"sessions={await db.WorkoutSessionLogs.AsNoTracking().CountAsync(row => row.UserId == owner)}",
            $"logs={await db.WorkoutLogs.AsNoTracking().CountAsync(row => row.UserId == owner)}",
            $"profiles={await db.UserProfiles.AsNoTracking().CountAsync(row => row.UserId == owner)}",
            $"injuries={await db.WorkoutInjuryLogs.AsNoTracking().CountAsync(row => row.UserId == owner)}",
            $"readiness={await db.DailyReadinessLogs.AsNoTracking().CountAsync(row => row.UserId == owner)}"
        ];
    }

    private static async Task<long> CountAsync(PostgresDbContext db, Guid owner, Guid? dayId, string table)
    {
        db.ChangeTracker.Clear();
        await SyntheticTenantSession.SetAsync(db, owner);
        return table switch
        {
            "adjustments" => await db.OccurrencePrescriptionAdjustments.AsNoTracking()
                .CountAsync(row => row.UserId == owner && (dayId == null || row.WorkoutDayId == dayId)),
            "receipts" => await db.WorkoutPlanResolveCommands.AsNoTracking().CountAsync(row => row.UserId == owner),
            "snapshots" => await db.WorkoutPlanSnapshots.AsNoTracking().CountAsync(row => row.UserId == owner),
            _ => throw new ArgumentOutOfRangeException(nameof(table))
        };
    }

    private static async Task<OccurrencePrescriptionAdjustmentRecord?> AdjustmentAsync(PostgresDbContext db,
        Guid owner, Guid dayId)
    {
        db.ChangeTracker.Clear();
        await SyntheticTenantSession.SetAsync(db, owner);
        return await db.OccurrencePrescriptionAdjustments.AsNoTracking()
            .SingleOrDefaultAsync(row => row.UserId == owner && row.WorkoutDayId == dayId);
    }

    private static async Task<string> CurrentUserAsync(PostgresDbContext db)
    {
        await db.Database.OpenConnectionAsync();
        await using var command = db.Database.GetDbConnection().CreateCommand();
        command.CommandText = "SELECT current_user::text";
        return (string)(await command.ExecuteScalarAsync())!;
    }

    private static async Task CleanupAsync(PostgresDbContext db, params Guid[] owners)
    {
        foreach (var id in owners)
        {
            db.ChangeTracker.Clear();
            await SyntheticTenantSession.SetAsync(db, id);
            await db.OccurrencePrescriptionAdjustments.Where(row => row.UserId == id).ExecuteDeleteAsync();
            await db.WorkoutPlanResolveCommands.Where(row => row.UserId == id).ExecuteDeleteAsync();
            await db.WorkoutPlanSnapshots.Where(row => row.UserId == id).ExecuteDeleteAsync();
            await db.WorkoutPlanOccurrenceOverrides.Where(row => row.UserId == id).ExecuteDeleteAsync();
            await db.DailyReadinessLogs.Where(row => row.UserId == id).ExecuteDeleteAsync();
            await db.WorkoutDayExercises.Where(row => row.UserId == id).ExecuteDeleteAsync();
            await db.WorkoutDays.Where(row => row.UserId == id).ExecuteDeleteAsync();
            await db.WorkoutPlanRevisionsV02.Where(row => row.UserId == id).ExecuteDeleteAsync();
            await db.WorkoutPlanProposalsV02.Where(row => row.UserId == id).ExecuteDeleteAsync();
            await db.RefreshSessions.Where(row => row.UserId == id).ExecuteDeleteAsync();
            await db.Users.Where(row => row.Id == id).ExecuteDeleteAsync();
        }
    }
}
