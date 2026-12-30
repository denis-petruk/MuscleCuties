using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace MuscleCuties.Core.Domain.Workout.Planning;

/// <summary>The one-occurrence change a person asked to inspect.</summary>
public enum OccurrenceIntent
{
    Shorter = 0,
    EasierVariation = 1,
    SafeSwap = 2
}

/// <summary>Whether an occurrence projection or proposal exists; every other value is a typed unavailability.</summary>
public enum OccurrenceProjectionStatus
{
    Available = 0,
    Stale = 1,
    Missing = 2,
    Ambiguous = 3,
    Deprecated = 4,
    NoChange = 5,
    Unsafe = 6,
    DoesNotFit = 7,
    AlreadyAdjusted = 8,
    Started = 9
}

/// <summary>One prescribed slot, keyed by its session index and slot id rather than by row order.</summary>
public sealed record OccurrencePrescriptionSlot(int PlanningSessionIndex, string SlotId, int SourceExerciseId,
    int ExerciseId, int WarmupSets, int WorkingSets, int MinReps, int MaxReps, int? TargetRir, int RestSeconds,
    decimal? LoadKg, string LoadStatus, bool Unilateral = false, int? DurationSeconds = null);

/// <summary>Unrounded seconds per component. Optional walking is counted once and never inside the strength cap.</summary>
public sealed record OccurrenceComponentSeconds(decimal Preparation, decimal Setup, decimal Warmup, decimal Work,
    decimal Rest, decimal Transition, decimal Cooldown, decimal Uncertainty, decimal MandatoryCardio,
    decimal OptionalWalking)
{
    /// <summary>The seconds a requested cap applies to.</summary>
    public decimal Capped => Preparation + Setup + Warmup + Work + Rest + Transition + Cooldown + Uncertainty +
        MandatoryCardio;

    /// <summary>Everything, with optional walking added once.</summary>
    public decimal Total => Capped + OptionalWalking;
}

/// <summary>The exact owner, day and plan lineage an occurrence belongs to.</summary>
public sealed record OccurrenceKey(Guid OwnerId, Guid DayId, Guid PlanId, Guid RevisionId);

/// <summary>The accepted executable prescription of one occurrence.</summary>
public sealed record OccurrenceBaseline(OccurrenceKey Key, IReadOnlyList<OccurrencePrescriptionSlot> Slots,
    int MandatoryCardioSeconds, int OptionalWalkingSeconds, string CatalogVersion);

/// <summary>Safety and lifecycle facts read with the baseline; any blocking fact makes every proposal unavailable.</summary>
public sealed record OccurrenceFacts(bool IsStale, bool RequiresSafetyReview, bool HasRedFlag, bool IsStarted,
    IReadOnlySet<int> BlockedExerciseIds);

/// <summary>The stored edit for the occurrence, either active or a retained tombstone.</summary>
public sealed record OccurrenceActiveEdit(Guid AdjustmentId, long Version, string BaselineFingerprint,
    IReadOnlyList<OccurrencePrescriptionSlot> After, bool IsUndone);

/// <summary>A swap candidate with its own legality and dose guidance; the original weight is never copied.</summary>
public sealed record OccurrenceSwapOption(int ExerciseId, bool IsLegal, bool IsDeprecated, decimal? LoadKg,
    string LoadStatus);

/// <summary>The requested intent. Shorter needs a cap; SafeSwap needs a slot key and a candidate.</summary>
public sealed record OccurrenceRequest(OccurrenceIntent Intent, int? CapSeconds = null,
    int? PlanningSessionIndex = null, string? SlotId = null, OccurrenceSwapOption? Swap = null);

/// <summary>The effective prescription of one occurrence as it would start now.</summary>
public sealed record OccurrenceProjection(OccurrenceProjectionStatus Status, string ReasonCode,
    IReadOnlyList<OccurrencePrescriptionSlot> Baseline, OccurrenceComponentSeconds? BaselineSeconds,
    IReadOnlyList<OccurrencePrescriptionSlot> Effective, OccurrenceComponentSeconds? EffectiveSeconds,
    string? BaselineFingerprint, string? EffectiveStamp, Guid? ActiveAdjustmentId);

/// <summary>One exact before/after proposal bound to its intent and effective stamp, or a typed unavailability.</summary>
public sealed record OccurrenceProposal(OccurrenceProjectionStatus Status, string ReasonCode, OccurrenceIntent Intent,
    IReadOnlyList<OccurrencePrescriptionSlot> Before, OccurrenceComponentSeconds? BeforeSeconds,
    IReadOnlyList<OccurrencePrescriptionSlot> After, OccurrenceComponentSeconds? AfterSeconds,
    string? ProposalFingerprint, string? EffectiveStamp);

