namespace MuscleCuties.UseCases.Features.Workout.ActiveSession;

/// <summary>Runs the active session: start, log sets, checkpoint, finish or cancel, each idempotent on its key.</summary>
public sealed class WorkoutActiveSessionUseCase(IWorkoutActiveSessionStore store)
{
    /// <summary>The planned session's history for one workout day.</summary>
    public Task<IReadOnlyList<PlannedWorkoutSessionHistoryEntry>> GetPlannedSessionHistoryAsync(Guid userId, int workoutDayId, CancellationToken cancellationToken = default) =>
        store.GetPlannedSessionHistoryAsync(userId, workoutDayId, cancellationToken);
    /// <summary>The active session of a planned workout day.</summary>
    public Task<ActiveWorkoutSessionSnapshot?> GetPlannedSessionAsync(Guid userId, int workoutDayId, CancellationToken cancellationToken = default) =>
        store.GetPlannedSessionAsync(userId, workoutDayId, cancellationToken);
    private const int MaximumIdempotencyKeyLength = 128;
    private const int MaximumNameLength = 200;
    private const int MaximumNotesLength = 2000;
    private const int MinimumSetNumber = 1;
    private const int MaximumSetNumber = 100;
    private const decimal MinimumWeightKg = 0m;
    private const decimal MaximumWeightKg = 1000m;
    private const int MinimumReps = 0;
    private const int MaximumReps = 1000;
    private const decimal MinimumRpe = 1m;
    private const decimal MaximumRpe = 10m;
    private const int MinimumRestSeconds = 0;
    private const int MaximumRestSeconds = 3600;
    private const int MinimumDurationSeconds = 0;
    private const int MaximumDurationSeconds = 86_400;
    private const decimal MinimumDistanceKm = 0m;
    private const decimal MaximumDistanceKm = 500m;

    /// <summary>Resumes a paused timed interval.</summary>
    public Task<ActiveWorkoutSessionSnapshot?> ResumeTimingAsync(Guid userId, ResumeWorkoutTimingCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        ValidateCommon(userId, command.SessionId, command.IdempotencyKey);
        return store.ResumeTimingAsync(userId, command, cancellationToken);
    }

    /// <summary>Records progress of the running timed interval.</summary>
    public Task<ActiveWorkoutSessionSnapshot?> CheckpointTimingAsync(Guid userId, CheckpointWorkoutTimingCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        ValidateCommon(userId, command.SessionId, command.IdempotencyKey);
        if (command.IntervalId == Guid.Empty || command.MeasuredSeconds < MinimumDurationSeconds || command.MeasuredSeconds > MaximumDurationSeconds)
            throw new ArgumentException("Invalid active interval checkpoint.", nameof(command));
        return store.CheckpointTimingAsync(userId, command, cancellationToken);
    }

    /// <summary>Loads the active session.</summary>
    public Task<ActiveWorkoutSessionSnapshot?> GetSessionAsync(
        Guid userId,
        Guid sessionId,
        CancellationToken cancellationToken = default)
    {
        if (userId == Guid.Empty || sessionId == Guid.Empty)
            throw new ArgumentException("A valid owner and session ID are required.");
        return store.GetSessionAsync(userId, sessionId, cancellationToken);
    }

    /// <summary>Starts a planned session.</summary>
    public async Task<ActiveWorkoutSessionSnapshot> StartSessionAsync(
        Guid userId,
        StartWorkoutSessionCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        ValidateCommon(userId, command.SessionId, command.IdempotencyKey);
        if (string.IsNullOrWhiteSpace(command.WorkoutName) ||
            command.WorkoutName.Trim().Length > MaximumNameLength ||
            command.Notes?.Length > MaximumNotesLength)
            throw new ArgumentException("Workout session requires a valid name and bounded notes.", nameof(command));

        var receipt = await store.StartSessionAsync(
            userId,
            command with { WorkoutName = command.WorkoutName.Trim() },
            cancellationToken).ConfigureAwait(false);
        if (!receipt.Replayed) return receipt;

        // A successful command remains a fact. Its old response is not authority to open a session today.
        var (current, binding, held) = await store.ReadStartReplayAsync(userId, receipt.SessionId,
            cancellationToken).ConfigureAwait(false);
        if (current is not { IsCompleted: false, IsCanceled: false, CompletedAtUtc: null } ||
            current.SessionId != receipt.SessionId || current.OccurrenceId != receipt.OccurrenceId ||
            current.PlannedWorkoutDayId != receipt.PlannedWorkoutDayId ||
            current.PlannedWorkoutDayId != command.PlannedWorkoutDayId)
            throw new WorkoutSessionStartBlockedException(WorkoutSessionStartBlockCode.SessionNotActive);
        if (held) throw new WorkoutSessionStartBlockedException(WorkoutSessionStartBlockCode.SafetyReviewRequired);
        if ((command.ReadyBinding is { } expected && !StartBindingMatches(expected, binding)) ||
            (command.PlannedWorkoutDayId.HasValue && (binding is null || binding.OccurrenceId != current.OccurrenceId)))
            throw new WorkoutSessionStartBlockedException(WorkoutSessionStartBlockCode.PrescriptionChanged);
        return current with { Replayed = true };
    }

