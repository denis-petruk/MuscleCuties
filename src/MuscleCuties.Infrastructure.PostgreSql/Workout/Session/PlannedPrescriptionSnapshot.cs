using System.Diagnostics;
using MuscleCuties.Core.Domain.Workout.Planning;
using MuscleCuties.Infrastructure.PostgreSql.Models.App;
using MuscleCuties.UseCases.Features.Workout.Planning;

namespace MuscleCuties.Infrastructure.PostgreSql.Workout.Session;

/// <summary>A day's prescription frozen as it was planned. Stored as JSON next to the live rows so a session can be judged
/// against what was actually prescribed, even after the plan changed.</summary>
internal sealed record PlannedPrescriptionSnapshot(Guid DayId, string Name, string WorkoutType,
    int? ActivityTypeId, decimal? PlannedMainDurationMinutes, IReadOnlyList<PlannedExerciseSnapshot> Exercises)
{
    /// <summary>The activity day's own prescription, set only for non-strength days.</summary>
    public string? ActivityPrescriptionJson { get; init; }
    /// <summary>Why the dose was adjusted for that day, as a code the client translates.</summary>
    public string? DoseAdjustmentReasonCode { get; init; }
    /// <summary>The policy version that produced the adjustment, so an old decision can be told from a current one.</summary>
    public string? DoseAdjustmentPolicyVersion { get; init; }
    /// <summary>The check-in revision the adjustment read, so a newer check-in invalidates it.</summary>
    public long? DoseAdjustmentCheckInRevision { get; init; }
    /// <summary>The phase the adjustment was made for.</summary>
    public string? DoseAdjustmentCyclePhase { get; init; }
    /// <summary>Whether the phase was logged or projected, which is what the client shows as confidence.</summary>
    public string? DoseAdjustmentPhaseProvenance { get; init; }
    /// <summary>How sure the phase was, kept with the adjustment rather than recomputed later.</summary>
    public string? DoseAdjustmentConfidence { get; init; }
    /// <summary>The full explanation code for the session-level response adjustment.</summary>
    public string? DoseAdjustmentExplanationCode { get; init; }
    /// <summary>Working sets before the session-level response adjustment.</summary>
    public int? DoseAdjustmentBeforeWorkingSets { get; init; }
    /// <summary>Working sets after the session-level response adjustment.</summary>
    public int? DoseAdjustmentAfterWorkingSets { get; init; }
    /// <summary>The response-history inputs that decide whether an overlay is still current.</summary>
    public string? ResponseHistoryFingerprint { get; init; }
    /// <summary>The version-2 generation record, present only for days produced by that planner.</summary>
    public GenerationSessionV2? GenerationV2 { get; init; }
    /// <summary>The inspected effective occurrence stamp frozen when the session started.</summary>
    public string? OccurrenceStamp { get; init; }
    /// <summary>The active occurrence adjustment identity frozen into this session, when one was applied.</summary>
    public Guid? OccurrenceAdjustmentId { get; init; }
    /// <summary>The occurrence adjustment version frozen into this session, when one was applied.</summary>
    public long? OccurrenceAdjustmentVersion { get; init; }
    /// <summary>The exercise rows split out of a superset for this day, so the pairing can be rebuilt.</summary>
    public IReadOnlyList<Guid> SplitSupersetWorkoutDayExerciseIds { get; init; } = [];
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    /// <summary>Serializes the snapshot for storage.</summary>
    public string Serialize() => JsonSerializer.Serialize(this, JsonOptions);
    /// <summary>Reads a stored snapshot, answering null for empty or unreadable JSON so a corrupt row degrades to "no snapshot"
    /// instead of failing the session.</summary>
    public static PlannedPrescriptionSnapshot? Deserialize(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try { return JsonSerializer.Deserialize<PlannedPrescriptionSnapshot>(json, JsonOptions); }
        catch (JsonException)
        {
            Trace.WriteLine("[PlannedPrescriptionSnapshot] Malformed prescription snapshot JSON; returning null.");
            return null;
        }
    }
}