/// <summary>Derives the effective projection and one exact proposal for a single occurrence. Pure; never writes.</summary>
public static class OccurrencePrescriptionRule
{
    public const int PreparationSeconds = 60;
    public const int SetupSecondsPerSlot = 30;
    public const int WarmupSecondsPerSet = 45;
    public const int SecondsPerRepetition = 4;
    public const int TransitionSeconds = 60;
    public const int CooldownSeconds = 120;
    public const decimal UncertaintyShare = 0.1m;
    public const int MaximumTargetRir = 5;

    /// <summary>The rest a rep range implies when the stored row carries none, matching the session estimate.</summary>
    public static int DefaultRestSeconds(int reps) => reps <= 8 ? 150 : reps <= 10 ? 120 : 90;

    /// <summary>Exact component seconds for the slots plus the occurrence's cardio and optional walk.</summary>
    public static OccurrenceComponentSeconds Seconds(IReadOnlyList<OccurrencePrescriptionSlot> slots,
        int mandatoryCardioSeconds, int optionalWalkingSeconds)
    {
        decimal setup = 0, warmup = 0, work = 0, rest = 0;
        foreach (var slot in slots)
        {
            setup += SetupSecondsPerSlot;
            warmup += slot.WarmupSets * WarmupSecondsPerSet;
            var perSet = slot.DurationSeconds is { } duration
                ? duration
                : (slot.MinReps + slot.MaxReps) / 2m * SecondsPerRepetition;
            work += slot.WorkingSets * perSet * (slot.Unilateral ? 2 : 1);
            rest += (slot.WorkingSets - 1) * slot.RestSeconds;
        }
        var transition = (decimal)Math.Max(0, slots.Count - 1) * TransitionSeconds;
        var uncertainty = (setup + warmup + work + rest + transition) * UncertaintyShare;
        return new(PreparationSeconds, setup, warmup, work, rest, transition, CooldownSeconds, uncertainty,
            mandatoryCardioSeconds, optionalWalkingSeconds);
    }

    /// <summary>The effective prescription: the active edit when it still matches the baseline, otherwise the baseline.</summary>
    public static OccurrenceProjection Project(OccurrenceBaseline baseline, OccurrenceFacts facts,
        OccurrenceActiveEdit? edit)
    {
        var slots = Canonical(baseline.Slots);
        var invalid = Validate(baseline, slots);
        if (invalid is { } status) return Unavailable(status);
        if (facts.IsStale) return Unavailable(OccurrenceProjectionStatus.Stale);
        var fingerprint = BaselineFingerprint(baseline, slots);
        var seconds = Seconds(slots, baseline.MandatoryCardioSeconds, baseline.OptionalWalkingSeconds);
        var active = edit is { IsUndone: false } ? edit : null;
        if (active is not null && !string.Equals(active.BaselineFingerprint, fingerprint, StringComparison.Ordinal))
            return Unavailable(OccurrenceProjectionStatus.Stale);
        var effective = active is null ? slots : Canonical(active.After);
        if (active is not null && Validate(baseline with { Slots = effective }, effective) is not null)
            return Unavailable(OccurrenceProjectionStatus.Stale);
        var effectiveSeconds = active is null ? seconds
            : Seconds(effective, baseline.MandatoryCardioSeconds, baseline.OptionalWalkingSeconds);
        var stamp = Hash($"{fingerprint}|{(active is null ? "none" : $"{active.AdjustmentId:N}:{active.Version}")}|" +
            Text(effective));
        return new(OccurrenceProjectionStatus.Available, Reason(OccurrenceProjectionStatus.Available), slots, seconds,
            effective, effectiveSeconds, fingerprint, stamp, active?.AdjustmentId);
    }

    /// <summary>One exact proposal for the requested intent against the current effective prescription.</summary>
    public static OccurrenceProposal Propose(OccurrenceBaseline baseline, OccurrenceFacts facts,
        OccurrenceActiveEdit? edit, OccurrenceRequest request)
    {
        var projection = Project(baseline, facts, edit);
        if (projection.Status != OccurrenceProjectionStatus.Available)
            return Refuse(request, projection.Status, projection);
        if (facts.IsStarted) return Refuse(request, OccurrenceProjectionStatus.Started, projection);
        if (facts.RequiresSafetyReview || facts.HasRedFlag ||
            projection.Effective.Any(slot => facts.BlockedExerciseIds.Contains(slot.ExerciseId)))
            return Refuse(request, OccurrenceProjectionStatus.Unsafe, projection);
        if (projection.ActiveAdjustmentId is not null)
            return Refuse(request, OccurrenceProjectionStatus.AlreadyAdjusted, projection);

        var before = projection.Effective;
        var (status, after) = request.Intent switch
        {
            OccurrenceIntent.Shorter => Shorter(baseline, before, request.CapSeconds),
            OccurrenceIntent.EasierVariation => Easier(before),
            OccurrenceIntent.SafeSwap => Swap(before, facts, request),
            _ => (OccurrenceProjectionStatus.Missing, before)
        };
        if (status != OccurrenceProjectionStatus.Available) return Refuse(request, status, projection);

        var afterSeconds = Seconds(after, baseline.MandatoryCardioSeconds, baseline.OptionalWalkingSeconds);
        var swap = request.Swap;
        var proposal = Hash(string.Join('|', projection.EffectiveStamp, request.Intent, request.CapSeconds,
            request.PlanningSessionIndex, request.SlotId, swap?.ExerciseId, swap?.IsLegal, swap?.IsDeprecated,
            Number(swap?.LoadKg), swap?.LoadStatus, FactsText(facts), Text(after)));
        return new(OccurrenceProjectionStatus.Available, Reason(request.Intent), request.Intent, before,
            projection.EffectiveSeconds, after, afterSeconds, proposal, projection.EffectiveStamp);
    }

