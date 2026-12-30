namespace MuscleCuties.Infrastructure.PostgreSql.Models.App;

/// <summary>One idempotent rolling-plan resolve command, keyed once per account and caller key.</summary>
public sealed class WorkoutPlanResolveCommandRecord : ITenantRecord
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    public string IdempotencyKey { get; set; } = string.Empty;
    public string RequestHash { get; set; } = string.Empty;
    public string ResponseJson { get; set; } = "{}";
    public DateTime CreatedAtUtc { get; set; }
    public int ConcurrencyVersion { get; set; } = 1;
}

/// <summary>Append-only snapshot of one rolling decision and its plan/revision identity.</summary>
public sealed class WorkoutPlanSnapshotRecord : ITenantRecord
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    public Guid PlanId { get; set; }
    public Guid RevisionId { get; set; }
    public int Version { get; set; }
    public string Fingerprint { get; set; } = string.Empty;
    public string DecisionJson { get; set; } = "{}";
    public DateTime CreatedAtUtc { get; set; }
}

/// <summary>One-off occurrence override kept separate from recurring future preferences.</summary>
public sealed class WorkoutPlanOccurrenceOverrideRecord : ITenantRecord
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    public Guid OccurrenceId { get; set; }
    public string Kind { get; set; } = string.Empty;
    public DateOnly? TargetDate { get; set; }
    public Guid AdjustmentId { get; set; }
    public Guid? TargetAdjustmentId { get; set; }
    public DateTime CreatedAtUtc { get; set; }
}


/// <summary>One owner/day edit or its retained Undo tombstone. The command compares and advances the version.</summary>
public sealed class OccurrencePrescriptionAdjustmentRecord
{
    public Guid UserId { get; set; }
    public Guid WorkoutDayId { get; set; }
    public Guid PlanId { get; set; }
    public Guid SourceId { get; set; }
    public Guid RevisionId { get; set; }
    public Guid AdjustmentId { get; set; }
    public long OccurrenceVersion { get; set; }
    public int SchemaVersion { get; set; }
    public required string Kind { get; set; }
    public required string Status { get; set; }
    public required string BaselineFingerprint { get; set; }
    public required string ProposalFingerprint { get; set; }
    public required OccurrencePrescriptionV1 BeforePrescription { get; set; }
    public required OccurrencePrescriptionV1 AfterPrescription { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public DateTime? UndoneAtUtc { get; set; }
}

/// <summary>Stable slot and both catalog identities; the ordered before/after sets also represent removed slots.</summary>
public sealed record OccurrenceSlotV1(int PlanningSessionIndex, string SlotId, int SourceExerciseId,
    int ExerciseId, int WarmupSets, int WorkingSets, int MinReps, int MaxReps, int? TargetRir, int RestSeconds,
    decimal? LoadKg, string LoadStatus, int? SupersetGroupId, bool Unilateral);

/// <summary>Seconds are stored without rounding. Optional walking is not strength time.</summary>
public sealed record OccurrenceTimingV1(decimal Preparation, decimal Setup, decimal Warmup, decimal Work,
    decimal Rest, decimal Transition, decimal Cooldown, decimal Uncertainty, decimal MandatoryCardio, decimal OptionalWalking);

public sealed record OccurrencePrescriptionV1(OccurrenceSlotV1[] Slots, OccurrenceTimingV1 Timing)
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow,
        RespectNullableAnnotations = true, RespectRequiredConstructorParameters = true,
        NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.Strict
    };

    private OccurrencePrescriptionV1 Checked()
    {
        if (Slots is not { Length: > 0 and <= 128 } || Timing is null ||
            Slots.Any(s => s is null || s.PlanningSessionIndex < 0 || string.IsNullOrWhiteSpace(s.SlotId) ||
                s.SlotId.Length > 128 || s.SourceExerciseId <= 0 || s.ExerciseId <= 0 ||
                s.WarmupSets < 0 || s.WorkingSets <= 0 || s.MinReps <= 0 || s.MaxReps < s.MinReps ||
                s.TargetRir < 0 || s.RestSeconds < 0 || s.LoadKg < 0 || string.IsNullOrWhiteSpace(s.LoadStatus) ||
                s.LoadStatus.Length > 64) ||
            Slots.Select(s => (s.PlanningSessionIndex, s.SlotId)).Distinct().Count() != Slots.Length ||
            Timing is { Preparation: < 0 } or { Setup: < 0 } or { Warmup: < 0 } or { Work: < 0 } or
                { Rest: < 0 } or { Transition: < 0 } or { Cooldown: < 0 } or { Uncertainty: < 0 } or
                { MandatoryCardio: < 0 } or { OptionalWalking: < 0 })
            throw new JsonException("Invalid occurrence prescription.");
        return this;
    }

    internal string Encode() => JsonSerializer.Serialize(Checked(), Options);

    internal static OccurrencePrescriptionV1 Decode(string json) =>
        (JsonSerializer.Deserialize<OccurrencePrescriptionV1>(json, Options) ??
            throw new JsonException("Missing occurrence prescription.")).Checked();
}