/// <summary>One exercise as prescribed in a snapshot, carrying the prescription fields the live row may since have changed.</summary>
internal sealed record PlannedExerciseSnapshot(Guid Id, int ExerciseId, int Sets, int OptionalSets, int Reps,
    int? DurationSeconds, bool IsOptional)
{
    /// <summary>The effort target, in reps left in reserve, rather than a weight.</summary>
    public int? TargetRepetitionsInReserve { get; init; }
    /// <summary>The planning slot it filled, so a substitute can be placed in the same slot.</summary>
    public string? PlanningSlotId { get; init; }
    /// <summary>The superset it belongs to; exercises sharing it are performed back to back.</summary>
    public int? SupersetGroupId { get; init; }
    /// <summary>Whether the work is per side, which doubles its duration.</summary>
    public bool IsUnilateral { get; init; }
    /// <summary>The warm-up sets prescribed before the working sets; they are not counted as volume.</summary>
    public int WarmUpSets { get; init; }
    /// <summary>The bottom of the rep range, which is where load is reduced.</summary>
    public int MinRepetitions { get; init; }
    /// <summary>The top of the rep range, which is where load increases.</summary>
    public int MaxRepetitions { get; init; }
    /// <summary>The rest prescribed after each set, in seconds.</summary>
    public int RestSeconds { get; init; }
    /// <summary>Whether the load was prescribed, held or unknown — the reason a weight may be absent.</summary>
    public string? LoadStatus { get; init; }
    /// <summary>The prescribed load in kilograms; null when no load was prescribed.</summary>
    public decimal? PrescribedLoadKg { get; init; }
    /// <summary>Working sets before the response policy set change, for display.</summary>
    public int? ResponseBeforeWorkingSets { get; init; }
    /// <summary>Working sets after the response policy set change, for display.</summary>
    public int? ResponseAfterWorkingSets { get; init; }
    /// <summary>Full explanation key produced by the response policy.</summary>
    public string? ResponseExplanationCode { get; init; }
    /// <summary>Policy effort target in reps left in reserve.</summary>
    public int? ResponseTargetRir { get; init; }
    /// <summary>Policy upper effort bound in reps left in reserve.</summary>
    public int? ResponseMaxRir { get; init; }
    /// <summary>Builds the snapshot from a stored workout day exercise.</summary>
    public static PlannedExerciseSnapshot FromRecord(WorkoutDayExerciseRecord exercise) =>
        new(exercise.Id, exercise.ExerciseId, exercise.Sets, exercise.OptionalSets, exercise.Reps,
            exercise.DurationSeconds, exercise.IsOptional)
        {
            TargetRepetitionsInReserve = exercise.TargetRepetitionsInReserve,
            PlanningSlotId = exercise.PlanningSlotId
        };

    /// <summary>The live row this snapshot prescribes, rebuilt under the given owner and day; only the fields the snapshot
    /// carries are restored.</summary>
    public WorkoutDayExerciseRecord ToRecord(Guid userId, Guid dayId) => new()
    {
        Id = Id,
        UserId = userId,
        WorkoutDayId = dayId,
        ExerciseId = ExerciseId,
        Sets = Sets,
        OptionalSets = OptionalSets,
        Reps = Reps,
        DurationSeconds = DurationSeconds,
        IsOptional = IsOptional,
        TargetRepetitionsInReserve = TargetRepetitionsInReserve,
        PlanningSlotId = PlanningSlotId
    };
}

/// <summary>Freezes the one effective occurrence prescription derived by the P13 projection into both the relational exercise snapshot and the frozen V2 session, so both representations carry the same slot, exercise, dose, rest, load and timing.</summary>
internal static class OccurrencePrescriptionFreeze
{
    /// <summary>
    ///     The slot identity of a stored day exercise. Rows written before planning_slot_id was populated have no
    ///     slot, so their own id stands in; the reader and the freeze must use this same identity.
    /// </summary>
    internal static string SlotIdFor(WorkoutDayExerciseRecord row) =>
        string.IsNullOrWhiteSpace(row.PlanningSlotId) ? $"legacy-{row.Id:N}" : row.PlanningSlotId;

