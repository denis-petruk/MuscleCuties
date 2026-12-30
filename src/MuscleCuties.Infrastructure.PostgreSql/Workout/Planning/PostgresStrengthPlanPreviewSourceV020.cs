using System.Diagnostics;
using MuscleCuties.Core.Domain.Health;
using MuscleCuties.Core.Domain.Workout;
using MuscleCuties.Core.Domain.Workout.Planning;
using MuscleCuties.Core.Domain.Workout.Planning.Catalog;
using MuscleCuties.Core.Domain.Workout.Planning.V2;
using MuscleCuties.Core.Models.Enums.Users;
using MuscleCuties.Core.Models.Workout.Planning;
using MuscleCuties.Infrastructure.PostgreSql.Workout.ActiveSession;
using MuscleCuties.UseCases.Features.Workout.Planning;

namespace MuscleCuties.Infrastructure.PostgreSql.Workout.Planning;

/// <summary>Assembles the inputs a preview is generated from, in one read so the preview cannot mix versions of the profile.</summary>
public sealed class PostgresStrengthPlanPreviewSourceV020(PostgresDbContext dbContext, TimeProvider? clock = null)
    : IStrengthPlanPreviewSourceV020
{
    private static readonly JsonSerializerOptions WebJsonOptions = new(JsonSerializerDefaults.Web);
    /// <summary>Loads the preview source for the user.</summary>
    public Task<StrengthPlanPreviewSourceV020?> LoadAsync(Guid userId,
        CancellationToken cancellationToken) => LoadLockedAsync(userId, false, cancellationToken);

    public Task<StrengthPlanPreviewSourceV020?> LoadReadyAsync(Guid userId,
        CancellationToken cancellationToken) => LoadLockedAsync(userId, true, cancellationToken);

    private Task<StrengthPlanPreviewSourceV020?> LoadLockedAsync(Guid userId, bool readyPreview,
        CancellationToken cancellationToken) =>
        dbContext.Database.CreateExecutionStrategy().ExecuteAsync<StrengthPlanPreviewSourceV020?>(async () =>
        {
            dbContext.ChangeTracker.Clear();
            await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken)
                .ConfigureAwait(false);
            await PostgresTenantContext.SetForCurrentTransactionAsync(dbContext, userId, cancellationToken)
                .ConfigureAwait(false);
            await WorkoutSessionAccountLock.AcquireAsync(dbContext, userId, cancellationToken).ConfigureAwait(false);
            await PlanningCatalogFingerprint.LockCatalogAsync(dbContext, cancellationToken).ConfigureAwait(false);

            var result = await LoadInCurrentTransactionAsync(userId, cancellationToken, readyPreview).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return result;
        });

    // Caller owns the tenant transaction and account/catalog locks.
    /// <summary>Loads the preview source inside the caller's transaction.</summary>
    internal async Task<StrengthPlanPreviewSourceV020?> LoadInCurrentTransactionAsync(Guid userId,
        CancellationToken cancellationToken, bool readyPreview = false, bool includeRolling = true)
    {
        if (dbContext.Database.CurrentTransaction is null)
            throw new InvalidOperationException("A planning transaction is required.");

        var profile = await dbContext.UserProfiles.AsNoTracking()
            .SingleOrDefaultAsync(row => row.UserId == userId, cancellationToken)
            .ConfigureAwait(false);
        var planningState = await dbContext.WorkoutAccountPlanningStates.AsNoTracking()
            .SingleOrDefaultAsync(row => row.UserId == userId, cancellationToken).ConfigureAwait(false);
        // Missing answers stay missing: the placeholders below are never planned with, because the
        // preview reports EquipmentAnswerMissing / GoalAnswerMissing as required answers first.
        var parsedGoal = PlanningSafetyInputs.ParseGoal(profile?.Goal);
        var parsedEquipment = PlanningSafetyInputs.ParseEquipment(profile?.EquipmentLevel);
        var goal = parsedGoal ?? UserGoal.MaintainHealth;
        var equipment = parsedEquipment ?? Equipment.Bodyweight;
        var definitions = await dbContext.WorkoutExerciseDefinitions.AsNoTracking()
            .Include(row => row.MuscleContributions)
            .ThenInclude(row => row.MuscleGroup)
            .OrderBy(row => row.Id).ToListAsync(cancellationToken).ConfigureAwait(false);
        var goalTierWeights = await dbContext.GoalTierWeights.AsNoTracking()
            .OrderBy(row => row.MuscleGroupId).ThenBy(row => row.Id)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var goalPriorityByExerciseId = GoalSpecificAccessoryPriorityRule.Resolve(
            goal,
            definitions.SelectMany(definition => definition.MuscleContributions.Select(contribution =>
                new PlanningMuscleContribution(contribution.Id, definition.Id,
                    contribution.MuscleGroupId, (double)contribution.Fraction))).ToArray(),
            goalTierWeights.Where(weight => weight.Goal == goal).Select(weight => new PlanningGoalTierWeight(
                weight.Id, weight.Goal, weight.MuscleGroupId, weight.Tier)).ToArray());
        var floorRows = await ReviewedTemplateFloorSource.LoadAsync(dbContext, cancellationToken).ConfigureAwait(false);
        var reviewedSlots = ReviewedExerciseCatalogV020ReviewMap.MapSlots(definitions, readyPreview);
        var preferences = await dbContext.UserExercisePreferences.AsNoTracking()
            .Where(row => row.UserId == userId)
            .OrderBy(row => row.CreatedAt).ThenBy(row => row.Id)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var injuries = await dbContext.WorkoutInjuryLogs.AsNoTracking()
            .Where(row => row.UserId == userId)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var episodes = await dbContext.WorkoutInjuryEpisodes.AsNoTracking()
            .Where(row => row.UserId == userId).ToListAsync(cancellationToken).ConfigureAwait(false);
        var now = (clock ?? TimeProvider.System).GetUtcNow();
        var today = PlanningSafetyInputs.AccountToday(planningState?.TimeZoneId, now);
        var observed = await V2ObservedHistory.LoadAsync(dbContext, userId,
            planningState?.TimeZoneId ?? "UTC", cancellationToken).ConfigureAwait(false);
        var observedCardio = await V2ObservedHistory.LoadCardioAsync(dbContext, userId,
            planningState?.TimeZoneId ?? "UTC", cancellationToken).ConfigureAwait(false);
        var observedTimings = await V2ObservedHistory.LoadExerciseTimingsAsync(dbContext, userId,
            planningState?.TimeZoneId ?? "UTC", cancellationToken).ConfigureAwait(false);
        var creditedDates = await dbContext.WorkoutCompletionDayCredits.AsNoTracking()
            .Where(row => row.UserId == userId)
            .Select(row => row.LocalDate).Distinct().ToListAsync(cancellationToken).ConfigureAwait(false);
        var experience = PlanningSafetyInputs.ProfileTrainingExperience(planningState, profile);
        var lastCompletedDate = creditedDates.Select(date => (DateOnly?)date)
            .Concat(observed.Where(set => set.LocalDate <= today).Select(set => (DateOnly?)set.LocalDate)).Max();
        var establishedHistory = creditedDates.Count >= WorkoutExperiencePromotionRule.IntermediateCompletedDays ||
            experience is TrainingExperienceLevel.Intermediate or TrainingExperienceLevel.Advanced;
        var returningAfterDetraining = establishedHistory && lastCompletedDate is { } last &&
            today is { } accountToday && accountToday.DayNumber - last.DayNumber > WorkoutPolicyV2.DetrainingGapDays;
        var painReturns = await V2PainReturnSource.LoadAsync(dbContext, userId, observed, cancellationToken).ConfigureAwait(false);
        var readiness = today is { } localToday
            ? await dbContext.DailyReadinessLogs.AsNoTracking().SingleOrDefaultAsync(row =>
                row.UserId == userId && row.Date == localToday, cancellationToken).ConfigureAwait(false)
            : null;
        var relevantInjuries = PlanningSafetyInputs.RelevantInjuries(injuries, episodes, today, now);
        var blockedMovementPatterns = PlanningSafetyInputs.BlockedMovementPatterns(relevantInjuries);
        // The reviewed site/status table is the only source of activity-level injury restriction.
        // Unknown status fails closed as Acute; cleared injuries never restrict an activity.
        var restrictedActivityTypes = InjuryActivityRestrictionRule.GetBlockedActivities(
                relevantInjuries.Select(injury => new MuscleCuties.Core.Models.Workout.Planning.Injury(
                    (InjuryFlag)injury.SiteFlag,
                    Enum.TryParse<InjuryStatus>(injury.Status, true, out var status) ? status : InjuryStatus.Acute,
                    injury.Since)))
            .Select(activity => (int)activity).ToHashSet();
        var exerciseIdentity = await ExerciseIdentityLoader.LoadAsync(dbContext, cancellationToken).ConfigureAwait(false);
        var rawLogs = await dbContext.WorkoutExerciseLogs.AsNoTracking()
            .Where(row => row.UserId == userId && row.CompletedSets > 0 && row.CompletedReps > 0)
            .Select(row => new { row.ExerciseId, row.WorkoutLogId, row.WeightKg, row.WorkoutDayExerciseId })
            .OrderBy(row => row.WorkoutLogId).ThenBy(row => row.ExerciseId).ThenBy(row => row.WeightKg)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        // A log names its day row, and the day row says which space its exercise id is in.
        var logDayIds = rawLogs.Select(log => log.WorkoutDayExerciseId).Distinct().ToArray();
        var logDayRows = logDayIds.Length == 0 ? new Dictionary<Guid, (string? TemplateId, string? SlotId)>()
            : await dbContext.WorkoutDayExercises.AsNoTracking()
                .Where(row => row.UserId == userId && logDayIds.Contains(row.Id))
                .ToDictionaryAsync(row => row.Id, row => (TemplateId: row.PlanningTemplateId, SlotId: row.PlanningSlotId), cancellationToken)
                .ConfigureAwait(false);
        var logs = rawLogs.Select(row => new
            {
                ExerciseId = logDayRows.TryGetValue(row.WorkoutDayExerciseId, out var day)
                    ? WorkoutDayExerciseIdSpace.DefinitionIdOf(exerciseIdentity, day.TemplateId, day.SlotId, row.ExerciseId)
                    : null,
                row.WorkoutLogId,
                row.WeightKg
            })
            .Where(row => row.ExerciseId is not null)
            .Select(row => new { ExerciseId = row.ExerciseId!.Value, row.WorkoutLogId, row.WeightKg })
            .ToList();
        var activePlanId = await dbContext.WorkoutPlans.AsNoTracking()
            .Where(row => row.UserId == userId && row.IsActive)
            .OrderByDescending(row => row.CreatedAt)
            .Select(row => (Guid?)row.Id)
            .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        var acceptedExerciseIds = new HashSet<int>();
        IReadOnlyDictionary<int, int> baselineWorkingSets = new Dictionary<int, int>();
        IReadOnlyDictionary<int, int> currentWorkingSets = new Dictionary<int, int>();
        var restDates = new HashSet<DateOnly>();
        var acceptedOccurrencesByDate = new Dictionary<DateOnly, IReadOnlyList<AcceptedOccurrenceV020>>();
        Guid? activeRevisionId = null;
        if (activePlanId is { } planId)
        {
            activeRevisionId = await dbContext.WorkoutPlanRevisionsV02.AsNoTracking()
                .Where(row => row.UserId == userId && row.PlanId == planId)
                .OrderByDescending(row => row.RevisionNumber).Select(row => (Guid?)row.Id)
                .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
            var dayIds = await dbContext.WorkoutDays.AsNoTracking()
                .Where(row => row.UserId == userId && row.WorkoutPlanId == planId)
                .Select(row => new { row.Id, row.Date, row.WorkoutType, row.ActivityTypeId, row.DayOrder,
                    row.IsRemovedByReadiness, row.IsRemovedByUserAdjustment, row.IsRemovedBySafety })
                .ToArrayAsync(cancellationToken).ConfigureAwait(false);
            restDates = dayIds.Where(d => d.Date.HasValue && d.WorkoutType == nameof(WorkoutType.Rest))
                .Select(d => d.Date!.Value).ToHashSet();
            acceptedOccurrencesByDate = dayIds
                .Where(d => d.Date.HasValue && d.WorkoutType != nameof(WorkoutType.Rest) &&
                    !d.IsRemovedByReadiness && !d.IsRemovedByUserAdjustment && !d.IsRemovedBySafety)
                .OrderBy(d => d.DayOrder).ThenBy(d => d.Id)
                .GroupBy(d => d.Date!.Value)
                .ToDictionary(group => group.Key, group => (IReadOnlyList<AcceptedOccurrenceV020>)group
                    .Select(d => new AcceptedOccurrenceV020(d.Id, d.WorkoutType, d.ActivityTypeId)).ToArray());
            var ids = dayIds.Select(d => d.Id).ToArray();
            var rawAccepted = await dbContext.WorkoutDayExercises.AsNoTracking()
                .Where(row => row.UserId == userId && ids.Contains(row.WorkoutDayId))
                .Select(row => new { row.ExerciseId, row.Sets, row.OptionalSets, row.IsOptional, row.PlanningTemplateId, row.PlanningSlotId })
                .ToListAsync(cancellationToken).ConfigureAwait(false);
            // Legacy rows hold public ids, V2 rows hold definition ids. Only definition ids reach the planner.
            var acceptedExercises = rawAccepted.Select(row => new
                {
                    ExerciseId = WorkoutDayExerciseIdSpace.DefinitionIdOf(exerciseIdentity, row.PlanningTemplateId,
                        row.PlanningSlotId, row.ExerciseId),
                    row.Sets, row.OptionalSets, row.IsOptional
                })
                .Where(row => row.ExerciseId is not null)
                .Select(row => new { ExerciseId = row.ExerciseId!.Value, row.Sets, row.OptionalSets, row.IsOptional })
                .ToList();
            acceptedExerciseIds = acceptedExercises.Select(row => row.ExerciseId).ToHashSet();
            baselineWorkingSets = acceptedExercises
                .Where(row => !row.IsOptional && row.Sets > 0)
                .GroupBy(row => row.ExerciseId)
                .ToDictionary(group => group.Key,
                    group => group.Max(row => Math.Max(1, row.Sets - row.OptionalSets)));
            currentWorkingSets = acceptedExercises
                .Where(row => row.Sets > 0)
                .GroupBy(row => row.ExerciseId)
                .ToDictionary(group => group.Key, group => group.Max(row => row.Sets));
        }
        var answers = ParseSavedAnswers(planningState?.AnswersJson, out var answerState);
        if (answerState == ReadyFieldState.Present && answers.Version != planningState?.AnswerVersion)
            answerState = ReadyFieldState.Stale;
        var capture = answers.HiitCapture;
        var captureState = capture is null ? ReadyFieldState.Absent : answerState != ReadyFieldState.Present
            ? answerState : HiitEvidenceCaptureRule.IsCaptureCurrent(capture.LocalDate, capture.TimeZoneVersion,
                today, planningState!.TimeZoneVersion) ? ReadyFieldState.Present : ReadyFieldState.Stale;
        var pregnancy = ReproductiveContextCodec.Parse(profile?.ReproductiveContextJson).Pregnancy;
        var limitation = WorkoutPopulationScopeRule.Limitation(profile?.DateOfBirth, today, pregnancy);
        var floors = ReviewedTemplateFloorSource.Map(floorRows);
        var readyEvidence = new ReadyWorkoutEvidence(ReadyProfileEvidenceReader.Read(profile),
            new ReadySafetyEvidence(today, planningState?.AnswerVersion, answerState, captureState, capture?.LocalDate,
                capture?.TimeZoneVersion, new(ReadyFieldState.Absent), limitation),
            reviewedSlots.MatchedExerciseIds, reviewedSlots.ExerciseConditions, floorRows.Where(row => floors.ContainsKey(row.TemplateId) &&
                !string.IsNullOrWhiteSpace(row.Reviewer) && !string.IsNullOrWhiteSpace(row.EvidenceReference) &&
                row.EvidenceSha256 is { Length: 64 } hash && hash.All(Uri.IsHexDigit) && row.ReviewedOn != null)
                .Select(row => row.TemplateId).ToHashSet(StringComparer.Ordinal),
            PlanningSafetyInputs.ClearanceEvidence(injuries, relevantInjuries, today));
        RollingPlanInput? rollingInput = null;
        if (includeRolling && activePlanId is { } currentPlanId && await dbContext.WorkoutPlanSnapshots.AsNoTracking().AnyAsync(
                row => row.UserId == userId && row.PlanId == currentPlanId &&
                    row.DecisionJson != null && row.DecisionJson != "", cancellationToken).ConfigureAwait(false))
        {
            var rollingSnapshot = await new PostgresRollingPlanSource(dbContext, clock)
                .LoadInCurrentTransactionAsync(userId, cancellationToken).ConfigureAwait(false);
            if (rollingSnapshot is not null)
                rollingInput = RollingPlanInputFactory.FromSnapshot(userId, rollingSnapshot.TimeZoneId, rollingSnapshot);
        }
        return new StrengthPlanPreviewSourceV020(
            goal, equipment,
            PlanningSafetyInputs.ActiveInjuryFlags(relevantInjuries),
            relevantInjuries.Any(injury => injury.Pain > 0),
            definitions.Select(WorkoutExerciseV020CatalogMapper.Map).ToArray(),
            preferences.GroupBy(row => row.OriginalExerciseId)
                .ToDictionary(group => group.Key, group => group.Last().PreferredExerciseId),
            acceptedExerciseIds,
            logs.GroupBy(row => row.ExerciseId)
                .ToDictionary(group => group.Key,
                    group => group.Select(row => row.WorkoutLogId).Distinct().Count()),
            logs.Where(row => row.WeightKg is > 0)
                .Select(row => row.ExerciseId).ToHashSet(),
            definitions.Where(row => row.SecondsPerRep > 0)
                .ToDictionary(row => row.Id, row => (int)row.SecondsPerRep),
            definitions.Select(row => (row.Id, Primary: row.MuscleContributions
                    .OrderByDescending(c => c.Fraction).ThenBy(c => c.MuscleGroupId).FirstOrDefault()))
                // Only the winning contribution proves a primary group. A lower-ranked
                // named row cannot stand in for an unknown winner; zero rows prove nothing.
                .Where(p => p.Primary is not null && (!readyPreview ||
                    p.Primary.Fraction > 0 && !string.IsNullOrWhiteSpace(p.Primary.MuscleGroup?.Name)))
                .ToDictionary(p => p.Id, p => p.Primary!.MuscleGroup?.Name ?? string.Empty),
            reviewedSlots.AllowedIds,
            reviewedSlots.Conditions)
        {
            ReadyEvidence = readyEvidence,
            ExerciseIdentity = exerciseIdentity,
            ReadyRestDates = restDates,
            BirthDate = profile?.DateOfBirth,
            AccountTimeZoneId = planningState?.TimeZoneId ?? "UTC",
            PriorObservedSets = observed,
            BaselineWorkingSetsByExerciseId = baselineWorkingSets,
            CurrentWorkingSetsByExerciseId = currentWorkingSets,
            PriorCardioActuals = observedCardio,
            PriorExerciseTimings = observedTimings,
            DistinctCompletedWorkoutDays = creditedDates.Count,
            IsReturningAfterDetraining = returningAfterDetraining,
            PainRestrictions = painReturns,
            DailyReadiness = readiness is null ? null : new DailyReadinessInputV2(readiness.Energy,
                readiness.PlanningFatigue, readiness.PlanningSleepQuality, readiness.SleepHours),
            PregnancyStatus = pregnancy,
            GluteFocus = profile?.GluteFocus ?? false,
            EquipmentAnswerMissing = parsedEquipment is null,
            GoalAnswerMissing = parsedGoal is null,
            SelectedActivityTypes = ParseActivityTypes(profile?.PreferredWorkoutActivityTypes),
            ExcludedExerciseIds = ExcludedExerciseIds.Parse(profile?.ExcludedStrengthExerciseIdsJson),
            AvailableWeekdays = ParseAvailableWeekdays(profile?.AvailableWorkoutWeekdaysJson),
            ActivitySessionDurationsMinutes = ParseActivityDurations(profile?.ActivitySessionDurationsJson),
            RequestedSessionsPerWeek = ParseActivityFrequencies(
                profile?.RequestedActivitySessionsPerWeekJson),
            ProfileTrainingExperience = PlanningSafetyInputs.ProfileTrainingExperience(planningState, profile),
            MuscleGroupsByExerciseId = definitions
                .Where(row => row.MuscleContributions.Any(contribution => contribution.Fraction > 0) &&
                    row.MuscleContributions.Where(contribution => contribution.Fraction > 0)
                        .All(contribution => !string.IsNullOrWhiteSpace(contribution.MuscleGroup?.Name)))
                .ToDictionary(row => row.Id, row => (IReadOnlySet<string>)row.MuscleContributions
                    .Where(contribution => contribution.Fraction > 0)
                    .Select(contribution => contribution.MuscleGroup!.Name)
                    .ToHashSet(StringComparer.OrdinalIgnoreCase)),
            MuscleContributionsByExerciseId = definitions
                .Where(row => row.MuscleContributions.Any(contribution => contribution.Fraction > 0) &&
                    row.MuscleContributions.Where(contribution => contribution.Fraction > 0)
                        .All(contribution => !string.IsNullOrWhiteSpace(contribution.MuscleGroup?.Name)))
                .ToDictionary(row => row.Id, row => (IReadOnlyList<CatalogMuscleRow>)row.MuscleContributions
                    .Where(contribution => contribution.Fraction > 0)
                    .Select(contribution => new CatalogMuscleRow(
                        contribution.MuscleGroupId, contribution.MuscleGroup!.Name, contribution.Fraction))
                    .ToArray()),
            GoalPriorityByExerciseId = goalPriorityByExerciseId,
            TemplateVolumeFloors = floors,
            ProfileVersion = profile?.ConcurrencyVersion,
            PopulationLimitationCode = limitation,
            CatalogFingerprint = PlanningCatalogFingerprint.FromInputs(definitions, goalTierWeights, preferences, floorRows),
            InjuryFingerprint = PlanningInputFingerprint.Injuries(injuries),
            RestrictedActivityTypes = restrictedActivityTypes,
            BlockedMovementPatterns = blockedMovementPatterns,
            ActivePlanId = activePlanId,
            ActiveRevisionId = activeRevisionId,
            AcceptedOccurrencesByDate = acceptedOccurrencesByDate,
            HistoryFingerprint = PlanningInputFingerprint.History(rawLogs.Select(row => (row.ExerciseId, row.WorkoutLogId, (decimal?)row.WeightKg))),
            TimeZoneVersion = planningState?.TimeZoneVersion ?? WorkoutAccountCalendarRule.InitialTimeZoneVersion,
            CurrentAccountLocalDate = today,
            ExperienceVersion = planningState?.ExperienceVersion ?? 0,
            AnswerVersion = planningState?.AnswerVersion ?? 0,
            ObservedHistoryFingerprint = V2ObservedHistory.Fingerprint(observed, observedCardio, observedTimings),
            ReadinessRevision = readiness?.PlanningRevision,
            SavedAnswers = answers,
            RollingPlanInput = rollingInput
        };
    }

    /// <summary>The activity types from their stored form, ignoring values that are not activity types.</summary>
    private static IReadOnlySet<int> ParseActivityTypes(string? value)
    {
        var set = (value ?? string.Empty).Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Select(item => Enum.TryParse<WorkoutActivityType>(item, true, out var activity) && Enum.IsDefined(activity)
                ? (int?)activity
                : null)
            .Where(activity => activity.HasValue)
            .Select(activity => activity!.Value)
            .ToHashSet();
        if (set.Count == 0)
            set.Add((int)WorkoutActivityType.GeneralStrength);
        return set;
    }

    /// <summary>Deserializes persisted planning answers, falling back to an empty set on malformed JSON.</summary>
    private static SavedActivityAnswersDto ParseSavedAnswers(string? json, out ReadyFieldState state)
    {
        state = ReadyFieldState.Absent;
        if (string.IsNullOrWhiteSpace(json))
            return new SavedActivityAnswersDto(0, [], null);
        try
        {
            var answers = JsonSerializer.Deserialize<SavedActivityAnswersDto>(json, WebJsonOptions);
            state = answers?.ActivityEligibilityEvidence is { } entries &&
                entries.All(entry => entry is not null && Enum.IsDefined(entry.Activity)) &&
                entries.Select(entry => entry.Activity).Distinct().Count() == entries.Count
                ? ReadyFieldState.Present : ReadyFieldState.Invalid;
            return answers ?? new SavedActivityAnswersDto(0, [], null);
        }
        catch (JsonException)
        {
            state = ReadyFieldState.Invalid;
            Trace.WriteLine("[PostgresStrengthPlanPreviewSourceV020] Malformed AnswersJson; falling back to empty answers.");
            return new SavedActivityAnswersDto(0, [], null);
        }
    }

    /// <summary>The available weekdays from their stored form, ignoring anything that is not a weekday.</summary>
    private static IReadOnlySet<DayOfWeek> ParseAvailableWeekdays(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return new HashSet<DayOfWeek>();
        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Array)
                return new HashSet<DayOfWeek>();
            return document.RootElement.EnumerateArray()
                .Select(value => value.ValueKind switch
                {
                    JsonValueKind.String when Enum.TryParse<DayOfWeek>(value.GetString(), true, out var day) && Enum.IsDefined(day) => (DayOfWeek?)day,
                    JsonValueKind.Number when value.TryGetInt32(out var dayValue) && Enum.IsDefined(typeof(DayOfWeek), dayValue) => (DayOfWeek?)dayValue,
                    _ => null
                })
                .Where(day => day.HasValue)
                .Select(day => day!.Value)
                .ToHashSet();
        }
        catch (JsonException)
        {
            Trace.WriteLine("[PostgresStrengthPlanPreviewSourceV020] Malformed AvailableWorkoutWeekdaysJson; ignoring.");
            return new HashSet<DayOfWeek>();
        }
    }

    /// <summary>The activity-to-session-length map from its stored form.</summary>
    private static IReadOnlyDictionary<int, int> ParseActivityDurations(string? json) =>
        ParseActivityIntMap(json, "ActivitySessionDurationsJson", activity => ActivitySessionDurationRule.ForUserPreference(activity) is not null);

    /// <summary>The activity-to-frequency map from its stored form, ignoring malformed pairs.</summary>
    private static IReadOnlyDictionary<int, int> ParseActivityFrequencies(string? json) =>
        ParseActivityIntMap(json, "RequestedActivitySessionsPerWeekJson", WorkoutPreferencesRule.RequiresExplicitWeeklyFrequency);

    private static Dictionary<int, int> ParseActivityIntMap(string? json, string fieldName, Func<WorkoutActivityType, bool> filter)
    {
        var result = new Dictionary<int, int>();
        if (string.IsNullOrWhiteSpace(json))
            return result;
        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
                return result;
            foreach (var property in document.RootElement.EnumerateObject())
            {
                if (Enum.TryParse<WorkoutActivityType>(property.Name, true, out var activity) &&
                    Enum.IsDefined(activity) && property.Value.ValueKind == JsonValueKind.Number && property.Value.TryGetInt32(out var value) &&
                    filter(activity))
                    result[(int)activity] = value;
            }
        }
        catch (JsonException)
        {
            Trace.WriteLine($"[PostgresStrengthPlanPreviewSourceV020] Malformed {fieldName}; ignoring.");
        }
        return result;
    }

}
