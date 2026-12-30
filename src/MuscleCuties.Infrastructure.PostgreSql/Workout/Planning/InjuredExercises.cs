using System.Text.Json;
using MuscleCuties.Infrastructure.PostgreSql.Models.Catalog;
using MuscleCuties.Core.Domain.Workout;
using MuscleCuties.Core.Domain.Workout.Planning;
using MuscleCuties.Core.Models.Enums.Workout;
using MuscleCuties.Infrastructure.PostgreSql.Workout.Session;
using MuscleCuties.UseCases.Features.Workout.Contracts;
using MuscleCuties.UseCases.Features.Workout.Planning;

namespace MuscleCuties.Infrastructure.PostgreSql.Workout.Planning;

/// <summary>
///     The one answer to "which planned exercises load an injured area today", and which ones her current equipment or
///     exclusions rule out. The stored plan is never changed: the answer is computed when a day is read or started, so it
///     holds after a restart, covers an injury logged after the plan was accepted, and the exercise is back as soon as the
///     injury is cleared or the setting is changed back. An injury always wins; a day that only the settings would empty
///     stays as stored.
/// </summary>
internal sealed class InjuredExercises
{
    private readonly PostgresDbContext db;
    private readonly Guid owner;
    private readonly TimeProvider? clock;
    private readonly HashSet<MovementPattern> patterns;
    private readonly IReadOnlySet<int> unreviewed;
    private readonly InjuryFlag rollingSites;
    private readonly IReadOnlyDictionary<int, WorkoutExerciseDefinition> definitions;
    private readonly ExerciseIdentityMap identity;
    private readonly IReadOnlySet<int> ruledOut;
    private IReadOnlySet<WorkoutActivityType> blockedActivities = new HashSet<WorkoutActivityType>();
    private (bool Qualifies, bool Current, WorkoutActivityType? Underlying)? hiit;
    private (RollingPlanStoreSnapshot? Plan, RollingEligiblePrescriptionReader Reader)? rolling;

    private InjuredExercises(PostgresDbContext db, Guid owner, TimeProvider? clock, InjuryFlag sites, InjuryFlag rollingSites,
        HashSet<MovementPattern> patterns, IReadOnlyDictionary<int, WorkoutExerciseDefinition> definitions,
        ExerciseIdentityMap identity, IReadOnlySet<int> unreviewed, IReadOnlySet<int> ruledOut)
    {
        this.ruledOut = ruledOut;
        this.unreviewed = unreviewed;
        (this.db, this.owner, this.clock, Sites, this.rollingSites) = (db, owner, clock, sites, rollingSites);
        (this.patterns, this.definitions, this.identity) = (patterns, definitions, identity);
    }

    /// <summary>The areas of the injuries that still count.</summary>
    internal InjuryFlag Sites { get; }

    /// <summary>True when any exercise may be unavailable.</summary>
    internal bool Any => rollingSites != InjuryFlag.None || Sites != InjuryFlag.None || patterns.Count > 0 || unreviewed.Count > 0 || ruledOut.Count > 0;

    /// <summary>What a day with no safe exercise left offers instead.</summary>
    internal ActivitySessionPrescription LightActivity => InjuryLightDayRule.Choose(rollingSites | Sites, patterns.Count > 0);

