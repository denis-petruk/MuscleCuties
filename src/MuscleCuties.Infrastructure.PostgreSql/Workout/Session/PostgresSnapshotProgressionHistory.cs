
using MuscleCuties.Core.Domain.Workout.Planning;
using MuscleCuties.Infrastructure.PostgreSql.Workout.Planning;

namespace MuscleCuties.Infrastructure.PostgreSql.Workout.Session;

/// <summary>Reads progression history out of a stored prescription snapshot, so history survives the live rows being rewritten.</summary>
internal static class PostgresSnapshotProgressionHistory
{
    /// <summary>Loads completed immutable snapshots as response-policy exposures with their frozen metadata.</summary>
    internal static async Task<Dictionary<int, IReadOnlyList<TrainingResponseExposure>>> LoadResponseAsync(
        PostgresDbContext db, Guid userId, int[] exerciseIds, Guid? currentSessionId, CancellationToken ct,
        IReadOnlySet<int>? unilateralExerciseIds = null)
    {
        if (exerciseIds.Length == 0) return [];
        var context = await LoadContextAsync(db, userId, exerciseIds, currentSessionId, ct);
        var result = new Dictionary<int, IReadOnlyList<TrainingResponseExposure>>();
        foreach (var exerciseId in exerciseIds)
        {
            var exposures = new List<TrainingResponseExposure>();
            foreach (var session in context.Sessions)
            {
                var snapshot = PlannedPrescriptionSnapshot.Deserialize(session.PlannedPrescriptionSnapshotJson);
                var completedAt = new DateTimeOffset(DateTime.SpecifyKind(session.CompletedAt!.Value, DateTimeKind.Utc));
                var localDate = session.PlannedLocalDate ?? DateOnly.FromDateTime(session.StartedAt);
                var space = SpaceFor(context, session, snapshot, exerciseId);
                if (space.Inconsistent)
                {
                    var day = context.Days.FirstOrDefault(d => d.Id == session.PlannedWorkoutDayId);
                    var activityId = session.UnplannedActivityType ?? day?.ActivityTypeId;
                    if (space.MatchingSets.Count == 0 && activityId is { } activity &&
                        Enum.IsDefined((WorkoutActivityType)activity) &&
                        !StrengthStyleSelectionRule.IsStrengthStyle((WorkoutActivityType)activity)) continue;
                    exposures.Add(IncompleteResponseExposure(session.Id, localDate, completedAt, exerciseId));
                    break;
                }
                var prescribed = space.Prescribed;
                if (prescribed.Count == 0)
                {
                    if (space.MatchingSets.Count == 0) continue;
                    exposures.Add(IncompleteResponseExposure(session.Id, localDate, completedAt, exerciseId));
                    break;
                }
                var generationExercise = space.UsesV2Definition
                    ? snapshot!.GenerationV2?.Exercises.SingleOrDefault(item => item.ExerciseId == exerciseId) : null;
                if (!SetsProven(context, space, exerciseId, session.Id))
                {
                    exposures.Add(IncompleteResponseExposure(session.Id, localDate, completedAt, exerciseId));
                    break;
                }
                var responseSets = space.MatchingSets
                    .OrderBy(s => s.SetNumber).ThenBy(s => s.CreatedAt).ThenBy(s => s.Id)
                    .Select(s => new TrainingResponseSet(
                    s.SetNumber, s.RepsCompleted, s.WeightKg, s.RirActual, s.TechniqueAcceptable,
                    s.LeftSideReps, s.RightSideReps)).ToArray();
                var complete = generationExercise is not null;
                exposures.Add(new TrainingResponseExposure(
                    session.Id,
                    localDate,
                    completedAt,
                    exerciseId,
                    generationExercise?.WorkingSets ?? 0,
                    generationExercise?.MinRepetitions ?? 0,
                    generationExercise?.MaxRepetitions ?? 0,
                    generationExercise?.TargetRir ?? 0,
                    generationExercise?.RestSeconds ?? 0,
                    generationExercise?.OrderIndex ?? -1,
                    generationExercise?.SlotId,
                    generationExercise?.IsOptional ?? false,
                    generationExercise?.EquipmentCodes ?? [],
                    responseSets,
                    complete,
                    IsDeload: false));
                _ = unilateralExerciseIds;
            }
            result.Add(exerciseId, exposures);
        }
        return result;
    }

    private static TrainingResponseExposure IncompleteResponseExposure(Guid sessionId, DateOnly localDate,
        DateTimeOffset completedAt, int exerciseId) =>
        new(sessionId, localDate, completedAt, exerciseId, 0, 0, 0, 0, 0, -1, null, false, [], [],
            PrescriptionComplete: false, IsDeload: false);