    /// <summary>The stable reason code for an unavailability.</summary>
    public static string Reason(OccurrenceProjectionStatus status) => status switch
    {
        OccurrenceProjectionStatus.Available => RollingPlanReason.PlanCurrent,
        OccurrenceProjectionStatus.Stale => RollingPlanReason.OccurrenceStale,
        OccurrenceProjectionStatus.Ambiguous => RollingPlanReason.OccurrenceAmbiguous,
        OccurrenceProjectionStatus.Deprecated => RollingPlanReason.OccurrenceDeprecated,
        OccurrenceProjectionStatus.NoChange => RollingPlanReason.OccurrenceNoChange,
        OccurrenceProjectionStatus.Unsafe => RollingPlanReason.SafetyReviewRequired,
        OccurrenceProjectionStatus.DoesNotFit => RollingPlanReason.OccurrenceDoesNotFit,
        OccurrenceProjectionStatus.AlreadyAdjusted => RollingPlanReason.OccurrenceAlreadyAdjusted,
        OccurrenceProjectionStatus.Started => RollingPlanReason.OccurrenceNotMovable,
        _ => RollingPlanReason.AdjustmentNotFound
    };

    private static string Reason(OccurrenceIntent intent) => intent switch
    {
        OccurrenceIntent.Shorter => RollingPlanReason.ShorterSession,
        OccurrenceIntent.EasierVariation => RollingPlanReason.EasierVariation,
        _ => RollingPlanReason.SafeSwap
    };

    // Removes one working set at a time from the slot with the most sets (last in canonical order on ties).
    // No slot is dropped, so a cap that cannot be met is a typed unavailability.
    private static (OccurrenceProjectionStatus, IReadOnlyList<OccurrencePrescriptionSlot>) Shorter(
        OccurrenceBaseline baseline, IReadOnlyList<OccurrencePrescriptionSlot> before, int? cap)
    {
        if (cap is not > 0) return (OccurrenceProjectionStatus.Missing, before);
        var slots = before.ToArray();
        decimal Capped() => Seconds(slots, baseline.MandatoryCardioSeconds, baseline.OptionalWalkingSeconds).Capped;
        if (Capped() <= cap.Value) return (OccurrenceProjectionStatus.NoChange, before);
        while (Capped() > cap.Value)
        {
            var index = -1;
            for (var i = 0; i < slots.Length; i++)
                if (slots[i].WorkingSets > 1 && (index < 0 || slots[i].WorkingSets >= slots[index].WorkingSets))
                    index = i;
            if (index < 0) return (OccurrenceProjectionStatus.DoesNotFit, before);
            slots[index] = slots[index] with { WorkingSets = slots[index].WorkingSets - 1 };
        }
        return (OccurrenceProjectionStatus.Available, slots);
    }

    // One fewer working set and one more rep in reserve wherever that keeps at least one set.
    private static (OccurrenceProjectionStatus, IReadOnlyList<OccurrencePrescriptionSlot>) Easier(
        IReadOnlyList<OccurrencePrescriptionSlot> before)
    {
        var after = before.Select(slot => slot.WorkingSets < 2 ? slot : slot with
        {
            WorkingSets = slot.WorkingSets - 1,
            TargetRir = slot.TargetRir is { } rir ? Math.Min(MaximumTargetRir, rir + 1) : null
        }).ToArray();
        return after.SequenceEqual(before)
            ? (OccurrenceProjectionStatus.NoChange, before)
            : (OccurrenceProjectionStatus.Available, after);
    }

