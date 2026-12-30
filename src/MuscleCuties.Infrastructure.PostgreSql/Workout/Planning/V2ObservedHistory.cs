using MuscleCuties.Core.Domain.Workout.Planning.V2;
using MuscleCuties.Infrastructure.PostgreSql.Workout.Session;

namespace MuscleCuties.Infrastructure.PostgreSql.Workout.Planning;

/// <summary>Reads what she has actually done, which is the only evidence progression may be based on.</summary>
internal static class V2ObservedHistory
{
    private static readonly int[] CardioActivityIds = Enum.GetValues<WorkoutActivityType>()
        .Where(WorkoutPolicyV2.IsCardioActivitySupportedInV2).Select(activity => (int)activity).ToArray();

    /// <summary>Fingerprints the strength and cardio evidence consumed by the planner.</summary>
    internal static string Fingerprint(IReadOnlyList<ObservedSetRecordV2> strength,
        IReadOnlyList<CardioActualRecordV2> cardio,
        IReadOnlyList<ObservedExerciseTimingV2>? timings = null) =>
        PlanningInputFingerprint.Hash(new { strength, cardio, timings = timings ?? [] });

    /// <summary>Recomputes the planner's evidence fingerprint when saving or applying a preview.</summary>
    internal static async Task<string> LoadFingerprintAsync(PostgresDbContext db, Guid userId, string timeZoneId,
        CancellationToken ct)
    {
        var strength = await LoadAsync(db, userId, timeZoneId, ct).ConfigureAwait(false);
        var cardio = await LoadCardioAsync(db, userId, timeZoneId, ct).ConfigureAwait(false);
        var timings = await LoadExerciseTimingsAsync(db, userId, timeZoneId, ct).ConfigureAwait(false);
        return Fingerprint(strength, cardio, timings);
    }

