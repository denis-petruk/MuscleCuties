using MuscleCuties.Infrastructure.PostgreSql.Workout.Session;

namespace MuscleCuties.Infrastructure.PostgreSql.Workout.Planning;

/// <summary>Reads the immutable accepted prescription, including retired plans with open sessions.</summary>
internal static class AcceptedGenerationPlanV2
{
    private static readonly JsonSerializerOptions JsonOptions = WorkoutPlanningJson.Create();

    /// <summary>Registers the occurrence dose in an accepted plan session.</summary>
    internal static GenerationSessionV2? ApplyOccurrenceDose(GenerationSessionV2? generation,
        IReadOnlyList<PlannedExerciseSnapshot> exercises)
    {
        if (generation is null) return null;
        if (generation.Exercises.Count != exercises.Count ||
            exercises.Select(exercise => exercise.ExerciseId).Distinct().Count() != exercises.Count)
            throw new InvalidOperationException("The V2 occurrence dose does not match its accepted prescription.");
        var doses = exercises.ToDictionary(exercise => exercise.ExerciseId);
        return generation with
        {
            Exercises = generation.Exercises.Select(exercise =>
        {
            if (!doses.TryGetValue(exercise.ExerciseId, out var dose) || dose.Sets <= 0)
                throw new InvalidOperationException("The V2 occurrence dose is unavailable.");
            return exercise with
            {
                WorkingSets = dose.Sets,
                TargetRir = dose.TargetRepetitionsInReserve ?? exercise.TargetRir
            };
        }).ToArray()
        };
    }

    /// <summary>
    ///     The generated exercise after a swap to another definition. Load, response and evidence that describe the
    ///     old exercise are cleared; sets, reps, rest, superset group and slot stay.
    /// </summary>
    internal static GenerationExerciseV2 SwapExercise(GenerationExerciseV2 current, int definitionId,
        string definitionName, bool isUnilateral) => current with
        {
            ExerciseId = definitionId,
            ExerciseName = definitionName,
            IsUnilateral = isUnilateral,
            LoadStatus = "CalibrationRequired",
            PrescribedLoadKg = null,
            ResponseBeforeWorkingSets = null,
            ResponseAfterWorkingSets = null,
            ResponseExplanationCode = null,
            ResponseTargetRir = null,
            ResponseMaxRir = null,
            Pattern = string.Empty,
            PrimaryTargets = [],
            EquipmentCodes = [],
            SelectionReasonCode = SwappedSelectionReasonCode
        };

    internal const string SwappedSelectionReasonCode = "SwappedByUser";

    /// <summary>
    ///     Applies the user's swaps of a day's rows to its generated exercises. A generated exercise and a row belong
    ///     to the same slot, so the row that holds another definition in that slot is the one the user chose.
    /// </summary>
    internal static GenerationSessionV2 ApplyRowSwaps(GenerationSessionV2 generation,
        IReadOnlyList<WorkoutDayExerciseRecord> rows,
        IReadOnlyDictionary<int, (string Name, bool Unilateral)> definitions)
    {
        var exercises = generation.Exercises.Select(current =>
        {
            var row = rows.FirstOrDefault(item => !item.IsRemovedByReadiness &&
                item.PlanningSlotId == current.SlotId && item.ExerciseId != current.ExerciseId &&
                WorkoutDayExerciseIdSpace.UsesDefinitionId(item.PlanningTemplateId, item.PlanningSlotId));
            if (row is null) return current;
            if (!definitions.TryGetValue(row.ExerciseId, out var definition))
                throw new InvalidOperationException("The swapped exercise definition is unavailable.");
            return SwapExercise(current, row.ExerciseId, definition.Name, definition.Unilateral);
        }).ToArray();
        return generation with { Exercises = exercises };
    }

    /// <summary>Loads one accepted plan session for the user.</summary>
    internal static async Task<GenerationSessionV2?> LoadSessionAsync(PostgresDbContext db, Guid userId,
        WorkoutDayRecord day, CancellationToken ct)
    {
        var json = await LoadLatestPlanJsonAsync(db, userId, day.WorkoutPlanId, ct).ConfigureAwait(false);
        return await SessionFromPlanJsonAsync(db, userId, day, json, ct).ConfigureAwait(false);
    }

    /// <summary>The newest accepted revision's plan JSON for one plan, or null when the plan has none.</summary>
    internal static async Task<string?> LoadLatestPlanJsonAsync(PostgresDbContext db, Guid userId, Guid planId,
        CancellationToken ct) =>
        await db.WorkoutPlanRevisionsV02.AsNoTracking()
            .Where(revision => revision.UserId == userId && revision.PlanId == planId)
            .OrderByDescending(revision => revision.RevisionNumber)
            .Select(revision => revision.PlanJson).FirstOrDefaultAsync(ct).ConfigureAwait(false);