    private static (OccurrenceProjectionStatus, IReadOnlyList<OccurrencePrescriptionSlot>) Swap(
        IReadOnlyList<OccurrencePrescriptionSlot> before, OccurrenceFacts facts, OccurrenceRequest request)
    {
        var matches = before.Where(slot => slot.PlanningSessionIndex == request.PlanningSessionIndex &&
            string.Equals(slot.SlotId, request.SlotId, StringComparison.Ordinal)).ToArray();
        if (matches.Length > 1) return (OccurrenceProjectionStatus.Ambiguous, before);
        if (matches.Length == 0 || request.Swap is not { ExerciseId: > 0 } swap ||
            string.IsNullOrWhiteSpace(swap.LoadStatus) || swap.LoadKg < 0)
            return (OccurrenceProjectionStatus.Missing, before);
        var slot = matches[0];
        if (slot.ExerciseId == swap.ExerciseId) return (OccurrenceProjectionStatus.NoChange, before);
        if (swap.IsDeprecated) return (OccurrenceProjectionStatus.Deprecated, before);
        if (!swap.IsLegal || facts.BlockedExerciseIds.Contains(swap.ExerciseId))
            return (OccurrenceProjectionStatus.Unsafe, before);
        var replaced = slot with { ExerciseId = swap.ExerciseId, LoadKg = swap.LoadKg, LoadStatus = swap.LoadStatus };
        return (OccurrenceProjectionStatus.Available, before.Select(item => item == slot ? replaced : item).ToArray());
    }

    private static OccurrenceProjectionStatus? Validate(OccurrenceBaseline baseline,
        IReadOnlyList<OccurrencePrescriptionSlot> slots)
    {
        var key = baseline.Key;
        if (key is null || key.OwnerId == Guid.Empty || key.DayId == Guid.Empty || key.PlanId == Guid.Empty ||
            key.RevisionId == Guid.Empty || slots.Count is 0 or > 128 ||
            baseline.MandatoryCardioSeconds < 0 || baseline.OptionalWalkingSeconds < 0 ||
            slots.Any(slot => slot is null || slot.PlanningSessionIndex < 0 || string.IsNullOrWhiteSpace(slot.SlotId) ||
                slot.SourceExerciseId <= 0 || slot.ExerciseId <= 0 || slot.WarmupSets < 0 || slot.WorkingSets <= 0 ||
                slot.MinReps <= 0 || slot.MaxReps < slot.MinReps || slot.TargetRir < 0 || slot.RestSeconds < 0 ||
                slot.LoadKg < 0 || string.IsNullOrWhiteSpace(slot.LoadStatus) || slot.DurationSeconds <= 0))
            return OccurrenceProjectionStatus.Missing;
        return slots.Select(slot => (slot.PlanningSessionIndex, slot.SlotId)).Distinct().Count() != slots.Count
            ? OccurrenceProjectionStatus.Ambiguous
            : null;
    }

    private static IReadOnlyList<OccurrencePrescriptionSlot> Canonical(IReadOnlyList<OccurrencePrescriptionSlot>? slots) =>
        (slots ?? []).OrderBy(slot => slot?.PlanningSessionIndex ?? -1)
            .ThenBy(slot => slot?.SlotId, StringComparer.Ordinal).ToArray();

    private static OccurrenceProjection Unavailable(OccurrenceProjectionStatus status) =>
        new(status, Reason(status), [], null, [], null, null, null, null);

    private static OccurrenceProposal Refuse(OccurrenceRequest request, OccurrenceProjectionStatus status,
        OccurrenceProjection projection) =>
        new(status, Reason(status), request.Intent, projection.Effective, projection.EffectiveSeconds, [], null, null,
            projection.EffectiveStamp);

    private static string BaselineFingerprint(OccurrenceBaseline baseline, IReadOnlyList<OccurrencePrescriptionSlot> slots) =>
        Hash(string.Join('|', baseline.Key.OwnerId.ToString("N"), baseline.Key.DayId.ToString("N"),
            baseline.Key.PlanId.ToString("N"), baseline.Key.RevisionId.ToString("N"), baseline.CatalogVersion,
            baseline.MandatoryCardioSeconds, baseline.OptionalWalkingSeconds, Text(slots)));

    private static string FactsText(OccurrenceFacts facts) =>
        string.Join(',', facts.BlockedExerciseIds.Order().Select(id => id.ToString(CultureInfo.InvariantCulture)));

    private static string Text(IEnumerable<OccurrencePrescriptionSlot> slots) =>
        string.Join(';', slots.Select(s => string.Join(',', s.PlanningSessionIndex, s.SlotId.Length, s.SlotId,
            s.SourceExerciseId, s.ExerciseId, s.WarmupSets, s.WorkingSets, s.MinReps, s.MaxReps, s.TargetRir,
            s.RestSeconds, Number(s.LoadKg), s.LoadStatus, s.Unilateral, s.DurationSeconds)));

    private static string? Number(decimal? value) => value?.ToString(CultureInfo.InvariantCulture);

    private static string Hash(string text) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
}