    /// <summary>The strength sets the version-2 progression reads.</summary>
    internal static async Task<IReadOnlyList<ObservedSetRecordV2>> LoadAsync(PostgresDbContext db,
        Guid userId, string timeZoneId, CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        var sessions = await db.WorkoutSessionLogs.AsNoTracking().Where(session => session.UserId == userId &&
                !session.IsDeleted && session.CompletedAt != null && session.CompletedAt <= now)
            .OrderByDescending(session => session.CompletedAt).ThenByDescending(session => session.Id).Take(500).ToListAsync(ct).ConfigureAwait(false);
        if (sessions.Count == 0)
            return [];
        var ids = sessions.Select(session => session.Id).ToArray();
        var sets = await db.ExerciseSetLogs.AsNoTracking().Where(set => set.UserId == userId && !set.IsDeleted &&
            set.IsObserved && !set.IsWarmup && set.RepsCompleted > 0 && ids.Contains(set.WorkoutSessionLogId))
            .ToListAsync(ct).ConfigureAwait(false);
        var parsedExerciseIds = sets
            .Select(set => int.TryParse(set.ExerciseId, NumberStyles.Integer, CultureInfo.InvariantCulture, out var id) ? (int?)id : null)
            .OfType<int>()
            .Distinct()
            .ToArray();
        var definitionNamesById = parsedExerciseIds.Length == 0
            ? new Dictionary<int, string>()
            : await db.WorkoutExerciseDefinitions.AsNoTracking()
                .Where(row => parsedExerciseIds.Contains(row.Id))
                .ToDictionaryAsync(row => row.Id, row => row.Name, ct)
                .ConfigureAwait(false);
        var identity = await ExerciseIdentityLoader.LoadAsync(db, ct).ConfigureAwait(false);
        var zone = TimeZoneInfo.FindSystemTimeZoneById(timeZoneId);
        var setsBySessionId = sets
            .Where(set => int.TryParse(set.ExerciseId, NumberStyles.Integer, CultureInfo.InvariantCulture, out _))
            .ToLookup(set => set.WorkoutSessionLogId);
        // Keyed by id space too: a failing legacy public id 18 must not hide a V2 definition 18.
        var blockedExerciseIds = new HashSet<(bool UsesV2, int Id)>();
        var accepted = new List<ObservedSetRecordV2>();
        foreach (var session in sessions)
        {
            var sessionSets = setsBySessionId[session.Id].ToArray();
            if (sessionSets.Length == 0)
                continue;
            var snapshot = PlannedPrescriptionSnapshot.Deserialize(session.PlannedPrescriptionSnapshotJson);
            var completedAt = new DateTimeOffset(DateTime.SpecifyKind(session.CompletedAt!.Value, DateTimeKind.Utc));
            var localDate = session.UnplannedCompletionLocalDate ?? WorkoutAccountCalendarRule.LocalDate(completedAt, zone);
            foreach (var group in sessionSets.GroupBy(set => int.Parse(set.ExerciseId!, CultureInfo.InvariantCulture)))
            {
                // The stored id is a definition id in a V2 session and a public catalog id in a legacy one.
                var storedId = group.Key;
                var usesV2Definition = snapshot?.GenerationV2?.Exercises.Any(item => item.ExerciseId == storedId) == true ||
                    snapshot?.Exercises?.Any(item => item is not null && item.ExerciseId == storedId &&
                        item.PlanningSlotId?.StartsWith("v2-", StringComparison.Ordinal) == true) == true;
                if (blockedExerciseIds.Contains((usesV2Definition, storedId)))
                    continue;
                int exerciseId;
                if (usesV2Definition)
                {
                    if (!definitionNamesById.TryGetValue(storedId, out var expectedName) ||
                        group.Any(set => !string.Equals(set.ExerciseName, expectedName, StringComparison.Ordinal)))
                    {
                        blockedExerciseIds.Add((true, storedId));
                        continue;
                    }

                    exerciseId = storedId;
                }
                else
                {
                    // A legacy id is only credited to the definition it is linked to, and only when every recorded
                    // name agrees. Otherwise the history is dropped rather than credited to a neighbour.
                    var linked = group.Select(set => identity.DefinitionIdForRecordedPublic(storedId, set.ExerciseName))
                        .Distinct().ToArray();
                    if (linked is not [int definitionId])
                    {
                        blockedExerciseIds.Add((false, storedId));
                        continue;
                    }

                    exerciseId = definitionId;
                }

                var prescription = FrozenPrescription(snapshot, session.PlannedWorkoutDayId, storedId);
                foreach (var set in group)
                {
                    accepted.Add(new ObservedSetRecordV2(session.Id, exerciseId, localDate, completedAt,
                        set.SetNumber, SetKindV2.Working, set.RepsCompleted, set.WeightKg,
                        set.RirActual, set.TechniqueAcceptable, set.LeftSideReps, set.RightSideReps)
                    { Prescription = prescription });
                }
            }
        }

        return accepted.OrderByDescending(set => set.CompletedAtUtc).ThenBy(set => set.SessionId).ThenBy(set => set.ExerciseId)
            .ThenBy(set => set.SetNumber).ToArray();
    }

