using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using MuscleCuties.Core.Domain.Workout.Planning;
using MuscleCuties.Infrastructure.PostgreSql.Models.App;
using MuscleCuties.Infrastructure.PostgreSql.Persistence;
using MuscleCuties.Infrastructure.PostgreSql.Workout.ActiveSession;
using MuscleCuties.UseCases.Features.Workout.Planning;
using MuscleCuties.UseCases.Features.Workout.Planning.Contracts;

namespace MuscleCuties.Infrastructure.PostgreSql.Workout.Planning;

/// <summary>Applies or undoes one reviewed occurrence under the account lock and one SQL transaction.
/// The durable receipt is looked up first; only the occurrence overlay and its receipt are written together.</summary>
internal sealed class OccurrencePrescriptionTransaction(
    PostgresDbContext dbContext,
    TimeProvider? clock,
    OccurrenceAdjustmentWriteMode writeMode)
{
    private const string Active = "Active";
    private const string Undone = "Undone";
    private static readonly JsonSerializerOptions WebJson = JsonSerializerOptions.Web;

    internal Task<RollingPlanResolutionResponse> ExecuteAsync(OccurrenceAdjustmentCommitCommand command,
        CancellationToken cancellationToken) =>
        dbContext.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            dbContext.ChangeTracker.Clear();
            await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken)
                .ConfigureAwait(false);
            await PostgresTenantContext.SetForCurrentTransactionAsync(dbContext, command.AccountId, cancellationToken)
                .ConfigureAwait(false);
            await WorkoutSessionAccountLock.AcquireAsync(dbContext, command.AccountId, cancellationToken)
                .ConfigureAwait(false);
            var now = (clock ?? TimeProvider.System).GetUtcNow().UtcDateTime;

            // Receipt first: the same owner, key and payload replays the original result even after later revisions.
            var receipt = await dbContext.WorkoutPlanResolveCommands.AsNoTracking()
                .SingleOrDefaultAsync(row => row.UserId == command.AccountId &&
                    row.IdempotencyKey == command.IdempotencyKey, cancellationToken).ConfigureAwait(false);
            if (receipt is not null)
            {
                if (!string.Equals(receipt.RequestHash, command.RequestHash, StringComparison.Ordinal))
                    return Refusal(command, null, RollingPlanDiagnosticCode.IdempotencyKeyReused,
                        RollingPlanReason.InvalidInput, "Reload", RollingPlanOutcome.Unsolved);
                var stored = Deserialize(receipt.ResponseJson);
                if (stored is null)
                    return Refusal(command, null, RollingPlanDiagnosticCode.StoreUnavailable,
                        RollingPlanReason.InvalidInput, "Retry", RollingPlanOutcome.ServiceUnavailable, retryable: true);
                var replayedReceipt = stored.OccurrenceAdjustment is { } prior
                    ? prior with { Replayed = true }
                    : stored.OccurrenceAdjustment;
                return stored with { OccurrenceAdjustment = replayedReceipt };
            }

            if (!writeMode.Enabled)
                return Refusal(command, null, RollingPlanDiagnosticCode.OccurrenceAdjustmentWritesDisabled,
                    RollingPlanReason.OccurrenceAdjustmentWritesDisabled, "ReviewConstraints", RollingPlanOutcome.Unsolved);

            var snapshot = await new PostgresRollingPlanSource(dbContext, clock)
                .LoadInCurrentTransactionAsync(command.AccountId, cancellationToken).ConfigureAwait(false);
            if (snapshot?.ActivePlan is null)
                return Refusal(command, snapshot, RollingPlanDiagnosticCode.SnapshotUnavailable,
                    RollingPlanReason.InvalidInput, "Retry", RollingPlanOutcome.ServiceUnavailable, retryable: true);
            if (command.TimeZoneId is not null &&
                !string.Equals(command.TimeZoneId, snapshot.TimeZoneId, StringComparison.Ordinal))
                return Refusal(command, snapshot, RollingPlanDiagnosticCode.StaleTimeZone,
                    RollingPlanReason.TimeZoneRequired, "Reload", RollingPlanOutcome.Unsolved, retryable: true);
            if (command.ActivePlanVersion is { } expectedVersion && expectedVersion != snapshot.ActivePlan.Version)
                return Refusal(command, snapshot, RollingPlanDiagnosticCode.StalePlanVersion,
                    RollingPlanReason.StaleSafetyVersion, "Reload", RollingPlanOutcome.Unsolved, retryable: true);
            if (command.CatalogVersion is not null &&
                !string.Equals(command.CatalogVersion, snapshot.CatalogVersion, StringComparison.Ordinal))
                return Refusal(command, snapshot, RollingPlanDiagnosticCode.StaleCatalogVersion,
                    RollingPlanReason.StaleCatalogVersion, "Reload", RollingPlanOutcome.Unsolved, retryable: true);
            if (command.EvidenceFingerprint is not null &&
                !string.Equals(command.EvidenceFingerprint, snapshot.EvidenceFingerprint, StringComparison.Ordinal))
                return Refusal(command, snapshot, RollingPlanDiagnosticCode.StaleEvidenceVersion,
                    RollingPlanReason.StaleEvidenceVersion, "Reload", RollingPlanOutcome.Unsolved, retryable: true);

            return command.Apply is { } apply
                ? await ApplyAsync(command, snapshot, apply, now, cancellationToken).ConfigureAwait(false)
                : await UndoAsync(command, snapshot, command.Undo!, now, cancellationToken).ConfigureAwait(false);
        });

    private async Task<RollingPlanResolutionResponse> ApplyAsync(OccurrenceAdjustmentCommitCommand command,
        RollingPlanStoreSnapshot snapshot, OccurrenceAdjustmentIntent intent, DateTime now,
        CancellationToken cancellationToken)
    {
        var model = await ReadAsync(command.AccountId, intent.DayId, intent.PlanId, intent.RevisionId, intent.Kind,
            intent.TargetDurationSeconds, intent.PlanningSessionIndex, intent.SlotId, intent.SwapExerciseId,
            cancellationToken).ConfigureAwait(false);
        if (model is null) return StaleOccurrence(command, snapshot);

        var projection = OccurrencePrescriptionRule.Project(model.Baseline, model.Facts, model.ActiveEdit);
        var request = new OccurrenceRequest(ParseIntent(intent.Kind), intent.TargetDurationSeconds,
            intent.PlanningSessionIndex, intent.SlotId, model.Swap);
        var proposal = OccurrencePrescriptionRule.Propose(model.Baseline, model.Facts, model.ActiveEdit, request);
        if (projection.Status != OccurrenceProjectionStatus.Available || proposal.Status != OccurrenceProjectionStatus.Available)
        {
            var status = proposal.Status != OccurrenceProjectionStatus.Available ? proposal.Status : projection.Status;
            return status == OccurrenceProjectionStatus.Stale
                ? StaleOccurrence(command, snapshot)
                : Refusal(command, snapshot, RollingPlanDiagnosticCode.Unsolved,
                    OccurrencePrescriptionRule.Reason(status),
                    status == OccurrenceProjectionStatus.Unsafe ? "ReviewSafety" : "ReviewConstraints",
                    RollingPlanOutcome.Unsolved, requiresSafety: status == OccurrenceProjectionStatus.Unsafe);
        }
        if (projection.BaselineFingerprint is null || proposal.ProposalFingerprint is null ||
            proposal.BeforeSeconds is null || proposal.AfterSeconds is null)
            return StaleOccurrence(command, snapshot);

        var existing = await dbContext.OccurrencePrescriptionAdjustments
            .SingleOrDefaultAsync(row => row.UserId == command.AccountId && row.WorkoutDayId == intent.DayId,
                cancellationToken).ConfigureAwait(false);
        var adjustmentId = Guid.NewGuid();
        var version = checked((existing?.OccurrenceVersion ?? 0) + 1);
        var before = ToPrescription(proposal.Before, proposal.BeforeSeconds);
        var after = ToPrescription(proposal.After, proposal.AfterSeconds);
        if (existing is null)
        {
            dbContext.OccurrencePrescriptionAdjustments.Add(new OccurrencePrescriptionAdjustmentRecord
            {
                UserId = command.AccountId,
                WorkoutDayId = intent.DayId,
                PlanId = intent.PlanId,
                SourceId = intent.DayId,
                RevisionId = intent.RevisionId,
                AdjustmentId = adjustmentId,
                OccurrenceVersion = version,
                SchemaVersion = 1,
                Kind = intent.Kind,
                Status = Active,
                BaselineFingerprint = projection.BaselineFingerprint,
                ProposalFingerprint = proposal.ProposalFingerprint,
                BeforePrescription = before,
                AfterPrescription = after,
                CreatedAtUtc = now
            });
        }
        else
        {
            existing.PlanId = intent.PlanId;
            existing.SourceId = intent.DayId;
            existing.RevisionId = intent.RevisionId;
            existing.AdjustmentId = adjustmentId;
            existing.OccurrenceVersion = version;
            existing.SchemaVersion = 1;
            existing.Kind = intent.Kind;
            existing.Status = Active;
            existing.BaselineFingerprint = projection.BaselineFingerprint;
            existing.ProposalFingerprint = proposal.ProposalFingerprint;
            existing.BeforePrescription = before;
            existing.AfterPrescription = after;
            existing.CreatedAtUtc = now;
            existing.UndoneAtUtc = null;
        }

        var newEdit = new OccurrenceActiveEdit(adjustmentId, version, projection.BaselineFingerprint,
            proposal.After, IsUndone: false);
        var effective = OccurrencePrescriptionRule.Project(model.Baseline, model.Facts, newEdit);
        var receipt = new RollingOccurrenceAdjustmentReceipt("Applied", intent.Kind, intent.DayId, intent.PlanId,
            intent.RevisionId, adjustmentId, version, projection.BaselineFingerprint, proposal.ProposalFingerprint,
            proposal.EffectiveStamp, effective.EffectiveStamp, Replayed: false, CanUndo: true,
            proposal.Before, proposal.BeforeSeconds, proposal.After, proposal.AfterSeconds);
        return await CommitAsync(command, snapshot, intent.DayId, adjustmentId, receipt, now, [proposal.ReasonCode],
            cancellationToken).ConfigureAwait(false);
    }

    private async Task<RollingPlanResolutionResponse> UndoAsync(OccurrenceAdjustmentCommitCommand command,
        RollingPlanStoreSnapshot snapshot, OccurrenceAdjustmentUndo undo, DateTime now,
        CancellationToken cancellationToken)
    {
        var model = await ReadAsync(command.AccountId, undo.DayId, undo.PlanId, undo.RevisionId, null, null, null,
            null, null, cancellationToken).ConfigureAwait(false);
        if (model is null) return StaleOccurrence(command, snapshot);

        var projection = OccurrencePrescriptionRule.Project(model.Baseline, model.Facts, model.ActiveEdit);
        if (projection.Status != OccurrenceProjectionStatus.Available)
            return projection.Status == OccurrenceProjectionStatus.Stale
                ? StaleOccurrence(command, snapshot)
                : Refusal(command, snapshot, RollingPlanDiagnosticCode.Unsolved,
                    OccurrencePrescriptionRule.Reason(projection.Status), "ReviewConstraints",
                    RollingPlanOutcome.Unsolved);
        if (model.ActiveEdit is not { IsUndone: false } edit)
            return Refusal(command, snapshot, RollingPlanDiagnosticCode.Unsolved, RollingPlanReason.AdjustmentNotFound,
                "ReviewConstraints", RollingPlanOutcome.Unsolved);
        if (edit.AdjustmentId != undo.AdjustmentId || edit.Version != undo.ExpectedVersion)
            return StaleOccurrence(command, snapshot);
        if (model.Facts.IsStarted)
            return Refusal(command, snapshot, RollingPlanDiagnosticCode.Unsolved,
                OccurrencePrescriptionRule.Reason(OccurrenceProjectionStatus.Started), "ReviewConstraints",
                RollingPlanOutcome.Unsolved);

        // Restoring the baseline must itself still be safe; an unsafe original is never brought back.
        var restored = OccurrencePrescriptionRule.Project(model.Baseline, model.Facts, null);
        if (restored.Status != OccurrenceProjectionStatus.Available)
            return restored.Status == OccurrenceProjectionStatus.Stale
                ? StaleOccurrence(command, snapshot)
                : Refusal(command, snapshot, RollingPlanDiagnosticCode.Unsolved,
                    OccurrencePrescriptionRule.Reason(restored.Status), "ReviewConstraints",
                    RollingPlanOutcome.Unsolved);
        if (model.Facts.RequiresSafetyReview || model.Facts.HasRedFlag ||
            restored.Baseline.Any(slot => model.Facts.BlockedExerciseIds.Contains(slot.ExerciseId)))
            return Refusal(command, snapshot, RollingPlanDiagnosticCode.Unsolved, RollingPlanReason.SafetyReviewRequired,
                "ReviewSafety", RollingPlanOutcome.Unsolved, requiresSafety: true);

        var existing = await dbContext.OccurrencePrescriptionAdjustments
            .SingleOrDefaultAsync(row => row.UserId == command.AccountId && row.WorkoutDayId == undo.DayId,
                cancellationToken).ConfigureAwait(false);
        if (existing is null || !string.Equals(existing.Status, Active, StringComparison.Ordinal) ||
            existing.AdjustmentId != undo.AdjustmentId || existing.OccurrenceVersion != undo.ExpectedVersion)
            return StaleOccurrence(command, snapshot);

        existing.Status = Undone;
        existing.OccurrenceVersion = checked(existing.OccurrenceVersion + 1);
        existing.UndoneAtUtc = now;
        var receipt = new RollingOccurrenceAdjustmentReceipt("Undone", existing.Kind, undo.DayId, existing.PlanId,
            existing.RevisionId, existing.AdjustmentId, existing.OccurrenceVersion, existing.BaselineFingerprint,
            existing.ProposalFingerprint, projection.EffectiveStamp, restored.EffectiveStamp, Replayed: false,
            CanUndo: false, projection.Effective, projection.EffectiveSeconds, restored.Effective,
            restored.EffectiveSeconds);
        return await CommitAsync(command, snapshot, undo.DayId, null, receipt, now, [RollingPlanReason.UndoApplied],
            cancellationToken).ConfigureAwait(false);
    }

    private async Task<RollingPlanResolutionResponse> CommitAsync(OccurrenceAdjustmentCommitCommand command,
        RollingPlanStoreSnapshot snapshot, Guid targetDayId, Guid? activeAdjustmentId,
        RollingOccurrenceAdjustmentReceipt receipt, DateTime now, IReadOnlyList<string> reasons,
        CancellationToken cancellationToken)
    {
        var response = new RollingPlanResolutionResponse(
            RollingPlanContract.Version,
            RollingPlanResolutionOutcome.Adapted,
            "StartSession",
            reasons,
            false,
            snapshot.ActivePlan!.PlanId,
            snapshot.ActivePlan.RevisionId,
            snapshot.ActivePlan.Version,
            command.LocalDate,
            snapshot.TimeZoneId,
            null,
            null,
            snapshot.PendingWriteId,
            null,
            RollingPlanDiagnosticCode.Adapted)
        {
            Strategy = new RollingPlanStrategyDto(snapshot.Strategy.Goal, snapshot.Strategy.StrengthStyle,
                snapshot.Strategy.DaysPerWeek, snapshot.Strategy.SessionMinutes, snapshot.Strategy.DefaultWorkingSets,
                snapshot.Strategy.IsBeginner),
            Cycle = new RollingPlanCycleDto(snapshot.Cycle.StableWeekIndex, snapshot.Cycle.RecoveryWeekIndex,
                snapshot.Cycle.RecoveryWeekIndex is null ? "Stable" : "Recovery"),
            Occurrences = MapOccurrences(snapshot, targetDayId, activeAdjustmentId),
            ActiveSession = snapshot.ActiveSession,
            CatalogVersion = snapshot.CatalogVersion,
            EvidenceFingerprint = snapshot.EvidenceFingerprint,
            IsReadOnly = false,
            SessionStarted = false,
            OccurrenceAdjustment = receipt
        };
        dbContext.WorkoutPlanResolveCommands.Add(new WorkoutPlanResolveCommandRecord
        {
            Id = Guid.NewGuid(),
            UserId = command.AccountId,
            IdempotencyKey = command.IdempotencyKey,
            RequestHash = command.RequestHash,
            ResponseJson = JsonSerializer.Serialize(response, WebJson),
            CreatedAtUtc = now,
            ConcurrencyVersion = 1
        });
        await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await dbContext.Database.CurrentTransaction!.CommitAsync(cancellationToken).ConfigureAwait(false);
        return response;
    }

    private Task<OccurrencePrescriptionReadModel?> ReadAsync(Guid ownerId, Guid dayId, Guid planId, Guid revisionId,
        string? kind, int? targetSeconds, int? planningSessionIndex, string? slotId, int? swapExerciseId,
        CancellationToken cancellationToken) =>
        new OccurrencePrescriptionReader(dbContext, clock).ReadInCurrentTransactionAsync(ownerId,
            new OccurrencePrescriptionReadRequest(dayId, planId, revisionId, kind, targetSeconds,
                planningSessionIndex, slotId, swapExerciseId), cancellationToken);

    private static RollingPlanResolutionResponse StaleOccurrence(OccurrenceAdjustmentCommitCommand command,
        RollingPlanStoreSnapshot? snapshot) =>
        Refusal(command, snapshot, RollingPlanDiagnosticCode.StaleOccurrence, RollingPlanReason.OccurrenceStale,
            "Reload", RollingPlanOutcome.Unsolved, retryable: true);

    private static RollingPlanResolutionResponse Refusal(OccurrenceAdjustmentCommitCommand command,
        RollingPlanStoreSnapshot? snapshot, string diagnostic, string reason, string nextAction,
        RollingPlanOutcome outcome, bool retryable = false, bool requiresSafety = false)
    {
        var plan = snapshot?.ActivePlan;
        return new RollingPlanResolutionResponse(
            RollingPlanContract.Version,
            outcome.ToString(),
            nextAction,
            [reason],
            retryable,
            plan?.PlanId,
            plan?.RevisionId,
            plan?.Version,
            command.LocalDate,
            snapshot?.TimeZoneId ?? command.TimeZoneId ?? string.Empty,
            null,
            null,
            snapshot?.PendingWriteId,
            null,
            diagnostic)
        {
            Strategy = snapshot is null
                ? null
                : new RollingPlanStrategyDto(snapshot.Strategy.Goal, snapshot.Strategy.StrengthStyle,
                    snapshot.Strategy.DaysPerWeek, snapshot.Strategy.SessionMinutes,
                    snapshot.Strategy.DefaultWorkingSets, snapshot.Strategy.IsBeginner),
            Cycle = snapshot is null
                ? null
                : new RollingPlanCycleDto(snapshot.Cycle.StableWeekIndex, snapshot.Cycle.RecoveryWeekIndex,
                    snapshot.Cycle.RecoveryWeekIndex is null ? "Stable" : "Recovery"),
            Occurrences = snapshot is null ? [] : MapOccurrences(snapshot, Guid.Empty, null),
            ActiveSession = snapshot?.ActiveSession,
            CatalogVersion = snapshot?.CatalogVersion,
            EvidenceFingerprint = snapshot?.EvidenceFingerprint,
            IsReadOnly = false,
            SessionStarted = false,
            RequiresSafetyReview = requiresSafety
        };
    }

    private static IReadOnlyList<RollingPlanOccurrenceDto> MapOccurrences(RollingPlanStoreSnapshot snapshot,
        Guid targetDayId, Guid? activeAdjustmentId) =>
        snapshot.Occurrences.Select(item => new RollingPlanOccurrenceDto(
            item.OccurrenceId,
            null,
            item.LocalDate,
            item.OriginalLocalDate,
            null,
            item.IsRest ? "Rest" : "Strength",
            item.IsOptional,
            item.IsPriority,
            item.IsRest,
            item.IsStarted,
            false,
            item.IsStarted ? "Started" : "Scheduled",
            item.IsRest ? null : item.Sets > 0 ? item.Sets : null,
            "Keep",
            RollingPlanReason.PlanCurrent)
        {
            AdjustmentId = item.OccurrenceId == targetDayId ? activeAdjustmentId : item.AdjustmentId
        }).ToArray();

    private static OccurrenceIntent ParseIntent(string kind) => kind switch
    {
        RollingAdjustmentKind.Shorter => OccurrenceIntent.Shorter,
        RollingAdjustmentKind.EasierVariation => OccurrenceIntent.EasierVariation,
        _ => OccurrenceIntent.SafeSwap
    };

    private static OccurrencePrescriptionV1 ToPrescription(IReadOnlyList<OccurrencePrescriptionSlot> slots,
        OccurrenceComponentSeconds seconds) => new(
        slots.Select(slot => new OccurrenceSlotV1(slot.PlanningSessionIndex, slot.SlotId, slot.SourceExerciseId,
            slot.ExerciseId, slot.WarmupSets, slot.WorkingSets, slot.MinReps, slot.MaxReps, slot.TargetRir,
            slot.RestSeconds, slot.LoadKg, slot.LoadStatus, null, slot.Unilateral)).ToArray(),
        new OccurrenceTimingV1(seconds.Preparation, seconds.Setup, seconds.Warmup, seconds.Work, seconds.Rest,
            seconds.Transition, seconds.Cooldown, seconds.Uncertainty, seconds.MandatoryCardio, seconds.OptionalWalking));

    private static RollingPlanResolutionResponse? Deserialize(string json)
    {
        try { return JsonSerializer.Deserialize<RollingPlanResolutionResponse>(json, WebJson); }
        catch (JsonException) { return null; }
    }
}