    /// <summary>The progression exposures recorded per exercise.</summary>
    internal static async Task<Dictionary<int, IReadOnlyList<SnapshotProgressionExposure>>> LoadAsync(
        PostgresDbContext db, Guid userId, int[] exerciseIds, Guid? currentSessionId, CancellationToken ct,
        IReadOnlySet<int>? unilateralExerciseIds = null)
    {
        if (exerciseIds.Length == 0) return [];
        var context = await LoadContextAsync(db, userId, exerciseIds, currentSessionId, ct);
        var result = new Dictionary<int, IReadOnlyList<SnapshotProgressionExposure>>();
        foreach (var exerciseId in exerciseIds)
        {
            var exposures = new List<SnapshotProgressionExposure>();
            foreach (var session in context.Sessions)
            {
                var snapshot = PlannedPrescriptionSnapshot.Deserialize(session.PlannedPrescriptionSnapshotJson);
                var space = SpaceFor(context, session, snapshot, exerciseId);
                if (space.Inconsistent)
                {
                    // Explicit non-strength activity with no matching exercise cannot be this exposure.
                    var day = context.Days.FirstOrDefault(d => d.Id == session.PlannedWorkoutDayId);
                    var activityId = session.UnplannedActivityType ?? day?.ActivityTypeId;
                    if (space.MatchingSets.Count == 0 && activityId is { } activity &&
                        Enum.IsDefined((WorkoutActivityType)activity) &&
                        !StrengthStyleSelectionRule.IsStrengthStyle((WorkoutActivityType)activity)) continue;
                    exposures.Add(new(session.CompletedAt!.Value, 0, 0, null, []));
                    break;
                }
                var prescribed = space.Prescribed;
                if (prescribed.Count == 0)
                {
                    if (space.MatchingSets.Count == 0) continue;
                    // A performed substitute lacks a verified prescription and blocks older successes.
                    exposures.Add(new(session.CompletedAt!.Value, 0, 0, null, []));
                    break;
                }
                var one = prescribed.Count == 1 ? prescribed[0] : null;
                var generationExercise = space.UsesV2Definition
                    ? snapshot!.GenerationV2?.Exercises.SingleOrDefault(item => item.ExerciseId == exerciseId) : null;
                if (!SetsProven(context, space, exerciseId, session.Id))
                {
                    exposures.Add(new(session.CompletedAt!.Value, 0, 0, null, []));
                    break;
                }
                var isUnilateral = unilateralExerciseIds?.Contains(exerciseId) == true || generationExercise?.IsUnilateral == true;
                exposures.Add(new(session.CompletedAt!.Value,
                    generationExercise?.WorkingSets ?? one?.Sets ?? 0,
                    generationExercise?.MinRepetitions ?? one?.Reps ?? 0,
                    generationExercise?.TargetRir ?? one?.TargetRepetitionsInReserve,
                    space.MatchingSets.Select(s => new SnapshotProgressionSet(
                        s.SetNumber, s.RepsCompleted, s.WeightKg, s.RirActual, s.TechniqueAcceptable,
                        s.LeftSideReps, s.RightSideReps)).ToArray(),
                    isUnilateral,
                    generationExercise?.MaxRepetitions ?? one?.Reps));
                if (exposures.Count == 2) break;
            }
            result.Add(exerciseId, exposures);
        }
        return result;
    }

    // Set logs and snapshot rows carry the exercise in the space of their session: a V2 session stores the
    // definition id, a legacy session stores the public catalog id. A requested definition is therefore matched
    // in its own space, and a legacy match needs its recorded name to prove the link.
    private sealed record Context(IReadOnlyList<WorkoutSessionLogRecord> Sessions, IReadOnlyList<ExerciseSetLogRecord> Sets,
        IReadOnlyList<WorkoutDayRecord> Days, IReadOnlyDictionary<int, string> DefinitionNames,
        ExerciseIdentityMap Identity);

    private sealed record SessionSpace(bool Inconsistent, bool UsesV2Definition, int? PublicKey,
        IReadOnlyList<ExerciseSetLogRecord> MatchingSets, IReadOnlyList<PlannedExerciseSnapshot> Prescribed);

    private static async Task<Context> LoadContextAsync(PostgresDbContext db, Guid userId, int[] exerciseIds,
        Guid? currentSessionId, CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        var sessions = await db.WorkoutSessionLogs.AsNoTracking()
            .Where(s => s.UserId == userId && !s.IsDeleted && s.CompletedAt != null && s.CompletedAt <= now && s.Id != currentSessionId)
            .OrderByDescending(s => s.CompletedAt).ThenByDescending(s => s.Id).Take(500).ToListAsync(ct);
        var identity = await ExerciseIdentityLoader.LoadAsync(db, ct);
        var sessionIds = sessions.Select(s => s.Id).ToArray();
        var keySet = new HashSet<string>(StringComparer.Ordinal);
        foreach (var id in exerciseIds)
        {
            keySet.Add(id.ToString(CultureInfo.InvariantCulture));
            if (identity.PublicIdForDefinition(id) is { } publicId)
                keySet.Add(publicId.ToString(CultureInfo.InvariantCulture));
        }
        var keys = keySet.ToArray();
        var sets = await db.ExerciseSetLogs.AsNoTracking()
            .Where(s => s.UserId == userId && !s.IsDeleted && s.IsObserved && !s.IsWarmup &&
                sessionIds.Contains(s.WorkoutSessionLogId) && s.ExerciseId != null && keys.Contains(s.ExerciseId))
            .ToListAsync(ct);
        var dayIds = sessions.Where(s => s.PlannedWorkoutDayId.HasValue).Select(s => s.PlannedWorkoutDayId!.Value).Distinct().ToArray();
        var days = await db.WorkoutDays.AsNoTracking().Where(d => d.UserId == userId && dayIds.Contains(d.Id)).ToListAsync(ct);
        var definitionNamesById = await db.WorkoutExerciseDefinitions.AsNoTracking()
            .Where(row => exerciseIds.Contains(row.Id))
            .ToDictionaryAsync(row => row.Id, row => row.Name, ct);
        return new Context(sessions, sets, days, definitionNamesById, identity);
    }