    /// <summary>Reliable completed strength timings from existing session and set columns.</summary>
    internal static async Task<IReadOnlyList<ObservedExerciseTimingV2>> LoadExerciseTimingsAsync(PostgresDbContext db,
        Guid userId, string timeZoneId, CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        var sessions = await db.WorkoutSessionLogs.AsNoTracking().Where(session => session.UserId == userId &&
                !session.IsDeleted && session.CompletedAt != null && session.CompletedAt <= now &&
                session.ConfirmedActiveSeconds > 0 && session.TotalDurationSeconds >= session.ConfirmedActiveSeconds &&
                session.PlannedWorkoutDayId != null)
            .OrderByDescending(session => session.CompletedAt).ThenByDescending(session => session.Id)
            .Take(500).ToListAsync(ct).ConfigureAwait(false);
        if (sessions.Count == 0)
            return [];
        var ids = sessions.Select(session => session.Id).ToArray();
        var sets = await db.ExerciseSetLogs.AsNoTracking().Where(set => set.UserId == userId && !set.IsDeleted &&
                set.IsObserved && !set.IsWarmup && set.RepsCompleted > 0 && ids.Contains(set.WorkoutSessionLogId))
            .ToListAsync(ct).ConfigureAwait(false);
        var zone = TimeZoneInfo.FindSystemTimeZoneById(timeZoneId);
        var setsBySession = sets.ToLookup(set => set.WorkoutSessionLogId);
        var result = new List<ObservedExerciseTimingV2>();
        foreach (var session in sessions)
        {
            ct.ThrowIfCancellationRequested();
            var sessionSets = setsBySession[session.Id].ToArray();
            if (sessionSets.Length == 0)
                continue;
            var snapshot = PlannedPrescriptionSnapshot.Deserialize(session.PlannedPrescriptionSnapshotJson);
            if (snapshot is null)
                continue;
            var style = snapshot.ActivityTypeId switch
            {
                (int)WorkoutActivityType.HighVolumeStrength => StrengthStyleV2.HighVolumeStrength,
                (int)WorkoutActivityType.StrengthHighIntensity => StrengthStyleV2.StrengthHighIntensity,
                _ => StrengthStyleV2.GeneralStrength
            };
            var completedAt = new DateTimeOffset(DateTime.SpecifyKind(session.CompletedAt!.Value, DateTimeKind.Utc));
            var localDate = session.UnplannedCompletionLocalDate ??
                WorkoutAccountCalendarRule.LocalDate(completedAt, zone);
            var planned = snapshot.GenerationV2?.Exercises;
            if (planned is null || planned.Count == 0 || session.PlannedWorkoutDayId is not { } dayId)
                continue;
            var setsByExercise = sessionSets
                .Where(set => int.TryParse(set.ExerciseId, NumberStyles.Integer, CultureInfo.InvariantCulture, out _))
                .GroupBy(set => int.Parse(set.ExerciseId!, CultureInfo.InvariantCulture))
                .ToDictionary(group => group.Key, group => group.ToArray());
            if (planned.Any(item => item is null || !setsByExercise.TryGetValue(item.ExerciseId, out var observed) ||
                    FrozenPrescription(snapshot, dayId, item.ExerciseId) is not { } prescription ||
                    observed.Length < prescription.RequiredWorkingSets) ||
                setsByExercise.Keys.Any(exerciseId => planned.All(item => item?.ExerciseId != exerciseId)))
                continue;
            var groups = setsByExercise.Values
                .OrderBy(group => group.Min(set => set.CreatedAt)).ThenBy(group => group.First().ExerciseId)
                .ToArray();
            var totalSets = sessionSets.Length;
            var preparationSeconds = snapshot.GenerationV2!.GeneralWarmupMinutes * 60m;
            DateTime? previousEnd = null;
            int previousRest = 0;
            foreach (var group in groups)
            {
                var exerciseId = int.Parse(group.First().ExerciseId!, CultureInfo.InvariantCulture);
                var first = group.Min(set => set.CreatedAt);
                var setupStart = previousEnd is null
                    ? (session.TimingIntervalStartedAtUtc ?? session.StartedAt).AddSeconds((double)preparationSeconds)
                    : previousEnd.Value.AddSeconds(previousRest);
                var activeShare = (decimal)session.ConfirmedActiveSeconds * group.Length / totalSets;
                var setupSeconds = Math.Min(activeShare, Math.Max(0m, (decimal)(first - setupStart).TotalSeconds));
                var executionSeconds = activeShare - setupSeconds;
                result.Add(new ObservedExerciseTimingV2(
                    exerciseId, style, localDate, session.Id, setupSeconds, executionSeconds,
                    InterruptionExcluded: true, PrescriptionComplete: true));
                previousEnd = group.Max(set => set.CreatedAt);
                previousRest = Math.Max(0, group.Max(set => set.RestTimeSeconds));
            }
        }
        return result.OrderByDescending(timing => timing.LocalDate)
            .ThenByDescending(timing => timing.SessionId).ThenBy(timing => timing.ExerciseId).ToArray();
    }