    /// <summary>Reads the injuries inside the caller's tenant transaction, and the exercises whose review changed.</summary>
    internal static async Task<InjuredExercises> LoadAsync(PostgresDbContext db, Guid owner, TimeProvider? clock,
        CancellationToken ct)
    {
        var injuries = await db.WorkoutInjuryLogs.AsNoTracking().Where(row => row.UserId == owner)
            .ToListAsync(ct).ConfigureAwait(false);
        var unreviewed = await ReviewedExerciseCatalogV020ReviewMap.ChangedReviewsAsync(db, ct).ConfigureAwait(false);
        var settings = await db.UserProfiles.AsNoTracking().Where(row => row.UserId == owner)
            .Select(row => new { row.EquipmentLevel, row.ExcludedStrengthExerciseIdsJson })
            .SingleOrDefaultAsync(ct).ConfigureAwait(false);
        var excluded = ExcludedExerciseIds.Parse(settings?.ExcludedStrengthExerciseIdsJson);
        var equipment = PlanningSafetyInputs.ParseEquipment(settings?.EquipmentLevel);
        if (injuries.Count == 0 && unreviewed.Count == 0 && excluded.Count == 0 && equipment is null)
            return new(db, owner, clock, InjuryFlag.None, InjuryFlag.None, [],
                new Dictionary<int, WorkoutExerciseDefinition>(), ExerciseIdentityMap.Empty, unreviewed, excluded);
        var episodes = await db.WorkoutInjuryEpisodes.AsNoTracking().Where(row => row.UserId == owner)
            .ToListAsync(ct).ConfigureAwait(false);
        var state = await db.WorkoutAccountPlanningStates.AsNoTracking()
            .SingleOrDefaultAsync(row => row.UserId == owner, ct).ConfigureAwait(false);
        var now = (clock ?? TimeProvider.System).GetUtcNow();
        var today = PlanningSafetyInputs.AccountToday(state?.TimeZoneId, now);
        var relevant = PlanningSafetyInputs.RelevantInjuries(injuries, episodes, today, now);
        var definitions = await db.WorkoutExerciseDefinitions.AsNoTracking().ToListAsync(ct).ConfigureAwait(false);
        var sites = PlanningSafetyInputs.ActiveInjuryFlags(relevant);
        // A rolling day is selected by the ready eligibility rule, which reads the clearance evidence as well.
        var rollingSites = sites | ReadyWorkoutEligibility.RestrictedSites(
            PlanningSafetyInputs.ClearanceEvidence(injuries, relevant, today), today);
        var available = equipment is { } level
            ? StrengthPlanPreviewRule.AvailableEquipmentFor(level, Capabilities(state?.AnswersJson)) : null;
        var ruledOut = definitions.Where(row => PlanningSafetyInputs.RuledOutBySettings(row.Id,
            WorkoutExerciseV020CatalogMapper.Map(row).Candidate.RequiredEquipment, excluded, available))
            .Select(row => row.Id).ToHashSet();
        return new(db, owner, clock, sites, rollingSites, PlanningSafetyInputs.BlockedMovementPatterns(relevant),
            definitions.ToDictionary(row => row.Id), await ExerciseIdentityLoader.LoadAsync(db, ct).ConfigureAwait(false),
            unreviewed, ruledOut) { blockedActivities = BlockedActivities(relevant) };
    }

    /// <summary>The activities the active injuries restrict. A record that names several areas counts for each of them.</summary>
    private static IReadOnlySet<WorkoutActivityType> BlockedActivities(IEnumerable<WorkoutInjuryLogRecord> relevant) =>
        InjuryActivityRestrictionRule.GetBlockedActivities(relevant.SelectMany(row => Enum.GetValues<InjuryFlag>()
            .Where(site => site != InjuryFlag.None && ((InjuryFlag)row.SiteFlag & site) == site)
            .Select(site => new MuscleCuties.Core.Models.Workout.Planning.Injury(site,
                // An unknown status, or a clearance that does not count yet, restricts like an acute injury.
                Enum.TryParse<InjuryStatus>(row.Status, true, out var status) && status != InjuryStatus.Cleared
                    ? status : InjuryStatus.Acute, row.Since))));

    /// <summary>
    ///     Turns a detached day into what its activity can be today, and says whether it may start. The stored day is
    ///     unchanged, so the activity is back once the injury is cleared or the HIIT history qualifies again.
    /// </summary>
    internal async Task<PlannedActivityStart> ApplyActivityAsync(WorkoutDayRecord day, CancellationToken ct)
    {
        if (day.ActivityTypeId is not { } id) return PlannedActivityStart.AsPlanned;
        var activity = (WorkoutActivityType)id;
        var (qualifies, current, underlying) = activity == WorkoutActivityType.Hiit
            ? hiit ??= await HiitHistoryAsync(ct).ConfigureAwait(false) : default;
        var decision = PlannedActivityStartRule.Decide(activity, blockedActivities, qualifies, current, underlying,
            (rollingSites | Sites) == InjuryFlag.None && patterns.Count == 0 ? InjuryLightDayRule.Walk : LightActivity, day.PlannedMainDurationMinutes);
        if (decision.Replacement is { } session)
        {
            day.Name = PostgresAcceptStrengthPlanProposalStoreV020.ActivityName(session.Activity);
            Replace(day, session);
        }
        return decision.Start;
    }

