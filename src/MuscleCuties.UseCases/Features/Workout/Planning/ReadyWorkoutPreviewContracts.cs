using System.Text.Json.Serialization;
using MuscleCuties.Core.Models.Enums.Workout;
using MuscleCuties.UseCases.Features.Workout.Planning;

namespace MuscleCuties.UseCases.Features.Workout.Planning.Contracts;

/// <summary>Optional intent only. Restrictions, review evidence and identity come from the authenticated snapshot.</summary>
public sealed record ReadyWorkoutRequest(DateOnly? LocalDate = null, HashSet<DayOfWeek>? Weekdays = null,
    int? MaximumMinutes = null, string? Goal = null, string? Equipment = null, HashSet<int>? ActivityIds = null,
    HashSet<int>? ExcludedExerciseIds = null);

public sealed record ReadyWorkoutPreview(string Outcome, string NextAction, IReadOnlyList<string> Reasons,
    DateOnly? NextPermittedDate, IReadOnlyList<ReadyWorkoutSession> Sessions)
{
    /// <summary>Delivered strength accounting for the returned week; null when no summary is available.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public WeeklyCoverageV020? WeeklyCoverage { get; init; }
    /// <summary>The active plan and revision from the same account snapshot, only when accepted records exist.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid? SourceActivePlanId { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid? SourceActiveRevisionId { get; init; }

    /// <summary>True only for one executable dated session that matches the account-local permitted date.</summary>
    public bool CanStart(string? timedCapabilityEcho) =>
        Outcome is "Ready" or "Adapted" && NextAction == "StartSession" &&
        NextPermittedDate is { } date && Sessions is { Count: 1 } sessions &&
        sessions[0] is { LocalDate: { } localDate } session && localDate == date &&
        session.HasSupportedContent(timedCapabilityEcho);
}
public sealed record ReadyWorkoutSession(int Sequence, DateOnly? LocalDate, decimal EstimatedMinutes,
    IReadOnlyList<ReadyWorkoutMovement> Movements, decimal PreparationSeconds = 0, decimal CooldownSeconds = 0,
    decimal FinisherSeconds = 0,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ReadyTimedActivity? TimedActivity = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Guid? AcceptedOccurrenceId = null)
{
    /// <summary>Validate the negotiated wire shape before presenting executable content.</summary>
    public bool HasSupportedContent(string? timedCapabilityEcho) => TimedActivity is { } timed
        ? timedCapabilityEcho == "1" && Movements is { Count: 0 } &&
          PreparationSeconds == 0 && CooldownSeconds == 0 && FinisherSeconds == 0 &&
          (timed.ActivityId == (int)WorkoutActivityType.Walking && timed.WarmupSeconds > 0 && timed.CooldownSeconds > 0 ||
           timed is { ActivityId: (int)WorkoutActivityType.GentleRecovery, WarmupSeconds: >= 0, CooldownSeconds: >= 0 }) &&
          timed.MainSeconds > 0 && EstimatedMinutes is > 0 and <= int.MaxValue &&
          // Bound wire values before summing; reject excessive/malformed wire values.
          timed.WarmupSeconds <= EstimatedMinutes * 60m && timed.MainSeconds <= EstimatedMinutes * 60m &&
          timed.CooldownSeconds <= EstimatedMinutes * 60m &&
          EstimatedMinutes == (timed.WarmupSeconds + timed.MainSeconds + timed.CooldownSeconds) / 60m
        : EstimatedMinutes > 0 && PreparationSeconds >= 0 && CooldownSeconds >= 0 && FinisherSeconds >= 0 &&
          Movements is { Count: > 0 } && Movements.All(HasWorkingDose);

    private static bool HasWorkingDose(ReadyWorkoutMovement? movement)
    {
        if (movement is not { ExerciseId: > 0, Sets.Count: > 0, SetupMinutes: >= 0, Sides: 1 or 2 }) return false;
        var hasWorkingSet = false;
        foreach (var set in movement.Sets)
        {
            if (set is { Kind: "WarmUp", TimingMethod: "Timed", WorkSeconds: > 0, RepsMin: null, RepsMax: null,
                RestSeconds: 0, TargetRir: null, LoadMode: "Unspecified", LoadKg: null }) continue;
            if (set is not { Kind: "Working", RestSeconds: >= 0 } || set.TargetRir is < 0) return false;
            var validLoad = set.LoadMode switch
            {
                "BodyweightZeroAddedLoad" => set.LoadKg == 0,
                "CalibrationRequired" => set.LoadKg is null,
                "PrescribedLoad" or "ConservativeReturnLoad" => set.LoadKg is > 0,
                _ => false
            };
            bool reps = set.TimingMethod is "StraightSets" or "Rounds" && set.WorkSeconds is null &&
                set.RepsMin is > 0 && set.RepsMax >= set.RepsMin && movement.SecondsPerRep is > 0 && set.TargetRir.HasValue;
            bool timed = set.TimingMethod is "Timed" or "Rounds" && set.WorkSeconds is > 0 &&
                set.RepsMin is null && set.RepsMax is null && movement.SecondsPerRep is null;
            if (!validLoad || !(reps || timed)) return false;
            hasWorkingSet = true;
        }
        return hasWorkingSet;
    }
}
public sealed record ReadyTimedActivity(int ActivityId, decimal WarmupSeconds, decimal MainSeconds, decimal CooldownSeconds);
public sealed record ReadyWorkoutMovement(int ExerciseId, IReadOnlyList<ReadySet> Sets, decimal SetupMinutes,
    int Sides, int? SecondsPerRep);
public sealed record ReadySet(string Kind, string TimingMethod, int? RepsMin, int? RepsMax, int? WorkSeconds,
    int RestSeconds, int? TargetRir, string LoadMode, decimal? LoadKg);
