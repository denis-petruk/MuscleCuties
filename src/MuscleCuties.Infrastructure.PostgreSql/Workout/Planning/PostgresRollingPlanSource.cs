using System.Text.Json;
using System.Text.Json.Serialization;
using MuscleCuties.Core.Domain.Workout.Planning;
using MuscleCuties.Infrastructure.PostgreSql.Models.App;
using MuscleCuties.Infrastructure.PostgreSql.Workout.ActiveSession;
using MuscleCuties.UseCases.Features.Workout.Planning;

namespace MuscleCuties.Infrastructure.PostgreSql.Workout.Planning;

/// <summary>Loads one account's rolling-plan snapshot from the existing account tables and saved rolling records.</summary>
public sealed class PostgresRollingPlanSource(PostgresDbContext dbContext, TimeProvider? clock = null)
{
    private const string StrengthType = "Strength";
    private const string RestType = "Rest";
    /// <summary>The settings that read a stored rolling decision, including its training weekdays.</summary>
    internal static readonly JsonSerializerOptions WebJson = CreateWebJson();

    private static JsonSerializerOptions CreateWebJson()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        options.Converters.Add(new DayOfWeekSetConverter());
        return options;
    }

    internal sealed class DayOfWeekSetConverter : JsonConverter<IReadOnlySet<DayOfWeek>>
    {
        public override IReadOnlySet<DayOfWeek> Read(ref Utf8JsonReader reader, Type typeToConvert,
            JsonSerializerOptions options)
        {
            var result = new HashSet<DayOfWeek>();
            if (reader.TokenType != JsonTokenType.StartArray)
            {
                reader.Skip();
                return result;
            }
            while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
            {
                if (reader.TokenType == JsonTokenType.String &&
                    Enum.TryParse<DayOfWeek>(reader.GetString(), true, out var day) && Enum.IsDefined(day))
                    result.Add(day);
                else if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out var number) &&
                         Enum.IsDefined(typeof(DayOfWeek), number))
                    result.Add((DayOfWeek)number);
            }
            return result;
        }

        public override void Write(Utf8JsonWriter writer, IReadOnlySet<DayOfWeek> value,
            JsonSerializerOptions options)
        {
            writer.WriteStartArray();
            foreach (var day in value) writer.WriteStringValue(day.ToString());
            writer.WriteEndArray();
        }
    }

    public Task<RollingPlanStoreSnapshot?> LoadAsync(Guid userId, CancellationToken cancellationToken) =>
        dbContext.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            dbContext.ChangeTracker.Clear();
            await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken)
                .ConfigureAwait(false);
            await PostgresTenantContext.SetForCurrentTransactionAsync(dbContext, userId, cancellationToken)
                .ConfigureAwait(false);
            await WorkoutSessionAccountLock.AcquireAsync(dbContext, userId, cancellationToken).ConfigureAwait(false);
            var snapshot = await LoadInCurrentTransactionAsync(userId, cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return snapshot;
        });

    internal async Task<RollingPlanStoreSnapshot?> LoadInCurrentTransactionAsync(Guid userId,
        CancellationToken cancellationToken)
    {
        var now = (clock ?? TimeProvider.System).GetUtcNow();
        var profile = await dbContext.UserProfiles.AsNoTracking()
            .SingleOrDefaultAsync(row => row.UserId == userId, cancellationToken).ConfigureAwait(false);
        var state = await dbContext.WorkoutAccountPlanningStates.AsNoTracking()
            .SingleOrDefaultAsync(row => row.UserId == userId, cancellationToken).ConfigureAwait(false);
        var timeZoneId = string.IsNullOrWhiteSpace(state?.TimeZoneId) ? "UTC" : state!.TimeZoneId!;
        TimeZoneInfo zone;
        try { zone = TimeZoneInfo.FindSystemTimeZoneById(timeZoneId); }
        catch (Exception exception) when (exception is TimeZoneNotFoundException or InvalidTimeZoneException)
        { zone = TimeZoneInfo.Utc; }
        var localDate = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime);
        var weekdays = ParseWeekdays(profile?.AvailableWorkoutWeekdaysJson);
        if (weekdays.Count == 0)
            weekdays = new HashSet<DayOfWeek> { DayOfWeek.Monday, DayOfWeek.Wednesday, DayOfWeek.Friday };
        var daysPerWeek = profile?.WorkoutDaysPerWeek is >= 1 and <= 7
            ? profile.WorkoutDaysPerWeek
            : Math.Min(3, weekdays.Count);
        var strategy = new RollingStrategy(
            string.IsNullOrWhiteSpace(profile?.Goal) ? "MaintainHealth" : profile!.Goal,
            FirstStyle(profile),
            daysPerWeek,
            ParseSessionMinutes(profile?.ActivitySessionDurationsJson),
            2,
            string.Equals(profile?.TrainingExperienceLevel, "Beginner", StringComparison.OrdinalIgnoreCase));
        var cycle = new RollingCycleState(1, state?.DeloadStartDate is not null ? 1 : null);

        var activePlan = await dbContext.WorkoutPlans.AsNoTracking()
            .Where(row => row.UserId == userId && row.IsActive)
            .OrderByDescending(row => row.CreatedAt)
            .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        var catalogVersion = "rolling-catalog-1";
        var evidenceFingerprint = $"rolling-evidence-{state?.AnswerVersion ?? 0}-" +
            $"{state?.ExperienceVersion ?? 0}-{state?.TimeZoneVersion ?? 1}";
        RollingPlanState? activePlanState = null;
        RollingPlanDecision? latestDecision = null;
        if (activePlan is not null)
        {
            var latestSnapshot = await dbContext.WorkoutPlanSnapshots.AsNoTracking()
                .Where(row => row.UserId == userId && row.PlanId == activePlan.Id)
                .OrderByDescending(row => row.CreatedAtUtc).ThenByDescending(row => row.Version).ThenByDescending(row => row.Id)
                .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
            var latestRevision = await dbContext.WorkoutPlanRevisionsV02.AsNoTracking()
                .Where(row => row.UserId == userId && row.PlanId == activePlan.Id)
                .OrderByDescending(row => row.RevisionNumber)
                .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
            var revisionId = latestSnapshot?.RevisionId ?? latestRevision?.Id ?? activePlan.Id;
            var version = latestSnapshot?.Version ??
                (latestRevision is null ? 1 : (int)Math.Max(1, latestRevision.RevisionNumber));
            activePlanState = new RollingPlanState(activePlan.Id, revisionId, version, catalogVersion,
                evidenceFingerprint, DateOnly.FromDateTime(activePlan.CreatedAt), latestRevision is null);
            if (!string.IsNullOrWhiteSpace(latestSnapshot?.DecisionJson))
            {
                try
                {
                    latestDecision = JsonSerializer.Deserialize<RollingPlanDecision>(
                        latestSnapshot.DecisionJson, WebJson);
                }
                catch (JsonException) { latestDecision = null; }
            }
        }

        var activeSession = await dbContext.WorkoutSessionLogs.AsNoTracking()
            .Where(row => row.UserId == userId && !row.IsDeleted && row.CompletedAt == null)
            .OrderByDescending(row => row.StartedAt)
            .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        RollingPlanSession? session = null;
        if (activeSession is not null)
        {
            var completedSets = await dbContext.ExerciseSetLogs.AsNoTracking()
                .CountAsync(row => row.UserId == userId && !row.IsDeleted &&
                    row.WorkoutSessionLogId == activeSession.Id, cancellationToken).ConfigureAwait(false);
            session = new RollingPlanSession(
                activeSession.Id,
                activeSession.PlannedWorkoutDayId ?? Guid.Empty,
                activeSession.TimingIntervalId,
                activeSession.TimingIntervalStartedAtUtc?.AddMinutes(90),
                completedSets,
                false);
        }

        var days = activePlan is null
            ? []
            : await dbContext.WorkoutDays.AsNoTracking()
                .Where(row => row.UserId == userId && row.WorkoutPlanId == activePlan.Id &&
                    !row.IsRemovedByUserAdjustment)
                .OrderBy(row => row.Date).ThenBy(row => row.DayOrder).ThenBy(row => row.Id)
                .ToListAsync(cancellationToken).ConfigureAwait(false);
        var dayIds = days.Select(row => row.Id).ToArray();
        var exercises = dayIds.Length == 0
            ? []
            : await dbContext.WorkoutDayExercises.AsNoTracking()
                .Where(row => row.UserId == userId && dayIds.Contains(row.WorkoutDayId) && !row.IsRemovedByReadiness)
                .Select(row => new { row.WorkoutDayId, row.Sets, row.ExerciseId, row.PlanningTemplateId, row.PlanningSlotId })
                .ToListAsync(cancellationToken).ConfigureAwait(false);
        // Generation V2 rows store the reviewed definition id; all others store the public exercise id.
        var muscles = await LoadMusclesByDayAsync(exercises.Select(row => (row.WorkoutDayId, row.ExerciseId,
                WorkoutDayExerciseIdSpace.UsesDefinitionId(row.PlanningTemplateId, row.PlanningSlotId)))
            .ToArray(), cancellationToken).ConfigureAwait(false);
        var setsByDay = exercises.GroupBy(row => row.WorkoutDayId)
            .ToDictionary(group => group.Key, group => group.Sum(row => row.Sets));
        var plannedByOccurrence = latestDecision?.Occurrences
            .Where(item => item.OccurrenceId is not null)
            .GroupBy(item => item.OccurrenceId!.Value)
            .ToDictionary(group => group.Key, group => group.Last()) ?? [];
        var sessions = await dbContext.WorkoutSessionLogs.AsNoTracking()
            .Where(row => row.UserId == userId && !row.IsDeleted && row.PlannedWorkoutDayId != null)
            .Select(row => new { row.Id, row.PlannedWorkoutDayId, row.CompletedAt, row.PlannedLocalDate,
                row.UnplannedCompletionLocalDate, row.StartedAt, row.TimingIntervalId, row.PlannedPrescriptionSnapshotJson })
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var startedDayIds = sessions.Where(row => dayIds.Contains(row.PlannedWorkoutDayId!.Value))
            .Select(row => row.PlannedWorkoutDayId!.Value).ToHashSet();
        var completedDayIds = sessions.Where(row =>
                dayIds.Contains(row.PlannedWorkoutDayId!.Value) && row.CompletedAt is not null)
            .Select(row => row.PlannedWorkoutDayId!.Value).ToHashSet();
        if (dayIds.Length > 0)
        {
            var legacyCompleted = await dbContext.WorkoutLogs.AsNoTracking()
                .Where(row => row.UserId == userId && dayIds.Contains(row.WorkoutDayId) &&
                    row.CompletionPercent >= 100)
                .Select(row => row.WorkoutDayId).ToListAsync(cancellationToken).ConfigureAwait(false);
            foreach (var dayId in legacyCompleted) completedDayIds.Add(dayId);
        }
        var overrides = await dbContext.WorkoutPlanOccurrenceOverrides.AsNoTracking()
            .Where(row => row.UserId == userId && dayIds.Contains(row.OccurrenceId))
            .OrderBy(row => row.CreatedAtUtc).ThenBy(row => row.Id)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var undoneAdjustments = overrides.Where(row => row.Kind == "Undo" && row.TargetAdjustmentId is not null)
            .Select(row => row.TargetAdjustmentId!.Value).ToHashSet();
        var activeOverrides = overrides
            .Where(row => row.Kind != "Undo" && !undoneAdjustments.Contains(row.AdjustmentId))
            .GroupBy(row => row.OccurrenceId)
            .ToDictionary(group => group.Key, group => group.Last());
        var (moveOriginalDates, moveWeekdays) = await LoadMoveFactsAsync(userId, activePlan?.Id, activeOverrides,
            cancellationToken).ConfigureAwait(false);

        var occurrences = new List<RollingOccurrence>();
        var index = 0;
        foreach (var day in days)
        {
            index++;
            var localDay = day.Date ?? localDate;
            var rest = string.Equals(day.WorkoutType, RestType, StringComparison.OrdinalIgnoreCase);
            var completed = completedDayIds.Contains(day.Id);
            var started = completed || startedDayIds.Contains(day.Id) ||
                activeSession?.PlannedWorkoutDayId == day.Id;
            var originalSets = setsByDay.TryGetValue(day.Id, out var exerciseSets) ? exerciseSets : 0;
            DateOnly? plannedOriginalDate = null;
            if (plannedByOccurrence.TryGetValue(day.Id, out var planned))
            {
                originalSets = planned.Sets;
                plannedOriginalDate = planned.OriginalLocalDate;
                if (planned.IsRest) rest = true;
            }
            activeOverrides.TryGetValue(day.Id, out var adjustment);
            if (adjustment?.Kind == "OneOffMove" && adjustment.TargetDate is { } targetDate)
                localDay = targetDate;
            if (adjustment?.Kind == "ExplicitRest") rest = true;
            var sets = rest ? 0 : originalSets;
            var originalDate = plannedOriginalDate ??
                (moveOriginalDates.TryGetValue(day.Id, out var restoredDate)
                    ? restoredDate
                    : day.Date ?? localDay);
            occurrences.Add(new RollingOccurrence(
                day.Id,
                localDay,
                day.DayOrder ?? index,
                !day.IsOptional && !rest,
                day.IsOptional,
                rest,
                completed,
                started,
                !completed && !started && !rest && localDay < localDate,
                sets,
                false,
                originalDate,
                adjustment?.AdjustmentId,
                originalSets,
                muscles.GetValueOrDefault(day.Id) ?? new HashSet<string>(),
                adjustment?.Kind == "OneOffMove" ? moveWeekdays.GetValueOrDefault(day.Id) : null));
        }

        var completedSessions = sessions.Where(row => row.CompletedAt is not null).ToList();
        var sessionIds = completedSessions.Select(row => row.Id).ToArray();
        var setRows = sessionIds.Length == 0
            ? []
            : await dbContext.ExerciseSetLogs.AsNoTracking()
                .Where(row => row.UserId == userId && !row.IsDeleted && sessionIds.Contains(row.WorkoutSessionLogId))
                .Select(row => new { row.WorkoutSessionLogId, row.ExerciseId, row.SetNumber })
                .ToListAsync(cancellationToken).ConfigureAwait(false);
        var exposures = new List<RollingExposure>();
        foreach (var completedSession in completedSessions)
        {
            var sessionDate = completedSession.PlannedLocalDate ??
                completedSession.UnplannedCompletionLocalDate ??
                DateOnly.FromDateTime(completedSession.CompletedAt!.Value);
            var sessionSets = setRows.Where(row => row.WorkoutSessionLogId == completedSession.Id).ToList();
            if (sessionSets.Count == 0)
            {
                exposures.Add(new RollingExposure(completedSession.Id, sessionDate, 0, 0, 0, false, true));
                continue;
            }
            foreach (var group in sessionSets.GroupBy(row => row.ExerciseId ?? "0"))
            {
                int.TryParse(group.Key, out var exerciseId);
                var completedSets = group.Select(row => row.SetNumber).Distinct().Count();
                exposures.Add(new RollingExposure(completedSession.Id, sessionDate, exerciseId, completedSets,
                    completedSets, false, true));
            }
        }

        // Injuries and pain no longer hold the whole day. Their exercises are swapped or skipped one by one
        // when the day is planned or started (RollingEligiblePrescriptionReader). A pending plan rebuild
        // holds only while the profile itself is out of scope (age, pregnancy, no birth date). Changed activity or HIIT
        // answers set the same flag, and each activity is checked on its own when it is started.
        var requiresReview = state?.SafetyRegenerationPending == true && WorkoutPopulationScopeRule.Limitation(
            profile?.DateOfBirth, PlanningSafetyInputs.AccountToday(state.TimeZoneId, now),
            MuscleCuties.Core.Domain.Health.ReproductiveContextCodec.Parse(profile?.ReproductiveContextJson).Pregnancy) is not null;
        var safety = new RollingSafety(
            requiresReview,
            false,
            false,
            [],
            profile is not null);

        return new RollingPlanStoreSnapshot(
            localDate,
            timeZoneId,
            (int)(state?.TimeZoneVersion ?? 1),
            strategy,
            cycle,
            activePlanState,
            session,
            occurrences,
            exposures,
            weekdays,
            safety,
            catalogVersion,
            evidenceFingerprint,
            activeSession?.TimingIntervalId);
    }

    // A day's muscles are known only when every one of its exercises has reviewed contributions.
    private async Task<Dictionary<Guid, IReadOnlySet<string>>> LoadMusclesByDayAsync(
        IReadOnlyList<(Guid DayId, int ExerciseId, bool IsDefinitionId)> rows, CancellationToken cancellationToken)
    {
        // Public ids resolve through the shared identity map. An unlinked public id has no definition and fails closed.
        var identity = await ExerciseIdentityLoader.LoadAsync(dbContext, cancellationToken).ConfigureAwait(false);
        var resolved = rows.Select(row => (row.DayId, Definition: row.IsDefinitionId
            ? (int?)row.ExerciseId
            : identity.DefinitionIdForPublic(row.ExerciseId))).ToArray();
        var definitionIds = resolved.Where(row => row.Definition is not null).Select(row => row.Definition!.Value)
            .Distinct().ToArray();
        var contributions = (await dbContext.ExerciseMuscleContributions.AsNoTracking()
                .Where(row => definitionIds.Contains(row.ExerciseId) && row.Fraction > 0)
                .Select(row => new { row.ExerciseId, row.MuscleGroupId })
                .ToListAsync(cancellationToken).ConfigureAwait(false))
            .ToLookup(row => row.ExerciseId,
                row => row.MuscleGroupId.ToString(System.Globalization.CultureInfo.InvariantCulture));
        return resolved.GroupBy(row => row.DayId).ToDictionary(group => group.Key, group =>
            (IReadOnlySet<string>)(group.All(row => row.Definition is { } id && contributions.Contains(id))
                ? group.SelectMany(row => contributions[row.Definition!.Value]).ToHashSet(StringComparer.Ordinal)
                : new HashSet<string>(StringComparer.Ordinal)));
    }

    private async Task<(Dictionary<Guid, DateOnly> OriginalDates, Dictionary<Guid, IReadOnlySet<DayOfWeek>> Weekdays)>
        LoadMoveFactsAsync(Guid userId, Guid? planId,
            Dictionary<Guid, WorkoutPlanOccurrenceOverrideRecord> activeOverrides, CancellationToken cancellationToken)
    {
        var result = new Dictionary<Guid, DateOnly>();
        var weekdays = new Dictionary<Guid, IReadOnlySet<DayOfWeek>>();
        var moves = activeOverrides.Values.Where(row => row.Kind == "OneOffMove").ToArray();
        if (planId is null || moves.Length == 0) return (result, weekdays);
        var snapshots = await dbContext.WorkoutPlanSnapshots.AsNoTracking()
            .Where(row => row.UserId == userId && row.PlanId == planId && row.DecisionJson != null)
            .OrderBy(row => row.CreatedAtUtc).ThenBy(row => row.Version).ThenBy(row => row.Id)
            .Select(row => row.DecisionJson)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var decisions = new List<RollingPlanDecision>();
        var documents = new List<string>();
        foreach (var json in snapshots)
        {
            try
            {
                var decision = JsonSerializer.Deserialize<RollingPlanDecision>(json!, WebJson);
                if (decision is null) continue;
                decisions.Add(decision);
                documents.Add(json!);
            }
            catch (JsonException) { }
        }
        foreach (var move in moves)
        {
            var introducedAt = decisions.FindIndex(decision => decision.Occurrences.Any(item =>
                item.OccurrenceId == move.OccurrenceId && item.AdjustmentId == move.AdjustmentId));
            if (introducedAt >= 0)
            {
                using var document = JsonDocument.Parse(documents[introducedAt]);
                if (document.RootElement.TryGetProperty("trainingWeekdays", out var stored))
                    weekdays[move.OccurrenceId] = ParseWeekdays(stored.GetRawText());
            }
            if (introducedAt > 0)
            {
                var original = decisions[introducedAt - 1].Occurrences
                    .LastOrDefault(item => item.OccurrenceId == move.OccurrenceId);
                if (original is not null)
                {
                    result[move.OccurrenceId] = original.LocalDate;
                    continue;
                }
            }
            var earliest = decisions.Select(decision => decision.Occurrences
                    .LastOrDefault(item => item.OccurrenceId == move.OccurrenceId))
                .FirstOrDefault(item => item is not null);
            if (earliest is not null) result[move.OccurrenceId] = earliest.LocalDate;
        }
        return (result, weekdays);
    }

    private static HashSet<DayOfWeek> ParseWeekdays(string? json)
    {
        var result = new HashSet<DayOfWeek>();
        if (string.IsNullOrWhiteSpace(json)) return result;
        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Array) return result;
            foreach (var value in document.RootElement.EnumerateArray())
            {
                if (value.ValueKind == JsonValueKind.String &&
                    Enum.TryParse<DayOfWeek>(value.GetString(), true, out var day) && Enum.IsDefined(day))
                    result.Add(day);
                else if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number) &&
                         Enum.IsDefined(typeof(DayOfWeek), number))
                    result.Add((DayOfWeek)number);
            }
        }
        catch (JsonException) { return result; }
        return result;
    }

    private static string FirstStyle(UserProfileRecord? profile)
    {
        // Preferences have both JSON and legacy comma-separated representations. Do not
        // reinterpret a malformed list as permission for a different strength style.
        var activities = ReadyProfileEvidenceReader.Read(profile).Activities;
        if (activities.Value is { Count: > 0 } choices)
            // Heavy lifts has no reviewed prescription yet, so it never stands in front of another selected style.
            return choices.Where(StrengthStyleSelectionRule.IsStrengthStyle)
                .OrderBy(style => style == WorkoutActivityType.StrengthHighIntensity).ThenBy(style => style)
                .Cast<WorkoutActivityType?>().FirstOrDefault()?.ToString() ?? choices.Order().First().ToString();
        return activities.State == ReadyFieldState.Absent ? nameof(WorkoutActivityType.GeneralStrength) : string.Empty;
    }

    private static int ParseSessionMinutes(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return 30;
        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Object) return 30;
            foreach (var property in document.RootElement.EnumerateObject())
                if (property.Value.ValueKind == JsonValueKind.Number &&
                    property.Value.TryGetInt32(out var minutes) && minutes is > 0 and <= 240)
                    return minutes;
        }
        catch (JsonException) { return 30; }
        return 30;
    }
}