    private async Task<(bool, bool, WorkoutActivityType?)> HiitHistoryAsync(CancellationToken ct)
    {
        var state = await db.WorkoutAccountPlanningStates.AsNoTracking()
            .SingleOrDefaultAsync(row => row.UserId == owner, ct).ConfigureAwait(false);
        SavedActivityAnswersDto? answers = null;
        try
        {
            if (!string.IsNullOrWhiteSpace(state?.AnswersJson))
                answers = JsonSerializer.Deserialize<SavedActivityAnswersDto>(state.AnswersJson, JsonSerializerOptions.Web);
        }
        // Unreadable answers prove no history.
        catch (JsonException) { }
        var weeks = answers?.HiitEligibilityEvidence?.PreviousFourWeeksAerobicEvidence;
        var qualifies = weeks is not null && weeks.Count == ActivityPrescriptionRule.HiitRequiredPriorWeeks &&
            weeks.All(week => week is not null && week.QualifyingManageableAerobicSessionCount >=
                ActivityPrescriptionRule.HiitRequiredAerobicSessionsPerWeek) &&
            Enumerable.Range(1, ActivityPrescriptionRule.HiitRequiredPriorWeeks)
                .All(offset => weeks.Count(week => week.WeekOffsetFromCurrent == offset) == 1);
        var today = PlanningSafetyInputs.AccountToday(state?.TimeZoneId, (clock ?? TimeProvider.System).GetUtcNow());
        var current = state is not null && answers?.HiitCapture is { } capture && HiitEvidenceCaptureRule.IsCaptureCurrent(
            capture.LocalDate, capture.TimeZoneVersion, today, state.TimeZoneVersion);
        return (qualifies, current, answers?.HiitUnderlyingCardioActivity is { } cardio
            ? WorkoutActivityContractMapper.ToCore(cardio) : null);
    }

    private static EquipmentCapabilities? Capabilities(string? answersJson)
    {
        if (string.IsNullOrWhiteSpace(answersJson)) return null;
        try { return JsonSerializer.Deserialize<SavedActivityAnswersDto>(answersJson, JsonSerializerOptions.Web)?.EquipmentCapabilities; }
        catch (JsonException) { return null; }
    }

    /// <summary>True when the exercise loads an injured area or waits for a new review. An exercise with no reviewed definition counts as affected.</summary>
    internal bool Affects(string? templateId, string? slotId, int storedId)
    {
        var usesDefinition = WorkoutDayExerciseIdSpace.UsesDefinitionId(templateId, slotId);
        var sites = usesDefinition ? Sites : rollingSites;
        var hurt = sites != InjuryFlag.None || patterns.Count > 0;
        if (!hurt && unreviewed.Count == 0) return false;
        var definitionId = WorkoutDayExerciseIdSpace.DefinitionIdOf(identity, templateId, slotId, storedId);
        if (definitionId is { } known && unreviewed.Contains(known)) return true;
        if (!hurt) return false;
        return definitionId is not { } id ||
            !definitions.TryGetValue(id, out var definition) ||
            (definition.Contraindications & sites) != InjuryFlag.None || patterns.Contains(definition.Pattern);
    }

    internal bool Affects(WorkoutDayExerciseRecord row) => Affects(row.PlanningTemplateId, row.PlanningSlotId, row.ExerciseId);

    /// <summary>True when her current settings rule the exercise out. An exercise with no reviewed definition is not.</summary>
    private bool RuledOut(string? templateId, string? slotId, int storedId) => ruledOut.Count > 0 &&
        WorkoutDayExerciseIdSpace.DefinitionIdOf(identity, templateId, slotId, storedId) is { } id && ruledOut.Contains(id);