    private static SessionSpace SpaceFor(Context context, WorkoutSessionLogRecord session,
        PlannedPrescriptionSnapshot? snapshot, int exerciseId)
    {
        var publicKey = context.Identity.PublicIdForDefinition(exerciseId);
        var definitionKey = exerciseId.ToString(CultureInfo.InvariantCulture);
        var publicText = publicKey?.ToString(CultureInfo.InvariantCulture);
        if (snapshot is null || snapshot.Exercises is null || snapshot.Exercises.Any(e => e is null) ||
            session.PlannedWorkoutDayId != snapshot.DayId)
        {
            // The space of this session is unknown, so either space counts as a match. Any match is incomplete, never credited.
            var either = context.Sets.Where(s => s.WorkoutSessionLogId == session.Id &&
                (s.ExerciseId == definitionKey || s.ExerciseId == publicText)).ToArray();
            return new SessionSpace(true, false, publicKey, either, []);
        }
        // A V2 session stores definition ids in every row. A legacy session stores public ids.
        var v2Session = snapshot.GenerationV2 is not null;
        bool IsV2Row(PlannedExerciseSnapshot? e) => v2Session || IsV2Slot(e);
        var v2Rows = snapshot.Exercises.Where(e => e!.ExerciseId == exerciseId && IsV2Row(e)).ToArray();
        var usesV2 = snapshot.GenerationV2?.Exercises.Any(item => item.ExerciseId == exerciseId) == true || v2Rows.Any(IsV2Slot);
        if (usesV2)
        {
            var sets = context.Sets.Where(s => s.WorkoutSessionLogId == session.Id && s.ExerciseId == definitionKey &&
                RecordsExercise(context.Identity, s, exerciseId, publicKey)).ToArray();
            return new SessionSpace(false, true, publicKey, sets, v2Rows);
        }
        if (v2Session || (snapshot.Exercises.Count > 0 && snapshot.Exercises.All(IsV2Slot)))
        {
            // The plan did not hold this exercise. A V2 session mixes public and definition ids, and one number can name
            // two exercises, so only a set whose recorded name does not point elsewhere is a performed substitute.
            var substitutes = context.Sets.Where(s => s.WorkoutSessionLogId == session.Id &&
                RecordsExercise(context.Identity, s, exerciseId, publicKey)).ToArray();
            return new SessionSpace(false, true, publicKey, substitutes, []);
        }
        // Legacy session: its rows and set logs use the public id, which is the only key this space can match.
        var legacyRows = publicKey is { } pk
            ? snapshot.Exercises.Where(e => e!.ExerciseId == pk && !IsV2Row(e)).ToArray() : [];
        var legacySets = publicText is null ? [] : context.Sets.Where(s => s.WorkoutSessionLogId == session.Id &&
            s.ExerciseId == publicText).ToArray();
        return new SessionSpace(false, false, publicKey, legacySets, legacyRows);
    }

    /// <summary>Whether a set of a V2 session was done with this exercise: its id in either space, unless the recorded name
    /// proves that the number names another one. A set without a name counts, which is the careful reading.</summary>
    internal static bool RecordsExercise(ExerciseIdentityMap identity, ExerciseSetLogRecord set, int definitionId, int? publicId)
    {
        if (!int.TryParse(set.ExerciseId, NumberStyles.None, CultureInfo.InvariantCulture, out var stored)) return false;
        var named = identity.DefinitionIdForRecordedPublic(stored, set.ExerciseName);
        if (stored == definitionId) return named is null || named == definitionId;
        return stored == publicId && (named == definitionId || string.IsNullOrWhiteSpace(set.ExerciseName));
    }

    private static bool IsV2Slot(PlannedExerciseSnapshot? exercise) =>
        exercise?.PlanningSlotId?.StartsWith("v2-", StringComparison.Ordinal) == true;

    // V2 sets must match the definition name. Legacy sets must prove the public id through their recorded name.
    private static bool SetsProven(Context context, SessionSpace space, int exerciseId, Guid sessionId)
    {
        if (space.MatchingSets.Count == 0) return true;
        if (space.UsesV2Definition)
            return context.DefinitionNames.TryGetValue(exerciseId, out var expectedName) &&
                space.MatchingSets.All(s => string.Equals(s.ExerciseName, expectedName, StringComparison.Ordinal));
        return space.PublicKey is { } publicKey && space.MatchingSets.All(s =>
            context.Identity.DefinitionIdForRecordedPublic(publicKey, s.ExerciseName) == exerciseId);
    }
}