    /// <summary>
    ///     Picks the day's session from an accepted plan JSON that the caller already loaded, so a loop over
    ///     many days of one plan reads its revision once.
    /// </summary>
    internal static async Task<GenerationSessionV2?> SessionFromPlanJsonAsync(PostgresDbContext db, Guid userId,
        WorkoutDayRecord day, string? json, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        using var document = JsonDocument.Parse(json);
        if (!document.RootElement.TryGetProperty("proposal", out var proposal) ||
            !proposal.TryGetProperty("generationV2", out var generation) || generation.ValueKind == JsonValueKind.Null)
            return null; // Historical plans have no V2 prescription.
        var plan = generation.Deserialize<GenerationPlanV2>(JsonOptions)
            ?? throw new InvalidOperationException("The accepted V2 prescription is unavailable.");
        var sessions = plan.Sessions.Where(session => (int)session.Weekday == day.DayOfWeek &&
            session.ActivityTypeId == day.ActivityTypeId && plan.Sessions.Count(other =>
                other.Weekday == session.Weekday && other.SessionIndex <= session.SessionIndex) == day.DayOrder).ToArray();
        if (sessions.Length != 1 || plan.Sessions.Count != plan.SessionCount)
            throw new InvalidOperationException("The accepted V2 prescription does not match this session.");
        var state = await db.WorkoutAccountPlanningStates.AsNoTracking().SingleOrDefaultAsync(
            row => row.UserId == userId, ct).ConfigureAwait(false);
        var observed = await V2ObservedHistory.LoadAsync(db, userId, state?.TimeZoneId ?? "UTC", ct).ConfigureAwait(false);
        var returns = await V2PainReturnSource.LoadAsync(db, userId, observed, ct).ConfigureAwait(false);
        // The accepted revision keeps the generated exercise. A swap of the day's rows is applied on top of it,
        // so a session started after a swap does not put the old exercise back.
        var rows = await db.WorkoutDayExercises.AsNoTracking()
            .Where(row => row.UserId == userId && row.WorkoutDayId == day.Id)
            .ToListAsync(ct).ConfigureAwait(false);
        var definitionIds = rows.Where(row => WorkoutDayExerciseIdSpace.UsesDefinitionId(row.PlanningTemplateId, row.PlanningSlotId))
            .Select(row => row.ExerciseId).Distinct().ToArray();
        var definitions = definitionIds.Length == 0
            ? new Dictionary<int, (string Name, bool Unilateral)>()
            : await db.WorkoutExerciseDefinitions.AsNoTracking().Where(definition => definitionIds.Contains(definition.Id))
                .ToDictionaryAsync(definition => definition.Id,
                    definition => (Name: definition.Name, Unilateral: definition.UnilateralDoublesTime), ct).ConfigureAwait(false);
        var session = ApplyRowSwaps(sessions[0], rows, definitions);
        return session with
        {
            LocalDate = day.Date ?? session.LocalDate,
            Exercises = session.Exercises.Select(exercise =>
            {
                if (returns.Any(item => item.ExerciseId == exercise.ExerciseId && item.RequiresReturnCalibration &&
                    item.ConservativeReturnSessionsCompleted < WorkoutInjuryClearanceRule.ConservativeReturnSessionCount))
                    return exercise with { LoadStatus = "CalibrationRequired", PrescribedLoadKg = null };
                var related = returns.Where(item => item.ExerciseId == exercise.ExerciseId &&
                    item.ReturnBaselineLoadKg is > 0m).ToArray();
                var caps = related.Where(item => item.ConservativeReturnSessionsCompleted <
                    WorkoutInjuryClearanceRule.ConservativeReturnSessionCount).Select(item =>
                    WorkoutInjuryClearanceRule.ComputeConservativeReturnLoad(item.ReturnBaselineLoadKg!.Value,
                        item.ConservativeReturnSessionsCompleted)).ToArray();
                if (caps.Length > 0)
                {
                    var minCap = caps.Min();
                    return exercise with
                    {
                        LoadStatus = "ConservativeReturnLoad",
                        PrescribedLoadKg = Math.Min(exercise.PrescribedLoadKg ?? minCap, minCap)
                    };
                }
                if (exercise.LoadStatus == "ConservativeReturnLoad" && related.Length > 0)
                    return exercise with
                    {
                        LoadStatus = "PrescribedLoad",
                        PrescribedLoadKg =
                        related.Min(item => item.ReturnBaselineLoadKg!.Value)
                    };
                return exercise;
            }).ToArray()
        };
    }
}