    // The frozen occurrence contains both the accepted movement identity and the adjusted set count.
    // Ambiguous or older records remain usable for their existing purposes, not for demand comparisons.
    private static ObservedPrescriptionV2? FrozenPrescription(PlannedPrescriptionSnapshot? snapshot, Guid? dayId, int exerciseId)
    {
        if (snapshot is null || dayId is null || dayId == Guid.Empty || dayId != snapshot.DayId ||
            snapshot.Exercises is null || snapshot.GenerationV2?.Exercises is null)
            return null;
        var rows = snapshot.Exercises.Where(row => row?.ExerciseId == exerciseId).Take(2).ToArray();
        var matches = snapshot.GenerationV2.Exercises.Where(row => row?.ExerciseId == exerciseId).Take(2).ToArray();
        if (rows is not [var row] || matches is not [var movement] ||
            row.Id == Guid.Empty || row.IsOptional || movement.IsOptional || row.OptionalSets < 0 ||
            row.Sets <= row.OptionalSets || movement.MinRepetitions <= 0 ||
            string.IsNullOrWhiteSpace(row.PlanningSlotId) || row.PlanningSlotId != movement.SlotId)
            return null;
        return new(snapshot.DayId, movement.SlotId, row.Sets - row.OptionalSets, movement.MinRepetitions)
        {
            MaximumReps = movement.MaxRepetitions,
            TargetRir = movement.TargetRir,
            RestSeconds = movement.RestSeconds,
            OrderIndex = movement.OrderIndex,
            EquipmentCodes = movement.EquipmentCodes
        };
    }

    /// <summary>The cardio results the version-2 progression reads.</summary>
    internal static async Task<IReadOnlyList<CardioActualRecordV2>> LoadCardioAsync(PostgresDbContext db,
        Guid userId, string timeZoneId, CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        var sessions = db.WorkoutSessionLogs.AsNoTracking().Where(session => session.UserId == userId &&
                !session.IsDeleted && session.CompletedAt != null && session.CompletedAt <= now &&
                (session.TotalDurationSeconds > 0 || session.DistanceKm > 0));
        var plannedDays = db.WorkoutDays.AsNoTracking().Where(day => day.UserId == userId);
        var recentCardio = await (
            from session in sessions
            join day in plannedDays on session.PlannedWorkoutDayId equals (Guid?)day.Id into matchedDays
            from day in matchedDays.DefaultIfEmpty()
            let activityId = session.UnplannedActivityType ?? day!.ActivityTypeId
            where activityId.HasValue && CardioActivityIds.Contains(activityId.Value)
            orderby session.CompletedAt descending, session.Id descending
            select new { Session = session, Activity = (WorkoutActivityType)activityId.Value })
            .Take(200).ToListAsync(ct).ConfigureAwait(false);
        if (recentCardio.Count == 0)
            return [];

        var zone = TimeZoneInfo.FindSystemTimeZoneById(timeZoneId);
        var result = new List<CardioActualRecordV2>();
        // Progression breaks same-day ties with input order, so return the sample chronologically.
        recentCardio.Reverse();
        foreach (var item in recentCardio)
        {
            var session = item.Session;
            var completedAt = new DateTimeOffset(DateTime.SpecifyKind(session.CompletedAt!.Value, DateTimeKind.Utc));
            var localDate = session.UnplannedCompletionLocalDate ??
                WorkoutAccountCalendarRule.LocalDate(completedAt, zone);
            var durationMinutes = session.TotalDurationSeconds > 0
                ? (int?)Math.Max(1, (int)Math.Round(session.TotalDurationSeconds / 60.0, MidpointRounding.AwayFromZero))
                : null;

            result.Add(new CardioActualRecordV2(
                Activity: item.Activity,
                LocalDate: localDate,
                DurationMinutes: durationMinutes,
                DistanceKm: session.DistanceKm,
                Steps: null,
                Rpe: session.RpeRating,
                HeartRateBpm: null,
                CyclingPowerWatts: null)
            {
                CompletedSessionId = session.Id,
                ObservedDurationSeconds = session.TotalDurationSeconds > 0 ? session.TotalDurationSeconds : null
            });
        }

        return result;
    }
}