    private bool RuledOut(WorkoutDayExerciseRecord row) => RuledOut(row.PlanningTemplateId, row.PlanningSlotId, row.ExerciseId);

    /// <summary>
    ///     Every day's rows as they can be trained today, or, for a finished day, as they were done: an injury or a setting
    ///     that came later does not rewrite history. A day not yet begun also gets the activity it can be today.
    ///     <paramref name="stored"/> holds the rows as saved when <paramref name="rows"/> already carry a lighter dose.
    /// </summary>
    internal async Task<List<WorkoutDayExerciseRecord>> TrainableAsync(IReadOnlyCollection<WorkoutDayRecord> days,
        IReadOnlyCollection<WorkoutDayExerciseRecord> rows, CancellationToken ct,
        IReadOnlyCollection<WorkoutDayExerciseRecord>? stored = null)
    {
        var ids = days.Select(day => day.Id).ToArray();
        var sessions = await db.WorkoutSessionLogs.AsNoTracking().Where(row => row.UserId == owner && !row.IsDeleted &&
                row.PlannedWorkoutDayId != null && ids.Contains(row.PlannedWorkoutDayId.Value))
            .OrderBy(row => row.CompletedAt).ThenBy(row => row.Id)
            .Select(row => new { Day = row.PlannedWorkoutDayId!.Value, row.CompletedAt, row.PlannedPrescriptionSnapshotJson })
            .ToListAsync(ct).ConfigureAwait(false);
        var begun = sessions.Select(row => row.Day).ToHashSet();
        var done = sessions.Where(row => row.CompletedAt != null).GroupBy(row => row.Day)
            .ToDictionary(group => group.Key, group => PlannedPrescriptionSnapshot.Deserialize(group.Last().PlannedPrescriptionSnapshotJson));
        var result = new List<WorkoutDayExerciseRecord>(rows.Count);
        foreach (var day in days)
        {
            if (!begun.Contains(day.Id)) await ApplyActivityAsync(day, ct).ConfigureAwait(false);
            var current = rows.Where(row => row.WorkoutDayId == day.Id).ToArray();
            if (!done.TryGetValue(day.Id, out var frozen))
                result.AddRange(await TrainableAsync(day, current, ct,
                    stored?.Where(row => row.WorkoutDayId == day.Id).ToArray()).ConfigureAwait(false));
            else if (frozen?.Exercises is not { } exercises) result.AddRange(current);
            else result.AddRange(current.Join(exercises, row => row.Id, exercise => exercise.Id,
                (row, exercise) => row.ExerciseId == exercise.ExerciseId ? row : With(row, exercise.ExerciseId)));
        }
        return result;
    }

    /// <summary>
    ///     The rows of one day as they can be trained today: unaffected rows as stored, an affected row with a safe exercise
    ///     of the same slot and dose when the day has one, and otherwise without that row. The input is not modified.
    ///     Swaps are looked up from the rows as saved, as the start does: a lighter day no longer matches the plan's dose.
    /// </summary>
    internal async Task<List<WorkoutDayExerciseRecord>> TrainableAsync(WorkoutDayRecord day,
        IReadOnlyList<WorkoutDayExerciseRecord> rows, CancellationToken ct,
        IReadOnlyList<WorkoutDayExerciseRecord>? stored = null)
    {
        if (!Any || !rows.Any(row => Affects(row) || RuledOut(row))) return [.. rows];
        var swaps = await SwapsAsync(day, stored ?? rows, ct).ConfigureAwait(false);
        return Apply(rows, swaps);
    }

    /// <summary>Leaves affected rows out, or puts their swap in. A swap that is itself affected is never used.</summary>
    internal List<WorkoutDayExerciseRecord> Apply(IReadOnlyList<WorkoutDayExerciseRecord> rows,
        IReadOnlyDictionary<Guid, ReadyMovement> swaps)
    {
        var result = new List<WorkoutDayExerciseRecord>(rows.Count);
        foreach (var row in rows)
        {
            if (!Affects(row) && !RuledOut(row)) { result.Add(row); continue; }
            if (!swaps.TryGetValue(row.Id, out var swap)) continue;
            var replaced = With(row, swap.Dose.ExerciseId);
            if (!Affects(replaced)) result.Add(replaced);
        }
        // Settings alone never empty a day: with nothing that fits them, it stays as stored, without the injured ones.
        return result.Count > 0 ? result : [.. rows.Where(row => !Affects(row))];
    }