    internal static (bool Applied, PlannedPrescriptionSnapshot Snapshot) Apply(
        PlannedPrescriptionSnapshot snapshot,
        OccurrenceBaseline baseline,
        OccurrenceProjection projection,
        IReadOnlyList<WorkoutDayExerciseRecord> rows,
        IReadOnlyDictionary<int, string> exerciseNames,
        Guid? adjustmentId,
        long? adjustmentVersion)
    {
        if (projection.Status != OccurrenceProjectionStatus.Available || projection.EffectiveStamp is null)
            return (false, snapshot);
        var rowBySlot = new Dictionary<(int Index, string Slot), WorkoutDayExerciseRecord>();
        foreach (var row in rows)
        {
            if (row.IsRemovedByReadiness) continue;
            if (!rowBySlot.TryAdd((row.PlanningSessionIndex ?? 0, SlotIdFor(row)), row)) return (false, snapshot);
        }
        var existingBySlot = new Dictionary<(int Index, string Slot), PlannedExerciseSnapshot>();
        foreach (var exercise in snapshot.Exercises ?? [])
        {
            if (exercise is null) continue;
            var row = rows.FirstOrDefault(item => item.Id == exercise.Id);
            if (row is null) continue;
            existingBySlot[(row.PlanningSessionIndex ?? 0, SlotIdFor(row))] = exercise;
        }
        var baselineBySlot = new Dictionary<(int Index, string Slot), OccurrencePrescriptionSlot>();
        foreach (var slot in baseline.Slots) baselineBySlot[(slot.PlanningSessionIndex, slot.SlotId)] = slot;

        var frozen = new List<PlannedExerciseSnapshot>();
        foreach (var slot in projection.Effective)
        {
            var key = (slot.PlanningSessionIndex, slot.SlotId);
            if (!rowBySlot.TryGetValue(key, out var row) || !baselineBySlot.TryGetValue(key, out var original))
                return (false, snapshot);
            var existing = existingBySlot.GetValueOrDefault(key) ?? PlannedExerciseSnapshot.FromRecord(row);
            var exerciseChanged = slot.ExerciseId != original.ExerciseId || existing.ExerciseId != original.ExerciseId;
            var loadChanged = slot.LoadKg != original.LoadKg ||
                !string.Equals(slot.LoadStatus, original.LoadStatus, StringComparison.Ordinal);
            frozen.Add(existing with
            {
                ExerciseId = exerciseChanged ? slot.ExerciseId : existing.ExerciseId,
                Sets = slot.WorkingSets != original.WorkingSets || existing.Sets == 0 ? slot.WorkingSets : existing.Sets,
                Reps = existing.Reps == 0 ? slot.MinReps : existing.Reps,
                DurationSeconds = slot.DurationSeconds != original.DurationSeconds || existing.DurationSeconds is null
                    ? slot.DurationSeconds : existing.DurationSeconds,
                TargetRepetitionsInReserve = slot.TargetRir != original.TargetRir
                    ? slot.TargetRir
                    : existing.TargetRepetitionsInReserve ?? slot.TargetRir,
                PlanningSlotId = slot.SlotId,
                WarmUpSets = slot.WarmupSets != original.WarmupSets ? slot.WarmupSets : existing.WarmUpSets,
                MinRepetitions = slot.MinReps != original.MinReps || existing.MinRepetitions == 0
                    ? slot.MinReps : existing.MinRepetitions,
                MaxRepetitions = slot.MaxReps != original.MaxReps || existing.MaxRepetitions == 0
                    ? slot.MaxReps : existing.MaxRepetitions,
                RestSeconds = slot.RestSeconds != original.RestSeconds || existing.RestSeconds == 0
                    ? slot.RestSeconds : existing.RestSeconds,
                IsUnilateral = slot.Unilateral != original.Unilateral ? slot.Unilateral : existing.IsUnilateral,
                LoadStatus = loadChanged || string.IsNullOrWhiteSpace(existing.LoadStatus)
                    ? slot.LoadStatus : existing.LoadStatus,
                PrescribedLoadKg = loadChanged || existing.PrescribedLoadKg is null
                    ? slot.LoadKg : existing.PrescribedLoadKg
            });
        }

        GenerationSessionV2? generation = snapshot.GenerationV2;
        if (generation is not null)
        {
            var updated = generation.Exercises.ToArray();
            if (updated.Length != projection.Effective.Count) return (false, snapshot);
            foreach (var slot in projection.Effective)
            {
                var key = (slot.PlanningSessionIndex, slot.SlotId);
                if (!baselineBySlot.TryGetValue(key, out var original)) return (false, snapshot);
                var index = Array.FindIndex(updated, item => string.Equals(item.SlotId, slot.SlotId, StringComparison.Ordinal) &&
                    (item.ExerciseId == original.ExerciseId || item.ExerciseId == slot.ExerciseId));
                if (index < 0) index = Array.FindIndex(updated, item => string.Equals(item.SlotId, slot.SlotId, StringComparison.Ordinal));
                if (index < 0) return (false, snapshot);
                var current = updated[index];
                var exerciseChanged = slot.ExerciseId != original.ExerciseId || current.ExerciseId != original.ExerciseId;
                var loadChanged = slot.LoadKg != original.LoadKg ||
                    !string.Equals(slot.LoadStatus, original.LoadStatus, StringComparison.Ordinal);
                updated[index] = current with
                {
                    ExerciseId = exerciseChanged ? slot.ExerciseId : current.ExerciseId,
                    ExerciseName = slot.ExerciseId != original.ExerciseId && exerciseNames.TryGetValue(slot.ExerciseId, out var name)
                        ? name : current.ExerciseName,
                    WorkingSets = slot.WorkingSets != original.WorkingSets || current.WorkingSets == 0
                        ? slot.WorkingSets : current.WorkingSets,
                    MinRepetitions = slot.MinReps != original.MinReps || current.MinRepetitions == 0
                        ? slot.MinReps : current.MinRepetitions,
                    MaxRepetitions = slot.MaxReps != original.MaxReps || current.MaxRepetitions == 0
                        ? slot.MaxReps : current.MaxRepetitions,
                    TargetRir = slot.TargetRir != original.TargetRir ? slot.TargetRir ?? current.TargetRir : current.TargetRir,
                    RestSeconds = slot.RestSeconds != original.RestSeconds || current.RestSeconds == 0
                        ? slot.RestSeconds : current.RestSeconds,
                    WarmUpSets = slot.WarmupSets != original.WarmupSets ? slot.WarmupSets : current.WarmUpSets,
                    IsUnilateral = slot.Unilateral != original.Unilateral ? slot.Unilateral : current.IsUnilateral,
                    LoadStatus = loadChanged || string.IsNullOrWhiteSpace(current.LoadStatus)
                        ? slot.LoadStatus : current.LoadStatus,
                    PrescribedLoadKg = loadChanged || current.PrescribedLoadKg is null
                        ? slot.LoadKg : current.PrescribedLoadKg,
                    SlotId = string.IsNullOrWhiteSpace(current.SlotId) ? slot.SlotId : current.SlotId
                };
            }
            generation = generation with { Exercises = updated };
        }

        return (true, snapshot with
        {
            Exercises = frozen,
            GenerationV2 = generation,
            OccurrenceStamp = projection.EffectiveStamp,
            OccurrenceAdjustmentId = adjustmentId,
            OccurrenceAdjustmentVersion = adjustmentVersion
        });
    }
}