    /// <summary>The stored binding must name the same lineage; an old request without a stamp stays compatible.</summary>
    private static bool StartBindingMatches(ReadySessionBinding expected, ReadySessionBinding? actual) =>
        actual is not null && actual.PlanId == expected.PlanId && actual.RevisionId == expected.RevisionId &&
        actual.Version == expected.Version && actual.OccurrenceId == expected.OccurrenceId &&
        (expected.InspectedStamp is null ||
            string.Equals(expected.InspectedStamp, actual.InspectedStamp, StringComparison.Ordinal));

    /// <summary>Creates or updates one set in the active session.</summary>
    public Task<ActiveWorkoutSessionSnapshot?> UpsertSetAsync(
        Guid userId,
        UpsertWorkoutSessionSetCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        ValidateCommon(userId, command.SessionId, command.IdempotencyKey);
        ValidateSet(command.Set);
        return store.UpsertSetAsync(
            userId,
            command with { Set = NormalizeSet(command.Set) },
            cancellationToken);
    }

    /// <summary>Finishes the session and records its totals.</summary>
    public Task<ActiveWorkoutSessionSnapshot?> FinishSessionAsync(
        Guid userId,
        FinishWorkoutSessionCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        ValidateCommon(userId, command.SessionId, command.IdempotencyKey);
        if (command.TotalDurationSeconds < MinimumDurationSeconds ||
            command.TotalDurationSeconds > MaximumDurationSeconds ||
            (command.RpeRating is { } rpe && (rpe < (int)MinimumRpe || rpe > (int)MaximumRpe)) ||
            (command.DistanceKm is { } distance &&
                (distance < MinimumDistanceKm || distance > MaximumDistanceKm)) ||
            command.Notes?.Length > MaximumNotesLength)
            throw new ArgumentException("Workout finish parameters are outside supported bounds.", nameof(command));

        var finalSets = command.FinalSets ?? [];
        foreach (var set in finalSets)
            ValidateSet(set);

        return store.FinishSessionAsync(
            userId,
            command with
            {
                FinalSets = finalSets.Select(NormalizeSet).ToArray(),
                DistanceKm = NormalizeDistance(command.DistanceKm)
            },
            cancellationToken);
    }

    /// <summary>Cancels the session and reports the outcome.</summary>
    public Task<ActiveWorkoutSessionSnapshot?> CancelSessionAsync(
        Guid userId,
        CancelWorkoutSessionCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        ValidateCommon(userId, command.SessionId, command.IdempotencyKey);
        return store.CancelSessionAsync(userId, command, cancellationToken);
    }

    /// <summary>Refuses a command with no account, session or key, which would otherwise write an unattributable row.</summary>
    private static void ValidateCommon(Guid userId, Guid sessionId, string idempotencyKey)
    {
        if (userId == Guid.Empty || sessionId == Guid.Empty)
            throw new ArgumentException("Valid owner and session IDs are required.");
        if (string.IsNullOrWhiteSpace(idempotencyKey) || idempotencyKey.Trim().Length > MaximumIdempotencyKeyLength)
            throw new ArgumentException("A valid non-empty idempotency key is required.", nameof(idempotencyKey));
    }

    /// <summary>Refuses a set with no exercise, negative weight or non-positive reps.</summary>
    private static void ValidateSet(ActiveExerciseSetInput? set)
    {
        ArgumentNullException.ThrowIfNull(set);
        if (set.SetId == Guid.Empty ||
            string.IsNullOrWhiteSpace(set.ExerciseName) ||
            set.ExerciseName.Trim().Length > MaximumNameLength ||
            set.SetNumber < MinimumSetNumber ||
            set.SetNumber > MaximumSetNumber ||
            set.WeightKg < MinimumWeightKg ||
            set.WeightKg > MaximumWeightKg ||
            set.RepsCompleted < MinimumReps ||
            set.RepsCompleted > MaximumReps ||
            (set.LeftSideReps is { } left && (left < MinimumReps || left > MaximumReps)) ||
            (set.RightSideReps is { } right && (right < MinimumReps || right > MaximumReps)) ||
            (set.LeftSideReps.HasValue != set.RightSideReps.HasValue) ||
            (set.Rpe is { } rpe && (rpe < MinimumRpe || rpe > MaximumRpe)) ||
            set.RestTimeSeconds < MinimumRestSeconds ||
            set.RestTimeSeconds > MaximumRestSeconds)
            throw new ArgumentException("Exercise set values are outside supported bounds.", nameof(set));
    }

    /// <summary>Keeps a distance only when it is a usable positive value.</summary>
    private static decimal? NormalizeDistance(decimal? distance) =>
        distance is > 0m ? Math.Round(distance.Value, 2, MidpointRounding.AwayFromZero) : null;

    /// <summary>Cleans one set input before it is stored.</summary>
    private static ActiveExerciseSetInput NormalizeSet(ActiveExerciseSetInput set) =>
        set with
        {
            ExerciseName = set.ExerciseName.Trim(),
            ExerciseId = string.IsNullOrWhiteSpace(set.ExerciseId) ? null : set.ExerciseId.Trim()
        };
}