    /// <summary>A copy of the row, safe to keep while the original is changed.</summary>
    internal static WorkoutDayExerciseRecord Copy(WorkoutDayExerciseRecord row) => With(row, row.ExerciseId);

    private static WorkoutDayExerciseRecord With(WorkoutDayExerciseRecord row, int exerciseId)
    {
        var replaced = PlannedExerciseSnapshot.FromRecord(row).ToRecord(row.UserId, row.WorkoutDayId);
        replaced.ExerciseId = exerciseId;
        replaced.PlanningTemplateId = row.PlanningTemplateId;
        replaced.PlanningTemplateVersion = row.PlanningTemplateVersion;
        replaced.PlanningSessionIndex = row.PlanningSessionIndex;
        return replaced;
    }

    /// <summary>
    ///     The last step of a start: the snapshot that is about to be frozen without any exercise that loads an injured
    ///     area. It reads the final exercise ids, so an earlier edit or swap cannot carry an affected one through.
    /// </summary>
    internal PlannedPrescriptionSnapshot Freeze(PlannedPrescriptionSnapshot snapshot,
        IReadOnlyList<WorkoutDayExerciseRecord> rows, IReadOnlyDictionary<Guid, ReadyMovement> swaps)
    {
        // An activity day, climbing included, holds no exercises to take out.
        if (snapshot.Exercises.Count == 0 && snapshot.ActivityTypeId is { } activity &&
            !StrengthStyleSelectionRule.IsStrengthStyle((WorkoutActivityType)activity)) return snapshot;
        var byId = rows.ToDictionary(row => row.Id);
        var kept = new List<PlannedExerciseSnapshot>(snapshot.Exercises.Count);
        var unharmed = new List<PlannedExerciseSnapshot>();
        foreach (var exercise in snapshot.Exercises)
        {
            var row = byId.GetValueOrDefault(exercise.Id);
            var template = row?.PlanningTemplateId;
            // A swap she chose may carry the id of either catalog. Unless both readings are safe, it stays out.
            var chosen = row is null || row.ExerciseId != exercise.ExerciseId;
            if (!Affects(template, exercise.PlanningSlotId, exercise.ExerciseId) &&
                !(chosen && Affects("MC-V2", null, exercise.ExerciseId)))
            {
                unharmed.Add(exercise);
                if (!(chosen ? RuledOut("MC-V2", null, exercise.ExerciseId)
                        : RuledOut(template, exercise.PlanningSlotId, exercise.ExerciseId))) { kept.Add(exercise); continue; }
            }
            if (swaps.TryGetValue(exercise.Id, out var swap) &&
                !Affects(template, exercise.PlanningSlotId, swap.Dose.ExerciseId))
                kept.Add(RollingEligiblePrescriptionReader.WithDose(exercise, swap));
        }
        // Settings alone never empty a day; what an injury took out stays out.
        if (kept.Count == 0) kept = unharmed;
        if (kept.Count == 0 && snapshot.WorkoutType == nameof(WorkoutType.Strength)) return ToLightDay(snapshot);
        return kept.Count == snapshot.Exercises.Count && kept.SequenceEqual(snapshot.Exercises) ? snapshot : snapshot with
        {
            Exercises = kept,
            GenerationV2 = Only(snapshot.GenerationV2, kept.Select(exercise => exercise.ExerciseId))
        };
    }

    /// <summary>The generated session with only these exercises. A superset left with one exercise is a plain exercise.</summary>
    internal static GenerationSessionV2? Only(GenerationSessionV2? generation, IEnumerable<int> exerciseIds)
    {
        if (generation is null) return null;
        var ids = exerciseIds.ToHashSet();
        var kept = generation.Exercises.Where(exercise => ids.Contains(exercise.ExerciseId)).ToArray();
        return kept.Length == generation.Exercises.Count ? generation : generation with
        {
            Exercises = [.. kept.Select(exercise => exercise.SupersetGroupId is { } group &&
                kept.Count(other => other.SupersetGroupId == group) < 2 ? exercise with { SupersetGroupId = null } : exercise)]
        };
    }

