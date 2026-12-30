using System.Data;
using Microsoft.EntityFrameworkCore;
using MuscleCuties.Core.Domain.Workout.Planning;
using MuscleCuties.Infrastructure.PostgreSql.Models.App;
using MuscleCuties.UseCases.Features.Workout.Planning;
using MuscleCuties.UseCases.Features.Workout.Planning.Contracts;

namespace MuscleCuties.Infrastructure.PostgreSql.Workout.Planning;

/// <summary>The single read of one occurrence, including its active edit or tombstone. Every query is
/// no-tracking inside one tenant snapshot that is rolled back; it never reconciles readiness or writes.</summary>
public sealed class OccurrencePrescriptionReader(PostgresDbContext dbContext, TimeProvider? clock = null)
    : IOccurrencePrescriptionReader
{
    private const string UnstoredLoad = "NotPrescribed";

    public Task<OccurrencePrescriptionReadModel?> ReadAsync(Guid ownerId, OccurrencePrescriptionReadRequest request,
        CancellationToken cancellationToken) =>
        dbContext.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            dbContext.ChangeTracker.Clear();
            await using var transaction = await dbContext.Database
                .BeginTransactionAsync(IsolationLevel.RepeatableRead, cancellationToken).ConfigureAwait(false);
            await PostgresTenantContext.SetForCurrentTransactionAsync(dbContext, ownerId, cancellationToken)
                .ConfigureAwait(false);
            var model = await ReadInCurrentTransactionAsync(ownerId, request, cancellationToken).ConfigureAwait(false);
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            return model;
        });

    internal async Task<OccurrencePrescriptionReadModel?> ReadInCurrentTransactionAsync(Guid ownerId,
        OccurrencePrescriptionReadRequest request, CancellationToken cancellationToken)
    {
        var day = await dbContext.WorkoutDays.AsNoTracking()
            .SingleOrDefaultAsync(row => row.UserId == ownerId && row.Id == request.DayId, cancellationToken)
            .ConfigureAwait(false);
        var plan = await dbContext.WorkoutPlans.AsNoTracking()
            .SingleOrDefaultAsync(row => row.UserId == ownerId && row.Id == request.PlanId && row.IsActive,
                cancellationToken).ConfigureAwait(false);
        if (day is null || plan is null || day.WorkoutPlanId != plan.Id || day.IsRemovedByUserAdjustment ||
            day.IsRemovedByReadiness) return null;
        // Same revision identity the rolling snapshot reports for this plan.
        var revisionId = await dbContext.WorkoutPlanSnapshots.AsNoTracking()
                .Where(row => row.UserId == ownerId && row.PlanId == plan.Id)
                .OrderByDescending(row => row.CreatedAtUtc).ThenByDescending(row => row.Id)
                .Select(row => (Guid?)row.RevisionId).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false) ??
            await dbContext.WorkoutPlanRevisionsV02.AsNoTracking()
                .Where(row => row.UserId == ownerId && row.PlanId == plan.Id)
                .OrderByDescending(row => row.RevisionNumber)
                .Select(row => (Guid?)row.Id).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false) ??
            plan.Id;
        if (revisionId != request.RevisionId) return null;

        var rows = await dbContext.WorkoutDayExercises.AsNoTracking()
            .Where(row => row.UserId == ownerId && row.WorkoutDayId == day.Id && !row.IsRemovedByReadiness)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var slots = rows.Select(row => new OccurrencePrescriptionSlot(row.PlanningSessionIndex ?? 0,
            MuscleCuties.Infrastructure.PostgreSql.Workout.Session.OccurrencePrescriptionFreeze.SlotIdFor(row), row.InjuryOriginalExerciseId ?? row.ExerciseId, row.ExerciseId, 0,
            row.Sets, row.Reps, row.Reps, row.TargetRepetitionsInReserve,
            OccurrencePrescriptionRule.DefaultRestSeconds(row.Reps), null, UnstoredLoad,
            DurationSeconds: row.DurationSeconds)).ToArray();

        var snapshot = await new PostgresRollingPlanSource(dbContext, clock)
            .LoadInCurrentTransactionAsync(ownerId, cancellationToken).ConfigureAwait(false);
        var restrictions = snapshot?.Restrictions ?? new RollingSafety(true, true, true);
        var started = await dbContext.WorkoutSessionLogs.AsNoTracking()
            .AnyAsync(row => row.UserId == ownerId && !row.IsDeleted && row.PlannedWorkoutDayId == day.Id,
                cancellationToken).ConfigureAwait(false);
        var facts = new OccurrenceFacts(restrictions.IsStale,
            restrictions.RequiresReview || day.IsRemovedBySafety ||
                restrictions.BlockedOccurrenceIds?.Contains(day.Id) == true,
            restrictions.HasUnresolvedPainOrRedFlag, started, new HashSet<int>());

        var edit = await dbContext.OccurrencePrescriptionAdjustments.AsNoTracking()
            .SingleOrDefaultAsync(row => row.UserId == ownerId && row.WorkoutDayId == day.Id, cancellationToken)
            .ConfigureAwait(false);
        var baseline = new OccurrenceBaseline(new OccurrenceKey(ownerId, day.Id, plan.Id, revisionId), slots, 0, 0,
            snapshot?.CatalogVersion ?? string.Empty);
        return new(baseline, facts, edit is null ? null : ToEdit(edit),
            await SwapAsync(ownerId, request, rows, day.ActivityTypeId, cancellationToken).ConfigureAwait(false));
    }

    private static OccurrenceActiveEdit ToEdit(OccurrencePrescriptionAdjustmentRecord edit) =>
        new(edit.AdjustmentId, edit.OccurrenceVersion, edit.BaselineFingerprint,
            edit.AfterPrescription.Slots.Select(slot => new OccurrencePrescriptionSlot(slot.PlanningSessionIndex,
                slot.SlotId, slot.SourceExerciseId, slot.ExerciseId, slot.WarmupSets, slot.WorkingSets, slot.MinReps,
                slot.MaxReps, slot.TargetRir, slot.RestSeconds, slot.LoadKg, slot.LoadStatus, slot.Unilateral))
                .ToArray(),
            !string.Equals(edit.Status, "Active", StringComparison.Ordinal));

    // Legality comes from the same reviewed eligibility rule the existing swap uses; the candidate's own load is
    // not stored per occurrence, so it carries none rather than the original weight.
    private async Task<OccurrenceSwapOption?> SwapAsync(Guid ownerId, OccurrencePrescriptionReadRequest request,
        IReadOnlyList<WorkoutDayExerciseRecord> rows, int? activityTypeId, CancellationToken cancellationToken)
    {
        if (request.SwapExerciseId is not { } candidateId) return null;
        var slot = rows.Where(row => (row.PlanningSessionIndex ?? 0) == request.PlanningSessionIndex &&
            string.Equals(row.PlanningSlotId, request.SlotId, StringComparison.Ordinal)).ToArray();
        if (slot.Length != 1) return null;
        var definitions = await dbContext.WorkoutExerciseDefinitions.AsNoTracking()
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var candidate = definitions.FirstOrDefault(definition => definition.Id == candidateId);
        if (candidate is null) return null;
        var eligibility = await ExerciseSwapEligibilitySource.EvaluateAsync(dbContext, ownerId, slot[0].ExerciseId,
            definitions, activityTypeId, cancellationToken).ConfigureAwait(false);
        return new(candidateId, eligibility.Allows(candidateId), candidate.TrainingCatalogVersionV020 is null, null,
            UnstoredLoad);
    }
}