    /// <summary>The same day with light activity in place of its exercises.</summary>
    internal PlannedPrescriptionSnapshot ToLightDay(PlannedPrescriptionSnapshot snapshot)
    {
        var (activity, minutes) = (LightActivity, LightMinutes);
        return snapshot with
        {
            WorkoutType = LightWorkoutType,
            ActivityTypeId = (int)activity.Activity,
            PlannedMainDurationMinutes = minutes,
            Exercises = [],
            ActivityPrescriptionJson = LightPrescriptionJson,
            GenerationV2 = snapshot.GenerationV2 is null ? null : snapshot.GenerationV2 with
            { Exercises = [], GeneralWarmupMinutes = 0, EstimatedTotalMinutes = minutes, AttachedFinisher = null }
        };
    }

    /// <summary>Turns a detached day row into its light form, for reading.</summary>
    internal void ToLightDay(WorkoutDayRecord day) => Replace(day, LightActivity);

    private static void Replace(WorkoutDayRecord day, ActivitySessionPrescription session)
    {
        day.WorkoutType = session.Activity == WorkoutActivityType.GentleRecovery
            ? nameof(WorkoutType.Recovery) : nameof(WorkoutType.Cardio);
        day.ActivityTypeId = (int)session.Activity;
        day.PlannedMainDurationMinutes = Minutes(session);
        day.PlannedActivityPrescriptionJson = ActivityOccurrencePrescription.Serialize(
            ActivityOccurrencePrescription.FromDomain(session));
    }

    private static decimal Minutes(ActivitySessionPrescription session) =>
        (session.WarmupMinutes ?? 0) + (session.MainMinutes ?? 0) + (session.CooldownMinutes ?? 0);
    private decimal LightMinutes => Minutes(LightActivity);
    private string LightWorkoutType => LightActivity.Activity == WorkoutActivityType.Walking
        ? nameof(WorkoutType.Cardio) : nameof(WorkoutType.Recovery);
    private string? LightPrescriptionJson => ActivityOccurrencePrescription.Serialize(
        ActivityOccurrencePrescription.FromDomain(LightActivity));

    private async Task<IReadOnlyDictionary<Guid, ReadyMovement>> SwapsAsync(WorkoutDayRecord day,
        IReadOnlyList<WorkoutDayExerciseRecord> rows, CancellationToken ct)
    {
        var none = new Dictionary<Guid, ReadyMovement>();
        if (day.WorkoutType != nameof(WorkoutType.Strength) || day.Date is not { } date ||
            !await RollingEligiblePrescriptionReader.IsRollingAsync(db, owner, day.WorkoutPlanId, day.Id, rows, ct)
                .ConfigureAwait(false)) return none;
        rolling ??= (await new PostgresRollingPlanSource(db, clock).LoadInCurrentTransactionAsync(owner, ct).ConfigureAwait(false),
            await RollingEligiblePrescriptionReader.LoadAsync(db, owner, clock, ct).ConfigureAwait(false));
        var (plan, reader) = rolling.Value;
        if (plan is null) return none;
        var selected = reader.Select(date, plan.Strategy.SessionMinutes,
            (WorkoutActivityType)(day.ActivityTypeId ?? (int)WorkoutActivityType.GeneralStrength), ct, rows,
            chosenDate: plan.Occurrences.Any(o => o.OccurrenceId == day.Id && o.AdjustmentId.HasValue));
        // The same two checks the start makes, so the opened day and the started one hold the same exercises.
        return selected.Prescription is { } recipe && await RollingEligiblePrescriptionReader.StoredDoseMatchesAsync(db, owner,
            day.WorkoutPlanId, day.Id, recipe, ct).ConfigureAwait(false)
            ? RollingEligiblePrescriptionReader.Swaps(recipe, rows) : none;
    }
}
